using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using HelloZip.Core;
using HelloZip.Core.Utilities;
using HelloZip.Core.Worker;

namespace HelloZip.Worker;

/// <summary>Single-client, current-user-only worker protocol server.</summary>
internal sealed class WorkerServer : IDisposable
{
    public void Dispose()
    {
        // RunAsync already disposes the frames/engine in CleanupAsync; Dispose covers
        // lifetime/early exit paths and satisfies CA1001/CA2213 for the owned resources.
        try { _engine?.Dispose(); } catch { }
        _engine = null;
        try { _frames?.Dispose(); } catch { }
        try { _lifetime.Dispose(); } catch { }
    }

    /// <summary>
    /// Maximum time a worker callback (password/overwrite/fileCommitted) may wait for the host
    /// to answer. The host freezes its own inactivity deadline while a callback is pending (the
    /// user may legitimately leave a dialog open), so a lost or deadlocked host handler would
    /// otherwise block the single executor forever. Overridable through
    /// the existing test-only environment knob HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS (read once in
    /// the worker process at startup; not part of the wire protocol, inert when unset).
    /// </summary>
    internal static TimeSpan HostCallbackTimeout { get; set; } = ReadHostCallbackTimeout();

    private static TimeSpan ReadHostCallbackTimeout()
    {
        var raw = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS");
        return int.TryParse(raw, out var ms) && ms > 0
            ? TimeSpan.FromMilliseconds(ms)
            : TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// Interval of the worker's independent keep-alive frame for requests whose host explicitly
    /// opted in (heartbeat=true on the request). Unlike native Progress notifications it keeps
    /// running when the engine emits nothing at all - for example during encrypted-item
    /// verification before a delete/rename/append, or before the first native progress callback.
    /// Overridable through the test-only environment knob HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS
    /// (read once at worker startup; default 30 s, clamped to at least 10 ms).
    /// </summary>
    internal static TimeSpan HeartbeatInterval { get; set; } = ReadHeartbeatInterval();

    private static TimeSpan ReadHeartbeatInterval()
    {
        var raw = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS");
        return int.TryParse(raw, out var ms) && ms > 0
            ? TimeSpan.FromMilliseconds(Math.Max(ms, 10))
            : TimeSpan.FromSeconds(30);
    }

    private static int ReadMaxOutboundItems()
    {
        var raw = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_MAX_OUTBOUND");
        return int.TryParse(raw, out var count) && count > 0
            ? Math.Clamp(count, 4, 16384)
            : WorkerProtocol.MaxOutboundItems;
    }

    private static TimeSpan ReadOutboundBackpressureTimeout()
    {
        var raw = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_OUTBOUND_TIMEOUT_MS");
        return int.TryParse(raw, out var ms) && ms > 0
            ? TimeSpan.FromMilliseconds(Math.Max(ms, 10))
            : TimeSpan.FromSeconds(30);
    }

    private readonly string _pipeName;
    private readonly string _token;
    private readonly Channel<HostRequest> _requests = Channel.CreateBounded<HostRequest>(
        new BoundedChannelOptions(WorkerProtocol.MaxPendingRequests) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly Channel<OutboundItem> _outbound;
    private readonly int _maxOutboundProgress;
    private readonly TimeSpan _outboundBackpressureTimeout = ReadOutboundBackpressureTimeout();
    private int _queuedProgress;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _callbackWaiters = new();
    private readonly Dictionary<int, Archive> _archives = new();
    private readonly ControlRegistry _controls = new();
    private readonly ConcurrentDictionary<long, ArchiveControl> _activeControls = new();
    private long _nextActiveControlId;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _progressLock = new();
    private readonly Dictionary<long, long> _lastProgressTicks = new();
    private JsonFrameStream? _frames;
    private Engine? _engine;
    private Task? _readerTask;
    private Task? _writerTask;
    private long _nextCallbackId;
    private int _transportClosed;
    private int _transportFault;
    private volatile bool _shutdownRequested;

    private readonly record struct HostRequest(long Id, string Method, JsonElement Params);

    // Strongly typed outbound frames so the write loop knows which request a too-large response
    // belongs to and can fail just that request without tearing down the transport (R2-CORE-02).
    private abstract record OutboundItem;
    private sealed record OutboundResponse(long RequestId, object? Result) : OutboundItem;
    private sealed record OutboundError(long RequestId, int Hresult, string Message, string? NativeDetail) : OutboundItem;
    private sealed record OutboundCallbackRequest(long CallbackId, string Method, long ContextId, object Parameters) : OutboundItem;
    private sealed record OutboundCallbackAbandoned(long CallbackId) : OutboundItem;
    private sealed record OutboundProgress(long ContextId, WorkerProgressParams Progress) : OutboundItem;
    private sealed record OutboundFileCommittedBatch(long ContextId, List<string> Paths) : OutboundItem;

    public WorkerServer(string pipeName, string token)
    {
        _pipeName = pipeName;
        _token = token;
        var maxOutbound = ReadMaxOutboundItems();
        _maxOutboundProgress = Math.Min(WorkerProtocol.MaxOutboundProgressItems, Math.Max(1, maxOutbound / 2));
        _outbound = Channel.CreateBounded<OutboundItem>(
            new BoundedChannelOptions(maxOutbound)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait,
            });
    }

    public async Task<int> RunAsync()
    {
        using var pipe = new NamedPipeServerStream(
            _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        try
        {
            using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await pipe.WaitForConnectionAsync(connectTimeout.Token).ConfigureAwait(false);
        }
        catch
        {
            return 1;
        }

        _frames = new JsonFrameStream(pipe);
        try
        {
            using var helloTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var hello = await _frames.ReadAsync(helloTimeout.Token).ConfigureAwait(false);
            if (hello is null || !await ValidateHelloAsync(hello.Value).ConfigureAwait(false))
                return 1;
            _readerTask = Task.Run(ReadLoopAsync);
            _writerTask = Task.Run(WriteLoopAsync);
            await ProcessRequestsAsync().ConfigureAwait(false);
            var transportFaulted = Volatile.Read(ref _transportFault) != 0;
            _shutdownRequested = true;
            return transportFaulted ? 1 : 0;
        }
        catch (Exception exception)
        {
            // Never include request payloads (which may contain Base64 secrets) in diagnostics.
            Console.Error.WriteLine("HelloZip.Worker transport error: " + exception.Message);
            return 1;
        }
        finally
        {
            await CleanupAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> ValidateHelloAsync(JsonElement frame)
    {
        if (frame.ValueKind != JsonValueKind.Object)
            return false;
        if (!frame.TryGetProperty("method", out var method) ||
            method.ValueKind != JsonValueKind.String || method.GetString() != "hello" ||
            !frame.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id) ||
            !frame.TryGetProperty("params", out var parameters) || parameters.ValueKind != JsonValueKind.Object)
            return false;
        var supplied = parameters.TryGetProperty("token", out var tokenElement) &&
                       tokenElement.ValueKind == JsonValueKind.String
            ? tokenElement.GetString() ?? string.Empty : string.Empty;
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        var expectedBytes = Encoding.UTF8.GetBytes(_token);
        var tokenOk = suppliedBytes.Length == expectedBytes.Length &&
            CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes);
        Array.Clear(suppliedBytes, 0, suppliedBytes.Length);
        Array.Clear(expectedBytes, 0, expectedBytes.Length);
        if (!tokenOk) return false;
        if (!parameters.TryGetProperty("protocolVersion", out var versionElement) ||
            versionElement.ValueKind != JsonValueKind.Number ||
            !versionElement.TryGetInt32(out var protocolVersion) ||
            protocolVersion != WorkerProtocol.Version)
            return false;
        var english = parameters.TryGetProperty("language", out var languageElement) &&
                      languageElement.ValueKind == JsonValueKind.String &&
                      string.Equals(languageElement.GetString(), "en", StringComparison.OrdinalIgnoreCase);
        CoreText.IsEnglish = english;
        await _frames!.WriteAsync(new
        {
            type = "response",
            id,
            ok = true,
            result = new { protocolVersion = WorkerProtocol.Version },
        }).ConfigureAwait(false);
        return true;
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                JsonElement? frame;
                try
                {
                    frame = await _frames!.ReadAsync(_lifetime.Token).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    // The frame length was fully consumed before parsing, so the stream stays
                    // aligned: ignore the malformed JSON and keep serving later frames.
                    continue;
                }
                if (frame is null)
                    break;
                if (frame.Value.ValueKind != JsonValueKind.Object)
                    continue;
                if (!frame.Value.TryGetProperty("type", out var typeElement) ||
                    typeElement.ValueKind != JsonValueKind.String)
                    continue;
                var type = typeElement.GetString();
                if (type == "response")
                    HandleCallbackResponse(frame.Value);
                else if (type == "request")
                    HandleHostRequest(frame.Value);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!_shutdownRequested)
            {
                Interlocked.Exchange(ref _transportFault, 1);
                Console.Error.WriteLine("HelloZip.Worker protocol read failed: " + exception.Message);
            }
        }
        finally
        {
            HandleTransportClosed();
        }
    }

