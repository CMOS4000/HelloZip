namespace HelloZip.Core.Utilities;

/// <summary>
/// Single source of truth for legacy ZIP file name code pages (number/name mapping only;
/// no Encoding.CodePages dependency and no conversion). The seven non-zero values must stay in
/// sync with engine_open.cpp::IsSupportedZipCodePage.
/// </summary>
public static class ZipEncodingCatalog
{
    public const uint Auto = 0;

    public sealed record Entry(uint CodePage, string CanonicalName, IReadOnlyList<string> Aliases);

    /// <summary>Order is also the UI order: Auto, UTF-8, GBK, Shift-JIS, Big5, EUC-KR, CP437, Windows-1252.</summary>
    public static IReadOnlyList<Entry> Entries { get; } =
    [
        new(Auto, "auto", ["auto", "default", "0"]),
        new(65001, "utf-8", ["utf-8", "utf8", "65001"]),
        new(936, "gbk", ["gbk", "gb2312", "cp936", "936"]),
        new(932, "shift-jis", ["shift-jis", "shift_jis", "sjis", "cp932", "932"]),
        new(950, "big5", ["big5", "cp950", "950"]),
        new(949, "euc-kr", ["euc-kr", "euckr", "cp949", "949"]),
        new(437, "cp437", ["cp437", "ibm437", "oem", "437"]),
        new(1252, "windows-1252", ["windows-1252", "cp1252", "1252"]),
    ];

    public static bool IsSupported(uint codePage) => codePage == Auto || Entries.Any(e => e.CodePage == codePage);

    /// <summary>Trims and matches aliases case-insensitively; numeric values must be in the table.</summary>
    public static bool TryParse(string? value, out uint codePage)
    {
        codePage = Auto;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var trimmed = value.Trim();
        foreach (var entry in Entries)
        {
            if (entry.Aliases.Any(alias => string.Equals(alias, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                codePage = entry.CodePage;
                return true;
            }
        }
        if (trimmed.All(char.IsAsciiDigit) &&
            uint.TryParse(trimmed, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var numeric))
        {
            foreach (var entry in Entries)
            {
                if (entry.CodePage == numeric)
                {
                    codePage = numeric;
                    return true;
                }
            }
        }
        return false;
    }

    public static string CanonicalName(uint codePage)
        => Entries.FirstOrDefault(e => e.CodePage == codePage)?.CanonicalName ?? "auto";
}
