using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace HelloZip.Core.Utilities;

public enum HashKind
{
    Crc32,
    Crc64,
    Sha1,
    Sha256,
    XxHash64,
    Blake3,
}

public sealed record HashResult(string Algorithm, string Hex);

public static class FileHasher
{
    public static HashResult ComputeFile(string path, HashKind kind, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1 << 20, FileOptions.SequentialScan);
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var before))
            throw new IOException("无法读取文件信息以校验哈希计算期间的一致性，请重试。");
        var value = Compute(stream, kind, cancellationToken);
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var after))
            throw new IOException("无法确认文件在计算哈希期间是否被修改，请重试。");
        var unchanged =
            before.FileSizeHigh == after.FileSizeHigh &&
            before.FileSizeLow == after.FileSizeLow &&
            before.CreationTime.dwHighDateTime == after.CreationTime.dwHighDateTime &&
            before.CreationTime.dwLowDateTime == after.CreationTime.dwLowDateTime &&
            before.LastWriteTime.dwHighDateTime == after.LastWriteTime.dwHighDateTime &&
            before.LastWriteTime.dwLowDateTime == after.LastWriteTime.dwLowDateTime;
        if (!unchanged)
            throw new IOException("文件在计算哈希期间被修改，结果不可靠，请重试。");
        return new HashResult(kind.ToString(), value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    public static string Compute(Stream stream, HashKind kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        uint crc32 = 0xFFFFFFFFu;
        ulong crc64 = ulong.MaxValue;
        var xxHash = new XxHash64Streaming();
        var blake3 = new Blake3Hasher();
        using var incremental = kind switch
        {
            HashKind.Sha1 => IncrementalHash.CreateHash(HashAlgorithmName.SHA1),
            HashKind.Sha256 => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
            _ => null,
        };
        var buffer = new byte[1 << 20];
        cancellationToken.ThrowIfCancellationRequested();
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var span = buffer.AsSpan(0, read);
            switch (kind)
            {
                case HashKind.Sha1:
                case HashKind.Sha256:
                    incremental!.AppendData(buffer, 0, read);
                    break;
                case HashKind.Crc32:
                    foreach (var b in span)
                        crc32 = (crc32 >> 8) ^ Crc32Table[(crc32 ^ b) & 0xFF];
                    break;
                case HashKind.Crc64:
                    foreach (var b in span)
                        crc64 = (crc64 >> 8) ^ Crc64Table[(crc64 ^ b) & 0xFF];
                    break;
                case HashKind.XxHash64:
                    xxHash.Update(span);
                    break;
                case HashKind.Blake3:
                    blake3.Update(span);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        return kind switch
        {
            HashKind.Crc32 => (crc32 ^ 0xFFFFFFFFu).ToString("x8", CultureInfo.InvariantCulture),
            HashKind.Crc64 => (crc64 ^ ulong.MaxValue).ToString("x16", CultureInfo.InvariantCulture),
            HashKind.Sha1 or HashKind.Sha256 => Convert.ToHexString(incremental!.GetHashAndReset()).ToLowerInvariant(),
            HashKind.XxHash64 => xxHash.Finish().ToString("x16", CultureInfo.InvariantCulture),
            HashKind.Blake3 => Convert.ToHexString(blake3.Finalize(32)).ToLowerInvariant(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private static readonly ulong[] Crc64Table = BuildCrc64Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? (value >> 1) ^ 0xEDB88320u : value >> 1;
            table[i] = value;
        }
        return table;
    }

    private static ulong[] BuildCrc64Table()
    {
        var table = new ulong[256];
        for (ulong i = 0; i < (ulong)table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? (value >> 1) ^ 0xC96C5795D7870F42ul : value >> 1;
            table[i] = value;
        }
        return table;
    }
}

/// <summary>Streaming xxHash64 (seed 0) with the standard avalanche finalizer.</summary>
internal sealed class XxHash64Streaming
{
    private const ulong Prime1 = 11400714785074694791ul;
    private const ulong Prime2 = 14029467366897019727ul;
    private const ulong Prime3 = 1609587929392839161ul;
    private const ulong Prime4 = 9650029242287828579ul;
    private const ulong Prime5 = 2870177450012600261ul;

    private readonly byte[] _buffer = new byte[32];
    private int _bufferLength;
    private ulong _totalLength;
    private ulong _v1 = unchecked(Prime1 + Prime2);
    private ulong _v2 = Prime2;
    private ulong _v3;
    private ulong _v4 = unchecked(0ul - Prime1);

    public void Update(ReadOnlySpan<byte> data)
    {
        _totalLength += (ulong)data.Length;
        if (_bufferLength > 0)
        {
            var needed = 32 - _bufferLength;
            if (data.Length < needed)
            {
                data.CopyTo(_buffer.AsSpan(_bufferLength));
                _bufferLength += data.Length;
                return;
            }
            data[..needed].CopyTo(_buffer.AsSpan(_bufferLength));
            ProcessBlock(_buffer);
            _bufferLength = 0;
            data = data[needed..];
        }
        while (data.Length >= 32)
        {
            ProcessBlock(data[..32]);
            data = data[32..];
        }
        if (!data.IsEmpty)
        {
            data.CopyTo(_buffer);
            _bufferLength = data.Length;
        }
    }

    public ulong Finish()
    {
        ulong hash;
        if (_totalLength >= 32)
        {
            hash = RotateLeft(_v1, 1) + RotateLeft(_v2, 7) + RotateLeft(_v3, 12) + RotateLeft(_v4, 18);
            hash = MergeRound(hash, _v1);
            hash = MergeRound(hash, _v2);
            hash = MergeRound(hash, _v3);
            hash = MergeRound(hash, _v4);
        }
        else
        {
            hash = Prime5;
        }
        hash += _totalLength;

        var data = _buffer.AsSpan(0, _bufferLength);
        while (data.Length >= 8)
        {
            hash ^= Round(0, BinaryPrimitives.ReadUInt64LittleEndian(data));
            hash = RotateLeft(hash, 27) * Prime1 + Prime4;
            data = data[8..];
        }
        if (data.Length >= 4)
        {
            hash ^= (ulong)BinaryPrimitives.ReadUInt32LittleEndian(data) * Prime1;
            hash = RotateLeft(hash, 23) * Prime2 + Prime3;
            data = data[4..];
        }
        foreach (var b in data)
        {
            hash ^= b * Prime5;
            hash = RotateLeft(hash, 11) * Prime1;
        }
        hash ^= hash >> 33;
        hash *= Prime2;
        hash ^= hash >> 29;
        hash *= Prime3;
        hash ^= hash >> 32;
        return hash;
    }

    private void ProcessBlock(ReadOnlySpan<byte> block)
    {
        _v1 = Round(_v1, BinaryPrimitives.ReadUInt64LittleEndian(block));
        _v2 = Round(_v2, BinaryPrimitives.ReadUInt64LittleEndian(block[8..]));
        _v3 = Round(_v3, BinaryPrimitives.ReadUInt64LittleEndian(block[16..]));
        _v4 = Round(_v4, BinaryPrimitives.ReadUInt64LittleEndian(block[24..]));
    }

    private static ulong Round(ulong accumulator, ulong input)
    {
        accumulator += input * Prime2;
        accumulator = RotateLeft(accumulator, 31);
        return accumulator * Prime1;
    }

    private static ulong MergeRound(ulong accumulator, ulong value)
    {
        accumulator ^= Round(0, value);
        return accumulator * Prime1 + Prime4;
    }

    private static ulong RotateLeft(ulong value, int bits) => (value << bits) | (value >> (64 - bits));
}
