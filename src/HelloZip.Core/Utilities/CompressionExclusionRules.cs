using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace HelloZip.Core.Utilities;

/// <summary>Result of applying compression exclusion rules to a batch of input paths.</summary>
public sealed record CompressionExclusionPlan(
    IReadOnlyList<string> EffectiveInputs,
    int ExcludedFileCount,
    int IncludedFileCount,
    string? StagingDirectory) : IDisposable
{
    public bool UsedStaging => StagingDirectory is not null;

    public void Dispose()
    {
        if (string.IsNullOrEmpty(StagingDirectory))
            return;
        try
        {
            if (Directory.Exists(StagingDirectory))
                Directory.Delete(StagingDirectory, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of our private exclusion staging directory.
        }
    }
}

/// <summary>
/// Pure wildcard matching and lightweight staging for compression exclusion rules (e.g.
/// <c>Thumbs.db</c>, <c>*.bak; *.tmp;</c>). Uses <see cref="FileSystemName.MatchesSimpleExpression"/>
/// so glob evaluation is linear-time with zero regex backtracking risk.
/// </summary>
public static class CompressionExclusionRules
{
    public const string ThumbsDbPattern = "Thumbs.db";

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, nint lpSecurityAttributes);

    public static IReadOnlyList<string> ParsePatterns(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        var parts = raw.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            // Only file-name globs are accepted here; ignore empty/whitespace or path-traversal fragments.
            if (part.Length == 0 || part is "." or "..")
                continue;
            if (part.IndexOfAny(['/', '\\']) >= 0)
                continue;
            if (seen.Add(part))
                result.Add(part);
        }
        return result;
    }

    public static bool HasActiveExclusions(bool excludeThumbsDb, string? rawPatterns)
        => excludeThumbsDb || ParsePatterns(rawPatterns).Count > 0;

    public static bool ShouldExclude(string fileName, bool excludeThumbsDb, IReadOnlyList<string> customPatterns)
    {
        if (string.IsNullOrEmpty(fileName))
            return false;
        if (excludeThumbsDb && string.Equals(fileName, ThumbsDbPattern, StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var pattern in customPatterns)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase: true))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Prepares input paths with exclusion rules applied. When nothing matches any exclusion rule,
    /// returns the original <paramref name="inputs"/> directly with zero staging overhead. When at
    /// least one file is excluded, stages a private directory tree using hard links (falling back
    /// to copy across volumes) so excluded files are omitted without modifying the source folders.
    /// Reparse points are never traversed.
    /// </summary>
    public static CompressionExclusionPlan Prepare(
        IReadOnlyList<string> inputs,
        bool excludeThumbsDb,
        string? rawPatterns,
        string? tempParentDirectory,
        Func<bool>? isCancelled = null)
    {
        var customPatterns = ParsePatterns(rawPatterns);
        if (!excludeThumbsDb && customPatterns.Count == 0)
            return new CompressionExclusionPlan(inputs, 0, 0, null);

        var excludedCount = 0;
        var includedCount = 0;
        var anyExcluded = false;

        foreach (var input in inputs)
        {
            if (isCancelled?.Invoke() == true)
                throw new OperationCanceledException();
            if (File.Exists(input))
            {
                if (ShouldExclude(Path.GetFileName(input), excludeThumbsDb, customPatterns))
                {
                    excludedCount++;
                    anyExcluded = true;
                }
                else
                {
                    includedCount++;
                }
            }
            else if (Directory.Exists(input))
            {
                ScanDirectory(input, excludeThumbsDb, customPatterns, isCancelled, ref excludedCount, ref includedCount);
                if (excludedCount > 0)
                    anyExcluded = true;
            }
        }

        if (!anyExcluded)
            return new CompressionExclusionPlan(inputs, 0, includedCount, null);

        if (includedCount == 0)
            return new CompressionExclusionPlan([], excludedCount, 0, null);

        var safeParent = ResolveSafeStagingParent(tempParentDirectory, inputs);
        var stagingRoot = Path.Combine(
            safeParent,
            $".hz-excl-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(stagingRoot);
        try
        {
            var effectiveInputs = new List<string>(inputs.Count);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in inputs)
            {
                if (isCancelled?.Invoke() == true)
                    throw new OperationCanceledException();
                if (File.Exists(input))
                {
                    var leaf = Path.GetFileName(input);
                    if (ShouldExclude(leaf, excludeThumbsDb, customPatterns))
                        continue;
                    var dest = EnsureUniqueChild(stagingRoot, leaf, usedNames);
                    LinkOrCopyFile(input, dest);
                    effectiveInputs.Add(dest);
                }
                else if (Directory.Exists(input))
                {
                    var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(input));
                    if (string.IsNullOrEmpty(folderName))
                        folderName = "root";
                    var destDir = EnsureUniqueChild(stagingRoot, folderName, usedNames);
                    Directory.CreateDirectory(destDir);
                    StageDirectory(input, destDir, excludeThumbsDb, customPatterns, isCancelled);
                    effectiveInputs.Add(destDir);
                }
            }
            return new CompressionExclusionPlan(effectiveInputs, excludedCount, includedCount, stagingRoot);
        }
        catch
        {
            try { if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, recursive: true); } catch { }
            throw;
        }
    }

    private static void ScanDirectory(
        string directory,
        bool excludeThumbsDb,
        IReadOnlyList<string> customPatterns,
        Func<bool>? isCancelled,
        ref int excludedCount,
        ref int includedCount)
    {
        if (IsReparsePoint(directory))
            return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            if (isCancelled?.Invoke() == true)
                throw new OperationCanceledException();
            if (IsReparsePoint(entry))
                continue;
            if (Directory.Exists(entry))
            {
                ScanDirectory(entry, excludeThumbsDb, customPatterns, isCancelled, ref excludedCount, ref includedCount);
            }
            else if (ShouldExclude(Path.GetFileName(entry), excludeThumbsDb, customPatterns))
            {
                excludedCount++;
            }
            else
            {
                includedCount++;
            }
        }
    }

    private static void StageDirectory(
        string sourceDir,
        string destDir,
        bool excludeThumbsDb,
        IReadOnlyList<string> customPatterns,
        Func<bool>? isCancelled)
    {
        if (IsReparsePoint(sourceDir))
            return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(sourceDir))
        {
            if (isCancelled?.Invoke() == true)
                throw new OperationCanceledException();
            if (IsReparsePoint(entry))
                continue;
            var name = Path.GetFileName(entry);
            var target = Path.Combine(destDir, name);
            if (Directory.Exists(entry))
            {
                Directory.CreateDirectory(target);
                StageDirectory(entry, target, excludeThumbsDb, customPatterns, isCancelled);
            }
            else if (!ShouldExclude(name, excludeThumbsDb, customPatterns))
            {
                LinkOrCopyFile(entry, target);
            }
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static void LinkOrCopyFile(string source, string destination)
    {
        var isReadOnly = false;
        try
        {
            isReadOnly = (File.GetAttributes(source) & FileAttributes.ReadOnly) != 0;
        }
        catch
        {
            // Fall through to normal link/copy attempt.
        }
        // Do not hard-link read-only files: removing the hard link during staging cleanup fails
        // with ERROR_ACCESS_DENIED on NTFS, and clearing ReadOnly on a hard link would mutate the
        // original source file's attributes. Copy read-only files and clear ReadOnly only on the copy.
        if (!isReadOnly && CreateHardLink(destination, source, 0))
            return;
        File.Copy(source, destination, overwrite: false);
        if (isReadOnly)
        {
            try
            {
                var attrs = File.GetAttributes(destination);
                File.SetAttributes(destination, attrs & ~FileAttributes.ReadOnly);
            }
            catch
            {
                // Best effort so private staging cleanup succeeds.
            }
        }
    }

    private static string EnsureUniqueChild(string parent, string name, HashSet<string> usedNames)
    {
        var candidate = name;
        var index = 1;
        while (!usedNames.Add(candidate))
            candidate = $"{index++}_{name}";
        return Path.Combine(parent, candidate);
    }

    private static string ResolveSafeStagingParent(string? requestedParent, IReadOnlyList<string> inputs)
    {
        if (!string.IsNullOrWhiteSpace(requestedParent) &&
            !ArchiveWorkflowHelper.IsOutputInsideInputTree(requestedParent, inputs))
            return requestedParent;
        var safeRoot = Path.Combine(Path.GetTempPath(), "HelloZip", "ExcludeStage");
        if (!ArchiveWorkflowHelper.IsOutputInsideInputTree(safeRoot, inputs))
            return safeRoot;
        throw new InvalidOperationException(CoreText.L(
            "无法创建安全的压缩排除暂存目录：临时目录位于待压缩输入树内。",
            "Could not create a safe staging directory for exclusion rules because the temp folder lies inside the input tree."));
    }
}
