using System.Globalization;

namespace HelloZip.Core.Utilities;

/// <summary>Pure display formatters for extended archive-entry metadata columns.</summary>
public static class ArchiveEntryFormatter
{
    private const uint AttrReadOnly = 0x01;
    private const uint AttrHidden = 0x02;
    private const uint AttrSystem = 0x04;
    private const uint AttrDirectory = 0x10;
    private const uint AttrArchive = 0x20;

    /// <summary>
    /// Formats compression ratio (<c>packed / size</c>) as a percentage string. Returns empty for
    /// directories, zero-byte files, or solid entries where the backend reports <c>packed == 0</c>.
    /// </summary>
    public static string FormatRatio(ulong size, ulong packedSize, bool isDirectory)
    {
        if (isDirectory || size == 0 || packedSize == 0)
            return string.Empty;
        var percent = Math.Clamp(packedSize * 100.0 / size, 0.0, 999.9);
        return percent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    public static string FormatCrc32(uint crc32, bool crcDefined)
        => crcDefined ? crc32.ToString("X8", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>Formats common DOS/Windows attribute flags as a compact <c>DRHSA</c> string.</summary>
    public static string FormatAttributes(uint attributes, bool isDirectory)
    {
        if (attributes == 0 && !isDirectory)
            return string.Empty;
        Span<char> buffer = stackalloc char[5];
        var len = 0;
        if (isDirectory || (attributes & AttrDirectory) != 0) buffer[len++] = 'D';
        if ((attributes & AttrReadOnly) != 0) buffer[len++] = 'R';
        if ((attributes & AttrHidden) != 0) buffer[len++] = 'H';
        if ((attributes & AttrSystem) != 0) buffer[len++] = 'S';
        if ((attributes & AttrArchive) != 0) buffer[len++] = 'A';
        return len == 0 ? string.Empty : new string(buffer[..len]);
    }
}
