using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelloZip.Services;
using HelloZip.Core.Storage;

// Q4 (CA5392): all P/Invokes in the WPF app call Windows system DLLs; restrict the default
// DLL search path to System32.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace HelloZip;

public partial class Program : Application, IDisposable
{
    private SingleInstance? _singleInstance;

    /// <summary>Releases the single-instance mutex/pipe (also invoked from OnExit).</summary>
    public void Dispose()
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        GC.SuppressFinalize(this);
    }

    public static AppOptions Options { get; private set; } = AppOptions.Default;
    public static AppSession Session { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Only show bold focus frames during keyboard navigation (Tab/Arrows), never after mouse
        // or touch clicks on buttons, checkboxes, radio buttons, nav items, combos, or list rows.
        InputAssist.InstallKeyboardFocusVisibility();
        // Prevent WPF ComboBox hover-highlight from cascading RequestBringIntoView
        // all the way to the bottom of a scrollable dropdown (e.g. font picker).
        EventManager.RegisterClassHandler(
            typeof(ComboBoxItem),
            FrameworkElement.RequestBringIntoViewEvent,
            new RequestBringIntoViewEventHandler((sender, args) =>
            {
                if (sender is ComboBoxItem { IsMouseOver: true })
                    args.Handled = true;
            }));
        // Clear text-input focus when the user clicks blank space in any window,
        // without interfering with programmatic initial focus (e.g. NameBox.SelectAll()).
        EventManager.RegisterClassHandler(
            typeof(Window),
            UIElement.PreviewMouseDownEvent,
            new MouseButtonEventHandler(OnWindowPreviewMouseDown));
        Options = AppOptions.Parse(e.Args);

        if (Options.Error is not null)
        {
            if (Options.SelfTest)
            {
                try
                {
                    var reportDirectory = Path.GetDirectoryName(Options.SelfTestReportPath);
                    if (!string.IsNullOrEmpty(reportDirectory))
                        Directory.CreateDirectory(reportDirectory);
                    File.WriteAllText(Options.SelfTestReportPath,
                        "status=FAIL\r\n" + "option_error=" + Options.Error.Replace("\r", " ").Replace("\n", " ") + "\r\n",
                        new System.Text.UTF8Encoding(false));
                }
                catch
                {
                    // Invalid self-test arguments fail closed without touching the registry.
                }
                Shutdown(2);
                return;
            }
            MessageBox.Show(Options.Error, "HelloZip", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
            return;
        }

        string? explicitDataDirectory = null;
        if (!string.IsNullOrWhiteSpace(Options.DataDirectory))
        {
            try
            {
                explicitDataDirectory = Path.GetFullPath(Options.DataDirectory);
            }
            catch (Exception exception)
            {
                if (Options.SelfTest)
                {
                    // Automated self-tests must never block on a modal error box.
                    try
                    {
                        var reportDirectory = Path.GetDirectoryName(Options.SelfTestReportPath);
                        if (!string.IsNullOrEmpty(reportDirectory))
                            Directory.CreateDirectory(reportDirectory);
                        File.WriteAllText(Options.SelfTestReportPath,
                            "status=FAIL\r\n" + "data_dir_error=" + exception.Message.Replace("\r", " ").Replace("\n", " ") + "\r\n",
                            new System.Text.UTF8Encoding(false));
                    }
                    catch
                    {
                        // Invalid self-test arguments fail closed without touching the registry.
                    }
                }
                else
                {
                    MessageBox.Show(
                        LocalizationService.StartupText(
                            "数据目录路径无效：",
                            "Invalid data directory path: ") + exception.Message,
                        "HelloZip", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                Shutdown(2);
                return;
            }
        }

        // The portable package contains a marker file. Portable runs store their JSON
        // profile next to the executable and never open HKCU\Software\HelloZip.
        var portableMarker = Path.Combine(AppContext.BaseDirectory, "portable.mode");
        var portableDataDirectory = File.Exists(portableMarker)
            ? Path.Combine(AppContext.BaseDirectory, "data")
            : null;
        var dataDirectory = explicitDataDirectory;
        if (dataDirectory is null && !Options.SelfTest)
            dataDirectory = portableDataDirectory;
        var scopeKey = dataDirectory is null ? "registry" : dataDirectory;

        _singleInstance = new SingleInstance(!Options.SelfTest, scopeKey);
        if (!_singleInstance.IsPrimary)
        {
            if (!SingleInstance.TrySendToPrimary(e.Args, scopeKey))
            {
                MessageBox.Show(
                    LocalizationService.StartupText(
                        "无法将打开请求转交给正在运行的 HelloZip 实例。请确认该实例响应后重试。",
                        "Could not forward the request to the running HelloZip instance. Make sure it is responding and try again."),
                    "HelloZip", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
            Shutdown(0);
            return;
        }

        // Primary instance only: consume and immediately delete the shell-extension path list
        // handoff file, then validate it merged into CommandPaths (SHELL-01).
        Options = Options.ResolvePathsFile();
        if (Options.Error is not null)
        {
            if (Options.SelfTest)
            {
                try
                {
                    var reportDirectory = Path.GetDirectoryName(Options.SelfTestReportPath);
                    if (!string.IsNullOrEmpty(reportDirectory))
                        Directory.CreateDirectory(reportDirectory);
                    File.WriteAllText(Options.SelfTestReportPath,
                        "status=FAIL\r\n" + "option_error=" + Options.Error.Replace("\r", " ").Replace("\n", " ") + "\r\n",
                        new System.Text.UTF8Encoding(false));
                }
                catch
                {
                    // Invalid self-test arguments fail closed without touching the registry.
                }
                Shutdown(2);
                return;
            }
            MessageBox.Show(Options.Error, "HelloZip", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
            return;
        }

        IRegistryBackend backend;
        string? tempDataDir = null;
        PortableStorageResolution? portableResolution = null;
        if (explicitDataDirectory is null && !Options.SelfTest && portableDataDirectory is not null)
        {
            // portable.mode is present: use the normal portable profile when writable, otherwise
            // degrade gracefully to %TEMP% or read-only memory instead of failing startup.
            portableResolution = PortableStorageResolver.Resolve(AppContext.BaseDirectory);
            backend = portableResolution.Backend;
        }
        else if (dataDirectory is not null)
        {
            try
            {
                Directory.CreateDirectory(dataDirectory);
                backend = new FileRegistryBackend(Path.Combine(dataDirectory, "profile.json"));
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    LocalizationService.StartupText(
                        "无法使用数据目录：",
                        "Unable to use data directory: ") + exception.Message,
                    "HelloZip", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(2);
                return;
            }
        }
        else if (Options.SelfTest)
        {
            // Self-tests must never read or write the real user registry.
            tempDataDir = Path.Combine(Path.GetTempPath(), "HelloZip.SelfTest", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDataDir);
            backend = new FileRegistryBackend(Path.Combine(tempDataDir, "profile.json"));
        }
        else
        {
            backend = new WindowsRegistryBackend();
        }

        Session = new AppSession(backend, tempDataDir);
        // A damaged portable / --data-dir profile is protected by FileRegistryBackend: reads
        // show an empty profile but every write is refused so the original bytes are never
        // replaced. Warn the user once, before the main window appears, so the empty-looking
        // settings and password book are not mistaken for a genuinely empty profile.
        // Self-tests and non-file backends (registry / in-memory) never show this prompt.
        if (!Options.SelfTest && backend is FileRegistryBackend fileBackend && fileBackend.LoadFailed)
        {
            var reason = string.IsNullOrWhiteSpace(fileBackend.LoadFailureReason)
                ? LocalizationService.StartupText("未知原因", "Unknown error")
                : fileBackend.LoadFailureReason;
            MessageBox.Show(
                LocalizationService.StartupText(
                    "无法读取配置文件，当前显示的设置和密码本可能为空。\n\n" +
                    "配置文件：" + fileBackend.FilePath + "\n" +
                    "失败原因：" + reason + "\n\n" +
                    "为防止覆盖损坏的配置，本次运行将拒绝保存修改；原文件不会被覆盖。请修复/恢复该文件后重新启动。",
                    "Could not read the profile file. Displayed settings and password book entries may be empty.\n\n" +
                    "Profile file: " + fileBackend.FilePath + "\n" +
                    "Reason: " + reason + "\n\n" +
                    "To prevent overwriting a corrupted profile, changes will not be saved during this session and the original file remains untouched. Repair or restore the file, then restart HelloZip."),
                "HelloZip",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        if (!Options.SelfTest && Session.PasswordMigrationFailed)
        {
            // Never fail startup for a read-only/failed migration, but don't silently leave
            // legacy plaintext credentials on disk either (CORE-R03).
            MessageBox.Show(
                LocalizationService.StartupText(
                    "无法将旧版明文密码本迁移为 Windows DPAPI 保护，且旧明文值可能仍未清除。\n\n" +
                    "请检查当前配置文件/注册表写入权限，确认 PasswordBook 下的旧 Entries 值是否已移除，然后重新保存密码本。",
                    "Could not migrate the legacy plaintext password book to Windows DPAPI protection, and the old plaintext value may still remain.\n\n" +
                    "Check write permissions for the profile/registry, verify that the legacy Entries value under PasswordBook is removed, then save the password book again."),
                "HelloZip",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        if (!Options.SelfTest && Session.PasswordBook.ProtectedLoadFailed)
        {
            if (Session.PasswordBook.ProtectedReadFailed)
            {
                // The backend refused to read the book. Load() deliberately returns an empty
                // read-only list instead of falling back to legacy plaintext (fail closed);
                // the warning must say so instead of promising legacy entries.
                var reason = string.IsNullOrWhiteSpace(Session.PasswordBook.ProtectedLoadError)
                    ? LocalizationService.StartupText("未知原因", "Unknown error")
                    : Session.PasswordBook.ProtectedLoadError!;
                MessageBox.Show(
                    LocalizationService.StartupText(
                        "无法读取密码本配置。\n\n" +
                        "失败原因：" + reason + "\n\n" +
                        "本次运行以只读空列表运行，并拒绝保存对密码本的修改，以免覆盖原有数据。请修复配置访问权限后重新启动。",
                        "Could not read the password book configuration.\n\n" +
                        "Reason: " + reason + "\n\n" +
                        "This session runs with a read-only empty list and refuses to save password book changes so the existing data is never overwritten. Restore configuration access and restart HelloZip."),
                    "HelloZip",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else
            {
                // The stored protected book exists but cannot be decrypted (for example a profile
                // copied from another user/machine, or damaged data). Saves are refused for this
                // session so the unreadable ciphertext is never overwritten by an empty book.
                MessageBox.Show(
                    LocalizationService.StartupText(
                        "无法解密已保存的密码本（可能来自其他用户/计算机，或配置已损坏）。\n\n" +
                        "本次运行只显示旧版明文条目（如有），并拒绝保存对密码本的修改，以免覆盖受保护的原数据。\n" +
                        "如需重新使用密码本，请修复或删除配置中的 PasswordBook 项后重新启动。",
                        "The saved password book could not be decrypted (it may come from another user/machine, or the profile is damaged).\n\n" +
                        "This session only shows legacy plaintext entries (if any) and refuses to save password book changes so the protected data is never overwritten.\n" +
                        "Repair or remove the PasswordBook entry in the profile, then restart HelloZip to use the password book again."),
                    "HelloZip",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        Session.ApplyResources();
        ThemeService.SubscribeSystemEvents(Session);
        var mainWindow = new MainWindow(Session, Options);
        if (portableResolution is { Mode: not PortableStorageMode.Portable })
            mainWindow.ShowPortableFallbackNotice(portableResolution);
        MainWindow = mainWindow;
        if (!Options.SelfTest)
        {
            _singleInstance.ArgumentsReceived += args => Dispatcher.BeginInvoke(
                new Action(() => (MainWindow as MainWindow)?.HandleExternalArgs(args)));
        }
        if (Options.IsHeadlessCommand)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            mainWindow.EnableHeadlessMode();
            return;
        }
        if (!Options.SelfTest && Options.Command == CliCommand.None)
            mainWindow.PreloadStartupDirectory(waitMilliseconds: 250);
        mainWindow.Show();
    }

    private static void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Window window)
            return;
        if (Keyboard.FocusedElement is not (TextBoxBase or PasswordBox) &&
            Keyboard.FocusedElement is not ComboBox { IsEditable: true })
            return;
        if (e.OriginalSource is not DependencyObject source)
            return;
        if (ShouldPreserveTextFocus(source, window))
            return;

        // Move focus back to the Window (not null) so the text box loses its focused
        // style and caret immediately while Enter/Esc and window shortcuts keep working.
        var scope = FocusManager.GetFocusScope(window);
        if (scope is not null)
            FocusManager.SetFocusedElement(scope, window);
        Keyboard.Focus(window);
    }

    private static bool ShouldPreserveTextFocus(DependencyObject source, Window window)
    {
        var reachedWindow = false;
        DependencyObject? current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, window))
            {
                reachedWindow = true;
                break;
            }
            if (current is TextBoxBase or PasswordBox or ButtonBase or ComboBox or ComboBoxItem or
                ListBoxItem or TreeViewItem or TabItem or MenuItem or MenuBase or ContextMenu or
                Slider or ScrollBar or Thumb or GridSplitter or Hyperlink)
                return true;
            // Empty space inside ScrollViewer or ListBox/ListView (outside any item) should
            // still dismiss text-input focus.
            if (current is UIElement { Focusable: true } and not (ScrollViewer or ListBox))
                return true;
            current = GetParentObject(current);
        }
        // If the click came from an external popup (e.g. dropdown/context menu), do not clear focus.
        return !reachedWindow;
    }

    private static DependencyObject? GetParentObject(DependencyObject current)
    {
        if (current is Visual or Visual3D)
            return VisualTreeHelper.GetParent(current);
        if (current is ContentElement content)
            return ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content);
        return LogicalTreeHelper.GetParent(current);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeService.UnsubscribeSystemEvents();
        Session?.Dispose();
        Dispose();
        base.OnExit(e);
    }
}
