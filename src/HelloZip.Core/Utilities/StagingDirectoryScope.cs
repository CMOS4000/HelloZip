namespace HelloZip.Core.Utilities;

/// <summary>
/// Shared private temporary staging directory scope used by TAR wrapping, compression exclusion
/// staging, and one-step compound TAR extraction. Centralizes safe parent selection (honoring
/// an explicit user work folder when safe), unique naming, and ReadOnly-safe recursive cleanup.
/// </summary>
public sealed class StagingDirectoryScope : IDisposable
{
    private readonly bool _deleteOnDispose;
    private bool _disposed;
    private bool _detached;

    public string DirectoryPath { get; }

    /// <summary>Transfers cleanup ownership to the caller (e.g. CompressionExclusionPlan).</summary>
    public string Detach()
    {
        _detached = true;
        return DirectoryPath;
    }

    private StagingDirectoryScope(string directoryPath, bool deleteOnDispose)
    {
        DirectoryPath = directoryPath;
        _deleteOnDispose = deleteOnDispose;
    }

    public static string ResolveSafeParent(
        string? requestedWorkFolder,
        string? fallbackDirectory,
        IReadOnlyList<string> inputs,
        string defaultSubFolder)
    {
        if (!string.IsNullOrWhiteSpace(requestedWorkFolder) &&
            !ArchiveWorkflowHelper.IsOutputInsideInputTree(requestedWorkFolder, inputs))
        {
            return requestedWorkFolder;
        }
        if (!string.IsNullOrWhiteSpace(fallbackDirectory) &&
            !ArchiveWorkflowHelper.IsOutputInsideInputTree(fallbackDirectory, inputs))
        {
            return fallbackDirectory;
        }
        var safeRoot = Path.Combine(Path.GetTempPath(), "HelloZip", defaultSubFolder);
        if (!ArchiveWorkflowHelper.IsOutputInsideInputTree(safeRoot, inputs))
            return safeRoot;
        throw new InvalidOperationException(CoreText.L(
            $"无法安全创建临时目录：\"{safeRoot}\" 位于待压缩输入树内，继续操作会污染压缩包。请更改工作文件夹或输出位置。",
            $"Could not create a safe temporary directory: \"{safeRoot}\" lies inside the input tree and would pollute the archive. Change the work folder or output location."));
    }

    public static StagingDirectoryScope Create(string parentDirectory, string tag)
    {
        var path = Path.Combine(
            parentDirectory,
            $".hz-{tag}-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(path);
        return new StagingDirectoryScope(path, deleteOnDispose: true);
    }

    /// <summary>
    /// Deletes a private staging directory after clearing any ReadOnly attributes left on files
    /// (for example read-only inner TAR files or copied read-only staging entries). Never throws.
    /// </summary>
    public static bool TryDeleteRecursive(string? directoryPath)
    {
        if (string.IsNullOrEmpty(directoryPath))
            return true;
        try
        {
            var extended = ToExtendedPath(directoryPath);
            if (!Directory.Exists(extended))
                return true;
            ClearReadOnlyRecursive(extended);
            Directory.Delete(extended, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ClearReadOnlyRecursive(string directory)
    {
        try
        {
            var dirAttrs = File.GetAttributes(directory);
            if ((dirAttrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(directory, dirAttrs & ~FileAttributes.ReadOnly);
        }
        catch
        {
            // Continue attempting to clear descendants.
        }
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            try
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    continue;
                if ((attrs & FileAttributes.Directory) != 0)
                    ClearReadOnlyRecursive(entry);
                else if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
            }
            catch
            {
                // Best effort so remaining siblings can still be cleaned up.
            }
        }
    }

    private static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + full[2..];
        return @"\\?\" + full;
    }

    public void Dispose()
    {
        if (_disposed || _detached || !_deleteOnDispose)
            return;
        _disposed = true;
        _ = TryDeleteRecursive(DirectoryPath);
    }
}
