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
        var tempTarDirectory = Path.Combine(
            tempParentDirectory,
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
}
