using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core;
using HelloZip.Core.Settings;
using HelloZip.Core.Storage;
using HelloZip.Core.Utilities;

namespace HelloZip;

public partial class MainWindow : Window
{
    private enum ViewMode
    {
        FileSystem,
        Archive,
    }

    private enum ListDisplayMode
    {
        Details,
        LargeIcons,
        SmallIcons,
        List,
    }

    private sealed class FileItemViewModel
    {
        public required string Name { get; init; }
        public string FullPath { get; init; } = string.Empty;
        public string RelativePath { get; init; } = string.Empty;
        public bool IsDirectory { get; init; }
        public bool IsArchive { get; init; }
        public uint? ArchiveIndex { get; init; }
        public ulong? Size { get; init; }
        public string SizeText { get; init; } = string.Empty;
        public string TypeText { get; init; } = string.Empty;
        public string ModifiedText { get; init; } = string.Empty;
        public long ModifiedSortTicks { get; init; }
        public ImageSource? IconImage { get; init; }
        public ImageSource? LargeIconImage { get; init; }
        public Visibility ImageVisibility => IconImage is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GlyphVisibility => IconImage is null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LargeImageVisibility => LargeIconImage is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LargeGlyphVisibility => LargeIconImage is null ? Visibility.Visible : Visibility.Collapsed;
        public string IconGlyph { get; init; } = "\uE8A5";
        public Brush IconBrush { get; init; } = FileIconBrush;
    }

    private static readonly Brush FolderIconBrush = FrozenBrush(0xE3, 0xAD, 0x3C);
    private static readonly Brush ArchiveIconBrush = FrozenBrush(0x00, 0x67, 0xC0);
    private static readonly Brush FileIconBrush = FrozenBrush(0x6B, 0x72, 0x80);

    private static Brush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private readonly AppSession _session;
    private readonly AppOptions _options;
    private readonly IArchiveEngine? _engine;
    private readonly List<FileItemViewModel> _allItems = [];
    private List<FileItemViewModel> _viewItems = [];
    private readonly List<string> _history = [];
    private readonly Dictionary<string, MenuItem> _contextItems = new(StringComparer.OrdinalIgnoreCase);
    private ViewMode _mode = ViewMode.FileSystem;
    private string _currentDirectory = string.Empty;
    private IArchiveSession? _archive;
    private string _archivePath = string.Empty;
    private string _archivePassword = string.Empty;
    private string _archivePrefix = string.Empty;
    private IReadOnlyList<EntryInfo> _archiveEntries = [];
    private string _sortKey = "Name";
    private bool _sortAscending = true;
    private bool _showTypeColumn;
    private bool _showRealIcons = true;
    private double _savedNameWidth = 560;
    private double _savedSizeWidth = 136;
    private double _savedModifiedWidth = 180;
    private GridViewColumn? _columnDragColumn;
    private double _columnDragStartWidth;
    private FileItemViewModel? _renameTarget;
    // Context captured when inline rename starts. CommitInlineRename refuses to act when the
    // current view no longer matches (navigation/refresh also cancels the rename eagerly).
    private string _renameContextDirectory = string.Empty;
    private string _renameContextArchivePath = string.Empty;
    private string _renameContextArchivePrefix = string.Empty;
    private ListDisplayMode _displayMode = ListDisplayMode.Details;
    private GridView? _detailsView;
    private bool _startupHandled;
    // True once the original launch command has been scheduled: either headless startup in
    // EnableHeadlessMode or the first interactive MainWindow_Loaded. A later interactive Show of
    // a headless primary instance must initialize the UI but never replay that command (R2-04).
    private bool _startupCommandConsumed;
    private int _startupCommandScheduledCount;
    private bool _selfTestRunning;
    private bool _refreshingList;
    private bool _headlessMode;
    private bool _interactiveUiInitialized;
    private bool _windowClosed;
    private int _activeHeadlessCommands;
    private int _externalActionDepth;
    private bool? _appliedShowRealIcons;
    private uint? _appliedFileSizeUnit;
    private string? _appliedLocale;

    private Window? DialogOwner => IsVisible && _externalActionDepth == 0 ? this : null;

    internal void EnableHeadlessMode()
    {
        _headlessMode = true;
        // The original command is scheduled right here; a later Show/Loaded (for example a
        // secondary "[]" activation) must not schedule it again (R2-04).
        _startupCommandConsumed = true;
        Dispatcher.BeginInvoke(new Action(async () => await RunHeadlessCommandAsync(_options)), DispatcherPriority.Normal);
    }

    /// <summary>Test hook mirroring what <see cref="EnableHeadlessMode"/> does to the flag.</summary>
    internal void MarkStartupCommandConsumedForHeadless() => _startupCommandConsumed = true;

    internal bool StartupCommandConsumed => _startupCommandConsumed;
    internal bool StartupHandled => _startupHandled;
    internal int StartupCommandScheduledCount => _startupCommandScheduledCount;

    /// <summary>
    /// Returns true exactly once when the window should schedule the original launch command:
    /// only for an interactive first start with a command that was not already handled headlessly.
    /// </summary>
    internal bool TryConsumeStartupCommand()
    {
        if (_startupCommandConsumed || _options.Command == CliCommand.None)
            return false;
        _startupCommandConsumed = true;
        return true;
    }

    private void ScheduleStartupCommand()
    {
        _startupCommandScheduledCount++;
        Dispatcher.BeginInvoke(new Action(async () => await RunStartupCommandAsync()), DispatcherPriority.ApplicationIdle);
    }

