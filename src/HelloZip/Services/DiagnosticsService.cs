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

    private sealed record ReportState(
        string ZsPath,
        string OfficialPath,
        int WorkerRestarts,
        int WorkerProcessId,
        string? WorkerStderrTail,
        int? LastHResult,
        string? LastMessage,
        string ConfigLocation,
        string LogDirectory,
        string Version,
        int AbiVersion,
        string Runtime,
        string OperatingSystem);

    public static string BuildReport(AppSession session)
    {
        var state = CaptureReportState(session);
        var zsSha = DiagnosticsReport.ComputeSha256(state.ZsPath);
        var officialSha = DiagnosticsReport.ComputeSha256(state.OfficialPath);
        return DiagnosticsReport.Build(CreateSnapshot(state, zsSha, officialSha));
    }

    public static async Task<string> BuildReportAsync(
        AppSession session, CancellationToken cancellationToken = default)
    {
        // Capture every session/worker/error field on the calling thread before hashing, so the
        // background work only touches immutable values even if the session is disposed meanwhile.
        var state = CaptureReportState(session);
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(async () =>
        {
            var zsSha = await DiagnosticsReport.ComputeSha256Async(state.ZsPath, cancellationToken).ConfigureAwait(false);
            var officialSha = await DiagnosticsReport.ComputeSha256Async(state.OfficialPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return DiagnosticsReport.Build(CreateSnapshot(state, zsSha, officialSha));
        }, cancellationToken).ConfigureAwait(false);
    }

    private static ReportState CaptureReportState(AppSession session)
    {
        var engine = session.CurrentEngine;
        var zsPath = engine?.BackendPath ?? session.EnginePath;
        var officialPath = engine?.OfficialBackendPath ?? session.OfficialEnginePath;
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
        return new ReportState(
            zsPath,
            officialPath,
            restarts,
            workerPid,
            stderr,
            hresult,
            message,
            DescribeConfig(session.Backend),
            DescribeLogDirectory(session.Backend),
            version,
            (int)Engine.SupportedAbiVersion,
            RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription);
    }

    private static DiagnosticsSnapshot CreateSnapshot(ReportState state, string? zsSha, string? officialSha) =>
        new()
        {
            Version = state.Version,
            AbiVersion = state.AbiVersion,
            Runtime = state.Runtime,
            OperatingSystem = state.OperatingSystem,
            ZsBackendPath = state.ZsPath,
            ZsBackendSha256 = zsSha ?? "(missing)",
            ZsBackendMatchesPin = zsSha is null
                ? null
                : string.Equals(zsSha, DiagnosticsReport.PinnedZsBackendSha256, StringComparison.OrdinalIgnoreCase),
            OfficialBackendPath = state.OfficialPath,
            OfficialBackendSha256 = officialSha ?? "(missing)",
            OfficialBackendMatchesPin = officialSha is null
                ? null
                : string.Equals(officialSha, DiagnosticsReport.PinnedOfficialBackendSha256, StringComparison.OrdinalIgnoreCase),
            ConfigLocation = state.ConfigLocation,
            LogDirectory = state.LogDirectory,
            WorkerRestartCount = state.WorkerRestarts,
            WorkerProcessId = state.WorkerProcessId,
            LastErrorHResult = state.LastHResult,
            LastErrorMessage = state.LastMessage,
            WorkerStderrTail = state.WorkerStderrTail,
        };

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
