using System.Buffers;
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
    Md5,
    Sha512,
}

public sealed record HashResult(string Algorithm, string Hex);

/// <summary>Progress snapshot for file hashing (bytes processed / total file bytes).</summary>
public sealed record HashProgress(long BytesProcessed, long TotalBytes);

public static class FileHasher
{
    public static HashResult ComputeFile(string path, HashKind kind, CancellationToken cancellationToken = default)
        => ComputeFile(path, new[] { kind }, progress: null, cancellationToken)[0];

    /// <summary>
    /// Computes every selected algorithm in a single read pass over the file and reports throttled
    /// byte progress. The file's size and timestamps are read before and after hashing and compared;
    /// a mismatch throws <see cref="IOException"/> before the final 100% progress or any digest is
    /// reported. This comparison is a best-effort consistency check, not a guarantee: an in-place
    /// rewrite that keeps the same size and timestamps (for example on FAT with coarse timestamps),
    /// or a path replaced by a different file, cannot be detected. Cancellation is observed after
    /// the last read, after the final progress callback and before any digest is produced.
    /// </summary>
    public static IReadOnlyList<HashResult> ComputeFile(
        string path, IReadOnlyList<HashKind> kinds, IProgress<HashProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(kinds);
        if (kinds.Count == 0)
            throw new ArgumentException("At least one hash algorithm is required.", nameof(kinds));
        var selected = new List<HashKind>(kinds.Count);
        foreach (var kind in kinds)
        {
            if (!Enum.IsDefined(kind))
                throw new ArgumentOutOfRangeException(nameof(kinds), kind, "Unknown hash algorithm.");
            if (!selected.Contains(kind))
                selected.Add(kind);
        }

        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1 << 20, FileOptions.SequentialScan);
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var before))
            throw new IOException(CoreText.L(
                "无法读取文件信息以校验哈希计算期间的一致性，请重试。",
                "Could not read file information to verify consistency during hashing; please retry."));
        var totalBytes = (long)(((ulong)before.FileSizeHigh << 32) | before.FileSizeLow);
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new HashProgress(0, totalBytes));
        cancellationToken.ThrowIfCancellationRequested();
        using var engine = new HashEngine(selected);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        long processed = 0;
        long lastReportTick = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                engine.Update(buffer.AsSpan(0, read));
                processed += read;
                if (progress is not null)
                {
                    var now = Environment.TickCount64;
                    // Do not report 100% from inside the read loop: the completion snapshot is
                    // reported only after the after-hash consistency check has succeeded.
                    if (now - lastReportTick >= 100 && processed < totalBytes)
                    {
                        lastReportTick = now;
                        progress.Report(new HashProgress(processed, totalBytes));
                        // A synchronous progress handler may cancel while the last block has
                        // already been read; observe it before the loop can exit.
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
            }
            // The loop exits after its final Read; there is no next loop-head cancellation check,
            // so a cancellation requested while hashing the last block must be observed here.
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var after))
            throw new IOException(CoreText.L(
                "无法确认文件在计算哈希期间是否被修改，请重试。",
                "Could not confirm whether the file changed while hashing; please retry."));
        var unchanged =
            before.FileSizeHigh == after.FileSizeHigh &&
            before.FileSizeLow == after.FileSizeLow &&
            before.CreationTime.dwHighDateTime == after.CreationTime.dwHighDateTime &&
            before.CreationTime.dwLowDateTime == after.CreationTime.dwLowDateTime &&
            before.LastWriteTime.dwHighDateTime == after.LastWriteTime.dwHighDateTime &&
            before.LastWriteTime.dwLowDateTime == after.LastWriteTime.dwLowDateTime;
        if (!unchanged)
            throw new IOException(CoreText.L(
                "文件在计算哈希期间被修改，结果不可靠，请重试。",
                "The file was modified while hashing; the result is unreliable, please retry."));
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new HashProgress(processed, totalBytes));
        // The final progress callback itself may cancel: observe that before producing a digest.
        cancellationToken.ThrowIfCancellationRequested();
        var results = new List<HashResult>(selected.Count);
        foreach (var kind in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(new HashResult(kind.ToString(), engine.Finish(kind)));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return results;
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
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        using var engine = new HashEngine(new[] { kind });
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                engine.Update(buffer.AsSpan(0, read));
            }
            // Observe cancellation requested while/after the last block was read, before Finish.
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return engine.Finish(kind);
    }

    /// <summary>Streaming state for the selected algorithms; one buffer feeds every hasher.</summary>
    private sealed class HashEngine : IDisposable
    {
        private readonly bool _crc32;
        private readonly bool _crc64;
        private readonly bool _sha1;
        private readonly bool _sha256;
        private readonly bool _md5;
        private readonly bool _sha512;
        private readonly bool _xxHash64;
        private readonly bool _blake3;
        private uint _crc32Value = 0xFFFFFFFFu;
        private ulong _crc64Value = ulong.MaxValue;
        private readonly IncrementalHash? _sha1Hash;
        private readonly IncrementalHash? _sha256Hash;
        private readonly IncrementalHash? _md5Hash;
        private readonly IncrementalHash? _sha512Hash;
        private readonly XxHash64Streaming? _xxHash;
        private readonly Blake3Hasher? _blake3Hasher;

        public HashEngine(IReadOnlyList<HashKind> kinds)
        {
            foreach (var kind in kinds)
            {
                switch (kind)
                {
                    case HashKind.Crc32:
                        _crc32 = true;
                        break;
                    case HashKind.Crc64:
                        _crc64 = true;
                        break;
                    case HashKind.Sha1:
                        _sha1 = true;
                        _sha1Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                        break;
                    case HashKind.Sha256:
                        _sha256 = true;
                        _sha256Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        break;
                    case HashKind.Md5:
                        _md5 = true;
                        _md5Hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                        break;
                    case HashKind.Sha512:
                        _sha512 = true;
                        _sha512Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
                        break;
                    case HashKind.XxHash64:
                        _xxHash64 = true;
                        _xxHash = new XxHash64Streaming();
                        break;
                    case HashKind.Blake3:
                        _blake3 = true;
                        _blake3Hasher = new Blake3Hasher();
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(kinds));
                }
            }
        }

        public void Update(ReadOnlySpan<byte> data)
        {
            if (_sha1)
                _sha1Hash!.AppendData(data);
            if (_sha256)
                _sha256Hash!.AppendData(data);
            if (_md5)
                _md5Hash!.AppendData(data);
            if (_sha512)
                _sha512Hash!.AppendData(data);
            if (_crc32)
                _crc32Value = UpdateCrc32(_crc32Value, data);
            if (_crc64)
                _crc64Value = UpdateCrc64(_crc64Value, data);
            if (_xxHash64)
                _xxHash!.Update(data);
            if (_blake3)
                _blake3Hasher!.Update(data);
        }

        public string Finish(HashKind kind) => kind switch
        {
            HashKind.Crc32 => (_crc32Value ^ 0xFFFFFFFFu).ToString("x8", CultureInfo.InvariantCulture),
            HashKind.Crc64 => (_crc64Value ^ ulong.MaxValue).ToString("x16", CultureInfo.InvariantCulture),
            HashKind.Sha1 => Convert.ToHexString(_sha1Hash!.GetHashAndReset()).ToLowerInvariant(),
            HashKind.Sha256 => Convert.ToHexString(_sha256Hash!.GetHashAndReset()).ToLowerInvariant(),
            HashKind.Md5 => Convert.ToHexString(_md5Hash!.GetHashAndReset()).ToLowerInvariant(),
            HashKind.Sha512 => Convert.ToHexString(_sha512Hash!.GetHashAndReset()).ToLowerInvariant(),
            HashKind.XxHash64 => _xxHash!.Finish().ToString("x16", CultureInfo.InvariantCulture),
            HashKind.Blake3 => Convert.ToHexString(_blake3Hasher!.Finalize(32)).ToLowerInvariant(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        public void Dispose()
        {
            _sha1Hash?.Dispose();
            _sha256Hash?.Dispose();
            _md5Hash?.Dispose();
            _sha512Hash?.Dispose();
        }
    }

    // Slicing-by-8 tables for the reflected CRC32/CRC64 polynomials used by the original
    // byte-at-a-time loops. Eight bytes are consumed per iteration; results are identical.
    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        var tables = Crc32Slices;
        while (data.Length >= 8)
        {
            crc ^= BinaryPrimitives.ReadUInt32LittleEndian(data);
            crc = tables[7][crc & 0xFF] ^
                  tables[6][(crc >> 8) & 0xFF] ^
                  tables[5][(crc >> 16) & 0xFF] ^
                  tables[4][(crc >> 24) & 0xFF] ^
                  tables[3][data[4]] ^
                  tables[2][data[5]] ^
                  tables[1][data[6]] ^
                  tables[0][data[7]];
            data = data[8..];
        }
        foreach (var b in data)
            crc = (crc >> 8) ^ tables[0][(crc ^ b) & 0xFF];
        return crc;
    }

    private static ulong UpdateCrc64(ulong crc, ReadOnlySpan<byte> data)
    {
        var tables = Crc64Slices;
        while (data.Length >= 8)
        {
            crc ^= BinaryPrimitives.ReadUInt64LittleEndian(data);
            crc = tables[7][crc & 0xFF] ^
                  tables[6][(crc >> 8) & 0xFF] ^
                  tables[5][(crc >> 16) & 0xFF] ^
                  tables[4][(crc >> 24) & 0xFF] ^
                  tables[3][(crc >> 32) & 0xFF] ^
                  tables[2][(crc >> 40) & 0xFF] ^
                  tables[1][(crc >> 48) & 0xFF] ^
                  tables[0][(crc >> 56) & 0xFF];
            data = data[8..];
        }
        foreach (var b in data)
            crc = (crc >> 8) ^ tables[0][(crc ^ b) & 0xFF];
        return crc;
    }

    private static readonly uint[][] Crc32Slices = BuildCrc32Slices();
    private static readonly ulong[][] Crc64Slices = BuildCrc64Slices();

    private static uint[][] BuildCrc32Slices()
    {
        var tables = new uint[8][];
        var table0 = new uint[256];
        for (uint i = 0; i < table0.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? (value >> 1) ^ 0xEDB88320u : value >> 1;
            table0[i] = value;
        }
        tables[0] = table0;
        for (var slice = 1; slice < tables.Length; slice++)
        {
            var previous = tables[slice - 1];
            var table = new uint[256];
            for (var i = 0; i < table.Length; i++)
            {
                var value = previous[i];
                table[i] = (value >> 8) ^ table0[value & 0xFF];
            }
            tables[slice] = table;
        }
        return tables;
    }

    private static ulong[][] BuildCrc64Slices()
    {
        var tables = new ulong[8][];
        var table0 = new ulong[256];
        for (ulong i = 0; i < (ulong)table0.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? (value >> 1) ^ 0xC96C5795D7870F42ul : value >> 1;
            table0[i] = value;
        }
        tables[0] = table0;
        for (var slice = 1; slice < tables.Length; slice++)
        {
            var previous = tables[slice - 1];
            var table = new ulong[256];
            for (var i = 0; i < table.Length; i++)
            {
                var value = previous[i];
                table[i] = (value >> 8) ^ table0[value & 0xFF];
            }
            tables[slice] = table;
        }
        return tables;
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
