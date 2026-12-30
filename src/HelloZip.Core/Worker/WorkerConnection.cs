using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelloZip.Core.Interop;
using Microsoft.Win32.SafeHandles;

namespace HelloZip.Core.Worker;

/// <summary>Host-side connection to one HelloZip.Worker.exe process.</summary>
internal sealed class WorkerConnection : IDisposable
{
    /// <summary>
    /// Upper bound for the whole startup handshake: connect, hello and createEngine. A worker
    /// that accepts the pipe but never answers must not leave the host blocked forever.
    /// Settable so tests can exercise the timeout without waiting the production interval.
    /// </summary>
    internal static TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Maximum time a request that asked for progress notifications may wait without any frame
    /// (response, progress notification or callback request) arriving from the worker. Progress
    /// notifications keep long legitimate operations alive; a worker stuck inside a handler is
    /// killed and the request fails instead of hanging the CLI/GUI forever. Settable for tests.
    /// </summary>
    internal static TimeSpan RequestInactivityTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Liveness deadline for requests that do not ask for progress notifications (openArchive,
    /// getEntries, getFormats, computeFileHash, closeArchive, ...). They may legitimately stay
    /// silent for a long time, but a worker wedged inside native code must not hang the CLI/GUI
    /// forever. The same interactive freeze rules apply: silence while a host callback is pending
    /// or the operation is paused never counts against this deadline. Settable for tests.
    /// </summary>
    internal static TimeSpan SilentRequestTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often a waiting request re-evaluates its liveness deadline. Settable for tests.</summary>
    internal static TimeSpan RequestPollInterval { get; set; } = TimeSpan.FromSeconds(1);

    private readonly WorkerEngine _owner;
    private readonly Process _process;
    private readonly WorkerJob _job;
    private readonly NamedPipeClientStream _pipe;
    private readonly JsonFrameStream _frames;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Task _stdoutTask;
    private readonly Task _stderrTask;
    private readonly StringBuilder _stderr = new();
    private Task _readerTask = Task.CompletedTask;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    // Ids whose valid response has been read but whose queued notification callbacks (Progress /
    // async FileCommitted) have not finished draining yet. The waiter stays in _pending until the
    // drain completes, so Dispose/cancellation can still release it; a responded request is never
    // blamed on the worker by the liveness timeout (time is spent in a local handler, not in the
    // worker). Entries are removed together with _pending.
    private readonly ConcurrentDictionary<long, byte> _respondedRequestIds = new();
    // Per-request chain of notification callbacks (progress and batched fileCommitted).
    // Notification frames arrive before the matching response; the response waiter completes
    // only after those callbacks have run, so a caller that inspects progress state or the
    // collected committed paths right after the operation returns sees every notification
    // the worker sent (the previous fire-and-forget Task.Run raced the response).
    private readonly object _progressSync = new();
    private readonly Dictionary<long, Task> _progressChains = new();
    private readonly SemaphoreSlim _workerCallbackGate = new(32, 32);
    // Process-wide rather than per connection: WorkerEngine keys callback contexts by request
    // id across its connection lifetime. Reusing id 1 on a replacement connection while an old
    // request's finally block is still unwinding could unregister (or route callbacks to) the
    // new operation's context.
    private static long s_nextId;
    private int _closed;
    private int _disposed;
    private int _gracefulClose;
    private int _unexpectedFault;
    private long _lastActivityTicks = Environment.TickCount64;
    // Worker-originated callback requests currently tracked by the host, keyed by the worker's
    // callback request id. Each entry belongs to exactly one in-flight host request (its
    // ContextId) and owns at most one slot of _workerCallbackGate. A callback stops being
    // "pending" exactly once: when its handler finishes, or (if the host handler is still stuck
    // after the worker gave up on it) when its owning request completes, fails or is disposed.
    private readonly ConcurrentDictionary<long, ActiveHostCallback> _activeHostCallbacks = new();
    // Number of host callbacks the worker is STILL waiting for (not merely handlers still
    // running). Silence while this is non-zero is host-driven (for example an open password
    // dialog), so liveness deadlines are suspended. The count is released exactly once per
    // callback: by the handler finishing, by the worker explicitly reporting that it stopped
    // waiting (callbackAbandoned after its own timeout), or by the owning request ending.
    private int _pendingHostCallbacks;
    private int _pausedControls;
    private string? _faultMessage;
    private int _faultHresult = unchecked((int)0x80004005);
    private ProcessPriorityClass? _initialPriority;

    public int ProcessId => _process.Id;

    /// <summary>Language last applied inside this worker process (kept in sync with CoreText).</summary>
    internal bool LanguageEnglish { get; set; }

    /// <summary>
    /// Lowers this worker process to BelowNormal for background mode, or restores the priority
    /// class captured before the first change. Returns false when the process is gone or the OS
    /// rejects the change.
    /// </summary>
    public bool TrySetBackgroundPriority(bool background)
    {
        try
        {
            if (_process.HasExited)
                return false;
            _initialPriority ??= _process.PriorityClass;
            var target = background ? ProcessPriorityClass.BelowNormal : _initialPriority.Value;
            if (_process.PriorityClass != target)
                _process.PriorityClass = target;
            return true;
        }
        catch
        {
            return false;
        }
    }
    public bool IsAlive => Volatile.Read(ref _closed) == 0 && Volatile.Read(ref _disposed) == 0 && !HasProcessExited();
    public string StderrTail
    {
        get { lock (_stderr) return _stderr.ToString(); }
    }

    /// <summary>One-shot unexpected-exit report for a connection that failed while no request was pending.</summary>
    public HelloZipException? TakePendingFault()
    {
        if (Volatile.Read(ref _closed) == 0 && HasProcessExited())
            CompleteFault(null);
        return Interlocked.Exchange(ref _unexpectedFault, 0) != 0 ? CreateUnavailableException() : null;
    }

    private bool HasProcessExited()
    {
        try { return _process.HasExited; }
        catch { return true; }
    }

    private WorkerConnection(
        WorkerEngine owner, Process process, WorkerJob job,
        NamedPipeClientStream pipe, JsonFrameStream frames)
    {
        _owner = owner;
        _process = process;
        _job = job;
        _pipe = pipe;
        _frames = frames;
        _stdoutTask = Task.Run(DrainStdoutAsync);
        _stderrTask = Task.Run(DrainStderrAsync);
    }

    // CA2000: ownership of the Job Object, process, pipe and connection created below is
    // transferred to WorkerConnection on success; every failure path disposes the locals.
#pragma warning disable CA2000
    public static async Task<WorkerConnection> StartAsync(
        string workerPath, string zsPath, string officialPath, WorkerEngine owner)
    {
        workerPath = Path.GetFullPath(workerPath);
        if (!File.Exists(workerPath))
            throw new HelloZipException(
                CoreText.F(
                    "找不到隔离引擎工作进程：'{0}'。请确认 HelloZip.Worker.exe 与主程序位于同一目录。",
                    "Isolated engine worker not found: '{0}'. Make sure HelloZip.Worker.exe sits next to the main program.",
                    workerPath),
                unchecked((int)0x80070002));
        var pipeName = "HelloZip.Worker." + Guid.NewGuid().ToString("N");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Process? process = null;
        WorkerJob? job = null;
        NamedPipeClientStream? pipe = null;
        JsonFrameStream? frames = null;
        WorkerConnection? connection = null;
        var startupTimeout = StartupTimeout;
        // The whole startup sequence (connect + hello + createEngine) shares one deadline.
        using var startupCts = new CancellationTokenSource(startupTimeout);
        try
        {
            job = WorkerJob.Create();
            var startInfo = new ProcessStartInfo(workerPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(workerPath) ?? AppContext.BaseDirectory,
            };
            startInfo.ArgumentList.Add("--pipe");
            startInfo.ArgumentList.Add(pipeName);
            // U3: a password supplied to the CLI via HZ_PASSWORD must never leak into the
            // worker child process environment.
            startInfo.Environment.Remove("HZ_PASSWORD");
            startInfo.Environment["HELLOZIP_WORKER_TOKEN"] = token;
            startInfo.Environment["HELLOZIP_WORKER_PARENT_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            startInfo.Environment["HELLOZIP_LANG"] = CoreText.IsEnglish ? "en" : "zh";
            process = Process.Start(startInfo)
                ?? throw new HelloZipException(CoreText.L("无法启动隔离引擎工作进程。", "Could not start the isolated engine worker."), unchecked((int)0x80004005));
            var exitedTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                try { exitedTcs.TrySetResult(process.ExitCode); }
                catch { exitedTcs.TrySetResult(-1); }
            };
            if (process.HasExited)
                throw new IOException(
                    $"Worker process exited before connecting (exit code 0x{unchecked((uint)process.ExitCode):X8}).");
            job.Assign(process);
            pipe = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(startupCts.Token);
            var connectTask = pipe.ConnectAsync(connectCts.Token);
            var finished = await Task.WhenAny(connectTask, exitedTcs.Task).ConfigureAwait(false);
            if (finished == exitedTcs.Task && !connectTask.IsCompletedSuccessfully)
            {
                // The worker exited before it ever listened. Do not wait for the shared
                // deadline to fire: abort the still-pending connect so the real cause is
                // reported immediately.
                connectCts.Cancel();
                try { await connectTask.ConfigureAwait(false); } catch { }
                var exitCode = await exitedTcs.Task.ConfigureAwait(false);
                throw new IOException(
                    $"Worker process exited before connecting (exit code 0x{unchecked((uint)exitCode):X8}).");
            }
            await connectTask.ConfigureAwait(false);
            // The pipe name is passed on the command line. Verify that the server end of the
            // connected pipe really belongs to the child process we just started (a same-user
            // squatter that binds the name first must not receive the token or passwords).
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverProcessId) ||
                serverProcessId != (uint)process.Id)
            {
                throw new HelloZipException(
                    CoreText.L(
                        "隔离引擎工作进程的命名管道服务端身份校验失败。",
                        "The isolated engine worker's named-pipe server identity verification failed."),
                    unchecked((int)0x8007052E));
            }
            frames = new JsonFrameStream(pipe);
            connection = new WorkerConnection(owner, process, job, pipe, frames);
            connection.LanguageEnglish = CoreText.IsEnglish;
            // Ownership moved into the connection. Clear local cleanup handles before handshake.
            job = null;
            process = null;
            pipe = null;
            frames = null;
            connection._readerTask = Task.Run(connection.ReadLoopAsync);
            await connection.SendRequestAsync(
                "hello",
                new
                {
                    protocolVersion = WorkerProtocol.Version,
                    token,
                    language = CoreText.IsEnglish ? "en" : "zh",
                },
                null, startupCts.Token).ConfigureAwait(false);
            await connection.SendRequestAsync(
                "createEngine", new { zsPath, officialPath },
                null, startupCts.Token).ConfigureAwait(false);
            return connection;
        }
        catch (HelloZipException)
        {
            if (connection is not null)
            {
                connection.Dispose();
            }
            else
            {
                try { frames?.Dispose(); } catch { }
                try { pipe?.Dispose(); } catch { }
                try
                {
                    if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
                }
                catch { }
                try { job?.Dispose(); } catch { }
                try { process?.Dispose(); } catch { }
            }
            throw;
        }
        catch (Exception exception)
        {
            var detail = exception is OperationCanceledException && startupCts.IsCancellationRequested
                ? $"The worker did not complete startup within {startupTimeout.TotalSeconds:0.#} seconds; it was terminated."
                : exception is Win32Exception win32
                    ? $"{exception.Message} (Win32 {win32.NativeErrorCode})"
                    : exception.Message;
            if (connection is not null)
            {
                var stderr = HelloZip.Core.Diagnostics.DiagnosticsReport.Redact(connection.StderrTail);
                connection.Dispose();
                if (!string.IsNullOrWhiteSpace(stderr))
                    detail += " | worker stderr: " + HelloZip.Core.Diagnostics.DiagnosticsReport.Tail(stderr, 800);
                throw new HelloZipException(
                    CoreText.L("隔离引擎工作进程启动或握手失败。", "The isolated engine worker failed to start or complete its handshake."), unchecked((int)0x80004005), detail);
            }
            try { frames?.Dispose(); } catch { }
            try { pipe?.Dispose(); } catch { }
            try
            {
                if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            }
            catch { }
            try { job?.Dispose(); } catch { }
            try { process?.Dispose(); } catch { }
            throw new HelloZipException(CoreText.L("隔离引擎工作进程启动或握手失败。", "The isolated engine worker failed to start or complete its handshake."), unchecked((int)0x80004005), detail);
        }
    }
