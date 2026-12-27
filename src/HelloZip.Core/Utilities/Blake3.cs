using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace HelloZip.Core.Utilities;

/// <summary>Minimal unkeyed BLAKE3 implementation (32-byte default output, streaming input).</summary>
public sealed class Blake3Hasher
{
    private const int ChunkSize = 1024;
    private const int BlockSize = 64;
    private const uint ChunkStart = 1;
    private const uint ChunkEnd = 2;
    private const uint Parent = 4;
    private const uint Root = 8;

    private static readonly uint[] Iv =
    [
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
        0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
    ];

    private static readonly byte[] MessagePermutation = [2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8];

    // All buffers are owned for the lifetime of the hasher so streaming multi-gigabyte
    // files produces no per-block or per-chunk heap allocations.
    private readonly byte[] _block = new byte[BlockSize];
    private readonly uint[] _cv = new uint[8];
    private readonly uint[] _cvStack = new uint[54 * 8];
    private int _cvStackDepth;
    private int _blockLength;
    private int _blocksCompressed;
    private ulong _chunkCounter;

    public Blake3Hasher()
    {
        Array.Copy(Iv, _cv, 8);
    }

    public void Update(ReadOnlySpan<byte> input)
    {
        while (!input.IsEmpty)
        {
            if (_blocksCompressed * BlockSize + _blockLength == ChunkSize)
                PushCompletedChunk();
            if (_blockLength == BlockSize)
            {
                CompressFullChunkBlock();
                continue;
            }
            var take = Math.Min(BlockSize - _blockLength, input.Length);
            input[..take].CopyTo(_block.AsSpan(_blockLength));
            _blockLength += take;
            input = input[take..];
        }
    }

    private void CompressFullChunkBlock()
    {
        Span<uint> blockWords = stackalloc uint[16];
        ReadBlock(_block.AsSpan(0, BlockSize), blockWords);
        Span<uint> compressed = stackalloc uint[16];
        CompressCore(_cv, blockWords, _chunkCounter, BlockSize, _blocksCompressed == 0 ? ChunkStart : 0u, compressed);
        compressed[..8].CopyTo(_cv);
        _blocksCompressed++;
        _blockLength = 0;
    }

    private void PushCompletedChunk()
    {
        Span<uint> blockWords = stackalloc uint[16];
        ReadBlock(_block.AsSpan(0, BlockSize), blockWords);
        Span<uint> compressed = stackalloc uint[16];
        var flags = (_blocksCompressed == 0 ? ChunkStart : 0u) | ChunkEnd;
        CompressCore(_cv, blockWords, _chunkCounter, (uint)_blockLength, flags, compressed);
        Span<uint> chunkCv = stackalloc uint[8];
        compressed[..8].CopyTo(chunkCv);
        var totalChunks = _chunkCounter + 1;
        Span<uint> parentWords = stackalloc uint[16];
        while ((totalChunks & 1) == 0)
        {
            if (_cvStackDepth == 0)
                throw new InvalidOperationException("Invalid BLAKE3 CV stack state.");
            _cvStackDepth--;
            _cvStack.AsSpan(_cvStackDepth * 8, 8).CopyTo(parentWords[..8]);
            chunkCv.CopyTo(parentWords[8..]);
            CompressCore(Iv, parentWords, 0, BlockSize, Parent, compressed);
            compressed[..8].CopyTo(chunkCv);
            totalChunks >>= 1;
        }
        if (_cvStackDepth >= 54)
            throw new InvalidOperationException("BLAKE3 CV stack overflow.");
        chunkCv.CopyTo(_cvStack.AsSpan(_cvStackDepth * 8, 8));
        _cvStackDepth++;
        _chunkCounter++;
        Array.Copy(Iv, _cv, 8);
        _blockLength = 0;
        _blocksCompressed = 0;
    }

