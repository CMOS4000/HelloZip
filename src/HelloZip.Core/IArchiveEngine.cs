using HelloZip.Core.Utilities;

namespace HelloZip.Core;

/// <summary>Transport-neutral archive engine surface used by the GUI and CLI.</summary>
public interface IArchiveEngine : IDisposable
{
    string BackendPath { get; }
    string OfficialBackendPath { get; }

    IReadOnlyList<FormatInfo> GetFormats();
    IReadOnlyList<MethodInfo> GetMethods();

    /// <summary>
    /// Opens an archive. Pass <paramref name="formatName"/> only for an explicit
    /// opt-in handler (for example "PE", "ELF", "Nsis" or "Chm"); null keeps the
    /// safe-archive automatic-probing allowlist.
    /// </summary>
    IArchiveSession OpenArchive(
        string archivePath, Func<string?>? passwordProvider = null, uint codePage = 0,
        string? formatName = null);

    void CreateArchive(
        IEnumerable<string> inputPaths,
        string outputArchivePath,
        string formatName,
        CreateArchiveOptions? options = null);

    void DeleteArchiveItems(
        string archivePath,
        IReadOnlyList<uint> indices,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1);

    void RenameArchiveItem(
        string archivePath,
        uint index,
        string newRelativePath,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1);

    string ComputeFileHash(string filePath, HashKind kind);
}

/// <summary>
/// Optional capability for engines that execute archive work in a separate OS process whose
/// scheduling priority can be lowered while a GUI operation runs in background mode.
/// </summary>
public interface IBackgroundPriorityControl
{
    /// <summary>
    /// Lowers or restores the priority class of the process performing archive work.
    /// Returns false when the change was rejected; a request made while no worker process is
    /// alive is remembered and applied when the next worker starts.
    /// </summary>
    bool SetBackgroundPriority(bool background);
}

/// <summary>An open archive session transported by an <see cref="IArchiveEngine"/>.</summary>
public interface IArchiveSession : IDisposable
{
    int Count { get; }
    bool HasSingleTopLevelItem { get; }
    string FormatName { get; }
    string BackendName { get; }
    bool HeadersEncrypted { get; }

    IReadOnlyList<EntryInfo> GetEntries();
    void Extract(string destinationDirectory, ExtractOptions? options = null);
    void Test(ExtractOptions? options = null);
}

/// <summary>In-process implementation that directly wraps the existing P/Invoke Engine/Archive pairs.</summary>
public sealed class InProcessEngine : IArchiveEngine
{
    private readonly Engine _engine;

    public InProcessEngine(Engine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    public static InProcessEngine Create(string sevenZipDllPath, string officialSevenZipDllPath) =>
        new(Engine.Create(sevenZipDllPath, officialSevenZipDllPath));

    public string BackendPath => _engine.BackendPath;
    public string OfficialBackendPath => _engine.OfficialBackendPath;

    public IReadOnlyList<FormatInfo> GetFormats() => _engine.GetFormats();
    public IReadOnlyList<MethodInfo> GetMethods() => _engine.GetMethods();

    public IArchiveSession OpenArchive(
        string archivePath, Func<string?>? passwordProvider = null, uint codePage = 0,
        string? formatName = null) =>
        new InProcessArchiveSession(_engine.OpenArchive(archivePath, passwordProvider, codePage, formatName));

    public void CreateArchive(
        IEnumerable<string> inputPaths,
        string outputArchivePath,
        string formatName,
        CreateArchiveOptions? options = null) =>
        _engine.CreateArchive(inputPaths, outputArchivePath, formatName, options);

    public void DeleteArchiveItems(
        string archivePath,
        IReadOnlyList<uint> indices,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1) =>
        _engine.DeleteArchiveItems(archivePath, indices, control, progress, password, encryptHeaders);

    public void RenameArchiveItem(
        string archivePath,
        uint index,
        string newRelativePath,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1) =>
        _engine.RenameArchiveItem(archivePath, index, newRelativePath, control, progress, password, encryptHeaders);

    public string ComputeFileHash(string filePath, HashKind kind) => _engine.ComputeFileHash(filePath, kind);

    public void Dispose() => _engine.Dispose();
}

/// <summary>In-process archive session wrapper.</summary>
public sealed class InProcessArchiveSession : IArchiveSession
{
    private readonly Archive _archive;

    public InProcessArchiveSession(Archive archive)
    {
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
    }

    public int Count => _archive.Count;
    public bool HasSingleTopLevelItem => _archive.HasSingleTopLevelItem;
    public string FormatName => _archive.FormatName;
    public string BackendName => _archive.BackendName;
    public bool HeadersEncrypted => _archive.HeadersEncrypted;

    public IReadOnlyList<EntryInfo> GetEntries() => _archive.GetEntries();
    public void Extract(string destinationDirectory, ExtractOptions? options = null) => _archive.Extract(destinationDirectory, options);
    public void Test(ExtractOptions? options = null) => _archive.Test(options);

    public void Dispose() => _archive.Dispose();
}

/// <summary>Creates the production isolated engine or the in-process engine used for A/B tests.</summary>
public static class ArchiveEngineFactory
{
    /// <summary>The default transport is the isolated HelloZip.Worker.exe process.</summary>
    public static IArchiveEngine CreateDefault() => new Worker.WorkerEngine();

    /// <summary>Creates the isolated worker lazily so GUI windows render immediately while warming up in the background.</summary>
    public static IArchiveEngine CreateDefaultLazy() => new Worker.WorkerEngine(eagerStart: false);

    public static IArchiveEngine CreateWorker(string? workerExecutablePath = null) =>
        new Worker.WorkerEngine(workerExecutablePath);

    public static IArchiveEngine CreateInProcess(string sevenZipDllPath, string officialSevenZipDllPath) =>
        InProcessEngine.Create(sevenZipDllPath, officialSevenZipDllPath);
}