#pragma warning restore CA2000

    /// <summary>
    /// Sends a host request. If callbacks is non-null, the owner registers it under the request id
    /// before the frame is sent, so worker-originated callback requests can find it.
    /// </summary>
    public async Task<JsonElement> SendRequestAsync(
        string method, object? parameters, WorkerCallbackContext? callbacks, CancellationToken cancellationToken = default)
    {
        if (!IsAlive)
            throw CreateUnavailableException();
        var id = Interlocked.Increment(ref s_nextId);
        // Serialize and validate the frame locally BEFORE registering pending work or touching
        // the pipe. An over-limit request is a caller error (E_INVALIDARG); the healthy worker
        // must not be faulted or killed just because the host refused to send the frame.
        byte[] frame;
        try
        {
            frame = WorkerProtocol.Serialize(new
            {
                type = "request",
                id,
                method,
                @params = parameters,
            });
        }
        catch (Exception exception) when (exception is NotSupportedException or JsonException or InvalidOperationException)
        {
            throw new HelloZipException(
                CoreText.L("无法序列化发送给引擎工作进程的请求。", "Could not serialize the request sent to the engine worker."),
                unchecked((int)0x80070057), exception.Message);
        }
        if (frame.Length <= 0 || frame.Length > WorkerProtocol.MaxFrameBytes)
        {
            var frameLength = frame.Length;
            CryptographicOperations.ZeroMemory(frame);
            throw new HelloZipException(
                CoreText.L(
                    "发送给引擎工作进程的请求过大，超过单帧 16 MiB 的协议上限。",
                    "The request sent to the engine worker is too large and exceeds the 16 MiB single-frame protocol limit."),
                unchecked((int)0x80070057),
                $"Request frame is {frameLength} bytes; limit is {WorkerProtocol.MaxFrameBytes} bytes.");
        }
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Operations that receive activity frames use the inactivity interval: caller progress,
        // committed-file callbacks and the long engine operations whose host requests opt in to
        // the worker's internal progress heartbeat (extract/test/createArchive/deleteItems/
        // renameItem). Those frames keep _lastActivityTicks fresh and are already dropped by
        // HandleNotification when the caller registered no handler. Truly silent requests (hash,
        // metadata, open) keep their own deadline so a wedged native call can never hang the
        // caller forever.
        var acceptsActivity = callbacks is { Progress: not null } or { FileCommitted: not null } ||
            method is "extract" or "test" or "createArchive" or "deleteItems" or "renameItem";
        var requestTimeout = acceptsActivity
            ? RequestInactivityTimeout
            : SilentRequestTimeout;
        _pending[id] = tcs;
        if (callbacks is not null) _owner.RegisterCallbackContext(id, callbacks);
        try
        {
            // If Dispose already failed this waiter with the explicit "closed" error, surface
            // that error instead of the generic unavailable message.
            if (Volatile.Read(ref _closed) != 0 && !tcs.Task.IsCompleted)
                throw CreateUnavailableException();
            await _frames.WriteSerializedAsync(frame, cancellationToken).ConfigureAwait(false);
            if (Volatile.Read(ref _closed) != 0 && !tcs.Task.IsCompleted)
                throw CreateUnavailableException();
            using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            var started = Environment.TickCount64;
            while (true)
            {
                var completed = await Task.WhenAny(tcs.Task, Task.Delay(RequestPollInterval, cancellationToken)).ConfigureAwait(false);
                if (completed == tcs.Task)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                var lastActivity = Math.Max(started, Interlocked.Read(ref _lastActivityTicks));
                // A host callback the worker is still waiting for (password/overwrite dialog)
                // or a paused operation is driven by the host, not by the worker; silence during
                // those states is expected. "Still waiting" is precise: the handler finishing,
                // the worker reporting its own callback timeout (callbackAbandoned) or the
                // owning request ending all drop the callback from this count, so an orphaned
                // UI handler left behind by a timed-out callback never disables this deadline.
                if (!_respondedRequestIds.ContainsKey(id) &&
                    Volatile.Read(ref _pendingHostCallbacks) == 0 &&
                    Volatile.Read(ref _pausedControls) == 0 &&
                    Environment.TickCount64 - lastActivity >= (long)requestTimeout.TotalMilliseconds)
                {
                    FaultUnresponsiveWorker();
                    throw new HelloZipException(
                        CoreText.L("引擎工作进程长时间无响应，已终止该进程。", "The engine worker stopped responding and was terminated."),
                        unchecked((int)0x800705B4));
                }
            }
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidDataException)
        {
            // Real write/protocol failures on the pipe are fatal for this worker.
            CompleteFault(exception);
            throw CreateUnavailableException();
        }
        finally
        {
            // The request frame can carry a Base64-encoded password; never leave it in memory.
            if (frame.Length > 0)
                CryptographicOperations.ZeroMemory(frame);
            // Fallback cleanup: the response path normally removes these after the notification
            // drain (or immediately when there is nothing to drain); cancellation/dispose can get
            // here earlier, and the deferred completion must then be a harmless no-op.
            RemovePendingRequest(id);
            lock (_progressSync) _progressChains.Remove(id);
            // The worker has answered / failed / been abandoned for this request, so it is no
            // longer waiting for any callback of this request. Handlers still stuck in user code
            // are orphans: stop counting them as pending and give their gate slots back.
            AbandonPendingCallbacks(id);
            if (callbacks is not null) _owner.UnregisterCallbackContext(id);
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_lifetimeCts.IsCancellationRequested)
            {
                JsonElement? frame;
                try
                {
                    frame = await _frames.ReadAsync(_lifetimeCts.Token).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    // The frame length was fully consumed before parsing, so the stream stays
                    // aligned: drop the malformed frame and keep reading instead of faulting.
                    continue;
                }
                if (frame is null)
                {
                    CompleteFault(null);
                    break;
                }
                Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
                if (frame.Value.ValueKind != JsonValueKind.Object)
                    continue;
                if (!frame.Value.TryGetProperty("type", out var typeElement) ||
                    typeElement.ValueKind != JsonValueKind.String)
                    continue;
                var type = typeElement.GetString();
                if (type == "response")
                {
                    HandleResponse(frame.Value);
                }
                else if (type == "request")
                {
                    OnWorkerCallbackRequest(frame.Value);
                }
                else if (type == "notification")
                {
                    HandleNotification(frame.Value);
                }
            }
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            CompleteFault(exception);
        }
    }

    private void HandleResponse(JsonElement frame)
    {
        if (!frame.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id)) return;
        if (!_pending.TryGetValue(id, out var waiter)) return;
        // A valid response for this id has arrived. Keep the waiter in _pending until its queued
        // notification callbacks have drained: Dispose/cancellation can still find and release the
        // deferred waiter, and the timeout monitor must not kill the (healthy) worker for time
        // spent inside a local Progress/FileCommitted handler.
        // TryAdd also ignores a duplicate response for an id that was already answered.
        if (!_respondedRequestIds.TryAdd(id, 0)) return;
        Task progressDrain;
        lock (_progressSync)
        {
            progressDrain = _progressChains.TryGetValue(id, out var chain) ? chain : Task.CompletedTask;
            _progressChains.Remove(id);
        }
        if (progressDrain.IsCompleted)
        {
            CompleteResponse(waiter, frame);
            RemovePendingRequest(id);
            return;
        }
        // Never block the protocol reader on a caller progress handler; complete this waiter
        // as soon as the progress callbacks queued before its response have finished.
        _ = progressDrain.ContinueWith(
            _ =>
            {
                try { CompleteResponse(waiter, frame); }
                finally { RemovePendingRequest(id); }
            },
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Drops the waiter and the responded marker together (idempotent).</summary>
    private void RemovePendingRequest(long id)
    {
        _pending.TryRemove(id, out _);
        _respondedRequestIds.TryRemove(id, out _);
    }

    // ---- Worker-originated host callback lifecycle ----------------------------------------

    /// <summary>One worker callback request and the pending/gate bookkeeping that belongs to it.</summary>
    private sealed class ActiveHostCallback
    {
        private readonly WorkerConnection _connection;
        private int _pendingReleased;
        private int _gateHeld;

        public ActiveHostCallback(WorkerConnection connection, long callbackId, long contextId)
        {
            _connection = connection;
            CallbackId = callbackId;
            ContextId = contextId;
        }

        public long CallbackId { get; }
        public long ContextId { get; }

        /// <summary>True once the callback no longer counts as pending (finished or orphaned).</summary>
        public bool IsReleased => Volatile.Read(ref _pendingReleased) != 0;

        public void MarkGateHeld() => Volatile.Write(ref _gateHeld, 1);

        /// <summary>Gives back the callback gate slot if this callback currently owns one (at most once).</summary>
        public void ReleaseGate()
        {
            if (Interlocked.Exchange(ref _gateHeld, 0) != 0)
                _connection.ReleaseCallbackGate();
        }

        /// <summary>Drops the pending count and index entry exactly once; true for the caller that did it.</summary>
        public bool ReleasePending()
        {
            if (Interlocked.Exchange(ref _pendingReleased, 1) != 0)
                return false;
            _connection.ReleasePendingCallback(this);
            return true;
        }
    }

    private static long GetContextId(JsonElement frame) =>
        frame.TryGetProperty("contextId", out var contextElement) &&
        contextElement.ValueKind == JsonValueKind.Number && contextElement.TryGetInt64(out var contextId)
            ? contextId
            : 0;

    private void OnWorkerCallbackRequest(JsonElement frame)
    {
        // Without a request id the frame cannot be answered; drop it without tracking it.
        if (!frame.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var callbackId))
            return;
        var callback = new ActiveHostCallback(this, callbackId, GetContextId(frame));
        if (!_activeHostCallbacks.TryAdd(callbackId, callback))
            return; // duplicate callback id: only the first one owns the pending lifecycle
        Interlocked.Increment(ref _pendingHostCallbacks);
        var request = frame.Clone();
        _ = Task.Run(() => RunHostCallbackAsync(callback, request));
    }

    /// <summary>
    /// Runs one host callback handler. Handlers may block in UI code for an arbitrarily long
    /// time after the worker has already given up waiting for them; such orphans must not keep a
    /// gate slot or the request's pending count forever.
    /// </summary>
    private async Task RunHostCallbackAsync(ActiveHostCallback callback, JsonElement frame)
    {
        var gateHeld = false;
        try
        {
            try
            {
                await _workerCallbackGate.WaitAsync(_lifetimeCts.Token).ConfigureAwait(false);
                gateHeld = true;
                callback.MarkGateHeld();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            // The owning request may have completed/timed out while this task waited for a slot.
            if (callback.IsReleased)
                return;
            await HandleWorkerRequestAsync(frame).ConfigureAwait(false);
        }
        catch
        {
            // HandleWorkerRequestAsync reports handler failures itself. A late/orphan task must
            // never escape as an unobserved exception (for example a write to a closed pipe).
        }
        finally
        {
            // Release the slot on every path, including an acquisition that raced with abandonment
            // (AbandonPendingCallbacks may have run before MarkGateHeld was recorded).
            if (gateHeld)
                callback.ReleaseGate();
            callback.ReleasePending();
            Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
        }
    }

    private void ReleaseCallbackGate()
    {
        try { _workerCallbackGate.Release(); }
        catch (ObjectDisposedException) { }
        catch (SemaphoreFullException) { }
    }

    private void ReleasePendingCallback(ActiveHostCallback callback)
    {
        _activeHostCallbacks.TryRemove(callback.CallbackId, out _);
        Interlocked.Decrement(ref _pendingHostCallbacks);
    }

    /// <summary>
    /// The host request <paramref name="contextId"/> is over (answered, failed, timed out or the
    /// connection was disposed). Stop treating its still-running callbacks as things the worker
    /// waits for and give back their gate slots. Late responses from those orphan handlers are
    /// ignored by the worker (it already removed the callback waiter) or fail harmlessly if the
    /// pipe is gone.
    /// </summary>
    private void AbandonPendingCallbacks(long contextId)
    {
        if (!_activeHostCallbacks.IsEmpty)
        {
            foreach (var pair in _activeHostCallbacks)
            {
                var callback = pair.Value;
                if (callback.ContextId != contextId)
                    continue;
                if (callback.ReleasePending())
                    callback.ReleaseGate();
            }
        }
    }

    private static void CompleteResponse(TaskCompletionSource<JsonElement> waiter, JsonElement frame)
    {
        try
        {
            var ok = frame.TryGetProperty("ok", out var okElement) && okElement.ValueKind == JsonValueKind.True;
            if (ok)
            {
                waiter.TrySetResult(frame.TryGetProperty("result", out var result) ? result.Clone() : default);
                return;
            }
            WorkerError? error = null;
            if (frame.TryGetProperty("error", out var errorElement) &&
                errorElement.ValueKind == JsonValueKind.Object)
            {
                try { error = errorElement.Deserialize<WorkerError>(WorkerProtocol.JsonOptions); }
                catch (JsonException) { error = null; }
            }
            var hr = error?.Hresult ?? unchecked((int)0x80004005);
            waiter.TrySetException(string.IsNullOrWhiteSpace(error?.Message)
                ? new HelloZipException(CoreText.L("引擎工作进程报告操作失败。", "The engine worker reported that the operation failed."), hr, error?.NativeDetail)
                : HelloZipException.FromComposed(error!.Message, hr, error.NativeDetail));
        }
        catch (Exception exception)
        {
            // A malformed response must fail only this request instead of escaping the read loop
            // (which used to fault the connection while the already-removed waiter hung).
            waiter.TrySetException(new HelloZipException(
                CoreText.L("引擎工作进程返回了无法解析的响应。", "The engine worker returned an unreadable response."),
                unchecked((int)0x80004005), exception.Message));
        }
    }

    private void HandleNotification(JsonElement frame)
    {
        if (!frame.TryGetProperty("method", out var methodElement) ||
            methodElement.ValueKind != JsonValueKind.String)
            return;
        var method = methodElement.GetString();
        var contextId = frame.TryGetProperty("contextId", out var contextElement) && contextElement.TryGetInt64(out var cid) ? cid : 0;
        if (!frame.TryGetProperty("params", out var paramsElement)) return;
        // The worker explicitly stopped waiting for one of its callback requests (its own
        // callback timeout fired). The host handler may still be blocked in UI code, but the
        // worker no longer waits for it: drop it from the pending count and hand its callback
        // slot back right now. This notification is about a callback, not the operation's
        // result, so it must be handled even if the main request already ended.
        if (method == "callbackAbandoned")
        {
            if (paramsElement.ValueKind == JsonValueKind.Object &&
                paramsElement.TryGetProperty("callbackId", out var callbackIdElement) &&
                callbackIdElement.TryGetInt64(out var abandonedId) &&
                _activeHostCallbacks.TryGetValue(abandonedId, out var abandoned))
            {
                if (abandoned.ReleasePending())
                    abandoned.ReleaseGate();
            }
            return;
        }
        // A notification's contextId is the id of the in-flight host request it belongs to. The
        // worker queues notifications before the matching response, so a frame for an unknown or
        // already-finished request is stale: dropping it avoids invoking a finished operation's
        // callbacks and leaking an entry in _progressChains that no response will drain.
        // Notifications for an unknown/finished request are stale; notifications for a request
        // whose response was already read are stale too (the worker queues notifications before
        // its response, so nothing legitimate may arrive after the responded marker is set).
        if (!_pending.ContainsKey(contextId) || _respondedRequestIds.ContainsKey(contextId)) return;
        if (method == "progress")
        {
            try
            {
                var progress = paramsElement.Deserialize<WorkerProgressParams>(WorkerProtocol.JsonOptions);
                if (progress is null) return;
                // Background keep-alive frames only refresh _lastActivityTicks (already done by
                // the reader when the frame arrived). They must never invoke a user Progress
                // handler, which would see a synthetic empty snapshot.
                if (progress.Heartbeat) return;
                // Never invoke caller progress handlers on the protocol reader thread: a blocking
                // handler would stall every response, callback request and cancellation signal.
                // Chain per request so the matching response waiter observes them in order.
                var owner = _owner;
                lock (_progressSync)
                {
                    var previous = _progressChains.TryGetValue(contextId, out var existing)
                        ? existing : Task.CompletedTask;
                    _progressChains[contextId] = previous.ContinueWith(
                        _ => owner.HandleProgress(contextId, progress),
                        CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                }
            }
            catch
            {
                // Progress is best-effort and must never break the protocol reader.
            }
            return;
        }
        if (method == "fileCommitted")
        {
            if (paramsElement.ValueKind != JsonValueKind.Object ||
                !paramsElement.TryGetProperty("paths", out var pathsElement) ||
                pathsElement.ValueKind != JsonValueKind.Array)
                return;
            List<string> paths;
            try
            {
                paths = new List<string>(pathsElement.GetArrayLength());
                foreach (var item in pathsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    var path = item.GetString();
                    if (!string.IsNullOrEmpty(path)) paths.Add(path);
                }
            }
            catch
            {
                return;
            }
            if (paths.Count == 0) return;
            // Batched committed paths share the per-request chain with progress so the response
            // waiter only completes after every notified path has reached the caller callback.
            var owner = _owner;
            lock (_progressSync)
            {
                var previous = _progressChains.TryGetValue(contextId, out var existing)
                    ? existing : Task.CompletedTask;
                _progressChains[contextId] = previous.ContinueWith(
                    _ => owner.HandleCommittedFiles(contextId, paths),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    private async Task HandleWorkerRequestAsync(JsonElement frame)
    {
        long id = 0;
        var hasId = frame.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out id);
        try
        {
            var method = frame.TryGetProperty("method", out var methodElement) &&
                         methodElement.ValueKind == JsonValueKind.String
                ? methodElement.GetString() ?? string.Empty
                : string.Empty;
            var contextId = frame.TryGetProperty("contextId", out var contextElement) && contextElement.TryGetInt64(out var cid) ? cid : 0;
            var parameters = frame.TryGetProperty("params", out var paramsElement) ? paramsElement : default;
            if (!hasId)
            {
                // Without a request id the frame cannot be answered; drop it without
                // faulting the transport loop.
                return;
            }
            if (method.Length == 0)
                throw new HelloZipException(CoreText.L("工作进程回调缺少方法名。", "Worker callback is missing its method name."), unchecked((int)0x80004001));
            var result = await _owner.HandleWorkerCallbackAsync(method, parameters, contextId).ConfigureAwait(false);
            await _frames.WriteAsync(new { type = "response", id, ok = true, result }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (!hasId) return;
            var hr = exception is HelloZipException hz ? hz.HResultCode : unchecked((int)0x80004005);
            try
            {
                await _frames.WriteAsync(new
                {
                    type = "response",
                    id,
                    ok = false,
                    error = new WorkerError { Hresult = hr, Message = exception.Message },
                }).ConfigureAwait(false);
            }
            catch
            {
                // The pipe is already gone; the worker side will fail its callback wait.
            }
        }
    }

    private async Task MonitorControlAsync(
        int controlId, ArchiveControl control, bool initiallyPaused, bool initiallyCancelled,
        SemaphoreSlim wake, CancellationToken cancellationToken)
    {
        var lastPaused = initiallyPaused;
        var lastCancelled = initiallyCancelled;
        var pauseHeld = false;
        if (lastPaused)
        {
            Interlocked.Increment(ref _pausedControls);
            pauseHeld = true;
        }
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var cancelled = control.IsCancellationRequested;
                var paused = control.IsPaused;
                // While the host keeps the operation paused the worker emits no frames by design;
                // suspend the inactivity deadline for the whole paused interval.
                if (paused && !pauseHeld)
                {
                    Interlocked.Increment(ref _pausedControls);
                    pauseHeld = true;
                    Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
                }
                else if (!paused && pauseHeld)
                {
                    Interlocked.Decrement(ref _pausedControls);
                    pauseHeld = false;
                    Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
                }
                if (cancelled && !lastCancelled)
                {
                    await SendRequestAsync("cancel", new WorkerControlParams { ControlId = controlId }, null, cancellationToken)
                        .ConfigureAwait(false);
                    lastCancelled = true;
                }
                if (paused != lastPaused)
                {
                    await SendRequestAsync(paused ? "pause" : "resume", new WorkerControlParams { ControlId = controlId }, null, cancellationToken)
                        .ConfigureAwait(false);
                    lastPaused = paused;
                }
                await wake.WaitAsync(20, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is HelloZipException or IOException or ObjectDisposedException)
        {
            // The operation request's own waiter will surface the worker failure,
            // or the control was disposed after completion.
        }
        finally
        {
            if (pauseHeld)
            {
                Interlocked.Decrement(ref _pausedControls);
                Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
            }
        }
    }

    public async Task<JsonElement> SendWithControlAsync(
        int controlId, string method, object parameters, ArchiveControl? control,
        bool initiallyPaused, bool initiallyCancelled,
        WorkerCallbackContext? callbacks, CancellationToken cancellationToken = default)
    {
        if (control is null)
            return await SendRequestAsync(method, parameters, callbacks, cancellationToken).ConfigureAwait(false);

        using var monitorCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var wake = new SemaphoreSlim(0, 1);
        void OnStateChanged()
        {
            try
            {
                if (wake.CurrentCount == 0) wake.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        control.StateChanged += OnStateChanged;
        Task<JsonElement>? request = null;
        Task? monitor = null;
        try
        {
            request = SendRequestAsync(method, parameters, callbacks, cancellationToken);
            monitor = MonitorControlAsync(
                controlId, control, initiallyPaused, initiallyCancelled, wake, monitorCts.Token);
            return await request.ConfigureAwait(false);
        }
        finally
        {
            control.StateChanged -= OnStateChanged;
            monitorCts.Cancel();
            if (monitor is not null)
            {
                try { await monitor.ConfigureAwait(false); } catch { }
            }
            if (request is not null)
            {
                // Avoid an unobserved task if a caller-side cancellation stopped before awaiting it.
                _ = request.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _gracefulClose, 1);
        if (Volatile.Read(ref _closed) == 0)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                // SendRequestAsync refuses to write after _disposed, so perform the shutdown write directly
                // through a small helper that bypasses the public alive check. The shutdown frame itself
                // is written without cancellation once it starts (a partial frame would corrupt the pipe),
                // so never wait for it synchronously without a bound: a wedged pipe must not hang Dispose.
                var shutdown = SendShutdownBestEffort(cts.Token);
                if (!shutdown.Wait(TimeSpan.FromMilliseconds(500)))
                {
                    _ = shutdown.ContinueWith(
                        static task => _ = task.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            catch
            {
            }
        }
        // Explicit disposal is a deliberate shutdown: wake every still-pending request with a
        // clear error before marking the connection closed, so a request that registered just
        // before Dispose observes "closed" rather than the generic unavailable error. Otherwise
        // a paused/blocked operation would wait forever after engine.Dispose() returns.
        var disposedFailure = new HelloZipException(CoreText.L("引擎工作进程已关闭。", "The engine worker has been closed."), unchecked((int)0x80004005));
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var waiter)) waiter.TrySetException(disposedFailure);
        }
        Interlocked.Exchange(ref _closed, 1);
        _respondedRequestIds.Clear();
        lock (_progressSync) _progressChains.Clear();
        try { _lifetimeCts.Cancel(); } catch { }
        try { _pipe.Dispose(); } catch { }
        try
        {
            if (!_process.HasExited)
            {
                if (!_process.WaitForExit(500))
                {
                    try { _process.Kill(entireProcessTree: true); } catch { }
                    _process.WaitForExit(500);
                }
            }
        }
        catch { }
        try { _job.Dispose(); } catch { }
        try { _readerTask.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
        try { _stdoutTask.WaitAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
        try { _stderrTask.WaitAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
        try { _process.Dispose(); } catch { }
        // Q4 (CA2213): release the connection-owned synchronization primitives after every
        // background loop has been waited for above.
        try { _lifetimeCts.Dispose(); } catch { }
        try { _workerCallbackGate.Dispose(); } catch { }
    }

    private async Task SendShutdownBestEffort(CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref s_nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await _frames.WriteAsync(new { type = "request", id, method = "shutdown", @params = new { } }, cancellationToken).ConfigureAwait(false);
            using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private void CompleteFault(Exception? exception)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        if (Volatile.Read(ref _gracefulClose) != 0)
        {
            _faultMessage = CoreText.L("引擎工作进程已关闭。", "The engine worker has been closed.");
        }
        else
        {
            int? exitCode = null;
            try
            {
                if (_process.WaitForExit(2500)) exitCode = _process.ExitCode;
                else
                {
                    // A lost protocol connection without a process exit is still fatal for this worker.
                    try { _process.Kill(entireProcessTree: true); } catch { }
                }
            }
            catch { }
            if (exitCode.HasValue)
            {
                _faultMessage = CoreText.F(
                    "引擎工作进程异常退出（0x{0:X8}）。主界面未受影响，请检查压缩包是否损坏或恶意构造。",
                    "The engine worker exited unexpectedly (0x{0:X8}). The main window is unaffected; check whether the archive is damaged or maliciously crafted.",
                    unchecked((uint)exitCode.Value));
            }
            else
            {
                _faultMessage = CoreText.L(
                    "引擎工作进程连接异常中断，主界面未受影响；可以重试或检查压缩包是否损坏或恶意构造。",
                    "The engine worker connection was interrupted unexpectedly; the main window is unaffected. Retry or check whether the archive is damaged or maliciously crafted.");
            }
        }
        var failure = CreateUnavailableException();
        var hadPending = false;
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var waiter))
            {
                hadPending = true;
                waiter.TrySetException(failure);
            }
        }
        _respondedRequestIds.Clear();
        lock (_progressSync) _progressChains.Clear();
        if (Volatile.Read(ref _gracefulClose) == 0 && !hadPending)
            Interlocked.Exchange(ref _unexpectedFault, 1);
    }

    private void FaultUnresponsiveWorker()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        _faultHresult = unchecked((int)0x800705B4);
        Volatile.Write(ref _faultMessage, CoreText.L("引擎工作进程长时间无响应，已终止该进程。", "The engine worker stopped responding and was terminated."));
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        var failure = CreateUnavailableException();
        DrainPendingRequests(failure, clearChains: true);
        try { _lifetimeCts.Cancel(); } catch { }
        try { _pipe.Dispose(); } catch { }
    }

    private void DrainPendingRequests(Exception failure, bool clearChains)
    {
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var waiter))
                waiter.TrySetException(failure);
        }
        _respondedRequestIds.Clear();
        if (clearChains)
        {
            lock (_progressSync)
                _progressChains.Clear();
        }
    }

    private HelloZipException CreateUnavailableException()
    {
        var message = Volatile.Read(ref _faultMessage) ?? CoreText.L("引擎工作进程不可用。", "The engine worker is unavailable.");
        // Q5: attach a redacted tail of the worker's stderr so crash/timeout reports are
        // actionable without leaking passwords or tokens.
        var stderr = HelloZip.Core.Diagnostics.DiagnosticsReport.Redact(StderrTail);
        if (!string.IsNullOrWhiteSpace(stderr))
            message += " | worker stderr: " + HelloZip.Core.Diagnostics.DiagnosticsReport.Tail(stderr, 800);
        return new HelloZipException(message, _faultHresult);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    private async Task DrainStdoutAsync()
    {
        try
        {
            var buffer = new char[1024];
            while (await _process.StandardOutput.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false) > 0)
            {
                // Discard any stray stdout emitted by native backends so CLI --json stays clean.
            }
        }
        catch
        {
            // stdout drain is best-effort only.
        }
    }

    private async Task DrainStderrAsync()
    {
        try
        {
            var buffer = new char[1024];
            while (true)
            {
                var read = await _process.StandardError.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (read <= 0) break;
                lock (_stderr)
                {
                    _stderr.Append(buffer, 0, read);
                    // Keep the latest 4096 characters (true rolling tail) so crash diagnostics are preserved.
                    if (_stderr.Length > 4096)
                        _stderr.Remove(0, _stderr.Length - 4096);
                }
            }
        }
        catch
        {
            // stderr is diagnostic only.
        }
    }
}
