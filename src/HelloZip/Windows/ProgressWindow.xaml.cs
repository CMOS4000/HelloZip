using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using HelloZip.Services;
using HelloZip.Core;
using HelloZip.Core.Utilities;

namespace HelloZip.Windows;

public sealed class ProgressWindowContext
{
    private readonly ProgressWindow _window;

    internal ProgressWindowContext(ProgressWindow window)
    {
        _window = window;
        Control = new ArchiveControl();
    }

    public ArchiveControl Control { get; }

    public void Report(ArchiveProgress progress)
        => _window.PostProgress(progress.Completed, progress.Total, progress.CurrentPath, progress.PackedBytes);

    public void SetStatus(string status) => _window.PostStatus(status);
}

public partial class ProgressWindow : Window
{
    private readonly Func<ProgressWindowContext, Task> _work;
    private readonly bool _countItems;
    private readonly uint _sizeUnit;
    // Archive work runs in HelloZip.Worker.exe, so "background" must lower that process rather
    // than the UI process. Null means the work itself runs in this process (copy/paste/split).
    private readonly Func<bool, bool>? _backgroundPriority;
    private readonly Stopwatch _stopwatch = new();
    private readonly object _progressLock = new();
    private readonly object _recentPathsLock = new();
    private readonly LinkedList<string> _recentPaths = new();
    private const int RecentPathLimit = 32;
    private readonly ProgressAnnouncementPolicy _announcements;
    private ProgressWindowContext _context = null!;
    private ulong _lastCompleted;
    private ulong _lastTotal;
    private ulong _lastPacked;
    private string? _lastPath;
    private DateTime _lastUiUpdate = DateTime.MinValue;
    private bool _finished;
    private bool _windowClosed;
    private bool _cancelRequested;
    private bool _backgroundMode;
    // Set by the background work itself (Interlocked) before the UI continuation runs. Closing in
    // that gap must not be mistaken for a user cancellation of a still-running operation (HZ-27).
    private int _workCompleted;
    private ProcessPriorityClass _originalPriority = ProcessPriorityClass.Normal;

    public ProgressWindow(
        Window? owner, string title, string description, Func<ProgressWindowContext, Task> work,
        bool countItems = false, uint sizeUnit = 1, Func<bool, bool>? backgroundPriority = null)
    {
        InitializeComponent();
        _announcements = new ProgressAnnouncementPolicy(() => AnnouncementClock());
        WindowAppearanceHelper.ApplyModernChrome(this);
        // Progress details scroll only when needed; the footer buttons stay fixed and reachable.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        Title = title;
        TitleText.Text = title;
        DescriptionText.Text = description;
        _work = work;
        _countItems = countItems;
        _sizeUnit = sizeUnit;
        _backgroundPriority = backgroundPriority;
        if (_countItems)
        {
            // Paste/drag operations report item counts, not bytes: label them accordingly and
            // hide the compression ratio row, which has no meaning for a plain copy.
            TotalSizeLabel.Text = LocalizationService.T("Progress.TotalItems", "总项目");
            RatioLabel.Visibility = Visibility.Collapsed;
            RatioText.Visibility = Visibility.Collapsed;
        }
        ContentRendered += OnContentRendered;
        Closing += (_, args) =>
        {
            if (_finished)
                return;
            if (_context is null)
            {
                _finished = true;
                _announcements.Stop();
                return; // closed before the work started
            }
            if (Volatile.Read(ref _workCompleted) != 0)
            {
                // The background work already finished and only its UI continuation is queued.
                // Keep the dialog open for that continuation, which applies the real outcome
                // (success / error) instead of misreporting it as cancelled.
                args.Cancel = true;
                return;
            }
            args.Cancel = true;
            _cancelRequested = true;
            _context.Control.Cancel();
            CancelButton.IsEnabled = false;
            CurrentFileText.Text = LocalizationService.T("Progress.Cancelling", "正在取消…");
            Announce(_announcements.OnCancelRequested());
        };
        Closed += (_, _) =>
        {
            _windowClosed = true;
            _finished = true;
            _announcements.Stop();
            if (_backgroundMode)
            {
                _backgroundMode = false;
                ApplyBackgroundMode(false);
            }
            // Never free the shared control memory here: a forced close (for example during
            // application shutdown) can happen while the background operation still polls it.
            // Request cancellation instead; OnContentRendered disposes it once the work returns.
            try { _context?.Control.Cancel(); } catch (ObjectDisposedException) { }
            _context = null!;
        };
    }

