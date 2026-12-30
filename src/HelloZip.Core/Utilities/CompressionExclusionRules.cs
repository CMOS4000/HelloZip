using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace HelloZip.Core.Utilities;

/// <summary>Result of applying compression exclusion rules to a batch of input paths.</summary>
public sealed record CompressionExclusionPlan(
    IReadOnlyList<string> EffectiveInputs,
    int ExcludedFileCount,
    int IncludedFileCount,
    string? StagingDirectory,
    int IncludedDirectoryCount = 0) : IDisposable
{
    public bool UsedStaging => StagingDirectory is not null;

    /// <summary>True when at least one file was excluded and nothing (no file and no directory) remains.</summary>
    public bool AllExcluded => ExcludedFileCount > 0 && IncludedFileCount == 0 && IncludedDirectoryCount == 0;

    public void Dispose() => StagingDirectoryScope.TryDeleteRecursive(StagingDirectory);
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
    /// least one file is excluded, stages a private directory tree using hard links (copying
    /// cross-volume or read-only files while preserving ReadOnly attributes for archiving;
    /// <see cref="StagingDirectoryScope.TryDeleteRecursive"/> clears ReadOnly only during cleanup).
    /// Reparse points are never traversed and attribute lookup failures fail closed.
    /// </summary>
    public static CompressionExclusionPlan Prepare(
        IReadOnlyList<string> inputs,
        bool excludeThumbsDb,
        string? rawPatterns,
        string? tempParentDirectory,
        Func<bool>? isCancelled = null,
        string? preferredWorkFolder = null)
    {
        var customPatterns = ParsePatterns(rawPatterns);
        if (!excludeThumbsDb && customPatterns.Count == 0)
            return new CompressionExclusionPlan(inputs, 0, 0, null);

        var excludedCount = 0;
        var includedCount = 0;
        var includedDirCount = 0;
        var anyExcluded = false;

        foreach (var input in inputs)
        {
            if (isCancelled?.Invoke() == true)
                throw new OperationCanceledException();
            EnsureNotReparsePoint(input);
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
                ScanDirectory(input, excludeThumbsDb, customPatterns, isCancelled, ref excludedCount, ref includedCount, ref includedDirCount);
                if (excludedCount > 0)
                    anyExcluded = true;
            }
        }

        if (!anyExcluded)
            return new CompressionExclusionPlan(inputs, 0, includedCount, null, includedDirCount);

        if (includedCount == 0 && includedDirCount == 0)
            return new CompressionExclusionPlan([], excludedCount, 0, null, 0);

        var safeParent = StagingDirectoryScope.ResolveSafeParent(
            preferredWorkFolder, tempParentDirectory, inputs, "ExcludeStage");
        using var scope = StagingDirectoryScope.Create(safeParent, "excl");
        var stagingRoot = scope.DirectoryPath;
        var effectiveInputs = new List<string>(inputs.Count);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            if (isCancelled?.Invoke() == true)
                throw new OperationCanceledException();
            EnsureNotReparsePoint(input);
            if (File.Exists(input))
            {
                var leaf = Path.GetFileName(input);
                if (ShouldExclude(leaf, excludeThumbsDb, customPatterns))
                    continue;
                if (!usedNames.Add(leaf))
                {
                    throw new InvalidOperationException(CoreText.L(
                        $"启用排除规则时不支持同时压缩来自不同目录的同名顶层项目：\"{leaf}\"。",
                        $"Compression exclusion rules cannot stage duplicate top-level item names from different folders: \"{leaf}\"."));
                }
                var dest = Path.Combine(stagingRoot, leaf);
                LinkOrCopyFile(input, dest);
                effectiveInputs.Add(dest);
            }
            else if (Directory.Exists(input))
            {
                var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(input));
                if (string.IsNullOrEmpty(folderName))
                    folderName = "root";
                if (!usedNames.Add(folderName))
                {
                    throw new InvalidOperationException(CoreText.L(
                        $"启用排除规则时不支持同时压缩来自不同目录的同名顶层文件夹：\"{folderName}\"。",
                        $"Compression exclusion rules cannot stage duplicate top-level folder names from different locations: \"{folderName}\"."));
                }
                var destDir = Path.Combine(stagingRoot, folderName);
                Directory.CreateDirectory(destDir);
                StageDirectory(input, destDir, excludeThumbsDb, customPatterns, isCancelled);
                effectiveInputs.Add(destDir);
            }
        }
        return new CompressionExclusionPlan(effectiveInputs, excludedCount, includedCount, scope.Detach(), includedDirCount);
    }

    private static void ScanDirectory(
        string directory,
        bool excludeThumbsDb,
        IReadOnlyList<string> customPatterns,
        Func<bool>? isCancelled,
        ref int excludedCount,
        ref int includedCount,
        ref int includedDirCount)
    {
        EnsureNotReparsePoint(directory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            if (isCancelled?.Invoke() == true)
                throw new OperationCanceledException();
            EnsureNotReparsePoint(entry);
            if (Directory.Exists(entry))
            {
                includedDirCount++;
                ScanDirectory(entry, excludeThumbsDb, customPatterns, isCancelled, ref excludedCount, ref includedCount, ref includedDirCount);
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
        EnsureNotReparsePoint(sourceDir);
        foreach (var entry in Directory.EnumerateFileSystemEntries(sourceDir))
        {
            if (isCancelled?.Invoke() == true)
                throw new OperationCanceledException();
            EnsureNotReparsePoint(entry);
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

    private static void EnsureNotReparsePoint(string path)
    {
        // Fail closed when attributes cannot be queried or when a reparse point is encountered
        // so exclusion staging matches engine_compress.cpp instead of silently skipping links.
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException(
                CoreText.L(
                    $"源路径包含重解析点（符号链接或联接），已拒绝操作：\"{path}\"。",
                    $"Source path contains a reparse point (symbolic link or junction) and was rejected: \"{path}\"."))
            {
                HResult = ErrorSemantics.HResultCantAccessFile,
            };
        }
    }

    private static void LinkOrCopyFile(string source, string destination)
    {
        var attrs = File.GetAttributes(source);
        var isReadOnly = (attrs & FileAttributes.ReadOnly) != 0;
        // Do not hard-link read-only files: removing the hard link during staging cleanup can fail
        // with ERROR_ACCESS_DENIED on NTFS, and clearing ReadOnly on a hard link would mutate the
        // source file. Copy read-only files so the archived copy KEEPS its ReadOnly attribute;
        // StagingDirectoryScope.TryDeleteRecursive clears ReadOnly only right before deleting.
        if (!isReadOnly && CreateHardLink(destination, source, 0))
            return;
        File.Copy(source, destination, overwrite: false);
    }
}
