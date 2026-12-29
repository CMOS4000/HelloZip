using System;
using System.Collections.Generic;
using System.IO;

namespace HelloZip.Services;

internal enum ProgressTerminalState
{
    Completed,
    Cancelled,
    Failed,
}

/// <summary>
/// Decides which progress-window announcements are worth interrupting a screen reader for:
/// stage changes, a few coarse progress milestones and the terminal state. Raw paths, per-file
/// names and repeated refreshes are ignored; without a known total no percentage is invented.
/// </summary>
internal sealed class ProgressAnnouncementPolicy
{
    private readonly Func<DateTime> _clock;
    private DateTime _lastMilestoneAt = DateTime.MinValue;
    private int _announcedMilestone;
    private string? _lastStage;
    private bool _cancellationRequested;
    private bool _terminal;
    private bool _stopped;

    public ProgressAnnouncementPolicy(Func<DateTime>? clock = null)
        => _clock = clock ?? (static () => DateTime.UtcNow);

    /// <summary>Minimum spacing between milestone announcements.</summary>
    public TimeSpan MilestoneInterval { get; set; } = TimeSpan.FromSeconds(3);

    public string? OnProgress(ulong completed, ulong total)
    {
        if (_stopped || _terminal || _cancellationRequested || total == 0)
            return null;
        var clamped = Math.Min(completed, total);
        var percent = clamped * 100.0 / total;
        if (percent >= 100.0)
            return null;
        var milestone = ((int)(percent / 25.0)) * 25;
        if (milestone < 25 || milestone > 75 || milestone <= _announcedMilestone)
            return null;
        var now = _clock();
        if (_lastMilestoneAt != DateTime.MinValue && now - _lastMilestoneAt < MilestoneInterval)
            return null;
        _announcedMilestone = milestone;
        _lastMilestoneAt = now;
        return LocalizationService.F("Progress.AnnounceMilestoneFmt", "已完成 {0}%", milestone);
    }

    public string? OnStage(string? status, IReadOnlyCollection<string>? recentPaths = null)
    {
        if (_stopped || _terminal || _cancellationRequested)
            return null;
        if (!TryNormalizeStage(status, recentPaths, out var text))
            return null;
        if (string.Equals(text, _lastStage, StringComparison.Ordinal))
            return null;
        _lastStage = text;
        return text;
    }

    public string? OnCancelRequested()
    {
        if (_stopped || _terminal || _cancellationRequested)
            return null;
        _cancellationRequested = true;
        return LocalizationService.T("Progress.Cancelling", "正在取消…");
    }

    public string? OnTerminal(ProgressTerminalState state)
    {
        if (_stopped || _terminal)
            return null;
        _terminal = true;
        return state switch
        {
            ProgressTerminalState.Completed => LocalizationService.T("Progress.AnnounceDone", "操作完成"),
            ProgressTerminalState.Cancelled => LocalizationService.T("Progress.AnnounceCancelled", "操作已取消"),
            _ => LocalizationService.T("Progress.AnnounceFailed", "操作失败"),
        };
    }

    public void Stop() => _stopped = true;

    /// <summary>
    /// Stage announcements must never expose a path or a per-file label. Individual compression
    /// sends "[i/n] name" and copy/drag sends the bare item name alongside a progress report, so
    /// bracket-indexed text, path-like text and anything matching recently reported paths (or their
    /// file names) is treated as per-file detail rather than a stage change.
    /// </summary>
    internal static bool TryNormalizeStage(string? status, IReadOnlyCollection<string>? recentPaths, out string text)
    {
        text = string.Empty;
        if (string.IsNullOrWhiteSpace(status))
            return false;
        var trimmed = status.Trim();
        if (trimmed.StartsWith('[') || trimmed.Contains('\\') || trimmed.Contains('/') || Path.HasExtension(trimmed))
            return false;
        if (recentPaths is not null)
        {
            foreach (var path in recentPaths)
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                var trimmedPath = path.Trim();
                if (string.Equals(trimmed, trimmedPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, Path.GetFileName(trimmedPath.TrimEnd('\\', '/')), StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        text = trimmed;
        return true;
    }
}