    public bool Succeeded { get; private set; }
    public bool WasCancelled { get; private set; }
    public string? ErrorMessage { get; private set; }
    /// <summary>HRESULT of the failing operation (0 when not an engine failure).</summary>
    public int ErrorHResult { get; private set; }

    /// <summary>Test seam: runs the work synchronously without showing a modal window.</summary>
    internal static bool RunWorkHeadlessForTests { get; set; }

    /// <summary>Test seam: clock used by the milestone throttle.</summary>
    internal Func<DateTime> AnnouncementClock { get; set; } = static () => DateTime.UtcNow;

    /// <summary>Test seam: observes notifications raised for screen readers.</summary>
    internal static Action<string>? AnnouncementSink { get; set; }

    public bool Run()
    {
        if (RunWorkHeadlessForTests)
            return RunHeadless();
        ShowDialog();
        return Succeeded;
    }

    private bool RunHeadless()
    {
        // Suppress progress/status UI updates (PostProgress/PostStatus check _windowClosed).
        _windowClosed = true;
        var context = new ProgressWindowContext(this);
        _context = context;
        _stopwatch.Start();
        try
        {
            _work(context).GetAwaiter().GetResult();
            if (_cancelRequested || context.Control.IsCancellationRequested)
            {
                WasCancelled = true;
                _finished = true;
                return false;
            }
            Succeeded = true;
            _finished = true;
            return true;
        }
        catch (HelloZipException exception)
        {
            if (_cancelRequested || exception.HResultCode == unchecked((int)0x80004004))
                WasCancelled = true;
            else
            {
                ErrorMessage = exception.Message;
                ErrorHResult = exception.HResultCode;
            }
            _finished = true;
            return false;
        }
        catch (Exception exception)
        {
            if (_cancelRequested)
                WasCancelled = true;
            else
                ErrorMessage = exception.Message;
            _finished = true;
            return false;
        }
        finally
        {
            context.Control.Dispose();
        }
    }

