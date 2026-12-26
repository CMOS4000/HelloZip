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
    /// HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS for tests.
    /// </summary>
    internal static TimeSpan HostCallbackTimeout { get; set; } = ReadHostCallbackTimeout();

    private static TimeSpan ReadHostCallbackTimeout()
    {
        var raw = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS");
        return int.TryParse(raw, out var ms) && ms > 0
            ? TimeSpan.FromMilliseconds(ms)
            : TimeSpan.FromMinutes(10);
    }

    private readonly string _pipeName;
    private readonly string _token;
    private readonly Channel<HostRequest> _requests = Channel.CreateBounded<HostRequest>(
        new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly Channel<OutboundItem> _outbound = Channel.CreateUnbounded<OutboundItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _callbackWaiters = new();
    private readonly Dictionary<int, Archive> _archives = new();
    private readonly ControlRegistry _controls = new();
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
    private sealed record OutboundProgress(long ContextId, WorkerProgressParams Progress) : OutboundItem;

    public WorkerServer(string pipeName, string token)
    {
        _pipeName = pipeName;
        _token = token;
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
                var frame = await _frames!.ReadAsync(_lifetime.Token).ConfigureAwait(false);
                if (frame is null)
                    break;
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
        if (ok && frame.TryGetProperty("result", out var result))
            waiter.TrySetResult(result.Clone());
        else
            waiter.TrySetResult(default);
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

            try
            {
                var result = Dispatch(request);
                EnqueueResponse(request.Id, result);
            }
            catch (HelloZipException exception)
            {
                EnqueueError(request.Id, exception.HResultCode, exception.Message, exception.NativeDetail);
            }
            catch (Exception exception)
            {
                // Compose the message here so every wire error carries its HRESULT code; the
                // host rehydrates it verbatim instead of double-wrapping it.
                var wire = new HelloZipException(
                    exception.Message, unchecked((int)0x80004005), exception.GetType().Name);
                EnqueueError(request.Id, wire.HResultCode, wire.Message, wire.NativeDetail);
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
                        ? RequireEngine().OpenArchive(parameters.Path, () => RequestPassword(request.Id))
                        : RequireEngine().OpenArchive(parameters.Path);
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
        var options = new ExtractOptions
        {
            Indices = parameters.Indices,
            TestOnly = request.Method == "test" || parameters.TestOnly,
            StripSingleTopFolder = parameters.Strip,
            Control = parameters.ControlId is int cid ? _controls.Get(cid) : null,
            Callbacks = CreateCallbacks(
                request.Id, parameters.AskPassword, parameters.AskOverwrite,
                parameters.ReportProgress, parameters.ReportFileCommitted),
        };
        if (request.Method == "test")
            archive.Test(options);
        else
            archive.Extract(parameters.Destination ?? string.Empty, options);
        return new { };
    }

    private object? CreateArchive(HostRequest request)
    {
        var parameters = Deserialize<WorkerCreateParams>(request.Params)
            ?? throw InvalidArgument("createArchive parameters are required.");
        var control = parameters.ControlId is int cid ? _controls.Get(cid) : null;
        var password = WorkerProtocol.DecodeSecretBase64(parameters.Password);
        RequireEngine().CreateArchive(
            parameters.Inputs, parameters.Output, parameters.Format,
            new CreateArchiveOptions
            {
                Options = parameters.Options,
                Password = password,
                EncryptHeaders = parameters.EncryptHeaders,
                Control = control,
                Progress = parameters.ReportProgress ? progress => SendProgress(request.Id, progress) : null,
            });
        password = null;
        return new { };
    }

    private object? DeleteItems(HostRequest request)
    {
        var parameters = Deserialize<WorkerDeleteParams>(request.Params)
            ?? throw InvalidArgument("deleteItems parameters are required.");
        var control = parameters.ControlId is int cid ? _controls.Get(cid) : null;
        var password = WorkerProtocol.DecodeSecretBase64(parameters.Password);
        RequireEngine().DeleteArchiveItems(
            parameters.Path, parameters.Indices ?? [], control,
            parameters.ReportProgress ? progress => SendProgress(request.Id, progress) : null,
            password, parameters.EncryptHeaders);
        password = null;
        return new { };
    }

    private object? RenameItem(HostRequest request)
    {
        var parameters = Deserialize<WorkerRenameParams>(request.Params)
            ?? throw InvalidArgument("renameItem parameters are required.");
        var control = parameters.ControlId is int cid ? _controls.Get(cid) : null;
        var password = WorkerProtocol.DecodeSecretBase64(parameters.Password);
        RequireEngine().RenameArchiveItem(
            parameters.Path, parameters.Index, parameters.NewRelativePath, control,
            parameters.ReportProgress ? progress => SendProgress(request.Id, progress) : null,
            password, parameters.EncryptHeaders);
        password = null;
        return new { };
    }

    private ArchiveCallbacks? CreateCallbacks(
        long contextId, bool askPassword, bool askOverwrite, bool reportProgress, bool reportFileCommitted)
    {
        if (!askPassword && !askOverwrite && !reportProgress && !reportFileCommitted)
            return null;
        return new ArchiveCallbacks
        {
            PasswordProvider = askPassword ? () => RequestPassword(contextId) : null,
            Progress = reportProgress ? progress => SendProgress(contextId, progress) : null,
            Overwrite = askOverwrite ? context => RequestOverwrite(contextId, context) : null,
            FileCommitted = reportFileCommitted ? path => RequestFileCommitted(contextId, path) : null,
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

    private void RequestFileCommitted(long contextId, string path)
    {
        try
        {
            // Synchronous acknowledgement: the next file is not committed/decoded until the host
            // has processed this callback (for example Zone.Identifier propagation).
            _ = RequestHostAsync("fileCommitted", contextId, new { path }).GetAwaiter().GetResult();
        }
        catch
        {
            // A disconnected host will terminate the job; native extraction can finish/fail safely.
        }
    }

    private async Task<JsonElement> RequestHostAsync(string method, long contextId, object parameters)
    {
        if (Volatile.Read(ref _transportClosed) != 0)
            throw new HelloZipException("Engine worker transport is closed.", unchecked((int)0x80004004));
        var id = Interlocked.Increment(ref _nextCallbackId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _callbackWaiters[id] = tcs;
        if (!_outbound.Writer.TryWrite(new OutboundCallbackRequest(id, method, contextId, parameters)))
        {
            _callbackWaiters.TryRemove(id, out _);
            throw new HelloZipException("Engine worker is shutting down.", unchecked((int)0x80004004));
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
        _outbound.Writer.TryWrite(new OutboundProgress(contextId, new WorkerProgressParams
        {
            Completed = progress.Completed,
            Total = progress.Total,
            CurrentPath = progress.CurrentPath,
            PackedBytes = progress.PackedBytes,
        }));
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
                        frame = new
                        {
                            type = "notification",
                            method = "progress",
                            contextId = progress.ContextId,
                            @params = progress.Progress,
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
                    await FailOversizedItemAsync(item, "响应序列化失败：" + exception.Message).ConfigureAwait(false);
                    continue;
                }
                if (bytes.Length <= 0 || bytes.Length > WorkerProtocol.MaxFrameBytes)
                {
                    // The local frame-size check rejects this frame before a single byte is written.
                    // Only this response fails (with a small error frame); the worker and transport
                    // stay alive for later requests. Notifications/callback requests are dropped.
                    await FailOversizedItemAsync(
                        item,
                        $"序列化后的帧为 {bytes.Length} 字节，超过单帧 {WorkerProtocol.MaxFrameBytes} 字节的协议上限。").ConfigureAwait(false);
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
                    error.RequestId, $"原始错误 HRESULT=0x{unchecked((uint)error.Hresult):X8}；{detail}")).ConfigureAwait(false);
                break;
            case OutboundCallbackRequest callback:
                if (_callbackWaiters.TryRemove(callback.CallbackId, out var waiter))
                    waiter.TrySetResult(default);
                break;
            case OutboundProgress:
                // Progress is best-effort; drop the oversized notification.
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
            Message = "引擎工作进程生成的响应超过协议单帧 16 MiB 的上限，该请求已失败；工作进程仍可继续处理后续请求。",
            NativeDetail = detail,
        },
    };

    private async Task WriteFallbackFrameAsync(object payload)
    {
        var bytes = WorkerProtocol.Serialize(payload);
        if (bytes.Length <= 0 || bytes.Length > WorkerProtocol.MaxFrameBytes)
            throw new InvalidDataException("Oversized-response fallback frame unexpectedly exceeds the protocol limit.");
        await _frames!.WriteSerializedAsync(bytes).ConfigureAwait(false);
    }

    private void EnqueueResponse(long id, object? result)
    {
        _outbound.Writer.TryWrite(new OutboundResponse(id, result));
    }

    private void EnqueueError(long id, int hresult, string message, string? nativeDetail)
    {
        _outbound.Writer.TryWrite(new OutboundError(id, hresult, message, nativeDetail));
    }

    private void HandleTransportClosed()
    {
        if (Interlocked.Exchange(ref _transportClosed, 1) != 0) return;
        _controls.CancelAll();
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
        if (_frames is not null) _outbound.Writer.TryComplete();
        if (_writerTask is not null)
        {
            try { await _writerTask.ConfigureAwait(false); } catch { }
        }
        _lifetime.Cancel();
        if (_readerTask is not null)
        {
            try { await _readerTask.ConfigureAwait(false); } catch { }
        }
        _controls.CancelAll();
        foreach (var archive in _archives.Values)
        {
            try { archive.Dispose(); } catch { }
        }
        _archives.Clear();
        _engine?.Dispose();
        _engine = null;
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

    private static HelloZipException InvalidArgument(string message) =>
        new(message, unchecked((int)0x80070057));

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
