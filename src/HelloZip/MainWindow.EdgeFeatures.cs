using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core;
using HelloZip.Core.Settings;
using HelloZip.Core.Utilities;
using ViewMode = HelloZip.Services.ArchiveViewMode;

namespace HelloZip;

public partial class MainWindow
{
    private Point _dragStartPoint;
    private bool _dragArmed;
    private readonly OperationGate _operationGate = new();
    private bool _applyingColumnOrder;
    private string? _pendingColumnOrder;
    private bool _columnOrderCommitPending;
    private MenuItem? _splitMenuItem;
    private MenuItem? _combineMenuItem;
    private MenuItem? _externalEditMenuItem;
    private MenuItem? _externalDiffMenuItem;
    private Separator? _externalToolsSeparator;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;
    private const int WmAppCommand = 0x0319;
    private const int AppCommandBrowserBackward = 1;
    private const int AppCommandBrowserForward = 2;
    private const int FAppCommandMouse = 0x8000;
    private const int VkBrowserBack = 0xA6;
    private const int VkBrowserForward = 0xA7;
    private const int XButtonBack = 1;
    private const int XButtonForward = 2;
    private const long MouseDuplicateWindowMs = 500;
    private bool _xButtonBackDown;
    private bool _xButtonForwardDown;
    private long _xButtonBackUpTick = long.MinValue / 2;
    private long _xButtonForwardUpTick = long.MinValue / 2;
    private long _lastMouseBackCommandTick = long.MinValue / 2;
    private long _lastMouseForwardCommandTick = long.MinValue / 2;
    private long _lastKeyboardBackTick = long.MinValue / 2;
    private long _lastKeyboardForwardTick = long.MinValue / 2;

