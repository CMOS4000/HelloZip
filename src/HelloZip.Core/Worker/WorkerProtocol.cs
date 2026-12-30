using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HelloZip.Core.Worker;

/// <summary>Constants and framing primitives shared by the worker host and worker process.</summary>
public static class WorkerProtocol
{
    public const int Version = 1;
    public const int MaxFrameBytes = 16 * 1024 * 1024;
    public const int EntryBatchSize = 512;
    public const int ProgressThrottleMilliseconds = 50;

    /// <summary>Upper bound for in-flight host requests tracked by WorkerConnection (matches worker request queue).</summary>
    public const int MaxPendingRequests = 256;

    /// <summary>Upper bound for queued outbound frames inside HelloZip.Worker before applying backpressure.</summary>
    public const int MaxOutboundItems = 1024;

    /// <summary>Maximum number of queued best-effort progress/heartbeat frames inside HelloZip.Worker.</summary>
    public const int MaxOutboundProgressItems = 64;

    /// <summary>
    /// Conservative byte budget for one getEntries response batch (well below MaxFrameBytes).
    /// Long entry names are split across several non-empty batches instead of producing one
    /// frame that exceeds the protocol limit (R2-CORE-02).
    /// </summary>
    public const int EntryBatchByteBudget = 8 * 1024 * 1024;

    /// <summary>Estimated fixed JSON cost of one EntryInfo object (property names, numbers, braces).</summary>
    public const int EntryEstimateFixedBytes = 256;

    /// <summary>
    /// Worst-case UTF-8/JSON bytes produced per UTF-16 code unit of RelativePath: up to 6 bytes
    /// for a control character escaped as \uXXXX (surrogate pairs need 4 bytes for 2 units).
    /// </summary>
    public const int EntryEstimateMaxBytesPerChar = 6;

    /// <summary>Conservative serialized-size estimate for one EntryInfo in a getEntries response.</summary>
    public static long EstimateEntryJsonBytes(EntryInfo entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return EntryEstimateFixedBytes + (long)(entry.RelativePath?.Length ?? 0) * EntryEstimateMaxBytesPerChar;
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static byte[] EncodeSecret(string? secret)
    {
        if (secret is null) return Array.Empty<byte>();
        return Encoding.UTF8.GetBytes(secret);
    }

    /// <summary>
    /// Decodes a base64 UTF-8 secret. The intermediate byte[] is zeroed after decoding, but the
    /// returned string is immutable and cannot be wiped by managed code; callers should keep its
    /// lifetime short and never persist or log it.
    /// </summary>
    public static string? DecodeSecretBase64(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return null;
        var bytes = Convert.FromBase64String(encoded);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { Array.Clear(bytes, 0, bytes.Length); }
    }

    public static string? EncodeSecretBase64(string? secret)
    {
        if (secret is null) return null;
        var bytes = EncodeSecret(secret);
        try { return Convert.ToBase64String(bytes); }
        finally { Array.Clear(bytes, 0, bytes.Length); }
    }

    internal static byte[] Serialize(object payload) => JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);

    internal static T? Deserialize<T>(JsonElement element) =>
        element.Deserialize<T>(JsonOptions);
}

/// <summary>Length-prefixed UTF-8 JSON frames over a duplex stream. Writes are serialized.</summary>
public sealed class JsonFrameStream : IDisposable
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private int _disposed;

    public JsonFrameStream(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    public async Task WriteAsync(object payload, CancellationToken cancellationToken = default)
    {
        var bytes = WorkerProtocol.Serialize(payload);
        try
        {
            if (bytes.Length <= 0 || bytes.Length > WorkerProtocol.MaxFrameBytes)
                throw new InvalidDataException($"Worker protocol frame is too large ({bytes.Length} bytes).");
            await WriteSerializedAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (bytes.Length > 0)
                CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Writes an already serialized frame. Callers validate the size before enqueueing pending
    /// work; an over-limit frame is still rejected here before a single byte reaches the pipe.
    /// The frame buffer may contain Base64-encoded credentials, so it is zeroed on every exit.
    /// </summary>
    internal async Task WriteSerializedAsync(byte[] bytes, CancellationToken cancellationToken = default)
    {
        try
        {
            if (bytes.Length <= 0 || bytes.Length > WorkerProtocol.MaxFrameBytes)
                throw new InvalidDataException($"Worker protocol frame is too large ({bytes.Length} bytes).");
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Once a frame starts it must be written completely. Cancelling a pipe write partway
                // would leave a partial length prefix/payload and corrupt every later frame.
                var length = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
                await _stream.WriteAsync(length, CancellationToken.None).ConfigureAwait(false);
                await _stream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
                await _stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                try { _writeGate.Release(); } catch (ObjectDisposedException) { }
            }
        }
        finally
        {
            if (bytes.Length > 0)
                CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>Reads one frame; returns null only on a clean EOF between frames.</summary>
    public async Task<JsonElement?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var lengthBytes = new byte[4];
        var got = 0;
        while (got < lengthBytes.Length)
        {
            var read = await _stream.ReadAsync(lengthBytes.AsMemory(got), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (got == 0) return null;
                throw new EndOfStreamException("Worker protocol stream ended inside a frame header.");
            }
            got += read;
        }
        var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
        if (length <= 0 || length > WorkerProtocol.MaxFrameBytes)
            throw new InvalidDataException($"Worker protocol frame length is invalid ({length}).");
        var bytes = new byte[length];
        got = 0;
        while (got < length)
        {
            var read = await _stream.ReadAsync(bytes.AsMemory(got), cancellationToken).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("Worker protocol stream ended inside a frame payload.");
            got += read;
        }
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.Clone();
        }
        finally
        {
            if (bytes.Length > 0)
                CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _stream.Dispose();
            _writeGate.Dispose();
        }
    }
}
