namespace HelloZip.Core.Utilities;

/// <summary>
/// Canonical metadata for one archive file-extension association supported by HelloZip.
/// Extension-to-ProgID mappings mirror <c>installer/Registry.wxi</c> and <see cref="ArchiveTypes"/>.
/// </summary>
public sealed record FileAssociationEntry(
    string Extension,
    string ProgId,
    string Description,
    string? IconFileName,
    bool IsCommon);

/// <summary>
/// Observed default-app state for a single extension.
/// </summary>
public readonly record struct FileAssociationStatus(
    bool IsAssociated,
    bool IsOverriddenByUserChoice,
    string? CurrentProgId);

/// <summary>
/// Single source of truth for all 71 archive extensions eligible for per-user file associations,
/// plus pure validation and status-evaluation helpers used by the Settings UI and tests.
/// </summary>
public static class FileAssociationCatalog
{
    public const string ProgIdPrefix = "HelloZip.Archive";
    public const string RegisteredAppName = "HelloZip";
    public const string CapabilitiesKeyPath = @"Software\HelloZip\Capabilities";

    private static readonly FileAssociationEntry[] AllEntries = BuildEntries();

    private static readonly Dictionary<string, FileAssociationEntry> ByExtension =
        AllEntries.ToDictionary(e => e.Extension, StringComparer.OrdinalIgnoreCase);

    /// <summary>All 71 supported archive extensions, ordered with common formats first then alphabetically.</summary>
    public static IReadOnlyList<FileAssociationEntry> Entries => AllEntries;

    /// <summary>Essential common archive extensions marked <see cref="FileAssociationEntry.IsCommon"/>.</summary>
    public static IReadOnlyList<string> CommonExtensions { get; } =
        AllEntries
            .Where(e => e.IsCommon)
            .Select(e => e.Extension)
            .ToArray();

    /// <summary>Distinct ProgID definitions required under <c>HKCU\Software\Classes</c>.</summary>
    public static IReadOnlyList<(string ProgId, string Description, string? IconFileName)> ProgIds { get; } =
        AllEntries
            .GroupBy(e => e.ProgId, StringComparer.Ordinal)
            .Select(g => (g.Key, g.First().Description, g.First().IconFileName))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToArray();

