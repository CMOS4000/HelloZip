using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using HelloZip.Core;
using HelloZip.Core.Diagnostics;
using HelloZip.Core.Storage;
using HelloZip.Core.Worker;

namespace HelloZip.Services;

/// <summary>
/// Collects diagnostics for bug reports: version/ABI, backend paths and pinned SHA-256,
/// config/log locations, last error and worker restart/stderr state. Secrets are redacted.
/// </summary>
internal static class DiagnosticsService
{
    private static readonly object Sync = new();
    private static int? _lastHResult;
    private static string? _lastMessage;

    public static void RecordError(Exception exception)
    {
        lock (Sync)
        {
            _lastHResult = exception is HelloZipException hz ? hz.HResultCode : exception.HResult;
            _lastMessage = exception.Message;
        }
    }

    public static void RecordError(string message, int? hresult = null)
    {
        lock (Sync)
        {
            if (hresult is not null)
                _lastHResult = hresult;
            else if (!string.Equals(_lastMessage, message, StringComparison.Ordinal))
                _lastHResult = null;
            _lastMessage = message;
        }
    }

    public static void ResetLastError()
    {
        lock (Sync)
        {
            _lastHResult = null;
            _lastMessage = null;
        }
    }

    public static string BuildReport(AppSession session)
    {
        var engine = session.CurrentEngine;
        var zsPath = engine?.BackendPath ?? session.EnginePath;
        var officialPath = engine?.OfficialBackendPath ?? session.OfficialEnginePath;
        var zsSha = DiagnosticsReport.ComputeSha256(zsPath);
        var officialSha = DiagnosticsReport.ComputeSha256(officialPath);
        var restarts = 0;
        var workerPid = 0;
        string? stderr = null;
        if (engine is WorkerEngine worker)
        {
            restarts = worker.WorkerRestartCount;
            workerPid = worker.WorkerProcessId;
            stderr = worker.LastWorkerStderrTail;
        }
        int? hresult;
        string? message;
        lock (Sync)
        {
            hresult = _lastHResult;
            message = _lastMessage;
        }
        var version = typeof(AppSession).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        var snapshot = new DiagnosticsSnapshot
        {
            Version = version,
            AbiVersion = (int)Engine.SupportedAbiVersion,
            Runtime = RuntimeInformation.FrameworkDescription,
            OperatingSystem = RuntimeInformation.OSDescription,
            ZsBackendPath = zsPath,
            ZsBackendSha256 = zsSha ?? "(missing)",
            ZsBackendMatchesPin = zsSha is null
                ? null
                : string.Equals(zsSha, DiagnosticsReport.PinnedZsBackendSha256, StringComparison.OrdinalIgnoreCase),
            OfficialBackendPath = officialPath,
            OfficialBackendSha256 = officialSha ?? "(missing)",
            OfficialBackendMatchesPin = officialSha is null
                ? null
                : string.Equals(officialSha, DiagnosticsReport.PinnedOfficialBackendSha256, StringComparison.OrdinalIgnoreCase),
            ConfigLocation = DescribeConfig(session.Backend),
            LogDirectory = DescribeLogDirectory(session.Backend),
            WorkerRestartCount = restarts,
            WorkerProcessId = workerPid,
            LastErrorHResult = hresult,
            LastErrorMessage = message,
            WorkerStderrTail = stderr,
        };
        return DiagnosticsReport.Build(snapshot);
    }

    public static bool TryCopy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string DescribeConfig(IRegistryBackend backend) => backend switch
    {
        FileRegistryBackend file => file.FilePath,
        WindowsRegistryBackend => @"HKCU\Software\HelloZip",
        InMemoryRegistryBackend => "(in-memory)",
        _ => backend.GetType().Name,
    };

    private static string DescribeLogDirectory(IRegistryBackend backend) => backend switch
    {
        FileRegistryBackend file => Path.Combine(Path.GetDirectoryName(file.FilePath) ?? ".", "logs"),
        _ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelloZip", "logs"),
    };
}
