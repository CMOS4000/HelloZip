using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
using ViewMode = HelloZip.Services.ArchiveViewMode;

namespace HelloZip;

public partial class MainWindow : Window, IDisposable
{
    /// <summary>Cancels and disposes the pending view-request CTS (also called from Closed).</summary>
    public void Dispose()
    {
        CancelPendingViewRequests();
        GC.SuppressFinalize(this);
    }

    private enum ListDisplayMode
    {
        Details,
        LargeIcons,
        SmallIcons,
        List,
    }

    private sealed class FileItemViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public void NotifyThemeChanged()
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconBrush)));
        private ImageSource? _iconImage;
        private ImageSource? _largeIconImage;
        private bool _smallIconResolved;
        private bool _largeIconResolved;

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
        public string PackedSizeText { get; init; } = string.Empty;
        public string RatioText { get; init; } = string.Empty;
        public string CrcText { get; init; } = string.Empty;
        public string EncryptedText { get; init; } = string.Empty;
        public string AttributesText { get; init; } = string.Empty;
        public ulong PackedSizeSort { get; init; }
        public double RatioSort { get; init; }
        public uint CrcSort { get; init; }
        public bool IsEncryptedSort { get; init; }
        public uint AttributesSort { get; init; }
        public long ModifiedSortTicks { get; init; }
        // Icons are resolved lazily when the list realizes an item, so a directory with tens of
        // thousands of entries never blocks the UI thread fetching every shell icon up front.
        public Func<ImageSource?>? SmallIconProvider { get; init; }
        public Func<ImageSource?>? LargeIconProvider { get; init; }
        public ImageSource? IconImage
        {
            get
            {
                if (!_smallIconResolved)
                {
                    _smallIconResolved = true;
                    _iconImage = SmallIconProvider?.Invoke();
                }
                return _iconImage;
            }
        }
        public ImageSource? LargeIconImage
        {
            get
            {
                if (!_largeIconResolved)
                {
                    _largeIconResolved = true;
                    _largeIconImage = LargeIconProvider?.Invoke();
                }
                return _largeIconImage;
            }
        }
        public Visibility ImageVisibility => IconImage is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GlyphVisibility => IconImage is null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LargeImageVisibility => LargeIconImage is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LargeGlyphVisibility => LargeIconImage is null ? Visibility.Visible : Visibility.Collapsed;
        public string IconGlyph { get; init; } = "\uE8A5";
        public Brush IconBrush => IsDirectory ? FolderIconBrush : (IsArchive ? ArchiveIconBrush : FileIconBrush);
    }

    private static Brush PaletteBrush(string key)
        => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
    private static Brush FolderIconBrush => PaletteBrush("IconFolderBrush");
    private static Brush ArchiveIconBrush => PaletteBrush("IconArchiveBrush");
    private static Brush FileIconBrush => PaletteBrush("IconFileBrush");

    private readonly AppSession _session;
    private readonly AppOptions _options;
    private readonly IArchiveEngine? _engine;
    private readonly ArchiveSessionController _sessionController = new();
    private readonly NavigationService _navigation = new();
    private readonly FileOperationService _fileOperations = new();
    private FileSystemListService _fileSystemList = new();
    private int _viewRequestVersion;
    private CancellationTokenSource? _viewRequestCts;
    private string? _statusTextBeforeLoading;
    private readonly List<FileItemViewModel> _allItems = [];
    private List<FileItemViewModel> _viewItems = [];
    // Logical identity of the folder/archive prefix the last ApplySort rendered. Selection and
    // scroll are only restored when the next rebuild shows the same container (sort/refresh),
    // never when navigating to another directory or archive that happens to share item names.
    private string _lastAppliedViewKey = string.Empty;
    private readonly Dictionary<string, MenuItem> _contextItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MenuItem> _moreItems = new(StringComparer.OrdinalIgnoreCase);
    private MenuItem? _moreEncodingMenuItem;
    private MenuItem? _moreSplitMenuItem;
    private MenuItem? _moreCombineMenuItem;
    private MenuItem? _moreShortcutsMenuItem;
    private ContextMenu? _moreMenu;
    private string _currentDirectory = string.Empty;
    private string _sortKey = "Name";
    private bool _sortAscending = true;
    private bool _showTypeColumn;
    private bool _showPackedSizeColumn;
    private bool _showRatioColumn;
    private bool _showCrcColumn;
    private bool _showEncryptedColumn;
    private bool _showAttributesColumn;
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
    private readonly Queue<string[]> _pendingExternalArgs = new();
    private bool _startupSettled;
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
    private bool _showWhenIdleRequested;
    private int _externalActionDepth;
    private bool? _appliedShowRealIcons;
    private uint? _appliedFileSizeUnit;
    private bool? _appliedShowFullPathInTitle;
    private bool _hadPersistedRecentFiles;
    private string? _appliedLocale;
    private PortableStorageResolution? _portableFallback;
    private bool _portableFallbackDismissed;

    // A visible main window owns every dialog, including dialogs opened by an Explorer-
    // forwarded one-shot command. That keeps the main window disabled while the dialog is
    // modal, so the user cannot close it and tear down the engine mid-command.
    private Window? DialogOwner =>
        IsVisible && WindowState != WindowState.Minimized ? this : null;

    /// <summary>
    /// Background-mode hook for progress windows whose work runs in the isolated worker process,
    /// so the "background" toggle lowers the process that actually compresses/extracts. Engines
    /// without a separate process return null and the progress window falls back to this process.
    /// </summary>
    private Func<bool, bool>? EngineBackgroundPriority
        => _engine is IBackgroundPriorityControl control ? control.SetBackgroundPriority : null;

    /// <summary>
    /// Single entry for progress windows whose work runs inside the isolated worker process.
    /// Every engine-backed operation goes through this factory (never a bare ProgressWindow) so
    /// the background toggle always targets the worker; in-process copy/split work uses
    /// <see cref="CreateLocalProgressWindow"/>.
    /// </summary>
    private ProgressWindow CreateEngineProgressWindow(
        Window? owner, string title, string description, Func<ProgressWindowContext, Task> work,
        bool countItems = false, uint sizeUnit = 1)
        => new(owner, title, description, work, countItems, sizeUnit, EngineBackgroundPriority);

    /// <summary>Progress window for work executed in this process (paste/drag-in/split/combine).</summary>
    private static ProgressWindow CreateLocalProgressWindow(
        Window? owner, string title, string description, Func<ProgressWindowContext, Task> work,
        bool countItems = false, uint sizeUnit = 1)
        => new(owner, title, description, work, countItems, sizeUnit);

    /// <summary>Test seam: replaces the directory enumeration service without a WPF window.</summary>
    internal FileSystemListService FileSystemList
    {
        get => _fileSystemList;
        set => _fileSystemList = value;
    }

    /// <summary>Test seam: observes error dialogs instead of blocking on a modal message box.</summary>
    internal Action<string, string>? ErrorNoticeSink { get; set; }

    /// <summary>Test seam: observes informational notices instead of blocking on a modal message box.</summary>
    internal Action<string, string>? InfoNoticeSink { get; set; }

    /// <summary>
    /// Test seam: behaves as if the window were interactively shown without creating a visible
    /// window (no Loaded side effects, no ShutdownMode changes).
    /// </summary>
    internal bool TestUiMode { get; set; }

    /// <summary>Test seam: intercepts completion dialogs; returns true to simulate a deletion.</summary>
    internal Func<OperationCompleteOptions, bool>? CompletionDialogOverride { get; set; }

    /// <summary>Test seam: replaces recycle-bin deletion of original archives in completion flows.</summary>
    internal Func<IReadOnlyList<string>, OperationDeleteResult>? ArchiveRecycleOverride { get; set; }

    private bool IsUiActive => IsVisible || TestUiMode;

    internal bool HeadlessModeActive => _headlessMode;
    internal int ActiveHeadlessCommands => _activeHeadlessCommands;
    internal bool ShowWhenIdleRequested => _showWhenIdleRequested;

    private bool ShowCompletionDialog(OperationCompleteOptions options)
    {
        if (CompletionDialogOverride is { } sink)
            return sink(options);
        var dialog = new OperationCompleteDialog(DialogOwner, options);
        dialog.ShowDialog();
        return dialog.DeletedAny;
    }

    /// <summary>Test hook: exposes the "More" menu action keys for contract tests.</summary>
    internal IReadOnlyList<string> MoreMenuKeys()
    {
        var keys = new List<string>();
        if (_moreMenu is null)
            return keys;
        foreach (var entry in _moreMenu.Items)
        {
            if (entry is MenuItem { Tag: string tag })
                keys.Add(tag);
        }
        return keys;
    }

    /// <summary>Test hook: looks up a "More" menu item by its action key.</summary>
    internal MenuItem? MoreMenuItem(string key)
    {
        if (_moreItems.TryGetValue(key, out var item))
            return item;
        return key switch
        {
            "split" => _moreSplitMenuItem,
            "combine" => _moreCombineMenuItem,
            "shortcuts" => _moreShortcutsMenuItem,
            _ => null,
        };
    }

    /// <summary>Test hook: exposes one right-click menu action for availability contract tests.</summary>
    internal MenuItem? ContextMenuItemForKey(string key)
        => _contextItems.TryGetValue(key, out var item) ? item : null;

    /// <summary>Test seam: supplies password retry input without opening a modal prompt.</summary>
    internal Func<string, string, string?>? PasswordPromptOverride { get; set; }

    internal void EnableHeadlessMode()
    {
        _headlessMode = true;
        // The original command is scheduled right here; a later Show/Loaded (for example a
        // secondary "[]" activation) must not schedule it again (R2-04).
        _startupCommandConsumed = true;
        Dispatcher.BeginInvoke(new Action(async () => await RunHeadlessCommandAsync(_options)), DispatcherPriority.Normal);
        SettleStartupAndDrainExternalArgs();
    }

    /// <summary>
    /// Marks startup initialization as settled and releases forwarded requests that arrived
    /// before the first view was ready. Draining runs at ApplicationIdle so an interactive
    /// startup command scheduled by the first Loaded keeps its chronological priority.
    /// </summary>
    internal void SettleStartupAndDrainExternalArgs()
    {
        if (_startupSettled)
            return;
        _startupSettled = true;
        while (_pendingExternalArgs.Count > 0)
        {
            var args = _pendingExternalArgs.Dequeue();
            Dispatcher.BeginInvoke(new Action(() => ProcessExternalArgs(args)), DispatcherPriority.ApplicationIdle);
        }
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
        ApplyUnwritableTempColumnHeaderFallback();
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

    private void ApplyUnwritableTempColumnHeaderFallback()
    {
        if (DetailsGridView is null)
            return;
        // WPF's GridViewColumnHeader forces PART_HeaderGripper.Cursor through the built-in
        // split cursor, whose Cursor.LoadFromStream creates a temp file and throws when
        // %TEMP% is unwritable (read-only portable fallback). Use gripper-less header
        // templates for every column and disable header dragging in that degraded state.
        if (PortableStorageResolver.ProbeWritableDirectory(Path.GetTempPath()).Succeeded)
            return;
        var headerStyle = (Style)FindResource("NoResizeGridViewColumnHeaderStyle");
        var rightAlignedStyle = (Style)FindResource("RightAlignedNoResizeGridViewColumnHeaderStyle");
        DetailsGridView.ColumnHeaderContainerStyle = headerStyle;
        DetailsGridView.AllowsColumnReorder = false;
        foreach (var column in DetailsGridView.Columns)
        {
            column.HeaderContainerStyle = ReferenceEquals(column, SizeColumn)
                ? rightAlignedStyle
                : headerStyle;
        }
    }

    private void EnsureShownForInteractive()
    {
        // Showing the window runs Loaded -> LoadFileSystem -> ResetArchiveState, which must
        // not dispose the browsing archive while a headless command is still using it.
        // Defer the interactive switch until the headless command has finished.
        if (_activeHeadlessCommands > 0)
        {
            _showWhenIdleRequested = true;
            return;
        }
        ShowForInteractiveCore();
    }

    private void ShowForInteractiveCore()
    {
        _headlessMode = false;
        EnsureInteractiveUiInitialized();
        if (TestUiMode)
            return;
        Application.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    public MainWindow(AppSession session, AppOptions options)
        : this(session, options, engineOverride: null)
    {
    }

    internal MainWindow(AppSession session, AppOptions options, IArchiveEngine? engineOverride)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // Allow MainWindow to shrink below its declared MinWidth/MinHeight on small/high-DPI work
        // areas (e.g. 1366x768 at 150%) without capping MaxWidth/MaxHeight or clamping position
        // during drags, so Windows Snap, edge alignment and multi-monitor dragging work natively.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true, enforceMaxLimits: false);
        _session = session;
        _options = options;
        RestorePersistedWindowPlacement();
        // --hash reads files directly in-process; skip session.GetEngine()'s worker warm-up so
        // the hash command does not start HelloZip.Worker.exe and load both 7z DLLs needlessly.
        _engine = engineOverride ?? (options.Command == CliCommand.Hash
            ? ArchiveEngineFactory.CreateDefaultLazy()
            : session.GetEngine());
        MessageDialog.DiagnosticsProvider = async ct =>
            await DiagnosticsService.BuildReportAsync(_session, ct).ConfigureAwait(false);
        if (!options.IsHeadlessCommand)
            EnsureInteractiveUiInitialized();
        _session.SettingsChanged += Session_SettingsChanged;
        _session.HistoryCleared += Session_HistoryCleared;
        ThemeService.ThemeChanged += OnThemeChanged;
        // Initial keyboard focus belongs to the file list (not the first toolbar button), so
        // keyboard and screen-reader users land on the content and F2/Delete/Enter work directly.
        FocusManager.SetFocusedElement(this, FileList);
        Loaded += MainWindow_Loaded;
        Loaded += (_, _) =>
        {
            if (!IsKeyboardFocusWithin)
                FileList.Focus();
        };
        Closed += (_, _) =>
        {
            _windowClosed = true;
            Dispose();
            // Wake any queued forwarded/startup command so a closing window (especially a
            // headless instance waiting in the queue) cannot hang forever.
            _operationGate.Close();
            _session.SettingsChanged -= Session_SettingsChanged;
            _session.HistoryCleared -= Session_HistoryCleared;
            ThemeService.ThemeChanged -= OnThemeChanged;
            _sessionController.Reset();
        };
        if (_engine is null)
        {
            Dispatcher.BeginInvoke(() =>
            {
                MessageDialog.Error(
                    DialogOwner,
                    _session.EngineError ?? LocalizationService.T("Common.EngineLoadFailed", "无法加载 7z.dll 引擎。"),
                    LocalizationService.T("Common.EngineTitle", "HelloZip 引擎"));
            });
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Forwarded Explorer commands run asynchronously on this window (even when the main
        // window was already visible). Do not let closing dispose the session/engine while such
        // a command is queued or executing. Modal dialogs are also owned by this window now,
        // so this is a backstop for the short interval before a dialog appears.
        if (!e.Cancel && IsVisible && (_activeHeadlessCommands > 0 || _externalActionDepth > 0))
        {
            e.Cancel = true;
            return;
        }
        if (!e.Cancel)
            SavePersistedWindowPlacement();
        base.OnClosing(e);
    }

    private void RestorePersistedWindowPlacement()
    {
        var settings = _session.Settings;
        if (!WindowPlacementHelper.HasSavedPlacement(
                settings.MainWindowLeft, settings.MainWindowTop,
                settings.MainWindowWidth, settings.MainWindowHeight))
        {
            // No saved placement: shrink only the initial launch size when the primary work area
            // is smaller than the default 900x570 (e.g. 1366x768 at 150%), keeping MaxWidth/
            // MaxHeight uncapped so Windows Snap and edge alignment work normally afterward.
            var workAreas = WindowAppearanceHelper.GetWorkAreasInDips();
            if (workAreas.Count > 0)
            {
                var fit = WindowPlacementHelper.Resolve(
                    0, 0, 0, 0, false, workAreas, Width, Height, MinWidth, MinHeight);
                if (fit.Width < Width || fit.Height < Height)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = fit.Left;
                    Top = fit.Top;
                    Width = fit.Width;
                    Height = fit.Height;
                }
            }
            return;
        }
        var bounds = WindowPlacementHelper.Resolve(
            settings.MainWindowLeft,
            settings.MainWindowTop,
            settings.MainWindowWidth,
            settings.MainWindowHeight,
            settings.MainWindowIsMaximized,
            WindowAppearanceHelper.GetWorkAreasInDips(),
            Width,
            Height,
            MinWidth,
            MinHeight);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        if (bounds.IsMaximized)
            WindowState = WindowState.Maximized;
    }

    private void SavePersistedWindowPlacement()
    {
        // Hidden/headless/test windows and minimized windows have no meaningful restore bounds;
        // keep the previous placement instead of overwriting it with transient coordinates.
        if (!WindowPlacementHelper.ShouldPersistPlacement(TestUiMode, IsVisible, WindowState))
            return;
        Rect bounds;
        if (WindowState == WindowState.Maximized)
        {
            bounds = RestoreBounds;
            if (bounds.IsEmpty || !WindowPlacementHelper.HasSavedPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height))
                return;
        }
        else
        {
            bounds = new Rect(Left, Top, Width, Height);
            if (!WindowPlacementHelper.HasSavedPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height))
                return;
        }
        var maximized = WindowState == WindowState.Maximized;
        var current = _session.Settings;
        if (current.MainWindowLeft == bounds.Left &&
            current.MainWindowTop == bounds.Top &&
            current.MainWindowWidth == bounds.Width &&
            current.MainWindowHeight == bounds.Height &&
            current.MainWindowIsMaximized == maximized)
            return;
        var updated = current.Clone();
        updated.MainWindowLeft = bounds.Left;
        updated.MainWindowTop = bounds.Top;
        updated.MainWindowWidth = bounds.Width;
        updated.MainWindowHeight = bounds.Height;
        updated.MainWindowIsMaximized = maximized;
        _ = _session.PersistSettings(updated);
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
        _ = LoadFileSystemAsync(startDir);
        SettleStartupAndDrainExternalArgs();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupHandled)
        {
            FitColumnsToViewport();
            return;
        }
        _startupHandled = true;
        EnsureInteractiveUiInitialized();
        ApplySettingsToUi();
        try
        {
            await InitializeStartupViewAsync();
        }
        finally
        {
            SettleStartupAndDrainExternalArgs();
        }
    }

    internal async Task InitializeStartupViewAsync()
    {
        if (_options.SelfTest)
        {
            var commandPath = _options.CommandPaths.Count > 0 ? _options.CommandPaths[0] : null;
            if (_options.Command == CliCommand.Open && !string.IsNullOrWhiteSpace(commandPath) &&
                File.Exists(commandPath) && ArchiveTypes.IsArchiveFileName(commandPath))
                await OpenArchiveWithPromptAsync(Path.GetFullPath(commandPath), promptOnFailure: false);
            else
                await LoadFileSystemAsync(AppContext.BaseDirectory);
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
                    await LoadFileSystemAsync(target);
                    return;
                }
                if (File.Exists(target) && ArchiveTypes.IsArchiveFileName(target))
                {
                    var shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                    if (_session.Settings.ExtractOnOpen && !shiftHeld)
                    {
                        var parent = Path.GetDirectoryName(target);
                        await LoadFileSystemAsync(!string.IsNullOrEmpty(parent) && Directory.Exists(parent) ? parent : startDir);
                        // Route through the operation gate like every other extraction entry point;
                        // a raw BeginInvoke let a secondary activation re-enter concurrently.
                        _ = Dispatcher.BeginInvoke(
                            new Action(() => _ = ExecuteWhenIdleAsync(() => ExecuteSmartExtractAsync([target], promptFolder: false))),
                            DispatcherPriority.ApplicationIdle);
                        return;
                    }
                    if (await OpenArchiveWithPromptAsync(target, allowAutoEnterSingleRoot: true))
                    {
                        UpdateWindowTitle();
                        return;
                    }
                    var parentDir = Path.GetDirectoryName(target);
                    await LoadFileSystemAsync(!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir) ? parentDir : startDir);
                    return;
                }
                if (File.Exists(target))
                {
                    await LoadFileSystemAsync(Path.GetDirectoryName(target) ?? startDir);
                    SelectFileByName(Path.GetFileName(target));
                    return;
                }
            }
            catch (Exception exception)
            {
                MessageDialog.Error(DialogOwner, exception.Message, "HelloZip");
            }
            await LoadFileSystemAsync(startDir);
            return;
        }

        // A forwarded request may already have opened an archive or folder (a headless primary
        // shown by a secondary activation, or a forwarded --open racing the first Loaded). Never
        // reset that view back to the default folder.
        if (_sessionController.Archive is not null || _sessionController.Mode == ViewMode.Archive ||
            _allItems.Count > 0 || !string.IsNullOrEmpty(_currentDirectory))
            return;
        await LoadFileSystemAsync(startDir);
        // Only an interactive first start schedules the original command, and only once. A headless
        // primary that is later shown by a secondary activation already consumed it in
        // EnableHeadlessMode, so the UI initializes and loads the directory but nothing replays (R2-04).
        if (TryConsumeStartupCommand())
            ScheduleStartupCommand();
    }

    private void Session_HistoryCleared(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => Session_HistoryCleared(sender, e)));
            return;
        }
        _navigation.ClearHistory();
        _hadPersistedRecentFiles = false;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnThemeChanged(sender, e)));
            return;
        }
        foreach (var item in _allItems)
            item.NotifyThemeChanged();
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
        var titleFormatChanged = _appliedShowFullPathInTitle != _session.Settings.ShowFullPathInTitle;
        var localeChanged = !string.Equals(_appliedLocale, _session.Localization.ActiveLocale, StringComparison.OrdinalIgnoreCase);
        _showRealIcons = _session.Settings.ShowRealFileIcons;
        _showTypeColumn = _session.Settings.ShowTypeColumn;
        _showPackedSizeColumn = _session.Settings.ShowPackedSizeColumn;
        _showRatioColumn = _session.Settings.ShowRatioColumn;
        _showCrcColumn = _session.Settings.ShowCrcColumn;
        _showEncryptedColumn = _session.Settings.ShowEncryptedColumn;
        _showAttributesColumn = _session.Settings.ShowAttributesColumn;
        _appliedShowRealIcons = _showRealIcons;
        _appliedShowFullPathInTitle = _session.Settings.ShowFullPathInTitle;
        _appliedFileSizeUnit = _session.Settings.FileSizeUnit;
        _appliedLocale = _session.Localization.ActiveLocale;
        _savedNameWidth = _session.Settings.ColumnNameWidth;
        _savedSizeWidth = _session.Settings.ColumnSizeWidth;
        _savedModifiedWidth = _session.Settings.ColumnModifiedWidth;
        ApplyColumnOrder();
        ApplyLocalizedLabels();
        ApplyMenuMask();
        FitColumnsToViewport();
        UpdateCommandAvailability();
        if (titleFormatChanged)
            UpdateWindowTitle();
        var hasRecent = !string.IsNullOrEmpty(_session.Settings.RecentFiles);
        if (_hadPersistedRecentFiles && !hasRecent)
            _navigation.ClearHistory();
        _hadPersistedRecentFiles = hasRecent;
        if ((iconsChanged || unitChanged || localeChanged) &&
            _engine is not null &&
            (_sessionController.Mode == ViewMode.Archive ? _sessionController.Archive is not null : Directory.Exists(_currentDirectory)))
        {
            if (_sessionController.Mode == ViewMode.Archive)
                _ = RefreshArchiveViewAsync();
            else
                _ = LoadFileSystemAsync(_currentDirectory);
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
        BuildMoreMenu();
    }

    /// <summary>
    /// Toolbar "More" menu: collects actions that otherwise live only in the right-click
    /// menu or shortcuts. It is intentionally independent of <c>ContextMenuMask</c> (the
    /// right-click visibility toggles in Settings) so hiding context-menu entries never
    /// removes the discoverable toolbar entry points.
    /// </summary>
    private void BuildMoreMenu()
    {
        var menu = new ContextMenu();
        MenuItem AddAction(string key, string locKey, string fallback, RoutedEventHandler handler, string? gesture = null)
        {
            var item = new MenuItem
            {
                Header = LocalizationService.T(locKey, fallback),
                Tag = key,
                InputGestureText = gesture ?? string.Empty,
            };
            item.Click += handler;
            _moreItems[key] = item;
            menu.Items.Add(item);
            return item;
        }
        AddAction("rename", "Main.MoreRename", "重命名", ContextMenuItem_Click, "F2");
        AddAction("newfolder", "Main.MoreNewFolder", "新建文件夹", ContextMenuItem_Click);
        menu.Items.Add(new Separator());
        AddAction("copy", "Main.MoreCopy", "复制", ContextMenuItem_Click, "Ctrl+C");
        AddAction("cut", "Main.MoreCut", "剪切", ContextMenuItem_Click, "Ctrl+X");
        AddAction("paste", "Main.MorePaste", "粘贴", ContextMenuItem_Click, "Ctrl+V");
        menu.Items.Add(new Separator());
        AddAction("hash", "Main.MoreHash", "哈希校验...", ContextMenuItem_Click);
        AddAction("properties", "Main.MoreProperties", "属性", ContextMenuItem_Click);
        _moreEncodingMenuItem = new MenuItem
        {
            Header = LocalizationService.T("Main.MoreEncoding", "使用指定编码重新打开"),
            Tag = "encoding",
        };
        foreach (var option in ZipEncodingUi.CreateOptions())
        {
            var choice = new MenuItem { Header = option.Label, Tag = option.CodePage };
            choice.Click += EncodingMenuItem_Click;
            _moreEncodingMenuItem.Items.Add(choice);
        }
        _moreItems["encoding"] = _moreEncodingMenuItem;
        menu.Items.Add(_moreEncodingMenuItem);
        _moreSplitMenuItem = new MenuItem { Header = LocalizationService.T("Main.MoreSplit", "分卷文件..."), Tag = "split" };
        _moreSplitMenuItem.Click += MoreSplit_Click;
        menu.Items.Add(_moreSplitMenuItem);
        _moreCombineMenuItem = new MenuItem { Header = LocalizationService.T("Main.MoreCombine", "合并分卷..."), Tag = "combine" };
        _moreCombineMenuItem.Click += MoreCombine_Click;
        menu.Items.Add(_moreCombineMenuItem);
        menu.Items.Add(new Separator());
        _moreShortcutsMenuItem = AddAction("shortcuts", "Main.MoreShortcuts", "快捷键帮助", MoreShortcuts_Click, "F1");
        // Always enabled; keep it out of the catalog-driven enable loop.
        _moreItems.Remove("shortcuts");
        _moreMenu = menu;
        MoreButton.ContextMenu = menu;
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (MoreButton.ContextMenu is not { } menu)
            return;
        UpdateMenuStates();
        menu.PlacementTarget = MoreButton;
        menu.Placement = PlacementMode.Bottom;
        menu.VerticalOffset = -7;
        menu.IsOpen = true;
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
        _navigation.PushHistory(displayPath);
        SetAddressText(displayPath);
    }

    internal static string FormatWindowTitle(
        bool showFullPath,
        bool isArchiveMode,
        string archivePath,
        string archivePrefix,
        string directoryPath)
    {
        if (isArchiveMode)
        {
            var baseName = showFullPath ? archivePath : Path.GetFileName(archivePath);
            var suffix = archivePrefix.Length > 0 ? "/" + archivePrefix.TrimEnd('/') : string.Empty;
            return baseName + suffix + " - HelloZip";
        }
        return string.IsNullOrEmpty(directoryPath) ? "HelloZip" : directoryPath;
    }

    private void UpdateWindowTitle()
    {
        var isArchive = _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null;
        Title = FormatWindowTitle(
            _session.Settings.ShowFullPathInTitle,
            isArchive,
            _sessionController.ArchivePath,
            _sessionController.ArchivePrefix,
            isArchive ? string.Empty : _currentDirectory);
    }

    private void SetAddressText(string text)
    {
        AddressTextBox.Text = text;
        if (_sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null)
        {
            Title = FormatWindowTitle(
                _session.Settings.ShowFullPathInTitle,
                isArchiveMode: true,
                _sessionController.ArchivePath,
                _sessionController.ArchivePrefix,
                string.Empty);
            AddressIconImage.Source = _showRealIcons
                ? ShellIconService.GetIconForPath(_sessionController.ArchivePath, isDirectory: false, isRealPath: false)
                : null;
        }
        else
        {
            Title = FormatWindowTitle(
                _session.Settings.ShowFullPathInTitle,
                isArchiveMode: false,
                string.Empty,
                string.Empty,
                text);
            AddressIconImage.Source = ShellIconService.GetFolderIcon();
        }
    }

    private static string ArchiveAddressForPrefix(string archivePath, string prefix)
        => NavigationService.ArchiveAddressForPrefix(archivePath, prefix);

    private string ArchiveAddressDisplay()
        => NavigationService.ArchiveAddressForPrefix(_sessionController.ArchivePath, _sessionController.ArchivePrefix);

    private void RestoreAddressText()
    {
        if (_sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null)
            SetAddressText(ArchiveAddressDisplay());
        else
            SetAddressText(_currentDirectory);
    }

    private sealed record ArchiveListFormatting(
        uint FileSizeUnit,
        string FolderTypeText,
        string EntryTypeExtFormat,
        string FileTypeText,
        string EncryptedYesText);

    private (int Version, CancellationToken Token) BeginViewRequest()
    {
        var version = ++_viewRequestVersion;
        var previous = _viewRequestCts;
        _viewRequestCts = new CancellationTokenSource();
        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        return (version, _viewRequestCts.Token);
    }

    /// <summary>Cancels any pending directory/archive load or refresh and invalidates its result.</summary>
    internal void CancelPendingViewRequests()
    {
        _viewRequestVersion++;
        var previous = _viewRequestCts;
        _viewRequestCts = null;
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            // In-flight operations only observe CancellationToken.IsCancellationRequested after
            // cancellation; disposing here prevents leaking a CTS on every navigation (Q4/CA2213).
            previous.Dispose();
        }
        HideLoadingIndicator();
    }

    private bool IsCurrentViewRequest(int version) => version == _viewRequestVersion;

    private void ShowLoadingIndicator()
    {
        if (SelectionCountText is null)
            return;
        _statusTextBeforeLoading ??= SelectionCountText.Text;
        SelectionCountText.Text = LocalizationService.T("Main.Loading", "正在加载…");
    }

    private void HideLoadingIndicator()
    {
        if (SelectionCountText is null || _statusTextBeforeLoading is null)
            return;
        SelectionCountText.Text = _statusTextBeforeLoading;
        _statusTextBeforeLoading = null;
    }

    private T InvokeOnUi<T>(Func<T> action)
        => Dispatcher.CheckAccess() ? action() : Dispatcher.Invoke(action);

    private void InvokeOnUi(Action action)
    {
        if (Dispatcher.CheckAccess())
            action();
        else
            Dispatcher.Invoke(action);
    }

    private void ShowErrorNotice(string message, string title)
    {
        DiagnosticsService.RecordError(message);
        if (ErrorNoticeSink is { } sink)
        {
            sink(message, title);
            return;
        }
        MessageDialog.Error(DialogOwner, message, title);
    }

    private void ShowSettingsSaveFailed()
        => MessageDialog.Error(
            DialogOwner,
            LocalizationService.T("Settings.SaveFailed", "保存设置失败：配置存储不可写。"),
            LocalizationService.T("Settings.Title", "设置"));

    private FileSystemListOptions CaptureFileSystemListOptions()
        => new(
            _session.Settings.FileSizeUnit,
            LocalizationService.T("Main.TypeFolder", "文件夹"),
            LocalizationService.T("Main.TypeArchive", "压缩包"),
            LocalizationService.T("Main.TypeArchiveExt", "{0} 压缩包"),
            LocalizationService.T("Main.TypeFile", "文件"),
            LocalizationService.T("Main.TypeFileExt", "{0} 文件"));

    private ArchiveListFormatting CaptureArchiveFormatting()
        => new(
            _session.Settings.FileSizeUnit,
            LocalizationService.T("Main.TypeFolder", "文件夹"),
            LocalizationService.T("Main.TypeEntryExt", "{0} 条目"),
            LocalizationService.T("Main.TypeFile", "文件"),
            LocalizationService.T("Main.EncryptedYes", "是"));

    private static List<FileItemViewModel> BuildFileSystemItems(
        IReadOnlyList<FileSystemListEntry> entries,
        bool showRealIcons,
        CancellationToken cancellationToken)
    {
        var items = new List<FileItemViewModel>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
            {
                items.Add(new FileItemViewModel
                {
                    Name = entry.Name,
                    FullPath = entry.FullPath,
                    IsDirectory = true,
                    TypeText = entry.TypeText,
                    ModifiedText = entry.ModifiedText,
                    ModifiedSortTicks = entry.ModifiedSortTicks,
                    SmallIconProvider = showRealIcons ? () => ShellIconService.GetFolderIcon(large: false) : null,
                    LargeIconProvider = showRealIcons ? () => ShellIconService.GetFolderIcon(large: true) : null,
                    IconGlyph = "\uE8D5",
                });
            }
            else
            {
                var fullPath = entry.FullPath;
                var isArchive = entry.IsArchive;
                items.Add(new FileItemViewModel
                {
                    Name = entry.Name,
                    FullPath = fullPath,
                    IsDirectory = false,
                    IsArchive = isArchive,
                    Size = entry.Size ?? 0UL,
                    SizeText = entry.SizeText,
                    TypeText = entry.TypeText,
                    ModifiedText = entry.ModifiedText,
                    ModifiedSortTicks = entry.ModifiedSortTicks,
                    SmallIconProvider = showRealIcons
                        ? () => ShellIconService.GetIconForPath(fullPath, isDirectory: false, isRealPath: true, large: false)
                        : null,
                    LargeIconProvider = showRealIcons
                        ? () => ShellIconService.GetIconForPath(fullPath, isDirectory: false, isRealPath: true, large: true)
                        : null,
                    IconGlyph = isArchive ? "\uE7B8" : "\uE8A5",
                });
            }
        }
        return items;
    }

    private static List<FileItemViewModel> BuildArchiveItems(
        IReadOnlyList<ArchiveViewEntry> entries,
        ArchiveListFormatting formatting,
        bool showRealIcons,
        CancellationToken cancellationToken)
    {
        var items = new List<FileItemViewModel>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var modified = FormatFileTime(entry.ModifiedFileTime);
            var modifiedText = FormatFileTimeText(entry.ModifiedFileTime);
            if (!entry.IsDirectory)
            {
                var size = entry.Size ?? 0UL;
                var extension = Path.GetExtension(entry.Name).TrimStart('.');
                var name = entry.Name;
                var isArchive = entry.IsArchive;
                items.Add(new FileItemViewModel
                {
                    Name = name,
                    RelativePath = entry.RelativePath,
                    IsDirectory = false,
                    IsArchive = isArchive,
                    ArchiveIndex = entry.ArchiveIndex,
                    Size = size,
                    SizeText = FileSizeFormatter.Format(size, formatting.FileSizeUnit),
                    TypeText = extension.Length > 0
                        ? string.Format(CultureInfo.CurrentCulture, formatting.EntryTypeExtFormat, extension.ToUpperInvariant())
                        : formatting.FileTypeText,
                    ModifiedText = modifiedText,
                    PackedSizeText = entry.PackedSize > 0 ? FileSizeFormatter.Format(entry.PackedSize, formatting.FileSizeUnit) : string.Empty,
                    RatioText = ArchiveEntryFormatter.FormatRatio(size, entry.PackedSize, isDirectory: false),
                    CrcText = ArchiveEntryFormatter.FormatCrc32(entry.Crc32, entry.CrcDefined),
                    EncryptedText = entry.IsEncrypted ? formatting.EncryptedYesText : string.Empty,
                    AttributesText = ArchiveEntryFormatter.FormatAttributes(entry.Attributes, isDirectory: false),
                    PackedSizeSort = entry.PackedSize,
                    RatioSort = size > 0 ? Math.Clamp((double)entry.PackedSize / size, 0.0, 999.0) : -1.0,
                    CrcSort = entry.CrcDefined ? entry.Crc32 : 0u,
                    IsEncryptedSort = entry.IsEncrypted,
                    AttributesSort = entry.Attributes,
                    ModifiedSortTicks = modified.Ticks,
                    SmallIconProvider = showRealIcons
                        ? () => ShellIconService.GetIconForPath(name, isDirectory: false, isRealPath: false, large: false)
                        : null,
                    LargeIconProvider = showRealIcons
                        ? () => ShellIconService.GetIconForPath(name, isDirectory: false, isRealPath: false, large: true)
                        : null,
                    IconGlyph = isArchive ? "\uE7B8" : "\uE8A5",
                });
            }
            else
            {
                items.Add(new FileItemViewModel
                {
                    Name = entry.Name,
                    RelativePath = entry.RelativePath,
                    IsDirectory = true,
                    TypeText = formatting.FolderTypeText,
                    ModifiedText = modifiedText,
                    AttributesText = ArchiveEntryFormatter.FormatAttributes(entry.Attributes, isDirectory: true),
                    ModifiedSortTicks = modified.Ticks,
                    SmallIconProvider = showRealIcons ? () => ShellIconService.GetFolderIcon(large: false) : null,
                    LargeIconProvider = showRealIcons ? () => ShellIconService.GetFolderIcon(large: true) : null,
                    IconGlyph = "\uE8D5",
                });
            }
        }
        return items;
    }

    internal async Task<bool> LoadFileSystemAsync(string path, bool suppressHistoryRecord = false)
    {
        // Any navigation/refresh ends an in-progress inline rename. Without this the stale
        // target could be renamed inside the directory/archive that is opened next.
        CancelInlineRename();
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var (version, token) = BeginViewRequest();
        ShowLoadingIndicator();
        var options = CaptureFileSystemListOptions();
        var showRealIcons = _showRealIcons;
        FileSystemListResult result;
        List<FileItemViewModel>? items = null;
        try
        {
            result = await FileSystemList.EnumerateAsync(path, options, token).ConfigureAwait(true);
            if (!IsCurrentViewRequest(version) || token.IsCancellationRequested || _windowClosed)
                return false;
            if (result.Status == FileSystemListStatus.Success)
            {
                items = await Task.Run(
                    () => BuildFileSystemItems(result.Entries, showRealIcons, token),
                    token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentViewRequest(version))
            {
                HideLoadingIndicator();
                RestoreAddressText();
            }
            return false;
        }
        catch (Exception exception)
        {
            if (!IsCurrentViewRequest(version))
                return false;
            HideLoadingIndicator();
            ShowErrorNotice(
                LocalizationService.F("Msg.ReadFolderFailed", "无法读取文件夹：{0}", exception.Message),
                LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
            return false;
        }
        if (!IsCurrentViewRequest(version) || token.IsCancellationRequested || _windowClosed)
            return false;
        switch (result.Status)
        {
            case FileSystemListStatus.InvalidPath:
                HideLoadingIndicator();
                ShowErrorNotice(
                    LocalizationService.T("Msg.InvalidFolderPath", "文件夹路径无效。"),
                    LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
                RestoreAddressText();
                return false;
            case FileSystemListStatus.NotFound:
                HideLoadingIndicator();
                ShowErrorNotice(
                    LocalizationService.F("Msg.FolderNotFound", "文件夹不存在：{0}", result.FullPath),
                    LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
                RestoreAddressText();
                return false;
            case FileSystemListStatus.Failed:
                HideLoadingIndicator();
                ShowErrorNotice(
                    LocalizationService.F("Msg.ReadFolderFailed", "无法读取文件夹：{0}", result.ErrorMessage ?? string.Empty),
                    LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
                RestoreAddressText();
                return false;
        }

        if (!suppressHistoryRecord)
            RecordNavigationTarget(result.FullPath);
        _sessionController.Reset();
        _currentDirectory = result.FullPath;
        _allItems.Clear();
        _allItems.AddRange(items ?? []);
        ModeBadgeText.Text = LocalizationService.T("Main.ModeFileBrowse", "文件浏览");
        ArchiveModeBadge.Visibility = Visibility.Collapsed;
        PushHistory(_currentDirectory);
        ApplySort();
        _statusTextBeforeLoading = null;
        UpdateCommandAvailability();
        return true;
    }

    internal async Task<bool> OpenArchiveWithPromptAsync(
        string path,
        string? initialPassword = null,
        bool promptOnFailure = true,
        bool preservePrefix = false,
        bool suppressHistoryRecord = false,
        uint codePage = 0,
        bool allowAutoEnterSingleRoot = false)
    {
        CancelInlineRename();
        var (version, token) = BeginViewRequest();
        ShowLoadingIndicator();
        var callbacks = new ArchiveOpenCallbacks
        {
            ShowError = (message, title) => InvokeOnUi(() => ShowErrorNotice(message, title)),
            PromptPassword = (title, message) => InvokeOnUi(() =>
                PasswordPromptOverride is { } prompt
                    ? prompt(title, message)
                    : TextInputDialog.Prompt(DialogOwner, title, message, isPassword: true)),
            RecordNavigationTarget = suppressHistoryRecord
                ? _ => { }
                : target => InvokeOnUi(() => RecordNavigationTarget(target)),
        };
        ArchiveOpenResult result;
        try
        {
            result = await _sessionController.OpenArchiveAsync(
                _engine,
                path,
                initialPassword,
                promptOnFailure,
                preservePrefix,
                callbacks,
                token,
                () => IsCurrentViewRequest(version) && !token.IsCancellationRequested && !_windowClosed,
                codePage)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentViewRequest(version))
            {
                HideLoadingIndicator();
                RestoreAddressText();
            }
            return false;
        }
        catch (Exception exception)
        {
            if (!IsCurrentViewRequest(version))
                return false;
            HideLoadingIndicator();
            ShowErrorNotice(
                LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message),
                LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            RestoreAddressText();
            return false;
        }
        if (!IsCurrentViewRequest(version) || token.IsCancellationRequested || _windowClosed)
            return false;
        if (!result.Success)
        {
            HideLoadingIndicator();
            if (result.RestoreAddress)
                RestoreAddressText();
            return false;
        }
        if (allowAutoEnterSingleRoot && !preservePrefix &&
            _session.Settings.AutoEnterSingleRootFolder &&
            _sessionController.ArchivePrefix.Length == 0)
        {
            var singleRootPrefix = ArchiveSessionController.DetectSingleRootFolderPrefix(_sessionController.ArchiveEntries);
            if (singleRootPrefix.Length > 0)
                _sessionController.ArchivePrefix = singleRootPrefix;
        }
        if (allowAutoEnterSingleRoot && _session.Settings.RememberRecentFiles)
        {
            _ = _session.RecordRecentFile(_sessionController.ArchivePath);
        }
        ModeBadgeText.Text = LocalizationService.F("Main.ModeArchiveFmt", "压缩包 · {0}", _sessionController.Archive!.FormatName);
        ArchiveModeBadge.Visibility = Visibility.Visible;
        // If a newer view/navigation request superseded this one while the entry list was being
        // built, report failure so the caller's continuation does not mutate the controller
        // state of the newer request or start yet another refresh.
        return await RefreshArchiveViewCoreAsync(version, token, pushHistory: true).ConfigureAwait(true);
    }

    internal async Task<bool> RefreshArchiveViewAsync(bool pushHistory = false)
    {
        CancelInlineRename();
        if (_sessionController.Archive is null)
            return false;
        var (version, token) = BeginViewRequest();
        return await RefreshArchiveViewCoreAsync(version, token, pushHistory).ConfigureAwait(true);
    }

    private async Task<bool> RefreshArchiveViewCoreAsync(int version, CancellationToken token, bool pushHistory)
    {
        ShowLoadingIndicator();
        var controller = _sessionController;
        var entries = controller.ArchiveEntries;
        var prefix = controller.ArchivePrefix;
        var showRealIcons = _showRealIcons;
        var formatting = CaptureArchiveFormatting();
        List<FileItemViewModel> items;
        try
        {
            items = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var visible = controller.GetVisibleEntries(entries, prefix);
                token.ThrowIfCancellationRequested();
                return BuildArchiveItems(visible, formatting, showRealIcons, token);
            }, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentViewRequest(version))
                HideLoadingIndicator();
            return false;
        }
        catch (Exception exception)
        {
            if (IsCurrentViewRequest(version))
            {
                HideLoadingIndicator();
                ShowErrorNotice(
                    LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", exception.Message),
                    LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"));
            }
            return false;
        }
        if (!IsCurrentViewRequest(version) || token.IsCancellationRequested || _windowClosed)
            return false;
        if (_sessionController.Archive is null)
        {
            HideLoadingIndicator();
            return false;
        }
        _allItems.Clear();
        _allItems.AddRange(items);
        ModeBadgeText.Text = LocalizationService.F("Main.ModeArchiveFmt", "压缩包 · {0}", _sessionController.Archive.FormatName);
        ArchiveModeBadge.Visibility = Visibility.Visible;
        var display = ArchiveAddressDisplay();
        if (pushHistory)
            PushHistory(display);
        else
            SetAddressText(display);
        ApplySort();
        _statusTextBeforeLoading = null;
        UpdateCommandAvailability();
        return true;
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
        // Content-derived minimums grow with the font (up to 32pt) and can exceed the preferred
        // upper hints. Math.Clamp throws when min > max, so widen the upper bound to the content
        // minimum whenever needed: the content minimum always wins over the old hard cap.
        var sizeW = Math.Clamp(_savedSizeWidth, sizeMin, Math.Max(sizeMin, 420.0));
        var modW = Math.Clamp(_savedModifiedWidth, modMin, Math.Max(modMin, 420.0));
        var typeW = _showTypeColumn ? Math.Clamp(132.0, typeMin, Math.Max(typeMin, 320.0)) : 0.0;
        if (HasExtendedColumnsChanged())
            ApplyColumnOrder();
        var packedW = _showPackedSizeColumn ? Math.Max(MinWidthForColumn(PackedSizeColumn), 120.0) : 0.0;
        var ratioW = _showRatioColumn ? Math.Max(MinWidthForColumn(RatioColumn), 84.0) : 0.0;
        var crcW = _showCrcColumn ? Math.Max(MinWidthForColumn(CrcColumn), 104.0) : 0.0;
        var encW = _showEncryptedColumn ? Math.Max(MinWidthForColumn(EncryptedColumn), 72.0) : 0.0;
        var attrW = _showAttributesColumn ? Math.Max(MinWidthForColumn(AttributesColumn), 84.0) : 0.0;
        var nameW = Math.Max(nameMin, _savedNameWidth);
        var deficit = nameW + sizeW + typeW + modW + packedW + ratioW + crcW + encW + attrW - available;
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
        if (_showPackedSizeColumn)
            PackedSizeColumn.Width = packedW;
        if (_showRatioColumn)
            RatioColumn.Width = ratioW;
        if (_showCrcColumn)
            CrcColumn.Width = crcW;
        if (_showEncryptedColumn)
            EncryptedColumn.Width = encW;
        if (_showAttributesColumn)
            AttributesColumn.Width = attrW;
    }

    private bool HasExtendedColumnsChanged()
    {
        if (_showTypeColumn != DetailsGridView.Columns.Contains(TypeColumn)) return true;
        if (_showPackedSizeColumn != DetailsGridView.Columns.Contains(PackedSizeColumn)) return true;
        if (_showRatioColumn != DetailsGridView.Columns.Contains(RatioColumn)) return true;
        if (_showCrcColumn != DetailsGridView.Columns.Contains(CrcColumn)) return true;
        if (_showEncryptedColumn != DetailsGridView.Columns.Contains(EncryptedColumn)) return true;
        if (_showAttributesColumn != DetailsGridView.Columns.Contains(AttributesColumn)) return true;
        return false;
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
        var updated = _session.Settings.Clone();
        updated.ColumnNameWidth = (uint)Math.Clamp(Math.Round(_savedNameWidth), 120.0, 2400.0);
        updated.ColumnSizeWidth = (uint)Math.Clamp(Math.Round(_savedSizeWidth), 72.0, 800.0);
        updated.ColumnModifiedWidth = (uint)Math.Clamp(Math.Round(_savedModifiedWidth), 100.0, 800.0);
        // Persist through the single settings entry point so a read-only profile reports
        // the same failure as every other option instead of failing silently.
        if (!_session.PersistSettings(updated))
            ShowSettingsSaveFailed();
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
                FileList.ItemContainerStyle = (Style)FindResource("AccessibleFileListViewItemStyle");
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
            if (!TrySetShowTypeColumn(!_showTypeColumn))
                typeToggle.IsChecked = _showTypeColumn;
        };
        menu.Items.Add(typeToggle);
        MenuItem MakeExtraColToggle(string locKey, string fallback, bool current, Action<HelloZip.Core.Settings.HelloZipSettings, bool> assign)
        {
            var mi = new MenuItem { Header = LocalizationService.T(locKey, fallback), IsCheckable = true, IsChecked = current };
            mi.Click += (_, _) =>
            {
                if (!TrySetExtraColumn(assign, !current))
                    mi.IsChecked = current;
            };
            return mi;
        }
        menu.Items.Add(MakeExtraColToggle("Main.ShowPackedSizeColumn", "显示“压缩后大小”列", _showPackedSizeColumn, (s, v) => s.ShowPackedSizeColumn = v));
        menu.Items.Add(MakeExtraColToggle("Main.ShowRatioColumn", "显示“压缩率”列", _showRatioColumn, (s, v) => s.ShowRatioColumn = v));
        menu.Items.Add(MakeExtraColToggle("Main.ShowCrcColumn", "显示“CRC32”列", _showCrcColumn, (s, v) => s.ShowCrcColumn = v));
        menu.Items.Add(MakeExtraColToggle("Main.ShowEncryptedColumn", "显示“加密”列", _showEncryptedColumn, (s, v) => s.ShowEncryptedColumn = v));
        menu.Items.Add(MakeExtraColToggle("Main.ShowAttributesColumn", "显示“属性”列", _showAttributesColumn, (s, v) => s.ShowAttributesColumn = v));
        menu.Items.Add(new Separator());
        var realIconToggle = new MenuItem { Header = LocalizationService.T("Main.ShowRealIcons", "显示真实文件图标"), IsCheckable = true, IsChecked = _showRealIcons };
        realIconToggle.Click += (_, _) =>
        {
            if (!TrySetShowRealIcons(!_showRealIcons))
                realIconToggle.IsChecked = _showRealIcons;
        };
        menu.Items.Add(realIconToggle);
        menu.PlacementTarget = ColumnLayoutButton;
        menu.Placement = PlacementMode.Bottom;
        menu.VerticalOffset = -7;
        menu.IsOpen = true;
    }

    private bool TrySetShowTypeColumn(bool value)
    {
        var updated = _session.Settings.Clone();
        updated.ShowTypeColumn = value;
        if (!_session.PersistSettings(updated))
        {
            ShowSettingsSaveFailed();
            return false;
        }
        _showTypeColumn = _session.Settings.ShowTypeColumn;
        return true;
    }

    private bool TrySetExtraColumn(Action<HelloZip.Core.Settings.HelloZipSettings, bool> assign, bool value)
    {
        var updated = _session.Settings.Clone();
        assign(updated, value);
        if (!_session.PersistSettings(updated))
        {
            ShowSettingsSaveFailed();
            return false;
        }
        return true;
    }

    private bool TrySetShowRealIcons(bool value)
    {
        var updated = _session.Settings.Clone();
        updated.ShowRealFileIcons = value;
        if (!_session.PersistSettings(updated))
        {
            ShowSettingsSaveFailed();
            return false;
        }
        _showRealIcons = _session.Settings.ShowRealFileIcons;
        return true;
    }

    private void ApplySort()
    {
        // Sort and refresh both rebuild ItemsSource. Capture the selected rows by logical key
        // (absolute path on disk / archive-relative path) and the scroll offset first, then restore
        // them while _refreshingList suppresses SelectionChanged side effects (availability,
        // rename cancellation and any command that reacts to selection).
        // Restore only into the same container: opening another archive or navigating to another
        // folder must not select same-named rows there or jump to the previous scroll offset.
        var viewKey = CurrentViewRestoreKey();
        var sameView = string.Equals(viewKey, _lastAppliedViewKey, StringComparison.OrdinalIgnoreCase);
        var previousSelectionKeys = sameView
            ? SelectedItems().Select(SelectionKey).Where(key => key.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var previousScroll = sameView ? FindDescendant<ScrollViewer>(FileList) : null;
        var previousVerticalOffset = previousScroll?.VerticalOffset ?? 0;
        var previousHorizontalOffset = previousScroll?.HorizontalOffset ?? 0;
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
            "PackedSize" => _sortAscending
                ? ordered.ThenBy(item => item.PackedSizeSort)
                : ordered.ThenByDescending(item => item.PackedSizeSort),
            "Ratio" => _sortAscending
                ? ordered.ThenBy(item => item.RatioSort)
                : ordered.ThenByDescending(item => item.RatioSort),
            "Crc" => _sortAscending
                ? ordered.ThenBy(item => item.CrcSort)
                : ordered.ThenByDescending(item => item.CrcSort),
            "Encrypted" => _sortAscending
                ? ordered.ThenBy(item => item.IsEncryptedSort)
                : ordered.ThenByDescending(item => item.IsEncryptedSort),
            "Attributes" => _sortAscending
                ? ordered.ThenBy(item => item.AttributesSort)
                : ordered.ThenByDescending(item => item.AttributesSort),
            _ => _sortAscending
                ? ordered.ThenBy(item => item.Name, comparer)
                : ordered.ThenByDescending(item => item.Name, comparer),
        };
        _viewItems = sorted.ThenBy(item => item.Name, comparer).ToList();
        _refreshingList = true;
        try
        {
            FileList.ItemsSource = null;
            FileList.ItemsSource = _viewItems;
            if (previousSelectionKeys.Count > 0)
            {
                foreach (var item in _viewItems)
                {
                    if (previousSelectionKeys.Contains(SelectionKey(item)))
                        FileList.SelectedItems.Add(item);
                }
            }
        }
        finally
        {
            _refreshingList = false;
        }
        if (previousVerticalOffset > 0 || previousHorizontalOffset > 0)
        {
            // The new extent is only known after the list is measured. Restore the offset once
            // layout has run; the snapshot reference drops the request if another view has
            // replaced the list in the meantime. (With item scrolling this is an item-index
            // offset; it is the same "first visible row" after a re-sort of the same rows.)
            var viewSnapshot = _viewItems;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_windowClosed || !ReferenceEquals(_viewItems, viewSnapshot) ||
                    !string.Equals(_lastAppliedViewKey, viewKey, StringComparison.OrdinalIgnoreCase))
                    return;
                var viewer = FindDescendant<ScrollViewer>(FileList);
                if (viewer is null)
                    return;
                if (previousVerticalOffset > 0)
                    viewer.ScrollToVerticalOffset(previousVerticalOffset);
                if (previousHorizontalOffset > 0)
                    viewer.ScrollToHorizontalOffset(previousHorizontalOffset);
            }), DispatcherPriority.Loaded);
        }
        UpdateSortHeaders();
        UpdateSelectionStatus();
        UpdateCommandAvailability();
        _lastAppliedViewKey = viewKey;
    }

    private void UpdateSortHeaders()
    {
        var loc = _session.Localization;
        string Mark(string key) => _sortKey == key ? (_sortAscending ? " ▲" : " ▼") : string.Empty;
        NameColumn.Header = loc.Get("HelloZip/FileList.NameHeader", "名称") + Mark("Name");
        SizeColumn.Header = loc.Get("HelloZip/FileList.SizeHeader", "大小") + Mark("Size");
        TypeColumn.Header = loc.Get("HelloZip/FileList.TypeHeader", "类型") + Mark("Type");
        ModifiedColumn.Header = loc.Get("HelloZip/FileList.ModifiedHeader", "修改时间") + Mark("Modified");
        PackedSizeColumn.Header = loc.Get("HelloZip/FileList.PackedSizeHeader", "压缩后大小") + Mark("PackedSize");
        RatioColumn.Header = loc.Get("HelloZip/FileList.RatioHeader", "压缩率") + Mark("Ratio");
        CrcColumn.Header = loc.Get("HelloZip/FileList.CrcHeader", "CRC32") + Mark("Crc");
        EncryptedColumn.Header = loc.Get("HelloZip/FileList.EncryptedHeader", "加密") + Mark("Encrypted");
        AttributesColumn.Header = loc.Get("HelloZip/FileList.AttributesHeader", "属性") + Mark("Attributes");
    }

    private void ColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: not null } header)
            return;
        string? key = header.Column == NameColumn ? "Name"
            : header.Column == SizeColumn ? "Size"
            : header.Column == TypeColumn ? "Type"
            : header.Column == ModifiedColumn ? "Modified"
            : header.Column == PackedSizeColumn ? "PackedSize"
            : header.Column == RatioColumn ? "Ratio"
            : header.Column == CrcColumn ? "Crc"
            : header.Column == EncryptedColumn ? "Encrypted"
            : header.Column == AttributesColumn ? "Attributes"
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

    private static List<FileSelectionInfo> SelectionInfos(IReadOnlyList<FileItemViewModel> items)
        => items.Select(item => new FileSelectionInfo(item.IsDirectory, item.IsArchive)).ToList();

    /// <summary>Logical identity of a row across rebuilds: absolute path on disk, archive-relative path in an archive.</summary>
    private string SelectionKey(FileItemViewModel item)
        => _sessionController.Mode == ViewMode.Archive
            ? $"A|{(item.IsDirectory ? "D" : "F")}|{item.ArchiveIndex?.ToString(CultureInfo.InvariantCulture) ?? "-"}|{item.RelativePath}"
            : "F|" + item.FullPath;

    private string CurrentViewRestoreKey()
        => _sessionController.Mode == ViewMode.Archive
            ? "A|" + _sessionController.ArchivePath + "|" + _sessionController.ArchivePrefix
            : "F|" + _currentDirectory;

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingList)
            return;
        // An inline rename belongs to the item that was selected when F2 was pressed. As soon as
        // the selection is cleared or moves elsewhere the editor is cancelled, so pressing Enter
        // in the list can never commit the old name to an item the user can no longer see as the
        // rename target. (Programmatic selection updates while restoring a sort/refresh are
        // guarded by _refreshingList and do not cancel the rename.)
        if (_renameTarget is not null)
        {
            var selected = SelectedItems();
            if (selected.Count != 1 || !ReferenceEquals(selected[0], _renameTarget))
                CancelInlineRename();
        }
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
        else if (_sessionController.Mode == ViewMode.FileSystem && Directory.Exists(_currentDirectory))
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

    private void UpdateCommandAvailability()
    {
        if (AddButton is null)
            return;
        var selected = SelectedItems();
        var infos = SelectionInfos(selected);
        var mode = _sessionController.Mode;
        var hasSelection = selected.Count > 0;
        // Extract/Test act on exactly one archive in file-system mode. A multi-selection (or a
        // mixed archive+folder/file selection) would otherwise silently use only the first archive.
        var canOperateOnArchive = FileSelectionRules.CanExtractOrTest(mode, infos);
        AddButton.IsEnabled = mode == ViewMode.FileSystem;
        ExtractButton.IsEnabled = canOperateOnArchive;
        TestButton.IsEnabled = canOperateOnArchive;
        DeleteButton.IsEnabled = (mode == ViewMode.FileSystem && hasSelection) || (_sessionController.CanMutateOpenArchive && hasSelection);
        OptionsButton.IsEnabled = true;
        UpdateMenuStates();
    }

    private void UpdateMenuStates()
    {
        var selected = SelectedItems();
        var infos = SelectionInfos(selected);
        var mode = _sessionController.Mode;
        var hasSelection = selected.Count > 0;
        var fs = mode == ViewMode.FileSystem;
        var canMutateArc = _sessionController.CanMutateOpenArchive;
        // A virtual folder projected from archive file paths has no archive entry to rename.
        // Keep its rename command disabled and let RenameSelectedCore explain why if invoked.
        var archiveEntryLocatable = true;
        if (mode == ViewMode.Archive && selected.Count == 1)
        {
            archiveEntryLocatable = FileOperationService.FindArchiveEntryIndexForRename(
                _sessionController.ArchiveEntries, selected[0].ArchiveIndex, selected[0].RelativePath) is not null;
        }
        var canRename = FileSelectionRules.CanRename(mode, canMutateArc, archiveEntryLocatable, infos);
        var singleName = selected.Count == 1 ? selected[0].Name : null;
        var canSplit = FileSelectionRules.CanSplit(mode, infos, singleName);
        var canCombine = FileSelectionRules.CanCombine(mode, infos, singleName);
        bool IsEnabledFor(string key) => key switch
        {
            "open" => hasSelection,
            "rename" => canRename,
            "delete" => (fs || canMutateArc) && hasSelection,
            "copy" or "cut" => fs && hasSelection,
            "paste" => fs,
            "newfolder" => fs,
            "addtoarchive" => fs && hasSelection,
            "extract" or "extracthere" or "testarchive" => FileSelectionRules.CanExtractOrTest(mode, infos),
            "hash" => FileSelectionRules.CanHash(mode, infos),
            "properties" => hasSelection || mode == ViewMode.Archive,
            "encoding" => mode == ViewMode.Archive && _sessionController.Archive is not null &&
                string.Equals(_sessionController.Archive.FormatName, "zip", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
        foreach (var (key, item) in _contextItems)
            item.IsEnabled = IsEnabledFor(key);
        foreach (var (key, item) in _moreItems)
            item.IsEnabled = IsEnabledFor(key);
        // In archive browsing the properties action opens the archive overview, so label it
        // accordingly instead of promising per-entry shell properties it does not show.
        var propertiesLabel = mode == ViewMode.Archive
            ? LocalizationService.T("Main.MoreArchiveInfo", "压缩包信息")
            : LocalizationService.T("Main.MoreProperties", "属性");
        if (_contextItems.TryGetValue("properties", out var contextProperties))
            contextProperties.Header = propertiesLabel;
        if (_moreItems.TryGetValue("properties", out var moreProperties))
            moreProperties.Header = propertiesLabel;
        if (_moreSplitMenuItem is not null)
            _moreSplitMenuItem.IsEnabled = canSplit;
        if (_moreCombineMenuItem is not null)
            _moreCombineMenuItem.IsEnabled = canCombine;
        UpdateExternalToolMenuStates(selected);
    }

    private void FileList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // Opening the list context menu is not a rename gesture; never leave the F2 editor alive
        // behind the menu or after the chosen action changes the list.
        CancelInlineRename();
        ApplyMenuMask();
        UpdateMenuStates();
    }

    private void FileList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(FileList, e.OriginalSource as DependencyObject) as ListViewItem;
        if (item is null)
        {
            FileList.SelectedItems.Clear();
            return;
        }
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
        var history = _navigation.History.ToList();
        if (_session.Settings.RememberRecentFiles)
        {
            var seenKeys = history.Select(NavigationService.CanonicalHistoryKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var recent in SettingsStore.ParseRecentFiles(_session.Settings.RecentFiles))
            {
                if (seenKeys.Add(NavigationService.CanonicalHistoryKey(recent)))
                    history.Add(recent);
            }
        }
        if (history.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = LocalizationService.T("Main.NoHistory", "暂无历史记录"), IsEnabled = false });
        }
        else
        {
            foreach (var item in history)
            {
                var menuItem = new MenuItem { Header = item };
                menuItem.Click += (_, _) => NavigateToAddress(item);
                menu.Items.Add(menuItem);
            }
            menu.Items.Add(new Separator());
            var clearItem = new MenuItem { Header = LocalizationService.T("Main.ClearHistory", "清除历史记录") };
            clearItem.Click += (_, _) => _ = _session.ClearRecentFiles();
            menu.Items.Add(clearItem);
        }
        menu.PlacementTarget = HistoryButton;
        menu.Placement = PlacementMode.Bottom;
        menu.VerticalOffset = -7;
        menu.IsOpen = true;
    }

    private void GoButton_Click(object sender, RoutedEventArgs e)
        => NavigateToAddress(AddressTextBox.Text);

    private void NavigateToAddress(string raw)
        => ExecuteNavigation(() => { _ = NavigateToAddressCoreAsync(raw); });

    private async Task NavigateToAddressCoreAsync(string raw, bool suppressHistoryRecord = false)
    {
        try
        {
            var parsed = NavigationService.ParseAddress(raw);
            if (parsed.Kind == NavigationAddressKind.Empty)
            {
                RestoreAddressText();
                return;
            }
            if (parsed.Kind == NavigationAddressKind.Archive)
            {
                if (parsed.ArchivePathMissing)
                {
                    ShowErrorNotice(
                        LocalizationService.T("Msg.ArchivePathRequired", "压缩包路径不能为空。"),
                        LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
                    RestoreAddressText();
                    return;
                }
                var archivePath = parsed.ArchivePath;
                var prefix = parsed.Prefix;
                var openedArchive = false;
                if (_sessionController.Mode != ViewMode.Archive || !string.Equals(_sessionController.ArchivePath, archivePath, StringComparison.OrdinalIgnoreCase))
                {
                    if (!await OpenArchiveWithPromptAsync(archivePath, suppressHistoryRecord: suppressHistoryRecord).ConfigureAwait(true))
                        return;
                    openedArchive = true;
                }
                // A typed sub-path that does not exist must not be presented as an empty folder.
                // Validate it against the entry list before touching the controller prefix; if a
                // different archive was opened just now, it stays at its root and its address is
                // already correct, otherwise the previous address and view are restored.
                if (!ArchiveSessionController.ArchivePrefixExists(_sessionController.ArchiveEntries, prefix))
                {
                    ShowErrorNotice(
                        LocalizationService.F("Msg.ArchiveFolderNotFound", "压缩包内不存在文件夹：{0}", prefix.TrimEnd('/')),
                        LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
                    if (!openedArchive)
                        RestoreAddressText();
                    return;
                }
                if (!openedArchive && !string.Equals(_sessionController.ArchivePrefix, prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (!suppressHistoryRecord)
                        RecordNavigationTarget(ArchiveAddressForPrefix(_sessionController.ArchivePath, prefix));
                }
                CancelInlineRename();
                _sessionController.ArchivePrefix = prefix;
                await RefreshArchiveViewAsync(pushHistory: true).ConfigureAwait(true);
                return;
            }
            var text = parsed.Text;
            if (Directory.Exists(text))
            {
                await LoadFileSystemAsync(text, suppressHistoryRecord).ConfigureAwait(true);
                return;
            }
            if (File.Exists(text))
            {
                var full = Path.GetFullPath(text);
                if (ArchiveTypes.IsArchiveFileName(full))
                {
                    await OpenArchiveWithPromptAsync(full, suppressHistoryRecord: suppressHistoryRecord, allowAutoEnterSingleRoot: true).ConfigureAwait(true);
                    return;
                }
                var parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(parent))
                    await LoadFileSystemAsync(parent, suppressHistoryRecord).ConfigureAwait(true);
                return;
            }
            ShowErrorNotice(
                LocalizationService.F("Msg.PathNotFound", "路径不存在：{0}", text),
                LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
        }
        catch (Exception exception)
        {
            ShowErrorNotice(
                LocalizationService.F("Msg.OpenPathFailed", "无法打开路径：{0}", exception.Message),
                LocalizationService.T("Msg.OpenPathTitle", "打开路径"));
            RestoreAddressText();
        }
    }

    private void UpButton_Click(object sender, RoutedEventArgs e)
        => NavigateUp();

    private void NavigateUp()
        => ExecuteNavigation(() => { _ = NavigateUpCoreAsync(); });

    private async Task NavigateUpCoreAsync()
    {
        if (_sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null)
        {
            if (_sessionController.ArchivePrefix.Length > 0)
            {
                var parentPrefix = _sessionController.GetParentPrefix();
                RecordNavigationTarget(ArchiveAddressForPrefix(_sessionController.ArchivePath, parentPrefix));
                _sessionController.ArchivePrefix = parentPrefix;
                await RefreshArchiveViewAsync(pushHistory: true).ConfigureAwait(true);
                return;
            }
            var archiveDirectory = Path.GetDirectoryName(_sessionController.ArchivePath) ?? _currentDirectory;
            await LoadFileSystemAsync(archiveDirectory).ConfigureAwait(true);
            return;
        }
        if (string.IsNullOrEmpty(_currentDirectory))
            return;
        var parent = Directory.GetParent(_currentDirectory);
        if (parent is not null)
            await LoadFileSystemAsync(parent.FullName).ConfigureAwait(true);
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

    private async void OpenItem(FileItemViewModel item)
    {
        // Directory navigation and opening an archive are view changes: start them through the
        // navigation guard so the operation lease is released immediately and the window stays
        // responsive while the background load runs.
        if (item.IsDirectory)
        {
            ExecuteNavigation(() => { _ = OpenDirectoryItemCoreAsync(item); });
            return;
        }
        if (_sessionController.Mode == ViewMode.FileSystem && item.IsArchive)
        {
            var shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (!(_session.Settings.ExtractOnOpen && !shiftHeld))
            {
                ExecuteNavigation(() => { _ = OpenArchiveWithPromptAsync(item.FullPath, allowAutoEnterSingleRoot: true); });
                return;
            }
        }
        await ExecuteSafeAsync(() => OpenItemCoreAsync(item), LocalizationService.T("Msg.OpenFileTitle", "打开文件"));
    }

    private async Task OpenDirectoryItemCoreAsync(FileItemViewModel item)
    {
        if (_sessionController.Mode == ViewMode.Archive)
        {
            if (_sessionController.Archive is null)
                return;
            // Derive the target from the clicked row itself. Using the controller's mutable
            // current prefix here turned a second click on another visible row into "A/B/"
            // when the first navigation was still refreshing.
            var nextPrefix = ArchiveSessionController.DirectoryPrefixForRelativePath(item.RelativePath);
            if (nextPrefix.Length == 0 ||
                !ArchiveSessionController.ArchivePrefixExists(_sessionController.ArchiveEntries, nextPrefix))
                return;
            RecordNavigationTarget(ArchiveAddressForPrefix(_sessionController.ArchivePath, nextPrefix));
            _sessionController.ArchivePrefix = nextPrefix;
            await RefreshArchiveViewAsync(pushHistory: true).ConfigureAwait(true);
            return;
        }
        await LoadFileSystemAsync(item.FullPath).ConfigureAwait(true);
    }

    private async Task OpenItemCoreAsync(FileItemViewModel item)
    {
        if (_sessionController.Mode == ViewMode.Archive)
        {
            if (item.IsDirectory)
            {
                await OpenDirectoryItemCoreAsync(item).ConfigureAwait(true);
            }
            else
            {
                OpenArchiveEntryCore(item);
            }
            return;
        }
        if (item.IsDirectory)
        {
            await LoadFileSystemAsync(item.FullPath).ConfigureAwait(true);
            return;
        }
        if (item.IsArchive)
        {
            var shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (_session.Settings.ExtractOnOpen && !shiftHeld)
                await ExecuteSmartExtractAsync([item.FullPath], promptFolder: false);
            else
                await OpenArchiveWithPromptAsync(item.FullPath, allowAutoEnterSingleRoot: true).ConfigureAwait(true);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Msg.OpenFileFailed", "无法打开文件：{0}", exception.Message), LocalizationService.T("Msg.OpenFileTitle", "打开文件"));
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
        if (e.Key == Key.F1)
        {
            ShowShortcutHelp();
            e.Handled = true;
            return;
        }
        if (alt && e.SystemKey == Key.Left)
        {
            NavigateBack();
            e.Handled = true;
            return;
        }
        if (alt && e.SystemKey == Key.Right)
        {
            NavigateForward();
            e.Handled = true;
            return;
        }
        if ((ctrl && e.Key == Key.L) || (alt && e.SystemKey == Key.D))
        {
            AddressTextBox.Focus();
            AddressTextBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (IsEditingText())
            return;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.Escape && !ctrl && !alt && !shift && _session.Settings.ExitOnEsc &&
            !AddressTextBox.IsKeyboardFocusWithin && RenameBar.Visibility != Visibility.Visible)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F5)
        {
            ExecuteNavigation(() =>
            {
                if (_sessionController.Mode == ViewMode.Archive && !string.IsNullOrEmpty(_sessionController.ArchivePath))
                    _ = OpenArchiveWithPromptAsync(_sessionController.ArchivePath, _sessionController.ArchivePassword, preservePrefix: true, codePage: _sessionController.ArchiveCodePage);
                else if (!string.IsNullOrEmpty(_currentDirectory))
                    _ = LoadFileSystemAsync(_currentDirectory);
            });
            e.Handled = true;
            return;
        }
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
        e.Effects = !_operationGate.IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
        => await ExecuteSafeAsync(() => Window_DropCoreAsync(e), LocalizationService.T("Msg.DragDropTitle", "拖放"));

    private async Task Window_DropCoreAsync(DragEventArgs e)
    {
        var paths = GetDroppedFiles(e);
        if (paths.Count == 0)
            return;
        if (_sessionController.Mode == ViewMode.Archive)
        {
            await HandleArchiveModeDropAsync(paths).ConfigureAwait(true);
            return;
        }
        if (string.IsNullOrEmpty(_currentDirectory))
            return;
        var currentDirectory = _currentDirectory;
        var plan = _fileOperations.PlanDrop(currentDirectory, paths, ConfirmFileOverwrite);
        var workItems = plan.Items;
        var failed = plan.Errors;
        if (workItems.Count > 0)
        {
            var progress = CreateLocalProgressWindow(
                DialogOwner,
                LocalizationService.T("Msg.DragDropTitle", "拖放"),
                currentDirectory,
                ctx =>
                {
                    for (var i = 0; i < workItems.Count; i++)
                    {
                        if (ctx.Control.IsCancellationRequested)
                            break;
                        var item = workItems[i];
                        var name = Path.GetFileName(item.Source.TrimEnd('\\', '/'));
                        ctx.SetStatus(name);
                        ctx.Report(new ArchiveProgress((ulong)i, (ulong)workItems.Count, name, 0UL));
                        try
                        {
                            FileOperationService.ExecuteTransferItem(item, cut: false);
                        }
                        catch (Exception exception)
                        {
                            lock (failed)
                                failed.Add(name + ": " + exception.Message);
                        }
                        ctx.Report(new ArchiveProgress((ulong)(i + 1), (ulong)workItems.Count, name, 0UL));
                    }
                    ctx.Report(new ArchiveProgress((ulong)workItems.Count, (ulong)workItems.Count, string.Empty, 0UL));
                    return Task.CompletedTask;
                },
                countItems: true,
                sizeUnit: _session.Settings.FileSizeUnit);
            if (!progress.Run() && !progress.WasCancelled && !string.IsNullOrEmpty(progress.ErrorMessage))
                failed.Add(progress.ErrorMessage);
        }
        _ = LoadFileSystemAsync(currentDirectory);
        if (failed.Count > 0)
            MessageDialog.Error(DialogOwner, LocalizationService.F("Msg.DragFailed", "部分项目无法拖入：\n{0}", string.Join("\n", failed)), LocalizationService.T("Msg.DragDropTitle", "拖放"));
    }

    private async void EncodingMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: uint codePage })
            return;
        if (_sessionController.Mode != ViewMode.Archive || string.IsNullOrEmpty(_sessionController.ArchivePath))
            return;
        if (_sessionController.ArchiveCodePage == codePage)
        {
            MessageDialog.Info(
                DialogOwner,
                LocalizationService.T("Cmd.LegacyEncodingAlready", "当前压缩包已经使用该文件名编码打开。"),
                LocalizationService.T("Main.MoreEncoding", "使用指定编码重新打开"));
            return;
        }
        await ReopenCurrentArchiveWithEncodingAsync(codePage).ConfigureAwait(true);
    }

    private async Task ReopenCurrentArchiveWithEncodingAsync(uint codePage)
    {
        if (_sessionController.Mode != ViewMode.Archive || string.IsNullOrEmpty(_sessionController.ArchivePath))
            return;
        var path = _sessionController.ArchivePath;
        var password = _sessionController.ArchivePassword;
        var ok = await OpenArchiveWithPromptAsync(
            path,
            password,
            promptOnFailure: false,
            preservePrefix: true,
            suppressHistoryRecord: true,
            codePage: codePage).ConfigureAwait(true);
        if (!ok)
        {
            MessageDialog.Info(
                DialogOwner,
                LocalizationService.T(
                    "Cmd.LegacyEncodingReopenFailed",
                    "无法以所选编码重新打开当前压缩包。带 UTF-8 标记或 Info-ZIP Unicode 路径的 ZIP 条目不受所选编码影响；非 ZIP 压缩包不支持指定编码。"),
                LocalizationService.T("Main.MoreEncoding", "使用指定编码重新打开"));
        }
    }

    /// <summary>
    /// Handles files dropped while an archive is open: a single dropped archive switches to it,
    /// everything else is appended to the current archive when it is mutable. Kept separate from
    /// the DragEventArgs plumbing so the password/append flow can be exercised headlessly.
    /// </summary>
    internal async Task HandleArchiveModeDropAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return;
        if (paths.Count == 1 && File.Exists(paths[0]) && ArchiveTypes.IsArchiveFileName(paths[0]))
        {
            await OpenArchiveWithPromptAsync(paths[0], allowAutoEnterSingleRoot: true).ConfigureAwait(true);
        }
        else if (_sessionController.CanMutateOpenArchive && _engine is not null && _sessionController.Archive is { } archive)
        {
            if (_sessionController.ArchiveCodePage != 0)
            {
                MessageDialog.Info(DialogOwner,
                    LocalizationService.T(
                        "Cmd.MutateLegacyEncodingUnsupported",
                        "当前压缩包使用自定义文件名编码打开，暂不支持直接修改；请先以“自动”编码重新打开，或解压后再修改。"),
                    LocalizationService.T("Msg.DragAppendTitle", "追加到压缩包"));
                return;
            }
            if (MessageDialog.Confirm(
                    DialogOwner,
                    LocalizationService.F("Msg.DragAppendConfirm", "是否将拖入的 {0} 个项目追加到当前压缩包？", paths.Count),
                    LocalizationService.T("Msg.DragAppendTitle", "追加到压缩包"),
                    LocalizationService.T("Common.Add", "添加")))
            {
                var needsPassword = _sessionController.NeedsPassword;
                var pwd = EnsureArchivePasswordForMutation();
                if (pwd == string.Empty && needsPassword)
                    return;
                var fmt = archive.FormatName.ToLowerInvariant();
                var archivePath = _sessionController.ArchivePath;
                var headersEncrypted = archive.HeadersEncrypted;
                // ExecuteCreateAsync releases the browsing handle only for the rewrite and reopens
                // it afterwards. Its recovery uses this password only when the rewrite succeeded;
                // after a failure the untrusted input is not written back to the session cache.
                await ExecuteCreateAsync(new CreateArchiveRequest(
                    paths, archivePath, fmt, "level=5", pwd, headersEncrypted, AppendExisting: true)).ConfigureAwait(true);
            }
        }
        else
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Msg.DragAppendUnsupported", "当前压缩包不支持直接追加（仅 7z/zip 支持；分卷、SFX 或只读压缩包不可修改），或可拖入另一个压缩包切换查看。"), "HelloZip");
        }
    }

}
