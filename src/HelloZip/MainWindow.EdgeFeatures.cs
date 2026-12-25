using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core;
using HelloZip.Core.Settings;
using HelloZip.Core.Utilities;

namespace HelloZip;

public partial class MainWindow
{
    private Point _dragStartPoint;
    private bool _dragArmed;
    private bool _operationBusy;
    private bool _applyingColumnOrder;
    private MenuItem? _splitMenuItem;
    private MenuItem? _combineMenuItem;
    private MenuItem? _externalEditMenuItem;
    private MenuItem? _externalDiffMenuItem;
    private Separator? _externalToolsSeparator;
    private readonly Stack<string> _navBackStack = new();
    private readonly Stack<string> _navForwardStack = new();
    private bool _suppressNavStackPush;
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

    private void RecordNavigationTarget(string newTarget)
    {
        if (_suppressNavStackPush || string.IsNullOrEmpty(newTarget))
            return;
        var current = _mode == ViewMode.Archive && _archive is not null
            ? ArchiveAddressDisplay()
            : _currentDirectory;
        if (!string.IsNullOrEmpty(current) && !string.Equals(current, newTarget, StringComparison.OrdinalIgnoreCase))
        {
            _navBackStack.Push(current);
            if (_navBackStack.Count > 64)
            {
                var trimmed = _navBackStack.Take(64).Reverse().ToList();
                _navBackStack.Clear();
                foreach (var item in trimmed)
                    _navBackStack.Push(item);
            }
            _navForwardStack.Clear();
        }
    }

    private void NavigateBack()
    {
        if (_navBackStack.Count > 0)
        {
            var current = _mode == ViewMode.Archive && _archive is not null
                ? ArchiveAddressDisplay()
                : _currentDirectory;
            var target = _navBackStack.Pop();
            if (!string.IsNullOrEmpty(current))
                _navForwardStack.Push(current);
            _suppressNavStackPush = true;
            try
            {
                NavigateToAddress(target);
            }
            finally
            {
                _suppressNavStackPush = false;
            }
            return;
        }
        NavigateUp();
    }

    private void NavigateForward()
    {
        if (_navForwardStack.Count == 0)
            return;
        var current = _mode == ViewMode.Archive && _archive is not null
            ? ArchiveAddressDisplay()
            : _currentDirectory;
        var target = _navForwardStack.Pop();
        if (!string.IsNullOrEmpty(current))
            _navBackStack.Push(current);
        _suppressNavStackPush = true;
        try
        {
            NavigateToAddress(target);
        }
        finally
        {
            _suppressNavStackPush = false;
        }
    }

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