    public byte[] Finalize(int outputLength = 32)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outputLength);
        Span<byte> padded = stackalloc byte[BlockSize];
        _block.AsSpan(0, _blockLength).CopyTo(padded);
        Span<uint> outputBlock = stackalloc uint[16];
        ReadBlock(padded, outputBlock);
        Span<uint> outputCv = stackalloc uint[8];
        _cv.AsSpan(0, 8).CopyTo(outputCv);
        var outputCounter = _chunkCounter;
        var outputBlockLength = (uint)_blockLength;
        var outputFlags = (uint)(_blocksCompressed == 0 ? ChunkStart : 0) | ChunkEnd;
        Span<uint> state = stackalloc uint[16];
        Span<uint> parentWords = stackalloc uint[16];
        for (var depth = _cvStackDepth - 1; depth >= 0; depth--)
        {
            CompressCore(outputCv, outputBlock, outputCounter, outputBlockLength, outputFlags, state);
            state[..8].CopyTo(outputCv);
            _cvStack.AsSpan(depth * 8, 8).CopyTo(parentWords[..8]);
            outputCv.CopyTo(parentWords[8..]);
            parentWords.CopyTo(outputBlock);
            Iv.AsSpan(0, 8).CopyTo(outputCv);
            outputCounter = 0;
            outputBlockLength = BlockSize;
            outputFlags = Parent;
        }
        var result = new byte[outputLength];
        var offset = 0;
        ulong blockCounter = 0;
        while (offset < outputLength)
        {
            CompressCore(outputCv, outputBlock, blockCounter++, outputBlockLength, outputFlags | Root, state);
            var count = Math.Min(BlockSize, outputLength - offset);
            for (var i = 0; i < count; i++)
                result[offset + i] = (byte)(state[i / 4] >> (8 * (i % 4)));
            offset += count;
        }
        return result;
    }

    public static byte[] Hash(ReadOnlySpan<byte> input, int outputLength = 32)
    {
        var hasher = new Blake3Hasher();
        hasher.Update(input);
        return hasher.Finalize(outputLength);
    }

    private static void ReadBlock(ReadOnlySpan<byte> block, Span<uint> words)
    {
        for (var i = 0; i < 16; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(i * 4, 4));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CompressCore(
        ReadOnlySpan<uint> cv, ReadOnlySpan<uint> blockWords, ulong counter,
        uint blockLength, uint flags, Span<uint> output)
    {
        Span<uint> state = stackalloc uint[16];
        Span<uint> chainingValue = stackalloc uint[8];
        cv[..8].CopyTo(state);
        cv[..8].CopyTo(chainingValue);
        Iv.AsSpan(0, 4).CopyTo(state[8..]);
        // BLAKE3 replaces the upper half of the IV with the parameter words
        // (it does not XOR them as BLAKE2 does).
        state[12] = (uint)counter;
        state[13] = (uint)(counter >> 32);
        state[14] = blockLength;
        state[15] = flags;
        Span<uint> message = stackalloc uint[16];
        blockWords[..16].CopyTo(message);
        Span<uint> permuted = stackalloc uint[16];

        for (var round = 0; round < 7; round++)
        {
            G(state, 0, 4, 8, 12, message[0], message[1]);
            G(state, 1, 5, 9, 13, message[2], message[3]);
            G(state, 2, 6, 10, 14, message[4], message[5]);
            G(state, 3, 7, 11, 15, message[6], message[7]);
            G(state, 0, 5, 10, 15, message[8], message[9]);
            G(state, 1, 6, 11, 12, message[10], message[11]);
            G(state, 2, 7, 8, 13, message[12], message[13]);
            G(state, 3, 4, 9, 14, message[14], message[15]);
            if (round < 6)
            {
                for (var i = 0; i < 16; i++)
                    permuted[i] = message[MessagePermutation[i]];
                permuted.CopyTo(message);
            }
        }
        for (var i = 0; i < 8; i++)
        {
            output[i] = state[i] ^ state[i + 8];
            output[i + 8] = state[i + 8] ^ chainingValue[i];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void G(
        Span<uint> state, int a, int b, int c, int d, uint mx, uint my)
    {
        state[a] = state[a] + state[b] + mx;
        state[d] = RotateRight(state[d] ^ state[a], 16);
        state[c] += state[d];
        state[b] = RotateRight(state[b] ^ state[c], 12);
        state[a] = state[a] + state[b] + my;
        state[d] = RotateRight(state[d] ^ state[a], 8);
        state[c] += state[d];
        state[b] = RotateRight(state[b] ^ state[c], 7);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint RotateRight(uint value, int bits) => (value >> bits) | (value << (32 - bits));
}
