namespace HelloZip.Core.Utilities;

/// <summary>Shared archive creation/extraction workflow helpers used by both WPF GUI and CLI.</summary>
public static class ArchiveWorkflowHelper
{
    private static readonly (string Suffix, string Format)[] CompoundOutputSuffixes =
    [
        (".tar.zst", "zstd"), (".tar.zstd", "zstd"), (".tar.gz", "gzip"),
        (".tar.gzip", "gzip"), (".tar.bz2", "bzip2"), (".tar.bzip2", "bzip2"),
        (".tar.xz", "xz"), (".tar.br", "brotli"), (".tar.brotli", "brotli"),
        (".tar.lz4", "lz4"), (".tar.lz5", "lz5"), (".tar.liz", "lizard"),
    ];

    /// <summary>Infers the target compression format from an output path, defaulting to 7z.</summary>
    public static string InferFormat(string outputPath)
    {
        var name = Path.GetFileName(outputPath ?? string.Empty).ToLowerInvariant();
        foreach (var (suffix, format) in CompoundOutputSuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal))
                return format;
        }
        return Path.GetExtension(name).TrimStart('.') switch
        {
            "7z" => "7z",
            "zip" or "zipx" => "zip",
            "tar" => "tar",
            "wim" => "wim",
            "zst" or "zstd" or "tzst" or "tzstd" => "zstd",
            "gz" or "gzip" or "tgz" or "tpz" => "gzip",
            "bz2" or "bzip2" or "tbz" or "tbz2" => "bzip2",
            "xz" or "txz" => "xz",
            "br" or "brotli" or "tbr" => "brotli",
            "lz4" or "tlz4" => "lz4",
            "lz5" or "tlz5" => "lz5",
            "liz" or "tliz" => "lizard",
            _ => "7z",
        };
    }

    /// <summary>
    /// Generates a collision-free sibling path using "stem (n).ext".
    /// When <paramref name="fallbackToGuid"/> is false, returns null after exhausting numbered slots.
    /// </summary>
    public static string? GetUniquePath(string destinationPath, int maxAttempts = 9999, bool fallbackToGuid = true)
    {
        var directory = Path.GetDirectoryName(destinationPath) ?? string.Empty;
        var name = Path.GetFileName(destinationPath);
        if (string.IsNullOrEmpty(name))
            return fallbackToGuid ? destinationPath + "." + Guid.NewGuid().ToString("N")[..8] : null;
        var stem = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrEmpty(stem))
            stem = "file";
        var extension = Path.GetExtension(name);
        for (var i = 1; i <= maxAttempts; i++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
        return fallbackToGuid ? destinationPath + "." + Guid.NewGuid().ToString("N")[..8] : null;
    }

    /// <summary>
    /// Optionally wraps inputs into a temporary .tar archive inside a private directory before running
    /// <paramref name="createFinal"/> for single-stream formats, ensuring best-effort cleanup afterwards.
    /// </summary>
    public static void RunWithOptionalTarWrap(
        IArchiveEngine engine,
        IReadOnlyList<string> inputs,
        string outputArchivePath,
        bool wrapWithTar,
        string tempParentDirectory,
        Action<IReadOnlyList<string>> createFinal,
        CreateArchiveOptions? tarOptions = null)
    {
        if (!wrapWithTar)
        {
            createFinal(inputs);
            return;
        }
        var stem = ArchivePathSplitter.StripKnownArchiveSuffix(Path.GetFileName(outputArchivePath));
        if (string.IsNullOrWhiteSpace(stem))
            stem = "archive";
        // R2-09: the temporary directory must never be created inside an input tree, otherwise
        // the engine's input scan picks the empty .hz-tar-* directory up as an archive member.
        var safeTempParent = ResolveSafeTarTempParent(tempParentDirectory, inputs);
        var tempTarDirectory = Path.Combine(
            safeTempParent,
            $".hz-tar-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(tempTarDirectory);
        try
        {
            var tempTarPath = Path.Combine(tempTarDirectory, stem + ".tar");
            engine.CreateArchive(inputs, tempTarPath, "tar", tarOptions);
            createFinal([tempTarPath]);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempTarDirectory))
                    Directory.Delete(tempTarDirectory, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of our private temp tar directory.
            }
        }
    }

    /// <summary>
    /// Chooses the parent directory for the private tar-wrap temp directory. The requested parent
    /// is used only when it lies outside every directory input tree. File inputs do not make
    /// their parent folder part of the archive scan, so a temp directory beside a single file
    /// cannot become a member. Otherwise the shared system temp root is used; if that
    /// root is itself inside an input tree, packaging cannot be done without polluting the
    /// archive, so a clear <see cref="InvalidOperationException"/> is thrown instead.
    /// </summary>
    private static string ResolveSafeTarTempParent(string? requestedParent, IReadOnlyList<string> inputs)
    {
        if (!string.IsNullOrWhiteSpace(requestedParent) && !IsInsideAnyInputTree(requestedParent, inputs))
            return requestedParent;
        var safeRoot = Path.Combine(Path.GetTempPath(), "HelloZip", "Tar");
        if (!IsInsideAnyInputTree(safeRoot, inputs))
            return safeRoot;
        throw new InvalidOperationException(
            "无法安全创建 tar 包装临时目录：临时目录 \"" + safeRoot + "\" 位于待压缩输入树内，继续操作会把临时目录写进归档。" +
            "请更改输出位置，或不要将包含系统临时目录的路径整体作为输入。");
    }

    private static bool IsInsideAnyInputTree(string? directory, IReadOnlyList<string> inputs)
    {
        var candidate = PathSafety.Normalize(directory);
        if (candidate is null)
            return true; // unusable path: never choose it as a temp parent
        foreach (var input in inputs)
        {
            if (string.IsNullOrWhiteSpace(input))
                continue;
            string full;
            try
            {
                full = Path.GetFullPath(input);
            }
            catch
            {
                continue;
            }
            // Only a directory input is scanned recursively. A regular-file input archives just
            // that file, so placing the private tar directory beside it cannot pollute the
            // archive; treating its parent as an input tree would unnecessarily reject files
            // under %TEMP% (or a drive root) whose fallback temp root is also below that parent.
            if (!Directory.Exists(full))
                continue;
            var treeRoot = Path.TrimEndingDirectorySeparator(full);
            if (PathSafety.IsSameOrDescendant(candidate, treeRoot))
                return true;
        }
        return false;
    }
}