    private void HandleHostRequest(JsonElement frame)
    {
        if (!frame.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id) ||
            !frame.TryGetProperty("method", out var methodElement) ||
            methodElement.ValueKind != JsonValueKind.String)
            return;
        var method = methodElement.GetString() ?? string.Empty;
        var parameters = frame.TryGetProperty("params", out var paramsElement) ? paramsElement.Clone() : default;

        if (method is "pause" or "resume" or "cancel")
        {
            if (parameters.ValueKind == JsonValueKind.Object &&
                parameters.TryGetProperty("controlId", out var cidElement) && cidElement.TryGetInt32(out var cid))
                _controls.Signal(cid, method);
            EnqueueResponse(id, new { });
            return;
        }

        int? registeredControlId = null;
        if (parameters.ValueKind == JsonValueKind.Object &&
            parameters.TryGetProperty("controlId", out var controlElement) &&
            controlElement.ValueKind == JsonValueKind.Number && controlElement.TryGetInt32(out var controlId))
        {
            // Register before enqueueing so a Pause/Resume/Cancel arriving before the single
            // executor opens the request cannot be lost (and cannot be overwritten later).
            var paused = parameters.TryGetProperty("paused", out var pausedElement) && pausedElement.ValueKind == JsonValueKind.True;
            var canceled = parameters.TryGetProperty("canceled", out var canceledElement) && canceledElement.ValueKind == JsonValueKind.True;
            _controls.Register(controlId, paused, canceled);
            registeredControlId = controlId;
        }
        if (!_requests.Writer.TryWrite(new HostRequest(id, method, parameters)))
        {
            // The request never reaches the executor's finally block, so release the control
            // registered above instead of leaking it until transport shutdown.
            if (registeredControlId is { } rejectedControlId)
                _controls.Complete(rejectedControlId);
            EnqueueError(id, unchecked((int)0x8007000E), "Worker request queue is full.", null);
        }
    }

    private void HandleCallbackResponse(JsonElement frame)
    {
        if (!frame.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id)) return;
        if (!_callbackWaiters.TryRemove(id, out var waiter)) return;
        var ok = frame.TryGetProperty("ok", out var okElement) && okElement.ValueKind == JsonValueKind.True;
        if (ok)
        {
            waiter.TrySetResult(frame.TryGetProperty("result", out var result) ? result.Clone() : default);
            return;
        }
        // A failed host callback (the handler threw, or the host rejected it) is not an empty
        // success. Surface the error to the waiter: password/overwrite already map any failure
        // to their cancel defaults, while the synchronous fileCommitted callback records it and
        // fails the extraction once the native call returns.
        WorkerError? error = null;
        if (frame.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.Object)
        {
            try { error = errorElement.Deserialize<WorkerError>(WorkerProtocol.JsonOptions); }
            catch (JsonException) { error = null; }
        }
        waiter.TrySetException(new HelloZipException(
            string.IsNullOrWhiteSpace(error?.Message)
                ? CoreText.L("主机回调处理失败。", "The host callback failed.")
                : error!.Message,
            error?.Hresult ?? unchecked((int)0x80004005),
            error?.NativeDetail));
    }

    private async Task ProcessRequestsAsync()
    {
        await foreach (var request in _requests.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            // The transport is gone: queued requests can no longer report results or call back.
            if (Volatile.Read(ref _transportClosed) != 0)
                break;
            if (request.Method == "shutdown")
            {
                EnqueueResponse(request.Id, new WorkerShutdownResult());
                break;
            }

            // Test-only seam: simulates a worker wedged inside native code for one request while
            // its pipe read loop still accepts frames (so the host's write does not block). The
            // host's own liveness deadline must then kill the worker. Double opt-in: inert unless
            // a test explicitly sets HELLOZIP_WORKER_TEST_MODE=1 and names the method in
            // HELLOZIP_WORKER_TEST_WEDGE_METHOD.
            var wedgeMethod = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TEST_MODE") == "1"
                ? Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TEST_WEDGE_METHOD")
                : null;
            if (!string.IsNullOrEmpty(wedgeMethod) &&
                string.Equals(request.Method, wedgeMethod, StringComparison.Ordinal))
                Thread.Sleep(Timeout.Infinite);

            // Background keep-alive for requests whose host asked for it (heartbeat=true). It
            // emits the existing progress notification with empty fields on its own timer, so a
            // long phase without any native progress frame still refreshes the host's liveness
            // clock. Raw protocol clients that did not opt in never get these extra frames.
            // Ownership of the returned heartbeat (null when the host did not opt in) transfers
            // to this using declaration; CA2000 cannot follow the StartFor factory return.
#pragma warning disable CA2000
            using var heartbeat = RequestHeartbeat.StartFor(request, TryEnqueueProgress, HeartbeatInterval);
#pragma warning restore CA2000
            try
            {
                object? result;
                try
                {
                    result = Dispatch(request);
                }
                finally
                {
                    // Stop and await the keep-alive loop before the response/error frame is
                    // queued (and on every exception path), so no heartbeat can be emitted after
                    // the response or leak its timer task into the next request.
                    if (heartbeat is not null)
                        await heartbeat.StopAsync().ConfigureAwait(false);
                }
                await EnqueueResponseWithBackpressureAsync(request.Id, result).ConfigureAwait(false);
            }
            catch (HelloZipException exception)
            {
                await EnqueueErrorWithBackpressureAsync(request.Id, exception.HResultCode, exception.Message, exception.NativeDetail).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // Compose the message here so every wire error carries its HRESULT code; the
                // host rehydrates it verbatim instead of double-wrapping it.
                var wire = new HelloZipException(
                    exception.Message, unchecked((int)0x80004005), exception.GetType().Name);
                await EnqueueErrorWithBackpressureAsync(request.Id, wire.HResultCode, wire.Message, wire.NativeDetail).ConfigureAwait(false);
            }
            finally
            {
                if (request.Params.ValueKind == JsonValueKind.Object &&
                    request.Params.TryGetProperty("controlId", out var cidElement) &&
                    cidElement.ValueKind == JsonValueKind.Number && cidElement.TryGetInt32(out var cid))
                    _controls.Complete(cid);
                lock (_progressLock) _lastProgressTicks.Remove(request.Id);
            }
        }
    }

    private object? Dispatch(HostRequest request)
    {
        switch (request.Method)
        {
            case "createEngine":
                {
                    var parameters = Deserialize<Dictionary<string, JsonElement>>(request.Params);
                    if (parameters is null || !TryGetString(parameters, "zsPath", out var zsPath) ||
                        !TryGetString(parameters, "officialPath", out var officialPath))
                        throw InvalidArgument("createEngine requires zsPath and officialPath.");
                    if (_engine is not null)
                        throw new HelloZipException("This worker already owns an engine instance.", unchecked((int)0x80004005));
                    _engine = Engine.Create(zsPath, officialPath);
                    return new { };
                }
            case "setLanguage":
                {
                    var parameters = Deserialize<Dictionary<string, JsonElement>>(request.Params);
                    if (parameters is not null &&
                        TryGetBool(parameters, "english", out var english))
                        CoreText.IsEnglish = english;
                    return new { };
                }
            case "getFormats":
                return new { formats = RequireEngine().GetFormats() };
            case "getMethods":
                return new { methods = RequireEngine().GetMethods() };
            case "openArchive":
                {
                    var parameters = Deserialize<WorkerOpenParams>(request.Params)
                        ?? throw InvalidArgument("openArchive parameters are required.");
                    if (parameters.ArchiveId <= 0 || _archives.ContainsKey(parameters.ArchiveId))
                        throw InvalidArgument("openArchive requires a unique positive archiveId from the host.");
                    var archive = parameters.AskPassword
                        ? RequireEngine().OpenArchive(parameters.Path, () => RequestPassword(request.Id), parameters.CodePage, parameters.Format)
                        : RequireEngine().OpenArchive(parameters.Path, null, parameters.CodePage, parameters.Format);
                    var id = parameters.ArchiveId;
                    try
                    {
                        var result = new WorkerOpenResult
                        {
                            ArchiveId = id,
                            Format = archive.FormatName,
                            Backend = archive.BackendName,
                            Count = archive.Count,
                            HeadersEncrypted = archive.HeadersEncrypted,
                        };
                        _archives[id] = archive;
                        return result;
                    }
                    catch
                    {
                        archive.Dispose();
                        throw;
                    }
                }
            case "getEntries":
                {
                    var parameters = Deserialize<WorkerEntriesParams>(request.Params)
                        ?? throw InvalidArgument("getEntries parameters are required.");
                    var archive = GetArchive(parameters.ArchiveId);
                    if (parameters.Start < 0 || parameters.Count < 0)
                        throw InvalidArgument("getEntries start/count must be non-negative.");
                    var count = Math.Min(parameters.Count, WorkerProtocol.EntryBatchSize);
                    var total = archive.Count;
                    var end = (int)Math.Min((long)total, (long)parameters.Start + count);
                    var entries = new List<EntryInfo>(Math.Max(0, end - parameters.Start));
                    long estimatedBytes = 0;
                    for (var i = parameters.Start; i < end; i++)
                    {
                        var entry = archive.GetEntry((uint)i);
                        var entryBytes = WorkerProtocol.EstimateEntryJsonBytes(entry);
                        // Bound the serialized response by a conservative byte budget, not only by
                        // entry count. Always include at least one entry so the host's
                        // start += result.Count loop always makes progress.
                        if (entries.Count > 0 && estimatedBytes + entryBytes > WorkerProtocol.EntryBatchByteBudget)
                            break;
                        entries.Add(entry);
                        estimatedBytes += entryBytes;
                    }
                    return new WorkerEntryBatch { Entries = entries, Total = total };
                }
            case "hasSingleTopLevelItem":
                {
                    var parameters = Deserialize<WorkerArchiveIdParams>(request.Params)
                        ?? throw InvalidArgument("hasSingleTopLevelItem parameters are required.");
                    return new { value = GetArchive(parameters.ArchiveId).HasSingleTopLevelItem };
                }
            case "extract":
            case "test":
                return ExtractOrTest(request);
            case "createArchive":
                return CreateArchive(request);
            case "deleteItems":
                return DeleteItems(request);
            case "renameItem":
                return RenameItem(request);
            case "closeArchive":
                {
                    var parameters = Deserialize<WorkerArchiveIdParams>(request.Params)
                        ?? throw InvalidArgument("closeArchive parameters are required.");
                    if (_archives.Remove(parameters.ArchiveId, out var archive))
                        archive.Dispose();
                    return new { closed = true };
                }
            case "computeFileHash":
                {
                    var parameters = Deserialize<WorkerHashParams>(request.Params)
                        ?? throw InvalidArgument("computeFileHash parameters are required.");
                    var kind = parameters.Algorithm switch
                    {
                        1 => HashKind.Crc32,
                        2 => HashKind.Crc64,
                        3 => HashKind.Sha1,
                        4 => HashKind.Sha256,
                        _ => throw InvalidArgument("Unsupported hash algorithm id."),
                    };
                    var hash = RequireEngine().ComputeFileHash(parameters.Path, kind);
                    return new WorkerHashResult { Hash = hash };
                }
            default:
                throw new HelloZipException(
                    $"Unknown worker method '{request.Method}'.", unchecked((int)0x80004001));
        }
    }

    private object? ExtractOrTest(HostRequest request)
    {
        var parameters = Deserialize<WorkerExtractParams>(request.Params)
            ?? throw InvalidArgument("extract/test parameters are required.");
        var archive = GetArchive(parameters.ArchiveId);
        var testOnly = request.Method == "test" || parameters.TestOnly;
        var wantsSynchronousAck = parameters.ReportFileCommitted && !testOnly;
        // Batched committed paths are sent as bounded notifications while extraction is still
        // running (and the remainder before this request's response), so the host sees every path
        // before Extract returns and the worker never holds the whole committed list in memory.
        // When the bounded outbound channel saturates, Publish applies bounded backpressure and
        // fails closed rather than growing memory without limit.
        var committedBuffer = parameters.BatchFileCommitted && !parameters.ReportFileCommitted && !testOnly
            ? new CommittedBatchBuffer(request.Id, WriteCriticalOutbound)
            : null;
        var committedLock = new object();
        // Serializes synchronous committed-file acknowledgements: the first failure becomes a
        // sticky flag every other (possibly concurrent) native solver callback observes before
        // it could start another host round trip.
        var committedCallbackGate = new object();
        HelloZipException? committedFailure = null;
        var committedCallbackFailed = 0;
        // Even when the caller supplied no control (the common Core API default), create a
        // local control and register it in the active-control set so a transport close can
        // cancel the native operation instead of letting it run to completion (IPC-02).
        using var controlLease = AcquireActiveControl(parameters.ControlId);
        var control = controlLease.Control;

        void OnSynchronousFileCommitted(string path)
        {
            lock (committedCallbackGate)
            {
                // Sticky failure: once the host failed to acknowledge a committed file, stop
                // asking it about later files (every further ask could wait another full callback
                // timeout) and let the first error decide the operation's outcome.
                if (Volatile.Read(ref committedCallbackFailed) != 0)
                    return;
                // Native callbacks swallow managed exceptions, so the outcome is recorded here
                // and turned into an operation failure after Extract returns. A failed/timed-out
                // synchronous commit callback must never be silently reported as a success.
                var failure = RequestFileCommitted(request.Id, path);
                if (failure is null) return;
                lock (committedLock) committedFailure ??= failure;
                Volatile.Write(ref committedCallbackFailed, 1);
                // Ask the engine to stop early. Any cancellation/secondary error this causes
                // is replaced by the root-cause failure below so the host still sees why it failed.
                try { control.Cancel(); } catch { }
            }
        }

        var options = new ExtractOptions
        {
            Indices = parameters.Indices,
            TestOnly = testOnly,
            StripSingleTopFolder = parameters.Strip,
            AllowLarge = parameters.AllowLarge,
            Control = control,
            Callbacks = CreateCallbacks(
                request.Id, parameters.AskPassword, parameters.AskOverwrite, parameters.ReportProgress,
                fileCommitted: committedBuffer is not null
                    ? committedBuffer.Add
                    : wantsSynchronousAck ? OnSynchronousFileCommitted : null,
                // The host opts in through "heartbeat": the worker's own progress notifications
                // then act as its liveness heartbeat. The host only forwards them to a registered
                // Progress handler, so a caller that asked for no progress never sees them.
                heartbeat: parameters.Heartbeat),
        };
        var extractionFailed = false;
        try
        {
            try
            {
                if (request.Method == "test")
                    archive.Test(options);
                else
                    archive.Extract(parameters.Destination ?? string.Empty, options);
            }
            catch (Exception) when (Volatile.Read(ref committedCallbackFailed) != 0)
            {
                extractionFailed = true;
                HelloZipException? rootCause;
                lock (committedLock) rootCause = committedFailure;
                if (rootCause is not null)
                    throw rootCause;
                throw;
            }
            catch
            {
                extractionFailed = true;
                throw;
            }
            HelloZipException? observed;
            lock (committedLock) observed = committedFailure;
            if (observed is not null)
            {
                extractionFailed = true;
                throw observed;
            }
            return new { };
        }
        finally
        {
            // Flushes the partial last batch (and still delivers already-committed paths when
            // extraction throws/cancels, matching the previous finally-based behaviour). Never
            // let a post-close/saturated outbound flush mask an earlier root-cause failure.
            if (committedBuffer is not null && Volatile.Read(ref _transportClosed) == 0)
            {
                if (extractionFailed)
                {
                    try { committedBuffer.Complete(); } catch { }
                }
                else
                {
                    committedBuffer.Complete();
                }
            }
        }
    }

    /// <summary>
    /// Accumulates batched fileCommitted paths and emits bounded notification frames WHILE the
    /// extraction runs, so the worker never holds every committed path until the operation ends.
    /// Each batch is at most 256 paths / 512K characters, and writes go through the bounded
    /// outbound queue with bounded backpressure so a stalled host cannot grow worker memory
    /// without bound.
    /// </summary>
    private sealed class CommittedBatchBuffer
    {
        private const int MaxPaths = 256;
        private const int MaxChars = 512 * 1024;
        private readonly object _lock = new();
        private readonly long _contextId;
        private readonly Action<OutboundItem> _publish;
        private List<string> _batch = new();
        private int _chars;

        public CommittedBatchBuffer(long contextId, Action<OutboundItem> publish)
        {
            _contextId = contextId;
            _publish = publish;
        }

        /// <summary>Called from the commit callback (possibly several solver threads): O(batch) memory.</summary>
        public void Add(string path)
        {
            lock (_lock)
            {
                if (_batch.Count >= MaxPaths || (_batch.Count > 0 && _chars + path.Length > MaxChars))
                    Publish();
                _batch.Add(path);
                _chars += path.Length;
                if (_batch.Count >= MaxPaths || _chars >= MaxChars)
                    Publish();
            }
        }

        /// <summary>Publishes the remaining partial batch (empty input writes nothing).</summary>
        public void Complete()
        {
            lock (_lock) Publish();
        }

        private void Publish()
        {
            if (_batch.Count == 0)
                return;
            var batch = _batch;
            _batch = new List<string>();
            _chars = 0;
            _publish(new OutboundFileCommittedBatch(_contextId, batch));
        }
    }

    /// <summary>
    /// Timer-backed liveness for one in-flight host request. Sends an existing "progress"
    /// notification carrying only the Heartbeat flag (no fields and never a user Progress call
    /// on the host) every <see cref="HeartbeatInterval"/> while the worker's single executor is
    /// inside a long native phase that emits no progress of its own.
    /// </summary>
    private sealed class RequestHeartbeat : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private int _stopped;

        private RequestHeartbeat(long contextId, Func<OutboundProgress, bool> enqueueProgress, TimeSpan interval)
        {
            _loop = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(interval);
                try
                {
                    while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
                    {
                        if (Volatile.Read(ref _stopped) != 0)
                            break;
                        // Best-effort: drops cleanly when progress is already saturated or the
                        // worker is shutting down.
                        _ = enqueueProgress(new OutboundProgress(contextId, new WorkerProgressParams { Heartbeat = true }));
                    }
                }
                catch (OperationCanceledException)
                {
                    // Stopped by StopAsync after the request completed or failed.
                }
                catch (ObjectDisposedException)
                {
                    // Same as cancellation: the timer/CTS was torn down by StopAsync.
                }
            });
        }

        /// <summary>Starts a heartbeat only for requests that explicitly carry "heartbeat": true.</summary>
        public static RequestHeartbeat? StartFor(HostRequest request, Func<OutboundProgress, bool> enqueueProgress, TimeSpan interval)
        {
            if (request.Params.ValueKind != JsonValueKind.Object ||
                !request.Params.TryGetProperty("heartbeat", out var heartbeatElement) ||
                heartbeatElement.ValueKind != JsonValueKind.True)
                return null;
            return new RequestHeartbeat(request.Id, enqueueProgress, interval);
        }

        /// <summary>
        /// Cancels the timer and waits for the loop task to finish. Idempotent; safe to await in
        /// every completion path. On return no further heartbeat frame can be enqueued.
        /// </summary>
        public async Task StopAsync()
        {
            if (Interlocked.Exchange(ref _stopped, 1) == 0)
            {
                try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            try { await _loop.ConfigureAwait(false); } catch { }
            try { _cts.Dispose(); } catch (ObjectDisposedException) { }
        }

        /// <summary>Synchronous idempotent fallback used by the request loop's finally block.</summary>
        public void Dispose() => StopAsync().GetAwaiter().GetResult();
    }

    private object? CreateArchive(HostRequest request)
    {
        var parameters = Deserialize<WorkerCreateParams>(request.Params)
            ?? throw InvalidArgument("createArchive parameters are required.");
        using var controlLease = AcquireActiveControl(parameters.ControlId);
        var password = WorkerProtocol.DecodeSecretBase64(parameters.Password);
        RequireEngine().CreateArchive(
            parameters.Inputs, parameters.Output, parameters.Format,
            new CreateArchiveOptions
            {
                Options = parameters.Options,
                Password = password,
                EncryptHeaders = parameters.EncryptHeaders,
                Control = controlLease.Control,
                // With the host's heartbeat opt-in, progress notifications are also the liveness
                // signal for a long archive creation even when the caller passed no Progress
                // handler. Raw protocol clients that did not opt in keep the old behaviour of
                // receiving no unsolicited progress frames.
                Progress = parameters.ReportProgress || parameters.Heartbeat
                    ? progress => SendProgress(request.Id, progress)
                    : null,
            });
        password = null;
        return new { };
    }

    private object? DeleteItems(HostRequest request)
    {
        var parameters = Deserialize<WorkerDeleteParams>(request.Params)
            ?? throw InvalidArgument("deleteItems parameters are required.");
        using var controlLease = AcquireActiveControl(parameters.ControlId);
        var password = WorkerProtocol.DecodeSecretBase64(parameters.Password);
        RequireEngine().DeleteArchiveItems(
            parameters.Path, parameters.Indices ?? [], controlLease.Control,
            parameters.ReportProgress || parameters.Heartbeat
                ? progress => SendProgress(request.Id, progress)
                : null,
            password, parameters.EncryptHeaders);
        password = null;
        return new { };
    }

    private object? RenameItem(HostRequest request)
    {
        var parameters = Deserialize<WorkerRenameParams>(request.Params)
            ?? throw InvalidArgument("renameItem parameters are required.");
        using var controlLease = AcquireActiveControl(parameters.ControlId);
        var password = WorkerProtocol.DecodeSecretBase64(parameters.Password);
        RequireEngine().RenameArchiveItem(
            parameters.Path, parameters.Index, parameters.NewRelativePath, controlLease.Control,
            parameters.ReportProgress || parameters.Heartbeat
                ? progress => SendProgress(request.Id, progress)
                : null,
            password, parameters.EncryptHeaders);
        password = null;
        return new { };
    }

    private ArchiveCallbacks? CreateCallbacks(
        long contextId, bool askPassword, bool askOverwrite, bool reportProgress,
        Action<string>? fileCommitted, bool heartbeat = false)
    {
        if (!askPassword && !askOverwrite && !reportProgress && fileCommitted is null && !heartbeat)
            return null;
        return new ArchiveCallbacks
        {
            PasswordProvider = askPassword ? () => RequestPassword(contextId) : null,
            // Heartbeat notifications are the worker's own liveness signal; when the caller
            // passed no Progress handler the host has none registered and drops them, so they
            // never reach user code.
            Progress = reportProgress || heartbeat ? progress => SendProgress(contextId, progress) : null,
            Overwrite = askOverwrite ? context => RequestOverwrite(contextId, context) : null,
            FileCommitted = fileCommitted,
        };
    }

    private string? RequestPassword(long contextId)
    {
        try
        {
            var result = RequestHostAsync("password", contextId, new { }).GetAwaiter().GetResult();
            if (result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("password", out var passwordElement) &&
                passwordElement.ValueKind == JsonValueKind.String)
                return WorkerProtocol.DecodeSecretBase64(passwordElement.GetString());
            return null;
        }
        catch
        {
            return null;
        }
    }

    private OverwriteDecision RequestOverwrite(long contextId, OverwriteContext context)
    {
        try
        {
            var result = RequestHostAsync("overwrite", contextId, new WorkerOverwriteParams
            {
                DestinationPath = context.DestinationPath,
                ExistingSize = context.ExistingSize,
                ExistingTimeUtc = context.ExistingTimeUtc,
                NewSize = context.NewSize,
                NewTimeUtc = context.NewTimeUtc,
            }).GetAwaiter().GetResult();
            if (result.ValueKind != JsonValueKind.Object) return new OverwriteDecision(OverwriteAction.Cancel);
            var dto = result.Deserialize<WorkerOverwriteResult>(WorkerProtocol.JsonOptions);
            if (dto is null) return new OverwriteDecision(OverwriteAction.Cancel);
            var action = (OverwriteAction)dto.Action;
            if (action is < OverwriteAction.Cancel or > OverwriteAction.SkipAll)
                return new OverwriteDecision(OverwriteAction.Cancel);
            if (action == OverwriteAction.Rename && string.IsNullOrEmpty(dto.RenamePath))
                return new OverwriteDecision(OverwriteAction.Cancel);
            return new OverwriteDecision(action, dto.RenamePath);
        }
        catch
        {
            return new OverwriteDecision(OverwriteAction.Cancel);
        }
    }

    /// <summary>
    /// Synchronously acknowledges one committed file to the host. Returns null on acknowledgement,
    /// otherwise the failure the caller must record and turn into an operation failure after
    /// Extract returns (a managed exception thrown inside the native callback would be swallowed
    /// there). A host handler exception and a callback timeout are both failures.
    /// </summary>
    private HelloZipException? RequestFileCommitted(long contextId, string path)
    {
        try
        {
            // Synchronous acknowledgement: the next file is not committed/decoded until the host
            // has processed this callback (for example Zone.Identifier propagation).
            var result = RequestHostAsync("fileCommitted", contextId, new { path }).GetAwaiter().GetResult();
            if (result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("acknowledged", out var acknowledged) &&
                acknowledged.ValueKind == JsonValueKind.True)
                return null;
            return new HelloZipException(
                "The host did not acknowledge the committed file callback.",
                unchecked((int)0x80004005));
        }
        catch (HelloZipException exception)
        {
            return exception;
        }
        catch (Exception exception)
        {
            return new HelloZipException(
                "The host committed-file callback failed.", unchecked((int)0x80004005), exception.Message);
        }
    }

    private async Task<JsonElement> RequestHostAsync(string method, long contextId, object parameters)
    {
        if (Volatile.Read(ref _transportClosed) != 0)
            throw new HelloZipException("Engine worker transport is closed.", unchecked((int)0x80004004));
        var id = Interlocked.Increment(ref _nextCallbackId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _callbackWaiters[id] = tcs;
        if (!await TryWriteCriticalOutboundAsync(new OutboundCallbackRequest(id, method, contextId, parameters)).ConfigureAwait(false))
        {
            _callbackWaiters.TryRemove(id, out _);
            throw new HelloZipException(
                Volatile.Read(ref _transportClosed) != 0
                    ? "Engine worker is shutting down."
                    : "Engine worker outbound queue is full.",
                unchecked((int)(Volatile.Read(ref _transportClosed) != 0 ? 0x80004004 : 0x8007000E)));
        }
        var timeout = HostCallbackTimeout;
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var registration = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
        try
        {
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Tell the host that this callback request is no longer awaited, even though its
            // host handler may still be blocked in UI code. The host releases the pending count
            // and concurrency slot immediately; a late response is ignored on both sides.
            _ = _outbound.Writer.TryWrite(new OutboundCallbackAbandoned(id));
            throw new HelloZipException(
                $"Engine worker host callback '{method}' timed out after {timeout.TotalSeconds:0.#} seconds.",
                unchecked((int)0x800705B4));
        }
        finally
        {
            _callbackWaiters.TryRemove(id, out _);
        }
    }

    private void SendProgress(long contextId, ArchiveProgress progress)
    {
        var now = Environment.TickCount64;
        var isTerminal = progress.Total > 0 && progress.Completed >= progress.Total;
        lock (_progressLock)
        {
            if (_lastProgressTicks.TryGetValue(contextId, out var last) &&
                now - last < WorkerProtocol.ProgressThrottleMilliseconds && !isTerminal)
                return;
            _lastProgressTicks[contextId] = now;
        }
        _ = TryEnqueueProgress(new OutboundProgress(contextId, new WorkerProgressParams
        {
            Completed = progress.Completed,
            Total = progress.Total,
            CurrentPath = progress.CurrentPath,
            PackedBytes = progress.PackedBytes,
        }));
    }

    private bool TryEnqueueProgress(OutboundProgress item)
    {
        if (Interlocked.Increment(ref _queuedProgress) > _maxOutboundProgress)
        {
            Interlocked.Decrement(ref _queuedProgress);
            return false;
        }
        if (!_outbound.Writer.TryWrite(item))
        {
            Interlocked.Decrement(ref _queuedProgress);
            return false;
        }
        return true;
    }

    private void WriteCriticalOutbound(OutboundItem item)
    {
        if (!TryWriteCriticalOutboundAsync(item).GetAwaiter().GetResult())
        {
            if (Volatile.Read(ref _transportClosed) == 0)
            {
                Interlocked.Exchange(ref _transportFault, 1);
                Console.Error.WriteLine("HelloZip.Worker outbound queue saturated; closing transport.");
                HandleTransportClosed();
            }
            throw new HelloZipException("Engine worker outbound queue is full.", unchecked((int)0x8007000E));
        }
    }

    private async Task<bool> TryWriteCriticalOutboundAsync(OutboundItem item)
    {
        if (_outbound.Writer.TryWrite(item))
            return true;
        if (Volatile.Read(ref _transportClosed) != 0)
            return false;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeoutCts.CancelAfter(_outboundBackpressureTimeout);
        try
        {
            while (await _outbound.Writer.WaitToWriteAsync(timeoutCts.Token).ConfigureAwait(false))
            {
                if (_outbound.Writer.TryWrite(item))
                    return true;
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var item in _outbound.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                object frame;
                switch (item)
                {
                    case OutboundResponse response:
                        frame = new { type = "response", id = response.RequestId, ok = true, result = response.Result };
                        break;
                    case OutboundError error:
                        frame = new
                        {
                            type = "response",
                            id = error.RequestId,
                            ok = false,
                            error = new WorkerError { Hresult = error.Hresult, Message = error.Message, NativeDetail = error.NativeDetail },
                        };
                        break;
                    case OutboundCallbackRequest callback:
                        frame = new
                        {
                            type = "request",
                            id = callback.CallbackId,
                            method = callback.Method,
                            contextId = callback.ContextId,
                            @params = callback.Parameters,
                        };
                        break;
                    case OutboundProgress progress:
                        Interlocked.Decrement(ref _queuedProgress);
                        frame = new
                        {
                            type = "notification",
                            method = "progress",
                            contextId = progress.ContextId,
                            @params = progress.Progress,
                        };
                        break;
                    case OutboundCallbackAbandoned abandoned:
                        frame = new
                        {
                            type = "notification",
                            method = "callbackAbandoned",
                            contextId = 0,
                            @params = new { callbackId = abandoned.CallbackId },
                        };
                        break;
                    case OutboundFileCommittedBatch committed:
                        frame = new
                        {
                            type = "notification",
                            method = "fileCommitted",
                            contextId = committed.ContextId,
                            @params = new { paths = committed.Paths },
                        };
                        break;
                    default:
                        continue;
                }

                byte[] bytes;
                try
                {
                    bytes = WorkerProtocol.Serialize(frame);
                }
                catch (Exception exception)
                {
                    await FailOversizedItemAsync(
                        item,
                        CoreText.L("响应序列化失败：", "Response serialization failed: ") + exception.Message).ConfigureAwait(false);
                    continue;
                }
                if (bytes.Length <= 0 || bytes.Length > WorkerProtocol.MaxFrameBytes)
                {
                    // The local frame-size check rejects this frame before a single byte is written.
                    // Only this response fails (with a small error frame); the worker and transport
                    // stay alive for later requests. Notifications/callback requests are dropped.
                    var oversizedLength = bytes.Length;
                    if (bytes.Length > 0)
                        CryptographicOperations.ZeroMemory(bytes);
                    await FailOversizedItemAsync(
                        item,
                        CoreText.F(
                            "序列化后的帧为 {0} 字节，超过单帧 {1} 字节的协议上限。",
                            "The serialized frame is {0} bytes, exceeding the {1}-byte single-frame protocol limit.",
                            oversizedLength, WorkerProtocol.MaxFrameBytes)).ConfigureAwait(false);
                    continue;
                }
                await _frames!.WriteSerializedAsync(bytes).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            // Only real transport I/O failures (pipe closed/broken, write errors) reach here.
            if (!_shutdownRequested)
            {
                Interlocked.Exchange(ref _transportFault, 1);
                Console.Error.WriteLine("HelloZip.Worker protocol write failed: " + exception.Message);
            }
            HandleTransportClosed();
        }
    }

    /// <summary>
    /// Handles one outbound item that cannot be sent because its serialized frame is too large
    /// (or failed to serialize). A response/error is replaced by a small error response for the
    /// same request id; a callback request is abandoned (its waiter completes with no value);
    /// progress notifications are dropped. Exceptions from writing the small replacement frame
    /// intentionally propagate to the write loop so real transport failures still close it.
    /// </summary>
    private async Task FailOversizedItemAsync(OutboundItem item, string detail)
    {
        if (!_shutdownRequested)
            Console.Error.WriteLine("HelloZip.Worker dropped oversized outbound frame: " + detail);
        switch (item)
        {
            case OutboundResponse response:
                await WriteFallbackFrameAsync(BuildOversizedResponseFallback(response.RequestId, detail)).ConfigureAwait(false);
                break;
            case OutboundError error:
                await WriteFallbackFrameAsync(BuildOversizedResponseFallback(
                    error.RequestId,
                    CoreText.F(
                        "原始错误 HRESULT=0x{0:X8}；{1}",
                        "Original error HRESULT=0x{0:X8}; {1}",
                        unchecked((uint)error.Hresult), detail))).ConfigureAwait(false);
                break;
            case OutboundCallbackRequest callback:
                if (_callbackWaiters.TryRemove(callback.CallbackId, out var waiter))
                    waiter.TrySetResult(default);
                break;
            case OutboundProgress:
                // Progress is best-effort; drop the oversized notification.
                break;
            case OutboundCallbackAbandoned:
                // A tiny single-id notification; unreachable unless the protocol changes.
                break;
            case OutboundFileCommittedBatch:
                // Batches are bounded to 256 paths / 512K chars (well under MaxFrameBytes), so
                // this is unreachable unless that bound changes; drop like progress rather than
                // stalling the write loop. Host-side callers treat missing paths as not committed.
                break;
        }
    }

    private static object BuildOversizedResponseFallback(long requestId, string detail) => new
    {
        type = "response",
        id = requestId,
        ok = false,
        error = new WorkerError
        {
            Hresult = unchecked((int)0x80070057), // E_INVALIDARG
            Message = CoreText.L(
                "引擎工作进程生成的响应超过协议单帧 16 MiB 的上限，该请求已失败；工作进程仍可继续处理后续请求。",
                "The engine worker response exceeded the 16 MiB single-frame protocol limit; the request failed while the worker remains available for later requests."),
            NativeDetail = detail,
        },
    };

    private async Task WriteFallbackFrameAsync(object payload)
    {
        var bytes = WorkerProtocol.Serialize(payload);
        try
        {
            if (bytes.Length <= 0 || bytes.Length > WorkerProtocol.MaxFrameBytes)
                throw new InvalidDataException("Oversized-response fallback frame unexpectedly exceeds the protocol limit.");
            await _frames!.WriteSerializedAsync(bytes).ConfigureAwait(false);
        }
        finally
        {
            if (bytes.Length > 0)
                CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private void EnqueueResponse(long id, object? result)
    {
        if (!_outbound.Writer.TryWrite(new OutboundResponse(id, result)) && Volatile.Read(ref _transportClosed) == 0)
        {
            Interlocked.Exchange(ref _transportFault, 1);
            Console.Error.WriteLine("HelloZip.Worker outbound queue saturated on response; closing transport.");
            HandleTransportClosed();
        }
    }

    private void EnqueueError(long id, int hresult, string message, string? nativeDetail)
    {
        if (!_outbound.Writer.TryWrite(new OutboundError(id, hresult, message, nativeDetail)) && Volatile.Read(ref _transportClosed) == 0)
        {
            Interlocked.Exchange(ref _transportFault, 1);
            Console.Error.WriteLine("HelloZip.Worker outbound queue saturated on error; closing transport.");
            HandleTransportClosed();
        }
    }

    private async Task EnqueueResponseWithBackpressureAsync(long id, object? result)
    {
        if (!await TryWriteCriticalOutboundAsync(new OutboundResponse(id, result)).ConfigureAwait(false) &&
            Volatile.Read(ref _transportClosed) == 0)
        {
            Interlocked.Exchange(ref _transportFault, 1);
            Console.Error.WriteLine("HelloZip.Worker outbound queue saturated on response; closing transport.");
            HandleTransportClosed();
        }
    }

    private async Task EnqueueErrorWithBackpressureAsync(long id, int hresult, string message, string? nativeDetail)
    {
        if (!await TryWriteCriticalOutboundAsync(new OutboundError(id, hresult, message, nativeDetail)).ConfigureAwait(false) &&
            Volatile.Read(ref _transportClosed) == 0)
        {
            Interlocked.Exchange(ref _transportFault, 1);
            Console.Error.WriteLine("HelloZip.Worker outbound queue saturated on error; closing transport.");
            HandleTransportClosed();
        }
    }

    private void HandleTransportClosed()
    {
        if (Interlocked.Exchange(ref _transportClosed, 1) != 0) return;
        CancelAllActiveControls();
        _requests.Writer.TryComplete();
        // Complete the outbound channel too: after this point no callback request could ever be
        // delivered, so RequestHostAsync must fail immediately instead of waiting forever.
        _outbound.Writer.TryComplete();
        foreach (var pair in _callbackWaiters)
        {
            if (_callbackWaiters.TryRemove(pair.Key, out var waiter))
                waiter.TrySetResult(default);
        }
    }

    private async Task CleanupAsync()
    {
        var faulted = Volatile.Read(ref _transportFault) != 0;
        if (_frames is not null) _outbound.Writer.TryComplete();
        if (faulted)
        {
            // When the transport is already faulted (for example outbound queue saturation
            // against a host that stopped reading), the pipe write may stay blocked forever.
            // Cancel and dispose the transport first so WriteLoopAsync/ReadLoopAsync unblock
            // and the worker exits promptly instead of deadlocking in CleanupAsync.
            _lifetime.Cancel();
            try { _frames?.Dispose(); } catch { }
            if (_writerTask is not null)
            {
                try { await _writerTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
            }
            if (_readerTask is not null)
            {
                try { await _readerTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
            }
        }
        else
        {
            if (_writerTask is not null)
            {
                try { await _writerTask.ConfigureAwait(false); } catch { }
            }
            _lifetime.Cancel();
            if (_readerTask is not null)
            {
                try { await _readerTask.ConfigureAwait(false); } catch { }
            }
        }
        CancelAllActiveControls();
        foreach (var archive in _archives.Values)
        {
            try { archive.Dispose(); } catch { }
        }
        _archives.Clear();
        _engine?.Dispose();
        _engine = null;
        if (!faulted)
            try { _frames?.Dispose(); } catch { }
        foreach (var pair in _callbackWaiters)
        {
            if (_callbackWaiters.TryRemove(pair.Key, out var waiter))
                waiter.TrySetResult(default);
        }
    }

    private Archive GetArchive(int id)
    {
        if (!_archives.TryGetValue(id, out var archive) || archive is null)
            throw new HelloZipException($"Archive session {id} does not exist in this worker.", unchecked((int)0x80070006));
        return archive;
    }

    private Engine RequireEngine() =>
        _engine ?? throw new HelloZipException("The worker engine has not been initialized.", unchecked((int)0x8000000D));

    private static T? Deserialize<T>(JsonElement element) where T : class =>
        element.ValueKind == JsonValueKind.Undefined ? null : element.Deserialize<T>(WorkerProtocol.JsonOptions);

    private static bool TryGetString(Dictionary<string, JsonElement> values, string key, out string value)
    {
        value = string.Empty;
        if (!values.TryGetValue(key, out var element) || element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryGetBool(Dictionary<string, JsonElement> values, string key, out bool value)
    {
        value = false;
        if (!values.TryGetValue(key, out var element) ||
            (element.ValueKind != JsonValueKind.True && element.ValueKind != JsonValueKind.False))
            return false;
        value = element.GetBoolean();
        return true;
    }

    private static HelloZipException InvalidArgument(string message) =>
        new(message, unchecked((int)0x80070057));

    private void CancelAllActiveControls()
    {
        _controls.CancelAll();
        foreach (var control in _activeControls.Values)
        {
            try { control.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private ActiveControlLease AcquireActiveControl(int? controlId)
    {
        var supplied = controlId is int cid ? _controls.Get(cid) : null;
        return supplied is not null
            ? new ActiveControlLease(this, supplied, ownsControl: false)
            : new ActiveControlLease(this, new ArchiveControl(), ownsControl: true);
    }

    /// <summary>
    /// Registers one in-flight control (supplied through controlId or created locally) so
    /// HandleTransportClosed can cancel every active operation when the pipe disappears.
    /// </summary>
    private sealed class ActiveControlLease : IDisposable
    {
        private readonly WorkerServer _owner;
        private readonly long _leaseId;
        private readonly bool _ownsControl;
        private int _disposed;

        public ActiveControlLease(WorkerServer owner, ArchiveControl control, bool ownsControl)
        {
            _owner = owner;
            _ownsControl = ownsControl;
            Control = control;
            _leaseId = Interlocked.Increment(ref owner._nextActiveControlId);
            owner._activeControls[_leaseId] = control;
            if (Volatile.Read(ref owner._transportClosed) != 0)
            {
                try { control.Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        public ArchiveControl Control { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _owner._activeControls.TryRemove(_leaseId, out _);
            if (_ownsControl)
                Control.Dispose();
        }
    }

    private sealed class ControlRegistry
    {
        private readonly Dictionary<int, ArchiveControl> _entries = new();
        private readonly HashSet<int> _completed = new();
        private readonly Queue<int> _completedOrder = new();

        public void Register(int id, bool paused, bool canceled)
        {
            lock (_entries)
            {
                if (!_entries.TryGetValue(id, out var control))
                {
                    if (_entries.Count >= 4096) return; // bounded under hostile/malformed input
                    control = new ArchiveControl();
                    _entries[id] = control;
                    control.IsPaused = paused;
                    control.IsCancellationRequested = canceled;
                }
                // If an early Pause/Resume/Cancel arrived before the operation frame, keep that
                // newer signal instead of overwriting it with the request's earlier snapshot.
            }
        }

        public ArchiveControl? Get(int id)
        {
            lock (_entries) return _entries.TryGetValue(id, out var control) ? control : null;
        }

        public void Signal(int id, string action)
        {
            lock (_entries)
            {
                if (!_entries.TryGetValue(id, out var control))
                {
                    if (_completed.Contains(id) || _entries.Count >= 4096) return;
                    control = new ArchiveControl();
                    _entries[id] = control;
                }
                if (action == "cancel") control.Cancel();
                else if (action == "pause") control.Pause();
                else if (action == "resume") control.Resume();
            }
        }

        public void CancelAll()
        {
            lock (_entries)
            {
                foreach (var control in _entries.Values) control.Cancel();
            }
        }

        public void Complete(int id)
        {
            ArchiveControl? control;
            lock (_entries)
            {
                if (!_entries.TryGetValue(id, out control)) return;
                _entries.Remove(id);
                _completed.Add(id);
                _completedOrder.Enqueue(id);
                while (_completedOrder.Count > 4096)
                    _completed.Remove(_completedOrder.Dequeue());
            }
            control.Dispose();
        }
    }
}