    public static FileAssociationEntry? FindByExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return null;
        return ByExtension.TryGetValue(extension.Trim().TrimStart('.'), out var entry) ? entry : null;
    }

    public static bool IsHelloZipProgId(string? progId)
    {
        if (string.IsNullOrWhiteSpace(progId))
            return false;
        return progId.Equals(ProgIdPrefix, StringComparison.OrdinalIgnoreCase) ||
               progId.StartsWith(ProgIdPrefix + ".", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Normalizes a caller-supplied list of extensions to deduplicated lowercase names without a
    /// leading dot, rejecting anything outside the canonical catalog.
    /// </summary>
    public static IReadOnlyList<string> NormalizeExtensions(IEnumerable<string>? extensions)
    {
        if (extensions is null)
            return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in extensions)
        {
            var entry = FindByExtension(raw);
            if (entry is not null && seen.Add(entry.Extension))
                result.Add(entry.Extension);
        }
        return result;
    }

    /// <summary>
    /// Pure status computation combining the read-only Windows <c>UserChoice</c> value (if any)
    /// with the <c>HKCU\Software\Classes\.ext</c> and <c>HKCR\.ext</c> default ProgIDs.
    /// </summary>
    public static FileAssociationStatus EvaluateStatus(
        string? userChoiceProgId,
        string? hkcuClassProgId,
        string? hkcrClassProgId)
    {
        if (!string.IsNullOrWhiteSpace(userChoiceProgId))
        {
            var ours = IsHelloZipProgId(userChoiceProgId);
            return new FileAssociationStatus(
                IsAssociated: ours,
                IsOverriddenByUserChoice: !ours,
                CurrentProgId: userChoiceProgId);
        }

        var effective = !string.IsNullOrWhiteSpace(hkcuClassProgId) ? hkcuClassProgId : hkcrClassProgId;
        return new FileAssociationStatus(
            IsAssociated: IsHelloZipProgId(effective),
            IsOverriddenByUserChoice: false,
            CurrentProgId: effective);
    }

    private static FileAssociationEntry[] BuildEntries()
    {
        var commonOrder = new[]
        {
            "7z", "zip", "rar", "tar", "gz", "tgz", "bz2", "tbz2", "xz", "txz",
            "zst", "tzst", "cab", "iso", "wim", "001", "br", "lz4", "lzma",
            "jar", "war", "dmg", "vhd", "vhdx", "zipx",
        };
        var commonRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < commonOrder.Length; i++)
            commonRank[commonOrder[i]] = i;

        static FileAssociationEntry Make(string ext, string progId, string description, string? iconFile, Dictionary<string, int> ranks)
            => new(ext, progId, description, iconFile, ranks.ContainsKey(ext));

        FileAssociationEntry[] raw =
        [
            Make("001", "HelloZip.Archive.split", "HelloZip Split Archive", "split.ico", commonRank),
            Make("7z", "HelloZip.Archive.7z", "HelloZip 7Z Archive", "7z.ico", commonRank),
            Make("apfs", "HelloZip.Archive.apfs", "HelloZip APFS Image", "apfs.ico", commonRank),
            Make("arj", "HelloZip.Archive.arj", "HelloZip ARJ Archive", "arj.ico", commonRank),
            Make("avhdx", "HelloZip.Archive.vhd", "HelloZip Virtual Disk Image", "vhd.ico", commonRank),
            Make("b64", "HelloZip.Archive", "HelloZip Archive", null, commonRank),
            Make("br", "HelloZip.Archive", "HelloZip Archive", null, commonRank),
            Make("brotli", "HelloZip.Archive", "HelloZip Archive", null, commonRank),
            Make("bz2", "HelloZip.Archive.bz2", "HelloZip BZ2 Archive", "bz2.ico", commonRank),
            Make("bzip2", "HelloZip.Archive.bz2", "HelloZip BZ2 Archive", "bz2.ico", commonRank),
            Make("cab", "HelloZip.Archive.cab", "HelloZip CAB Archive", "cab.ico", commonRank),
            Make("cb7", "HelloZip.Archive.7z", "HelloZip 7Z Archive", "7z.ico", commonRank),
            Make("cbr", "HelloZip.Archive.rar", "HelloZip RAR Archive", "rar.ico", commonRank),
            Make("cbz", "HelloZip.Archive.zip", "HelloZip ZIP Archive", "zip.ico", commonRank),
            Make("cpio", "HelloZip.Archive.cpio", "HelloZip CPIO Archive", "cpio.ico", commonRank),
            Make("deb", "HelloZip.Archive.deb", "HelloZip DEB Package", "deb.ico", commonRank),
            Make("dmg", "HelloZip.Archive.dmg", "HelloZip DMG Image", "dmg.ico", commonRank),
            Make("esd", "HelloZip.Archive.wim", "HelloZip WIM Image", "wim.ico", commonRank),
            Make("fat", "HelloZip.Archive.fat", "HelloZip FAT Image", "fat.ico", commonRank),
            Make("gz", "HelloZip.Archive.gz", "HelloZip GZ Archive", "gz.ico", commonRank),
            Make("gzip", "HelloZip.Archive.gz", "HelloZip GZ Archive", "gz.ico", commonRank),
            Make("hfs", "HelloZip.Archive.hfs", "HelloZip HFS Image", "hfs.ico", commonRank),
            Make("hfsx", "HelloZip.Archive.hfs", "HelloZip HFS Image", "hfs.ico", commonRank),
            Make("iso", "HelloZip.Archive.iso", "HelloZip ISO Image", "iso.ico", commonRank),
            Make("jar", "HelloZip.Archive.jar", "HelloZip JAR Archive", "jar.ico", commonRank),
            Make("lha", "HelloZip.Archive.lzh", "HelloZip LZH Archive", "lzh.ico", commonRank),
            Make("liz", "HelloZip.Archive", "HelloZip Archive", null, commonRank),
            Make("lz", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("lz4", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("lz5", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("lzh", "HelloZip.Archive.lzh", "HelloZip LZH Archive", "lzh.ico", commonRank),
            Make("lzma", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("lzma2", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("lzma86", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("ntfs", "HelloZip.Archive.ntfs", "HelloZip NTFS Image", "ntfs.ico", commonRank),
            Make("nupkg", "HelloZip.Archive.zip", "HelloZip ZIP Archive", "zip.ico", commonRank),
            Make("ova", "HelloZip.Archive.tar", "HelloZip TAR Archive", "tar.ico", commonRank),
            Make("rar", "HelloZip.Archive.rar", "HelloZip RAR Archive", "rar.ico", commonRank),
            Make("rpm", "HelloZip.Archive.rpm", "HelloZip RPM Package", "rpm.ico", commonRank),
            Make("sfs", "HelloZip.Archive.squashfs", "HelloZip SquashFS Image", "squashfs.ico", commonRank),
            Make("squashfs", "HelloZip.Archive.squashfs", "HelloZip SquashFS Image", "squashfs.ico", commonRank),
            Make("tar", "HelloZip.Archive.tar", "HelloZip TAR Archive", "tar.ico", commonRank),
            Make("taz", "HelloZip.Archive.z", "HelloZip Z Archive", "z.ico", commonRank),
            Make("tbr", "HelloZip.Archive", "HelloZip Archive", null, commonRank),
            Make("tbz", "HelloZip.Archive.bz2", "HelloZip BZ2 Archive", "bz2.ico", commonRank),
            Make("tbz2", "HelloZip.Archive.bz2", "HelloZip BZ2 Archive", "bz2.ico", commonRank),
            Make("tgz", "HelloZip.Archive.gz", "HelloZip GZ Archive", "gz.ico", commonRank),
            Make("tliz", "HelloZip.Archive", "HelloZip Archive", null, commonRank),
            Make("tlz", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("tlz4", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("tlz5", "HelloZip.Archive.lzma", "HelloZip LZMA Archive", "lzma.ico", commonRank),
            Make("tpz", "HelloZip.Archive.gz", "HelloZip GZ Archive", "gz.ico", commonRank),
            Make("txz", "HelloZip.Archive.xz", "HelloZip XZ Archive", "xz.ico", commonRank),
            Make("tz", "HelloZip.Archive.z", "HelloZip Z Archive", "z.ico", commonRank),
            Make("tzst", "HelloZip.Archive.zst", "HelloZip ZSTD Archive", "zst.ico", commonRank),
            Make("tzstd", "HelloZip.Archive.zst", "HelloZip ZSTD Archive", "zst.ico", commonRank),
            Make("udf", "HelloZip.Archive.iso", "HelloZip ISO Image", "iso.ico", commonRank),
            Make("vdi", "HelloZip.Archive.vhd", "HelloZip Virtual Disk Image", "vhd.ico", commonRank),
            Make("vhd", "HelloZip.Archive.vhd", "HelloZip Virtual Disk Image", "vhd.ico", commonRank),
            Make("vhdx", "HelloZip.Archive.vhd", "HelloZip Virtual Disk Image", "vhd.ico", commonRank),
            Make("vmdk", "HelloZip.Archive.vhd", "HelloZip Virtual Disk Image", "vhd.ico", commonRank),
            Make("war", "HelloZip.Archive.war", "HelloZip WAR Archive", "war.ico", commonRank),
            Make("wim", "HelloZip.Archive.wim", "HelloZip WIM Image", "wim.ico", commonRank),
            Make("xar", "HelloZip.Archive.xar", "HelloZip XAR Archive", "xar.ico", commonRank),
            Make("xpi", "HelloZip.Archive.jar", "HelloZip JAR Archive", "jar.ico", commonRank),
            Make("xz", "HelloZip.Archive.xz", "HelloZip XZ Archive", "xz.ico", commonRank),
            Make("z", "HelloZip.Archive.z", "HelloZip Z Archive", "z.ico", commonRank),
            Make("zip", "HelloZip.Archive.zip", "HelloZip ZIP Archive", "zip.ico", commonRank),
            Make("zipx", "HelloZip.Archive.zip", "HelloZip ZIP Archive", "zip.ico", commonRank),
            Make("zst", "HelloZip.Archive.zst", "HelloZip ZSTD Archive", "zst.ico", commonRank),
            Make("zstd", "HelloZip.Archive.zst", "HelloZip ZSTD Archive", "zst.ico", commonRank),
        ];

        return raw
            .OrderBy(e => commonRank.TryGetValue(e.Extension, out var rank) ? rank : int.MaxValue)
            .ThenBy(e => e.Extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
