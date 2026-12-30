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
/// Builds and redacts diagnostic text. The pinned official backend hash mirrors
/// <c>kExpectedOfficialSha256</c> in <c>src/HelloZip.Engine/src/engine_loader.cpp</c>;
/// keep both in sync when upgrading official 7-Zip. The codec plugin
/// (<c>HelloZip.Codecs.dll</c>) is self-built alongside <c>HelloZip.Engine.dll</c>.
/// </summary>
public static class DiagnosticsReport
{
    public const string PinnedZsBackendSha256 = "(self-built)";
    public const string PinnedOfficialBackendSha256 =
        "500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e";

    // key [=:] value, where the key may be bare or quoted (JSON style) and the value may be a
    // double- or single-quoted string containing spaces / escaped quotes, or a bare token.
    // Single-quoted bodies follow shell/PowerShell semantics: '' is an escaped quote and a
    // backslash is an ordinary character, so 'abc\' is a complete value ending in a backslash.
    // Double-quoted bodies understand backslash escapes (JSON/C) and PowerShell backtick escapes
    // ("a`"b") plus "" doubling. When a quoted value is unterminated (for example "abc\" where
    // the final quote is escaped and nothing closes the string), mask conservatively to the end
    // of that line instead of leaving the tail unredacted. Examples: HZ_PASSWORD=abc,
    // password: s3cr3t, "password":"a b", token='x y', password='it''s secret'.
    private static readonly Regex SecretAssignment = new(
        @"(?i)(?<prefix>(?<keyquote>[""']?)(?:HZ_PASSWORD|HELLOZIP_WORKER_TOKEN|PASSWORD|PASSWD|PWD|TOKEN|SECRET)\b\k<keyquote>\s*[=:]\s*)(?<value>""(?:""""|\\.|`[\s\S]|[^""\\`])*""|'(?:''|[^'])*'|""[^\r\n]*|'[^\r\n]*|[^\s;,""']+)",
        RegexOptions.Compiled);

    // --password value, --password=value, -p value, -p=value, /p value. A quoted value is
    // consumed through its matching closing quote (including PowerShell '' / "" doubling and
    // backtick escapes), so spaces and escaped quotes stay masked instead of leaking the tail.
    // An unterminated quoted value is masked to the end of its line (conservative).
    private static readonly Regex PasswordSwitch = new(
        @"(?i)(?<prefix>(?<!\S)(?:--password|-p|/p)(?:\s*=\s*|\s+))(?<value>""(?:""""|\\.|`[\s\S]|[^""\\`])*""|'(?:''|[^'])*'|""[^\r\n]*|'[^\r\n]*|[^\s""']+)",
        RegexOptions.Compiled);

    // Glued short option: -psecret (the value follows -p directly, without a space or '=').
    // The first value character excludes '=' and whitespace/quotes so the spaced and
    // equal forms above keep their own masked shape and a second pass stays idempotent.
    private static readonly Regex GluedPasswordSwitch = new(
        @"(?i)(?<![A-Za-z0-9_-])(?<prefix>-p)(?<value>[^\s=""'][^\s""']*)",
        RegexOptions.Compiled);

    private static string MaskValue(Match match)
    {
        var prefix = match.Groups["prefix"].Value;
        var value = match.Groups["value"].Value;
        // Keep surrounding quotes (JSON strings, --password="a b"): the result stays readable,
        // valid JSON for object forms, and a second redaction pass is a no-op.
        if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
            return prefix + value[0] + "***" + value[0];
        return prefix + "***";
    }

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
    /// Asynchronous, cancellable variant of <see cref="ComputeSha256"/> for UI callers.
    /// Cancellation is propagated as <see cref="OperationCanceledException"/>; all other
    /// failures (missing/unreadable file) return null exactly like the synchronous API.
    /// </summary>
    public static async ValueTask<string?> ComputeSha256Async(
        string? path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path))
                return null;
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            return Convert.ToHexString(digest).ToLowerInvariant();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Removes password/token values (for example <c>HZ_PASSWORD=...</c>, <c>token: ...</c>,
    /// <c>-p secret</c>, JSON <c>"password":"..."</c> and quoted <c>--password="a b"</c>)
    /// and optionally rewrites a user profile path to <c>%USERPROFILE%</c>.
    /// </summary>
    public static string Redact(string? text, string? userProfilePath = null)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var result = SecretAssignment.Replace(text, MaskValue);
        result = PasswordSwitch.Replace(result, MaskValue);
        result = GluedPasswordSwitch.Replace(result, match => match.Groups["prefix"].Value + "***");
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
        // Every user-visible path or error text in the report (config/log locations, backend
        // paths, last error and worker stderr) goes through Redact with the same profile root.
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var builder = new StringBuilder();
        builder.AppendLine("HelloZip diagnostics");
        builder.AppendLine("version=" + snapshot.Version);
        builder.AppendLine("abi=" + snapshot.AbiVersion);
        if (!string.IsNullOrEmpty(snapshot.Runtime))
            builder.AppendLine("runtime=" + snapshot.Runtime);
        if (!string.IsNullOrEmpty(snapshot.OperatingSystem))
            builder.AppendLine("os=" + snapshot.OperatingSystem);
        AppendBackend(builder, "backend_zs", snapshot.ZsBackendPath, snapshot.ZsBackendSha256,
            snapshot.ZsBackendMatchesPin, PinnedZsBackendSha256, userProfile);
        AppendBackend(builder, "backend_official", snapshot.OfficialBackendPath, snapshot.OfficialBackendSha256,
            snapshot.OfficialBackendMatchesPin, PinnedOfficialBackendSha256, userProfile);
        builder.AppendLine("config=" + Redact(snapshot.ConfigLocation, userProfile));
        builder.AppendLine("log_dir=" + Redact(snapshot.LogDirectory, userProfile));
        builder.AppendLine("worker_pid=" + snapshot.WorkerProcessId);
        builder.AppendLine("worker_restarts=" + snapshot.WorkerRestartCount);
        builder.AppendLine(snapshot.LastErrorHResult is { } hresult
            ? $"last_error_hresult=0x{unchecked((uint)hresult):X8}"
            : "last_error_hresult=none");
        builder.AppendLine("last_error_message=" + (string.IsNullOrEmpty(snapshot.LastErrorMessage)
            ? "(none)"
            : Redact(snapshot.LastErrorMessage, userProfile)));
        var stderr = Redact(snapshot.WorkerStderrTail, userProfile);
        builder.AppendLine("worker_stderr_tail=" + (string.IsNullOrEmpty(stderr) ? "(empty)" : Tail(stderr, 1200)));
        return builder.ToString();
    }

    private static void AppendBackend(
        StringBuilder builder, string prefix, string path, string sha256, bool? matchesPin, string pinnedSha256,
        string? userProfilePath)
    {
        builder.AppendLine(prefix + "_path=" + Redact(path, userProfilePath));
        builder.AppendLine(prefix + "_sha256=" + (string.IsNullOrEmpty(sha256) ? "(missing)" : sha256));
        builder.AppendLine(prefix + "_sha256_pinned=" + pinnedSha256);
        builder.AppendLine(prefix + "_pin_match=" + (matchesPin is null ? "unknown" : matchesPin.Value ? "yes" : "no"));
    }
}
