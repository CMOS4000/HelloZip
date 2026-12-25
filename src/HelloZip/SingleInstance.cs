using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace HelloZip;

/// <summary>Keeps one interactive instance and forwards CLI arguments from secondary launches.</summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxPayloadChars = 65536;
    private readonly Mutex? _mutex;
    private readonly string _mutexName;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly object _queueLock = new();
    private readonly Queue<string[]> _pendingArgs = new();
    private Action<string[]>? _handler;

    public SingleInstance(bool enabled, string scopeKey = "registry")
    {
        (_mutexName, _pipeName) = BuildNames(scopeKey);
        if (!enabled)
        {
            IsPrimary = true;
            return;
        }
        var mutex = new Mutex(initiallyOwned: false, _mutexName);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(0, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }
        _mutex = mutex;
        IsPrimary = acquired;
        if (acquired)
            StartPipeServer();
    }

    public bool IsPrimary { get; }

    public event Action<string[]>? ArgumentsReceived
    {
        add
        {
            List<string[]>? flush = null;
            lock (_queueLock)
            {
                _handler += value;
                if (_pendingArgs.Count > 0 && value is not null)
                {
                    flush = new List<string[]>(_pendingArgs);
                    _pendingArgs.Clear();
                }
            }
            if (flush is not null && value is not null)
            {
                foreach (var args in flush)
                    value(args);
            }
        }
        remove
        {
            lock (_queueLock)
                _handler -= value;
        }
    }

    internal static (string MutexName, string PipeName) BuildNames(string scopeKey)
    {
        // The registry-backed installed instance keeps the original names. Explicit
        // --data-dir / portable profiles derive an isolated mutex + pipe identity,
        // so a test instance can never be forwarded into a production instance.
        if (string.IsNullOrWhiteSpace(scopeKey) ||
            string.Equals(scopeKey, "registry", StringComparison.OrdinalIgnoreCase))
            return (@"Local\HelloZip.SingleInstance", "HelloZip.SingleInstance.Pipe");
        var normalized = Path.GetFullPath(scopeKey).TrimEnd('\\', '/').ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return ($@"Local\HelloZip.SingleInstance.{hash}", $"HelloZip.SingleInstance.Pipe.{hash}");
    }

    public static bool TrySendToPrimary(string[] args, string scopeKey = "registry")
    {
        try
        {
            var (_, pipeName) = BuildNames(scopeKey);
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(args));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartPipeServer()
    {
        _ = Task.Run(async () =>
        {
            while (!_cancellation.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        _pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_cancellation.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var sb = new StringBuilder();
                    var buf = new char[1024];
                    var overflow = false;
                    while (true)
                    {
                        var read = await reader.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                        if (read <= 0)
                            break;
                        var newline = Array.IndexOf(buf, '\n', 0, read);
                        if (newline >= 0)
                        {
                            if (sb.Length + newline <= MaxPayloadChars)
                                sb.Append(buf, 0, newline);
                            else
                                overflow = true;
                            break;
                        }
                        if (sb.Length + read > MaxPayloadChars)
                        {
                            overflow = true;
                            break;
                        }
                        sb.Append(buf, 0, read);
                    }
                    if (overflow)
                        continue;
                    var line = sb.ToString().TrimEnd('\r');
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    var args = JsonSerializer.Deserialize<string[]>(line) ?? [];
                    Action<string[]>? handler;
                    lock (_queueLock)
                    {
                        handler = _handler;
                        if (handler is null)
                            _pendingArgs.Enqueue(args);
                    }
                    handler?.Invoke(args);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try
                    {
                        await Task.Delay(150, _cancellation.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        });
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        if (_mutex is not null)
        {
            if (IsPrimary)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch
                {
                    // Mutex may already be released or abandoned.
                }
            }
            _mutex.Dispose();
        }
        _cancellation.Dispose();
    }
}