    private void AttachSystemBackHook()
    {
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(WndProcHook);
        };
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        var now = Environment.TickCount64;
        if (msg == WmXButtonDown)
        {
            // 鼠标侧键的唯一可靠来源：WM_XBUTTONDOWN。部分鼠标驱动还会在按下/抬起时
            // 额外合成 WM_APPCOMMAND，这里统一路由并记录手势，避免同一次按键被处理两次。
            var button = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (button == XButtonBack)
            {
                var duplicate = !_xButtonBackDown && now - _lastMouseBackCommandTick <= MouseDuplicateWindowMs;
                _xButtonBackDown = true;
                if (!duplicate)
                    NavigateBack();
                handled = true;
            }
            else if (button == XButtonForward)
            {
                var duplicate = !_xButtonForwardDown && now - _lastMouseForwardCommandTick <= MouseDuplicateWindowMs;
                _xButtonForwardDown = true;
                if (!duplicate)
                    NavigateForward();
                handled = true;
            }
            return IntPtr.Zero;
        }
        if (msg == WmXButtonUp)
        {
            var button = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (button == XButtonBack)
            {
                _xButtonBackDown = false;
                _xButtonBackUpTick = now;
                handled = true;
            }
            else if (button == XButtonForward)
            {
                _xButtonForwardDown = false;
                _xButtonForwardUpTick = now;
                handled = true;
            }
            return IntPtr.Zero;
        }
        if (msg == WmAppCommand)
        {
            var commandWord = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
            var cmd = commandWord & 0x0FFF;
            var fromMouse = (commandWord & FAppCommandMouse) != 0;
            if (cmd == AppCommandBrowserBackward)
            {
                if (fromMouse)
                {
                    var duplicate = _xButtonBackDown ||
                                    now - _xButtonBackUpTick <= MouseDuplicateWindowMs ||
                                    now - _lastMouseBackCommandTick <= MouseDuplicateWindowMs;
                    _lastMouseBackCommandTick = now;
                    if (!duplicate)
                        NavigateBack();
                }
                else
                {
                    if (now - _lastKeyboardBackTick > 200)
                        NavigateBack();
                    _lastKeyboardBackTick = now;
                }
                handled = true;
            }
            else if (cmd == AppCommandBrowserForward)
            {
                if (fromMouse)
                {
                    var duplicate = _xButtonForwardDown ||
                                    now - _xButtonForwardUpTick <= MouseDuplicateWindowMs ||
                                    now - _lastMouseForwardCommandTick <= MouseDuplicateWindowMs;
                    _lastMouseForwardCommandTick = now;
                    if (!duplicate)
                        NavigateForward();
                }
                else
                {
                    if (now - _lastKeyboardForwardTick > 200)
                        NavigateForward();
                    _lastKeyboardForwardTick = now;
                }
                handled = true;
            }
            return IntPtr.Zero;
        }
        if (msg == WmKeyDown || msg == WmSysKeyDown)
        {
            var vk = (int)(wParam.ToInt64() & 0xFFFF);
            if (vk == VkBrowserBack)
            {
                if (now - _lastKeyboardBackTick > 200)
                    NavigateBack();
                _lastKeyboardBackTick = now;
                handled = true;
            }
            else if (vk == VkBrowserForward)
            {
                if (now - _lastKeyboardForwardTick > 200)
                    NavigateForward();
                _lastKeyboardForwardTick = now;
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private string CurrentNavigationTarget()
        => _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null
            ? ArchiveAddressDisplay()
            : _currentDirectory;

    private void RecordNavigationTarget(string newTarget)
        => _navigation.RecordTarget(CurrentNavigationTarget(), newTarget);

    private void NavigateBack()
        => ExecuteNavigation(NavigateBackCore);

    private void NavigateBackCore()
    {
        if (_navigation.NavigateBack(CurrentNavigationTarget(), target => { _ = NavigateToAddressCoreAsync(target, suppressHistoryRecord: true); }))
            return;
        _ = NavigateUpCoreAsync();
    }

    private void NavigateForward()
        => ExecuteNavigation(NavigateForwardCore);

    private void NavigateForwardCore()
        => _navigation.NavigateForward(CurrentNavigationTarget(), target => { _ = NavigateToAddressCoreAsync(target, suppressHistoryRecord: true); });

    private double MeasureMinColumnWidth(string sample, double extraPadding)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var family = TryFindResource("AppFontFamily") as FontFamily ?? FontFamily;
            var sizeObj = TryFindResource("AppFontSize");
            var fontSize = sizeObj is double d ? d : FontSize;
            var weightObj = TryFindResource("AppFontWeight");
            var weight = weightObj is FontWeight fw ? fw : FontWeight;
            var formatted = new FormattedText(
                sample,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal),
                fontSize,
                Brushes.Black,
                dpi);
            return Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + extraPadding;
        }
        catch
        {
            return 100 + extraPadding;
        }
    }

    private double MinWidthForColumn(GridViewColumn column)
    {
        if (column == ModifiedColumn)
            return Math.Max(180.0, MeasureMinColumnWidth("2026-12-24 23:59:59", 36));
        if (column == SizeColumn)
            return Math.Max(88.0, MeasureMinColumnWidth("999.99 MB", 34));
        if (column == TypeColumn)
            return Math.Max(84.0, MeasureMinColumnWidth(LocalizationService.T("Main.TypeColumnSample", "ZIP 压缩包"), 28));
        return 140.0;
    }

    /// <summary>
    /// Runs one interactive operation exclusively. Every operation entry point goes through
    /// either this method or <see cref="ExecuteExclusive"/>; the inner helpers must stay raw so
    /// a command that legitimately calls another helper never sees its own lease as "busy".
    /// While the lease is held the main-window content is disabled as well, so clicks and keys
    /// arriving through a modal dialog's nested message loop cannot reach another entry point.
    /// </summary>
    internal async Task ExecuteSafeAsync(Func<Task> action, string errorTitle = "HelloZip")
    {
#pragma warning disable CA2000 // Ownership of the lease is transferred to RunWithLeaseAsync, which disposes it.
        if (_operationGate.TryEnter() is not { } lease)
#pragma warning restore CA2000
        {
            ShowBusy();
            return;
        }
        await RunWithLeaseAsync(lease, action, errorTitle);
    }

    /// <summary>
    /// Runs after the current operation releases the gate instead of being rejected. Only for
    /// forwarded requests the user cannot re-issue by hand (a secondary launch running a
    /// one-shot CLI command): those must never be dropped just because the window is busy.
    /// </summary>
    internal async Task ExecuteWhenIdleAsync(Func<Task> action, string errorTitle = "HelloZip")
    {
        IDisposable lease;
        try
        {
            lease = await _operationGate.EnterAsync();
        }
        catch (OperationCanceledException)
        {
            // The window closed while this forwarded command was queued.
            return;
        }
        await RunWithLeaseAsync(lease, action, errorTitle);
    }

    private async Task RunWithLeaseAsync(IDisposable lease, Func<Task> action, string errorTitle)
    {
        using (lease)
        {
            // A command must not race a background directory/archive load that would change the
            // view underneath it; the pending load is discarded and the current view is kept.
            CancelPendingViewRequests();
            await RunGuardedAsync(action, errorTitle);
        }
    }

    /// <summary>Synchronous twin of <see cref="ExecuteSafeAsync"/> for handlers that block in ShowDialog.</summary>
    internal void ExecuteExclusive(Action action, string errorTitle = "HelloZip")
    {
#pragma warning disable CA2000 // The lease is consumed by the using block below.
        using var lease = _operationGate.TryEnter();
#pragma warning restore CA2000
        if (lease is null)
        {
            ShowBusy();
            return;
        }
        CancelPendingViewRequests();
        RunGuarded(action, errorTitle);
    }

    /// <summary>
    /// View/navigation entry guard. Unlike commands, navigation is simply ignored while an
    /// operation is underway: it has no side effects worth a dialog, and the window is already
    /// visually disabled.
    /// </summary>
    private void ExecuteNavigation(Action action)
    {
#pragma warning disable CA2000 // The lease is consumed by the using block below.
        using var lease = _operationGate.TryEnter();
#pragma warning restore CA2000
        if (lease is null)
            return;
        RunGuarded(action, "HelloZip");
    }

    private async Task RunGuardedAsync(Func<Task> action, string errorTitle)
    {
        SetOperationBusy(true);
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            DiagnosticsService.RecordError(exception);
            MessageDialog.Error(DialogOwner, exception.Message, errorTitle);
        }
        finally
        {
            SetOperationBusy(false);
        }
    }

    private void RunGuarded(Action action, string errorTitle)
    {
        SetOperationBusy(true);
        try
        {
            action();
        }
        catch (Exception exception)
        {
            DiagnosticsService.RecordError(exception);
            MessageDialog.Error(DialogOwner, exception.Message, errorTitle);
        }
        finally
        {
            SetOperationBusy(false);
        }
    }

    /// <summary>Test seam: lets the app-level tests observe the busy notice without a modal dialog.</summary>
    internal Action? BusyNoticeSink { get; set; }

    private void ShowBusy()
    {
        if (BusyNoticeSink is { } sink)
        {
            sink();
            return;
        }
        MessageDialog.Info(
            DialogOwner,
            LocalizationService.T("Common.BusyMessage", "当前已有任务正在执行，请等待其完成。"),
            "HelloZip");
    }

    private IInputElement? _focusBeforeBusy;
    private UIElement? _focusAfterBusy;

    /// <summary>
    /// Queues keyboard focus for a control that is about to be shown inside a gated action
    /// (for example the inline rename box). Disabling RootLayout removes keyboard focus, so
    /// Focus() during the action has no effect; the element is focused when the layout is
    /// enabled again.
    /// </summary>
    internal void FocusWhenIdle(UIElement element)
    {
        if (RootLayout is { IsEnabled: false })
            _focusAfterBusy = element;
        else
            element.Focus();
    }

    private void SetOperationBusy(bool busy)
    {
        if (RootLayout is null)
            return;
        if (busy)
        {
            // Disabling the whole content root is what blocks clicks arriving through a modal
            // dialog's nested message loop. WPF drops keyboard focus when it is disabled, so
            // remember where it was and restore it (or a queued target) once the gate releases.
            if (IsVisible && !_windowClosed)
                _focusBeforeBusy = Keyboard.FocusedElement;
            RootLayout.IsEnabled = false;
            return;
        }
        RootLayout.IsEnabled = true;
        if (IsVisible && !_windowClosed)
        {
            if (_focusAfterBusy is { IsEnabled: true, IsVisible: true } requested)
                requested.Focus();
            else if (_focusBeforeBusy is UIElement { IsEnabled: true, IsVisible: true } previous)
                previous.Focus();
            else
                FileList.Focus();
        }
        _focusAfterBusy = null;
        _focusBeforeBusy = null;
    }

    private string ResolveWorkBaseDirectory()
    {
        var settings = _session.Settings;
        var mode = settings.WorkFolderMode;
        if (mode != 0 && settings.WorkFolderRemovableOnly)
        {
            var isRemovable = false;
            try
            {
                var root = Path.GetPathRoot(_sessionController.ArchivePath);
                if (!string.IsNullOrEmpty(root))
                    isRemovable = new DriveInfo(root).DriveType == DriveType.Removable;
            }
            catch
            {
                isRemovable = false;
            }
            if (!isRemovable)
                return Path.GetTempPath();
        }
        return mode switch
        {
            1 => Path.GetDirectoryName(_sessionController.ArchivePath) ?? Path.GetTempPath(),
            2 when Directory.Exists(settings.WorkFolderPath) => settings.WorkFolderPath,
            _ => Path.GetTempPath(),
        };
    }

    private string? EnsureArchivePasswordForMutation()
    {
        var needsPassword = _sessionController.ArchiveEntries.Any(e => e.IsEncrypted) || (_sessionController.Archive?.HeadersEncrypted == true);
        if (!needsPassword)
            return string.IsNullOrEmpty(_sessionController.ArchivePassword) ? null : _sessionController.ArchivePassword;
        if (!string.IsNullOrEmpty(_sessionController.ArchivePassword))
            return _sessionController.ArchivePassword;
        var title = LocalizationService.T("Common.PasswordRequiredTitle", "需要密码");
        var message = LocalizationService.F("Msg.ArchiveNeedsPasswordModify", "压缩包“{0}”包含加密内容，请输入密码以继续修改：", Path.GetFileName(_sessionController.ArchivePath));
        var entered = PasswordPromptOverride is { } prompt
            ? prompt(title, message)
            : TextInputDialog.Prompt(DialogOwner, title, message, isPassword: true);
        if (entered is null)
            return string.Empty; // cancelled sentinel distinct from null (no password needed)
        // Deliberately NOT cached here. The mutation may still reject this password (data-only
        // encrypted archives reopen for listing without one, so a successful reopen is not proof).
        // Every caller feeds the value through SelectPasswordForReopenAfterMutation: only a
        // successful mutation/reopen writes it into ArchivePassword; a failure clears it.
        return entered;
    }

    /// <summary>
    /// Returns the password to use for read operations on the currently open archive.
    /// null = no password is needed (or none was provided); string.Empty = the user cancelled a
    /// required prompt, so the caller must abort; otherwise the password to use. A password typed
    /// here is kept only in memory for this archive and is never saved to settings or the book.
    /// </summary>
    private string? EnsureArchivePasswordForRead()
    {
        if (!_sessionController.NeedsPassword)
            return string.IsNullOrEmpty(_sessionController.ArchivePassword) ? null : _sessionController.ArchivePassword;
        if (!string.IsNullOrEmpty(_sessionController.ArchivePassword))
            return _sessionController.ArchivePassword;
        var entered = TextInputDialog.Prompt(
            DialogOwner, LocalizationService.T("Common.PasswordRequiredTitle", "需要密码"),
            LocalizationService.F("Msg.ArchiveNeedsPasswordRead", "压缩包“{0}”的内容已加密，请输入密码以继续：", Path.GetFileName(_sessionController.ArchivePath)),
            isPassword: true);
        if (entered is null)
            return string.Empty; // cancelled sentinel distinct from null (no password needed)
        _sessionController.ArchivePassword = entered;
        return entered;
    }

    /// <summary>
    /// Throws a clear IOException after Extract returns when one or more synchronous
    /// FileCommitted callbacks failed to write the archive's Zone.Identifier stream. The counter
    /// is checked after the engine call because the native bridge is not guaranteed to propagate
    /// an exception thrown inside a callback (Worker-03 fixed the host path, but a local count is
    /// reliable for the in-process engine as well and never loses a failure).
    /// </summary>
    internal static void ThrowIfZonePropagationFailed(int failedCount)
    {
        if (failedCount > 0)
            throw new IOException(LocalizationService.F(
                "Zone.PropagationFailed",
                "有 {0} 个已解压文件未能写入来源区域标记（Zone.Identifier），操作已中止。", failedCount));
    }

    private void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragArmed = false;
        if (e.OriginalSource is not DependencyObject dep)
            return;
        if (FindAncestor<GridViewColumnHeader>(dep) is not null ||
            FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(dep) is not null)
            return;
        if (ItemsControl.ContainerFromElement(FileList, dep) is not ListViewItem)
            return;
        _dragStartPoint = e.GetPosition(FileList);
        _dragArmed = true;
    }

    private void FileList_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed)
            return;
        var pos = e.GetPosition(FileList);
        if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragArmed = false;
        StartDragOut();
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void StartDragOut()
    {
        // A drag session runs a nested OLE message loop whose callbacks extract on arbitrary
        // threads. Hold the operation lease for its whole duration so navigation, the toolbar or
        // another drop cannot mutate the shared archive/selection state mid-drag. Do NOT disable
        // RootLayout here: disabling the drag source subtree can prevent DoDragDrop from starting
        // and steals focus from the file list.
#pragma warning disable CA2000 // The lease is consumed by the using block below.
        using var lease = _operationGate.TryEnter();
#pragma warning restore CA2000
        if (lease is null)
            return;
        StartDragOutCore();
    }

    private void StartDragOutCore()
    {
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;
        try
        {
            if (_sessionController.Mode == ViewMode.FileSystem)
            {
                var files = new StringCollection();
                foreach (var item in selected)
                {
                    if (!string.IsNullOrEmpty(item.FullPath))
                        files.Add(item.FullPath);
                }
                if (files.Count == 0)
                    return;
                var data = new DataObject();
                data.SetFileDropList(files);
                DragDrop.DoDragDrop(FileList, data, DragDropEffects.Copy | DragDropEffects.Move);
                return;
            }
            if (_sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null && _engine is not null)
            {
                var virtualItems = BuildVirtualDragItems(selected);
                if (virtualItems.Count == 0)
                    return;
                var vdo = new VirtualFileDataObject(virtualItems);
                DragDrop.DoDragDrop(FileList, vdo, DragDropEffects.Copy);
            }
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Msg.DragExtractFailed", "拖出失败：{0}", exception.Message), LocalizationService.T("Msg.DragDropTitle", "拖放"));
        }
    }

    private List<VirtualFileItem> BuildVirtualDragItems(IReadOnlyList<FileItemViewModel> selected)
    {
        var results = new List<VirtualFileItem>();
        if (_engine is null || string.IsNullOrEmpty(_sessionController.ArchivePath))
            return results;
        // Data-only encrypted archives open for listing without a password. Ask for one before
        // the drag starts because the actual extraction happens later in the COM data callback.
        var readPassword = EnsureArchivePasswordForRead();
        if (readPassword is { Length: 0 })
            return results;
        var needsPassword = _sessionController.NeedsPassword;
        var archivePath = _sessionController.ArchivePath;
        var password = readPassword ?? string.Empty;
        var codePage = _sessionController.ArchiveCodePage;
        var engine = _engine;
        var session = _session;
        var seen = new HashSet<uint>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var basePrefix = _sessionController.ArchivePrefix;
        // One thread-safe propagator per drag: reads the archive's zone stream once and is
        // invoked from FileCommitted while the engine still holds the extracted file's handle
        // (HZ-08: a later path-based pass could be redirected through a junction).
        var zonePropagator = new ZoneIdPropagator(archivePath, session.Settings.PropagateZoneId);

        static DateTime NormalizeModified(long fileTime)
        {
            var modified = FormatFileTime(fileTime);
            return modified == DateTime.MinValue ? DateTime.UtcNow : modified.ToUniversalTime();
        }

        void AddDirectory(string displayName, DateTime modifiedUtc)
        {
            // Never expose raw archive paths (.., drive/ADS colons, device names, control chars)
            // as virtual drag-out names; Explorer may treat them as relative paths on drop.
            if (!PathNameRules.TryNormalizeRelativePath(displayName, out var safeDisplay) ||
                safeDisplay.Length > 259 || !seenNames.Add(safeDisplay))
                return;
            results.Add(new VirtualFileItem(
                safeDisplay, 0UL, modifiedUtc, static () => Stream.Null, IsDirectory: true));
        }

        void AddEntry(EntryInfo entry, string displayName)
        {
            if (entry.IsDirectory || !seen.Add(entry.Index))
                return;
            if (!PathNameRules.TryNormalizeRelativePath(displayName, out var safeDisplay) ||
                safeDisplay.Length > 259 || !seenNames.Add(safeDisplay))
                return;
            var modifiedUtc = NormalizeModified(entry.MTimeUtcFileTime);
            var idx = entry.Index;
            var rel = safeDisplay;
            results.Add(new VirtualFileItem(
                safeDisplay,
                entry.Size,
                modifiedUtc,
                () =>
                {
                    var tempRoot = Path.Combine(Path.GetTempPath(), "HelloZip", "DragOut", Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(tempRoot);
                    session.RegisterTempDirectory(tempRoot);
                    var pwdProvider = string.IsNullOrEmpty(password) ? null : new Func<string?>(() => password);
                    var committed = new List<string>();
                    var committedLock = new object();
                    var zoneFailures = 0;
                    try
                    {
                        using (var arc = engine.OpenArchive(archivePath, pwdProvider, codePage))
                        {
                            arc.Extract(tempRoot, new ExtractOptions
                            {
                                Indices = [idx],
                                Callbacks = new ArchiveCallbacks
                                {
                                    PasswordProvider = pwdProvider,
                                    FileCommitted = path =>
                                    {
                                        lock (committedLock)
                                            committed.Add(path);
                                        var failed = zonePropagator.Propagate(path);
                                        if (failed > 0)
                                            Interlocked.Add(ref zoneFailures, failed);
                                    },
                                },
                                FileCommittedSynchronous = zonePropagator.IsActive,
                            });
                        }
                        // Checked after Extract returns: the native bridge may swallow callback
                        // exceptions, but the synchronous callback's failure count cannot be lost.
                        ThrowIfZonePropagationFailed(Volatile.Read(ref zoneFailures));
                        string extractedPath;
                        lock (committedLock)
                            extractedPath = committed.FirstOrDefault() ?? Path.Combine(tempRoot, rel);
                        if (!File.Exists(extractedPath))
                            throw new FileNotFoundException(LocalizationService.T("Msg.DragEntryMissing", "无法从压缩包解压拖出的文件。"), extractedPath);
                        // The actual output was marked in FileCommitted before returning the stream.
                        return new FileStream(extractedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    }
                    catch
                    {
                        // A wrong password cannot be re-prompted from inside this COM callback;
                        // drop the cached value on the UI thread so the next drag attempt asks
                        // for it again without mutating window state from the OLE consumer thread.
                        if (needsPassword)
                        {
                            try
                            {
                                Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    if (string.Equals(_sessionController.ArchivePassword, password, StringComparison.Ordinal))
                                        _sessionController.ArchivePassword = string.Empty;
                                }));
                            }
                            catch
                            {
                                // Window is already closing: the cache dies with it.
                            }
                        }
                        throw;
                    }
                }));
        }

        foreach (var item in selected)
        {
            if (!item.IsDirectory && item.ArchiveIndex is { } idx)
            {
                var entry = _sessionController.ArchiveEntries.FirstOrDefault(e => e.Index == idx);
                if (entry is not null)
                    AddEntry(entry, item.Name);
            }
            else if (item.IsDirectory)
            {
                var folderPrefix = item.RelativePath.Replace('\\', '/').Trim('/') + "/";
                // Explorer needs the directory descriptors themselves (root first, then nested
                // folders) before the files that live inside them; otherwise a folder drag-out
                // turns into flat file names containing backslashes and cannot be created.
                var rootEntry = item.ArchiveIndex is { } rootIdx
                    ? _sessionController.ArchiveEntries.FirstOrDefault(e => e.Index == rootIdx)
                    : null;
                AddDirectory(item.Name, rootEntry is null ? DateTime.UtcNow : NormalizeModified(rootEntry.MTimeUtcFileTime));
                var folders = new List<(string Name, DateTime Modified)>();
                var files = new List<(EntryInfo Entry, string Name)>();
                foreach (var entry in _sessionController.ArchiveEntries)
                {
                    var norm = entry.RelativePath.Replace('\\', '/').TrimStart('/');
                    if (!norm.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var displayRel = !string.IsNullOrEmpty(basePrefix) &&
                                     norm.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase)
                        ? norm[basePrefix.Length..]
                        : norm;
                    if (entry.IsDirectory)
                        folders.Add((displayRel, NormalizeModified(entry.MTimeUtcFileTime)));
                    else
                        files.Add((entry, displayRel));
                }
                foreach (var folder in folders
                             .OrderBy(f => f.Name.Count(c => c == '/'))
                             .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                    AddDirectory(folder.Name, folder.Modified);
                foreach (var file in files)
                    AddEntry(file.Entry, file.Name);
            }
        }
        return results;
    }

    private void AttachExternalToolMenuItems(ContextMenu menu)
    {
        _splitMenuItem = new MenuItem { Header = LocalizationService.T("Main.CtxSplit", "分卷文件..."), Visibility = Visibility.Collapsed };
        _splitMenuItem.Click += MoreSplit_Click;
        _combineMenuItem = new MenuItem { Header = LocalizationService.T("Main.CtxCombine", "合并分卷..."), Visibility = Visibility.Collapsed };
        _combineMenuItem.Click += MoreCombine_Click;
        menu.Items.Add(_splitMenuItem);
        menu.Items.Add(_combineMenuItem);

        _externalToolsSeparator = new Separator { Visibility = Visibility.Collapsed };
        _externalEditMenuItem = new MenuItem { Header = LocalizationService.T("Main.CtxExternalEdit", "使用外部编辑器打开"), Visibility = Visibility.Collapsed };
        _externalEditMenuItem.Click += (_, _) => EditSelectedWithExternalEditor();
        _externalDiffMenuItem = new MenuItem { Header = LocalizationService.T("Main.CtxExternalDiff", "比较选中文件"), Visibility = Visibility.Collapsed };
        _externalDiffMenuItem.Click += (_, _) => CompareSelectedWithDiffTool();
        menu.Items.Add(_externalToolsSeparator);
        menu.Items.Add(_externalEditMenuItem);
        menu.Items.Add(_externalDiffMenuItem);
    }

    private void UpdateExternalToolMenuStates(IReadOnlyList<FileItemViewModel> selected)
    {
        if (_splitMenuItem is not null && _combineMenuItem is not null)
        {
            var mode = _sessionController.Mode;
            var fs = mode == ViewMode.FileSystem;
            var singleFile = fs && selected.Count == 1 && !selected[0].IsDirectory;
            var isFirstVolume = singleFile && FileSelectionRules.IsFirstVolume(selected[0].Name);
            var infos = SelectionInfos(selected);
            var canSplit = FileSelectionRules.CanSplit(mode, infos, singleFile ? selected[0].Name : null);
            var canCombine = FileSelectionRules.CanCombine(mode, infos, singleFile ? selected[0].Name : null);
            _splitMenuItem.Visibility = singleFile && !isFirstVolume ? Visibility.Visible : Visibility.Collapsed;
            _splitMenuItem.IsEnabled = canSplit && singleFile && !isFirstVolume;
            _combineMenuItem.Visibility = isFirstVolume ? Visibility.Visible : Visibility.Collapsed;
            _combineMenuItem.IsEnabled = canCombine;
        }
        if (_externalEditMenuItem is null || _externalDiffMenuItem is null || _externalToolsSeparator is null)
            return;
        var hasEditor = !string.IsNullOrWhiteSpace(_session.Settings.EditorPath) && File.Exists(_session.Settings.EditorPath);
        var hasDiff = !string.IsNullOrWhiteSpace(_session.Settings.DiffPath) && File.Exists(_session.Settings.DiffPath);
        var fileSelection = selected.Where(i => !i.IsDirectory).ToList();
        _externalEditMenuItem.Header = _sessionController.Mode == ViewMode.Archive
            ? LocalizationService.T("Main.CtxExternalEditReadOnly", "使用外部编辑器打开（临时副本，不写回）")
            : LocalizationService.T("Main.CtxExternalEdit", "使用外部编辑器打开");
        _externalEditMenuItem.Visibility = hasEditor ? Visibility.Visible : Visibility.Collapsed;
        _externalEditMenuItem.IsEnabled = hasEditor && fileSelection.Count == 1;
        _externalDiffMenuItem.Visibility = hasDiff ? Visibility.Visible : Visibility.Collapsed;
        _externalDiffMenuItem.IsEnabled = hasDiff && fileSelection.Count == 2;
        _externalToolsSeparator.Visibility = (hasEditor || hasDiff) ? Visibility.Visible : Visibility.Collapsed;
    }

    private string? MaterializeForTool(FileItemViewModel item)
    {
        if (_sessionController.Mode == ViewMode.FileSystem)
            return File.Exists(item.FullPath) ? item.FullPath : null;
        if (_engine is null || item.ArchiveIndex is null || string.IsNullOrEmpty(_sessionController.ArchivePath))
            return null;
        var engine = _engine;
        var archivePath = _sessionController.ArchivePath;
        var codePage = _sessionController.ArchiveCodePage;
        var idx = item.ArchiveIndex.Value;
        var tempRoot = Path.Combine(ResolveWorkBaseDirectory(), "HelloZip", "Tool", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        _session.RegisterTempDirectory(tempRoot);
        // Zone.Identifier is written in FileCommitted while the extracted file is still pinned by
        // the engine; never after the extraction returns (HZ-08).
        var zonePropagator = new ZoneIdPropagator(archivePath, _session.Settings.PropagateZoneId);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            // Data-only encrypted archives: ask for the password right before extraction.
            var readPassword = EnsureArchivePasswordForRead();
            if (readPassword is { Length: 0 })
                return null;
            var attemptPassword = readPassword;
            var passwordProvider = string.IsNullOrEmpty(attemptPassword) ? null : new Func<string?>(() => attemptPassword);
            var committed = new List<string>();
            var committedLock = new object();
            var zoneFailures = 0;
            var progress = CreateEngineProgressWindow(
                DialogOwner, LocalizationService.T("Tool.PreparingTitle", "正在准备文件"), item.Name,
                ctx =>
                {
                    using var archive = engine.OpenArchive(archivePath, passwordProvider, codePage);
                    archive.Extract(tempRoot, new ExtractOptions
                    {
                        Indices = [idx],
                        Control = ctx.Control,
                        Callbacks = new ArchiveCallbacks
                        {
                            Progress = p => ctx.Report(p),
                            PasswordProvider = passwordProvider,
                            FileCommitted = path =>
                            {
                                lock (committedLock)
                                    committed.Add(path);
                                var failed = zonePropagator.Propagate(path);
                                if (failed > 0)
                                    Interlocked.Add(ref zoneFailures, failed);
                            },
                        },
                        FileCommittedSynchronous = zonePropagator.IsActive,
                    });
                    ThrowIfZonePropagationFailed(Volatile.Read(ref zoneFailures));
                    return Task.CompletedTask;
                });
            if (progress.Run())
            {
                string extracted;
                lock (committedLock)
                    extracted = committed.FirstOrDefault() ?? Path.Combine(tempRoot, item.RelativePath.Replace('/', '\\'));
                if (!File.Exists(extracted))
                    return null;
                // The actual output was marked in FileCommitted before the external tool runs.
                return extracted;
            }
            // A failed read of an encrypted archive most likely means a wrong password.
            if (_sessionController.NeedsPassword)
                _sessionController.ArchivePassword = string.Empty;
            if (progress.WasCancelled || attempt == 2 || progress.ErrorMessage is null ||
                !CredentialErrors.IsCredentialFailure(progress.ErrorHResult, progress.ErrorMessage, _sessionController.NeedsPassword))
            {
                if (progress.ErrorMessage is not null)
                    MessageDialog.Error(DialogOwner, progress.ErrorMessage, LocalizationService.T("Tool.ExternalToolTitle", "外部工具"));
                return null;
            }
            var retry = TextInputDialog.Prompt(
                DialogOwner, LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                LocalizationService.F("Tool.PrepareRetryPassword", "无法准备文件“{0}”：{1}\n\n请重新输入密码：", item.Name, progress.ErrorMessage),
                isPassword: true);
            if (retry is null)
            {
                MessageDialog.Error(DialogOwner, progress.ErrorMessage, LocalizationService.T("Tool.ExternalToolTitle", "外部工具"));
                return null;
            }
            _sessionController.ArchivePassword = retry;
        }
        return null;
    }

    private void EditSelectedWithExternalEditor()
        => ExecuteExclusive(EditSelectedWithExternalEditorCore, LocalizationService.T("Tool.EditorTitle", "外部编辑器"));

    private void EditSelectedWithExternalEditorCore()
    {
        var editor = _session.Settings.EditorPath;
        if (string.IsNullOrWhiteSpace(editor) || !File.Exists(editor))
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Tool.EditorNotConfigured", "请先在“设置 → 工具与高级”中配置有效的编辑器路径。"), LocalizationService.T("Tool.EditorTitle", "外部编辑器"));
            return;
        }
        var file = SelectedItems().FirstOrDefault(i => !i.IsDirectory);
        if (file is null)
            return;
        if (_sessionController.Mode == ViewMode.Archive)
        {
            var confirmed = MessageDialog.Confirm(
                DialogOwner,
                LocalizationService.T(
                    "Tool.EditorArchiveReadOnlyConfirm",
                    "当前处于压缩包浏览模式：文件将被解压到临时目录供查看（临时副本，不是压缩包内文件）。\n\n在外部编辑器中做的修改不会写回压缩包，退出 HelloZip 后临时目录会被清理。\n\n是否仍要继续？"),
                LocalizationService.T("Tool.EditorTitle", "外部编辑器"),
                LocalizationService.T("Common.Ok", "确定"));
            if (!confirmed)
                return;
        }
        var target = MaterializeForTool(file);
        if (target is null)
            return;
        try
        {
            ExternalToolLauncher.Start(editor, CommandLineHelper.QuoteArgument(target));
        }
        catch (Exception ex)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Tool.EditorLaunchFailed", "无法启动外部编辑器：{0}", ex.Message), LocalizationService.T("Tool.EditorTitle", "外部编辑器"));
        }
    }

    private void CompareSelectedWithDiffTool()
        => ExecuteExclusive(CompareSelectedWithDiffToolCore, LocalizationService.T("Tool.DiffTitle", "文件比较"));

    private void CompareSelectedWithDiffToolCore()
    {
        var diff = _session.Settings.DiffPath;
        if (string.IsNullOrWhiteSpace(diff) || !File.Exists(diff))
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Tool.DiffNotConfigured", "请先在“设置 → 工具与高级”中配置有效的文件比较工具路径。"), LocalizationService.T("Tool.DiffTitle", "文件比较"));
            return;
        }
        var files = SelectedItems().Where(i => !i.IsDirectory).ToList();
        if (files.Count != 2)
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Tool.DiffSelectTwo", "请同时选中两个文件后再执行比较。"), LocalizationService.T("Tool.DiffTitle", "文件比较"));
            return;
        }
        var left = MaterializeForTool(files[0]);
        var right = left is not null ? MaterializeForTool(files[1]) : null;
        if (left is null || right is null)
            return;
        try
        {
            ExternalToolLauncher.Start(diff, CommandLineHelper.JoinArguments(left, right));
        }
        catch (Exception ex)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Tool.DiffLaunchFailed", "无法启动文件比较工具：{0}", ex.Message), LocalizationService.T("Tool.DiffTitle", "文件比较"));
        }
    }

    private void AttachColumnOrderPersistence()
    {
        if (DetailsGridView is null)
            return;
        DetailsGridView.Columns.CollectionChanged += (_, _) =>
        {
            if (_applyingColumnOrder || DetailsGridView is null)
                return;
            var ids = new List<int>();
            foreach (var col in DetailsGridView.Columns)
            {
                var id = ColumnIdOf(col);
                if (id >= 0 && !ids.Contains(id))
                    ids.Add(id);
            }
            // Keep hidden columns' previous positions so reordering visible columns never drops them.
            var previous = NormalizeAllColumnIds(_session.Settings.ColumnOrder);
            foreach (var id in previous)
            {
                if (!ids.Contains(id))
                    ids.Add(id);
            }
            if (ids.Count == 9)
            {
                var serialized = string.Join(",", ids);
                if (string.Equals(serialized, _session.Settings.ColumnOrder, StringComparison.Ordinal))
                    return;
                _pendingColumnOrder = serialized;
                if (_columnOrderCommitPending)
                    return;
                _columnOrderCommitPending = true;
                Dispatcher.BeginInvoke(new Action(CommitPendingColumnOrder), DispatcherPriority.Background);
            }
        };
    }

    private void CommitPendingColumnOrder()
    {
        _columnOrderCommitPending = false;
        var serialized = _pendingColumnOrder;
        _pendingColumnOrder = null;
        if (_windowClosed || Dispatcher.HasShutdownStarted || string.IsNullOrEmpty(serialized) ||
            string.Equals(serialized, _session.Settings.ColumnOrder, StringComparison.Ordinal))
            return;
        var updated = _session.Settings.Clone();
        updated.ColumnOrder = serialized;
        if (!_session.PersistSettings(updated))
            ShowSettingsSaveFailed();
    }

    private static List<int> NormalizeAllColumnIds(string? columnOrder)
    {
        var raw = columnOrder ?? "0,1,2";
        var ids = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var v) ? v : -1)
            .Where(v => v is >= 0 and <= 8)
            .Distinct()
            .ToList();
        foreach (var required in new[] { 0, 1, 2 })
        {
            if (!ids.Contains(required))
                ids.Add(required);
        }
        if (!ids.Contains(3))
        {
            var sizeIndex = ids.IndexOf(1);
            ids.Insert(sizeIndex >= 0 ? sizeIndex + 1 : ids.Count, 3);
        }
        for (var ext = 4; ext <= 8; ext++)
        {
            if (!ids.Contains(ext))
                ids.Add(ext);
        }
        return ids;
    }

    private static List<int> NormalizeColumnIds(string? columnOrder, bool showTypeColumn)
    {
        var ids = NormalizeAllColumnIds(columnOrder);
        if (!showTypeColumn)
            ids.Remove(3);
        return ids;
    }

    private int ColumnIdOf(GridViewColumn column)
    {
        if (ReferenceEquals(column, NameColumn)) return 0;
        if (ReferenceEquals(column, SizeColumn)) return 1;
        if (ReferenceEquals(column, ModifiedColumn)) return 2;
        if (ReferenceEquals(column, TypeColumn)) return 3;
        if (ReferenceEquals(column, PackedSizeColumn)) return 4;
        if (ReferenceEquals(column, RatioColumn)) return 5;
        if (ReferenceEquals(column, CrcColumn)) return 6;
        if (ReferenceEquals(column, EncryptedColumn)) return 7;
        if (ReferenceEquals(column, AttributesColumn)) return 8;
        return -1;
    }

    private bool ColumnsMatchDesired(IReadOnlyList<int> desired)
    {
        if (DetailsGridView.Columns.Count != desired.Count)
            return false;
        for (var i = 0; i < desired.Count; i++)
        {
            if (ColumnIdOf(DetailsGridView.Columns[i]) != desired[i])
                return false;
        }
        return true;
    }

    private void ApplyColumnOrder()
    {
        if (DetailsGridView is null)
            return;
        var desired = NormalizeColumnIds(_session.Settings.ColumnOrder, _showTypeColumn);
        if (!_showPackedSizeColumn) desired.Remove(4);
        if (!_showRatioColumn) desired.Remove(5);
        if (!_showCrcColumn) desired.Remove(6);
        if (!_showEncryptedColumn) desired.Remove(7);
        if (!_showAttributesColumn) desired.Remove(8);
        if (ColumnsMatchDesired(desired))
            return; // Unrelated settings or persisted column drags: exact sequence already matches.
        _applyingColumnOrder = true;
        try
        {
            DetailsGridView.Columns.Clear();
            foreach (var id in desired)
            {
                DetailsGridView.Columns.Add(id switch
                {
                    1 => SizeColumn,
                    2 => ModifiedColumn,
                    3 => TypeColumn,
                    4 => PackedSizeColumn,
                    5 => RatioColumn,
                    6 => CrcColumn,
                    7 => EncryptedColumn,
                    8 => AttributesColumn,
                    _ => NameColumn,
                });
            }
        }
        finally
        {
            _applyingColumnOrder = false;
        }
    }

    private void ApplyLocalizedLabels()
    {
        var loc = _session.Localization;
        AddButton.ToolTip = loc.Get("HelloZip/Toolbar.Add", "压缩");
        ExtractButton.ToolTip = loc.Get("HelloZip/Toolbar.Extract", "解压");
        TestButton.ToolTip = loc.Get("HelloZip/Toolbar.Test", "测试");
        DeleteButton.ToolTip = loc.Get("HelloZip/Toolbar.Delete", "删除");
        OptionsButton.ToolTip = loc.Get("HelloZip/Toolbar.Options", "设置");
        EmptyStateText.Text = loc.Get("HelloZip/FileList.Empty", "此文件夹为空");
        var isEn = loc.IsEnglish;
        foreach (var item in HelloZip.Core.Settings.HelloZipDefaults.ContextMenuCatalog)
        {
            if (_contextItems.TryGetValue(item.Key, out var menuItem))
                menuItem.Header = isEn ? item.DefaultLabelEn : item.DefaultLabelZhHans;
        }
        UpdateMoreMenuLabels();
        if (_splitMenuItem is not null)
            _splitMenuItem.Header = LocalizationService.T("Main.CtxSplit", "分卷文件...");
        if (_combineMenuItem is not null)
            _combineMenuItem.Header = LocalizationService.T("Main.CtxCombine", "合并分卷...");
        if (_externalEditMenuItem is not null)
            _externalEditMenuItem.Header = LocalizationService.T("Main.CtxExternalEdit", "使用外部编辑器打开");
        if (_externalDiffMenuItem is not null)
            _externalDiffMenuItem.Header = LocalizationService.T("Main.CtxExternalDiff", "比较选中文件");
        if (ModeBadgeText is not null)
        {
            ModeBadgeText.Text = _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null
                ? LocalizationService.F("Main.ModeArchiveFmt", "压缩包 · {0}", _sessionController.Archive.FormatName)
                : LocalizationService.T("Main.ModeFileBrowse", "文件浏览");
        }
        UpdateSortHeaders();
        // The properties action is labelled "Archive info" while browsing an archive; re-apply
        // that context-sensitive header after a language/theme refresh.
        UpdateMenuStates();
        ApplyPortableFallbackNotice();
    }

    internal void ShowPortableFallbackNotice(PortableStorageResolution resolution)
    {
        _portableFallback = resolution;
        _portableFallbackDismissed = false;
        ApplyPortableFallbackNotice();
    }

    private void ApplyPortableFallbackNotice()
    {
        if (PortableFallbackBanner is null)
            return;
        if (_portableFallback is { Mode: not PortableStorageMode.Portable } notice && !_portableFallbackDismissed)
        {
            PortableFallbackNoticeText.Text = notice.Mode == PortableStorageMode.TempFallback
                ? LocalizationService.F(
                    "Portable.FallbackTempMessage",
                    "当前便携程序目录不可写，已自动改用临时配置保存设置：\n{0}\n应用可继续正常使用；如需便携保存，请将程序移动到可写目录。\n原始便携目录未被写入（原因：{1}）。",
                    notice.FallbackProfilePath ?? string.Empty,
                    notice.Reason ?? string.Empty)
                : LocalizationService.F(
                    "Portable.FallbackReadOnlyMessage",
                    "当前便携程序目录不可写，且无法创建临时配置，已以只读模式启动：设置修改不会被保存，应用其余功能仍可正常使用。\n原始便携目录未被写入（原因：{0}）。",
                    notice.Reason ?? string.Empty);
            PortableFallbackBanner.Visibility = Visibility.Visible;
        }
        else
        {
            PortableFallbackBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void PortableFallbackDismiss_Click(object sender, RoutedEventArgs e)
    {
        _portableFallbackDismissed = true;
        ApplyPortableFallbackNotice();
    }

    private void UpdateMoreMenuLabels()
    {
        void Set(string key, string locKey, string fallback)
        {
            if (_moreItems.TryGetValue(key, out var item))
                item.Header = LocalizationService.T(locKey, fallback);
        }
        Set("rename", "Main.MoreRename", "重命名");
        Set("newfolder", "Main.MoreNewFolder", "新建文件夹");
        Set("copy", "Main.MoreCopy", "复制");
        Set("cut", "Main.MoreCut", "剪切");
        Set("paste", "Main.MorePaste", "粘贴");
        Set("hash", "Main.MoreHash", "哈希校验...");
        Set("properties", "Main.MoreProperties", "属性");
        Set("encoding", "Main.MoreEncoding", "使用指定编码重新打开");
        if (_moreEncodingMenuItem is not null)
        {
            foreach (var item in _moreEncodingMenuItem.Items)
            {
                if (item is MenuItem { Tag: uint cp } menuItem)
                    menuItem.Header = ZipEncodingUi.LabelFor(cp);
            }
        }
        if (_moreSplitMenuItem is not null)
            _moreSplitMenuItem.Header = LocalizationService.T("Main.MoreSplit", "分卷文件...");
        if (_moreCombineMenuItem is not null)
            _moreCombineMenuItem.Header = LocalizationService.T("Main.MoreCombine", "合并分卷...");
        if (_moreShortcutsMenuItem is not null)
            _moreShortcutsMenuItem.Header = LocalizationService.T("Main.MoreShortcuts", "快捷键帮助");
    }
}
