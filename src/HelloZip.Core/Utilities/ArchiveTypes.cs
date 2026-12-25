using System.IO;

namespace HelloZip.Core.Utilities;

/// <summary>Archive extension recognition for the archive formats supported by HelloZip.</summary>
public static class ArchiveTypes
{
    private static readonly HashSet<string> Extensions = new(
        new[]
        {
            "001", "7z", "apfs", "arj", "avhdx", "b64", "br", "brotli", "bz2", "bzip2",
            "cab", "cb7", "cbr", "cbz", "cpio", "deb", "dmg", "esd", "fat", "gz", "gzip",
            "hfs", "hfsx", "iso", "jar", "lha", "liz", "lz", "lz4", "lz5", "lzh", "lzma",
            "lzma2", "lzma86", "ntfs", "nupkg", "ova", "rar", "rpm", "sfs", "squashfs",
            "tar", "taz", "tbr", "tbz", "tbz2", "tgz", "tliz", "tlz", "tlz4", "tlz5",
            "tpz", "txz", "tz", "tzst", "tzstd", "udf", "vdi", "vhd", "vhdx", "vmdk",
            "war", "wim", "xar", "xpi", "xz", "z", "zip", "zipx", "zst", "zstd",
        },
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Number of extensions recognized by this build (71). Unsupported NanaZip-only .asar,
    /// handler-managed split volumes (.r00/.swm/.z01), and non-archive binaries/documents
    /// (.exe/.dll/.msi/.doc/.docx/.chm/.swf/.flv etc.) are deliberately not registered here.
    /// </summary>
    public static int ExtensionCount => Extensions.Count;

    public static bool IsArchiveExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension))
            return false;
        return Extensions.Contains(extension.TrimStart('.'));
    }

    public static bool IsArchiveFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var name = Path.GetFileName(path);
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || dot + 1 >= name.Length)
            return false;
        return IsArchiveExtension(name[(dot + 1)..]);
    }

    public static bool IsArchiveFile(string? fullPath)
        => !string.IsNullOrWhiteSpace(fullPath) && !Directory.Exists(fullPath) && IsArchiveFileName(fullPath);
}
