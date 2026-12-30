using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HelloZip.Core;
using HelloZip.Core.Storage;
using HelloZip.Services;
using HelloZip.Windows;

namespace HelloZip;

public partial class MainWindow
{
    private readonly List<string> _selfTestTempDirectories = new();

    private static string SelfTestTempRoot => Path.Combine(Path.GetTempPath(), "HelloZip.SelfTest");

    private string CreateSelfTestTempDirectory(string prefix)
    {
        var root = SelfTestTempRoot;
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _selfTestTempDirectories.Add(path);
        return path;
    }

    private bool TryCleanupSelfTestTempArtifacts(out string? error)
    {
        error = null;
        string? cleanupFailure = null;
        foreach (var directory in _selfTestTempDirectories)
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception exception)
            {
                cleanupFailure ??= $"{directory}: {exception.Message}";
            }
        }
        _selfTestTempDirectories.Clear();
        try
        {
            // Standalone --self-test runs also own an AppSession temp data directory.
            _session.Dispose();
            var root = SelfTestTempRoot;
            if (Directory.Exists(root))
            {
                // Only remove the parent when this process created it and it is empty.
                // A pre-existing HelloZip.SelfTest directory is user/legacy data and must stay.
                var createdByThisProcess = Directory.GetCreationTimeUtc(root) >=
                    Process.GetCurrentProcess().StartTime.ToUniversalTime();
                if (createdByThisProcess && !Directory.EnumerateFileSystemEntries(root).Any())
                    Directory.Delete(root, recursive: false);
            }
        }
        catch (Exception exception)
        {
            cleanupFailure ??= $"{SelfTestTempRoot}: {exception.Message}";
        }
        if (cleanupFailure is not null)
        {
            error = cleanupFailure;
            return false;
        }
        return true;
    }

    private void OnContentRendered(object? sender, EventArgs e)
    {
        if (!_options.SelfTest || _selfTestRunning)
            return;
        _selfTestRunning = true;
        Dispatcher.BeginInvoke(new Action(RunSelfTestAndClose), DispatcherPriority.ApplicationIdle);
    }

    private void RunSelfTestAndClose()
    {
        // The initial directory load now runs on a background thread; let it settle so the
        // regression checks start from the same populated view as before.
        WaitForUiCondition(
            () => _sessionController.Mode == ArchiveViewMode.Archive || !string.IsNullOrEmpty(_currentDirectory),
            TimeSpan.FromSeconds(15));
        var formats = _engine?.GetFormats() ?? [];
        var methods = _engine?.GetMethods() ?? [];
        var dialogsOk = CheckDialogConstruction(out var dialogError);
        var workflowOk = CheckProgressWorkflow(out var workflowError);
        var virtualDragOk = CheckVirtualDragDescriptor(out var vdoError);
        var uiFixesOk = CheckUiRegressionFixes(out var uiFixesError);
        var cancelWorkflowOk = CheckProgressCancellationWorkflow(out var cancelWorkflowError);
        var startupCommandOk = CheckStartupCommandNoReplay(out var startupCommandError);
        if (!string.IsNullOrEmpty(workflowError))
            dialogError = string.IsNullOrEmpty(dialogError) ? workflowError : dialogError + " | " + workflowError;
        if (!string.IsNullOrEmpty(vdoError))
            dialogError = string.IsNullOrEmpty(dialogError) ? vdoError : dialogError + " | " + vdoError;
        if (!string.IsNullOrEmpty(uiFixesError))
            dialogError = string.IsNullOrEmpty(dialogError) ? uiFixesError : dialogError + " | " + uiFixesError;
        if (!string.IsNullOrEmpty(cancelWorkflowError))
            dialogError = string.IsNullOrEmpty(dialogError) ? cancelWorkflowError : dialogError + " | " + cancelWorkflowError;
        if (!string.IsNullOrEmpty(startupCommandError))
            dialogError = string.IsNullOrEmpty(dialogError) ? startupCommandError : dialogError + " | " + startupCommandError;
        var passed = _engine is not null && formats.Count > 0 && methods.Count > 0 && IsVisible &&
                     dialogsOk && workflowOk && virtualDragOk && uiFixesOk && cancelWorkflowOk && startupCommandOk;
        var screenshotOk = true;
        if (passed && !string.IsNullOrWhiteSpace(_options.ScreenshotPath))
        {
            try
            {
                var screenshotDirectory = Path.GetDirectoryName(_options.ScreenshotPath);
                if (!string.IsNullOrEmpty(screenshotDirectory))
                    Directory.CreateDirectory(screenshotDirectory);
                var visual = Content as FrameworkElement ?? this;
                var w = Math.Max(1, (int)Math.Ceiling(visual.ActualWidth));
                var h = Math.Max(1, (int)Math.Ceiling(visual.ActualHeight));
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Background, null, new Rect(0, 0, w, h));
                    dc.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, w, h));
                }
                var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(dv);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(_options.ScreenshotPath);
                encoder.Save(stream);
            }
            catch
            {
                screenshotOk = false;
                passed = false;
            }
        }
        var langSwitchOk = CheckLanguageSwitchRoundtrip(out var langSwitchError);
        passed &= langSwitchOk;
        if (passed && !TryCleanupSelfTestTempArtifacts(out var tempCleanupError))
        {
            passed = false;
            dialogError = string.IsNullOrEmpty(dialogError)
                ? "Self-test temp cleanup failed: " + tempCleanupError
                : dialogError + " | Self-test temp cleanup failed: " + tempCleanupError;
        }
        var report = new StringBuilder();
        report.AppendLine("HelloZip self-test");
        report.AppendLine($"status={(passed ? "OK" : "FAIL")}");
        report.AppendLine($"window_title={Title}");
        report.AppendLine($"window_visible={IsVisible}");
        report.AppendLine($"window_width={ActualWidth:F0}");
        report.AppendLine($"window_height={ActualHeight:F0}");
        report.AppendLine($"abi={Engine.SupportedAbiVersion}");
        report.AppendLine($"backend_path={Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll")}");
        report.AppendLine($"official_backend_path={Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll")}");
        report.AppendLine($"format_count={formats.Count}");
        report.AppendLine($"method_count={methods.Count}");
        report.AppendLine("format_names=" + string.Join(",", formats.Select(f => f.Name)));
        report.AppendLine("method_names=" + string.Join(",", methods.Select(m => m.Name)));
        report.AppendLine($"ui_mode={_sessionController.Mode}");
        report.AppendLine($"file_count={_viewItems.Count}");
        report.AppendLine($"archive_format={_sessionController.Archive?.FormatName ?? string.Empty}");
        report.AppendLine($"archive_entry_count={_sessionController.ArchiveEntries.Count}");
        report.AppendLine($"settings_font={_session.Settings.FontFamily}");
        var resolvedReportFont = FontHelper.Resolve(_session.Settings.FontFamily, _session.Settings.FontSizeTenths * 96.0 / 720.0);
        report.AppendLine("font_fallback_chain=" + string.Join(" > ", resolvedReportFont.FallbackFamilies));
        report.AppendLine($"settings_size_tenths={_session.Settings.FontSizeTenths}");
        report.AppendLine($"backend_kind={_session.Backend.GetType().Name}");
        report.AppendLine($"dialogs_ok={dialogsOk}");
        report.AppendLine($"workflow_ok={workflowOk}");
        report.AppendLine($"virtual_drag_ok={virtualDragOk}");
        report.AppendLine($"ui_fixes_ok={uiFixesOk}");
        report.AppendLine($"cancel_workflow_ok={cancelWorkflowOk}");
        report.AppendLine($"startup_command_ok={startupCommandOk}");
        report.AppendLine($"language_switch_ok={langSwitchOk}");
        if (langSwitchError is not null)
            report.AppendLine("language_switch_error=" + langSwitchError.Replace("\r", " ").Replace("\n", " "));
        report.AppendLine($"locale_active={_session.Localization.ActiveLocale}");
        report.AppendLine($"screenshot_ok={screenshotOk}");
        if (dialogError is not null)
            report.AppendLine("dialog_error=" + dialogError.Replace("\r", " ").Replace("\n", " "));
        if (_engine is null)
            report.AppendLine("load_error=" + _session.EngineError);
        try
        {
            var directory = Path.GetDirectoryName(_options.SelfTestReportPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(
                _options.SelfTestReportPath,
                report.ToString(),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            passed = false;
        }
        if (!passed)
            Console.Error.WriteLine("HelloZip self-test temp evidence preserved at: " + SelfTestTempRoot);
        Application.Current.Shutdown(passed ? 0 : 1);
    }

    private bool CheckLanguageSwitchRoundtrip(out string? error)
    {
        var originalSettings = _session.Settings.Clone();
        SettingsWindow? window = null;
        try
        {
            window = new SettingsWindow(this, _session);
            // Drive the real LanguageCombo selection through Auto -> en -> zh-Hans -> Auto -> en -> original
            // and verify the ComboBox never snaps back to the previous language during synchronous SettingsChanged.
            string[] sequence = ["", "en", "zh-Hans", "", "en", originalSettings.Language];
            foreach (var code in sequence)
            {
                window.SelectLanguageForTest(code);
                var expectedLocale = LocalizationService.ResolveUiLocale(code);
                if (!string.Equals(_session.Settings.Language, code, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"Session language mismatch after selecting '{code}': got '{_session.Settings.Language}'";
                    return false;
                }
                if (!string.Equals(window.SelectedLanguageValue, code, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"LanguageCombo snapped back after selecting '{code}': got '{window.SelectedLanguageValue}'";
                    return false;
                }
                if (!string.Equals(_session.Localization.ActiveLocale, expectedLocale, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"Active locale mismatch after selecting '{code}': expected '{expectedLocale}', got '{_session.Localization.ActiveLocale}'";
                    return false;
                }
                var expectedAutoLabel = string.Equals(expectedLocale, "en", StringComparison.OrdinalIgnoreCase)
                    ? "Follow system"
                    : "跟随系统";
                if (!string.Equals(window.SelectedFollowSystemLabel, expectedAutoLabel, StringComparison.Ordinal))
                {
                    error = $"Auto label mismatch for locale '{expectedLocale}': expected '{expectedAutoLabel}', got '{window.SelectedFollowSystemLabel}'";
                    return false;
                }
            }
            // Toggling another setting right after switching language must not revert Language.
            window.SelectLanguageForTest("en");
            var beforeToggle = _session.Settings.CascadedExplorerMenu;
            window.CascadedExplorerMenuCheck.IsChecked = !beforeToggle;
            if (!string.Equals(_session.Settings.Language, "en", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(window.SelectedLanguageValue, "en", StringComparison.OrdinalIgnoreCase))
            {
                error = $"Toggling another setting reverted Language: session='{_session.Settings.Language}', combo='{window.SelectedLanguageValue}'";
                return false;
            }
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.ToString();
            return false;
        }
        finally
        {
            window?.Close();
            _session.PersistSettings(originalSettings);
        }
    }

    private bool CheckDialogConstruction(out string? error)
    {
        var windows = new List<Window>();
        try
        {
            windows.Add(new CreateArchiveWindow(this, _session, [AppContext.BaseDirectory]));
            windows.Add(new ExtractWindow(this, _session, Path.Combine(AppContext.BaseDirectory, "demo.7z"), null, true, "demo-password"));
            windows.Add(new PasswordBookWindow(this, _session));
            windows.Add(new PasswordEntryDialog(this, "编辑密码", "示例密码", "demo-password"));
            windows.Add(new HashWindow(this));
            windows.Add(new ArchiveInfoWindow(this, "demo.7z", "7z", 1, 1, 0, 1, 1, false, false, 0));
            windows.Add(new SettingsWindow(this, _session));
            windows.Add(new AdvancedOptionsWindow(this, "7z", true, new AdvancedCompressOptions()));
            windows.Add(new SmartExtractStrategyWindow(this, 0, 1, false));
            windows.Add(new SplitWindow(this, Path.Combine(AppContext.BaseDirectory, "demo.7z"), false));
            windows.Add(new OverwriteWindow(this, new HelloZip.Core.OverwriteContext(Path.Combine(AppContext.BaseDirectory, "demo.txt"), 1024, DateTime.UtcNow.ToFileTimeUtc(), 2048, DateTime.UtcNow.ToFileTimeUtc()), 1));
            windows.Add(new ProgressWindow(this, "检查", "检查对话框", _ => Task.CompletedTask));
            windows.Add(new OperationCompleteDialog(
                this,
                new OperationCompleteOptions(
                    LocalizationService.T("Cmd.CompressDoneTitle", "压缩完成"),
                    Path.Combine(AppContext.BaseDirectory, "demo.7z"),
                    LocalizationService.F("Cmd.CompressSummaryCounts", "{0} 个文件夹，{1} 个文件已压缩", 2, 12),
                    LocalizationService.F("Cmd.CompressSizeFmt", "压缩包大小：{0}", "1.5 MB"),
                    DeleteButtonText: LocalizationService.T("Cmd.DeleteSourcesBtn", "删除源文件"),
                    OnDelete: () => new OperationDeleteResult(Succeeded: true, DeletedCount: 1, RemainingCount: 0),
                    HashTargetPath: typeof(MainWindow).Assembly.Location,
                    HashButtonText: LocalizationService.T("Cmd.CompressHashBtn", "压缩包哈希"))));
            if (!string.IsNullOrWhiteSpace(_options.ScreenshotPath))
            {
                foreach (var window in windows)
                {
                    var previewName = window switch
                    {
                        CreateArchiveWindow => "dialog-create",
                        ExtractWindow => "dialog-extract",
                        PasswordBookWindow => "dialog-passwordbook",
                        PasswordEntryDialog => "dialog-passwordentry",
                        HashWindow => "dialog-hash",
                        SettingsWindow => "dialog-settings",
                        ArchiveInfoWindow => "dialog-info",
                        AdvancedOptionsWindow => "dialog-advanced",
                        SmartExtractStrategyWindow => "dialog-smartextract",
                        SplitWindow => "dialog-split",
                        OverwriteWindow => "dialog-overwrite",
                        OperationCompleteDialog => "dialog-complete",
                        _ => null,
                    };
                    if (window is SettingsWindow settingsWindow)
                    {
                        for (var tab = 0; tab < 7; tab++)
                        {
                            settingsWindow.SelectSection(tab);
                            CaptureWindowPreview(settingsWindow, $"settings-tab-{tab}", closeAfter: tab == 6);
                        }
                    }
                    else if (previewName is not null)
                    {
                        CaptureWindowPreview(window, previewName);
                    }
                }
            }
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.ToString();
            return false;
        }
        finally
        {
            foreach (var window in windows)
            {
                try
                {
                    window.Close();
                }
                catch
                {
                    // Construction check only; never mask the primary result.
                }
            }
        }
    }

    private void CaptureWindowPreview(Window window, string previewName, bool closeAfter = true)
    {
        try
        {
            var directory = Path.GetDirectoryName(_options.ScreenshotPath!);
            if (string.IsNullOrEmpty(directory))
                return;
            Directory.CreateDirectory(directory);
            if (!window.IsVisible)
            {
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -20000;
                window.Top = -20000;
                WindowAppearanceHelper.SetSkipPositionClamp(window, true);
                window.Show();
            }
            window.UpdateLayout();
            var visual = window.Content as FrameworkElement ?? window;
            var w = Math.Max(1, (int)Math.Ceiling(visual.ActualWidth));
            var h = Math.Max(1, (int)Math.Ceiling(visual.ActualHeight));
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, w, h));
            }
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(dv);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(directory, previewName + ".png"));
            encoder.Save(stream);
            if (closeAfter)
                window.Close();
        }
        catch
        {
            if (closeAfter)
            {
                try
                {
                    window.Close();
                }
                catch
                {
                    // best effort preview
                }
            }
        }
    }

    private bool CheckProgressWorkflow(out string? error)
    {
        var temp = CreateSelfTestTempDirectory("workflow");
        try
        {
            if (_engine is null)
            {
                error = "Engine is not available for workflow self-test.";
                return false;
            }
            var input = Path.Combine(temp, "sample.txt");
            var content = "HelloZip WPF progress workflow self-test\n中文内容与 ZSTD\n" + string.Concat(Enumerable.Repeat("progress-data-0123456789\n", 2000));
            File.WriteAllText(input, content, new UTF8Encoding(false));
            var archivePath = Path.Combine(temp, "sample.7z");
            var extractDir = Path.Combine(temp, "out");
            var progressCalls = 0;
            var engine = _engine;
            var dialog = new ProgressWindow(
                this, "自检", "正在验证进度窗口、ZSTD 创建与解压流程",
                ctx =>
                {
                    engine.CreateArchive([input], archivePath, "7z", new CreateArchiveOptions
                    {
                        Options = "method=ZSTD;level=3",
                        Control = ctx.Control,
                        Progress = progress =>
                        {
                            progressCalls++;
                            ctx.Report(progress);
                        },
                    });
                    return Task.CompletedTask;
                });
            if (!dialog.Run())
                throw new Exception("ProgressWindow returned failure: " + (dialog.ErrorMessage ?? "cancelled"));
            using (var archive = engine.OpenArchive(archivePath))
            {
                archive.Test();
                archive.Extract(extractDir);
            }
            var extracted = Path.Combine(extractDir, "sample.txt");
            if (!File.Exists(extracted) || File.ReadAllText(extracted) != content)
                throw new Exception("Workflow self-test extracted content mismatch.");
            if (progressCalls <= 0)
                throw new Exception("Progress callback was not observed in workflow self-test.");
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.ToString();
            return false;
        }
    }

    private static bool CheckVirtualDragDescriptor(out string? error)
    {
        try
        {
            var payload = Encoding.UTF8.GetBytes("virtual-drag-payload");
            var directory = new VirtualFileItem("demo", 0UL, DateTime.UtcNow, static () => Stream.Null, IsDirectory: true);
            var item = new VirtualFileItem("demo\\说明.txt", (ulong)payload.Length, DateTime.UtcNow, () => new MemoryStream(payload));
            var desc = VirtualFileDataObject.BuildFileGroupDescriptor([directory, item]);
            if (desc.Length != 4 + 592 * 2)
                throw new Exception($"Unexpected FILEGROUPDESCRIPTORW size: {desc.Length}");
            if (BitConverter.ToUInt32(desc, 0) != 2u)
                throw new Exception("Expected cItems == 2");
            var directoryFlags = BitConverter.ToUInt32(desc, 4);
            if ((directoryFlags & 0x40u) != 0)
                throw new Exception("Directory descriptor must not advertise FD_FILESIZE");
            if (BitConverter.ToUInt32(desc, 4 + 36) != 0x10u)
                throw new Exception("Directory descriptor must carry FILE_ATTRIBUTE_DIRECTORY");
            var fileOffset = 4 + 592;
            if (BitConverter.ToUInt32(desc, fileOffset + 36) != 0x80u)
                throw new Exception("File descriptor must carry FILE_ATTRIBUTE_NORMAL");
            if (BitConverter.ToUInt32(desc, fileOffset + 68) != (uint)payload.Length)
                throw new Exception("Unexpected nFileSizeLow");
            var directoryName = Encoding.Unicode.GetString(desc, 4 + 72, "demo".Length * 2);
            if (!string.Equals(directoryName, "demo", StringComparison.Ordinal))
                throw new Exception($"Unexpected virtual directory name: '{directoryName}'");
            var name = Encoding.Unicode.GetString(desc, fileOffset + 72, "demo\\说明.txt".Length * 2);
            if (!string.Equals(name, "demo\\说明.txt", StringComparison.Ordinal))
                throw new Exception($"Unexpected virtual filename: '{name}'");
            var vdo = new VirtualFileDataObject([directory, item]);
            if (vdo.ItemCount != 2)
                throw new Exception("VirtualFileDataObject item count mismatch");
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private bool CheckUiRegressionFixes(out string? error)
    {
        try
        {
            // 1. Font-weight dropdown: concise unique labels, never record debug strings.
            foreach (var family in new[] { "Segoe UI", "Microsoft YaHei UI", "HarmonyOS Sans SC" })
            {
                var choices = FontHelper.EnumerateWeights(family);
                if (choices.Count == 0 || choices.Count > 10)
                    throw new Exception($"Unexpected font weight count for {family}: {choices.Count}");
                var labels = new HashSet<string>(StringComparer.Ordinal);
                foreach (var choice in choices)
                {
                    if (choice.ToString() != choice.Label || choice.Label.Contains('{') || !labels.Add(choice.Label))
                        throw new Exception($"Font weight label is not concise/unique: {choice}");
                }
            }

            // 2. The custom DPI-aware cursor must actually be installed as a window resource.
            if (TryFindResource(DpiResizeCursor.ResourceKey) is not System.Windows.Input.Cursor)
                throw new Exception("DPI-aware column resize cursor resource is missing.");

            // 3. File-size unit dropdown shows only the concise international symbols.
            if (!SettingsWindow.FileSizeUnitChoices.Select(c => c.Label).SequenceEqual(["B", "KB", "MB", "GB"]))
                throw new Exception("File-size unit labels must be exactly B, KB, MB, GB.");

            // 4. Selecting any folder must never start folder-size aggregation.
            if (SelectionSizeSummary.CanAggregate(containsSelectedFolder: true) ||
                SelectionSizeSummary.Format(true, 123456789UL, 1) != SelectionSizeSummary.NotCalculatedText)
                throw new Exception("Folder selection must skip size aggregation and display the explicit dash.");

            // 5. One back gesture (raw XButton + synthesized mouse APPCOMMAND) moves exactly one level.
            var original = _currentDirectory;
            var root = CreateSelfTestTempDirectory("nav");
            try
            {
                var levelA = Path.Combine(root, "a");
                var levelB = Path.Combine(levelA, "b");
                var levelC = Path.Combine(levelB, "c");
                Directory.CreateDirectory(levelC);
                _navigation.ClearBackForward();
                WaitForUiTask(LoadFileSystemAsync(levelA));
                WaitForUiTask(LoadFileSystemAsync(levelB));
                WaitForUiTask(LoadFileSystemAsync(levelC));
                var handled = false;
                WndProcHook(IntPtr.Zero, WmXButtonDown, new IntPtr(0x00010000), IntPtr.Zero, ref handled);
                WndProcHook(IntPtr.Zero, WmAppCommand, IntPtr.Zero, new IntPtr(0x80010000), ref handled);
                WndProcHook(IntPtr.Zero, WmXButtonUp, new IntPtr(0x00010000), IntPtr.Zero, ref handled);
                WaitForUiCondition(() => string.Equals(_currentDirectory, levelB, StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(10));
                if (!string.Equals(_currentDirectory, levelB, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"Back gesture moved to '{_currentDirectory}' instead of one level up '{levelB}'.");
            }
            finally
            {
                _navigation.ClearBackForward();
                if (!string.IsNullOrEmpty(original) && Directory.Exists(original))
                    WaitForUiTask(LoadFileSystemAsync(original));
            }
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Pumps the WPF dispatcher until an asynchronous UI operation completes. Used by the
    /// synchronous self-test checks that navigate through the async directory loader.
    /// </summary>
    private static void WaitForUiTask(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    /// <summary>Pumps the dispatcher until <paramref name="condition"/> is true or the timeout elapses.</summary>
    private static void WaitForUiCondition(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(10),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private bool CheckProgressCancellationWorkflow(out string? error)
    {
        try
        {
            var dialog = new ProgressWindow(this, "自检取消", "验证进度窗口把正常返回的取消状态识别为已取消",
                ctx =>
                {
                    ctx.Control.Cancel();
                    return Task.CompletedTask;
                });
            var result = dialog.Run();
            if (result || dialog.Succeeded || !dialog.WasCancelled || dialog.ErrorMessage is not null)
                throw new Exception($"ProgressWindow cancellation state is wrong (result={result}, succeeded={dialog.Succeeded}, cancelled={dialog.WasCancelled}, error={dialog.ErrorMessage}).");
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Regression probe for R2-04: a headless primary that is later shown by a secondary "[]"
    /// activation must initialize its interactive UI and load a directory without scheduling the
    /// original startup command a second time. The command used for the probe targets a missing
    /// file, so even a regressed replay would return without opening a modal dialog.
    /// </summary>
    private bool CheckStartupCommandNoReplay(out string? error)
    {
        MainWindow? freshProbe = null;
        MainWindow? headlessProbe = null;
        try
        {
            var missingArchive = Path.Combine(
                Path.GetTempPath(), "HelloZip.SelfTest", "missing-" + Guid.NewGuid().ToString("N") + ".zip");
            var commandOptions = AppOptions.Parse(["--test", "--", missingArchive]);
            if (!commandOptions.IsHeadlessCommand || commandOptions.Command != CliCommand.Test)
                throw new Exception("self-test probe options are not a headless command.");

            // A fresh window with a command consumes its startup command exactly once.
            freshProbe = new MainWindow(_session, commandOptions);
            if (!freshProbe.TryConsumeStartupCommand())
                throw new Exception("a fresh command window must schedule its startup command once.");
            if (freshProbe.TryConsumeStartupCommand())
                throw new Exception("the startup command must never be consumed twice.");

            // Mimic a headless primary (EnableHeadlessMode marks the command as consumed) that is
            // later shown by a secondary "[]" activation.
            headlessProbe = new MainWindow(_session, commandOptions);
            headlessProbe.MarkStartupCommandConsumedForHeadless();
            headlessProbe.EnsureShownForInteractive();
            // Let the queued Loaded handler and any (regressed) ApplicationIdle command run.
            Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            if (!headlessProbe.IsVisible || !headlessProbe.StartupHandled)
                throw new Exception("secondary activation must show the window and run its Loaded initialization.");
            if (!headlessProbe.StartupCommandConsumed)
                throw new Exception("the startup command must stay consumed after the interactive show.");
            if (headlessProbe.StartupCommandScheduledCount != 0)
                throw new Exception("the original headless command was scheduled again after a secondary activation.");
            if (headlessProbe.TryConsumeStartupCommand())
                throw new Exception("startup command replay was allowed after a headless start.");
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
        finally
        {
            try { freshProbe?.Close(); freshProbe?.Dispose(); } catch { }
            try { headlessProbe?.Close(); headlessProbe?.Dispose(); } catch { }
        }
    }
}
