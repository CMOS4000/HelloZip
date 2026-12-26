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
    // Per-request chain of progress callbacks. Progress frames arrive before the matching
    // response; the response waiter completes only after those callbacks have run, so a
    // caller that inspects progress state right after the operation returns sees every
    // notification the worker sent (the previous fire-and-forget Task.Run raced the response).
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
    // The worker legitimately stays silent while it waits for a host callback (password or
    // overwrite dialog) or while a host-requested pause is in effect; neither is "unresponsive".
    private int _pendingHostCallbacks;
    private int _pausedControls;
    private string? _faultMessage;
    private int _faultHresult = unchecked((int)0x80004005);

    public int ProcessId => _process.Id;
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
                $"找不到隔离引擎工作进程：'{workerPath}'。请确认 HelloZip.Worker.exe 与主程序位于同一目录。",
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
            process = Process.Start(startInfo)
                ?? throw new HelloZipException("无法启动隔离引擎工作进程。", unchecked((int)0x80004005));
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
                    "隔离引擎工作进程的命名管道服务端身份校验失败。",
                    unchecked((int)0x8007052E));
            }
            frames = new JsonFrameStream(pipe);
            connection = new WorkerConnection(owner, process, job, pipe, frames);
            // Ownership moved into the connection. Clear local cleanup handles before handshake.
            job = null;
            process = null;
            pipe = null;
            frames = null;
            connection._readerTask = Task.Run(connection.ReadLoopAsync);
            await connection.SendRequestAsync(
                "hello", new { protocolVersion = WorkerProtocol.Version, token },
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
                var stderr = connection.StderrTail;
                connection.Dispose();
                if (!string.IsNullOrWhiteSpace(stderr)) detail += " | worker stderr: " + stderr.Trim();
                throw new HelloZipException(
                    "隔离引擎工作进程启动或握手失败。", unchecked((int)0x80004005), detail);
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
            throw new HelloZipException("隔离引擎工作进程启动或握手失败。", unchecked((int)0x80004005), detail);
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
                "无法序列化发送给引擎工作进程的请求。", unchecked((int)0x80070057), exception.Message);
        }
        if (frame.Length <= 0 || frame.Length > WorkerProtocol.MaxFrameBytes)
        {
            throw new HelloZipException(
                "发送给引擎工作进程的请求过大，超过单帧 16 MiB 的协议上限。",
                unchecked((int)0x80070057),
                $"Request frame is {frame.Length} bytes; limit is {WorkerProtocol.MaxFrameBytes} bytes.");
        }
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Progress-reporting operations use the inactivity interval between frames; silent
        // requests (hash, metadata, open) get their own deadline so a wedged native call can
        // never hang the caller forever.
        var requestTimeout = callbacks?.Progress is not null ? RequestInactivityTimeout : SilentRequestTimeout;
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
                var completed = await Task.WhenAny(tcs.Task, Task.Delay(1000, cancellationToken)).ConfigureAwait(false);
                if (completed == tcs.Task)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                var lastActivity = Math.Max(started, Interlocked.Read(ref _lastActivityTicks));
                // A pending host callback (password/overwrite dialog) or a paused operation is
                // driven by the host, not by the worker; silence during those states is expected.
                if (Volatile.Read(ref _pendingHostCallbacks) == 0 &&
                    Volatile.Read(ref _pausedControls) == 0 &&
                    Environment.TickCount64 - lastActivity >= (long)requestTimeout.TotalMilliseconds)
                {
                    FaultUnresponsiveWorker();
                    throw new HelloZipException(
                        "引擎工作进程长时间无响应，已终止该进程。",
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
            _pending.TryRemove(id, out _);
            if (callbacks is not null) _owner.UnregisterCallbackContext(id);
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_lifetimeCts.IsCancellationRequested)
            {
                var frame = await _frames.ReadAsync(_lifetimeCts.Token).ConfigureAwait(false);
                if (frame is null)
                {
                    CompleteFault(null);
                    break;
                }
                Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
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
                    var request = frame.Value.Clone();
                    await _workerCallbackGate.WaitAsync(_lifetimeCts.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref _pendingHostCallbacks);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await HandleWorkerRequestAsync(request).ConfigureAwait(false);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _pendingHostCallbacks);
                            Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
                            _workerCallbackGate.Release();
                        }
                    });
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
        if (!_pending.TryRemove(id, out var waiter)) return;
        Task progressDrain;
        lock (_progressSync)
        {
            progressDrain = _progressChains.TryGetValue(id, out var chain) ? chain : Task.CompletedTask;
            _progressChains.Remove(id);
        }
        if (progressDrain.IsCompleted)
        {
            CompleteResponse(waiter, frame);
            return;
        }
        // Never block the protocol reader on a caller progress handler; complete this waiter
        // as soon as the progress callbacks queued before its response have finished.
        _ = progressDrain.ContinueWith(
            _ => CompleteResponse(waiter, frame), TaskScheduler.Default);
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
                ? new HelloZipException("引擎工作进程报告操作失败。", hr, error?.NativeDetail)
                : HelloZipException.FromComposed(error!.Message, hr, error.NativeDetail));
        }
        catch (Exception exception)
        {
            // A malformed response must fail only this request instead of escaping the read loop
            // (which used to fault the connection while the already-removed waiter hung).
            waiter.TrySetException(new HelloZipException(
                "引擎工作进程返回了无法解析的响应。", unchecked((int)0x80004005), exception.Message));
        }
    }

    private void HandleNotification(JsonElement frame)
    {
        if (!frame.TryGetProperty("method", out var methodElement) ||
            methodElement.ValueKind != JsonValueKind.String ||
            methodElement.GetString() != "progress")
            return;
        var contextId = frame.TryGetProperty("contextId", out var contextElement) && contextElement.TryGetInt64(out var cid) ? cid : 0;
        if (!frame.TryGetProperty("params", out var paramsElement)) return;
        try
        {
            var progress = paramsElement.Deserialize<WorkerProgressParams>(WorkerProtocol.JsonOptions);
            if (progress is null) return;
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
                throw new HelloZipException("工作进程回调缺少方法名。", unchecked((int)0x80004001));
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
        var disposedFailure = new HelloZipException("引擎工作进程已关闭。", unchecked((int)0x80004005));
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var waiter)) waiter.TrySetException(disposedFailure);
        }
        Interlocked.Exchange(ref _closed, 1);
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
            _faultMessage = "引擎工作进程已关闭。";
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
                _faultMessage = $"引擎工作进程异常退出（0x{unchecked((uint)exitCode.Value):X8}）。主界面未受影响，请检查压缩包是否损坏或恶意构造。";
            }
            else
            {
                _faultMessage = "引擎工作进程连接异常中断，主界面未受影响；可以重试或检查压缩包是否损坏或恶意构造。";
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
        lock (_progressSync) _progressChains.Clear();
        if (Volatile.Read(ref _gracefulClose) == 0 && !hadPending)
            Interlocked.Exchange(ref _unexpectedFault, 1);
    }

    private void FaultUnresponsiveWorker()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        _faultHresult = unchecked((int)0x800705B4);
        Volatile.Write(ref _faultMessage, "引擎工作进程长时间无响应，已终止该进程。");
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        var failure = CreateUnavailableException();
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var waiter))
                waiter.TrySetException(failure);
        }
        try { _lifetimeCts.Cancel(); } catch { }
        try { _pipe.Dispose(); } catch { }
    }

    private HelloZipException CreateUnavailableException()
    {
        var message = Volatile.Read(ref _faultMessage) ?? "引擎工作进程不可用。";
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
                    if (_stderr.Length < 4096) _stderr.Append(buffer, 0, Math.Min(read, 4096 - _stderr.Length));
                }
            }
        }
        catch
        {
            // stderr is diagnostic only.
        }
    }
}
