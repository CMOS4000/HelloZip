namespace HelloZip.Core.Utilities;

/// <summary>Splits editable stem and fixed compound suffix (e.g. foo.tar.gz -> foo / .tar.gz).</summary>
public static class ArchivePathSplitter
{
    // Single authoritative table of every compound suffix and single-dot TAR alias
    // recognized by HelloZip, paired with its canonical compression format. Keeping
    // this mapping in one place ensures stem stripping, TAR-layer detection, and
    // output-extension format inference can never drift apart.
    internal static readonly (string Suffix, string Format)[] CompoundFormatEntries =
    [
        (".tar.gz", "gzip"), (".tar.gzip", "gzip"),
        (".tar.bz2", "bzip2"), (".tar.bzip2", "bzip2"),
        (".tar.xz", "xz"),
        (".tar.zst", "zstd"), (".tar.zstd", "zstd"),
        (".tar.lz", "lzip"), (".tar.lzma", "lzma"),
        (".tar.br", "brotli"), (".tar.brotli", "brotli"),
        (".tar.lz4", "lz4"), (".tar.lz5", "lz5"), (".tar.liz", "lizard"),
        (".tgz", "gzip"), (".tpz", "gzip"),
        (".tbz", "bzip2"), (".tbz2", "bzip2"),
        (".txz", "xz"),
        (".tzst", "zstd"), (".tzstd", "zstd"),
        (".taz", "compress"), (".tz", "compress"),
        (".tlz", "lzip"), (".tlz4", "lz4"), (".tlz5", "lz5"), (".tliz", "lizard"),
        (".tbr", "brotli"),
    ];

    /// <summary>
    /// Returns the canonical compression format implied by a recognized compound TAR suffix
    /// or single-dot TAR alias (e.g. ".tar.gz" -> "gzip", ".tz" -> "compress"), or null.
    /// </summary>
    public static string? TryGetCompoundFormat(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).TrimEnd('.', ' ');
        if (name.Length == 0)
            return null;
        foreach (var (suffix, format) in CompoundFormatEntries)
        {
            if (name.Length > suffix.Length &&
                name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return format;
        }
        return null;
    }

    /// <summary>
    /// True when the file name promises a TAR layer inside a single-stream codec: either an
    /// explicit ".tar" / ".tar.&lt;ext&gt;" or a traditional alias such as ".tgz", ".tzst",
    /// ".tbz2" or ".txz". This is the single rule shared by the CLI's tar-wrap decision and the
    /// splitter's compound-suffix table; callers still decide whether the chosen format is a
    /// stream codec that needs wrapping.
    /// </summary>
    public static bool RequestsTarLayer(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).TrimEnd('.', ' ');
        if (name.Length == 0)
            return false;
        if (name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            return true;
        return TryGetCompoundFormat(name) is not null;
    }

    /// <summary>
    /// True when <paramref name="entries"/> contains exactly one non-directory <c>.tar</c> entry
    /// whose declared size is within <paramref name="maxBytes"/> (0 disables the extra size cap),
    /// making it eligible for safe two-stage one-step TAR extraction.
    /// </summary>
    public static bool TryGetSingleInnerTarEntry(
        string? archivePath,
        IReadOnlyList<EntryInfo> entries,
        ulong maxBytes,
        out EntryInfo? innerTar)
    {
        innerTar = null;
        if (TryGetCompoundFormat(archivePath) is null)
            return false;
        if (entries.Count != 1)
            return false;
        var candidate = entries[0];
        if (candidate.IsDirectory)
            return false;
        var relative = candidate.RelativePath.Replace('\\', '/');
        while (relative.StartsWith("./", StringComparison.Ordinal))
            relative = relative[2..];
        relative = relative.TrimStart('/');
        if (relative.Length == 0 || relative.Contains('/') ||
            relative.EndsWith('.') || relative.EndsWith(' '))
            return false;
        var ext = Path.GetExtension(relative);
        if (!string.Equals(ext, ".tar", StringComparison.OrdinalIgnoreCase))
            return false;
        if (maxBytes > 0 && candidate.Size > maxBytes)
            return false;
        innerTar = candidate;
        return true;
    }

    public static (string Stem, string Suffix) Split(string fileName, string defaultSuffix = ".7z")
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name))
            return (string.Empty, defaultSuffix);

        foreach (var (compound, _) in CompoundFormatEntries)
        {
            if (name.Length > compound.Length &&
                name.EndsWith(compound, StringComparison.OrdinalIgnoreCase))
                return (name[..^compound.Length], name[^compound.Length..]);
        }

        var dot = name.LastIndexOf('.');
        if (dot > 0 && dot + 1 < name.Length)
            return (name[..dot], name[dot..]);
        return (name, defaultSuffix);
    }

    /// <summary>Strips only a recognized archive suffix, preserving dotted file stems like my.project.v1.</summary>
    public static string StripKnownArchiveSuffix(string fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        foreach (var (compound, _) in CompoundFormatEntries)
        {
            if (name.Length > compound.Length &&
                name.EndsWith(compound, StringComparison.OrdinalIgnoreCase))
                return name[..^compound.Length];
        }
        var dot = name.LastIndexOf('.');
        if (dot > 0 && dot + 1 < name.Length && ArchiveTypes.IsArchiveExtension(name[(dot + 1)..]))
            return name[..dot];
        return name;
    }
}
