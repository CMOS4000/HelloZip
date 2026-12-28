using System.Buffers.Binary;

namespace HelloZip.Cli.Tests;

/// <summary>
/// Builds tiny single-entry Store ZIP files with raw legacy name bytes (no UTF-8 flag),
/// avoiding System.IO.Compression's automatic UTF-8 name handling and external code page packages.
/// Mirrors tests/HelloZip.Engine.Tests/LegacyZipFixture.cs so CLI tests reuse the Engine fixtures.
/// </summary>
internal static class LegacyZipFixture
{
    public static readonly byte[] GbkChinese = [0xD6, 0xD0, 0xCE, 0xC4, 0x2E, 0x74, 0x78, 0x74]; // 中文.txt (936)
    public static readonly byte[] Big5Chinese = [0xA4, 0xA4, 0xA4, 0xE5, 0x2E, 0x74, 0x78, 0x74]; // 中文.txt (950)
    public static readonly byte[] ShiftJisJapanese = [0x93, 0xFA, 0x96, 0x7B, 0x8C, 0xEA, 0x2E, 0x74, 0x78, 0x74]; // 日本語.txt (932)
    public static readonly byte[] EucKrKorean = [0xC7, 0xD1, 0xB1, 0xDB, 0x2E, 0x74, 0x78, 0x74]; // 한글.txt (949)
    public static readonly byte[] Cp437Cafe = [0x63, 0x61, 0x66, 0x82, 0x2E, 0x74, 0x78, 0x74]; // café.txt (437)
    public static readonly byte[] Cp1252Cafe = [0x63, 0x61, 0x66, 0xE9, 0x2E, 0x74, 0x78, 0x74]; // café.txt (1252)
    public static readonly byte[] Utf8Chinese = [0xE4, 0xB8, 0xAD, 0xE6, 0x96, 0x87, 0x2E, 0x74, 0x78, 0x74]; // 中文.txt (65001)
    public static readonly byte[] LegacyContent = System.Text.Encoding.ASCII.GetBytes("legacy-content");

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    public static byte[] BuildUnicodePathExtra(byte[] legacyNameBytes, byte[] utf8NameBytes, bool corruptCrc = false)
    {
        var crc = Crc32(legacyNameBytes);
        if (corruptCrc) crc ^= 0xFFFFFFFFu;
        var extra = new byte[4 + 5 + utf8NameBytes.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(0), 0x7075);
        BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(2), (ushort)(5 + utf8NameBytes.Length));
        extra[4] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(5), crc);
        utf8NameBytes.CopyTo(extra, 9);
        return extra;
    }

    public static byte[] BuildSingleEntry(
        byte[] nameBytes, byte[] content, int hostOs = 0 /*FAT*/, ushort flags = 0,
        byte[]? localExtra = null, byte[]? centralExtra = null)
    {
        var crc = Crc32(content);
        var localExtraBytes = localExtra ?? [];
        var centralExtraBytes = centralExtra ?? [];
        var localSize = 30 + nameBytes.Length + localExtraBytes.Length + content.Length;
        var centralSize = 46 + nameBytes.Length + centralExtraBytes.Length;
        var result = new byte[localSize + centralSize + 22];
        var span = result.AsSpan();
        var p = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0x04034B50u); p += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 20); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], flags); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0x0021); p += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], crc); p += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], (uint)content.Length); p += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], (uint)content.Length); p += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], (ushort)nameBytes.Length); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], (ushort)localExtraBytes.Length); p += 2;
        nameBytes.CopyTo(span[p..]); p += nameBytes.Length;
        localExtraBytes.CopyTo(span[p..]); p += localExtraBytes.Length;
        content.CopyTo(span[p..]); p += content.Length;
        var centralOffset = p;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0x02014B50u); p += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], (ushort)((hostOs << 8) | 20)); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 20); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], flags); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0x0021); p += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], crc); p += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], (uint)content.Length); p += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], (uint)content.Length); p += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], (ushort)nameBytes.Length); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], (ushort)centralExtraBytes.Length); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0); p += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0); p += 4;
        nameBytes.CopyTo(span[p..]); p += nameBytes.Length;
        centralExtraBytes.CopyTo(span[p..]); p += centralExtraBytes.Length;
        var centralSizeActual = p - centralOffset;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0x06054B50u); p += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 1); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 1); p += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], (uint)centralSizeActual); p += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], (uint)centralOffset); p += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0);
        return result;
    }
}