    private async void OnContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnContentRendered;
        var context = new ProgressWindowContext(this);
        _context = context;
        _stopwatch.Start();
        _lastUiUpdate = DateTime.MinValue;
        try
        {
            await Task.Run(async () =>
            {
                try
                {
                    await _work(context);
                }
                finally
                {
                    // Signal completion from the background task itself: the UI continuation may
                    // not have run yet when the user clicks close/cancel.
                    Interlocked.Exchange(ref _workCompleted, 1);
                }
            });
            // Some composite operations (notably "compress each item separately") end their
            // loop normally when cancelled. Treat that as cancellation, never success.
            if (_cancelRequested || context.Control.IsCancellationRequested)
            {
                WasCancelled = true;
                _finished = true;
                if (!_windowClosed)
                {
                    PublishTerminal(ProgressTerminalState.Cancelled);
                    try { DialogResult = false; } catch (InvalidOperationException) { }
                }
                return;
            }
            Succeeded = true;
            _finished = true;
            if (!_windowClosed)
            {
                bool hasTotal;
                lock (_progressLock)
                    hasTotal = _lastTotal > 0;
                if (hasTotal)
                {
                    Progress.IsIndeterminate = false;
                    Progress.Value = 100;
                    PercentText.Text = "100%";
                }
                PublishTerminal(ProgressTerminalState.Completed);
                try { DialogResult = true; } catch (InvalidOperationException) { }
            }
        }
        catch (HelloZipException exception)
        {
            if (_cancelRequested || exception.HResultCode == unchecked((int)0x80004004))
            {
                WasCancelled = true;
            }
            else
            {
                ErrorMessage = exception.Message;
                ErrorHResult = exception.HResultCode;
            }
            _finished = true;
            if (!_windowClosed)
            {
                PublishTerminal(WasCancelled ? ProgressTerminalState.Cancelled : ProgressTerminalState.Failed);
                try { DialogResult = false; } catch (InvalidOperationException) { }
            }
        }
        catch (Exception exception)
        {
            if (_cancelRequested)
                WasCancelled = true;
            else
                ErrorMessage = exception.Message;
            _finished = true;
            if (!_windowClosed)
            {
                TaskbarProgress.ProgressState = WasCancelled ? TaskbarItemProgressState.None : TaskbarItemProgressState.Error;
                PublishTerminal(WasCancelled ? ProgressTerminalState.Cancelled : ProgressTerminalState.Failed);
                try { DialogResult = false; } catch (InvalidOperationException) { }
            }
        }
        finally
        {
            // Safe here: the background work has returned, so no native code still reads the
            // shared control flags. A forced close before this point only cancels the control.
            context.Control.Dispose();
        }
    }

    internal void PostProgress(ulong completed, ulong total, string? currentPath, ulong packedBytes = 0)
    {
        if (_finished || _windowClosed || Dispatcher.HasShutdownStarted)
            return;
        lock (_progressLock)
        {
            _lastCompleted = completed;
            _lastTotal = total;
            _lastPacked = packedBytes;
            _lastPath = currentPath ?? string.Empty;
            if (!string.IsNullOrEmpty(currentPath))
            {
                lock (_recentPathsLock)
                {
                    _recentPaths.AddLast(currentPath);
                    while (_recentPaths.Count > RecentPathLimit)
                        _recentPaths.RemoveFirst();
                }
            }
            if (DateTime.UtcNow - _lastUiUpdate < TimeSpan.FromMilliseconds(60))
                return;
            _lastUiUpdate = DateTime.UtcNow;
        }
        Dispatcher.BeginInvoke(UpdateMetrics);
    }

    internal void PostStatus(string status)
    {
        if (_finished || _windowClosed || Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_finished || _windowClosed || _context is null)
                return;
            if (!string.IsNullOrEmpty(status) && !_context.Control.IsPaused)
                CurrentFileText.Text = status;
            string[] recentPaths;
            lock (_recentPathsLock)
                recentPaths = _recentPaths.ToArray();
            Announce(_announcements.OnStage(status, recentPaths));
        });
    }

    private void UpdateMetrics()
    {
        if (_finished)
            return;
        ulong total;
        ulong lastCompleted;
        ulong lastPacked;
        string? lastPath;
        lock (_progressLock)
        {
            total = _lastTotal;
            lastCompleted = _lastCompleted;
            lastPacked = _lastPacked;
            lastPath = _lastPath;
        }
        var completed = Math.Min(lastCompleted, total == 0 ? lastCompleted : total);
        var hasTotal = total > 0;
        var percent = hasTotal ? Math.Clamp(completed * 100.0 / total, 0, 100) : 0;
        Progress.IsIndeterminate = !hasTotal;
        if (hasTotal)
        {
            Progress.Value = percent;
            TaskbarProgress.ProgressValue = percent / 100.0;
            PercentText.Text = $"{percent:0}%";
            if (TaskbarProgress.ProgressState == TaskbarItemProgressState.Indeterminate)
                TaskbarProgress.ProgressState = TaskbarItemProgressState.Normal;
        }
        else
        {
            // No total was reported: show an indeterminate bar and never invent "0%" or a percentage.
            PercentText.Text = string.Empty;
            if (TaskbarProgress.ProgressState == TaskbarItemProgressState.Normal)
                TaskbarProgress.ProgressState = TaskbarItemProgressState.Indeterminate;
        }
        ElapsedText.Text = FormatDuration(_stopwatch.Elapsed);
        var elapsedSeconds = Math.Max(_stopwatch.Elapsed.TotalSeconds, 0.001);
        var speed = completed / elapsedSeconds;
        if (_countItems)
        {
            SpeedText.Text = speed > 0
                ? LocalizationService.F("Progress.ItemsPerSecondFmt", "{0} 项/秒", Math.Max(1UL, (ulong)Math.Round(speed)))
                : "—";
            if (speed > 0 && total > completed)
                RemainingText.Text = FormatDuration(TimeSpan.FromSeconds((total - completed) / speed));
            else
                RemainingText.Text = total > 0 ? "00:00" : "—";
            ProcessedText.Text = LocalizationService.F("Progress.ItemCountFmt", "{0} 项", completed);
            TotalSizeText.Text = LocalizationService.F("Progress.ItemCountFmt", "{0} 项", total);
            RatioText.Text = "—";
        }
        else
        {
            SpeedText.Text = speed > 0 ? FileSizeFormatter.Format((ulong)speed, _sizeUnit) + "/s" : "—";
            if (speed > 0 && total > completed)
                RemainingText.Text = FormatDuration(TimeSpan.FromSeconds((total - completed) / speed));
            else
                RemainingText.Text = total > 0 ? "00:00" : "—";
            ProcessedText.Text = FileSizeFormatter.Format(completed, _sizeUnit);
            TotalSizeText.Text = FileSizeFormatter.Format(total, _sizeUnit);
            RatioText.Text = (lastPacked > 0 && completed > 0)
                ? $"{Math.Min(999.0, lastPacked * 100.0 / completed):0}%"
                : "—";
        }
        if ((_context is null || !_context.Control.IsPaused) && !string.IsNullOrEmpty(lastPath))
            CurrentFileText.Text = lastPath;
        Announce(_announcements.OnProgress(completed, total));
    }

    internal void PublishTerminal(ProgressTerminalState state)
    {
        var text = _announcements.OnTerminal(state);
        Announce(text, state == ProgressTerminalState.Completed
            ? AutomationNotificationKind.ActionCompleted
            : AutomationNotificationKind.ActionAborted);
    }

    private void Announce(string? text, AutomationNotificationKind kind = AutomationNotificationKind.Other)
    {
        if (string.IsNullOrWhiteSpace(text) || _windowClosed || Dispatcher.HasShutdownStarted)
            return;
        AnnouncementSink?.Invoke(text);
        try
        {
            var peer = UIElementAutomationPeer.FromElement(Progress) ?? UIElementAutomationPeer.CreatePeerForElement(Progress);
            peer?.RaiseNotificationEvent(
                kind,
                kind == AutomationNotificationKind.Other
                    ? AutomationNotificationProcessing.MostRecent
                    : AutomationNotificationProcessing.ImportantMostRecent,
                text,
                "HelloZip.Progress");
        }
        catch
        {
            // UI Automation is best-effort and must never break the operation.
        }
    }

    private void Background_Click(object sender, RoutedEventArgs e)
    {
        var background = !_backgroundMode;
        if (!ApplyBackgroundMode(background))
            return;
        _backgroundMode = background;
        BackgroundButton.Content = background
            ? LocalizationService.T("Progress.Foreground", "前台")
            : LocalizationService.T("Progress.Background", "后台");
    }

    /// <summary>
    /// Applies or clears background priority on the process that performs the work. The supplied
    /// target is used for archive operations (the isolated worker); operations executed in this
    /// process fall back to lowering the current process. Returns false when the change failed.
    /// </summary>
    private bool ApplyBackgroundMode(bool background)
    {
        if (_backgroundPriority is not null)
            return _backgroundPriority(background);
        try
        {
            using var proc = Process.GetCurrentProcess();
            if (background)
            {
                _originalPriority = proc.PriorityClass;
                proc.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            else
            {
                proc.PriorityClass = _originalPriority;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatDuration(TimeSpan span)
    {
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        return $"{span.Minutes:00}:{span.Seconds:00}";
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_finished || _context is null)
            return;
        var paused = !_context.Control.IsPaused;
        _context.Control.IsPaused = paused;
        PauseButton.Content = paused
            ? LocalizationService.T("Progress.Resume", "继续")
            : LocalizationService.T("Progress.Pause", "暂停");
        TaskbarProgress.ProgressState = paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
        if (paused)
        {
            CurrentFileText.Text = LocalizationService.T("Progress.Paused", "已暂停");
        }
        else
        {
            string? path;
            lock (_progressLock)
                path = _lastPath;
            CurrentFileText.Text = path ?? "";
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (HandleKey(e.Key))
            e.Handled = true;
    }

    /// <summary>Keyboard activation shared by the KeyDown handler and headless tests.</summary>
    internal bool HandleKey(Key key)
    {
        if (key != Key.Escape)
            return false;
        Cancel_Click(this, new RoutedEventArgs());
        return true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_finished || _context is null || Volatile.Read(ref _workCompleted) != 0)
            return;
        _cancelRequested = true;
        _context.Control.Cancel();
        CancelButton.IsEnabled = false;
        CurrentFileText.Text = LocalizationService.T("Progress.Cancelling", "正在取消…");
        Announce(_announcements.OnCancelRequested());
    }
}
