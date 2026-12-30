using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core;
using HelloZip.Core.Interop;
using HelloZip.Core.Utilities;
using Microsoft.Win32;
using Hz = HelloZip.Core;
using ViewMode = HelloZip.Services.ArchiveViewMode;

namespace HelloZip;

public partial class MainWindow
{
    public void HandleExternalArgs(string[] args)
    {
        if (args is null)
            return;
        if (!_startupSettled)
        {
            // Startup has not finished its initial view yet (first Loaded / headless startup
            // command scheduling). Running a forwarded request now would be overwritten by that
            // initial load, so queue it and drain once startup is settled.
            if (_pendingExternalArgs.Count < 64)
                _pendingExternalArgs.Enqueue(args);
            return;
        }
        ProcessExternalArgs(args);
    }

    private void ProcessExternalArgs(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                // Secondary launch without arguments only asks the primary instance to surface.
                EnsureShownForInteractive();
                return;
            }
            var options = AppOptions.Parse(args);
            if (options.SelfTest)
                return;
            options = options.ResolvePathsFile();
            if (options.Error is not null)
            {
                MessageDialog.Error(DialogOwner, options.Error, "HelloZip");
                return;
            }
            if (options.IsHeadlessCommand)
            {
                _ = RunHeadlessCommandAsync(options);
                return;
            }
            EnsureShownForInteractive();
            if (options.Command != CliCommand.None)
                // A forwarded open request comes from a second launch the user already made,
                // so wait for the current operation instead of dropping it with a busy notice.
                _ = ExecuteWhenIdleAsync(() => RunCliCommandAsync(options));
        }
        catch (Exception exception)
        {
            // Arguments forwarded from a second launch are untrusted input: a malformed request
            // must never escape the dispatcher callback and take down the UI thread (HZ-22).
            try
            {
                MessageDialog.Error(
                    DialogOwner,
                    LocalizationService.F("Msg.ExternalArgsFailed", "无法处理转交的启动参数：{0}", exception.Message),
                    "HelloZip");
            }
            catch
            {
                // The main window may already be closing.
            }
        }
    }

    private async Task RunHeadlessCommandAsync(AppOptions commandOptions)
    {
        _activeHeadlessCommands++;
        try
        {
            // A forwarded one-shot command cannot be retried by the user: queue it behind an
            // operation that is still finishing instead of dropping it with a busy notice.
            await ExecuteWhenIdleAsync(async () =>
            {
                _externalActionDepth++;
                try { await RunCliCommandAsync(commandOptions); }
                finally { _externalActionDepth--; }
            });
        }
        finally
        {
            _activeHeadlessCommands--;
            if (_activeHeadlessCommands == 0 && _showWhenIdleRequested)
            {
                _showWhenIdleRequested = false;
                EnsureShownForInteractive();
            }
            else if (_headlessMode && _activeHeadlessCommands == 0 && !IsUiActive)
            {
                Application.Current.Shutdown();
            }
        }
    }

    private async Task RunStartupCommandAsync()
        // The launch command is a one-shot request: if the user already started another
        // operation before the idle callback runs, queue it instead of showing a busy notice.
        => await ExecuteWhenIdleAsync(() => RunCliCommandAsync(_options));

    private async Task RunCliCommandAsync(AppOptions commandOptions)
    {
        var paths = commandOptions.CommandPaths;
        if (commandOptions.Command == CliCommand.None || paths.Count == 0)
            return;
        try
        {
            switch (commandOptions.Command)
            {
                case CliCommand.Open:
                    var path = Path.GetFullPath(paths[0]);
                    if (Directory.Exists(path))
                        await LoadFileSystemAsync(path).ConfigureAwait(true);
                    else if (File.Exists(path) && ArchiveTypes.IsArchiveFileName(path))
                    {
                        var shiftHeld = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) != 0;
                        if (_session.Settings.ExtractOnOpen && !shiftHeld)
                            await ExecuteSmartExtractAsync([path], promptFolder: false);
                        else
                            await OpenArchiveWithPromptAsync(path).ConfigureAwait(true);
                    }
                    else if (File.Exists(path))
                    {
                        await LoadFileSystemAsync(Path.GetDirectoryName(path) ?? Environment.CurrentDirectory).ConfigureAwait(true);
                        SelectFileByName(Path.GetFileName(path));
                    }
                    break;
                case CliCommand.Compress:
                    await AddToArchivePathsAsync(paths.Select(Path.GetFullPath).ToList());
                    break;
                case CliCommand.Extract:
                    if (File.Exists(paths[0]) && await OpenArchiveWithPromptAsync(Path.GetFullPath(paths[0])).ConfigureAwait(true))
                        await ShowExtractWindowForCurrentArchiveAsync();
                    break;
                case CliCommand.SmartExtract:
                    await ExecuteSmartExtractAsync(paths.Select(Path.GetFullPath).ToList(), promptFolder: false);
                    break;
                case CliCommand.SmartExtractToFolder:
                    await ExecuteSmartExtractAsync(paths.Select(Path.GetFullPath).ToList(), promptFolder: true);
                    break;
                case CliCommand.Test:
                    foreach (var rawTestPath in paths)
                    {
                        var testPath = Path.GetFullPath(rawTestPath);
                        if (File.Exists(testPath) && await OpenArchiveWithPromptAsync(testPath).ConfigureAwait(true))
                            await RunArchiveTestAsync(_sessionController.ArchivePath, _sessionController.ArchivePassword);
                    }
                    break;
                case CliCommand.Hash:
                    new HashWindow(DialogOwner, Path.GetFullPath(paths[0])).ShowDialog();
                    break;
            }
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, exception.Message, "HelloZip");
        }
    }

    internal void SelectFileByName(string name)
    {
        var match = _viewItems.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return;
        FileList.SelectedItems.Clear();
        FileList.SelectedItem = match;
        if (FileList.ItemContainerGenerator.ContainerFromItem(match) is ListViewItem container)
            container.BringIntoView();
    }

    /// <summary>Test seam: selects several named visible rows at once without showing the window.</summary>
    internal void SelectFilesByName(params string[] names)
    {
        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        FileList.SelectedItems.Clear();
        foreach (var item in _viewItems)
        {
            if (wanted.Contains(item.Name))
                FileList.SelectedItems.Add(item);
        }
        UpdateSelectionStatus();
        UpdateCommandAvailability();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
        => _ = ExecuteSafeAsync(AddSelectedToArchiveAsync, LocalizationService.T("Toolbar.Add", "压缩"));

    private async Task AddSelectedToArchiveAsync()
    {
        if (_sessionController.Mode != ViewMode.FileSystem)
            return;
        var selected = SelectedItems();
        var paths = selected.Count > 0
            ? selected.Select(item => item.FullPath).ToList()
            : (Directory.GetParent(_currentDirectory) is null ? [] : new List<string> { _currentDirectory });
        if (paths.Count == 0)
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.AddSelectFirst", "请先选择要压缩的文件或文件夹。"), LocalizationService.T("Toolbar.Add", "压缩"));
            return;
        }
        await AddToArchivePathsAsync(paths);
    }

    private async Task AddToArchivePathsAsync(IReadOnlyList<string> paths)
    {
        if (_engine is null)
        {
            MessageDialog.Error(DialogOwner, _session.EngineError ?? LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"), LocalizationService.T("Toolbar.Add", "压缩"));
            return;
        }
        if (paths.Count == 0 || paths.Any(path => !File.Exists(path) && !Directory.Exists(path)))
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Cmd.InputMissing", "部分输入路径不存在。"), LocalizationService.T("Toolbar.Add", "压缩"));
            return;
        }
        var dialog = new CreateArchiveWindow(DialogOwner, _session, paths);
        if (dialog.ShowDialog() != true || dialog.Request is not { } request)
            return;
        await ExecuteCreateAsync(request);
    }

    internal async Task ExecuteCreateAsync(CreateArchiveRequest request)
    {
        if (_engine is null)
            return;
        // Appending to an existing archive never recycles its inputs; normalise the request
        // before any branch below can look at DeleteAfterToRecycleBin.
        if (request.AppendExisting && request.DeleteAfterToRecycleBin)
            request = request with { DeleteAfterToRecycleBin = false };
        if (request.CompressIndividually)
        {
            await ExecuteCreateIndividuallyAsync(request);
            return;
        }
        // Hard safety gate for "delete source after compression": recycling a source is only
        // allowed when the produced archive lies outside every input file/directory tree.
        // If the output equals an input or sits inside an input folder (for example
        // D:\backup -> D:\backup\backup.7z), recycling would destroy the archive just created,
        // so deletion is skipped and the user is told about it.
        string? deleteAfterBlockedMessage = null;
        if (request.DeleteAfterToRecycleBin)
        {
            foreach (var inputPath in request.InputPaths)
            {
                if (DeleteSourcePolicy.IsOutputInsideInput(inputPath, request.OutputArchivePath))
                {
                    deleteAfterBlockedMessage = LocalizationService.T(
                        "Cmd.DeleteSourceSkippedInside",
                        "已跳过“压缩后删除源文件”：输出压缩包位于选中的源文件/文件夹内（或与源文件相同），删除源会把刚生成的压缩包一并删除，因此所有源文件均已保留。");
                    request = request with { DeleteAfterToRecycleBin = false };
                    break;
                }
            }
        }
        // Windows cannot replace the archive file while our browsing handle is open.
        // Release it just for the rewrite, then always reopen below (success, failure or cancel).
        // Replacing or appending an existing archive that lives inside one of its own directory
        // inputs would read the old archive back into the new one for every container format,
        // not only TAR-wrapped streams. Reject before touching the browsing handle or sources.
        if ((request.AppendExisting ||
             DeleteSourcePolicy.ArchiveOutputExists(request.OutputArchivePath, request.CreateSfx, request.Options)) &&
            ArchiveWorkflowHelper.IsOutputInsideInputTree(request.OutputArchivePath, request.InputPaths))
        {
            MessageDialog.Error(
                DialogOwner,
                LocalizationService.F(
                    "Cmd.OutputInsideInput",
                    "输出压缩包“{0}”已存在且位于待压缩的输入目录内，覆盖或追加会把旧压缩包包含进新压缩包。\n请将输出位置移到输入目录之外，或先移除旧文件。",
                    request.OutputArchivePath),
                LocalizationService.T("Create.Title", "新建压缩包"));
            return;
        }
        // Windows cannot replace the archive file while our browsing handle is open.
        // Release it just for the rewrite (append OR confirmed overwrite of the archive that is
        // currently open), then always reopen below (success, failure or cancel).
        var targetsOpenArchive = _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null &&
            string.Equals(_sessionController.ArchivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase);
        if (targetsOpenArchive && request.AppendExisting && _sessionController.ArchiveCodePage != 0)
        {
            MessageDialog.Info(
                DialogOwner,
                LocalizationService.T(
                    "Cmd.MutateLegacyEncodingUnsupported",
                    "当前压缩包使用自定义文件名编码打开，暂不支持直接修改；请先以“自动”编码重新打开，或解压后再修改。"),
                LocalizationService.T("Create.Title", "新建压缩包"));
            return;
        }
        // Captured before ReleaseLiveArchiveForRewrite clears the live handle. A failure must
        // never write a newly prompted/new-archive password into the old archive's session;
        // only this known-good value (or a successful rewrite) may be reused.
        var previousArchivePassword = _sessionController.ArchivePassword;
        var previousArchiveNeedsPassword = _sessionController.NeedsPassword;
        var previousArchiveCodePage = _sessionController.ArchiveCodePage;
        async Task RecoverArchiveAfterRewriteAsync(bool rewriteSucceeded, bool credentialFailure = false)
        {
            if (_sessionController.Mode != ViewMode.Archive || _sessionController.Archive is not null ||
                !string.Equals(_sessionController.ArchivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase))
                return;
            var reopenPassword = ArchiveSessionController.SelectPasswordForReopenAfterMutation(
                rewriteSucceeded, request.Password, previousArchivePassword, credentialFailure);
            var reopenCodePage = ArchiveSessionController.SelectCodePageForReopenAfterRewrite(
                rewriteSucceeded, request.AppendExisting, previousArchiveCodePage);
            if (!await OpenArchiveWithPromptAsync(request.OutputArchivePath, reopenPassword, promptOnFailure: false, codePage: reopenCodePage).ConfigureAwait(true))
                await LoadFileSystemAsync(Path.GetDirectoryName(request.OutputArchivePath) ?? _currentDirectory).ConfigureAwait(true);
        }
        var overwrite = false;
        // Volume creation produces only "<output>.001/.002/…" (never the base path). Use the
        // volume/SFX-aware existence check so an existing first volume is recognised instead of
        // being mistaken for a missing archive or an overwritable base file.
        if (DeleteSourcePolicy.ArchiveOutputExists(request.OutputArchivePath, request.CreateSfx, request.Options) && !request.AppendExisting)
        {
            if (DeleteSourcePolicy.OptionsContainVolume(request.Options))
            {
                MessageDialog.Error(
                    DialogOwner,
                    LocalizationService.T(
                        "Cmd.VolumeTargetExists",
                        "分卷创建要求目标压缩包尚不存在（已存在同名分卷文件，例如 .001）。请先移走或重命名已有分卷，或更改输出名称/位置。"),
                    LocalizationService.T("Create.Title", "新建压缩包"));
                return;
            }
            overwrite = MessageDialog.Confirm(
                DialogOwner,
                LocalizationService.F(
                    "Cmd.ConfirmReplaceArchive",
                    "目标文件“{0}”已存在。\n替换会保留原压缩包，直到新压缩包完整写入成功后才会生效。",
                    Path.GetFileName(request.OutputArchivePath)),
                LocalizationService.T("Create.Title", "新建压缩包"),
                LocalizationService.T("Common.Replace", "替换"));
            if (!overwrite)
                return;
        }
        if (targetsOpenArchive && (request.AppendExisting || overwrite))
            _sessionController.ReleaseLiveArchiveForRewrite();
        var options = request.Options +
            (request.AppendExisting ? ";append=1" : overwrite ? ";overwrite=1" : string.Empty);
        var engine = _engine;
        // Use a short random leaf in the output directory instead of appending a long suffix
        // to the final name, so near-MAX_PATH output names can still build an SFX.
        var tempSfxSource = request.CreateSfx
            ? Path.Combine(
                Path.GetDirectoryName(request.OutputArchivePath) ?? ".",
                $".hz-sfx-src-{Environment.ProcessId}-{Guid.NewGuid():N}.7z")
            : null;
        var archiveTarget = tempSfxSource ?? request.OutputArchivePath;
        var inputFolderCount = 0;
        var inputFileCount = 0;
        var excludedFileCount = 0;
        var dialog = CreateEngineProgressWindow(
            DialogOwner,
            LocalizationService.T("Cmd.CompressingTitle", "正在压缩"),
            LocalizationService.F(
                "Cmd.CompressingDesc",
                "正在创建 {0}{1} 压缩包：{2}",
                request.CreateSfx ? LocalizationService.T("Cmd.SfxTag", "SFX 自解压 ") : string.Empty,
                request.FormatName,
                request.OutputArchivePath),
            ctx =>
            {
                var wrapWithTar = request.WrapWithTar && ArchiveOptionBuilder.IsStreamFormat(request.FormatName);
                if (wrapWithTar)
                    ctx.SetStatus(LocalizationService.T("Cmd.PackingTar", "正在打包为 TAR…"));
                try
                {
                    using var exclusionPlan = CompressionExclusionRules.Prepare(
                        request.InputPaths,
                        _session.Settings.ExcludeThumbsDbOnCompress,
                        _session.Settings.CompressExcludePatterns,
                        Path.GetDirectoryName(request.OutputArchivePath) ?? Path.GetTempPath(),
                        () => ctx.Control.IsCancellationRequested,
                        preferredWorkFolder: ResolveConfiguredWorkFolder());
                    excludedFileCount = exclusionPlan.ExcludedFileCount;
                    if (exclusionPlan.AllExcluded)
                        throw new InvalidOperationException(LocalizationService.T(
                            "Cmd.CompressAllExcluded",
                            "所有待压缩项目均被排除规则过滤，未创建空压缩包。"));
                    var effectiveInputs = exclusionPlan.EffectiveInputs;
                    (inputFolderCount, inputFileCount) = FileTreeStats.Count(effectiveInputs, ctx.Control);
                    ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                        engine,
                        effectiveInputs,
                        request.OutputArchivePath,
                        wrapWithTar,
                        Path.GetDirectoryName(request.OutputArchivePath) ?? Path.GetTempPath(),
                        actualInputs =>
                        {
                            ctx.SetStatus(LocalizationService.T("Cmd.ReadingAndCompressing", "正在读取并压缩…"));
                            engine.CreateArchive(
                                actualInputs,
                                archiveTarget,
                                request.FormatName,
                                new CreateArchiveOptions
                                {
                                    Options = options,
                                    Password = request.Password,
                                    EncryptHeaders = request.EncryptHeaders,
                                    Control = ctx.Control,
                                    Progress = progress => ctx.Report(progress),
                                });
                        },
                        new CreateArchiveOptions
                        {
                            Control = ctx.Control,
                            Progress = progress => ctx.Report(progress),
                        });
                    if (request.CreateSfx)
                    {
                        ctx.SetStatus(LocalizationService.T("Cmd.BuildingSfx", "正在合成 SFX 自解压可执行文件…"));
                        // Only the pre-checked target the user explicitly confirmed replacing may be
                        // overwritten; a target that appeared after the check must fail the build.
                        // The caller owns the temporary source archive and removes it in the
                        // surrounding finally block. Letting SfxBuilder delete it as well made a
                        // transient cleanup failure surface as "compression failed" even though
                        // the SFX output had already been published successfully.
                        SfxBuilder.Build(archiveTarget, request.OutputArchivePath, request.SfxModulePath,
                            deleteSourceArchive: false, overwriteExisting: overwrite);
                    }
                    ctx.SetStatus(LocalizationService.T("Cmd.CompressDoneTitle", "压缩完成"));
                }
                finally
                {
                    if (tempSfxSource is not null && File.Exists(tempSfxSource))
                    {
                        try { File.Delete(tempSfxSource); } catch { }
                    }
                }
                return Task.CompletedTask;
            },
            sizeUnit: _session.Settings.FileSizeUnit);
        if (dialog.Run())
        {
            if (_session.Settings.TestArchiveAfterCompress)
            {
                var verifyTarget = CollectArchiveOutputFiles(request.OutputArchivePath, request.CreateSfx, request.Options).FirstOrDefault();
                if (verifyTarget is null)
                {
                    deleteAfterBlockedMessage = LocalizationService.T(
                        "Cmd.CompressTestMissingWarning",
                        "未找到刚生成的输出压缩包，无法执行自动校验；已保留所有源文件。");
                }
                else
                {
                    var (verified, verifyError) = VerifyArchiveIntegrityWithProgress(verifyTarget, request.Password);
                    if (!verified)
                    {
                        deleteAfterBlockedMessage = request.DeleteAfterToRecycleBin && !request.AppendExisting
                            ? LocalizationService.F(
                                "Cmd.CompressTestFailedSkippedDeleteFmt",
                                "压缩包校验失败：{0}。已跳过“压缩后删除源文件”并将所有源文件保留。",
                                verifyError ?? string.Empty)
                            : LocalizationService.F(
                                "Cmd.CompressTestFailedWarningFmt",
                                "压缩包校验失败：{0}",
                                verifyError ?? string.Empty);
                    }
                }
            }
            if (excludedFileCount > 0 && request.DeleteAfterToRecycleBin && !request.AppendExisting && deleteAfterBlockedMessage is null)
            {
                deleteAfterBlockedMessage = LocalizationService.F(
                    "Cmd.CompressExcludedSkippedDeleteFmt",
                    "本次压缩按排除规则跳过了 {0} 个文件，已跳过“压缩后删除源文件”并将所有源文件保留。",
                    excludedFileCount);
            }
            if (request.DeleteAfterToRecycleBin && !request.AppendExisting && deleteAfterBlockedMessage is null)
            {
                if (DeleteSourcePolicy.ArchiveOutputExists(request.OutputArchivePath, request.CreateSfx, request.Options))
                {
                    // Auto deletion reports per-item failures as a warning in the completion
                    // dialog instead of claiming success (HZ-07).
                    var deletion = SourceDeletionService.Delete(request.InputPaths, _session.Settings.DeleteSourceToRecycleBin);
                    if (!deletion.Succeeded)
                        deleteAfterBlockedMessage = DescribeAutoDeletionFailure(deletion, _session.Settings.DeleteSourceToRecycleBin);
                }
                else
                {
                    deleteAfterBlockedMessage = LocalizationService.T(
                        "Cmd.DeleteSourceSkippedMissing",
                        "未找到刚生成的输出压缩包，已跳过“压缩后删除源文件”并将所有源文件保留。");
                }
            }
            if (IsUiActive && _sessionController.Mode == ViewMode.Archive && string.Equals(_sessionController.ArchivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase))
                await RecoverArchiveAfterRewriteAsync(rewriteSucceeded: true).ConfigureAwait(true);
            else if (IsUiActive && _sessionController.Mode == ViewMode.FileSystem)
                _ = LoadFileSystemAsync(Path.GetDirectoryName(request.OutputArchivePath) ?? _currentDirectory);

            var hasWarning = deleteAfterBlockedMessage is not null;
            if (!_session.Settings.SuppressCompressCompletePrompt || hasWarning)
            {
                var archivePaths = CollectArchiveOutputFiles(request.OutputArchivePath, request.CreateSfx, request.Options);
                var totalArchiveBytes = SumFileSizes(archivePaths);
                var hashTarget = archivePaths.FirstOrDefault();
                var canOfferDeleteSources = !request.DeleteAfterToRecycleBin &&
                    !request.AppendExisting &&
                    excludedFileCount == 0 &&
                    deleteAfterBlockedMessage is null &&
                    request.InputPaths.Count > 0 &&
                    request.InputPaths.All(src => DeleteSourcePolicy.CanRecycle(src, request.OutputArchivePath, request.CreateSfx, request.Options));
                var completionOptions = new OperationCompleteOptions(
                    LocalizationService.T("Cmd.CompressDoneTitle", "压缩完成"),
                    request.OutputArchivePath,
                    LocalizationService.F("Cmd.CompressSummaryCounts", "{0} 个文件夹，{1} 个文件已压缩", inputFolderCount, inputFileCount),
                    totalArchiveBytes > 0
                        ? LocalizationService.F("Cmd.CompressSizeFmt", "压缩包大小：{0}", FileSizeFormatter.Format(totalArchiveBytes, _session.Settings.FileSizeUnit))
                        : null,
                    WarningText: deleteAfterBlockedMessage,
                    DeleteButtonText: canOfferDeleteSources ? LocalizationService.T("Cmd.DeleteSourcesBtn", "删除源文件") : null,
                    DeleteConfirmTitle: LocalizationService.T("Cmd.DeleteSourcesBtn", "删除源文件"),
                    // Built on every attempt from the number of items still on disk (R2-03).
                    DeleteConfirmMessageFactory: remaining => _session.Settings.DeleteSourceToRecycleBin
                        ? LocalizationService.F("Cmd.DeleteSourcesConfirm", "确定将此次压缩的 {0} 个源项目移至回收站吗？", remaining)
                        : LocalizationService.F("Cmd.DeleteSourcesPermanentConfirm", "确定永久删除此次压缩的 {0} 个源项目吗？\n\n永久删除不会将文件放入回收站，无法恢复。", remaining),
                    DeleteItemCount: request.InputPaths.Count,
                    DeleteConfirmButtonText: _session.Settings.DeleteSourceToRecycleBin
                        ? LocalizationService.T("Cmd.RecycleButton", "移至回收站")
                        : LocalizationService.T("Cmd.DeletePermanentButton", "永久删除"),
                    OnDelete: canOfferDeleteSources
                        ? () => DeleteSourcesWithFeedback(request.InputPaths, _session.Settings.DeleteSourceToRecycleBin)
                        : null,
                    DeleteDoneText: _session.Settings.DeleteSourceToRecycleBin
                        ? LocalizationService.T("Cmd.SourcesRecycled", "已将源文件移至回收站。")
                        : LocalizationService.T("Cmd.SourcesDeleted", "已永久删除源文件。"),
                    HashTargetPath: hashTarget,
                    HashButtonText: LocalizationService.T("Cmd.CompressHashBtn", "压缩包哈希"));
                // Refresh when anything was deleted, including a partially failed attempt (R2-03).
                if (ShowCompletionDialog(completionOptions))
                    await RefreshAfterCompletionDeletionAsync(Path.GetDirectoryName(request.OutputArchivePath) ?? _currentDirectory).ConfigureAwait(true);
            }
        }
        else if (dialog.ErrorMessage is not null)
        {
            var credentialFailure = previousArchiveNeedsPassword &&
                CredentialErrors.IsCredentialFailure(dialog.ErrorHResult, dialog.ErrorMessage, previousArchiveNeedsPassword);
            if (IsUiActive && (request.AppendExisting || overwrite) && _sessionController.Mode == ViewMode.Archive &&
                string.Equals(_sessionController.ArchivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase))
                await RecoverArchiveAfterRewriteAsync(rewriteSucceeded: false, credentialFailure).ConfigureAwait(true);
            MessageDialog.Error(DialogOwner, DescribeCompressError(dialog.ErrorHResult, dialog.ErrorMessage), LocalizationService.T("Cmd.CompressFailedTitle", "压缩失败"));
        }
        else if (IsUiActive && (request.AppendExisting || overwrite))
        {
            await RecoverArchiveAfterRewriteAsync(rewriteSucceeded: false).ConfigureAwait(true);
        }
        await Task.CompletedTask;
    }

    internal async Task ExecuteCreateIndividuallyAsync(CreateArchiveRequest request)
    {
        if (_engine is null)
            return;
        var outDir = string.IsNullOrWhiteSpace(request.OutputDirectory)
            ? request.OutputArchivePath
            : request.OutputDirectory;
        var targets = new List<(string Input, string Output, bool Exists, bool WrapTar)>();
        try
        {
            foreach (var src in request.InputPaths)
            {
                // Shared naming rule with CreateArchiveWindow: stream formats keep a regular
                // file's extension, directories get a TAR layer, and a name ending in ".tar"
                // (or ".tar.<ext>") is never doubled (HZ-15).
                var (dst, wrapTar) = OutputPathSafety.GetIndividualOutputTarget(
                    src, outDir, request.FormatName, request.CreateSfx);
                // Volume/SFX-aware: an existing first volume (.001) counts as an existing
                // target (the volume+overwrite combination is rejected just below).
                var existed = DeleteSourcePolicy.ArchiveOutputExists(dst, request.CreateSfx, request.Options);
                if (existed && ArchiveWorkflowHelper.IsOutputInsideInputTree(dst, [src]))
                    throw new IOException(LocalizationService.F(
                        "Cmd.OutputInsideInputEach",
                        "输出压缩包“{0}”已存在且位于输入目录内，覆盖会把旧压缩包包含进新压缩包。",
                        dst));
                targets.Add((src, dst, existed, wrapTar));
            }
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Cmd.EachCalcFailed", "无法计算分别压缩的输出路径：{0}", exception.Message), LocalizationService.T("Cmd.EachTitle", "分别压缩"));
            return;
        }
        if (targets.Count == 0)
            return;

        // Detect in-batch target collisions (case-insensitive) before creating anything.
        // Two inputs such as report.txt and report.docx both map to report.7z; writing both to
        // one archive would silently lose one output while still recycling both sources.
        var seenTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var collisions = new List<string>();
        foreach (var (src, dst, _, _) in targets)
        {
            string key;
            try
            {
                key = Path.GetFullPath(dst);
            }
            catch
            {
                key = dst;
            }
            if (seenTargets.TryGetValue(key, out var previousSource))
                collisions.Add($"{dst} ← {previousSource} / {src}");
            else
                seenTargets[key] = src;
        }
        if (collisions.Count > 0)
        {
            MessageDialog.Error(
                DialogOwner,
                LocalizationService.F(
                    "Cmd.EachCollisions",
                    "以下项目会输出到同一个压缩包，已取消分别压缩（未创建任何压缩包，也未删除任何源文件）：\n{0}\n\n请分别压缩，或先重命名其中一个项目。",
                    string.Join("\n", collisions)),
                LocalizationService.T("Cmd.EachTitle", "分别压缩"));
            return;
        }
        var anyExists = targets.Any(t => t.Exists);
        var overwrite = false;
        if (anyExists)
        {
            // The engine rejects overwrite=1 combined with volume=; that combination can never
            // be executed, so report it before touching any source or target.
            if (DeleteSourcePolicy.OptionsContainVolume(request.Options))
            {
                MessageDialog.Error(
                    DialogOwner,
                    LocalizationService.T(
                        "Cmd.EachVolumeExists",
                        "目标文件夹中已存在同名压缩包，而分卷压缩不能覆盖已有压缩包。请先移走或重命名已存在的压缩包，或更换输出文件夹。"),
                    LocalizationService.T("Cmd.EachTitle", "分别压缩"));
                return;
            }
            overwrite = MessageDialog.Confirm(
                DialogOwner,
                LocalizationService.F(
                    "Cmd.EachReplaceConfirm",
                    "目标文件夹中已存在 {0} 个同名压缩包。\n是否替换这些已存在的压缩包？",
                    targets.Count(t => t.Exists)),
                LocalizationService.T("Cmd.EachTitle", "分别压缩"),
                LocalizationService.T("Common.Replace", "替换"));
            if (!overwrite)
                return;
        }
        var engine = _engine;
        var succeeded = new List<(string Input, string Output)>();
        var excludedBySource = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var totalFolders = 0;
        var totalFiles = 0;
        // A confirmed overwrite may replace the archive currently open in the viewer. Release
        // the browsing handle for the rewrite and reopen it after the dialog finishes.
        var rewritesOpenArchive = _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null &&
            targets.Any(t => t.Exists && string.Equals(t.Output, _sessionController.ArchivePath, StringComparison.OrdinalIgnoreCase));
        // Password of the archive that is open before the rewrite; see RecoverArchiveAfterRewriteAsync
        // in ExecuteCreateAsync: only this known-good value may be reused if the rewrite fails.
        var previousArchivePassword = _sessionController.ArchivePassword;
        var previousArchiveCodePage = _sessionController.ArchiveCodePage;
        if (rewritesOpenArchive)
            _sessionController.ReleaseLiveArchiveForRewrite();
        var dialog = CreateEngineProgressWindow(
            DialogOwner,
            LocalizationService.T("Cmd.EachProgressTitle", "正在分别压缩"),
            LocalizationService.F("Cmd.EachProgressDesc", "共 {0} 个项目 → {1}", targets.Count, outDir),
            ctx =>
            {
                (totalFolders, totalFiles) = FileTreeStats.Count(targets.Select(t => t.Input), ctx.Control);
                for (var i = 0; i < targets.Count; i++)
                {
                    if (ctx.Control.IsCancellationRequested)
                        break;
                    var (src, dst, existedAtCheck, wrapTar) = targets[i];
                    var tempSfx = request.CreateSfx
                        ? Path.Combine(
                            Path.GetDirectoryName(dst) ?? outDir,
                            $".hz-sfx-src-{Environment.ProcessId}-{Guid.NewGuid():N}-{i}.7z")
                        : null;
                    var targetPath = tempSfx ?? dst;
                    // overwrite=1 is only added for the targets the user confirmed replacing.
                    // volume= with overwrite=1 was rejected above because the engine refuses it.
                    var itemOptions = request.Options;
                    if (existedAtCheck)
                        itemOptions = string.IsNullOrEmpty(itemOptions) ? "overwrite=1" : itemOptions + ";overwrite=1";
                    ctx.SetStatus($"[{i + 1}/{targets.Count}] {Path.GetFileName(dst)}");
                    try
                    {
                        using var exclusionPlan = CompressionExclusionRules.Prepare(
                            [src],
                            _session.Settings.ExcludeThumbsDbOnCompress,
                            _session.Settings.CompressExcludePatterns,
                            outDir,
                            () => ctx.Control.IsCancellationRequested,
                            preferredWorkFolder: ResolveConfiguredWorkFolder());
                        if (exclusionPlan.AllExcluded)
                            throw new InvalidOperationException(LocalizationService.T(
                                "Cmd.CompressAllExcluded",
                                "所有待压缩项目均被排除规则过滤，未创建空压缩包。"));
                        if (exclusionPlan.ExcludedFileCount > 0)
                            excludedBySource[src] = exclusionPlan.ExcludedFileCount;
                        ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                            engine,
                            exclusionPlan.EffectiveInputs,
                            dst,
                            wrapTar,
                            outDir,
                            itemInputs => engine.CreateArchive(
                                itemInputs, targetPath, request.FormatName,
                                new CreateArchiveOptions
                                {
                                    Options = itemOptions,
                                    Password = request.Password,
                                    EncryptHeaders = request.EncryptHeaders,
                                    Control = ctx.Control,
                                    Progress = p => ctx.Report(new ArchiveProgress(
                                        (ulong)i * 100UL + (p.Total > 0 ? p.Completed * 100UL / p.Total : 0UL),
                                        (ulong)targets.Count * 100UL,
                                        Path.GetFileName(dst),
                                        p.PackedBytes)),
                                }),
                            new CreateArchiveOptions { Control = ctx.Control });
                        if (request.CreateSfx)
                            // existedAtCheck is true only for targets that existed at the pre-check and
                            // were covered by the single user confirmation; a target that appears later
                            // is never authorized to be replaced.
                            SfxBuilder.Build(targetPath, dst, request.SfxModulePath,
                                deleteSourceArchive: false, overwriteExisting: existedAtCheck);
                        if (!DeleteSourcePolicy.ArchiveOutputExists(dst, request.CreateSfx, request.Options))
                        {
                            // Volume creation writes only "<dst>.001/.002/…", not the base path.
                            var expectedOutput = !request.CreateSfx && DeleteSourcePolicy.OptionsContainVolume(request.Options)
                                ? dst + ".001"
                                : dst;
                            throw new IOException(LocalizationService.F("Cmd.EachOutputMissing", "压缩已结束，但未找到输出压缩包：{0}", expectedOutput));
                        }
                        succeeded.Add((src, dst));
                    }
                    catch (Exception ex)
                    {
                        if (ctx.Control.IsCancellationRequested)
                            throw;
                        var detail = ex is HelloZipException engineFailure
                            ? DescribeCompressError(engineFailure.HResultCode, engineFailure.Message)
                            : ex.Message;
                        errors.Add($"{Path.GetFileName(src)}: {detail}");
                    }
                    finally
                    {
                        if (tempSfx is not null && File.Exists(tempSfx))
                        {
                            try { File.Delete(tempSfx); } catch { }
                        }
                    }
                }
                return Task.CompletedTask;
            });
        dialog.Run();
        if (_session.Settings.TestArchiveAfterCompress && !dialog.WasCancelled && succeeded.Count > 0)
        {
            var verifyPairs = succeeded.ToList();
            var verifiedSucceeded = new List<(string Input, string Output)>(verifyPairs.Count);
            var verifyErrors = new List<string>();
            var verifyDialog = CreateEngineProgressWindow(
                DialogOwner,
                LocalizationService.T("Cmd.TestingTitle", "正在测试"),
                LocalizationService.T("Cmd.TestingTitle", "正在测试"),
                ctx =>
                {
                    var passwordProvider = string.IsNullOrEmpty(request.Password) ? null : new Func<string?>(() => request.Password);
                    for (var idx = 0; idx < verifyPairs.Count; idx++)
                    {
                        if (ctx.Control.IsCancellationRequested)
                            break;
                        var pair = verifyPairs[idx];
                        ctx.SetStatus($"[{idx + 1}/{verifyPairs.Count}] {Path.GetFileName(pair.Output)}");
                        var verifyTarget = CollectArchiveOutputFiles(pair.Output, request.CreateSfx, request.Options).FirstOrDefault();
                        if (verifyTarget is null)
                        {
                            verifyErrors.Add(LocalizationService.F(
                                "Cmd.EachTestFailedItem",
                                "{0}（校验失败：{1}）",
                                Path.GetFileName(pair.Input),
                                LocalizationService.T("Cmd.CompressTestMissingWarning", "未找到刚生成的输出压缩包，无法执行自动校验；已保留所有源文件。")));
                            continue;
                        }
                        try
                        {
                            using var verifyArchive = engine.OpenArchive(verifyTarget, passwordProvider, codePage: 0);
                            verifyArchive.Test(new ExtractOptions
                            {
                                Control = ctx.Control,
                                Callbacks = new ArchiveCallbacks
                                {
                                    Progress = p => ctx.Report(new ArchiveProgress(
                                        (ulong)idx * 100UL + (p.Total > 0 ? p.Completed * 100UL / p.Total : 0UL),
                                        (ulong)verifyPairs.Count * 100UL,
                                        Path.GetFileName(pair.Output),
                                        p.PackedBytes)),
                                    PasswordProvider = passwordProvider,
                                },
                            });
                            verifiedSucceeded.Add(pair);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            if (ctx.Control.IsCancellationRequested)
                                break;
                            verifyErrors.Add(LocalizationService.F(
                                "Cmd.EachTestFailedItem",
                                "{0}（校验失败：{1}）",
                                Path.GetFileName(pair.Input),
                                ex.Message));
                        }
                    }
                    return Task.CompletedTask;
                },
                sizeUnit: _session.Settings.FileSizeUnit);
            verifyDialog.Run();
            if (verifyDialog.WasCancelled)
            {
                errors.Add(LocalizationService.F(
                    "Cmd.CompressTestCancelledFmt",
                    "已取消校验 {0}",
                    $"{verifyPairs.Count - verifiedSucceeded.Count}/{verifyPairs.Count}"));
            }
            errors.AddRange(verifyErrors);
            succeeded = verifiedSucceeded;
        }
        if (rewritesOpenArchive && _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is null)
        {
            var openArchiveRewriteSucceeded = succeeded.Any(pair =>
                string.Equals(pair.Output, _sessionController.ArchivePath, StringComparison.OrdinalIgnoreCase));
            var reopenPassword = ArchiveSessionController.SelectPasswordForReopenAfterMutation(
                openArchiveRewriteSucceeded, request.Password, previousArchivePassword, credentialFailure: false);
            var reopenCodePage = ArchiveSessionController.SelectCodePageForReopenAfterRewrite(
                openArchiveRewriteSucceeded, appendExisting: false, previousArchiveCodePage);
            if (!await OpenArchiveWithPromptAsync(_sessionController.ArchivePath, reopenPassword, promptOnFailure: false, codePage: reopenCodePage).ConfigureAwait(true))
                await LoadFileSystemAsync(Path.GetDirectoryName(_sessionController.ArchivePath) ?? _currentDirectory).ConfigureAwait(true);
        }
        if (errors.Count == 0 && dialog.ErrorMessage is not null && !dialog.WasCancelled)
            errors.Add(dialog.ErrorMessage);

        var skippedRecycle = new List<string>();
        var deleteFailures = new List<string>();
        var deleteToRecycleBin = _session.Settings.DeleteSourceToRecycleBin;
        // Source deletion belongs to a run the user let finish. Cancellation ("Cancel" in the
        // progress window, or closing it while work is running) or a failed run (any per-item
        // error, even though the loop itself returned normally) must never destroy the sources
        // of items that happened to complete first (H1-P1-1).
        var deleteSources = dialog.Succeeded && !dialog.WasCancelled && errors.Count == 0;
        if (request.DeleteAfterToRecycleBin && deleteSources)
        {
            foreach (var (src, dst) in succeeded)
            {
                // Recycle a source only when this run really produced its own archive and that
                // archive is not inside the source (which would recycle the new archive too).
                if (!DeleteSourcePolicy.ArchiveOutputExists(dst, request.CreateSfx, request.Options))
                {
                    skippedRecycle.Add(LocalizationService.F("Cmd.EachRecycleMissing", "{0}（未找到输出压缩包）", Path.GetFileName(src)));
                    continue;
                }
                if (DeleteSourcePolicy.IsOutputInsideInput(src, dst))
                {
                    skippedRecycle.Add(LocalizationService.F("Cmd.EachRecycleInside", "{0}（输出压缩包位于其目录树内或与其相同）", Path.GetFileName(src)));
                    continue;
                }
                if (excludedBySource.TryGetValue(src, out var excludedHere) && excludedHere > 0)
                {
                    skippedRecycle.Add(LocalizationService.F(
                        "Cmd.EachExcludedSkippedDeleteFmt",
                        "{0}（按排除规则跳过 {1} 个文件，已保留源）",
                        Path.GetFileName(src),
                        excludedHere));
                    continue;
                }
                var deletion = SourceDeletionService.Delete([src], deleteToRecycleBin);
                foreach (var failure in deletion.Failures)
                    deleteFailures.Add(LocalizationService.F("Cmd.EachDeleteFailedItem", "{0}（{1}）", Path.GetFileName(src), failure.Message));
            }
        }
        if (IsUiActive && _sessionController.Mode == ViewMode.FileSystem)
            _ = LoadFileSystemAsync(outDir);
        if (errors.Count > 0 || skippedRecycle.Count > 0 || deleteFailures.Count > 0)
        {
            var summary = new StringBuilder();
            if (errors.Count > 0)
                summary.Append(LocalizationService.F("Cmd.EachSummaryFail", "完成 {0}/{1} 个。\n失败项：\n{2}", succeeded.Count, targets.Count, string.Join("\n", errors)));
            else
                summary.Append(LocalizationService.F("Cmd.EachSummaryOk", "分别压缩完成：{0} 个压缩包已输出至：\n{1}", succeeded.Count, outDir));
            if (skippedRecycle.Count > 0)
            {
                summary.Append(LocalizationService.F(
                    "Cmd.EachRecycleHeader",
                    "\n\n以下源文件/文件夹未删除（删除会移除刚生成的压缩包或没有对应输出）：\n{0}",
                    string.Join("\n", skippedRecycle)));
            }
            if (deleteFailures.Count > 0)
            {
                summary.Append(LocalizationService.F(
                    "Cmd.EachDeleteFailedHeader",
                    "\n\n以下源文件/文件夹未能删除（仍保留在磁盘上）：\n{0}",
                    string.Join("\n", deleteFailures)));
            }
            if (request.DeleteAfterToRecycleBin && errors.Count > 0)
            {
                summary.Append(LocalizationService.F(
                    "Cmd.EachDeleteSkippedErrors",
                    "\n\n由于本次分别压缩有 {0} 项失败，已跳过删除所有源文件（源文件均保留）。",
                    errors.Count));
            }
            if (errors.Count > 0 || deleteFailures.Count > 0)
                MessageDialog.Error(DialogOwner, summary.ToString(), LocalizationService.T("Cmd.EachTitle", "分别压缩"));
            else
                MessageDialog.Info(DialogOwner, summary.ToString(), LocalizationService.T("Cmd.EachTitle", "分别压缩"));
        }
        else if (!dialog.WasCancelled && !_session.Settings.SuppressCompressCompletePrompt && succeeded.Count > 0)
        {
            var recyclable = succeeded
                .Where(pair => !request.DeleteAfterToRecycleBin &&
                               !excludedBySource.ContainsKey(pair.Input) &&
                               DeleteSourcePolicy.CanRecycle(pair.Input, pair.Output, request.CreateSfx, request.Options))
                .Select(pair => pair.Input)
                .ToList();
            var hashTarget = succeeded.Count == 1
                ? CollectArchiveOutputFiles(succeeded[0].Output, request.CreateSfx, request.Options).FirstOrDefault()
                : null;
            var completionOptions = new OperationCompleteOptions(
                LocalizationService.T("Cmd.EachTitle", "分别压缩"),
                outDir,
                LocalizationService.F("Cmd.CompressEachSummaryCounts", "已生成 {0} 个压缩包 · {1} 个文件夹，{2} 个文件已压缩", succeeded.Count, totalFolders, totalFiles),
                DeleteButtonText: recyclable.Count > 0 ? LocalizationService.T("Cmd.DeleteSourcesBtn", "删除源文件") : null,
                DeleteConfirmTitle: LocalizationService.T("Cmd.DeleteSourcesBtn", "删除源文件"),
                // Built on every attempt from the number of items still on disk (R2-03).
                DeleteConfirmMessageFactory: remaining => deleteToRecycleBin
                    ? LocalizationService.F("Cmd.DeleteSourcesConfirm", "确定将此次压缩的 {0} 个源项目移至回收站吗？", remaining)
                    : LocalizationService.F("Cmd.DeleteSourcesPermanentConfirm", "确定永久删除此次压缩的 {0} 个源项目吗？\n\n永久删除不会将文件放入回收站，无法恢复。", remaining),
                DeleteItemCount: recyclable.Count,
                DeleteConfirmButtonText: deleteToRecycleBin
                    ? LocalizationService.T("Cmd.RecycleButton", "移至回收站")
                    : LocalizationService.T("Cmd.DeletePermanentButton", "永久删除"),
                OnDelete: recyclable.Count > 0
                    ? () => DeleteSourcesWithFeedback(recyclable, deleteToRecycleBin)
                    : null,
                DeleteDoneText: deleteToRecycleBin
                    ? LocalizationService.T("Cmd.SourcesRecycled", "已将源文件移至回收站。")
                    : LocalizationService.T("Cmd.SourcesDeleted", "已永久删除源文件。"),
                HashTargetPath: hashTarget,
                HashButtonText: LocalizationService.T("Cmd.CompressHashBtn", "压缩包哈希"));
            // Refresh when anything was deleted, including a partially failed attempt (R2-03).
            if (ShowCompletionDialog(completionOptions))
                await RefreshAfterCompletionDeletionAsync(outDir).ConfigureAwait(true);
        }
        await Task.CompletedTask;
    }

    /// <summary>
    /// Localizes the engine's reparse-point refusal while scanning a source tree (H1-P0-1):
    /// such items are never silently skipped, so compression fails closed and every source is
    /// kept. Other failures keep the native engine diagnostic.
    /// </summary>
    private static string DescribeCompressError(int hresult, string message)
        => hresult == ErrorSemantics.HResultCantAccessFile &&
           message.Contains("reparse point", StringComparison.OrdinalIgnoreCase)
            ? LocalizationService.T(
                "Cmd.CompressFailedReparse",
                "压缩已取消：源文件或文件夹中包含符号链接、联接点或云占位文件（重解析点）。这些内容无法安全写入压缩包，为避免丢失数据，所有源文件均已保留。")
            : message;

    private static List<string> CollectArchiveOutputFiles(string baseOutputPath, bool createSfx, string options)
    {
        var results = new List<string>();
        if (!createSfx && DeleteSourcePolicy.OptionsContainVolume(options))
        {
            for (var index = 1; index < 10000; index++)
            {
                var part = $"{baseOutputPath}.{index:000}";
                if (!File.Exists(part))
                    break;
                results.Add(part);
            }
            return results;
        }
        if (File.Exists(baseOutputPath))
            results.Add(baseOutputPath);
        return results;
    }

    private static List<string> CollectArchiveFilesForDelete(string archivePath)
    {
        var results = new List<string>();
        if (archivePath.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
        {
            var prefix = archivePath[..^4];
            for (var index = 1; index < 10000; index++)
            {
                var part = $"{prefix}.{index:000}";
                if (!File.Exists(part))
                    break;
                results.Add(part);
            }
            return results;
        }
        if (File.Exists(archivePath))
            results.Add(archivePath);
        return results;
    }

    private static ulong SumFileSizes(IEnumerable<string> paths)
    {
        ulong total = 0;
        foreach (var path in paths)
        {
            try
            {
                var len = new FileInfo(path).Length;
                if (len > 0)
                    total += (ulong)len;
            }
            catch
            {
                // Ignore size read failures for summary display.
            }
        }
        return total;
    }

    private static int CountRelativeDirectories(string baseDirectory, IEnumerable<string> committedFiles)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string root;
        try { root = Path.GetFullPath(baseDirectory).TrimEnd('\\', '/'); }
        catch { return 0; }
        foreach (var file in committedFiles)
        {
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(file));
                while (!string.IsNullOrEmpty(dir))
                {
                    var trimmed = dir.TrimEnd('\\', '/');
                    if (trimmed.Length <= root.Length ||
                        !trimmed.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        break;
                    if (!dirs.Add(trimmed))
                        break;
                    dir = Path.GetDirectoryName(trimmed);
                }
            }
            catch
            {
                // Ignore malformed paths for summary display.
            }
        }
        return dirs.Count;
    }

    /// <summary>
    /// Deletes or recycles source items on request of the completion dialog and reports every
    /// failure. The outcome carries how many items were deleted (so a partial failure still
    /// refreshes the list) and how many remain (so the next confirmation shows the real number);
    /// on failure the dialog's button stays enabled for a retry of the remaining items (HZ-07 / R2-03).
    /// </summary>
    private OperationDeleteResult DeleteSourcesWithFeedback(IReadOnlyList<string> sources, bool toRecycleBin)
    {
        var result = SourceDeletionService.Delete(sources, toRecycleBin);
        if (!result.Succeeded)
        {
            MessageDialog.Error(
                DialogOwner,
                toRecycleBin
                    ? LocalizationService.F("Cmd.DeleteSourcesRecycleFailed", "有 {0} 个源项目未能移至回收站：\n{1}", result.FailedCount, DescribeDeletionFailures(result))
                    : LocalizationService.F("Cmd.DeleteSourcesDeleteFailed", "有 {0} 个源项目未能永久删除（仍保留在磁盘上）：\n{1}", result.FailedCount, DescribeDeletionFailures(result)),
                LocalizationService.T("Cmd.DeleteFailedTitle", "删除失败"));
        }
        return OperationDeleteResult.FromDeletion(result);
    }

    /// <summary>Recycles original archive files; failures are reported instead of swallowed.</summary>
    private OperationDeleteResult RecycleArchiveFilesWithFeedback(IReadOnlyList<string> archiveFiles)
    {
        if (ArchiveRecycleOverride is { } sink)
            return sink(archiveFiles);
        var result = SourceDeletionService.Delete(archiveFiles, toRecycleBin: true);
        if (!result.Succeeded)
        {
            MessageDialog.Error(
                DialogOwner,
                LocalizationService.F("Cmd.DeleteArchiveFailed", "有 {0} 个原压缩包文件未能移至回收站：\n{1}", result.FailedCount, DescribeDeletionFailures(result)),
                LocalizationService.T("Cmd.DeleteFailedTitle", "删除失败"));
        }
        return OperationDeleteResult.FromDeletion(result);
    }

    private static string DescribeDeletionFailures(SourceDeletionResult result)
        => string.Join("\n", result.Failures.Select(failure => $"{failure.Path}: {failure.Message}"));

    private string? DescribeAutoDeletionFailure(SourceDeletionResult result, bool toRecycleBin)
    {
        var details = DescribeDeletionFailures(result);
        return toRecycleBin
            ? LocalizationService.F("Cmd.AutoRecycleSourcesFailed", "压缩已完成，但有 {0} 个源项目未能移至回收站：\n{1}", result.FailedCount, details)
            : LocalizationService.F("Cmd.AutoDeleteSourcesFailed", "压缩已完成，但有 {0} 个源项目未能永久删除（仍保留在磁盘上）：\n{1}", result.FailedCount, details);
    }

    private async void ExtractButton_Click(object sender, RoutedEventArgs e)
        => await HandleExtractCommandAsync();

    private Task HandleExtractCommandAsync()
        => ExecuteSafeAsync(HandleExtractCommandCoreAsync, LocalizationService.T("Cmd.ExtractTitle", "解压"));

    private async Task HandleExtractCommandCoreAsync()
    {
        if (_sessionController.Mode == ViewMode.Archive)
        {
            await ShowExtractWindowForCurrentArchiveAsync();
            return;
        }
        var selected = SelectedItems();
        if (!FileSelectionRules.CanExtractOrTest(ViewMode.FileSystem, SelectionInfos(selected)))
        {
            if (selected.Count == 0)
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.ExtractSelectFirst", "请先打开一个压缩包，或选择要解压的压缩包文件。"), LocalizationService.T("Toolbar.Extract", "解压"));
            else
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.ExtractSingleOnly", "一次仅支持解压一个压缩包。请只选择一个压缩包，或先打开压缩包后再操作。"), LocalizationService.T("Toolbar.Extract", "解压"));
            return;
        }
        if (await OpenArchiveWithPromptAsync(selected[0].FullPath).ConfigureAwait(true))
        {
            await ShowExtractWindowForCurrentArchiveAsync();
            // Extract/Test invoked from the file list are contextual actions; return to
            // the folder the user was browsing instead of leaving them inside the archive.
            if (_sessionController.Mode == ViewMode.Archive)
                _ = LoadFileSystemAsync(_currentDirectory);
        }
    }

    private IReadOnlyList<uint>? SelectedArchiveIndices()
    {
        var selected = SelectedItems();
        if (selected.Count == 0)
            return null;
        var indices = new HashSet<uint>();
        foreach (var item in selected)
        {
            if (!item.IsDirectory && item.ArchiveIndex is { } index)
            {
                indices.Add(index);
                continue;
            }
            var prefix = item.RelativePath.Replace('\\', '/').TrimEnd('/') + "/";
            foreach (var entry in _sessionController.ArchiveEntries)
            {
                if (entry.RelativePath.Replace('\\', '/').TrimStart('/')
                    .StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    indices.Add(entry.Index);
            }
        }
        // SelectedItems is non-empty here. An empty result means "the selection matched no
        // archive content" (for example an explicit empty directory or a virtual directory
        // without child entries); it must never be turned into null (= extract everything).
        return indices.OrderBy(value => value).ToList();
    }

    private async Task ShowExtractWindowForCurrentArchiveAsync()
    {
        if (_sessionController.Archive is null)
            return;
        var indices = SelectedArchiveIndices();
        if (indices is { Count: 0 })
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.NoExtractableItems", "所选项目没有可解压的文件。"), LocalizationService.T("Toolbar.Extract", "解压"));
            return;
        }
        // Do not pre-prompt for a password here: an unverified entry from a pre-prompt would be
        // cached and then pre-filled into ExtractWindow, which would keep failing with that wrong
        // password. ExtractWindow has its own password input / password book; only a password that
        // is already known for the open archive is offered as the initial value (may be empty).
        var dialog = new ExtractWindow(
            DialogOwner, _session, _sessionController.ArchivePath, indices,
            _sessionController.Archive.HasSingleTopLevelItem, _sessionController.ArchivePassword,
            _sessionController.ArchiveCodePage,
            string.Equals(_sessionController.Archive.FormatName, "zip", StringComparison.OrdinalIgnoreCase));
        if (dialog.ShowDialog() == true && dialog.Request is { } request)
            await ExecuteExtractAsync(request);
    }

    private static string UniquePath(string destination)
        => ArchiveWorkflowHelper.GetUniquePath(destination, maxAttempts: 9999, fallbackToGuid: true)!;

    private int _lastExtractFolderCount;
    private int _lastExtractFileCount;

    internal async Task<bool> ExecuteExtractAsync(ExtractRequest request, bool quiet = false)
    {
        if (_engine is null)
            return false;
        if (request.Indices is { Count: 0 })
        {
            // An empty selection must never be treated as "null = extract everything".
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.NoExtractableItems", "所选项目没有可解压的文件。"), LocalizationService.T("Cmd.ExtractTitle", "解压"));
            return false;
        }
        try
        {
            Directory.CreateDirectory(request.DestinationDirectory);
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Cmd.CreateDestFailed", "无法创建目标文件夹：{0}", exception.Message), LocalizationService.T("Cmd.ExtractFailedTitle", "解压失败"));
            return false;
        }
        var passwordProvider = string.IsNullOrEmpty(request.Password) ? null : new Func<string?>(() => request.Password);
        var bulkOverwrite = request.OverwriteMode switch
        {
            ExtractOverwriteMode.Skip => (Hz.OverwriteAction?)Hz.OverwriteAction.SkipAll,
            ExtractOverwriteMode.Overwrite => Hz.OverwriteAction.OverwriteAll,
            _ => null,
        };
        ProgressWindow? activeProgress = null;
        Hz.OverwriteDecision Overwrite(Hz.OverwriteContext context)
        {
            if (bulkOverwrite == Hz.OverwriteAction.OverwriteAll)
                return new(Hz.OverwriteAction.Overwrite);
            if (bulkOverwrite == Hz.OverwriteAction.SkipAll)
                return new(Hz.OverwriteAction.Skip);
            if (request.OverwriteMode == ExtractOverwriteMode.Rename)
                return new(Hz.OverwriteAction.Rename, UniquePath(context.DestinationPath));

            // Interactive comparison dialog dispatched safely onto UI thread.
            if (Dispatcher.HasShutdownStarted || _windowClosed)
                return new(Hz.OverwriteAction.Cancel);
            var action = Dispatcher.Invoke(() =>
            {
                if (_windowClosed)
                    return Hz.OverwriteAction.Cancel;
                // Own the prompt by the active progress dialog so the progress window is
                // disabled while the overwrite decision is pending (pause/cancel can no
                // longer race the modal prompt).
                var owner = activeProgress is { IsVisible: true } ? (Window)activeProgress : DialogOwner;
                var ow = new OverwriteWindow(owner, context, _session.Settings.FileSizeUnit);
                ow.ShowDialog();
                return ow.SelectedAction;
            });
            if (action == Hz.OverwriteAction.OverwriteAll)
            {
                bulkOverwrite = Hz.OverwriteAction.OverwriteAll;
                return new(Hz.OverwriteAction.Overwrite);
            }
            if (action == Hz.OverwriteAction.SkipAll)
            {
                bulkOverwrite = Hz.OverwriteAction.SkipAll;
                return new(Hz.OverwriteAction.Skip);
            }
            if (action == Hz.OverwriteAction.Rename)
                return new(Hz.OverwriteAction.Rename, UniquePath(context.DestinationPath));
            return new(action);
        }
        var engine = _engine;
        // FileCommitted reports the exact files the engine successfully moved into place.
        // It is called from the engine worker thread and keeps reporting before a later
        // failure/cancellation, so committed files are marked even when the dialog does not succeed.
        var committed = new List<string>();
        var committedLock = new object();
        // Zone.Identifier is written inside FileCommitted while the engine still holds the native
        // handles pinning the freshly written file/directories. A later path-based pass could be
        // redirected by a junction swapped into an intermediate directory (HZ-08).
        var zonePropagator = new ZoneIdPropagator(request.ArchivePath, _session.Settings.PropagateZoneId);
        var zoneFailures = 0;
        var dialog = CreateEngineProgressWindow(
            DialogOwner, LocalizationService.T("Cmd.ExtractingTitle", "正在解压"), $"{Path.GetFileName(request.ArchivePath)} → {request.DestinationDirectory}",
            ctx =>
            {
                var callbacks = new ArchiveCallbacks
                {
                    Progress = progress => ctx.Report(progress),
                    PasswordProvider = passwordProvider,
                    Overwrite = Overwrite,
                    FileCommitted = path =>
                    {
                        lock (committedLock)
                            committed.Add(path);
                        var failed = zonePropagator.Propagate(path);
                        if (failed > 0)
                            Interlocked.Add(ref zoneFailures, failed);
                    },
                };
                var archive = engine.OpenArchive(request.ArchivePath, passwordProvider, request.CodePage);
                using (archive)
                {
                    var maxInnerTarBytes = (ulong)_session.Settings.OneStepExtractMaxSizeMb * 1024UL * 1024UL;
                    if (request.Indices is null &&
                        _session.Settings.OneStepExtractCompoundTar &&
                        ArchivePathSplitter.TryGetSingleInnerTarEntry(
                            request.ArchivePath,
                            archive.GetEntries(),
                            maxInnerTarBytes,
                            out _))
                    {
                        var safeTarParent = StagingDirectoryScope.ResolveSafeParent(
                            ResolveConfiguredWorkFolder(),
                            fallbackDirectory: Path.GetDirectoryName(request.DestinationDirectory),
                            inputs: [],
                            defaultSubFolder: "TarExtract");
                        using var tarStage = StagingDirectoryScope.Create(safeTarParent, "tar-stage");
                        var stageDir = tarStage.DirectoryPath;
                        ctx.SetStatus(LocalizationService.T("Cmd.ExtractingOuterTar", "正在展开外层压缩包…"));
                        archive.Extract(stageDir, new ExtractOptions
                        {
                            Control = ctx.Control,
                            Callbacks = new ArchiveCallbacks
                            {
                                Progress = progress => ctx.Report(progress),
                                PasswordProvider = passwordProvider,
                            },
                        });
                        var stagedFiles = Directory.GetFiles(stageDir, "*.tar", SearchOption.TopDirectoryOnly);
                        if (stagedFiles.Length != 1 ||
                            (File.GetAttributes(stagedFiles[0]) & FileAttributes.ReparsePoint) != 0)
                        {
                            throw new IOException(LocalizationService.T("Cmd.OneStepTarInvalidInner", "未找到唯一有效的内层 TAR 文件，无法执行一次性解压。"));
                        }
                        if (maxInnerTarBytes > 0 && (ulong)new FileInfo(stagedFiles[0]).Length > maxInnerTarBytes)
                        {
                            throw new IOException(LocalizationService.F(
                                "Cmd.OneStepTarTooLargeFmt",
                                "展开后的内层 TAR 超过设定上限（{0} MB），已中止一次性解压。",
                                _session.Settings.OneStepExtractMaxSizeMb));
                        }
                        using var innerTar = engine.OpenArchive(stagedFiles[0], passwordProvider: null, codePage: 0);
                        ctx.SetStatus(LocalizationService.T("Cmd.ExtractingInnerTar", "正在解压内层 TAR…"));
                        innerTar.Extract(request.DestinationDirectory, new ExtractOptions
                        {
                            StripSingleTopFolder = request.StripSingleTopFolder,
                            Control = ctx.Control,
                            Callbacks = callbacks,
                            FileCommittedSynchronous = zonePropagator.IsActive,
                        });
                    }
                    else
                    {
                        ctx.SetStatus(LocalizationService.T("Cmd.WritingExtracted", "正在写入解压结果…"));
                        archive.Extract(request.DestinationDirectory, new ExtractOptions
                        {
                            Indices = request.Indices,
                            StripSingleTopFolder = request.StripSingleTopFolder,
                            Control = ctx.Control,
                            Callbacks = callbacks,
                            // Only an active zone propagator needs the synchronous per-file callback
                            // (while engine handles are pinned); path collection can be batched.
                            FileCommittedSynchronous = zonePropagator.IsActive,
                        });
                    }
                }
                ctx.SetStatus(LocalizationService.T("Cmd.ExtractDoneTitle", "解压完成"));
                return Task.CompletedTask;
            },
            sizeUnit: _session.Settings.FileSizeUnit);
        activeProgress = dialog;
        var extractSucceeded = dialog.Run();
        activeProgress = null;
        // Keep the in-memory password cache in sync with what actually happened. On success,
        // remember the password that worked (for example one typed into the Extract dialog); on
        // failure/cancellation, drop a cached password for an encrypted archive so the next read
        // prompts or re-asks instead of retrying an unverified wrong password.
        var requestIsCurrentArchive = _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null &&
            string.Equals(_sessionController.ArchivePath, request.ArchivePath, StringComparison.OrdinalIgnoreCase);
        if (extractSucceeded)
        {
            if (requestIsCurrentArchive && !string.IsNullOrEmpty(request.Password))
                _sessionController.ArchivePassword = request.Password;
        }
        else if (requestIsCurrentArchive && _sessionController.NeedsPassword)
        {
            _sessionController.ArchivePassword = string.Empty;
        }
        List<string> committedPaths;
        lock (committedLock)
            committedPaths = committed.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var extractedFileCount = committedPaths.Count;
        var extractedFolderCount = CountRelativeDirectories(request.DestinationDirectory, committedPaths);
        _lastExtractFolderCount = extractedFolderCount;
        _lastExtractFileCount = extractedFileCount;
        if (extractSucceeded)
        {
            if (IsUiActive && _sessionController.Mode == ViewMode.FileSystem)
                _ = LoadFileSystemAsync(_currentDirectory);
            if (request.OpenFolderAfter)
                TryOpenFolderInExplorer(request.DestinationDirectory);
            if (!quiet && (!_session.Settings.SuppressExtractCompletePrompt || zoneFailures > 0))
            {
                var archiveFiles = CollectArchiveFilesForDelete(request.ArchivePath);
                var warning = zoneFailures > 0
                    ? LocalizationService.F("Cmd.ExtractZoneWarning", "\n\n有 {0} 个已解压文件未能写入来源区域标记（Zone.Identifier）。", zoneFailures).TrimStart()
                    : null;
                var completionOptions = new OperationCompleteOptions(
                    LocalizationService.T("Cmd.ExtractDoneTitle", "解压完成"),
                    request.DestinationDirectory,
                    LocalizationService.F("Cmd.ExtractSummaryCounts", "{0} 个文件夹，{1} 个文件已解压", extractedFolderCount, extractedFileCount),
                    WarningText: warning,
                    DeleteButtonText: archiveFiles.Count > 0 ? LocalizationService.T("Cmd.DeleteArchiveBtn", "删除原压缩包") : null,
                    DeleteConfirmTitle: LocalizationService.T("Cmd.DeleteArchiveBtn", "删除原压缩包"),
                    // Built on every attempt from the number of archive files still on disk (R2-03).
                    DeleteConfirmMessageFactory: remaining => LocalizationService.F("Cmd.DeleteArchiveConfirm", "确定将原压缩包（共 {0} 个文件）移至回收站吗？", remaining),
                    DeleteItemCount: archiveFiles.Count,
                    DeleteConfirmButtonText: LocalizationService.T("Cmd.RecycleButton", "移至回收站"),
                    OnDelete: archiveFiles.Count > 0
                        ? () => RecycleArchiveFilesWithFeedback(archiveFiles)
                        : null,
                    DeleteDoneText: LocalizationService.T("Cmd.ArchiveRecycled", "已将原压缩包移至回收站。"));
                // Refresh when anything was deleted, including a partially failed attempt (R2-03).
                if (ShowCompletionDialog(completionOptions))
                    await RefreshAfterCompletionDeletionAsync().ConfigureAwait(true);
            }
            return true;
        }
        if (dialog.ErrorMessage is not null)
        {
            MessageDialog.Error(DialogOwner, dialog.ErrorMessage, LocalizationService.T("Cmd.ExtractFailedTitle", "解压失败"));
        }
        await Task.CompletedTask;
        return false;
    }

    private bool TryRememberSmartExtractFolder(string folder)
    {
        if (!HelloZip.Core.Settings.SettingsStore.SaveSmartExtractLastFolder(_session.Backend, folder))
        {
            ShowSettingsSaveFailed();
            return false;
        }
        _session.Settings.SmartExtractLastFolder = folder;
        return true;
    }

    private async Task ExecuteSmartExtractAsync(IReadOnlyList<string> archivePaths, bool promptFolder = false)
    {
        if (_engine is null)
            return;
        var startedInFileSystem = _sessionController.Mode == ViewMode.FileSystem;
        var existing = archivePaths.Where(path => File.Exists(path) && ArchiveTypes.IsArchiveFileName(path)).ToList();
        if (existing.Count == 0)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Cmd.SmartExtractNone", "没有找到可解压的压缩包。"), LocalizationService.T("Cmd.SmartExtractTitle", "智能解压"));
            return;
        }
        var settings = _session.Settings;
        var isMulti = existing.Count > 1;
        // Default extraction is always beside the archive. The remembered "last folder" is
        // only a starting point for the explicit "extract to folder" picker; reusing it for
        // --smart-extract / ExtractOnOpen silently sent files to an unrelated old location.
        var archiveDirectory = Path.GetDirectoryName(existing[0]) ?? Environment.CurrentDirectory;
        var baseOut = archiveDirectory;
        if (promptFolder)
        {
            var initialFolder = !string.IsNullOrWhiteSpace(settings.SmartExtractLastFolder)
                ? settings.SmartExtractLastFolder
                : archiveDirectory;
            var picker = new OpenFolderDialog
            {
                Title = LocalizationService.T("Cmd.SmartExtractPickFolder", "选择智能解压目标文件夹"),
                InitialDirectory = Directory.Exists(initialFolder) ? initialFolder : Environment.CurrentDirectory,
            };
            if (picker.ShowDialog(DialogOwner) != true)
                return;
            baseOut = picker.FolderName;
            TryRememberSmartExtractFolder(baseOut);
        }
        string? groupRoot = null;
        var success = 0;
        var totalExtractedFolders = 0;
        var totalExtractedFiles = 0;
        var succeededArchives = new List<string>();
        string? lastDestination = null;
        foreach (var archivePath in existing)
        {
            if (!await OpenArchiveWithPromptAsync(archivePath).ConfigureAwait(true) || _sessionController.Archive is null)
                continue;
            // Data-only encrypted archives need a password at read time; ask before extracting.
            var readPassword = EnsureArchivePasswordForRead();
            if (readPassword is { Length: 0 })
                continue;
            var hasMultipleTopLevel = !_sessionController.Archive.HasSingleTopLevelItem;
            var plan = SmartExtractPolicy.Decide(isMulti, hasMultipleTopLevel, settings);
            string destination;
            try
            {
                if (isMulti && plan.GroupIntoFolder && groupRoot is null)
                    groupRoot = SmartExtractPlanner.ResolveGroupRoot(baseOut);
                // Safe stem + normalized containment live in Core (SmartExtractPolicy): an archive
                // named "...zip" (raw stem "..") can never resolve to the parent of baseOut (HZ-01).
                destination = SmartExtractPlanner.ResolveDestination(baseOut, groupRoot, archivePath, plan.CreateSubFolder);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or InvalidOperationException or IOException)
            {
                MessageDialog.Error(
                    DialogOwner,
                    LocalizationService.F("Cmd.SmartExtractUnsafeDestination", "无法为“{0}”确定安全的解压目标文件夹：{1}", Path.GetFileName(archivePath), exception.Message),
                    LocalizationService.T("Cmd.SmartExtractTitle", "智能解压"));
                continue;
            }
            var strip = plan.CreateSubFolder && _sessionController.Archive.HasSingleTopLevelItem;
            var ok = await ExecuteExtractAsync(
                new ExtractRequest(
                    archivePath, null, destination, strip, ExtractOverwriteMode.Rename,
                    string.IsNullOrEmpty(readPassword) ? null : readPassword, OpenFolderAfter: false,
                    CodePage: _sessionController.ArchiveCodePage),
                quiet: true);
            if (!ok && _sessionController.NeedsPassword)
                _sessionController.ArchivePassword = string.Empty;
            if (ok)
            {
                ++success;
                totalExtractedFolders += _lastExtractFolderCount;
                totalExtractedFiles += _lastExtractFileCount;
                succeededArchives.Add(archivePath);
                lastDestination = destination;
            }
        }
        if (IsUiActive && startedInFileSystem && _sessionController.Mode == ViewMode.Archive)
            _ = LoadFileSystemAsync(_currentDirectory);
        if (IsUiActive && success > 0 && _session.Settings.OpenFolderAfterExtract)
        {
            var folderToOpen = groupRoot ?? (existing.Count == 1 && !string.IsNullOrEmpty(lastDestination) ? lastDestination : baseOut);
            TryOpenFolderInExplorer(folderToOpen);
        }
        if (!_session.Settings.SuppressExtractCompletePrompt || success < existing.Count)
        {
            var archiveFiles = succeededArchives
                .SelectMany(CollectArchiveFilesForDelete)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var completionOptions = new OperationCompleteOptions(
                LocalizationService.T("Cmd.SmartExtractTitle", "智能解压"),
                groupRoot ?? baseOut,
                LocalizationService.F(
                    "Cmd.SmartExtractSummaryCounts",
                    "{0} / {1} 个压缩包 · {2} 个文件夹，{3} 个文件已解压",
                    success, existing.Count, totalExtractedFolders, totalExtractedFiles),
                DeleteButtonText: archiveFiles.Count > 0 ? LocalizationService.T("Cmd.DeleteArchiveBtn", "删除原压缩包") : null,
                DeleteConfirmTitle: LocalizationService.T("Cmd.DeleteArchiveBtn", "删除原压缩包"),
                // Built on every attempt from the number of archive files still on disk (R2-03).
                DeleteConfirmMessageFactory: remaining => LocalizationService.F("Cmd.DeleteArchiveConfirm", "确定将原压缩包（共 {0} 个文件）移至回收站吗？", remaining),
                DeleteItemCount: archiveFiles.Count,
                DeleteConfirmButtonText: LocalizationService.T("Cmd.RecycleButton", "移至回收站"),
                OnDelete: archiveFiles.Count > 0
                    ? () => RecycleArchiveFilesWithFeedback(archiveFiles)
                    : null,
                DeleteDoneText: LocalizationService.T("Cmd.ArchiveRecycled", "已将原压缩包移至回收站。"));
            // Refresh when anything was deleted, including a partially failed attempt (R2-03).
            if (ShowCompletionDialog(completionOptions))
                await RefreshAfterCompletionDeletionAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Refreshes the view after a completion dialog deleted files. If the archive currently open
    /// in Archive mode was one of the deleted files, leave Archive mode and show its parent folder
    /// instead of leaving the window bound to a missing file.
    /// </summary>
    private async Task RefreshAfterCompletionDeletionAsync(string? fileSystemDirectory = null)
    {
        if (!IsUiActive)
            return;
        if (_sessionController.Mode == ViewMode.Archive)
        {
            if (!string.IsNullOrEmpty(_sessionController.ArchivePath) && !File.Exists(_sessionController.ArchivePath))
            {
                var parent = Path.GetDirectoryName(_sessionController.ArchivePath) ?? _currentDirectory;
                _sessionController.Reset();
                await LoadFileSystemAsync(parent).ConfigureAwait(true);
            }
            return;
        }
        await LoadFileSystemAsync(fileSystemDirectory ?? _currentDirectory).ConfigureAwait(true);
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
        => await HandleTestCommandAsync();

    private Task HandleTestCommandAsync()
        => ExecuteSafeAsync(HandleTestCommandCoreAsync, LocalizationService.T("Cmd.TestArchiveTitle", "测试压缩包"));

    private static void TryOpenFolderInExplorer(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true,
            });
        }
        catch
        {
            // Opening Explorer is optional; extraction already succeeded.
        }
    }

    private string? ResolveConfiguredWorkFolder()
        => _session.Settings.WorkFolderMode == 2 && !string.IsNullOrWhiteSpace(_session.Settings.WorkFolderPath)
            ? _session.Settings.WorkFolderPath
            : null;

    private (bool Verified, string? ErrorMessage) VerifyArchiveIntegrityWithProgress(string archivePath, string? password)
    {
        if (_engine is null)
            return (false, LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"));
        var engine = _engine;
        var passwordProvider = string.IsNullOrEmpty(password) ? null : new Func<string?>(() => password);
        var dialog = CreateEngineProgressWindow(
            DialogOwner,
            LocalizationService.T("Cmd.TestingTitle", "正在测试"),
            LocalizationService.F("Cmd.TestingDesc", "正在校验压缩包完整性与密码：{0}", archivePath),
            ctx =>
            {
                using var archive = engine.OpenArchive(archivePath, passwordProvider, codePage: 0);
                archive.Test(new ExtractOptions
                {
                    Control = ctx.Control,
                    Callbacks = new ArchiveCallbacks
                    {
                        Progress = progress => ctx.Report(progress),
                        PasswordProvider = passwordProvider,
                    },
                });
                ctx.SetStatus(LocalizationService.T("Cmd.TestDoneStatus", "测试完成"));
                return Task.CompletedTask;
            },
            sizeUnit: _session.Settings.FileSizeUnit);
        return dialog.Run()
            ? (true, null)
            : (false, dialog.ErrorMessage ?? (dialog.WasCancelled ? LocalizationService.T("Common.Cancel", "取消") : null));
    }

    private async Task HandleTestCommandCoreAsync()
    {
        if (_sessionController.Mode == ViewMode.Archive)
        {
            await RunArchiveTestAsync(_sessionController.ArchivePath, _sessionController.ArchivePassword);
            return;
        }
        var selected = SelectedItems();
        if (!FileSelectionRules.CanExtractOrTest(ViewMode.FileSystem, SelectionInfos(selected)))
        {
            if (selected.Count == 0)
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.TestSelectFirst", "请先打开一个压缩包，或选择要测试的压缩包文件。"), LocalizationService.T("Toolbar.Test", "测试"));
            else
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.TestSingleOnly", "一次仅支持测试一个压缩包。请只选择一个压缩包，或先打开压缩包后再操作。"), LocalizationService.T("Toolbar.Test", "测试"));
            return;
        }
        if (await OpenArchiveWithPromptAsync(selected[0].FullPath).ConfigureAwait(true))
        {
            await RunArchiveTestAsync(_sessionController.ArchivePath, _sessionController.ArchivePassword);
            if (_sessionController.Mode == ViewMode.Archive)
                _ = LoadFileSystemAsync(_currentDirectory);
        }
    }

    private async Task RunArchiveTestAsync(string archivePath, string? password)
    {
        if (_engine is null)
            return;
        var engine = _engine;
        var isCurrentArchive = _sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null &&
            string.Equals(archivePath, _sessionController.ArchivePath, StringComparison.OrdinalIgnoreCase);
        var needsPassword = isCurrentArchive && _sessionController.NeedsPassword;
        var codePage = isCurrentArchive ? _sessionController.ArchiveCodePage : 0;
        var pwd = password;
        // A data-only encrypted archive opens for listing without a password; ask for one here,
        // right before the test actually reads encrypted content.
        if (needsPassword && string.IsNullOrEmpty(pwd))
        {
            var prompted = EnsureArchivePasswordForRead();
            if (prompted is { Length: 0 })
                return;
            pwd = prompted;
        }
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var attemptPassword = pwd;
            var passwordProvider = string.IsNullOrEmpty(attemptPassword) ? null : new Func<string?>(() => attemptPassword);
            var dialog = CreateEngineProgressWindow(
                DialogOwner,
                LocalizationService.T("Cmd.TestingTitle", "正在测试"),
                LocalizationService.F("Cmd.TestingDesc", "正在校验压缩包完整性与密码：{0}", archivePath),
                ctx =>
                {
                    var archive = engine.OpenArchive(archivePath, passwordProvider, codePage);
                    using (archive)
                    {
                        archive.Test(new ExtractOptions
                        {
                            Control = ctx.Control,
                            Callbacks = new ArchiveCallbacks
                            {
                                Progress = progress => ctx.Report(progress),
                                PasswordProvider = passwordProvider,
                            },
                        });
                    }
                    ctx.SetStatus(LocalizationService.T("Cmd.TestDoneStatus", "测试完成"));
                    return Task.CompletedTask;
                },
                sizeUnit: _session.Settings.FileSizeUnit);
            if (dialog.Run())
            {
                if (isCurrentArchive && !string.IsNullOrEmpty(attemptPassword))
                    _sessionController.ArchivePassword = attemptPassword;
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.TestPassed", "测试完成，未发现错误。"), LocalizationService.T("Cmd.TestArchiveTitle", "测试压缩包"));
                return;
            }
            // The cached password did not verify; the next attempt must prompt again.
            if (needsPassword)
                _sessionController.ArchivePassword = string.Empty;
            if (dialog.WasCancelled || attempt == 2 || dialog.ErrorMessage is null ||
                !CredentialErrors.IsCredentialFailure(dialog.ErrorHResult, dialog.ErrorMessage, needsPassword))
            {
                if (dialog.ErrorMessage is not null)
                    MessageDialog.Error(DialogOwner, dialog.ErrorMessage, LocalizationService.T("Cmd.TestFailedTitle", "测试失败"));
                return;
            }
            var retry = TextInputDialog.Prompt(
                DialogOwner, LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                LocalizationService.F("Cmd.TestRetryPassword", "测试失败：{0}\n\n请重新输入密码：", dialog.ErrorMessage),
                isPassword: true);
            if (retry is null)
            {
                MessageDialog.Error(DialogOwner, dialog.ErrorMessage, LocalizationService.T("Cmd.TestFailedTitle", "测试失败"));
                return;
            }
            pwd = retry;
            if (isCurrentArchive)
                _sessionController.ArchivePassword = retry;
        }
        await Task.CompletedTask;
    }

    private Task ExtractHereAsync()
        => ExecuteSafeAsync(ExtractHereCoreAsync, LocalizationService.T("Cmd.ExtractHereTitle", "解压到当前文件夹"));

    private async Task ExtractHereCoreAsync()
    {
        var startedInFileSystem = _sessionController.Mode == ViewMode.FileSystem;
        string archivePath;
        string? password;
        if (_sessionController.Mode == ViewMode.Archive)
        {
            archivePath = _sessionController.ArchivePath;
            password = _sessionController.ArchivePassword;
        }
        else
        {
            var selected = SelectedItems();
            if (!FileSelectionRules.CanExtractOrTest(ViewMode.FileSystem, SelectionInfos(selected)))
            {
                // A multi-selection must never silently extract only its first archive. With no
                // selection the command is disabled, so keep the handler quiet in that case.
                if (selected.Count > 0)
                    MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.ExtractSingleOnly", "一次仅支持解压一个压缩包。请只选择一个压缩包，或先打开压缩包后再操作。"), LocalizationService.T("Cmd.ExtractHereTitle", "解压到当前文件夹"));
                return;
            }
            if (!await OpenArchiveWithPromptAsync(selected[0].FullPath).ConfigureAwait(true))
                return;
            archivePath = _sessionController.ArchivePath;
            password = _sessionController.ArchivePassword;
        }
        if (_sessionController.Archive is null)
            return;
        var indices = SelectedArchiveIndices();
        if (indices is { Count: 0 })
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.NoExtractableItems", "所选项目没有可解压的文件。"), LocalizationService.T("Cmd.ExtractHereTitle", "解压到当前文件夹"));
            if (startedInFileSystem && _sessionController.Mode == ViewMode.Archive)
                _ = LoadFileSystemAsync(_currentDirectory);
            return;
        }
        // Data-only encrypted archives need a password at read time; ask before extracting.
        if (string.IsNullOrEmpty(password) && _sessionController.NeedsPassword)
        {
            var prompted = EnsureArchivePasswordForRead();
            if (prompted is { Length: 0 })
            {
                if (startedInFileSystem && _sessionController.Mode == ViewMode.Archive)
                    _ = LoadFileSystemAsync(_currentDirectory);
                return;
            }
            password = prompted;
        }
        var destination = Path.GetDirectoryName(archivePath) ?? _currentDirectory;
        var extracted = await ExecuteExtractAsync(new ExtractRequest(
            archivePath, indices, destination,
            _sessionController.Archive.HasSingleTopLevelItem, ExtractOverwriteMode.Rename,
            string.IsNullOrEmpty(password) ? null : password, OpenFolderAfter: false,
            CodePage: _sessionController.ArchiveCodePage));
        if (!extracted && _sessionController.NeedsPassword)
        {
            // Most likely a wrong password: forget it so the next attempt asks again.
            _sessionController.ArchivePassword = string.Empty;
        }
        if (startedInFileSystem && _sessionController.Mode == ViewMode.Archive)
            _ = LoadFileSystemAsync(_currentDirectory);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
        => _ = ExecuteSafeAsync(DeleteSelectedCoreAsync, LocalizationService.T("Common.Delete", "删除"));

    private async Task DeleteSelectedCoreAsync()
    {
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;
        if (_sessionController.Mode == ViewMode.Archive)
        {
            var engine = _engine;
            var archive = _sessionController.Archive;
            if (!_sessionController.CanMutateOpenArchive || engine is null || archive is null)
                return;
            if (_sessionController.ArchiveCodePage != 0)
            {
                MessageDialog.Info(DialogOwner,
                    LocalizationService.T(
                        "Cmd.MutateLegacyEncodingUnsupported",
                        "当前压缩包使用自定义文件名编码打开，暂不支持直接修改；请先以“自动”编码重新打开，或解压后再修改。"),
                    LocalizationService.T("Common.Delete", "删除"));
                return;
            }
            var indices = SelectedArchiveIndices();
            if (indices is null)
                return;
            if (indices.Count == 0)
            {
                MessageDialog.Info(DialogOwner,
                    LocalizationService.T("Cmd.NoDeletableItems", "所选项目没有可删除的文件数据。"),
                    LocalizationService.T("Common.Delete", "删除"));
                return;
            }
            var needsPassword = _sessionController.NeedsPassword;
            var previouslyCachedPassword = _sessionController.ArchivePassword;
            var pwd = EnsureArchivePasswordForMutation();
            if (pwd == string.Empty && needsPassword)
                return;
            if (!MessageDialog.Confirm(
                    DialogOwner,
                    LocalizationService.F("Cmd.DeleteEntriesConfirm", "确定从压缩包中永久删除选中的 {0} 个条目吗？", indices.Count),
                    LocalizationService.T("Cmd.DeleteEntriesTitle", "删除压缩包条目"),
                    LocalizationService.T("Common.Delete", "删除")))
                return;
            var arcPath = _sessionController.ArchivePath;
            CancelInlineRename();
            // Release the browsing handle and reset every archive field before the rewrite.
            // The archive is reopened (or the window falls back to the file system) afterwards.
            _sessionController.Reset();
            var progress = CreateEngineProgressWindow(
                DialogOwner, LocalizationService.T("Cmd.DeletingEntriesTitle", "正在删除条目"), Path.GetFileName(arcPath),
                ctx =>
                {
                    engine.DeleteArchiveItems(arcPath, indices, ctx.Control, p => ctx.Report(p), pwd, encryptHeaders: -1);
                    return Task.CompletedTask;
                });
            var mutationSucceeded = progress.Run();
            if (!mutationSucceeded && progress.ErrorMessage is not null)
                MessageDialog.Error(DialogOwner, progress.ErrorMessage, LocalizationService.T("Cmd.DeleteFailedTitle", "删除失败"));
            // A data-only encrypted archive can be reopened for listing with any password, so a
            // successful reopen alone does not prove the password. Feed the outcome into the
            // shared policy: success caches the working password, failure discards a newly
            // prompted one instead of writing it back.
            var credentialFailure = !mutationSucceeded && needsPassword &&
                CredentialErrors.IsCredentialFailure(progress.ErrorHResult, progress.ErrorMessage, needsPassword);
            var reopenPassword = ArchiveSessionController.SelectPasswordForReopenAfterMutation(
                mutationSucceeded, pwd, previouslyCachedPassword, credentialFailure);
            await ReopenArchiveOrFallbackAsync(arcPath, reopenPassword).ConfigureAwait(true);
            return;
        }
        if (_sessionController.Mode != ViewMode.FileSystem)
            return;
        var message = selected.Count == 1
            ? LocalizationService.F("Cmd.RecycleSingleConfirm", "确定将“{0}”移至回收站吗？", selected[0].Name)
            : LocalizationService.F("Cmd.RecycleMultiConfirm", "确定将选中的 {0} 个项目移至回收站吗？", selected.Count);
        if (!MessageDialog.Confirm(DialogOwner, message, LocalizationService.T("Common.Delete", "删除"), LocalizationService.T("Cmd.RecycleButton", "移至回收站")))
            return;
        var outcome = _fileOperations.DeleteFileSystemItemsToRecycleBin(
            selected.Select(item => new FileSystemItemRef(item.Name, item.FullPath, item.IsDirectory)).ToList());
        _ = LoadFileSystemAsync(_currentDirectory);
        if (!outcome.Succeeded)
            MessageDialog.Error(DialogOwner, LocalizationService.F("Cmd.DeletePartialFailed", "部分项目无法删除：\n{0}", string.Join("\n", outcome.Errors)), LocalizationService.T("Common.Delete", "删除"));
    }

    /// <summary>
    /// Reopens an archive after a destructive edit. If reopening fails, explicitly leaves the
    /// window in a consistent file-system state inside the archive's directory instead of
    /// staying in Archive mode with no live archive.
    /// </summary>
    private async Task ReopenArchiveOrFallbackAsync(string archivePath, string? password)
    {
        if (await OpenArchiveWithPromptAsync(archivePath, password, promptOnFailure: false, codePage: _sessionController.ArchiveCodePage).ConfigureAwait(true))
            return;
        // OpenArchiveWithPromptAsync has already shown the error and restored the address text.
        _sessionController.Reset();
        var directory = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            await LoadFileSystemAsync(directory).ConfigureAwait(true);
        else
            RestoreAddressText();
    }

    private void RenameSelected()
        => ExecuteExclusive(RenameSelectedCore, LocalizationService.T("Common.Rename", "重命名"));

    internal void RenameSelectedCore()
    {
        var selected = SelectedItems();
        if (selected.Count != 1)
        {
            // F2 is not gated by the menu's IsEnabled state; explain instead of silently doing
            // nothing when several rows are selected.
            if (selected.Count > 1)
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.RenameSingleOnly", "一次仅支持重命名一个项目。请只选择一个项目。"), LocalizationService.T("Common.Rename", "重命名"));
            return;
        }
        var target = selected[0];
        if (_sessionController.Mode == ViewMode.Archive)
        {
            if (!_sessionController.CanMutateOpenArchive)
            {
                MessageDialog.Info(DialogOwner,
                    LocalizationService.T("Cmd.RenameReadOnlyArchive", "当前压缩包为只读格式，无法重命名其中的项目。"),
                    LocalizationService.T("Common.Rename", "重命名"));
                return;
            }
            if (_sessionController.ArchiveCodePage != 0)
            {
                MessageDialog.Info(DialogOwner,
                    LocalizationService.T(
                        "Cmd.MutateLegacyEncodingUnsupported",
                        "当前压缩包使用自定义文件名编码打开，暂不支持直接修改；请先以“自动”编码重新打开，或解压后再修改。"),
                    LocalizationService.T("Common.Rename", "重命名"));
                return;
            }
            // ZIPs commonly contain only "dir/file.txt" and no directory entry of their own.
            // The UI still projects "dir" as a folder, but there is no archive entry to rename
            // (and renaming would require prefix-rewriting every child). Fail fast with an
            // explanation instead of opening an editor that can only fail on commit.
            if (FileOperationService.FindArchiveEntryIndexForRename(
                    _sessionController.ArchiveEntries, target.ArchiveIndex, target.RelativePath) is null)
            {
                CancelInlineRename();
                MessageDialog.Error(DialogOwner, LocalizationService.T("Cmd.RenameVirtualMissing", "该文件夹由压缩包中的文件路径推导而来，没有独立的目录条目，无法重命名。"), LocalizationService.T("Common.Rename", "重命名"));
                return;
            }
        }
        _renameTarget = target;
        // Capture the navigation context so a stale target can never be applied to a different
        // directory/archive/prefix if some path forgot to cancel the bar.
        _renameContextDirectory = _currentDirectory;
        _renameContextArchivePath = _sessionController.ArchivePath;
        _renameContextArchivePrefix = _sessionController.ArchivePrefix;
        RenameTextBox.Text = _renameTarget.Name;
        RenameBar.Visibility = Visibility.Visible;
        // The gate has disabled RootLayout while this handler runs; queue the focus and apply
        // it when the layout is enabled again (inputs must go to the rename box immediately).
        FocusWhenIdle(RenameTextBox);
        if (!_renameTarget.IsDirectory)
        {
            var dot = _renameTarget.Name.LastIndexOf('.');
            if (dot > 0)
                RenameTextBox.Select(0, dot);
            else
                RenameTextBox.SelectAll();
        }
        else
        {
            RenameTextBox.SelectAll();
        }
    }

    private void RenameCancel_Click(object sender, RoutedEventArgs e)
    {
        CancelInlineRename();
        FileList.Focus();
    }

    /// <summary>
    /// Cancels an in-progress inline rename and hides the rename bar. Called on every
    /// navigation, refresh, archive open and mode switch so a stale target is never committed.
    /// </summary>
    private void CancelInlineRename()
    {
        _renameTarget = null;
        _renameContextDirectory = string.Empty;
        _renameContextArchivePath = string.Empty;
        _renameContextArchivePrefix = string.Empty;
        RenameBar.Visibility = Visibility.Collapsed;
    }

    private void RenameTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            CommitInlineRename();
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            RenameCancel_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void RenameConfirm_Click(object sender, RoutedEventArgs e) => CommitInlineRename();

    private void CommitInlineRename()
        => _ = ExecuteSafeAsync(CommitInlineRenameCoreAsync, LocalizationService.T("Common.Rename", "重命名"));

    internal async Task CommitInlineRenameCoreAsync()
    {
        var item = _renameTarget;
        if (item is null)
        {
            CancelInlineRename();
            return;
        }
        // Never act on a stale target: the item must still be in the current list and the
        // view context captured by RenameSelected must still be the one on screen.
        // The target must still be the single selected row, not merely still present in the
        // list: selecting B while A's rename editor is open must never rename A. (SelectionChanged
        // already cancels the editor; this is the second line of defence for programmatic paths.)
        var currentSelection = SelectedItems();
        var contextValid = _allItems.Contains(item) &&
            currentSelection.Count == 1 && ReferenceEquals(currentSelection[0], item) &&
            (_sessionController.Mode == ViewMode.Archive
                ? string.Equals(_sessionController.ArchivePath, _renameContextArchivePath, StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(_sessionController.ArchivePrefix, _renameContextArchivePrefix, StringComparison.OrdinalIgnoreCase)
                : PathSafety.IsSamePath(_currentDirectory, _renameContextDirectory));
        if (!contextValid)
        {
            CancelInlineRename();
            return;
        }
        var validation = _fileOperations.ValidateRenameName(RenameTextBox.Text, item.Name, ShowFileOperationError, out var newName);
        if (validation == NameValidationResult.Unchanged)
        {
            CancelInlineRename();
            return;
        }
        if (validation == NameValidationResult.Invalid)
            return;
        if (_sessionController.Mode == ViewMode.Archive)
        {
            var engine = _engine;
            var archive = _sessionController.Archive;
            if (!_sessionController.CanMutateOpenArchive || engine is null || archive is null)
            {
                CancelInlineRename();
                return;
            }
            if (_sessionController.ArchiveCodePage != 0)
            {
                CancelInlineRename();
                MessageDialog.Info(DialogOwner,
                    LocalizationService.T(
                        "Cmd.MutateLegacyEncodingUnsupported",
                        "当前压缩包使用自定义文件名编码打开，暂不支持直接修改；请先以“自动”编码重新打开，或解压后再修改。"),
                    LocalizationService.T("Common.Rename", "重命名"));
                return;
            }
            var targetIdx = FileOperationService.FindArchiveEntryIndexForRename(
                _sessionController.ArchiveEntries, item.ArchiveIndex, item.RelativePath);
            if (targetIdx is null)
            {
                CancelInlineRename();
                MessageDialog.Error(DialogOwner, LocalizationService.T("Cmd.RenameVirtualMissing", "该文件夹由压缩包中的文件路径推导而来，没有独立的目录条目，无法重命名。"), LocalizationService.T("Common.Rename", "重命名"));
                return;
            }
            var needsPassword = _sessionController.NeedsPassword;
            var previouslyCachedPassword = _sessionController.ArchivePassword;
            var pwd = EnsureArchivePasswordForMutation();
            if (pwd == string.Empty && needsPassword)
            {
                CancelInlineRename();
                return;
            }
            var newRel = FileOperationService.BuildArchiveRenameRelativePath(_renameContextArchivePrefix, newName);
            var arcPath = _sessionController.ArchivePath;
            CancelInlineRename();
            // Reset every archive field before the rewrite; afterwards reopen or fall back to FS.
            _sessionController.Reset();
            var progress = CreateEngineProgressWindow(
                DialogOwner, LocalizationService.T("Cmd.RenamingTitle", "正在重命名条目"), item.Name + " → " + newName,
                ctx =>
                {
                    engine.RenameArchiveItem(arcPath, targetIdx.Value, newRel, ctx.Control, p => ctx.Report(p), pwd, encryptHeaders: -1);
                    return Task.CompletedTask;
                });
            var mutationSucceeded = progress.Run();
            if (!mutationSucceeded && progress.ErrorMessage is not null)
                MessageDialog.Error(DialogOwner, progress.ErrorMessage, LocalizationService.T("Cmd.RenameFailedTitle", "重命名失败"));
            var credentialFailure = !mutationSucceeded && needsPassword &&
                CredentialErrors.IsCredentialFailure(progress.ErrorHResult, progress.ErrorMessage, needsPassword);
            var reopenPassword = ArchiveSessionController.SelectPasswordForReopenAfterMutation(
                mutationSucceeded, pwd, previouslyCachedPassword, credentialFailure);
            await ReopenArchiveOrFallbackAsync(arcPath, reopenPassword).ConfigureAwait(true);
            return;
        }
        if (!_fileOperations.RenameFileSystemItem(item.FullPath, _renameContextDirectory, newName, item.IsDirectory, ShowFileOperationError))
            return;
        CancelInlineRename();
        await LoadFileSystemAsync(_currentDirectory).ConfigureAwait(true);
        SelectFileByName(newName);
        FocusWhenIdle(FileList);
    }

    private void ShowFileOperationError(string message, string title)
        => MessageDialog.Error(DialogOwner, message, title);

    private void CreateNewFolder()
        => _ = ExecuteSafeAsync(CreateNewFolderCoreAsync, LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));

    private async Task CreateNewFolderCoreAsync()
    {
        if (_sessionController.Mode != ViewMode.FileSystem)
            return;
        var title = LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹");
        var label = LocalizationService.T("Cmd.NewFolderLabel", "文件夹名称：");
        // Start with the familiar default. After an invalid name or an existing file/folder the
        // dialog is shown again prefilled with what the user typed, so a conflict never silently
        // reuses the old folder and never makes the user retype the name.
        var proposedName = LocalizationService.T("Cmd.NewFolderDefault", "新建文件夹");
        while (true)
        {
            var entered = TextInputDialog.Prompt(DialogOwner, title, label, proposedName);
            if (entered is null)
                return;
            var result = _fileOperations.CreateNewFolder(_currentDirectory, entered, ShowFileOperationError);
            if (result == NewFolderResult.Created)
            {
                await LoadFileSystemAsync(_currentDirectory).ConfigureAwait(true);
                SelectFileByName(entered);
                return;
            }
            if (result is NewFolderResult.InvalidName or NewFolderResult.AlreadyExists)
            {
                proposedName = entered;
                continue;
            }
            return;
        }
    }

    private void SetClipboardFiles(bool cut)
    {
        if (_sessionController.Mode != ViewMode.FileSystem)
            return;
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;
        var files = new StringCollection();
        foreach (var item in selected)
        {
            if (!string.IsNullOrEmpty(item.FullPath))
                files.Add(item.FullPath);
        }
        try
        {
            var data = new DataObject();
            data.SetFileDropList(files);
            var effect = BitConverter.GetBytes(cut ? 2 : 5);
            data.SetData("Preferred DropEffect", new MemoryStream(effect));
            Clipboard.SetDataObject(data, true);
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Cmd.ClipboardWriteFailed", "无法写入剪贴板：{0}", exception.Message), LocalizationService.T("Cmd.ClipboardTitle", "剪贴板"));
        }
    }

    private void PasteClipboard()
        => ExecuteExclusive(PasteClipboardCore, LocalizationService.T("Cmd.PasteTitle", "粘贴"));

    private void PasteClipboardCore()
    {
        if (_sessionController.Mode != ViewMode.FileSystem || string.IsNullOrEmpty(_currentDirectory))
            return;
        try
        {
            if (!Clipboard.ContainsFileDropList())
            {
                MessageDialog.Info(DialogOwner,
                    LocalizationService.T("Cmd.ClipboardNoFiles", "剪贴板中没有可粘贴的文件。"),
                    LocalizationService.T("Cmd.PasteTitle", "粘贴"));
                return;
            }
            var files = Clipboard.GetFileDropList();
            var cut = false;
            var effectData = Clipboard.GetData("Preferred DropEffect");
            if (effectData is MemoryStream stream)
            {
                var bytes = stream.ToArray();
                if (bytes.Length >= 4)
                    cut = (BitConverter.ToInt32(bytes, 0) & 2) != 0;
            }
            else if (effectData is byte[] bytes && bytes.Length >= 4)
            {
                cut = (BitConverter.ToInt32(bytes, 0) & 2) != 0;
            }
            var currentDirectory = _currentDirectory;
            var plan = _fileOperations.PlanPaste(currentDirectory, files.Cast<string?>(), ConfirmFileOverwrite);
            var workItems = plan.Items;
            var errors = plan.Errors;
            var completedAll = true;
            if (workItems.Count > 0)
            {
                var progress = CreateLocalProgressWindow(
                    DialogOwner,
                    LocalizationService.T("Cmd.PasteTitle", "粘贴"),
                    currentDirectory,
                    ctx =>
                    {
                        for (var i = 0; i < workItems.Count; i++)
                        {
                            if (ctx.Control.IsCancellationRequested)
                            {
                                completedAll = false;
                                break;
                            }
                            var item = workItems[i];
                            var name = Path.GetFileName(item.Source.TrimEnd('\\', '/'));
                            ctx.SetStatus(name);
                            ctx.Report(new ArchiveProgress((ulong)i, (ulong)workItems.Count, name, 0UL));
                            try
                            {
                                FileOperationService.ExecuteTransferItem(item, cut);
                            }
                            catch (Exception exception)
                            {
                                lock (errors)
                                    errors.Add(name + ": " + exception.Message);
                            }
                            ctx.Report(new ArchiveProgress((ulong)(i + 1), (ulong)workItems.Count, name, 0UL));
                        }
                        ctx.Report(new ArchiveProgress((ulong)workItems.Count, (ulong)workItems.Count, string.Empty, 0UL));
                        return Task.CompletedTask;
                    },
                    countItems: true,
                    sizeUnit: _session.Settings.FileSizeUnit);
                if (!progress.Run())
                    completedAll = false;
                if (!progress.Succeeded && !progress.WasCancelled && !string.IsNullOrEmpty(progress.ErrorMessage))
                    errors.Add(progress.ErrorMessage);
            }
            if (FileOperationService.ShouldClearClipboard(cut, errors.Count, plan.SkippedOrCancelled, completedAll))
                Clipboard.Clear();
            _ = LoadFileSystemAsync(currentDirectory);
            if (errors.Count > 0)
                MessageDialog.Error(DialogOwner, LocalizationService.F("Cmd.PastePartialFailed", "部分项目无法粘贴：\n{0}", string.Join("\n", errors)), LocalizationService.T("Cmd.PasteTitle", "粘贴"));
        }
        catch (Exception exception)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.F("Cmd.ClipboardReadFailed", "无法读取剪贴板：{0}", exception.Message), LocalizationService.T("Cmd.PasteTitle", "粘贴"));
        }
    }

    private bool ConfirmFileOverwrite(string targetPath)
        => MessageDialog.Confirm(
            DialogOwner,
            LocalizationService.F("Cmd.ConfirmOverwriteMsg", "目标位置已存在同名文件：\n{0}\n\n是否覆盖该文件？", targetPath),
            LocalizationService.T("Cmd.ConfirmOverwriteTitle", "确认覆盖"),
            LocalizationService.T("Common.Overwrite", "覆盖"));

    private void OpenArchiveEntryCore(FileItemViewModel item)
    {
        if (_sessionController.Archive is null || item.ArchiveIndex is null || _engine is null)
            return;
        var confirmed = MessageDialog.Confirm(
            DialogOwner,
            LocalizationService.T(
                "Cmd.OpenEntryTempConfirm",
                "该条目将被解压到临时目录，并用默认程序或已配置的查看器打开。\n\n对临时副本的修改不会写回压缩包，退出 HelloZip 后临时目录会被清理。\n\n是否继续？"),
            LocalizationService.T("Cmd.OpeningEntryTitle", "正在打开条目"),
            LocalizationService.T("Common.Ok", "确定"));
        if (!confirmed)
            return;
        var engine = _engine;
        var archivePath = _sessionController.ArchivePath;
        var codePage = _sessionController.ArchiveCodePage;
        var entryIndex = item.ArchiveIndex.Value;
        var relativePath = item.RelativePath.Replace('/', '\\');
        var tempRoot = Path.Combine(ResolveWorkBaseDirectory(), "HelloZip", "Open", Guid.NewGuid().ToString("N"));
        _session.RegisterTempDirectory(tempRoot);
        var opened = false;
        var committed = new List<string>();
        var committedLock = new object();
        // Mark-of-the-Web is applied inside the commit callback while the native handles pin the
        // temporary file; a post-extraction path-based pass would be redirectable (HZ-08).
        var zonePropagator = new ZoneIdPropagator(archivePath, _session.Settings.PropagateZoneId);
        for (var attempt = 0; attempt < 3 && !opened; attempt++)
        {
            // Data-only encrypted archives open without a password; ask right before extraction.
            // string.Empty is the sentinel for "user cancelled a required prompt".
            var readPassword = EnsureArchivePasswordForRead();
            if (readPassword is { Length: 0 })
                return;
            var attemptPassword = readPassword;
            var passwordProvider = string.IsNullOrEmpty(attemptPassword) ? null : new Func<string?>(() => attemptPassword);
            lock (committedLock)
                committed.Clear();
            var zoneFailures = 0;
            var dialog = CreateEngineProgressWindow(
                DialogOwner, LocalizationService.T("Cmd.OpeningEntryTitle", "正在打开条目"), item.Name,
                ctx =>
                {
                    var archive = engine.OpenArchive(archivePath, passwordProvider, codePage);
                    using (archive)
                    {
                        archive.Extract(tempRoot, new ExtractOptions
                        {
                            Indices = new[] { entryIndex },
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
                    }
                    // The count is checked after Extract returns (not inside the callback): the
                    // native bridge may swallow exceptions raised by FileCommitted.
                    ThrowIfZonePropagationFailed(Volatile.Read(ref zoneFailures));
                    return Task.CompletedTask;
                });
            if (dialog.Run())
            {
                opened = true;
                break;
            }
            // A failed read of an encrypted archive most likely means the password was wrong.
            if (_sessionController.NeedsPassword)
                _sessionController.ArchivePassword = string.Empty;
            if (dialog.WasCancelled || attempt == 2 || dialog.ErrorMessage is null ||
                !CredentialErrors.IsCredentialFailure(dialog.ErrorHResult, dialog.ErrorMessage, _sessionController.NeedsPassword))
            {
                if (dialog.ErrorMessage is not null)
                    MessageDialog.Error(DialogOwner, dialog.ErrorMessage, LocalizationService.T("Cmd.OpenEntryFailedTitle", "打开条目失败"));
                return;
            }
            var retry = TextInputDialog.Prompt(
                DialogOwner, LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                LocalizationService.F("Cmd.OpenEntryRetryPassword", "无法打开条目“{0}”：{1}\n\n请重新输入密码：", item.Name, dialog.ErrorMessage),
                isPassword: true);
            if (retry is null)
            {
                MessageDialog.Error(DialogOwner, dialog.ErrorMessage, LocalizationService.T("Cmd.OpenEntryFailedTitle", "打开条目失败"));
                return;
            }
            _sessionController.ArchivePassword = retry;
        }
        if (!opened)
            return;
        string extracted;
        lock (committedLock)
            extracted = committed.FirstOrDefault() ?? Path.Combine(tempRoot, relativePath);
        if (File.Exists(extracted))
        {
            // The zone marker was already written in FileCommitted before the handle was released.
            try
            {
                var viewer = _session.Settings.ViewerPath;
                if (!string.IsNullOrWhiteSpace(viewer) && File.Exists(viewer))
                    ExternalToolLauncher.Start(viewer, CommandLineHelper.QuoteArgument(extracted));
                else
                    Process.Start(new ProcessStartInfo(extracted) { UseShellExecute = true });
            }
            catch (Exception exception)
            {
                MessageDialog.Error(DialogOwner, LocalizationService.F("Cmd.OpenExtractedFailed", "无法打开已解压的条目：{0}", exception.Message), LocalizationService.T("Msg.OpenFileTitle", "打开文件"));
            }
        }
    }

    private void OptionsButton_Click(object sender, RoutedEventArgs e)
        => ExecuteExclusive(OptionsButtonCore, LocalizationService.T("Toolbar.Options", "设置"));

    private void MoreShortcuts_Click(object sender, RoutedEventArgs e) => ShowShortcutHelp();

    private void ShowShortcutHelp()
    {
        var title = LocalizationService.T("Main.ShortcutHelpTitle", "快捷键帮助");
        var body = LocalizationService.T(
            "Main.ShortcutHelpBody",
            "F1  显示快捷键帮助\nF2  重命名\nDelete  删除\nCtrl+C / Ctrl+X / Ctrl+V  复制 / 剪切 / 粘贴\nCtrl+A  全选\nBackspace  上一级\nF5  刷新\nCtrl+L / Alt+D  聚焦地址栏\nAlt+Left / 鼠标侧键 / 浏览器后退键  后退\nAlt+Right / 鼠标侧键 / 浏览器前进键  前进");
        if (InfoNoticeSink is { } sink)
        {
            sink(body, title);
            return;
        }
        MessageDialog.Info(DialogOwner, body, title);
    }

    private void OptionsButtonCore()
    {
        var dialog = new SettingsWindow(DialogOwner!, _session);
        dialog.ShowDialog();
    }

    private void MoreSplit_Click(object sender, RoutedEventArgs e)
        => ExecuteExclusive(MoreSplitCore, LocalizationService.T("Cmd.SplitDoneTitle", "分卷完成"));

    private void MoreSplitCore()
    {
        var mode = _sessionController.Mode;
        if (mode != ViewMode.FileSystem)
            return;
        var selected = SelectedItems();
        if (!FileSelectionRules.CanSplit(mode, SelectionInfos(selected), selected.Count == 1 ? selected[0].Name : null))
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.SplitSingleSelection", "分卷一次仅支持处理一个文件。请只选择一个非 .001 分卷的文件，或取消选择后使用文件选择器。"), LocalizationService.T("Cmd.SplitDoneTitle", "分卷完成"));
            return;
        }
        var file = selected.Count == 1 ? selected[0].FullPath : null;
        if (string.IsNullOrEmpty(file))
        {
            var picker = new OpenFileDialog
            {
                Title = LocalizationService.T("Cmd.SplitPickFile", "选择要分卷的文件"),
                Filter = LocalizationService.T("Common.AllFilesFilter", "所有文件 (*.*)|*.*"),
            };
            if ((DialogOwner is { } pickerOwner ? picker.ShowDialog(pickerOwner) : picker.ShowDialog()) != true)
                return;
            file = picker.FileName;
        }
        var dialog = new SplitWindow(DialogOwner!, file, combineMode: false);
        if (dialog.ShowDialog() != true)
            return;
        var parts = 0;
        var progress = CreateLocalProgressWindow(
            DialogOwner, LocalizationService.T("Cmd.SplittingTitle", "正在分卷文件"), Path.GetFileName(file),
            ctx =>
            {
                parts = FileSplitter.Split(file, dialog.DestinationPath, dialog.VolumeBytes,
                    progress: (done, total, cur) => ctx.Report(new ArchiveProgress(done, total, cur, 0)),
                    control: ctx.Control);
                return Task.CompletedTask;
            });
        if (progress.Run())
        {
            _ = LoadFileSystemAsync(_currentDirectory);
            MessageDialog.Info(DialogOwner, LocalizationService.F("Cmd.SplitDoneMsg", "已生成 {0} 个分卷到：\n{1}", parts, dialog.DestinationPath), LocalizationService.T("Cmd.SplitDoneTitle", "分卷完成"));
        }
        else if (progress.ErrorMessage is not null)
        {
            MessageDialog.Error(DialogOwner, progress.ErrorMessage, LocalizationService.T("Cmd.SplitFailedTitle", "分卷失败"));
        }
    }

    private void MoreCombine_Click(object sender, RoutedEventArgs e)
        => ExecuteExclusive(MoreCombineCore, LocalizationService.T("Cmd.CombineDoneTitle", "合并完成"));

    private void MoreCombineCore()
    {
        var mode = _sessionController.Mode;
        if (mode != ViewMode.FileSystem)
            return;
        var selected = SelectedItems();
        if (!FileSelectionRules.CanCombine(mode, SelectionInfos(selected), selected.Count == 1 ? selected[0].Name : null))
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.CombineSingleSelection", "合并分卷一次仅支持选择一个 .001 起始分卷。请只选择一个 .001 文件，或取消选择后使用文件选择器。"), LocalizationService.T("Cmd.CombineDoneTitle", "合并完成"));
            return;
        }
        var file = selected.Count == 1 ? selected[0].FullPath : null;
        if (string.IsNullOrEmpty(file))
        {
            var picker = new OpenFileDialog
            {
                Title = LocalizationService.T("Cmd.CombinePickFile", "选择第一个分卷文件（.001）"),
                Filter = LocalizationService.T("Cmd.CombineFilter", "分卷文件 (*.001)|*.001|所有文件 (*.*)|*.*"),
            };
            if ((DialogOwner is { } pickerOwner ? picker.ShowDialog(pickerOwner) : picker.ShowDialog()) != true)
                return;
            file = picker.FileName;
        }
        var dialog = new SplitWindow(DialogOwner!, file, combineMode: true);
        if (dialog.ShowDialog() != true)
            return;
        var progress = CreateLocalProgressWindow(
            DialogOwner, LocalizationService.T("Cmd.CombiningTitle", "正在合并分卷"), Path.GetFileName(file),
            ctx =>
            {
                FileSplitter.Combine(file, dialog.DestinationPath,
                    progress: (done, total, cur) => ctx.Report(new ArchiveProgress(done, total, cur, 0)),
                    control: ctx.Control);
                return Task.CompletedTask;
            });
        if (progress.Run())
        {
            _ = LoadFileSystemAsync(_currentDirectory);
            MessageDialog.Info(DialogOwner, LocalizationService.F("Cmd.CombineDoneMsg", "合并完成：\n{0}", dialog.DestinationPath), LocalizationService.T("Cmd.CombineDoneTitle", "合并完成"));
        }
        else if (progress.ErrorMessage is not null)
        {
            MessageDialog.Error(DialogOwner, progress.ErrorMessage, LocalizationService.T("Cmd.CombineFailedTitle", "合并失败"));
        }
    }

    private void ShowProperties()
        => ExecuteExclusive(ShowPropertiesCore, LocalizationService.T("Cmd.PropertiesTitle", "属性"));

    private void ShowPropertiesCore()
    {
        if (_sessionController.Mode == ViewMode.Archive && _sessionController.Archive is not null)
        {
            var files = _sessionController.ArchiveEntries.Count(entry => !entry.IsDirectory);
            var directories = _sessionController.ArchiveEntries.Count - files;
            var total = _sessionController.ArchiveEntries.Aggregate(0UL, (sum, entry) => sum + (!entry.IsDirectory ? entry.Size : 0));
            var packed = File.Exists(_sessionController.ArchivePath) ? (ulong)new FileInfo(_sessionController.ArchivePath).Length : 0;
            new ArchiveInfoWindow(
                DialogOwner!, _sessionController.ArchivePath, _sessionController.Archive.FormatName, _sessionController.ArchiveEntries.Count, files, directories,
                total, packed, _sessionController.Archive.HasSingleTopLevelItem, _sessionController.ArchiveEntries.Any(entry => entry.IsEncrypted),
                _session.Settings.FileSizeUnit).ShowDialog();
            return;
        }
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;

        // 文件系统模式统一使用 Windows 资源管理器的原生属性表（支持单选与多选，
        // 属性页由 shell 根据真实文件/文件夹动态生成）。这不需要任何安装或注册。
        var owner = DialogOwner is { } propertyOwner ? new WindowInteropHelper(propertyOwner).Handle : IntPtr.Zero;
        if (ShellItemProperties.TryShow(owner, selected.Select(item => item.FullPath).ToList()))
            return;

        if (selected.Count == 1)
        {
            var item = selected[0];
            var info = LocalizationService.F("Cmd.PropertiesFallback", "名称：{0}\n路径：{1}\n类型：{2}", item.Name, item.FullPath, item.TypeText);
            if (!item.IsDirectory)
                info += LocalizationService.F("Cmd.PropertiesSizeLine", "\n大小：{0}", item.SizeText);
            info += LocalizationService.F("Cmd.PropertiesModifiedLine", "\n修改时间：{0}", item.ModifiedText);
            MessageDialog.Info(DialogOwner, info, LocalizationService.T("Cmd.PropertiesTitle", "属性"));
        }
        else if (selected.Count > 1)
        {
            MessageDialog.Error(
                DialogOwner,
                LocalizationService.F("Cmd.PropertiesMultiFailed", "无法打开这 {0} 个项目的系统属性窗口，项目可能已被移动或删除。", selected.Count),
                LocalizationService.T("Cmd.PropertiesTitle", "属性"));
        }
    }

    private void HashSelected()
        => ExecuteExclusive(HashSelectedCore, LocalizationService.T("Toolbar.Hash", "哈希校验"));

    private void HashSelectedCore()
    {
        var mode = _sessionController.Mode;
        var selected = SelectedItems();
        if (!FileSelectionRules.CanHash(mode, SelectionInfos(selected)))
        {
            // The command is disabled in these cases. Tell a caller that got here anyway (for
            // example a future shortcut) that no item was silently picked out of a multi-selection.
            if (mode == ViewMode.FileSystem && selected.Count > 0)
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.HashSingleOnly", "一次仅支持对一个文件计算哈希。请只选择一个文件。"), LocalizationService.T("Toolbar.Hash", "哈希校验"));
            return;
        }
        new HashWindow(DialogOwner, selected[0].FullPath).ShowDialog();
    }

    private void ContextMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string key })
            return;
        switch (key)
        {
            case "open": OpenSelected(); break;
            case "rename": RenameSelected(); break;
            case "delete": DeleteSelected(); break;
            case "copy": SetClipboardFiles(cut: false); break;
            case "cut": SetClipboardFiles(cut: true); break;
            case "paste": PasteClipboard(); break;
            case "newfolder": CreateNewFolder(); break;
            case "addtoarchive": AddButton_Click(AddButton, new RoutedEventArgs()); break;
            case "extract": _ = HandleExtractCommandAsync(); break;
            case "extracthere": _ = ExtractHereAsync(); break;
            case "testarchive": _ = HandleTestCommandAsync(); break;
            case "hash": HashSelected(); break;
            case "properties": ShowProperties(); break;
        }
    }
}
