namespace HelloZip.Core.Utilities;

/// <summary>Splits editable stem and fixed compound suffix (e.g. foo.tar.gz -> foo / .tar.gz).</summary>
public static class ArchivePathSplitter
{
    private static readonly string[] CompoundSuffixes =
    [
        ".tar.gz", ".tar.gzip", ".tar.bz2", ".tar.bzip2", ".tar.xz",
        ".tar.zst", ".tar.zstd", ".tar.lz", ".tar.lzma",
        ".tar.br", ".tar.brotli", ".tar.lz4", ".tar.lz5", ".tar.liz",
    ];

    public static (string Stem, string Suffix) Split(string fileName, string defaultSuffix = ".7z")
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name))
            return (string.Empty, defaultSuffix);

        foreach (var compound in CompoundSuffixes)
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
        foreach (var compound in CompoundSuffixes)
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
