using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HelloZip.Core.Diagnostics;

/// <summary>Snapshot of runtime information shown by "copy diagnostics" and <c>hz --version --verbose</c>.</summary>
public sealed record DiagnosticsSnapshot
{
    public string Version { get; init; } = "unknown";
    public int AbiVersion { get; init; }
    public string Runtime { get; init; } = string.Empty;
    public string OperatingSystem { get; init; } = string.Empty;
    public string ZsBackendPath { get; init; } = string.Empty;
    public string ZsBackendSha256 { get; init; } = string.Empty;
    public bool? ZsBackendMatchesPin { get; init; }
    public string OfficialBackendPath { get; init; } = string.Empty;
    public string OfficialBackendSha256 { get; init; } = string.Empty;
    public bool? OfficialBackendMatchesPin { get; init; }
    public string ConfigLocation { get; init; } = string.Empty;
    public string LogDirectory { get; init; } = string.Empty;
    public int WorkerRestartCount { get; init; }
    public int WorkerProcessId { get; init; }
    public int? LastErrorHResult { get; init; }
    public string? LastErrorMessage { get; init; }
    public string? WorkerStderrTail { get; init; }
}

/// <summary>
/// Builds and redacts diagnostic text. The pinned backend hashes mirror the constants in
/// <c>src/HelloZip.Engine/src/engine_loader.cpp</c>; keep both in sync when upgrading a backend.
/// </summary>
public static class DiagnosticsReport
{
    public const string PinnedZsBackendSha256 =
        "d480e5f7acf03183dc8cd9fe341a06d34e768b3c6606c0db4aec2a7d0eb5098e";
    public const string PinnedOfficialBackendSha256 =
        "500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e";

    private static readonly Regex SecretAssignment = new(
        @"(?i)\b(HZ_PASSWORD|HELLOZIP_WORKER_TOKEN|PASSWORD|PASSWD|PWD|TOKEN|SECRET)\b(\s*[=:]\s*)([^\s;,""']+)",
        RegexOptions.Compiled);

    private static readonly Regex PasswordSwitch = new(
        @"(?i)(?<!\S)(--password|-p|/p)(\s+)([^\s]+)",
        RegexOptions.Compiled);

    /// <summary>Computes the lowercase hex SHA-256 of a file, or null when it cannot be read.</summary>
    public static string? ComputeSha256(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            if (!File.Exists(path))
                return null;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Removes password/token values (for example <c>HZ_PASSWORD=...</c>, <c>token: ...</c>,
    /// <c>-p secret</c>) and optionally rewrites a user profile path to <c>%USERPROFILE%</c>.
    /// </summary>
    public static string Redact(string? text, string? userProfilePath = null)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var result = SecretAssignment.Replace(text, "$1$2***");
        result = PasswordSwitch.Replace(result, "$1$2***");
        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            var trimmed = userProfilePath.TrimEnd('\\', '/');
            if (trimmed.Length > 0)
                result = result.Replace(trimmed, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    /// <summary>Returns at most <paramref name="maxChars"/> trailing characters of the trimmed text.</summary>
    public static string Tail(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var trimmed = text.Trim();
        if (maxChars <= 0 || trimmed.Length <= maxChars)
            return trimmed;
        return "…" + trimmed[^maxChars..];
    }

    public static string Build(DiagnosticsSnapshot snapshot)
    {
        var builder = new StringBuilder();
        builder.AppendLine("HelloZip diagnostics");
        builder.AppendLine("version=" + snapshot.Version);
        builder.AppendLine("abi=" + snapshot.AbiVersion);
        if (!string.IsNullOrEmpty(snapshot.Runtime))
            builder.AppendLine("runtime=" + snapshot.Runtime);
        if (!string.IsNullOrEmpty(snapshot.OperatingSystem))
            builder.AppendLine("os=" + snapshot.OperatingSystem);
        AppendBackend(builder, "backend_zs", snapshot.ZsBackendPath, snapshot.ZsBackendSha256,
            snapshot.ZsBackendMatchesPin, PinnedZsBackendSha256);
        AppendBackend(builder, "backend_official", snapshot.OfficialBackendPath, snapshot.OfficialBackendSha256,
            snapshot.OfficialBackendMatchesPin, PinnedOfficialBackendSha256);
        builder.AppendLine("config=" + snapshot.ConfigLocation);
        builder.AppendLine("log_dir=" + snapshot.LogDirectory);
        builder.AppendLine("worker_pid=" + snapshot.WorkerProcessId);
        builder.AppendLine("worker_restarts=" + snapshot.WorkerRestartCount);
        builder.AppendLine(snapshot.LastErrorHResult is { } hresult
            ? $"last_error_hresult=0x{unchecked((uint)hresult):X8}"
            : "last_error_hresult=none");
        builder.AppendLine("last_error_message=" + (string.IsNullOrEmpty(snapshot.LastErrorMessage)
            ? "(none)"
            : Redact(snapshot.LastErrorMessage)));
        var stderr = Redact(snapshot.WorkerStderrTail, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        builder.AppendLine("worker_stderr_tail=" + (string.IsNullOrEmpty(stderr) ? "(empty)" : Tail(stderr, 1200)));
        return builder.ToString();
    }

    private static void AppendBackend(
        StringBuilder builder, string prefix, string path, string sha256, bool? matchesPin, string pinnedSha256)
    {
        builder.AppendLine(prefix + "_path=" + path);
        builder.AppendLine(prefix + "_sha256=" + (string.IsNullOrEmpty(sha256) ? "(missing)" : sha256));
        builder.AppendLine(prefix + "_sha256_pinned=" + pinnedSha256);
        builder.AppendLine(prefix + "_pin_match=" + (matchesPin is null ? "unknown" : matchesPin.Value ? "yes" : "no"));
    }
}