    private void EnsureInteractiveUiInitialized()
    {
        if (_interactiveUiInitialized)
            return;
        _interactiveUiInitialized = true;
        _detailsView = FileList.View as GridView;
        // GridViewColumnHeader 的类处理器会把 Thumb.DragDelta/DragCompleted 标记为 Handled，
        // 普通 XAML 事件订阅收不到；必须注册 handledEventsToo 才能执行列宽最小值与持久化。
        FileList.AddHandler(
            Thumb.DragDeltaEvent,
            new DragDeltaEventHandler(ColumnThumb_DragDelta),
            handledEventsToo: true);
        FileList.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler(ColumnThumb_DragCompleted),
            handledEventsToo: true);
        FileList.AddHandler(
            Thumb.DragStartedEvent,
            new DragStartedEventHandler(ColumnThumb_DragStarted),
            handledEventsToo: true);
        AddressIconImage.Source = ShellIconService.GetFolderIcon();
        DpiResizeCursor.ApplyToWindow(this);
        AttachSystemBackHook();
        AttachColumnOrderPersistence();
        BuildContextMenu();
    }

    private void EnsureShownForInteractive()
    {
        _headlessMode = false;
        EnsureInteractiveUiInitialized();
        Application.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    public MainWindow(AppSession session, AppOptions options)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        _session = session;
        _options = options;
        _engine = session.GetEngine();
        if (!options.IsHeadlessCommand)
            EnsureInteractiveUiInitialized();
        _session.SettingsChanged += Session_SettingsChanged;
        Loaded += MainWindow_Loaded;
        Closed += (_, _) =>
        {
            _windowClosed = true;
            _session.SettingsChanged -= Session_SettingsChanged;
            _archive?.Dispose();
            _archive = null;
        };
        if (_engine is null)
        {
            Dispatcher.BeginInvoke(() =>
            {
                MessageDialog.Error(
                    this,
                    _session.EngineError ?? LocalizationService.T("Common.EngineLoadFailed", "无法加载 7z.dll 引擎。"),
                    LocalizationService.T("Common.EngineTitle", "HelloZip 引擎"));
            });
        }
    }

    internal void PreloadStartupDirectory()
    {
        if (_startupHandled || _options.SelfTest || _options.Command != CliCommand.None)
            return;
        _startupHandled = true;
        EnsureInteractiveUiInitialized();
        ApplySettingsToUi();
        var startDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(startDir) || !Directory.Exists(startDir))
            startDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        LoadFileSystem(startDir);
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupHandled)
        {
            FitColumnsToViewport();
            return;
        }
        _startupHandled = true;
        EnsureInteractiveUiInitialized();
        ApplySettingsToUi();
        if (_options.SelfTest)
        {
            var commandPath = _options.CommandPaths.FirstOrDefault();
            if (_options.Command == CliCommand.Open && !string.IsNullOrWhiteSpace(commandPath) &&
                File.Exists(commandPath) && ArchiveTypes.IsArchiveFileName(commandPath))
                OpenArchiveWithPrompt(Path.GetFullPath(commandPath), promptOnFailure: false);
            else
                LoadFileSystem(AppContext.BaseDirectory);
            return;
        }
        var startDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(startDir) || !Directory.Exists(startDir))
            startDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // When launched via file association (--open / bare archive or folder path), open the
        // target directly before the first paint so "Documents" never flashes before the archive.
        if (_options.Command == CliCommand.Open && _options.CommandPaths.Count > 0)
        {
            try
            {
                var target = Path.GetFullPath(_options.CommandPaths[0]);
                if (Directory.Exists(target))
                {
                    LoadFileSystem(target);
                    return;
                }
                if (File.Exists(target) && ArchiveTypes.IsArchiveFileName(target))
                {
                    Title = Path.GetFileName(target) + " - HelloZip";
                    if (OpenArchiveWithPrompt(target))
                        return;
                    var parent = Path.GetDirectoryName(target);
                    LoadFileSystem(!string.IsNullOrEmpty(parent) && Directory.Exists(parent) ? parent : startDir);
                    return;
                }
                if (File.Exists(target))
                {
                    LoadFileSystem(Path.GetDirectoryName(target) ?? startDir);
                    SelectFileByName(Path.GetFileName(target));
                    return;
                }
            }
            catch (Exception exception)
            {
                MessageDialog.Error(DialogOwner, exception.Message, "HelloZip");
            }
            LoadFileSystem(startDir);
            return;
        }

        LoadFileSystem(startDir);
        // Only an interactive first start schedules the original command, and only once. A headless
        // primary that is later shown by a secondary activation already consumed it in
        // EnableHeadlessMode, so the UI initializes and loads the directory but nothing replays (R2-04).
        if (TryConsumeStartupCommand())
            ScheduleStartupCommand();
    }

    private void Session_SettingsChanged(object? sender, EventArgs e)
    {
        if (!_interactiveUiInitialized)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplySettingsToUi();
                UpdateSelectionStatus();
            }));
            return;
        }
        ApplySettingsToUi();
        UpdateSelectionStatus();
    }

    private void ApplySettingsToUi()
    {
        var iconsChanged = _appliedShowRealIcons != _session.Settings.ShowRealFileIcons;
        var unitChanged = _appliedFileSizeUnit != _session.Settings.FileSizeUnit;
        var localeChanged = !string.Equals(_appliedLocale, _session.Localization.ActiveLocale, StringComparison.OrdinalIgnoreCase);
        _showRealIcons = _session.Settings.ShowRealFileIcons;
        _showTypeColumn = _session.Settings.ShowTypeColumn;
        _appliedShowRealIcons = _showRealIcons;
        _appliedFileSizeUnit = _session.Settings.FileSizeUnit;
        _appliedLocale = _session.Localization.ActiveLocale;
        _savedNameWidth = _session.Settings.ColumnNameWidth;
        _savedSizeWidth = _session.Settings.ColumnSizeWidth;
        _savedModifiedWidth = _session.Settings.ColumnModifiedWidth;
        ApplyColumnOrder();
        ApplyLocalizedLabels();
        ApplyMenuMask();
        FitColumnsToViewport();
        if ((iconsChanged || unitChanged || localeChanged) &&
            _engine is not null &&
            (_mode == ViewMode.Archive ? _archive is not null : Directory.Exists(_currentDirectory)))
        {
            if (_mode == ViewMode.Archive)
                RefreshArchiveView();
            else
                LoadFileSystem(_currentDirectory);
        }
    }

    private void BuildContextMenu()
    {
        var menu = new ContextMenu();
        var separatorAfter = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "newfolder", "testarchive", "hash",
        };
        foreach (var item in HelloZipDefaults.ContextMenuCatalog)
        {
            var menuItem = new MenuItem
            {
                Header = _session.Localization.IsEnglish ? item.DefaultLabelEn : item.DefaultLabelZhHans,
                Tag = item.Key,
            };
            menuItem.Click += ContextMenuItem_Click;
            _contextItems[item.Key] = menuItem;
            menu.Items.Add(menuItem);
            if (separatorAfter.Contains(item.Key))
                menu.Items.Add(new Separator());
        }
        AttachExternalToolMenuItems(menu);
        FileList.ContextMenu = menu;
    }

    private void ApplyMenuMask()
    {
        var mask = _session.Settings.ContextMenuMask;
        foreach (var item in HelloZipDefaults.ContextMenuCatalog)
        {
            if (_contextItems.TryGetValue(item.Key, out var menuItem))
                menuItem.Visibility = (mask & (uint)item.Flag) != 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void PushHistory(string displayPath)
    {
        _history.RemoveAll(item => string.Equals(item, displayPath, StringComparison.OrdinalIgnoreCase));
        _history.Insert(0, displayPath);
        if (_history.Count > 24)
            _history.RemoveRange(24, _history.Count - 24);
        SetAddressText(displayPath);
    }

    private void SetAddressText(string text)
    {
        AddressTextBox.Text = text;
        if (_mode == ViewMode.Archive && _archive is not null)
        {
            Title = Path.GetFileName(_archivePath) + (_archivePrefix.Length > 0 ? "/" + _archivePrefix.TrimEnd('/') : string.Empty) + " - HelloZip";
            AddressIconImage.Source = _showRealIcons
                ? ShellIconService.GetIconForPath(_archivePath, isDirectory: false, isRealPath: false)
                : null;
        }
        else
        {
            Title = string.IsNullOrEmpty(text) ? "HelloZip" : text;
            AddressIconImage.Source = ShellIconService.GetFolderIcon();
        }
    }

    private static string ArchiveAddressForPrefix(string archivePath, string prefix)
        => archivePath + (prefix.Length > 0 ? " :: /" + prefix.TrimEnd('/') : " :: /");

    private string ArchiveAddressDisplay()
        => ArchiveAddressForPrefix(_archivePath, _archivePrefix);

    private void RestoreAddressText()
    {
        if (_mode == ViewMode.Archive && _archive is not null)
            SetAddressText(ArchiveAddressDisplay());
        else
            SetAddressText(_currentDirectory);
    }

    /// <summary>
    /// Releases the live archive and clears every field that describes it, returning to a
    /// consistent file-system state. Used before navigation and before reopening after a
    /// destructive archive edit so a failed reopen can never leave Archive mode without an archive.
    /// </summary>
    private void ResetArchiveState()
    {
        _archive?.Dispose();
        _archive = null;
        _archivePath = string.Empty;
        _archivePassword = string.Empty;
        _archivePrefix = string.Empty;
        _archiveEntries = [];
        _mode = ViewMode.FileSystem;
    }

    private void LoadFileSystem(string path)
    {
        // Any navigation/refresh ends an in-progress inline rename. Without this the stale
        // target could be renamed inside the directory/archive that is opened next.
        CancelInlineRename();
        if (string.IsNullOrWhiteSpace(path))
            return;
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            MessageDialog.Error(this, LocalizationService.T("Msg.InvalidFolderPath", "文件夹路径无效。"), LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
            return;
        }
        if (!Directory.Exists(fullPath))
        {
            MessageDialog.Error(this, LocalizationService.F("Msg.FolderNotFound", "文件夹不存在：{0}", fullPath), LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
            return;
        }

        var items = new List<FileItemViewModel>();
        try
        {
            var directory = new DirectoryInfo(fullPath);
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                AttributesToSkip = 0,
                ReturnSpecialDirectories = false,
            };
            foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
            {
                if (entry is DirectoryInfo dir)
                {
                    items.Add(new FileItemViewModel
                    {
                        Name = dir.Name,
                        FullPath = dir.FullName,
                        IsDirectory = true,
                        TypeText = LocalizationService.T("Main.TypeFolder", "文件夹"),
                        ModifiedText = dir.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        ModifiedSortTicks = dir.LastWriteTime.Ticks,
                        IconImage = _showRealIcons ? ShellIconService.GetFolderIcon(large: false) : null,
                        LargeIconImage = _showRealIcons ? ShellIconService.GetFolderIcon(large: true) : null,
                        IconGlyph = "\uE8D5",
                        IconBrush = FolderIconBrush,
                    });
                }
                else if (entry is FileInfo file)
                {
                    var size = file.Length < 0 ? 0UL : (ulong)file.Length;
                    var isArchive = ArchiveTypes.IsArchiveFileName(file.Name);
                    var extension = file.Extension.TrimStart('.');
                    items.Add(new FileItemViewModel
                    {
                        Name = file.Name,
                        FullPath = file.FullName,
                        IsDirectory = false,
                        IsArchive = isArchive,
                        Size = size,
                        SizeText = FileSizeFormatter.Format(size, _session.Settings.FileSizeUnit),
                        TypeText = isArchive
                            ? (extension.Length > 0
                                ? LocalizationService.F("Main.TypeArchiveExt", "{0} 压缩包", extension.ToUpperInvariant())
                                : LocalizationService.T("Main.TypeArchive", "压缩包"))
                            : (extension.Length > 0
                                ? LocalizationService.F("Main.TypeFileExt", "{0} 文件", extension.ToUpperInvariant())
                                : LocalizationService.T("Main.TypeFile", "文件")),
                        ModifiedText = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        ModifiedSortTicks = file.LastWriteTime.Ticks,
                        IconImage = _showRealIcons ? ShellIconService.GetIconForPath(file.FullName, isDirectory: false, isRealPath: true, large: false) : null,
                        LargeIconImage = _showRealIcons ? ShellIconService.GetIconForPath(file.FullName, isDirectory: false, isRealPath: true, large: true) : null,
                        IconGlyph = isArchive ? "\uE7B8" : "\uE8A5",
                        IconBrush = isArchive ? ArchiveIconBrush : FileIconBrush,
                    });
                }
            }
        }
        catch (Exception exception)
        {
            MessageDialog.Error(this, LocalizationService.F("Msg.ReadFolderFailed", "无法读取文件夹：{0}", exception.Message), LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
            return;
        }

        RecordNavigationTarget(fullPath);
        ResetArchiveState();
        _currentDirectory = fullPath;
        _allItems.Clear();
        _allItems.AddRange(items);
        ModeBadgeText.Text = LocalizationService.T("Main.ModeFileBrowse", "文件浏览");
        ArchiveModeBadge.Visibility = Visibility.Collapsed;
        PushHistory(_currentDirectory);
        ApplySort();
        UpdateCommandAvailability();
    }

    private bool OpenArchiveWithPrompt(string path, string? initialPassword = null, bool promptOnFailure = true)
    {
        CancelInlineRename();
        if (_engine is null)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"), LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            return false;
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Msg.ArchivePathEmpty", "压缩包路径为空。"), LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            RestoreAddressText();
            return false;
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message), LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            RestoreAddressText();
            return false;
        }
        var password = initialPassword;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            // The opened session is disposed in finally unless ownership is transferred to _archive;
            // otherwise a failing GetEntries() on a damaged archive would leak worker handles (HZ-26).
            IArchiveSession? opened = null;
            try
            {
                opened = _engine.OpenArchive(fullPath, string.IsNullOrEmpty(password) ? null : () => password);
                var entries = opened.GetEntries();
                RecordNavigationTarget(fullPath + " :: /");
                var old = _archive;
                _archive = opened;
                opened = null;
                _archiveEntries = entries;
                _archivePath = fullPath;
                _archivePassword = password ?? string.Empty;
                _archivePrefix = string.Empty;
                _mode = ViewMode.Archive;
                old?.Dispose();
                ModeBadgeText.Text = LocalizationService.F("Main.ModeArchiveFmt", "压缩包 · {0}", _archive.FormatName);
                ArchiveModeBadge.Visibility = Visibility.Visible;
                RefreshArchiveView(pushHistory: true);
                return true;
            }
            catch (HelloZipException exception)
            {
                var passwordMentioned = exception.Message.Contains("password", StringComparison.OrdinalIgnoreCase);
                if (!promptOnFailure || attempt >= 2 || (!passwordMentioned && string.IsNullOrEmpty(password)))
                {
                    MessageDialog.Error(DialogOwner, exception.Message, LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
                    break;
                }
                var entered = TextInputDialog.Prompt(
                    DialogOwner,
                    passwordMentioned
                        ? LocalizationService.T("Common.EnterPasswordTitle", "输入密码")
                        : LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                    passwordMentioned
                        ? LocalizationService.F("Msg.ArchiveNeedsPassword", "压缩包“{0}”需要密码：", Path.GetFileName(fullPath))
                        : LocalizationService.F("Msg.ArchiveRetryPassword", "无法打开“{0}”。请重试密码：", Path.GetFileName(fullPath)),
                    isPassword: true);
                if (entered is null)
                    break;
                password = entered;
            }
            catch (Exception exception)
            {
                MessageDialog.Error(DialogOwner, LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message), LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
                break;
            }
            finally
            {
                opened?.Dispose();
            }
        }
        RestoreAddressText();
        return false;
    }

    private void RefreshArchiveView(bool pushHistory = false)
    {
        CancelInlineRename();
        if (_archive is null)
            return;
        var prefix = _archivePrefix;
        var items = new List<FileItemViewModel>();
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _archiveEntries)
        {
            var raw = entry.RelativePath.Replace('\\', '/').TrimStart('/');
            if (raw.Length == 0)
                continue;
            if (prefix.Length > 0)
            {
                if (!raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                raw = raw[prefix.Length..];
            }
            raw = raw.Trim('/');
            if (raw.Length == 0)
                continue;
            var slash = raw.IndexOf('/');
            var first = slash < 0 ? raw : raw[..slash];
            if (first.Length == 0)
                continue;
            var modified = FormatFileTime(entry.MTimeUtcFileTime);
            var modifiedText = FormatFileTimeText(entry.MTimeUtcFileTime);
            var direct = slash < 0;
            if (direct && !entry.IsDirectory)
            {
                if (!seenFiles.Add(first))
                    continue;
                var size = entry.Size;
                var extension = Path.GetExtension(first).TrimStart('.');
                items.Add(new FileItemViewModel
                {
                    Name = first,
                    RelativePath = entry.RelativePath,
                    IsDirectory = false,
                    IsArchive = ArchiveTypes.IsArchiveFileName(first),
                    ArchiveIndex = entry.Index,
                    Size = size,
                    SizeText = FileSizeFormatter.Format(size, _session.Settings.FileSizeUnit),
                    TypeText = extension.Length > 0
                        ? LocalizationService.F("Main.TypeEntryExt", "{0} 条目", extension.ToUpperInvariant())
                        : LocalizationService.T("Main.TypeFile", "文件"),
                    ModifiedText = modifiedText,
                    ModifiedSortTicks = modified.Ticks,
                    IconImage = _showRealIcons ? ShellIconService.GetIconForPath(first, isDirectory: false, isRealPath: false, large: false) : null,
                    LargeIconImage = _showRealIcons ? ShellIconService.GetIconForPath(first, isDirectory: false, isRealPath: false, large: true) : null,
                    IconGlyph = ArchiveTypes.IsArchiveFileName(first) ? "\uE7B8" : "\uE8A5",
                    IconBrush = ArchiveTypes.IsArchiveFileName(first) ? ArchiveIconBrush : FileIconBrush,
                });
            }
            else if (seenDirectories.Add(first))
            {
                items.Add(new FileItemViewModel
                {
                    Name = first,
                    RelativePath = prefix + first,
                    IsDirectory = true,
                    TypeText = LocalizationService.T("Main.TypeFolder", "文件夹"),
                    ModifiedText = modifiedText,
                    ModifiedSortTicks = modified.Ticks,
                    IconImage = _showRealIcons ? ShellIconService.GetFolderIcon(large: false) : null,
                    LargeIconImage = _showRealIcons ? ShellIconService.GetFolderIcon(large: true) : null,
                    IconGlyph = "\uE8D5",
                    IconBrush = FolderIconBrush,
                });
            }
        }
        _allItems.Clear();
        _allItems.AddRange(items);
        ModeBadgeText.Text = LocalizationService.F("Main.ModeArchiveFmt", "压缩包 · {0}", _archive.FormatName);
        ArchiveModeBadge.Visibility = Visibility.Visible;
        var display = ArchiveAddressDisplay();
        if (pushHistory)
            PushHistory(display);
        else
            SetAddressText(display);
        ApplySort();
        UpdateCommandAvailability();
    }

    private static DateTime FormatFileTime(long fileTime)
    {
        if (fileTime <= 0)
            return DateTime.MinValue;
        try
        {
            return DateTime.FromFileTimeUtc(fileTime).ToLocalTime();
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private static string FormatFileTimeText(long fileTime)
    {
        var value = FormatFileTime(fileTime);
        return value == DateTime.MinValue ? "—" : value.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private void FileListHost_SizeChanged(object sender, SizeChangedEventArgs e)
        => FitColumnsToViewport();

    /// <summary>
    /// Applies the saved column widths to the grid. Saved widths are preferences: the Name
    /// column is only shrunk for display when the preferred total does not fit the viewport.
    /// Persisted values are never overwritten here, so widening the window restores them.
    /// </summary>
    private void FitColumnsToViewport()
    {
        if (_displayMode != ListDisplayMode.Details || NameColumn is null)
            return;
        // Reserve only the trailing ··· header button (34px) plus a small scrollbar allowance if needed.
        var scrollbar = FindDescendant<ScrollViewer>(FileList)?.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 12.0 : 4.0;
        var available = FileList.ActualWidth - 34.0 - scrollbar;
        if (available <= 0)
            return;
        var nameMin = MinWidthForColumn(NameColumn);
        var sizeMin = MinWidthForColumn(SizeColumn);
        var modMin = MinWidthForColumn(ModifiedColumn);
        var typeMin = MinWidthForColumn(TypeColumn);
        var sizeW = Math.Clamp(_savedSizeWidth, sizeMin, 420.0);
        var modW = Math.Clamp(_savedModifiedWidth, modMin, 420.0);
        var typeW = _showTypeColumn ? Math.Clamp(132.0, typeMin, 320.0) : 0.0;
        if (_showTypeColumn)
        {
            if (!DetailsGridView.Columns.Contains(TypeColumn))
                ApplyColumnOrder();
        }
        else if (DetailsGridView.Columns.Contains(TypeColumn))
        {
            ApplyColumnOrder();
        }
        var nameW = Math.Max(nameMin, _savedNameWidth);
        var deficit = nameW + sizeW + typeW + modW - available;
        if (deficit > 0)
        {
            // Shrink the displayed Name width first (down to its minimum), then the other
            // columns down to theirs if the viewport is really too narrow. The saved widths
            // stay untouched; any remaining deficit is handled by the horizontal scrollbar.
            var take = Math.Min(deficit, Math.Max(0.0, nameW - nameMin));
            nameW -= take;
            deficit -= take;
            take = Math.Min(deficit, Math.Max(0.0, sizeW - sizeMin));
            sizeW -= take;
            deficit -= take;
            take = Math.Min(deficit, Math.Max(0.0, modW - modMin));
            modW -= take;
            deficit -= take;
            take = Math.Min(deficit, Math.Max(0.0, typeW - typeMin));
            typeW -= take;
        }
        NameColumn.Width = nameW;
        SizeColumn.Width = sizeW;
        ModifiedColumn.Width = modW;
        if (_showTypeColumn)
            TypeColumn.Width = typeW;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
            return null;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private void ColumnThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (e.OriginalSource is not Thumb thumb ||
            FindAncestor<GridViewColumnHeader>(thumb) is not { Column: { } col })
            return;
        var minW = MinWidthForColumn(col);
        if (double.IsNaN(col.Width) || col.Width < minW)
            col.Width = minW;
    }

    private void ColumnThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        _columnDragColumn = null;
        _columnDragStartWidth = 0;
        if (_displayMode != ListDisplayMode.Details)
            return;
        var column = e.OriginalSource is Thumb thumb ? FindAncestor<GridViewColumnHeader>(thumb)?.Column : null;
        if (column is null)
            return;
        // Record the displayed width before the gripper drag changes it. FitColumnsToViewport may
        // have temporarily shrunk the display below the saved preference; this start width is
        // what the completion handler compares against before persisting anything.
        _columnDragColumn = column;
        _columnDragStartWidth = double.IsNaN(column.Width) ? column.ActualWidth : column.Width;
    }

    private void ColumnThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        // Consume the drag-start record even when this completion is ignored.
        var dragStartColumn = _columnDragColumn;
        var dragStartWidth = _columnDragStartWidth;
        _columnDragColumn = null;
        _columnDragStartWidth = 0;
        if (_displayMode != ListDisplayMode.Details)
            return;
        // Persist only the column a real drag changed. Other columns may currently be showing a
        // viewport-shrunk display width that must not replace their saved value; a plain click on
        // the gripper (DragCompleted with no width change) must not save the shrunk display width.
        var column = e.OriginalSource is Thumb thumb ? FindAncestor<GridViewColumnHeader>(thumb)?.Column : null;
        if (column is null || !ReferenceEquals(column, dragStartColumn))
            return;
        var minW = MinWidthForColumn(column);
        if (double.IsNaN(column.Width) || column.Width < minW)
            column.Width = minW;
        // Below half a pixel there was no real drag (for example a click on the divider).
        if (Math.Abs(column.Width - dragStartWidth) < 0.5)
            return;
        if (column == NameColumn)
            _savedNameWidth = column.Width;
        else if (column == SizeColumn)
            _savedSizeWidth = column.Width;
        else if (column == ModifiedColumn)
            _savedModifiedWidth = column.Width;
        else if (column != TypeColumn)
            return;
        _session.Settings.ColumnNameWidth = (uint)Math.Clamp(Math.Round(_savedNameWidth), 120.0, 2400.0);
        _session.Settings.ColumnSizeWidth = (uint)Math.Clamp(Math.Round(_savedSizeWidth), 72.0, 800.0);
        _session.Settings.ColumnModifiedWidth = (uint)Math.Clamp(Math.Round(_savedModifiedWidth), 100.0, 800.0);
        SettingsStore.SaveColumnWidths(
            _session.Backend,
            _session.Settings.ColumnNameWidth,
            _session.Settings.ColumnSizeWidth,
            _session.Settings.ColumnModifiedWidth);
    }

    private void SetDisplayMode(ListDisplayMode mode)
    {
        _displayMode = mode;
        switch (mode)
        {
            case ListDisplayMode.LargeIcons:
                FileList.View = null;
                FileList.ItemsPanel = (ItemsPanelTemplate)FindResource("HorizontalWrapPanelTemplate");
                FileList.ItemTemplate = (DataTemplate)FindResource("LargeIconItemTemplate");
                FileList.ItemContainerStyle = (Style)FindResource("TileListItemStyle");
                ScrollViewer.SetHorizontalScrollBarVisibility(FileList, ScrollBarVisibility.Disabled);
                break;
            case ListDisplayMode.SmallIcons:
                FileList.View = null;
                FileList.ItemsPanel = (ItemsPanelTemplate)FindResource("HorizontalWrapPanelTemplate");
                FileList.ItemTemplate = (DataTemplate)FindResource("SmallIconItemTemplate");
                FileList.ItemContainerStyle = (Style)FindResource("TileListItemStyle");
                ScrollViewer.SetHorizontalScrollBarVisibility(FileList, ScrollBarVisibility.Disabled);
                break;
            case ListDisplayMode.List:
                FileList.View = null;
                FileList.ItemsPanel = (ItemsPanelTemplate)FindResource("VerticalWrapPanelTemplate");
                FileList.ItemTemplate = (DataTemplate)FindResource("SmallIconItemTemplate");
                FileList.ItemContainerStyle = (Style)FindResource("TileListItemStyle");
                ScrollViewer.SetHorizontalScrollBarVisibility(FileList, ScrollBarVisibility.Auto);
                break;
            default:
                FileList.ItemTemplate = null;
                FileList.View = _detailsView;
                FileList.ItemsPanel = (ItemsPanelTemplate)FindResource("DetailsPanelTemplate");
                FileList.ItemContainerStyle = (Style)FindResource("FileListViewItemStyle");
                ScrollViewer.SetHorizontalScrollBarVisibility(FileList, ScrollBarVisibility.Auto);
                FitColumnsToViewport();
                break;
        }
    }

    private void ColumnLayoutButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        MenuItem MakeModeItem(string title, ListDisplayMode mode)
        {
            var mi = new MenuItem { Header = title, IsCheckable = true, IsChecked = _displayMode == mode };
            mi.Click += (_, _) => SetDisplayMode(mode);
            return mi;
        }
        menu.Items.Add(MakeModeItem(LocalizationService.T("Main.ViewDetails", "详细信息"), ListDisplayMode.Details));
        menu.Items.Add(MakeModeItem(LocalizationService.T("Main.ViewLargeIcons", "大图标"), ListDisplayMode.LargeIcons));
        menu.Items.Add(MakeModeItem(LocalizationService.T("Main.ViewSmallIcons", "小图标"), ListDisplayMode.SmallIcons));
        menu.Items.Add(MakeModeItem(LocalizationService.T("Main.ViewList", "列表"), ListDisplayMode.List));
        menu.Items.Add(new Separator());
        var typeToggle = new MenuItem { Header = LocalizationService.T("Main.ShowTypeColumn", "显示“类型”列"), IsCheckable = true, IsChecked = _showTypeColumn };
        typeToggle.Click += (_, _) =>
        {
            _showTypeColumn = !_showTypeColumn;
            _session.Settings.ShowTypeColumn = _showTypeColumn;
            _session.PersistSettings(_session.Settings);
            FitColumnsToViewport();
        };
        menu.Items.Add(typeToggle);
        var realIconToggle = new MenuItem { Header = LocalizationService.T("Main.ShowRealIcons", "显示真实文件图标"), IsCheckable = true, IsChecked = _showRealIcons };
        realIconToggle.Click += (_, _) =>
        {
            _showRealIcons = !_showRealIcons;
            _session.Settings.ShowRealFileIcons = _showRealIcons;
            _session.PersistSettings(_session.Settings);
            ApplySettingsToUi();
        };
        menu.Items.Add(realIconToggle);
        menu.PlacementTarget = ColumnLayoutButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ApplySort()
    {
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var ordered = _allItems.OrderByDescending(item => item.IsDirectory);
        IOrderedEnumerable<FileItemViewModel> sorted = _sortKey switch
        {
            "Size" => _sortAscending
                ? ordered.ThenBy(item => item.Size ?? 0)
                : ordered.ThenByDescending(item => item.Size ?? 0),
            "Type" => _sortAscending
                ? ordered.ThenBy(item => item.TypeText, comparer)
                : ordered.ThenByDescending(item => item.TypeText, comparer),
            "Modified" => _sortAscending
                ? ordered.ThenBy(item => item.ModifiedSortTicks)
                : ordered.ThenByDescending(item => item.ModifiedSortTicks),
            _ => _sortAscending
                ? ordered.ThenBy(item => item.Name, comparer)
                : ordered.ThenByDescending(item => item.Name, comparer),
        };
        _viewItems = sorted.ThenBy(item => item.Name, comparer).ToList();
        _refreshingList = true;
        FileList.ItemsSource = null;
        FileList.ItemsSource = _viewItems;
        _refreshingList = false;
        UpdateSortHeaders();
        UpdateSelectionStatus();
        UpdateCommandAvailability();
    }

    private void UpdateSortHeaders()
    {
        var loc = _session.Localization;
        string Mark(string key) => _sortKey == key ? (_sortAscending ? " ▲" : " ▼") : string.Empty;
        NameColumn.Header = loc.Get("HelloZip/FileList.NameHeader", "名称") + Mark("Name");
        SizeColumn.Header = loc.Get("HelloZip/FileList.SizeHeader", "大小") + Mark("Size");
        TypeColumn.Header = loc.Get("HelloZip/FileList.TypeHeader", "类型") + Mark("Type");
        ModifiedColumn.Header = loc.Get("HelloZip/FileList.ModifiedHeader", "修改时间") + Mark("Modified");
    }

    private void ColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: not null } header)
            return;
        string? key = header.Column == NameColumn ? "Name"
            : header.Column == SizeColumn ? "Size"
            : header.Column == TypeColumn ? "Type"
            : header.Column == ModifiedColumn ? "Modified"
            : null;
        if (key is null)
            return;
        if (_sortKey == key)
            _sortAscending = !_sortAscending;
        else
        {
            _sortKey = key;
            _sortAscending = true;
        }
        ApplySort();
    }

    private List<FileItemViewModel> SelectedItems()
    {
        var result = new List<FileItemViewModel>();
        foreach (var item in FileList.SelectedItems)
        {
            if (item is FileItemViewModel model)
                result.Add(model);
        }
        return result;
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingList)
            return;
        UpdateSelectionStatus();
        UpdateCommandAvailability();
    }

    private void UpdateSelectionStatus()
    {
        if (SelectionCountText is null)
            return;
        EmptyStateText.Visibility = _viewItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var selected = SelectedItems();
        var unit = _session.Settings.FileSizeUnit;
        SelectionCountText.Text = _viewItems.Count == 0
            ? LocalizationService.T("Main.StatusEmpty", "空文件夹")
            : selected.Count > 0
                ? LocalizationService.F("Main.StatusSelected", "选定 {0} / {1} 个项目", selected.Count, _viewItems.Count)
                : LocalizationService.F("Main.StatusCount", "共 {0} 个项目", _viewItems.Count);
        // Only the sizes already known for concrete file items are aggregated.
        // Selecting any folder must not trigger recursive metadata enumeration
        // (neither on disk nor over archive entries); show an explicit dash instead.
        var totalPrefix = LocalizationService.T("Status.TotalPrefix", "总计：");
        var containsSelectedFolder = selected.Any(item => item.IsDirectory);
        if (containsSelectedFolder)
        {
            TotalSizeText.Text = totalPrefix + "—";
        }
        else
        {
            var total = selected.Count > 0
                ? selected.Aggregate(0UL, (sum, item) => sum + (item.Size ?? 0))
                : _viewItems.Aggregate(0UL, (sum, item) => sum + (!item.IsDirectory ? item.Size ?? 0 : 0));
            TotalSizeText.Text = SelectionSizeSummary.Format(containsSelectedFolder: false, total, unit, totalPrefix);
        }
        if (selected.Count == 1)
            ModifiedStatusText.Text = selected[0].ModifiedText;
        else if (_mode == ViewMode.FileSystem && Directory.Exists(_currentDirectory))
        {
            try
            {
                ModifiedStatusText.Text = Directory.GetLastWriteTime(_currentDirectory).ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch
            {
                ModifiedStatusText.Text = string.Empty;
            }
        }
        else
        {
            ModifiedStatusText.Text = string.Empty;
        }
        StatusSep1.Visibility = string.IsNullOrEmpty(TotalSizeText.Text) ? Visibility.Collapsed : Visibility.Visible;
        StatusSep2.Visibility = string.IsNullOrEmpty(ModifiedStatusText.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool CanMutateOpenArchive()
    {
        if (_mode != ViewMode.Archive || _archive is null)
            return false;
        // SFX containers (.exe / .sfx wrapping an embedded 7z) are reported as format "7z" by
        // the engine, but the engine's append/delete/rename rewrite would emit a plain 7z and
        // strip the SFX stub. Treat them as read-only so drag-append, delete and rename all
        // refuse through this single guard. Trim trailing dots/spaces so Win32-normalized SFX
        // names (for example "setup.exe.") are recognised as well.
        var extension = Path.GetExtension(_archivePath.TrimEnd('.', ' '));
        if (string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".sfx", StringComparison.OrdinalIgnoreCase))
            return false;
        var fmt = _archive.FormatName;
        return string.Equals(fmt, "7z", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fmt, "zip", StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateCommandAvailability()
    {
        if (AddButton is null)
            return;
        var selected = SelectedItems();
        var hasSelection = selected.Count > 0;
        var hasArchiveSelection = selected.Any(item => !item.IsDirectory && item.IsArchive);
        var canOperateOnArchive = _mode == ViewMode.Archive || hasArchiveSelection;
        AddButton.IsEnabled = _mode == ViewMode.FileSystem;
        ExtractButton.IsEnabled = canOperateOnArchive;
        TestButton.IsEnabled = canOperateOnArchive;
        DeleteButton.IsEnabled = (_mode == ViewMode.FileSystem && hasSelection) || (CanMutateOpenArchive() && hasSelection);
        OptionsButton.IsEnabled = true;
        UpdateMenuStates();
    }

    private void UpdateMenuStates()
    {
        var selected = SelectedItems();
        var hasSelection = selected.Count > 0;
        var fs = _mode == ViewMode.FileSystem;
        var canMutateArc = CanMutateOpenArchive();
        var hasArchiveSelection = selected.Any(item => !item.IsDirectory && item.IsArchive);
        foreach (var (key, item) in _contextItems)
        {
            item.IsEnabled = key switch
            {
                "open" => hasSelection,
                "rename" => (fs || canMutateArc) && selected.Count == 1,
                "delete" => (fs || canMutateArc) && hasSelection,
                "copy" or "cut" => fs && hasSelection,
                "paste" => fs,
                "newfolder" => fs,
                "addtoarchive" => fs && hasSelection,
                "extract" or "extracthere" or "testarchive" => _mode == ViewMode.Archive || hasArchiveSelection,
                "hash" => fs && selected.Any(i => !i.IsDirectory),
                "properties" => hasSelection || _mode == ViewMode.Archive,
                _ => false,
            };
        }
        UpdateExternalToolMenuStates(selected);
    }

    private void FileList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        ApplyMenuMask();
        UpdateMenuStates();
    }

    private void FileList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(FileList, e.OriginalSource as DependencyObject) as ListViewItem;
        if (item is null)
            return;
        if (!item.IsSelected)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
                FileList.SelectedItems.Clear();
            item.IsSelected = true;
        }
    }

    private void AddressTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateToAddress(AddressTextBox.Text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RestoreAddressText();
            e.Handled = true;
        }
    }

    private void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (_history.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = LocalizationService.T("Main.NoHistory", "暂无历史记录"), IsEnabled = false });
        }
        else
        {
            foreach (var item in _history)
            {
                var menuItem = new MenuItem { Header = item };
                menuItem.Click += (_, _) => NavigateToAddress(item);
                menu.Items.Add(menuItem);
            }
        }
        menu.PlacementTarget = HistoryButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void GoButton_Click(object sender, RoutedEventArgs e)
        => NavigateToAddress(AddressTextBox.Text);

    private void NavigateToAddress(string raw)
    {
        var text = (raw ?? string.Empty).Trim().Trim('"');
        if (text.Length == 0)
        {
            RestoreAddressText();
            return;
        }
        try
        {
            var separator = text.IndexOf(" :: ", StringComparison.Ordinal);
            if (separator < 0 && text.StartsWith("::", StringComparison.Ordinal) &&
                (text.Length == 2 || char.IsWhiteSpace(text[2]) || text[2] == '/' || text[2] == '\\'))
            {
                // Tolerate a trimmed " :: /" address whose archive path is empty; it must be
                // reported as an error instead of reaching Path.GetFullPath("").
                separator = 0;
            }
            if (separator >= 0)
            {
                var archivePath = separator == 0 ? string.Empty : text[..separator].Trim();
                var remainder = separator == 0 ? text[2..] : text[(separator + 4)..];
                if (archivePath.Length == 0)
                {
                    MessageDialog.Error(this, LocalizationService.T("Msg.ArchivePathRequired", "压缩包路径不能为空。"), LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
                    RestoreAddressText();
                    return;
                }
                var prefix = remainder.Trim().TrimStart('/', '\\').Replace('\\', '/');
                if (prefix.Length > 0 && !prefix.EndsWith('/'))
                    prefix += "/";
                if (_mode != ViewMode.Archive || !string.Equals(_archivePath, archivePath, StringComparison.OrdinalIgnoreCase))
                {
                    if (!OpenArchiveWithPrompt(archivePath))
                        return;
                }
                else if (!string.Equals(_archivePrefix, prefix, StringComparison.OrdinalIgnoreCase))
                {
                    RecordNavigationTarget(ArchiveAddressForPrefix(_archivePath, prefix));
                }
                CancelInlineRename();
                _archivePrefix = prefix;
                RefreshArchiveView(pushHistory: true);
                return;
            }
            if (Directory.Exists(text))
            {
                LoadFileSystem(text);
                return;
            }
            if (File.Exists(text))
            {
                var full = Path.GetFullPath(text);
                if (ArchiveTypes.IsArchiveFileName(full))
                {
                    OpenArchiveWithPrompt(full);
                    return;
                }
                var parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent))
                    LoadFileSystem(parent);
                return;
            }
            MessageDialog.Error(this, LocalizationService.F("Msg.PathNotFound", "路径不存在：{0}", text), LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
        }
        catch (Exception exception)
        {
            MessageDialog.Error(this, LocalizationService.F("Msg.OpenPathFailed", "无法打开路径：{0}", exception.Message), LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
        }
    }

    private void UpButton_Click(object sender, RoutedEventArgs e)
        => NavigateUp();

    private void NavigateUp()
    {
        if (_mode == ViewMode.Archive && _archive is not null)
        {
            if (_archivePrefix.Length > 0)
            {
                var trimmed = _archivePrefix.TrimEnd('/');
                var slash = trimmed.LastIndexOf('/');
                var parentPrefix = slash < 0 ? string.Empty : trimmed[..(slash + 1)];
                RecordNavigationTarget(ArchiveAddressForPrefix(_archivePath, parentPrefix));
                _archivePrefix = parentPrefix;
                RefreshArchiveView(pushHistory: true);
                return;
            }
            var archiveDirectory = Path.GetDirectoryName(_archivePath) ?? _currentDirectory;
            LoadFileSystem(archiveDirectory);
            return;
        }
        if (string.IsNullOrEmpty(_currentDirectory))
            return;
        var parent = Directory.GetParent(_currentDirectory);
        if (parent is not null)
            LoadFileSystem(parent.FullName);
    }

    private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(FileList, e.OriginalSource as DependencyObject) is not ListViewItem)
            return;
        if (FileList.SelectedItem is FileItemViewModel item)
            OpenItem(item);
    }

    private void OpenSelected()
    {
        if (FileList.SelectedItem is FileItemViewModel item)
            OpenItem(item);
    }

    private void OpenItem(FileItemViewModel item)
    {
        if (_mode == ViewMode.Archive)
        {
            if (item.IsDirectory)
            {
                var nextPrefix = _archivePrefix + item.Name + "/";
                RecordNavigationTarget(ArchiveAddressForPrefix(_archivePath, nextPrefix));
                _archivePrefix = nextPrefix;
                RefreshArchiveView(pushHistory: true);
            }
            else
            {
                OpenArchiveEntry(item);
            }
            return;
        }
        if (item.IsDirectory)
        {
            LoadFileSystem(item.FullPath);
            return;
        }
        if (item.IsArchive)
        {
            var shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (_session.Settings.ExtractOnOpen && !shiftHeld)
                _ = ExecuteSafeAsync(() => ExecuteSmartExtractAsync([item.FullPath], promptFolder: false), LocalizationService.T("Cmd.SmartExtractTitle", "智能解压"));
            else
                OpenArchiveWithPrompt(item.FullPath);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            MessageDialog.Error(this, LocalizationService.F("Msg.OpenFileFailed", "无法打开文件：{0}", exception.Message), LocalizationService.T("Msg.OpenFileTitle", "打开文件"));
        }
    }

    private void FileList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            RenameSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteSelected();
            e.Handled = true;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled)
            return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if ((ctrl && e.Key == Key.L) || (alt && e.SystemKey == Key.D))
        {
            AddressTextBox.Focus();
            AddressTextBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F5)
        {
            if (_mode == ViewMode.Archive && !string.IsNullOrEmpty(_archivePath))
                OpenArchiveWithPrompt(_archivePath, _archivePassword);
            else if (!string.IsNullOrEmpty(_currentDirectory))
                LoadFileSystem(_currentDirectory);
            e.Handled = true;
            return;
        }
        if (IsEditingText())
            return;
        if (e.Key == Key.Back && !AddressTextBox.IsKeyboardFocusWithin)
        {
            NavigateUp();
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.A)
        {
            FileList.SelectAll();
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.C)
        {
            SetClipboardFiles(cut: false);
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.X)
        {
            SetClipboardFiles(cut: true);
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.V)
        {
            PasteClipboard();
            e.Handled = true;
        }
    }

    private bool IsEditingText()
    {
        var focused = Keyboard.FocusedElement;
        return focused is TextBox or PasswordBox or ComboBox;
    }

    private static IReadOnlyList<string> GetDroppedFiles(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return [];
        // CF_HDROP is delivered by WPF as a UTF-16 string[]; keep the paths verbatim so
        // Unicode names are never round-tripped through a lossy ANSI/text encoding.
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] rawPaths)
            return [];
        var paths = new List<string>(rawPaths.Length);
        foreach (var path in rawPaths)
        {
            if (!string.IsNullOrWhiteSpace(path))
                paths.Add(path);
        }
        return paths;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        var paths = GetDroppedFiles(e);
        if (paths.Count == 0)
            return;
        if (_mode == ViewMode.Archive)
        {
            if (paths.Count == 1 && File.Exists(paths[0]) && ArchiveTypes.IsArchiveFileName(paths[0]))
            {
                OpenArchiveWithPrompt(paths[0]);
            }
            else if (CanMutateOpenArchive() && _engine is not null && _archive is not null)
            {
                if (MessageDialog.Confirm(
                        this,
                        LocalizationService.F("Msg.DragAppendConfirm", "是否将拖入的 {0} 个项目追加到当前压缩包？", paths.Count),
                        LocalizationService.T("Msg.DragAppendTitle", "追加到压缩包"),
                        LocalizationService.T("Common.Add", "添加")))
                {
                    var pwd = EnsureArchivePasswordForMutation();
                    if (pwd == string.Empty && (_archiveEntries.Any(entry => entry.IsEncrypted) || _archive.HeadersEncrypted))
                        return;
                    var fmt = _archive.FormatName.ToLowerInvariant();
                    var archivePath = _archivePath;
                    var headersEncrypted = _archive.HeadersEncrypted;
                    // ExecuteCreateAsync releases the browsing handle only for the rewrite
                    // and reopens it after success, failure or cancellation.
                    _ = ExecuteSafeAsync(
                        () => ExecuteCreateAsync(new CreateArchiveRequest(
                            paths, archivePath, fmt, "level=5", pwd, headersEncrypted, AppendExisting: true)),
                        LocalizationService.T("Msg.DragAppendTitle", "追加到压缩包"));
                }
            }
            else
            {
                MessageDialog.Info(this, LocalizationService.T("Msg.DragAppendUnsupported", "当前压缩包不支持直接追加（仅 7z/zip 支持；分卷、SFX 或只读归档不可修改），或可拖入另一个压缩包切换查看。"), "HelloZip");
            }
            return;
        }
        if (string.IsNullOrEmpty(_currentDirectory))
            return;
        var failed = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    var target = Path.Combine(_currentDirectory, Path.GetFileName(path.TrimEnd('\\', '/')));
                    if (PathSafety.IsSamePath(path, target))
                        continue;
                    if (PathSafety.IsSameOrDescendant(target, path))
                        throw new IOException(LocalizationService.T("Msg.DragCopyIntoSelf", "不能将文件夹复制到自身或自身的子目录中。"));
                    if (Directory.Exists(target) || File.Exists(target))
                        throw new IOException(LocalizationService.F("Msg.DragFolderExists", "目标文件夹已存在：{0}", target));
                    FileTreeCopier.CopyDirectory(path, target);
                }
                else if (File.Exists(path))
                {
                    var target = Path.Combine(_currentDirectory, Path.GetFileName(path));
                    if (PathSafety.IsSamePath(path, target))
                        continue;
                    if (File.Exists(target) && !ConfirmFileOverwrite(target))
                        continue;
                    File.Copy(path, target, overwrite: true);
                }
            }
            catch (Exception exception)
            {
                failed.Add(Path.GetFileName(path) + ": " + exception.Message);
            }
        }
        LoadFileSystem(_currentDirectory);
        if (failed.Count > 0)
            MessageDialog.Error(this, LocalizationService.F("Msg.DragFailed", "部分项目无法拖入：\n{0}", string.Join("\n", failed)), LocalizationService.T("Msg.DragDropTitle", "拖放"));
    }

}
