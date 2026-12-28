using System.Buffers.Binary;

namespace HelloZip.Cli.Tests;

/// <summary>Single-entry legacy ZIP builder with raw code-page name bytes (no UTF-8 flag).</summary>
internal static class LegacyZipFixture
{
    public static readonly byte[] GbkChinese = [0xD6, 0xD0, 0xCE, 0xC4, 0x2E, 0x74, 0x78, 0x74];
    public static readonly byte[] Big5Chinese = [0xA4, 0xA4, 0xA4, 0xE5, 0x2E, 0x74, 0x78, 0x74];
    public static readonly byte[] ShiftJisJapanese = [0x93, 0xFA, 0x96, 0x7B, 0x8C, 0xEA, 0x2E, 0x74, 0x78, 0x74];
    public static readonly byte[] EucKrKorean = [0xC7, 0xD1, 0xB1, 0xDB, 0x2E, 0x74, 0x78, 0x74];
    public static readonly byte[] Cp437Cafe = [0x63, 0x61, 0x66, 0x82, 0x2E, 0x74, 0x78, 0x74];
    public static readonly byte[] Cp1252Cafe = [0x63, 0x61, 0x66, 0xE9, 0x2E, 0x74, 0x78, 0x74];
    public static readonly byte[] Utf8Chinese = [0xE4, 0xB8, 0xAD, 0xE6, 0x96, 0x87, 0x2E, 0x74, 0x78, 0x74];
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

    public static byte[] BuildSingleEntry(
        byte[] nameBytes, byte[] content, int hostOs = 0, ushort flags = 0)
    {
        var crc = Crc32(content);
        var localSize = 30 + nameBytes.Length + content.Length;
        var centralSize = 46 + nameBytes.Length;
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
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        nameBytes.CopyTo(span[p..]); p += nameBytes.Length;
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
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(span[p..], 0); p += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0); p += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span[p..], 0); p += 4;
        nameBytes.CopyTo(span[p..]); p += nameBytes.Length;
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
