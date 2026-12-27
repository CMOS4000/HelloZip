using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace HelloZip;

/// <summary>Keeps one interactive instance and forwards CLI arguments from secondary launches.</summary>
// CA2213: Dispose cancels the CTS but intentionally does not dispose it; background pipe tasks
// may still observe the captured token while they unwind (see Dispose).
#pragma warning disable CA2213
public sealed class SingleInstance : IDisposable
{
    // The shell allows up to 32,767 UTF-16 code units on a command line. Default JSON encoding
    // expands each non-ASCII/control unit to a six-character escape (and doubles backslashes),
    // so the old 65,536-character payload limit rejected a few dozen long CJK paths before the
    // primary ever saw the forwarded request. Keep room for the worst-case escaped command line
    // plus JSON syntax; the pipe reader still bounds memory to this fixed limit.
    private const int MaxPayloadChars = 262144;
    private const int MaxArgumentCount = 2048;
    private const int MaxArgumentChars = 32767;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserInformationClass = 1;
    private static readonly Lazy<string> IdentityTag = new(ComputeIdentityTag, isThreadSafe: true);
    private static readonly Lazy<string> CurrentSid = new(ComputeCurrentUserSid, isThreadSafe: true);
    private readonly Mutex? _mutex;
    private readonly string _mutexName;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly CancellationToken _cancellationToken;
    private readonly object _queueLock = new();
    private readonly Queue<string[]> _pendingArgs = new();
    private Action<string[]>? _handler;

    public SingleInstance(bool enabled, string scopeKey = "registry")
    {
        _cancellationToken = _cancellation.Token;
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
        // The registry-backed installed instance keeps the original base names. Explicit
        // --data-dir / portable profiles derive an isolated mutex + pipe identity,
        // so a test instance can never be forwarded into a production instance.
        // Both kinds are additionally scoped to the current user SID and logon session:
        // "\\.\pipe\" is machine-global, so a bare name could be squatted by another user
        // or another session (HZ-22). The mutex stays under Local\ (session-local already).
        var tag = IdentityTag.Value;
        if (string.IsNullOrWhiteSpace(scopeKey) ||
            string.Equals(scopeKey, "registry", StringComparison.OrdinalIgnoreCase))
            return ($@"Local\HelloZip.SingleInstance.{tag}", $"HelloZip.SingleInstance.{tag}.Pipe");
        var normalized = Path.GetFullPath(scopeKey).TrimEnd('\\', '/').ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return ($@"Local\HelloZip.SingleInstance.{tag}.{hash}", $"HelloZip.SingleInstance.{tag}.Pipe.{hash}");
    }

    /// <summary>Current user SID hash + logon session id, used to isolate the IPC names.</summary>
    internal static string CurrentIdentityTag => IdentityTag.Value;

    /// <summary>String SID of the current Windows user (empty when it cannot be determined).</summary>
    internal static string CurrentUserSid => CurrentSid.Value;

