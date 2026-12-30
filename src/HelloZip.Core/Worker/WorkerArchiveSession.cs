using System.Text.Json;

namespace HelloZip.Core.Worker;

/// <summary>Host-side handle for an archive opened inside HelloZip.Worker.exe.</summary>
internal sealed class WorkerArchiveSession : IArchiveSession
{
    private WorkerEngine? _engine;
    private readonly int _archiveId;
    private readonly string _format;
    private readonly string _backend;
    private readonly int _count;
    private readonly bool _headersEncrypted;
    private readonly long _connectionGeneration;
    private bool? _singleTopLevel;
    private int _disposed;

    internal WorkerArchiveSession(
        WorkerEngine engine, int archiveId, string format, string backend, int count, bool headersEncrypted,
        long connectionGeneration)
    {
        _engine = engine;
        _archiveId = archiveId;
        _format = format;
        _backend = backend;
        _count = count;
        _headersEncrypted = headersEncrypted;
        _connectionGeneration = connectionGeneration;
    }

    public int Count => _count;
    public string FormatName => _format;
    public string BackendName => _backend;
    public bool HeadersEncrypted => _headersEncrypted;

    public bool HasSingleTopLevelItem
    {
        get
        {
            if (_singleTopLevel.HasValue) return _singleTopLevel.Value;
            var engine = RequireEngine();
            var result = Run(engine.SendRequestAsync(
                "hasSingleTopLevelItem", new { archiveId = _archiveId }, null));
            _singleTopLevel = result.TryGetProperty("value", out var element) && element.ValueKind == JsonValueKind.True;
            return _singleTopLevel.Value;
        }
    }

    public IReadOnlyList<EntryInfo> GetEntries()
    {
        var engine = RequireEngine();
        var result = new List<EntryInfo>(checked((int)Math.Min(_count, 1_000_000)));
        while (result.Count < _count)
        {
            var batchElement = Run(engine.SendRequestAsync("getEntries", new
            {
                archiveId = _archiveId,
                start = result.Count,
                count = WorkerProtocol.EntryBatchSize,
            }, null));
            var batch = batchElement.Deserialize<WorkerEntryBatch>(WorkerProtocol.JsonOptions)
                ?? throw new HelloZipException(CoreText.L("引擎工作进程返回了无效的条目批次。", "The engine worker returned an invalid entry batch."), unchecked((int)0x80004005));
            if (batch.Entries.Count == 0) break;
            result.AddRange(batch.Entries);
            if (batch.Total > 0 && result.Count >= batch.Total) break;
        }
        if (result.Count != _count)
            throw new HelloZipException(
                CoreText.F(
                    "引擎工作进程返回的条目数量不一致（期望 {0}，实际 {1}）。",
                    "The engine worker returned an inconsistent entry count (expected {0}, got {1}).",
                    _count, result.Count),
                unchecked((int)0x80004005));
        return result;
    }

    public void Extract(string destinationDirectory, ExtractOptions? options = null)
    {
        var engine = RequireEngine();
        options ??= new ExtractOptions();
        if (options.Indices is { Count: 0 })
            throw new ArgumentException(
                "Indices must be null (all items) or contain at least one entry index.",
                nameof(options));
        if (!options.TestOnly)
        {
            if (string.IsNullOrWhiteSpace(destinationDirectory))
                throw new ArgumentException("Destination directory is required.", nameof(destinationDirectory));
            destinationDirectory = Path.GetFullPath(destinationDirectory);
        }
        var control = options.Control;
        int? controlId = control is null ? null : engine.NextControlId();
        var initialPaused = control?.IsPaused == true;
        var initialCanceled = control?.IsCancellationRequested == true;
        var callbacks = CreateCallbacks(options.Callbacks);
        var hasCommittedCallback = options.Callbacks?.FileCommitted is not null;
        Run(engine.SendOperationAsync(
            control, controlId, initialPaused, initialCanceled, "extract",
            new
            {
                archiveId = _archiveId,
                destination = destinationDirectory,
                indices = options.Indices?.ToArray(),
                testOnly = options.TestOnly,
                strip = options.StripSingleTopFolder,
                allowLarge = options.AllowLarge,
                controlId,
                paused = initialPaused,
                canceled = initialCanceled,
                askPassword = options.Callbacks?.PasswordProvider is not null,
                askOverwrite = options.Callbacks?.Overwrite is not null,
                reportProgress = options.Callbacks?.Progress is not null,
                reportFileCommitted = hasCommittedCallback && options.FileCommittedSynchronous,
                batchFileCommitted = hasCommittedCallback && !options.FileCommittedSynchronous,
                heartbeat = true,
            },
            callbacks));
    }

    public void Test(ExtractOptions? options = null)
    {
        var engine = RequireEngine();
        options ??= new ExtractOptions();
        if (options.Indices is { Count: 0 })
            throw new ArgumentException(
                "Indices must be null (all items) or contain at least one entry index.",
                nameof(options));
        var control = options.Control;
        int? controlId = control is null ? null : engine.NextControlId();
        var initialPaused = control?.IsPaused == true;
        var initialCanceled = control?.IsCancellationRequested == true;
        var callbacks = CreateCallbacks(options.Callbacks);
        Run(engine.SendOperationAsync(
            control, controlId, initialPaused, initialCanceled, "test",
            new
            {
                archiveId = _archiveId,
                destination = (string?)null,
                indices = options.Indices?.ToArray(),
                strip = false,
                controlId,
                paused = initialPaused,
                canceled = initialCanceled,
                askPassword = options.Callbacks?.PasswordProvider is not null,
                askOverwrite = options.Callbacks?.Overwrite is not null,
                reportProgress = options.Callbacks?.Progress is not null,
                reportFileCommitted = false,
                heartbeat = true,
            },
            callbacks));
    }

    private static WorkerCallbackContext? CreateCallbacks(ArchiveCallbacks? callbacks) =>
        callbacks is null ? null : new WorkerCallbackContext
        {
            Password = callbacks.PasswordProvider,
            Progress = callbacks.Progress,
            Overwrite = callbacks.Overwrite,
            FileCommitted = callbacks.FileCommitted,
        };

    private WorkerEngine RequireEngine()
    {
        var engine = _engine;
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0 || engine is null, nameof(WorkerArchiveSession));
        if (!engine!.IsGenerationAlive(_connectionGeneration))
            throw new HelloZipException(
                CoreText.L(
                    "归档会话已失效：引擎工作进程已重启，请重新打开归档。",
                    "The archive session is no longer valid: the engine worker restarted; reopen the archive."),
                unchecked((int)0x80070006));
        return engine;
    }

    private static T Run<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();
    private static void Run(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var engine = _engine;
        _engine = null;
        if (engine is null) return;
        try
        {
            engine.CloseArchive(_archiveId, _connectionGeneration);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (HelloZipException)
        {
            // A crashed worker has already discarded every open archive handle.
        }
    }
}