    private async Task ExecuteSafeAsync(Func<Task> action, string errorTitle = "HelloZip")
    {
        if (_operationBusy)
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Common.BusyMessage", "当前已有任务正在执行，请等待其完成。"), errorTitle);
            return;
        }
        _operationBusy = true;
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, exception.Message, errorTitle);
        }
        finally
        {
            _operationBusy = false;
        }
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
                var root = Path.GetPathRoot(_archivePath);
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
            1 => Path.GetDirectoryName(_archivePath) ?? Path.GetTempPath(),
            2 when Directory.Exists(settings.WorkFolderPath) => settings.WorkFolderPath,
            _ => Path.GetTempPath(),
        };
    }

    private string? EnsureArchivePasswordForMutation()
    {
        var needsPassword = _archiveEntries.Any(e => e.IsEncrypted) || (_archive?.HeadersEncrypted == true);
        if (!needsPassword)
            return string.IsNullOrEmpty(_archivePassword) ? null : _archivePassword;
        if (!string.IsNullOrEmpty(_archivePassword))
            return _archivePassword;
        var entered = TextInputDialog.Prompt(
            DialogOwner, LocalizationService.T("Common.PasswordRequiredTitle", "需要密码"),
            LocalizationService.F("Msg.ArchiveNeedsPasswordModify", "压缩包“{0}”包含加密内容，请输入密码以继续修改：", Path.GetFileName(_archivePath)),
            isPassword: true);
        if (entered is null)
            return string.Empty; // cancelled sentinel distinct from null (no password needed)
        _archivePassword = entered;
        return entered;
    }

    /// <summary>True when the currently open archive contains encrypted data or headers.</summary>
    private bool ArchiveNeedsPassword()
        => _archiveEntries.Any(e => e.IsEncrypted) || (_archive?.HeadersEncrypted == true);

    /// <summary>
    /// Returns the password to use for read operations on the currently open archive.
    /// null = no password is needed (or none was provided); string.Empty = the user cancelled a
    /// required prompt, so the caller must abort; otherwise the password to use. A password typed
    /// here is kept only in memory for this archive and is never saved to settings or the book.
    /// </summary>
    private string? EnsureArchivePasswordForRead()
    {
        if (!ArchiveNeedsPassword())
            return string.IsNullOrEmpty(_archivePassword) ? null : _archivePassword;
        if (!string.IsNullOrEmpty(_archivePassword))
            return _archivePassword;
        var entered = TextInputDialog.Prompt(
            DialogOwner, LocalizationService.T("Common.PasswordRequiredTitle", "需要密码"),
            LocalizationService.F("Msg.ArchiveNeedsPasswordRead", "压缩包“{0}”的内容已加密，请输入密码以继续：", Path.GetFileName(_archivePath)),
            isPassword: true);
        if (entered is null)
            return string.Empty; // cancelled sentinel distinct from null (no password needed)
        _archivePassword = entered;
        return entered;
    }

    /// <summary>
    /// Best-effort Zone.Identifier propagation to exactly the temporary file just extracted for
    /// opening/dragging/launching with an external tool. Never enumerates the temp directory.
    /// </summary>
    private void PropagateZoneToExtractedFile(string archivePath, string extractedPath)
    {
        try
        {
            if (string.IsNullOrEmpty(extractedPath))
                return;
            ZoneIdHelper.PropagateToFiles(archivePath, [extractedPath], _session.Settings.PropagateZoneId);
        }
        catch
        {
            // Mark-of-the-Web propagation is best effort and must not block using the file.
        }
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
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;
        try
        {
            if (_mode == ViewMode.FileSystem)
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
            if (_mode == ViewMode.Archive && _archive is not null && _engine is not null)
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
            MessageDialog.Error(this, LocalizationService.F("Msg.DragExtractFailed", "拖出失败：{0}", exception.Message), LocalizationService.T("Msg.DragDropTitle", "拖放"));
        }
    }

    private List<VirtualFileItem> BuildVirtualDragItems(IReadOnlyList<FileItemViewModel> selected)
    {
        var results = new List<VirtualFileItem>();
        if (_engine is null || string.IsNullOrEmpty(_archivePath))
            return results;
        // Data-only encrypted archives open for listing without a password. Ask for one before
        // the drag starts because the actual extraction happens later in the COM data callback.
        var readPassword = EnsureArchivePasswordForRead();
        if (readPassword is { Length: 0 })
            return results;
        var needsPassword = ArchiveNeedsPassword();
        var archivePath = _archivePath;
        var password = readPassword ?? string.Empty;
        var engine = _engine;
        var session = _session;
        var seen = new HashSet<uint>();
        var basePrefix = _archivePrefix;

        void AddEntry(EntryInfo entry, string displayName)
        {
            if (entry.IsDirectory || !seen.Add(entry.Index))
                return;
            var modified = FormatFileTime(entry.MTimeUtcFileTime);
            var modifiedUtc = modified == DateTime.MinValue ? DateTime.UtcNow : modified.ToUniversalTime();
            var idx = entry.Index;
            var rel = entry.RelativePath.Replace('/', '\\');
            results.Add(new VirtualFileItem(
                displayName.Replace('/', '\\'),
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
                    try
                    {
                        using (var arc = engine.OpenArchive(archivePath, pwdProvider))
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
                                    },
                                },
                            });
                        }
                        string extractedPath;
                        lock (committedLock)
                            extractedPath = committed.FirstOrDefault() ?? Path.Combine(tempRoot, rel);
                        if (!File.Exists(extractedPath))
                            throw new FileNotFoundException(LocalizationService.T("Msg.DragEntryMissing", "无法从压缩包提取拖出文件。"), extractedPath);
                        // Mark the actual output with the archive's zone before returning the stream.
                        PropagateZoneToExtractedFile(archivePath, extractedPath);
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
                                    if (string.Equals(_archivePassword, password, StringComparison.Ordinal))
                                        _archivePassword = string.Empty;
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
                var entry = _archiveEntries.FirstOrDefault(e => e.Index == idx);
                if (entry is not null)
                    AddEntry(entry, item.Name);
            }
            else if (item.IsDirectory)
            {
                var folderPrefix = item.RelativePath.Replace('\\', '/').Trim('/') + "/";
                foreach (var entry in _archiveEntries)
                {
                    var norm = entry.RelativePath.Replace('\\', '/').TrimStart('/');
                    if (!norm.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var displayRel = !string.IsNullOrEmpty(basePrefix) &&
                                     norm.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase)
                        ? norm[basePrefix.Length..]
                        : norm;
                    AddEntry(entry, displayRel);
                }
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
            var fs = _mode == ViewMode.FileSystem;
            var singleFile = fs && selected.Count == 1 && !selected[0].IsDirectory;
            var isFirstVolume = singleFile && selected[0].Name.EndsWith(".001", StringComparison.OrdinalIgnoreCase);
            _splitMenuItem.Visibility = singleFile && !isFirstVolume ? Visibility.Visible : Visibility.Collapsed;
            _splitMenuItem.IsEnabled = singleFile && !isFirstVolume;
            _combineMenuItem.Visibility = isFirstVolume ? Visibility.Visible : Visibility.Collapsed;
            _combineMenuItem.IsEnabled = isFirstVolume;
        }
        if (_externalEditMenuItem is null || _externalDiffMenuItem is null || _externalToolsSeparator is null)
            return;
        var hasEditor = !string.IsNullOrWhiteSpace(_session.Settings.EditorPath) && File.Exists(_session.Settings.EditorPath);
        var hasDiff = !string.IsNullOrWhiteSpace(_session.Settings.DiffPath) && File.Exists(_session.Settings.DiffPath);
        var fileSelection = selected.Where(i => !i.IsDirectory).ToList();
        _externalEditMenuItem.Visibility = hasEditor ? Visibility.Visible : Visibility.Collapsed;
        _externalEditMenuItem.IsEnabled = hasEditor && fileSelection.Count == 1;
        _externalDiffMenuItem.Visibility = hasDiff ? Visibility.Visible : Visibility.Collapsed;
        _externalDiffMenuItem.IsEnabled = hasDiff && fileSelection.Count == 2;
        _externalToolsSeparator.Visibility = (hasEditor || hasDiff) ? Visibility.Visible : Visibility.Collapsed;
    }

    private string? MaterializeForTool(FileItemViewModel item)
    {
        if (_mode == ViewMode.FileSystem)
            return File.Exists(item.FullPath) ? item.FullPath : null;
        if (_engine is null || item.ArchiveIndex is null || string.IsNullOrEmpty(_archivePath))
            return null;
        var engine = _engine;
        var archivePath = _archivePath;
        var idx = item.ArchiveIndex.Value;
        var tempRoot = Path.Combine(ResolveWorkBaseDirectory(), "HelloZip", "Tool", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        _session.RegisterTempDirectory(tempRoot);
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
            var progress = new ProgressWindow(
                this, LocalizationService.T("Tool.PreparingTitle", "正在准备文件"), item.Name,
                ctx =>
                {
                    using var archive = engine.OpenArchive(archivePath, passwordProvider);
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
                            },
                        },
                    });
                    return Task.CompletedTask;
                });
            if (progress.Run())
            {
                string extracted;
                lock (committedLock)
                    extracted = committed.FirstOrDefault() ?? Path.Combine(tempRoot, item.RelativePath.Replace('/', '\\'));
                if (!File.Exists(extracted))
                    return null;
                // Mark the actual output before the external tool is launched with it.
                PropagateZoneToExtractedFile(archivePath, extracted);
                return extracted;
            }
            // A failed read of an encrypted archive most likely means a wrong password.
            if (ArchiveNeedsPassword())
                _archivePassword = string.Empty;
            if (progress.WasCancelled || !ArchiveNeedsPassword() || attempt == 2 || progress.ErrorMessage is null)
            {
                if (progress.ErrorMessage is not null)
                    MessageDialog.Error(this, progress.ErrorMessage, LocalizationService.T("Tool.ExternalToolTitle", "外部工具"));
                return null;
            }
            var retry = TextInputDialog.Prompt(
                this, LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                LocalizationService.F("Tool.PrepareRetryPassword", "无法准备文件“{0}”：{1}\n\n请重新输入密码：", item.Name, progress.ErrorMessage),
                isPassword: true);
            if (retry is null)
            {
                MessageDialog.Error(this, progress.ErrorMessage, LocalizationService.T("Tool.ExternalToolTitle", "外部工具"));
                return null;
            }
            _archivePassword = retry;
        }
        return null;
    }

    private void EditSelectedWithExternalEditor()
    {
        var editor = _session.Settings.EditorPath;
        if (string.IsNullOrWhiteSpace(editor) || !File.Exists(editor))
        {
            MessageDialog.Error(this, LocalizationService.T("Tool.EditorNotConfigured", "请先在“选项 → 文件与工具”中配置有效的编辑器路径。"), LocalizationService.T("Tool.EditorTitle", "外部编辑器"));
            return;
        }
        var file = SelectedItems().FirstOrDefault(i => !i.IsDirectory);
        if (file is null)
            return;
        var target = MaterializeForTool(file);
        if (target is null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(editor)
            {
                Arguments = CommandLineHelper.QuoteArgument(target),
                UseShellExecute = false,
            });
        }
        catch (Exception ex)
        {
            MessageDialog.Error(this, LocalizationService.F("Tool.EditorLaunchFailed", "无法启动外部编辑器：{0}", ex.Message), LocalizationService.T("Tool.EditorTitle", "外部编辑器"));
        }
    }

    private void CompareSelectedWithDiffTool()
    {
        var diff = _session.Settings.DiffPath;
        if (string.IsNullOrWhiteSpace(diff) || !File.Exists(diff))
        {
            MessageDialog.Error(this, LocalizationService.T("Tool.DiffNotConfigured", "请先在“选项 → 文件与工具”中配置有效的文件比较工具路径。"), LocalizationService.T("Tool.DiffTitle", "文件比较"));
            return;
        }
        var files = SelectedItems().Where(i => !i.IsDirectory).ToList();
        if (files.Count != 2)
        {
            MessageDialog.Info(this, LocalizationService.T("Tool.DiffSelectTwo", "请同时选中两个文件后再执行比较。"), LocalizationService.T("Tool.DiffTitle", "文件比较"));
            return;
        }
        var left = MaterializeForTool(files[0]);
        var right = left is not null ? MaterializeForTool(files[1]) : null;
        if (left is null || right is null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(diff)
            {
                Arguments = CommandLineHelper.JoinArguments(left, right),
                UseShellExecute = false,
            });
        }
        catch (Exception ex)
        {
            MessageDialog.Error(this, LocalizationService.F("Tool.DiffLaunchFailed", "无法启动文件比较工具：{0}", ex.Message), LocalizationService.T("Tool.DiffTitle", "文件比较"));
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
                if (col == NameColumn) ids.Add(0);
                else if (col == SizeColumn) ids.Add(1);
                else if (col == ModifiedColumn) ids.Add(2);
                else if (col == TypeColumn) ids.Add(3);
            }
            // TypeColumn is removed from the grid while hidden; keep its slot at the end
            // so reordering the three visible columns is still persisted.
            if (!_showTypeColumn && ids.Count == 3)
                ids.Add(3);
            if (ids.Count is 3 or 4)
            {
                var serialized = string.Join(",", ids);
                _session.Settings.ColumnOrder = serialized;
                SettingsStore.SaveColumnOrder(_session.Backend, serialized);
            }
        };
    }

    private void ApplyColumnOrder()
    {
        if (DetailsGridView is null)
            return;
        var raw = _session.Settings.ColumnOrder ?? "0,1,2";
        var ids = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var v) ? v : -1)
            .Where(v => v is >= 0 and <= 3)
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
        _applyingColumnOrder = true;
        try
        {
            DetailsGridView.Columns.Clear();
            foreach (var id in ids)
            {
                if (id == 3)
                {
                    if (_showTypeColumn)
                        DetailsGridView.Columns.Add(TypeColumn);
                    continue;
                }
                var col = id switch { 1 => SizeColumn, 2 => ModifiedColumn, _ => NameColumn };
                DetailsGridView.Columns.Add(col);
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
        AddButton.ToolTip = loc.Get("HelloZip/Toolbar.Add", "添加");
        ExtractButton.ToolTip = loc.Get("HelloZip/Toolbar.Extract", "提取");
        TestButton.ToolTip = loc.Get("HelloZip/Toolbar.Test", "测试");
        DeleteButton.ToolTip = loc.Get("HelloZip/Toolbar.Delete", "删除");
        OptionsButton.ToolTip = loc.Get("HelloZip/Toolbar.Options", "选项");
        EmptyStateText.Text = loc.Get("HelloZip/FileList.Empty", "此文件夹为空");
        var isEn = loc.IsEnglish;
        foreach (var item in HelloZip.Core.Settings.HelloZipDefaults.ContextMenuCatalog)
        {
            if (_contextItems.TryGetValue(item.Key, out var menuItem))
                menuItem.Header = isEn ? item.DefaultLabelEn : item.DefaultLabelZhHans;
        }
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
            ModeBadgeText.Text = _mode == ViewMode.Archive && _archive is not null
                ? LocalizationService.F("Main.ModeArchiveFmt", "压缩包 · {0}", _archive.FormatName)
                : LocalizationService.T("Main.ModeFileBrowse", "文件浏览");
        }
        UpdateSortHeaders();
    }
}