    private static string ComputeIdentityTag()
    {
        var sid = CurrentSid.Value;
        var sidHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];
        int sessionId;
        try
        {
            sessionId = Process.GetCurrentProcess().SessionId;
        }
        catch
        {
            sessionId = -1;
        }
        return $"u{sidHash}.s{sessionId}";
    }

    private static string ComputeCurrentUserSid()
    {
        try
        {
            return WindowsIdentity.GetCurrent().User?.Value ?? string.Empty;
        }
        catch
        {
            // Fall back to an empty SID: identity verification then fails closed.
            return string.Empty;
        }
    }

    /// <summary>
    /// Parses a forwarded argument payload and rejects anything that is not a bounded, non-null
    /// string array (for example "[null]"). Returns null for invalid payloads (HZ-22).
    /// </summary>
    internal static string[]? TryParseArguments(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return null;
        string[]? args;
        try
        {
            args = JsonSerializer.Deserialize<string[]>(payload);
        }
        catch (JsonException)
        {
            return null;
        }
        // An empty argument list is the normal "activate the running instance" launch
        // (double-clicking the app shortcut while a primary window already exists).
        if (args is null || args.Length > MaxArgumentCount)
            return null;
        foreach (var arg in args)
        {
            if (arg is null || arg.Length > MaxArgumentChars)
                return null;
        }
        return args;
    }

    public static bool TrySendToPrimary(string[] args, string scopeKey = "registry")
    {
        try
        {
            var (_, pipeName) = BuildNames(scopeKey);
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            client.Connect(1500);
            // The pipe name is predictable (SID hash + session id). A local process or another
            // user/session can bind the name before the real primary instance does; CurrentUserOnly
            // only protects instances the primary itself created. Never forward arguments to a
            // server that cannot be proven to run as the current user (HZ-22 / R2-02); any
            // verification failure aborts the send and returns false (fail closed).
            if (!IsPipeServerOwnedBySid(client.SafePipeHandle, CurrentUserSid))
                return false;
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(args));
            // Wait for the primary's acknowledgement so dropped/overflowing/invalid payloads
            // are reported as a failed forward instead of a silent success.
            using var readTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 256, leaveOpen: true);
            var ack = reader.ReadLineAsync(readTimeout.Token).AsTask().GetAwaiter().GetResult();
            return string.Equals(ack, "OK", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Verifies that the server end of a connected named pipe belongs to a process running as
    /// <paramref name="expectedSid"/>: GetNamedPipeServerProcessId -> OpenProcess ->
    /// OpenProcessToken -> GetTokenInformation(TokenUser) -> ConvertSidToStringSidW. Any failure
    /// (not a pipe, unknown/inaccessible server process, malformed SID, interop exception)
    /// returns false so callers fail closed (R2-02).
    /// </summary>
    internal static bool IsPipeServerOwnedBySid(SafePipeHandle? pipeHandle, string? expectedSid)
    {
        if (pipeHandle is null || pipeHandle.IsInvalid || pipeHandle.IsClosed || string.IsNullOrWhiteSpace(expectedSid))
            return false;
        try
        {
            if (!GetNamedPipeServerProcessId(pipeHandle, out var serverProcessId) || serverProcessId == 0)
                return false;
            return IsProcessOwnedBySid(serverProcessId, expectedSid);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Compares the user SID of the primary token of <paramref name="processId"/>.</summary>
    internal static bool IsProcessOwnedBySid(uint processId, string? expectedSid)
    {
        if (processId == 0 || string.IsNullOrWhiteSpace(expectedSid))
            return false;
        try
        {
            var processHandle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (processHandle == 0)
                return false;
            try
            {
                if (!OpenProcessToken(processHandle, TokenQuery, out var tokenHandle) || tokenHandle == 0)
                    return false;
                try
                {
                    // First call only queries the required buffer size for TOKEN_USER: it returns
                    // false with ERROR_INSUFFICIENT_BUFFER and fills returnLength on success.
                    _ = GetTokenInformation(tokenHandle, TokenUserInformationClass, 0, 0, out var required);
                    if (required <= 0)
                        return false;
                    var buffer = Marshal.AllocHGlobal(required);
                    try
                    {
                        if (!GetTokenInformation(tokenHandle, TokenUserInformationClass, buffer, required, out _))
                            return false;
                        // TOKEN_USER starts with SID_AND_ATTRIBUTES { PSID Sid; DWORD Attributes; }.
                        var sid = Marshal.ReadIntPtr(buffer);
                        if (sid == 0 || !ConvertSidToStringSidW(sid, out var stringSid) || stringSid == 0)
                            return false;
                        try
                        {
                            var actualSid = Marshal.PtrToStringUni(stringSid);
                            return string.Equals(actualSid, expectedSid, StringComparison.OrdinalIgnoreCase);
                        }
                        finally
                        {
                            LocalFree(stringSid);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
                finally
                {
                    CloseHandle(tokenHandle);
                }
            }
            finally
            {
                CloseHandle(processHandle);
            }
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint tokenHandle, int tokenInformationClass, nint tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(nint sid, out nint stringSid);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern nint LocalFree(nint memory);

    private void StartPipeServer()
    {
        var cancellationToken = _cancellationToken;
        _ = Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    // One listener per connection: after a client connects the loop immediately
                    // creates the next listening instance, so a silent or slow client holding its
                    // connection open can never block a second instance from connecting.
                    server = new NamedPipeServerStream(
                        _pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                    var connected = server;
                    server = null;
                    _ = Task.Run(() => HandleConnectionAsync(connected));
                }
                catch (OperationCanceledException)
                {
                    server?.Dispose();
                    break;
                }
                catch
                {
                    server?.Dispose();
                    try
                    {
                        await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        });
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream server)
    {
        await using (server)
        {
            try
            {
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(server, Encoding.UTF8);
                var sb = new StringBuilder();
                var buf = new char[1024];
                var overflow = false;
                while (true)
                {
                    var read = await reader.ReadAsync(buf.AsMemory(0, buf.Length), readTimeout.Token).ConfigureAwait(false);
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
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                if (overflow)
                {
                    await WriteAckAsync(writer, "ERR").ConfigureAwait(false);
                    return;
                }
                var line = sb.ToString().TrimEnd('\r');
                var args = TryParseArguments(line);
                if (args is null)
                {
                    await WriteAckAsync(writer, "ERR").ConfigureAwait(false);
                    return;
                }
                Action<string[]>? handler;
                lock (_queueLock)
                {
                    handler = _handler;
                    if (handler is null && _pendingArgs.Count < 64)
                        _pendingArgs.Enqueue(args);
                }
                try
                {
                    handler?.Invoke(args);
                    await WriteAckAsync(writer, "OK").ConfigureAwait(false);
                }
                catch
                {
                    await WriteAckAsync(writer, "ERR").ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Per-connection read timeout or shutdown: drop this connection silently.
            }
            catch
            {
                // A broken client connection must never terminate the accept loop.
            }
        }
    }

    private static async Task WriteAckAsync(StreamWriter writer, string ack)
    {
        try
        {
            await writer.WriteLineAsync(ack).ConfigureAwait(false);
        }
        catch
        {
            // The client disconnected before reading the acknowledgement.
        }
    }

    public void Dispose()
    {
        // Cancel only: background pipe tasks may still observe the captured token while they
        // unwind, so the source itself is deliberately not disposed here (CA2213 suppressed above).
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
    }
}
