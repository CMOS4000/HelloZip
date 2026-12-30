using System.Text.Json;
using HelloZip.Core.Utilities;

namespace HelloZip.Core.Worker;

/// <summary>Host-side callbacks associated with one in-flight worker request.</summary>
internal sealed class WorkerCallbackContext
{
    public Func<string?>? Password { get; init; }
    public Action<ArchiveProgress>? Progress { get; init; }
    public Func<OverwriteContext, OverwriteDecision>? Overwrite { get; init; }
    public Action<string>? FileCommitted { get; init; }
}

/// <summary>Default isolated engine implementation backed by HelloZip.Worker.exe.</summary>
public sealed class WorkerEngine : IArchiveEngine, IBackgroundPriorityControl
{
    private readonly string _workerPath;
    private readonly string _zsPath;
    private readonly string _officialPath;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly Dictionary<long, WorkerCallbackContext> _callbackContexts = new();
    private WorkerConnection? _connection;
    private int _disposed;
    private int _nextControlId;
    private int _nextArchiveId = 100;
    private int _workerStartCount;
    private bool _backgroundPriority;
    private long _connectionGeneration;
    private string _lastWorkerStderrTail = string.Empty;

    public WorkerEngine(
        string? workerExecutablePath = null, string? zsPath = null, string? officialPath = null,
        bool eagerStart = true)
    {
        _workerPath = Path.GetFullPath(
            workerExecutablePath ?? Path.Combine(AppContext.BaseDirectory, "HelloZip.Worker.exe"));
        var directory = Path.GetDirectoryName(_workerPath) ?? AppContext.BaseDirectory;
        _zsPath = Path.GetFullPath(zsPath ?? Path.Combine(directory, "engine", "HelloZip.Codecs.dll"));
        _officialPath = Path.GetFullPath(officialPath ?? Path.Combine(directory, "engine", "7z-official.dll"));
        if (eagerStart)
        {
            // Eager startup preserves immediate failure reporting for CLI/tests that instantiate WorkerEngine directly.
            GetConnectionAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    /// <summary>Starts the worker process asynchronously in the background so UI windows paint immediately.</summary>
    public void WarmUp()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await GetConnectionAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Startup failures will be surfaced cleanly on the first actual archive operation.
            }
        });
    }

    public string BackendPath => _zsPath;
    public string OfficialBackendPath => _officialPath;

    /// <summary>Current worker process id, or 0 when none is active. Used for diagnostics and tests.</summary>
    public int WorkerProcessId
    {
        get
        {
            lock (_sync) return _connection is { IsAlive: true } connection ? connection.ProcessId : 0;
        }
    }

    /// <summary>
    /// Lowers the isolated worker process to BelowNormal for background mode, or restores the
    /// priority class it had before the first change. The preference is remembered across worker
    /// restarts so a replacement worker keeps the requested mode.
    /// </summary>
    public bool SetBackgroundPriority(bool background)
    {
        WorkerConnection? connection;
        lock (_sync)
        {
            _backgroundPriority = background;
            connection = _connection is { IsAlive: true } ? _connection : null;
        }
        // No live worker yet (still warming up or restarting): the next connection applies the flag.
        return connection is null || connection.TrySetBackgroundPriority(background);
    }

    /// <summary>Number of worker processes started by this engine instance (first start included).</summary>
    public int WorkerStartCount => Volatile.Read(ref _workerStartCount);

    /// <summary>How many times the worker had to be started again after a fault or exit.</summary>
    public int WorkerRestartCount => Math.Max(0, WorkerStartCount - 1);

    /// <summary>Last non-empty stderr tail captured from a worker that exited or was replaced.</summary>
    public string LastWorkerStderrTail
    {
        get { lock (_sync) return _lastWorkerStderrTail; }
    }

    private void CaptureStderr(WorkerConnection connection)
    {
        var tail = connection.StderrTail;
        if (string.IsNullOrWhiteSpace(tail))
            return;
        lock (_sync) _lastWorkerStderrTail = tail.Trim();
    }

    public IReadOnlyList<FormatInfo> GetFormats()
    {
        var result = Run(SendRequestAsync("getFormats", null, null));
        var array = result.GetProperty("formats");
        return array.Deserialize<List<FormatInfo>>(WorkerProtocol.JsonOptions) ?? [];
    }

    public IReadOnlyList<MethodInfo> GetMethods()
    {
        var result = Run(SendRequestAsync("getMethods", null, null));
        var array = result.GetProperty("methods");
        return array.Deserialize<List<MethodInfo>>(WorkerProtocol.JsonOptions) ?? [];
    }

    public IArchiveSession OpenArchive(
        string archivePath, Func<string?>? passwordProvider = null, uint codePage = 0,
        string? formatName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        archivePath = Path.GetFullPath(archivePath);
        var context = new WorkerCallbackContext { Password = passwordProvider };
        var askPassword = passwordProvider is not null;
        // Archive ids are allocated by the host and remain unique across worker restarts.
        var archiveId = Interlocked.Increment(ref _nextArchiveId);
        var connection = Run(GetConnectionAsync(CancellationToken.None));
        long generation;
        lock (_sync)
            generation = ReferenceEquals(_connection, connection) ? _connectionGeneration : -1;
        var result = Run(SendRequestOnConnectionAsync(
            connection, "openArchive",
            new WorkerOpenParams
            {
                Path = archivePath,
                AskPassword = askPassword,
                ArchiveId = archiveId,
                CodePage = codePage,
                Format = string.IsNullOrWhiteSpace(formatName) ? null : formatName.Trim(),
            },
            askPassword ? context : null));
        var open = result.Deserialize<WorkerOpenResult>(WorkerProtocol.JsonOptions)
            ?? throw new HelloZipException(CoreText.L("引擎工作进程返回了无效的归档信息。", "The engine worker returned invalid archive information."), unchecked((int)0x80004005));
        return new WorkerArchiveSession(
            this, open.ArchiveId, open.Format, open.Backend, open.Count, open.HeadersEncrypted, generation);
    }

    /// <summary>True while the worker connection that opened a session is still the live one.</summary>
    internal bool IsGenerationAlive(long generation)
    {
        lock (_sync)
            return generation > 0 && generation == _connectionGeneration && _connection is { IsAlive: true };
    }

    public void CreateArchive(
        IEnumerable<string> inputPaths,
        string outputArchivePath,
        string formatName,
        CreateArchiveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(formatName);
        var sourcePaths = inputPaths.ToArray();
        if (sourcePaths.Length == 0)
            throw new ArgumentException("At least one input path is required.", nameof(inputPaths));
        if (sourcePaths.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Input paths cannot be null or empty.", nameof(inputPaths));
        var inputs = sourcePaths.Select(Path.GetFullPath).ToArray();
        outputArchivePath = Path.GetFullPath(outputArchivePath);

        var callbacks = new WorkerCallbackContext { Progress = options?.Progress };
        var control = options?.Control;
        int? controlId = control is null ? null : NextControlId();
        var initialPaused = control?.IsPaused == true;
        var initialCanceled = control?.IsCancellationRequested == true;
        Run(SendOperationAsync(
            control, controlId, initialPaused, initialCanceled, "createArchive",
            new
            {
                inputs,
                output = outputArchivePath,
                format = formatName,
                options = options?.Options,
                password = WorkerProtocol.EncodeSecretBase64(options?.Password),
                encryptHeaders = options?.EncryptHeaders == true,
                controlId,
                paused = initialPaused,
                canceled = initialCanceled,
                reportProgress = options?.Progress is not null,
                heartbeat = true,
            },
            callbacks));
    }

    public void DeleteArchiveItems(
        string archivePath,
        IReadOnlyList<uint> indices,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        archivePath = Path.GetFullPath(archivePath);
        ArgumentNullException.ThrowIfNull(indices);
        if (indices.Count == 0)
            throw new ArgumentException("At least one entry index is required.", nameof(indices));
        var callbacks = new WorkerCallbackContext { Progress = progress };
        int? controlId = control is null ? null : NextControlId();
        var initialPaused = control?.IsPaused == true;
        var initialCanceled = control?.IsCancellationRequested == true;
        Run(SendOperationAsync(
            control, controlId, initialPaused, initialCanceled, "deleteItems",
            new
            {
                path = archivePath,
                indices = indices.ToArray(),
                password = WorkerProtocol.EncodeSecretBase64(password),
                encryptHeaders,
                controlId,
                paused = initialPaused,
                canceled = initialCanceled,
                reportProgress = progress is not null,
                heartbeat = true,
            },
            callbacks));
    }

    public void RenameArchiveItem(
        string archivePath,
        uint index,
        string newRelativePath,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        archivePath = Path.GetFullPath(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newRelativePath);
        var callbacks = new WorkerCallbackContext { Progress = progress };
        int? controlId = control is null ? null : NextControlId();
        var initialPaused = control?.IsPaused == true;
        var initialCanceled = control?.IsCancellationRequested == true;
        Run(SendOperationAsync(
            control, controlId, initialPaused, initialCanceled, "renameItem",
            new
            {
                path = archivePath,
                index,
                newRelativePath,
                password = WorkerProtocol.EncodeSecretBase64(password),
                encryptHeaders,
                controlId,
                paused = initialPaused,
                canceled = initialCanceled,
                reportProgress = progress is not null,
                heartbeat = true,
            },
            callbacks));
    }

    public string ComputeFileHash(string filePath, HashKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        filePath = Path.GetFullPath(filePath);
        var algorithm = kind switch
        {
            HashKind.Crc32 => 1,
            HashKind.Crc64 => 2,
            HashKind.Sha1 => 3,
            HashKind.Sha256 => 4,
            _ => throw new NotSupportedException($"Hash kind {kind} is not implemented by the native engine."),
        };
        var result = Run(SendRequestAsync("computeFileHash", new { path = filePath, algorithm }, null));
        var parsed = result.Deserialize<WorkerHashResult>(WorkerProtocol.JsonOptions);
        return parsed?.Hash ?? string.Empty;
    }

    internal async Task<JsonElement> SendRequestAsync(
        string method, object? parameters, WorkerCallbackContext? callbacks, CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await SendRequestOnConnectionAsync(connection, method, parameters, callbacks, cancellationToken)
            .ConfigureAwait(false);
    }

    internal async Task<JsonElement> SendOperationAsync(
        ArchiveControl? control, int? controlId, bool initialPaused, bool initialCanceled,
        string method, object parameters,
        WorkerCallbackContext? callbacks, CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (control is null || controlId is null)
            return await SendRequestOnConnectionAsync(connection, method, parameters, callbacks, cancellationToken)
                .ConfigureAwait(false);
        await SyncLanguageAsync(connection, cancellationToken).ConfigureAwait(false);
        return await connection.SendWithControlAsync(
            controlId.Value, method, parameters, control, initialPaused, initialCanceled,
            callbacks, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonElement> SendRequestOnConnectionAsync(
        WorkerConnection connection, string method, object? parameters, WorkerCallbackContext? callbacks,
        CancellationToken cancellationToken = default)
    {
        await SyncLanguageAsync(connection, cancellationToken).ConfigureAwait(false);
        return await connection.SendRequestAsync(method, parameters, callbacks, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Pushes a language change made in the host (for example after changing the GUI or CLI
    /// language) to an already running worker so its user-visible errors follow the same locale.
    /// Best-effort: a failed sync is retried on the next request and never masks the real call.
    /// </summary>
    private static async Task SyncLanguageAsync(WorkerConnection connection, CancellationToken cancellationToken)
    {
        var english = CoreText.IsEnglish;
        if (connection.LanguageEnglish == english)
            return;
        try
        {
            await connection.SendRequestAsync("setLanguage", new { english }, null, cancellationToken)
                .ConfigureAwait(false);
            connection.LanguageEnglish = english;
        }
        catch (Exception exception) when (exception is HelloZipException or IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    internal int NextControlId() => Interlocked.Increment(ref _nextControlId);

    internal void CloseArchive(int archiveId, long generation = 0)
    {
        WorkerConnection? connection;
        lock (_sync)
        {
            connection = _connection;
            if (generation > 0 && generation != _connectionGeneration)
                return; // the owning worker is gone; the new worker never had this handle
        }
        // Never consume a pending crash fault or spawn a brand-new worker just to release
        // a stale archive handle whose owning worker has already exited or been disposed.
        if (Volatile.Read(ref _disposed) != 0 || connection is not { IsAlive: true })
            return;
        try
        {
            // The single worker executor may be busy with a long operation; releasing a handle
            // must never block the caller (often the UI thread) behind it. A short budget is
            // enough for an idle worker; otherwise the handle dies with the worker.
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            var closeTask = connection.SendRequestAsync("closeArchive", new { archiveId }, null, cts.Token);
            if (!closeTask.Wait(TimeSpan.FromMilliseconds(500)))
            {
                _ = closeTask.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (HelloZipException)
        {
            // If the worker died concurrently, the handle is already gone.
        }
        catch (AggregateException)
        {
            // Cancellation/timeout of the bounded close: the worker still owns the handle until
            // it exits or is restarted.
        }
    }

    private T Run<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

    private void Run(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

    private async Task<WorkerConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, nameof(WorkerEngine));
        lock (_sync)
        {
            if (_connection is { IsAlive: true }) return _connection;
        }
        WorkerConnection? dead;
        lock (_sync)
        {
            dead = _connection is { IsAlive: false } ? _connection : null;
            if (dead is not null) _connection = null;
        }
        if (dead is not null)
        {
            var pendingFault = dead.TakePendingFault();
            CaptureStderr(dead);
            dead.Dispose();
            if (pendingFault is not null) throw pendingFault;
        }
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, nameof(WorkerEngine));
            WorkerConnection? old;
            lock (_sync)
            {
                if (_connection is { IsAlive: true }) return _connection;
                old = _connection;
                _connection = null;
            }
            if (old is not null)
            {
                CaptureStderr(old);
                old.Dispose();
            }
            var created = await WorkerConnection.StartAsync(_workerPath, _zsPath, _officialPath, this).ConfigureAwait(false);
            var discarded = false;
            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    discarded = true;
                }
                else
                {
                    _connection = created;
                    _connectionGeneration++;
                    _workerStartCount++;
                    if (_backgroundPriority)
                        created.TrySetBackgroundPriority(true);
                }
            }
            if (discarded)
            {
                // Dispose outside _sync: tearing a connection down can wait up to ~1.5 s for the
                // worker process, and holding the engine lock that long stalls Dispose/diagnostics.
                created.Dispose();
                throw new ObjectDisposedException(nameof(WorkerEngine));
            }
            return created;
        }
        finally
        {
            try { _startGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    internal void RegisterCallbackContext(long requestId, WorkerCallbackContext context)
    {
        lock (_callbackContexts) _callbackContexts[requestId] = context;
    }

    internal void UnregisterCallbackContext(long requestId)
    {
        lock (_callbackContexts) _callbackContexts.Remove(requestId);
    }

    private WorkerCallbackContext? FindContext(long requestId)
    {
        lock (_callbackContexts)
            return _callbackContexts.TryGetValue(requestId, out var context) ? context : null;
    }

    internal void HandleProgress(long contextId, WorkerProgressParams progress)
    {
        var context = FindContext(contextId);
        if (context?.Progress is not { } handler) return;
        try
        {
            handler(new ArchiveProgress(progress.Completed, progress.Total, progress.CurrentPath, progress.PackedBytes));
        }
        catch
        {
            // Managed progress exceptions must not corrupt the protocol reader.
        }
    }

    internal void HandleCommittedFiles(long contextId, IReadOnlyList<string> paths)
    {
        var context = FindContext(contextId);
        if (context?.FileCommitted is not { } handler) return;
        foreach (var path in paths)
        {
            try
            {
                handler(path);
            }
            catch
            {
                // Callback exceptions are swallowed by the native bridge on the sync path too.
            }
        }
    }

    internal async Task<object?> HandleWorkerCallbackAsync(string method, JsonElement parameters, long contextId)
    {
        var context = FindContext(contextId);
        switch (method)
        {
            case "password":
                {
                    string? value = null;
                    if (context?.Password is { } provider)
                    {
                        try { value = provider(); }
                        catch { value = null; }
                    }
                    return new WorkerPasswordResult { Password = WorkerProtocol.EncodeSecretBase64(value) };
                }
            case "overwrite":
                {
                    var overwrite = parameters.Deserialize<WorkerOverwriteParams>(WorkerProtocol.JsonOptions)
                        ?? new WorkerOverwriteParams();
                    var decision = new OverwriteDecision(OverwriteAction.Cancel);
                    if (context?.Overwrite is { } handler)
                    {
                        var overwriteContext = new OverwriteContext(
                            overwrite.DestinationPath, overwrite.ExistingSize, overwrite.ExistingTimeUtc,
                            overwrite.NewSize, overwrite.NewTimeUtc);
                        try { decision = handler(overwriteContext); }
                        catch { decision = new OverwriteDecision(OverwriteAction.Cancel); }
                    }
                    if (decision.Action == OverwriteAction.Rename && !string.IsNullOrEmpty(decision.RenamePath) &&
                        IsSafeToNormalizeOverwriteRename(decision.RenamePath))
                    {
                        try
                        {
                            decision = new OverwriteDecision(
                                OverwriteAction.Rename,
                                Path.GetFullPath(decision.RenamePath));
                        }
                        catch
                        {
                            decision = new OverwriteDecision(OverwriteAction.Cancel);
                        }
                    }
                    // R2-N4: when the raw leaf is not safe (trailing dot/space, reserved device,
                    // ADS, wildcard, trailing separator) Path.GetFullPath must not normalize it
                    // (that would turn "trail." into "trail" and hide the invalid name); the raw
                    // decision is forwarded untouched so the worker engine rejects it itself.
                    return new WorkerOverwriteResult { Action = (int)decision.Action, RenamePath = decision.RenamePath };
                }
            case "fileCommitted":
                {
                    var path = parameters.TryGetProperty("path", out var pathElement)
                        ? pathElement.GetString() ?? string.Empty : string.Empty;
                    // A synchronous commit notification must be acknowledged by the handler that
                    // was registered for this very request. Missing context (the request already
                    // completed/timed out) or a handler exception is a failure, never a silent
                    // "acknowledged" that would let the worker report a false success.
                    if (context?.FileCommitted is not { } handler)
                        throw new HelloZipException(
                            CoreText.L(
                                "当前请求没有已注册的文件提交回调，无法确认文件已提交。",
                                "No committed-file handler is registered for this request; the commit cannot be acknowledged."),
                            unchecked((int)0x80004001));
                    if (!string.IsNullOrEmpty(path)) handler(path);
                    return new { acknowledged = true };
                }
            default:
                await Task.CompletedTask.ConfigureAwait(false);
                throw new HelloZipException(
                    CoreText.F("未知的工作进程回调：'{0}'。", "Unknown worker callback: '{0}'.", method),
                    unchecked((int)0x80004001));
        }
    }

    /// <summary>
    /// True when <see cref="Path.GetFullPath(string)"/> can normalize the RENAME destination
    /// without changing its final segment. Path.GetFullPath strips trailing dots and spaces,
    /// which would turn an unsafe leaf such as "trail." into the valid name "trail" and bypass
    /// the engine's raw-leaf validation (R2-N4). Unsafe leaves (trailing dot/space, reserved
    /// device names, ADS colons, wildcards, invalid characters, or a trailing separator) must be
    /// forwarded to the worker unchanged so the engine rejects them itself.
    /// </summary>
    internal static bool IsSafeToNormalizeOverwriteRename(string? renamePath)
    {
        if (string.IsNullOrEmpty(renamePath))
            return false;
        if (renamePath.EndsWith('\\') || renamePath.EndsWith('/'))
            return false;
        var lastSeparator = renamePath.LastIndexOfAny(['\\', '/']);
        var rawLeaf = lastSeparator >= 0 ? renamePath[(lastSeparator + 1)..] : renamePath;
        return PathNameRules.IsValidSubfolderName(rawLeaf);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        WorkerConnection? connection;
        lock (_sync)
        {
            connection = _connection;
            _connection = null;
        }
        if (connection is not null)
        {
            CaptureStderr(connection);
            connection.Dispose();
        }
        lock (_callbackContexts) _callbackContexts.Clear();
        _startGate.Dispose();
    }
}
