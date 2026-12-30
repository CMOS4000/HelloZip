using System.IO;
using System.Windows;
using HelloZip.Services;
using HelloZip.Core;
using HelloZip.Core.Settings;
using HelloZip.Core.Storage;

namespace HelloZip;

public sealed class AppSession : IDisposable
{
    private readonly string? _temporaryDataDirectory;
    private readonly object _tempLock = new();
    private readonly List<string> _trackedTempDirectories = [];
    private IArchiveEngine? _engine;
    private string? _engineError;
    private bool _disposed;

    public AppSession(IRegistryBackend backend, string? temporaryDataDirectory = null)
    {
        Backend = backend;
        _temporaryDataDirectory = temporaryDataDirectory;
        SettingsStore = new SettingsStore(backend);
        PasswordBook = new PasswordBookStore(backend);
        Settings = SettingsStore.Load();
        Localization = new LocalizationService(baseDirectory: null, initialLocale: Settings.Language, uiOnly: true);
        HelloZip.Core.CoreText.IsEnglish = Localization.IsEnglish;
        // Security: old HelloZip builds left readable passwords in profile.json or
        // HKCU\Software\HelloZip\PasswordBook\Entries. Migrate them to DPAPI as soon
        // as the session starts, without failing startup when the backend is read-only.
        PasswordMigrationFailed = !PasswordBook.MigrateLegacyPlaintext();
        EnginePath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        OfficialEnginePath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
    }

    public IRegistryBackend Backend { get; }
    public SettingsStore SettingsStore { get; }
    public PasswordBookStore PasswordBook { get; }
    public LocalizationService Localization { get; }
    public HelloZipSettings Settings { get; private set; }
    /// <summary>True when an old plaintext password book could not be migrated or cleared.</summary>
    public bool PasswordMigrationFailed { get; }
    public string EnginePath { get; }
    public string OfficialEnginePath { get; }

    public event EventHandler? SettingsChanged;
    public event EventHandler? HistoryCleared;

    public void RegisterTempDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        lock (_tempLock)
        {
            if (!_trackedTempDirectories.Contains(path, StringComparer.OrdinalIgnoreCase))
                _trackedTempDirectories.Add(path);
        }
    }

    public IArchiveEngine? GetEngine(bool warmUp = true)
    {
        if (_engine is not null || _engineError is not null)
        {
            if (warmUp)
                WarmUpEngine();
            return _engine;
        }
        try
        {
            var worker = ArchiveEngineFactory.CreateDefaultLazy();
            _engine = worker;
            if (warmUp && worker is HelloZip.Core.Worker.WorkerEngine lazyWorker)
                lazyWorker.WarmUp();
        }
        catch (Exception exception)
        {
            _engineError = exception.Message;
        }
        return _engine;
    }

    /// <summary>Starts the isolated worker process in the background after the first UI frame renders.</summary>
    public void WarmUpEngine()
    {
        if (_disposed)
            return;
        if (_engine is HelloZip.Core.Worker.WorkerEngine lazyWorker)
            lazyWorker.WarmUp();
    }

    public string? EngineError => _engineError;

    /// <summary>Currently created engine instance (null before the first use); never triggers a start.</summary>
    public IArchiveEngine? CurrentEngine => _engine;

    public void ApplyResources()
    {
        Localization.ApplyUi(Settings.Language);
        HelloZip.Core.CoreText.IsEnglish = Localization.IsEnglish;
        Localization.ApplyToResources(Application.Current.Resources);
        FontHelper.ApplyToResources(Application.Current.Resources, Settings.FontFamily, Settings.FontSizeTenths);
        ThemeService.ApplyTheme(Application.Current.Resources, Settings.ThemeMode);
    }

    /// <summary>Structured outcome of the most recent settings save (permission denied, read-only, I/O failure, ...).</summary>
    public RegistryWriteResult LastPersistResult { get; private set; } = RegistryWriteResult.Ok;

    public bool PersistSettings(HelloZipSettings settings)
    {
        var normalized = SettingsStore.Normalize(settings);
        var result = SettingsStore.SaveDetailed(normalized);
        LastPersistResult = result;
        if (!result.Succeeded)
            return false;
        Settings = normalized;
        ApplyResources();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Persists a newly opened archive into RecentFiles without triggering full resource/theme/
    /// localization reloads or resetting an open SettingsWindow snapshot.
    /// </summary>
    public bool RecordRecentFile(string archivePath)
    {
        if (!Settings.RememberRecentFiles || string.IsNullOrWhiteSpace(archivePath))
            return true;
        var updatedRecent = SettingsStore.RecordRecentFile(Settings.RecentFiles, archivePath);
        if (string.Equals(updatedRecent, Settings.RecentFiles, StringComparison.Ordinal))
            return true;
        var updated = Settings.Clone();
        updated.RecentFiles = updatedRecent;
        var result = SettingsStore.SaveDetailed(updated);
        LastPersistResult = result;
        if (!result.Succeeded)
            return false;
        Settings = SettingsStore.Normalize(updated);
        return true;
    }

    /// <summary>
    /// Clears persisted recent archive history and always signals open windows to clear their
    /// in-memory navigation history as well (even when persisted history was already empty).
    /// </summary>
    public bool ClearRecentFiles()
    {
        if (!string.IsNullOrEmpty(Settings.RecentFiles))
        {
            var updated = Settings.Clone();
            updated.RecentFiles = string.Empty;
            var result = SettingsStore.SaveDetailed(updated);
            LastPersistResult = result;
            if (!result.Succeeded)
                return false;
            Settings = SettingsStore.Normalize(updated);
        }
        HistoryCleared?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Updates LastCompressFolder through SettingsStore so its in-memory baseline stays synced.</summary>
    public bool RecordLastCompressFolder(string folder)
    {
        var trimmed = (folder ?? string.Empty).Trim();
        if (string.Equals(trimmed, Settings.LastCompressFolder, StringComparison.Ordinal))
            return true;
        var updated = Settings.Clone();
        updated.LastCompressFolder = trimmed;
        var result = SettingsStore.SaveDetailed(updated);
        LastPersistResult = result;
        if (!result.Succeeded)
            return false;
        Settings = SettingsStore.Normalize(updated);
        return true;
    }

    /// <summary>Resets all HelloZipSettings values to factory defaults while keeping the saved password book intact.</summary>
    public bool ResetSettingsToDefaults() => PersistSettings(new HelloZipSettings());

    public void ReloadSettings()
    {
        Settings = SettingsStore.Load();
        ApplyResources();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _engine?.Dispose();
        _engine = null;
        List<string> temps;
        lock (_tempLock)
        {
            temps = new List<string>(_trackedTempDirectories);
            _trackedTempDirectories.Clear();
        }
        foreach (var dir in temps)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // best-effort cleanup (an external viewer may still hold the file open)
            }
        }
        if (!string.IsNullOrEmpty(_temporaryDataDirectory))
        {
            try
            {
                if (Directory.Exists(_temporaryDataDirectory))
                    Directory.Delete(_temporaryDataDirectory, recursive: true);
            }
            catch
            {
                // best-effort cleanup for self-test profile
            }
        }
    }
}
