using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelloZip.Core.Interop;

namespace HelloZip.Core.Worker;

/// <summary>Host-side connection to one HelloZip.Worker.exe process.</summary>
internal sealed class WorkerConnection : IDisposable
{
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
    private long _nextId;
    private int _closed;
    private int _disposed;
    private int _gracefulClose;
    private int _unexpectedFault;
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
            using var connectCts = new CancellationTokenSource(15000);
            var connectTask = pipe.ConnectAsync(connectCts.Token);
            var finished = await Task.WhenAny(connectTask, exitedTcs.Task).ConfigureAwait(false);
            if (finished == exitedTcs.Task && !connectTask.IsCompletedSuccessfully)
            {
                connectCts.Cancel();
                try { await connectTask.ConfigureAwait(false); } catch { }
                var exitCode = await exitedTcs.Task.ConfigureAwait(false);
                throw new IOException(
                    $"Worker process exited before connecting (exit code 0x{unchecked((uint)exitCode):X8}).");
            }
            await connectTask.ConfigureAwait(false);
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
                null, CancellationToken.None).ConfigureAwait(false);
            await connection.SendRequestAsync(
                "createEngine", new { zsPath, officialPath },
                null, CancellationToken.None).ConfigureAwait(false);
            return connection;
        }
        catch (HelloZipException)
        {
            connection?.Dispose();
            throw;
        }
        catch (Exception exception)
        {
            var detail = exception is Win32Exception win32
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

    /// <summary>
    /// Sends a host request. If callbacks is non-null, the owner registers it under the request id
    /// before the frame is sent, so worker-originated callback requests can find it.
    /// </summary>
    public async Task<JsonElement> SendRequestAsync(
        string method, object? parameters, WorkerCallbackContext? callbacks, CancellationToken cancellationToken = default)
    {
        if (!IsAlive)
            throw CreateUnavailableException();
        var id = Interlocked.Increment(ref _nextId);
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
        _pending[id] = tcs;
        if (callbacks is not null) _owner.RegisterCallbackContext(id, callbacks);
        try
        {
            if (Volatile.Read(ref _closed) != 0)
                throw CreateUnavailableException();
            await _frames.WriteSerializedAsync(frame, cancellationToken).ConfigureAwait(false);
            if (Volatile.Read(ref _closed) != 0 && !tcs.Task.IsCompleted)
                throw CreateUnavailableException();
            using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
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
                if (!frame.Value.TryGetProperty("type", out var typeElement)) continue;
                var type = typeElement.GetString();
                if (type == "response")
                {
                    HandleResponse(frame.Value);
                }
                else if (type == "request")
                {
                    var request = frame.Value.Clone();
                    _ = Task.Run(() => HandleWorkerRequestAsync(request));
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
        var ok = frame.TryGetProperty("ok", out var okElement) && okElement.ValueKind == JsonValueKind.True;
        if (ok)
        {
            waiter.TrySetResult(frame.TryGetProperty("result", out var result) ? result.Clone() : default);
            return;
        }
        var error = frame.TryGetProperty("error", out var errorElement)
            ? errorElement.Deserialize<WorkerError>(WorkerProtocol.JsonOptions)
            : null;
        var hr = error?.Hresult ?? unchecked((int)0x80004005);
        var message = string.IsNullOrWhiteSpace(error?.Message) ? "引擎工作进程报告操作失败。" : error!.Message;
        waiter.TrySetException(new HelloZipException("引擎工作进程报告操作失败", hr, message));
    }

    private void HandleNotification(JsonElement frame)
    {
        if (!frame.TryGetProperty("method", out var methodElement) || methodElement.GetString() != "progress") return;
        var contextId = frame.TryGetProperty("contextId", out var contextElement) && contextElement.TryGetInt64(out var cid) ? cid : 0;
        if (!frame.TryGetProperty("params", out var paramsElement)) return;
        try
        {
            var progress = paramsElement.Deserialize<WorkerProgressParams>(WorkerProtocol.JsonOptions);
            if (progress is not null) _owner.HandleProgress(contextId, progress);
        }
        catch
        {
            // Progress is best-effort and must never break the protocol reader.
        }
    }

    private async Task HandleWorkerRequestAsync(JsonElement frame)
    {
        if (!frame.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id)) return;
        var method = frame.TryGetProperty("method", out var methodElement)
            ? methodElement.GetString() ?? string.Empty : string.Empty;
        var contextId = frame.TryGetProperty("contextId", out var contextElement) && contextElement.TryGetInt64(out var cid) ? cid : 0;
        var parameters = frame.TryGetProperty("params", out var paramsElement) ? paramsElement : default;
        try
        {
            var result = await _owner.HandleWorkerCallbackAsync(method, parameters, contextId).ConfigureAwait(false);
            await _frames.WriteAsync(new { type = "response", id, ok = true, result }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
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
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var cancelled = control.IsCancellationRequested;
                var paused = control.IsPaused;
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
        try
        {
            if (Volatile.Read(ref _closed) == 0)
            {
                using var cts = new CancellationTokenSource(1500);
                // SendRequestAsync refuses to write after _disposed, so perform the shutdown write directly
                // through a small helper that bypasses the public alive check.
                SendShutdownBestEffort(cts.Token).GetAwaiter().GetResult();
            }
        }
        catch
        {
        }
        // Explicit disposal is a deliberate shutdown: wake every still-pending request with a
        // clear error before cancelling the reader. Otherwise a paused/blocked operation would
        // wait forever after engine.Dispose() returns.
        Interlocked.Exchange(ref _closed, 1);
        var disposedFailure = new HelloZipException("引擎工作进程已关闭。", unchecked((int)0x80004005));
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var waiter)) waiter.TrySetException(disposedFailure);
        }
        try { _lifetimeCts.Cancel(); } catch { }
        try { _pipe.Dispose(); } catch { }
        try
        {
            if (!_process.HasExited)
            {
                if (!_process.WaitForExit(3000))
                {
                    try { _process.Kill(entireProcessTree: true); } catch { }
                    _process.WaitForExit(2000);
                }
            }
        }
        catch { }
        try { _job.Dispose(); } catch { }
        try { _readerTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
        try { _stdoutTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
        try { _stderrTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
        try { _process.Dispose(); } catch { }
    }

    private async Task SendShutdownBestEffort(CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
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
        if (Volatile.Read(ref _gracefulClose) == 0 && !hadPending)
            Interlocked.Exchange(ref _unexpectedFault, 1);
    }

    private HelloZipException CreateUnavailableException()
    {
        var message = Volatile.Read(ref _faultMessage) ?? "引擎工作进程不可用。";
        return new HelloZipException(message, _faultHresult);
    }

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
