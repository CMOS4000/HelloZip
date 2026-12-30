using System.Runtime.InteropServices;
using System.Text.Json;
using HelloZip.Core.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace HelloZip.Core.Worker;

internal sealed partial class WorkerConnection
{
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
        Interlocked.Exchange(ref _closed, 1);
        _ = DrainPendingRequests(disposedFailure, clearChains: true);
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
        if (_pending.TryAdd(id, tcs))
            Interlocked.Increment(ref _pendingCount);
        try
        {
            await _frames.WriteAsync(new { type = "request", id, method = "shutdown", @params = new { } }, cancellationToken).ConfigureAwait(false);
            using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            RemovePendingRequest(id);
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
        var hadPending = DrainPendingRequests(failure, clearChains: true);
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

    private bool DrainPendingRequests(Exception failure, bool clearChains)
    {
        var hadPending = false;
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var waiter))
            {
                Interlocked.Decrement(ref _pendingCount);
                hadPending = true;
                waiter.TrySetException(failure);
            }
        }
        _respondedRequestIds.Clear();
        if (clearChains)
        {
            lock (_progressSync)
                _progressChains.Clear();
        }
        return hadPending;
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
                _stderr.Append(buffer, 0, read);
            }
        }
        catch
        {
            // stderr is diagnostic only.
        }
    }
}
