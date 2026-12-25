using System.Buffers.Binary;

namespace HelloZip.Core.Utilities;

/// <summary>Minimal unkeyed BLAKE3 implementation (32-byte default output, streaming input).</summary>
public sealed class Blake3Hasher
{
    private static readonly uint[] Iv =
    [
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
        0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
    ];

    private static readonly int[] MessagePermutation = [2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8];
    private const uint ChunkStart = 1;
    private const uint ChunkEnd = 2;
    private const uint Parent = 4;
    private const uint Root = 8;
    private readonly Stack<uint[]> _cvStack = new();
    private ChunkState _chunk = new(0);

    public void Update(ReadOnlySpan<byte> input)
    {
        while (!input.IsEmpty)
        {
            if (_chunk.Length == 1024)
            {
                var chunkCv = _chunk.Output().ChainingValue();
                var totalChunks = _chunk.Counter + 1;
                while ((totalChunks & 1) == 0)
                {
                    if (!_cvStack.TryPop(out var left))
                        throw new InvalidOperationException("Invalid BLAKE3 CV stack state.");
                    chunkCv = ParentOutput(left, chunkCv).ChainingValue();
                    totalChunks >>= 1;
                }
                _cvStack.Push(chunkCv);
                _chunk = new ChunkState(_chunk.Counter + 1);
            }
            var take = Math.Min(1024 - _chunk.Length, input.Length);
            _chunk.Update(input[..take]);
            input = input[take..];
        }
    }

    public byte[] Finalize(int outputLength = 32)
    {
        if (outputLength < 0)
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        var output = _chunk.Output();
        var remaining = _cvStack.ToArray(); // top first
        foreach (var left in remaining)
            output = ParentOutput(left, output.ChainingValue());
        var result = new byte[outputLength];
        output.RootOutput(result);
        return result;
    }

    public static byte[] Hash(ReadOnlySpan<byte> input, int outputLength = 32)
    {
        var hasher = new Blake3Hasher();
        hasher.Update(input);
        return hasher.Finalize(outputLength);
    }

    private static Output ParentOutput(uint[] left, uint[] right)
    {
        var block = new uint[16];
        Array.Copy(left, 0, block, 0, 8);
        Array.Copy(right, 0, block, 8, 8);
        return new Output(Iv, block, 0, 64, Parent);
    }

    private sealed class ChunkState
    {
        private readonly uint[] _cv = (uint[])Iv.Clone();
        private readonly byte[] _block = new byte[64];
        private int _blockLength;
        private int _blocksCompressed;

        public ChunkState(ulong counter)
        {
            Counter = counter;
        }

        public ulong Counter { get; }
        public int Length => _blocksCompressed * 64 + _blockLength;

        public void Update(ReadOnlySpan<byte> input)
        {
            while (!input.IsEmpty)
            {
                if (_blockLength == 64)
                {
                    var blockWords = ReadBlock(_block);
                    var compressed = new uint[16];
                    Compress(_cv, blockWords, Counter, 64, StartFlag(), compressed);
                    Array.Copy(compressed, 0, _cv, 0, 8);
                    _blocksCompressed++;
                    _blockLength = 0;
                }
                var take = Math.Min(64 - _blockLength, input.Length);
                input[..take].CopyTo(_block.AsSpan(_blockLength));
                _blockLength += take;
                input = input[take..];
            }
        }

        public Output Output()
        {
            var padded = new byte[64];
            Array.Copy(_block, padded, _blockLength);
            return new Output(_cv, ReadBlock(padded), Counter, (uint)_blockLength, StartFlag() | ChunkEnd);
        }

        private uint StartFlag() => _blocksCompressed == 0 ? ChunkStart : 0;
    }

    private sealed class Output
    {
        private readonly uint[] _inputCv;
        private readonly uint[] _blockWords;
        private readonly ulong _counter;
        private readonly uint _blockLength;
        private readonly uint _flags;

        public Output(uint[] inputCv, uint[] blockWords, ulong counter, uint blockLength, uint flags)
        {
            _inputCv = (uint[])inputCv.Clone();
            _blockWords = (uint[])blockWords.Clone();
            _counter = counter;
            _blockLength = blockLength;
            _flags = flags;
        }

        public uint[] ChainingValue()
        {
            var state = new uint[16];
            Compress(_inputCv, _blockWords, _counter, _blockLength, _flags, state);
            return state.AsSpan(0, 8).ToArray();
        }

        public void RootOutput(Span<byte> output)
        {
            var offset = 0;
            ulong blockCounter = 0;
            Span<uint> state = stackalloc uint[16];
            while (offset < output.Length)
            {
                Compress(_inputCv, _blockWords, blockCounter++, _blockLength, _flags | Root, state);
                var count = Math.Min(64, output.Length - offset);
                for (var i = 0; i < count; i++)
                    output[offset + i] = (byte)(state[i / 4] >> (8 * (i % 4)));
                offset += count;
            }
        }
    }

    private static uint[] ReadBlock(byte[] block)
    {
        var words = new uint[16];
        for (var i = 0; i < 16; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(i * 4, 4));
        return words;
    }

    private static void Compress(
        uint[] cv, uint[] blockWords, ulong counter, uint blockLength, uint flags, Span<uint> output)
    {
        Span<uint> state = stackalloc uint[16];
        Span<uint> chainingValue = stackalloc uint[8];
        cv.AsSpan(0, 8).CopyTo(state);
        cv.AsSpan(0, 8).CopyTo(chainingValue);
        Iv.AsSpan(0, 4).CopyTo(state[8..]);
        // BLAKE3 replaces the upper half of the IV with the parameter words
        // (it does not XOR them as BLAKE2 does).
        state[12] = (uint)counter;
        state[13] = (uint)(counter >> 32);
        state[14] = blockLength;
        state[15] = flags;
        Span<uint> message = stackalloc uint[16];
        blockWords.CopyTo(message);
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

    private static uint RotateRight(uint value, int bits) => (value >> bits) | (value << (32 - bits));
}
