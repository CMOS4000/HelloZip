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
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Hz = HelloZip.Core;
using VBFileSystem = Microsoft.VisualBasic.FileIO.FileSystem;

namespace HelloZip;

public partial class MainWindow
{
    public void HandleExternalArgs(string[] args)
    {
        try
        {
            if (args is null)
                return;
            if (args.Length == 0)
            {
                // Secondary launch without arguments only asks the primary instance to surface.
                EnsureShownForInteractive();
                return;
            }
            var options = AppOptions.Parse(args);
            if (options.SelfTest)
                return;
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
                _ = ExecuteSafeAsync(() => RunCliCommandAsync(options));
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
        _externalActionDepth++;
        try
        {
            await ExecuteSafeAsync(() => RunCliCommandAsync(commandOptions));
        }
        finally
        {
            _externalActionDepth--;
            _activeHeadlessCommands--;
            if (_headlessMode && _activeHeadlessCommands == 0 && !IsVisible)
                Application.Current.Shutdown();
        }
    }

    private async Task RunStartupCommandAsync()
        => await RunCliCommandAsync(_options);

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
                        LoadFileSystem(path);
                    else if (File.Exists(path) && ArchiveTypes.IsArchiveFileName(path))
                        OpenArchiveWithPrompt(path);
                    else if (File.Exists(path))
                    {
                        LoadFileSystem(Path.GetDirectoryName(path) ?? Environment.CurrentDirectory);
                        SelectFileByName(Path.GetFileName(path));
                    }
                    break;
                case CliCommand.Compress:
                    await AddToArchivePathsAsync(paths.Select(Path.GetFullPath).ToList());
                    break;
                case CliCommand.Extract:
                    if (File.Exists(paths[0]) && OpenArchiveWithPrompt(Path.GetFullPath(paths[0])))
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
                        if (File.Exists(testPath) && OpenArchiveWithPrompt(testPath))
                            await RunArchiveTestAsync(_archivePath, _archivePassword);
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

    private void SelectFileByName(string name)
    {
        var match = _viewItems.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return;
        FileList.SelectedItems.Clear();
        FileList.SelectedItem = match;
        if (FileList.ItemContainerGenerator.ContainerFromItem(match) is ListViewItem container)
            container.BringIntoView();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != ViewMode.FileSystem)
            return;
        var selected = SelectedItems();
        var paths = selected.Count > 0
            ? selected.Select(item => item.FullPath).ToList()
            : (Directory.GetParent(_currentDirectory) is null ? [] : new List<string> { _currentDirectory });
        if (paths.Count == 0)
        {
            MessageDialog.Info(this, LocalizationService.T("Cmd.AddSelectFirst", "请先选择要压缩的文件或文件夹。"), LocalizationService.T("Common.Add", "添加"));
            return;
        }
        _ = ExecuteSafeAsync(() => AddToArchivePathsAsync(paths), LocalizationService.T("Common.Add", "添加"));
    }

    private async Task AddToArchivePathsAsync(IReadOnlyList<string> paths)
    {
        if (_engine is null)
        {
            MessageDialog.Error(DialogOwner, _session.EngineError ?? LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"), LocalizationService.T("Common.Add", "添加"));
            return;
        }
        if (paths.Count == 0 || paths.Any(path => !File.Exists(path) && !Directory.Exists(path)))
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Cmd.InputMissing", "部分输入路径不存在。"), LocalizationService.T("Common.Add", "添加"));
            return;
        }
        var dialog = new CreateArchiveWindow(DialogOwner, _session, paths);
        if (dialog.ShowDialog() != true || dialog.Request is not { } request)
            return;
        await ExecuteCreateAsync(request);
    }

    private async Task ExecuteCreateAsync(CreateArchiveRequest request)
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
                        "已跳过“压缩后删除源”：输出归档位于选中的源文件/文件夹内（或与源文件相同），删除源会把刚生成的归档一并删除，因此所有源文件均已保留。");
                    request = request with { DeleteAfterToRecycleBin = false };
                    break;
                }
            }
        }
        // Windows cannot replace the archive file while our browsing handle is open.
        // Release it just for the rewrite, then always reopen below (success, failure or cancel).
        var reopenArchiveAfterAppend = request.AppendExisting && _mode == ViewMode.Archive && _archive is not null &&
            string.Equals(_archivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase);
        if (reopenArchiveAfterAppend)
        {
            _archive!.Dispose();
            _archive = null;
        }
        void RecoverArchiveAfterAppend()
        {
            if (_mode != ViewMode.Archive || _archive is not null ||
                !string.Equals(_archivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase))
                return;
            if (!OpenArchiveWithPrompt(request.OutputArchivePath, request.Password, promptOnFailure: false))
                LoadFileSystem(Path.GetDirectoryName(request.OutputArchivePath) ?? _currentDirectory);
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
                        "分卷创建要求目标归档尚不存在（已存在同名分卷文件，例如 .001）。请先移走或重命名已有分卷，或更改输出名称/位置。"),
                    LocalizationService.T("Create.Title", "新建压缩文件"));
                return;
            }
            overwrite = MessageDialog.Confirm(
                DialogOwner,
                LocalizationService.F(
                    "Cmd.ConfirmReplaceArchive",
                    "目标文件“{0}”已存在。\n替换会保留原归档，直到新归档完整写入成功后才会生效。",
                    Path.GetFileName(request.OutputArchivePath)),
                LocalizationService.T("Create.Title", "新建压缩文件"),
                LocalizationService.T("Common.Replace", "替换"));
            if (!overwrite)
                return;
        }
        var options = request.Options +
            (request.AppendExisting ? ";append=1" : overwrite ? ";overwrite=1" : string.Empty);
        var engine = _engine;
        var tempSfxSource = request.CreateSfx
            ? request.OutputArchivePath + $".hz-sfx-src-{Environment.ProcessId}-{Guid.NewGuid():N}.7z"
            : null;
        var archiveTarget = tempSfxSource ?? request.OutputArchivePath;
        var inputFolderCount = 0;
        var inputFileCount = 0;
        var dialog = new ProgressWindow(
            DialogOwner,
            LocalizationService.T("Cmd.CompressingTitle", "正在压缩"),
            LocalizationService.F(
                "Cmd.CompressingDesc",
                "正在创建 {0}{1} 归档：{2}",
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
                    (inputFolderCount, inputFileCount) = CountInputPaths(request.InputPaths);
                    ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                        engine,
                        request.InputPaths,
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
                        SfxBuilder.Build(archiveTarget, request.OutputArchivePath, request.SfxModulePath,
                            deleteSourceArchive: true, overwriteExisting: overwrite);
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
            });
        if (dialog.Run())
        {
            if (request.DeleteAfterToRecycleBin && !request.AppendExisting)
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
                        "未找到刚生成的输出归档，已跳过“压缩后删除源”并将所有源文件保留。");
                }
            }
            if (IsVisible && _mode == ViewMode.Archive && string.Equals(_archivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase))
                RecoverArchiveAfterAppend();
            else if (IsVisible && _mode == ViewMode.FileSystem)
                LoadFileSystem(Path.GetDirectoryName(request.OutputArchivePath) ?? _currentDirectory);

            var hasWarning = deleteAfterBlockedMessage is not null;
            if (!_session.Settings.SuppressCompressCompletePrompt || hasWarning)
            {
                var archivePaths = CollectArchiveOutputFiles(request.OutputArchivePath, request.CreateSfx, request.Options);
                var totalArchiveBytes = SumFileSizes(archivePaths);
                var hashTarget = archivePaths.FirstOrDefault();
                var canOfferDeleteSources = !request.DeleteAfterToRecycleBin &&
                    !request.AppendExisting &&
                    request.InputPaths.Count > 0 &&
                    request.InputPaths.All(src => DeleteSourcePolicy.CanRecycle(src, request.OutputArchivePath, request.CreateSfx, request.Options));
                var completeDialog = new OperationCompleteDialog(
                    DialogOwner,
                    new OperationCompleteOptions(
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
                        HashButtonText: LocalizationService.T("Cmd.CompressHashBtn", "压缩包哈希")));
                completeDialog.ShowDialog();
                // Refresh when anything was deleted, including a partially failed attempt (R2-03).
                if (completeDialog.DeletedAny && IsVisible && _mode == ViewMode.FileSystem)
                    LoadFileSystem(Path.GetDirectoryName(request.OutputArchivePath) ?? _currentDirectory);
            }
        }
        else if (dialog.ErrorMessage is not null)
        {
            if (IsVisible && request.AppendExisting && _mode == ViewMode.Archive && string.Equals(_archivePath, request.OutputArchivePath, StringComparison.OrdinalIgnoreCase))
                RecoverArchiveAfterAppend();
            MessageDialog.Error(DialogOwner, dialog.ErrorMessage, LocalizationService.T("Cmd.CompressFailedTitle", "压缩失败"));
        }
        else if (IsVisible && request.AppendExisting)
        {
            RecoverArchiveAfterAppend();
        }
        await Task.CompletedTask;
    }

    private async Task ExecuteCreateIndividuallyAsync(CreateArchiveRequest request)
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
                targets.Add((src, dst, DeleteSourcePolicy.ArchiveOutputExists(dst, request.CreateSfx, request.Options), wrapTar));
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
                    "以下项目会输出到同一个压缩文件，已取消分别压缩（未创建任何归档，也未删除任何源文件）：\n{0}\n\n请分别压缩，或先重命名其中一个项目。",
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
                        "目标文件夹中已存在同名压缩文件，而分卷压缩不能覆盖已有归档。请先移走或重命名已存在的归档，或更换输出文件夹。"),
                    LocalizationService.T("Cmd.EachTitle", "分别压缩"));
                return;
            }
            overwrite = MessageDialog.Confirm(
                DialogOwner,
                LocalizationService.F(
                    "Cmd.EachReplaceConfirm",
                    "目标文件夹中已存在 {0} 个同名压缩文件。\n是否替换这些已存在的归档？",
                    targets.Count(t => t.Exists)),
                LocalizationService.T("Cmd.EachTitle", "分别压缩"),
                LocalizationService.T("Common.Replace", "替换"));
            if (!overwrite)
                return;
        }
        var engine = _engine;
        var succeeded = new List<(string Input, string Output)>();
        var errors = new List<string>();
        var totalFolders = 0;
        var totalFiles = 0;
        var dialog = new ProgressWindow(
            DialogOwner,
            LocalizationService.T("Cmd.EachProgressTitle", "正在分别压缩"),
            LocalizationService.F("Cmd.EachProgressDesc", "共 {0} 个项目 → {1}", targets.Count, outDir),
            ctx =>
            {
                (totalFolders, totalFiles) = CountInputPaths(targets.Select(t => t.Input));
                for (var i = 0; i < targets.Count; i++)
                {
                    if (ctx.Control.IsCancellationRequested)
                        break;
                    var (src, dst, existedAtCheck, wrapTar) = targets[i];
                    var tempSfx = request.CreateSfx
                        ? dst + $".hz-sfx-src-{Environment.ProcessId}-{Guid.NewGuid():N}-{i}.7z"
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
                        ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                            engine,
                            [src],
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
                                deleteSourceArchive: true, overwriteExisting: existedAtCheck);
                        if (!DeleteSourcePolicy.ArchiveOutputExists(dst, request.CreateSfx, request.Options))
                        {
                            // Volume creation writes only "<dst>.001/.002/…", not the base path.
                            var expectedOutput = !request.CreateSfx && DeleteSourcePolicy.OptionsContainVolume(request.Options)
                                ? dst + ".001"
                                : dst;
                            throw new IOException(LocalizationService.F("Cmd.EachOutputMissing", "压缩已结束，但未找到输出归档：{0}", expectedOutput));
                        }
                        succeeded.Add((src, dst));
                    }
                    catch (Exception ex)
                    {
                        if (ctx.Control.IsCancellationRequested)
                            throw;
                        errors.Add($"{Path.GetFileName(src)}: {ex.Message}");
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
        if (errors.Count == 0 && dialog.ErrorMessage is not null && !dialog.WasCancelled)
            errors.Add(dialog.ErrorMessage);

        var skippedRecycle = new List<string>();
        var deleteFailures = new List<string>();
        var deleteToRecycleBin = _session.Settings.DeleteSourceToRecycleBin;
        if (request.DeleteAfterToRecycleBin)
        {
            foreach (var (src, dst) in succeeded)
            {
                // Recycle a source only when this run really produced its own archive and that
                // archive is not inside the source (which would recycle the new archive too).
                if (!DeleteSourcePolicy.ArchiveOutputExists(dst, request.CreateSfx, request.Options))
                {
                    skippedRecycle.Add(LocalizationService.F("Cmd.EachRecycleMissing", "{0}（未找到输出归档）", Path.GetFileName(src)));
                    continue;
                }
                if (DeleteSourcePolicy.IsOutputInsideInput(src, dst))
                {
                    skippedRecycle.Add(LocalizationService.F("Cmd.EachRecycleInside", "{0}（输出归档位于其目录树内或与其相同）", Path.GetFileName(src)));
                    continue;
                }
                var deletion = SourceDeletionService.Delete([src], deleteToRecycleBin);
                foreach (var failure in deletion.Failures)
                    deleteFailures.Add(LocalizationService.F("Cmd.EachDeleteFailedItem", "{0}（{1}）", Path.GetFileName(src), failure.Message));
            }
        }
        if (IsVisible && _mode == ViewMode.FileSystem)
            LoadFileSystem(outDir);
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
                    "\n\n以下源文件/文件夹未删除（删除会移除刚生成的归档或没有对应输出）：\n{0}",
                    string.Join("\n", skippedRecycle)));
            }
            if (deleteFailures.Count > 0)
            {
                summary.Append(LocalizationService.F(
                    "Cmd.EachDeleteFailedHeader",
                    "\n\n以下源文件/文件夹未能删除（仍保留在磁盘上）：\n{0}",
                    string.Join("\n", deleteFailures)));
            }
            if (errors.Count > 0 || deleteFailures.Count > 0)
                MessageDialog.Error(DialogOwner, summary.ToString(), LocalizationService.T("Cmd.EachTitle", "分别压缩"));
            else
                MessageDialog.Info(DialogOwner, summary.ToString(), LocalizationService.T("Cmd.EachTitle", "分别压缩"));
        }
        else if (!dialog.WasCancelled && !_session.Settings.SuppressCompressCompletePrompt && succeeded.Count > 0)
        {
            var recyclable = succeeded
                .Where(pair => !request.DeleteAfterToRecycleBin && DeleteSourcePolicy.CanRecycle(pair.Input, pair.Output, request.CreateSfx, request.Options))
                .Select(pair => pair.Input)
                .ToList();
            var hashTarget = succeeded.Count == 1
                ? CollectArchiveOutputFiles(succeeded[0].Output, request.CreateSfx, request.Options).FirstOrDefault()
                : null;
            var completeDialog = new OperationCompleteDialog(
                DialogOwner,
                new OperationCompleteOptions(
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
                    HashButtonText: LocalizationService.T("Cmd.CompressHashBtn", "压缩包哈希")));
            completeDialog.ShowDialog();
            // Refresh when anything was deleted, including a partially failed attempt (R2-03).
            if (completeDialog.DeletedAny && IsVisible && _mode == ViewMode.FileSystem)
                LoadFileSystem(outDir);
        }
        await Task.CompletedTask;
    }

    private static (int Folders, int Files) CountInputPaths(IEnumerable<string> inputPaths)
    {
        var folders = 0;
        var files = 0;
        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        foreach (var raw in inputPaths)
        {
            try
            {
                if (Directory.Exists(raw))
                {
                    folders++;
                    foreach (var entry in Directory.EnumerateFileSystemEntries(raw, "*", enumOptions))
                    {
                        if (Directory.Exists(entry))
                            folders++;
                        else
                            files++;
                    }
                }
                else if (File.Exists(raw))
                {
                    files++;
                }
            }
            catch
            {
                // Best-effort count only; never fail the archive operation.
            }
        }
        return (folders, files);
    }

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

    private async Task HandleExtractCommandAsync()
    {
        if (_mode == ViewMode.Archive)
        {
            await ShowExtractWindowForCurrentArchiveAsync();
            return;
        }
        var selectedArchives = SelectedItems().Where(item => !item.IsDirectory && item.IsArchive).ToList();
        if (selectedArchives.Count == 0)
        {
            MessageDialog.Info(this, LocalizationService.T("Cmd.ExtractSelectFirst", "请先打开一个压缩包，或选择要解压的压缩包文件。"), LocalizationService.T("Toolbar.Extract", "提取"));
            return;
        }
        if (OpenArchiveWithPrompt(selectedArchives[0].FullPath))
        {
            await ShowExtractWindowForCurrentArchiveAsync();
            // Extract/Test invoked from the file list are contextual actions; return to
            // the folder the user was browsing instead of leaving them inside the archive.
            if (_mode == ViewMode.Archive)
                LoadFileSystem(_currentDirectory);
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
            foreach (var entry in _archiveEntries)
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
        if (_archive is null)
            return;
        var indices = SelectedArchiveIndices();
        if (indices is { Count: 0 })
        {
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.NoExtractableItems", "所选项目没有可提取的文件。"), LocalizationService.T("Toolbar.Extract", "提取"));
            return;
        }
        // Do not pre-prompt for a password here: an unverified entry from a pre-prompt would be
        // cached and then pre-filled into ExtractWindow, which would keep failing with that wrong
        // password. ExtractWindow has its own password input / password book; only a password that
        // is already known for the open archive is offered as the initial value (may be empty).
        var dialog = new ExtractWindow(
            DialogOwner, _session, _archivePath, indices, _archive.HasSingleTopLevelItem, _archivePassword);
        if (dialog.ShowDialog() == true && dialog.Request is { } request)
            await ExecuteExtractAsync(request);
    }

    private static string UniquePath(string destination)
        => ArchiveWorkflowHelper.GetUniquePath(destination, maxAttempts: 9999, fallbackToGuid: true)!;

    private int _lastExtractFolderCount;
    private int _lastExtractFileCount;

    private async Task<bool> ExecuteExtractAsync(ExtractRequest request, bool quiet = false)
    {
        if (_engine is null)
            return false;
        if (request.Indices is { Count: 0 })
        {
            // An empty selection must never be treated as "null = extract everything".
            MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.NoExtractableItems", "所选项目没有可提取的文件。"), LocalizationService.T("Cmd.ExtractTitle", "解压"));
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
                var ow = new OverwriteWindow(DialogOwner, context, _session.Settings.FileSizeUnit);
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
        var dialog = new ProgressWindow(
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
                var archive = engine.OpenArchive(request.ArchivePath, passwordProvider);
                using (archive)
                {
                    ctx.SetStatus(LocalizationService.T("Cmd.WritingExtracted", "正在写入解压结果…"));
                    archive.Extract(request.DestinationDirectory, new ExtractOptions
                    {
                        Indices = request.Indices,
                        StripSingleTopFolder = request.StripSingleTopFolder,
                        Control = ctx.Control,
                        Callbacks = callbacks,
                    });
                }
                ctx.SetStatus(LocalizationService.T("Cmd.ExtractDoneTitle", "解压完成"));
                return Task.CompletedTask;
            });
        var extractSucceeded = dialog.Run();
        // Keep the in-memory password cache in sync with what actually happened. On success,
        // remember the password that worked (for example one typed into the Extract dialog); on
        // failure/cancellation, drop a cached password for an encrypted archive so the next read
        // prompts or re-asks instead of retrying an unverified wrong password.
        var requestIsCurrentArchive = _mode == ViewMode.Archive && _archive is not null &&
            string.Equals(_archivePath, request.ArchivePath, StringComparison.OrdinalIgnoreCase);
        if (extractSucceeded)
        {
            if (requestIsCurrentArchive && !string.IsNullOrEmpty(request.Password))
                _archivePassword = request.Password;
        }
        else if (requestIsCurrentArchive && ArchiveNeedsPassword())
        {
            _archivePassword = string.Empty;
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
            if (IsVisible && _mode == ViewMode.FileSystem)
                LoadFileSystem(_currentDirectory);
            if (request.OpenFolderAfter)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = request.DestinationDirectory,
                        UseShellExecute = true,
                    });
                }
                catch
                {
                    // Opening Explorer is optional; extraction already succeeded.
                }
            }
            if (!quiet && (!_session.Settings.SuppressExtractCompletePrompt || zoneFailures > 0))
            {
                var archiveFiles = CollectArchiveFilesForDelete(request.ArchivePath);
                var warning = zoneFailures > 0
                    ? LocalizationService.F("Cmd.ExtractZoneWarning", "\n\n有 {0} 个已解压文件未能写入来源区域标记（Zone.Identifier）。", zoneFailures).TrimStart()
                    : null;
                var completeDialog = new OperationCompleteDialog(
                    DialogOwner,
                    new OperationCompleteOptions(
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
                        DeleteDoneText: LocalizationService.T("Cmd.ArchiveRecycled", "已将原压缩包移至回收站。")));
                completeDialog.ShowDialog();
                // Refresh when anything was deleted, including a partially failed attempt (R2-03).
                if (completeDialog.DeletedAny && IsVisible && _mode == ViewMode.FileSystem)
                    LoadFileSystem(_currentDirectory);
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

    private async Task ExecuteSmartExtractAsync(IReadOnlyList<string> archivePaths, bool promptFolder = false)
    {
        if (_engine is null)
            return;
        var startedInFileSystem = _mode == ViewMode.FileSystem;
        var existing = archivePaths.Where(path => File.Exists(path) && ArchiveTypes.IsArchiveFileName(path)).ToList();
        if (existing.Count == 0)
        {
            MessageDialog.Error(DialogOwner, LocalizationService.T("Cmd.SmartExtractNone", "没有找到可解压的压缩包。"), LocalizationService.T("Cmd.SmartExtractTitle", "智能解压"));
            return;
        }
        var settings = _session.Settings;
        var isMulti = existing.Count > 1;
        var baseOut = !string.IsNullOrWhiteSpace(settings.SmartExtractLastFolder)
            ? settings.SmartExtractLastFolder
            : (Path.GetDirectoryName(existing[0]) ?? Environment.CurrentDirectory);
        if (promptFolder)
        {
            var picker = new OpenFolderDialog
            {
                Title = LocalizationService.T("Cmd.SmartExtractPickFolder", "选择智能解压目标文件夹"),
                InitialDirectory = Directory.Exists(baseOut) ? baseOut : Environment.CurrentDirectory,
            };
            if (picker.ShowDialog(DialogOwner) != true)
                return;
            baseOut = picker.FolderName;
            settings.SmartExtractLastFolder = baseOut;
            HelloZip.Core.Settings.SettingsStore.SaveSmartExtractLastFolder(_session.Backend, baseOut);
        }
        string? groupRoot = null;
        var success = 0;
        var totalExtractedFolders = 0;
        var totalExtractedFiles = 0;
        var succeededArchives = new List<string>();
        foreach (var archivePath in existing)
        {
            if (!OpenArchiveWithPrompt(archivePath) || _archive is null)
                continue;
            // Data-only encrypted archives need a password at read time; ask before extracting.
            var readPassword = EnsureArchivePasswordForRead();
            if (readPassword is { Length: 0 })
                continue;
            var hasMultipleTopLevel = !_archive.HasSingleTopLevelItem;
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
            var strip = plan.CreateSubFolder && _archive.HasSingleTopLevelItem;
            var ok = await ExecuteExtractAsync(
                new ExtractRequest(
                    archivePath, null, destination, strip, ExtractOverwriteMode.Rename,
                    string.IsNullOrEmpty(readPassword) ? null : readPassword, OpenFolderAfter: false),
                quiet: true);
            if (!ok && ArchiveNeedsPassword())
                _archivePassword = string.Empty;
            if (ok)
            {
                ++success;
                totalExtractedFolders += _lastExtractFolderCount;
                totalExtractedFiles += _lastExtractFileCount;
                succeededArchives.Add(archivePath);
            }
        }
        if (IsVisible && startedInFileSystem && _mode == ViewMode.Archive)
            LoadFileSystem(_currentDirectory);
        if (!_session.Settings.SuppressExtractCompletePrompt || success < existing.Count)
        {
            var archiveFiles = succeededArchives
                .SelectMany(CollectArchiveFilesForDelete)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var completeDialog = new OperationCompleteDialog(
                DialogOwner,
                new OperationCompleteOptions(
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
                    DeleteDoneText: LocalizationService.T("Cmd.ArchiveRecycled", "已将原压缩包移至回收站。")));
            completeDialog.ShowDialog();
            // Refresh when anything was deleted, including a partially failed attempt (R2-03).
            if (completeDialog.DeletedAny && IsVisible && _mode == ViewMode.FileSystem)
                LoadFileSystem(_currentDirectory);
        }
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
        => await HandleTestCommandAsync();

    private async Task HandleTestCommandAsync()
    {
        if (_mode == ViewMode.Archive)
        {
            await RunArchiveTestAsync(_archivePath, _archivePassword);
            return;
        }
        var archive = SelectedItems().FirstOrDefault(item => !item.IsDirectory && item.IsArchive);
        if (archive is null)
        {
            MessageDialog.Info(this, LocalizationService.T("Cmd.TestSelectFirst", "请先打开一个压缩包，或选择要测试的压缩包文件。"), LocalizationService.T("Toolbar.Test", "测试"));
            return;
        }
        if (OpenArchiveWithPrompt(archive.FullPath))
        {
            await RunArchiveTestAsync(_archivePath, _archivePassword);
            if (_mode == ViewMode.Archive)
                LoadFileSystem(_currentDirectory);
        }
    }

    private async Task RunArchiveTestAsync(string archivePath, string? password)
    {
        if (_engine is null)
            return;
        var engine = _engine;
        var isCurrentArchive = _mode == ViewMode.Archive && _archive is not null &&
            string.Equals(archivePath, _archivePath, StringComparison.OrdinalIgnoreCase);
        var needsPassword = isCurrentArchive && ArchiveNeedsPassword();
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
            var dialog = new ProgressWindow(
                DialogOwner,
                LocalizationService.T("Cmd.TestingTitle", "正在测试"),
                LocalizationService.F("Cmd.TestingDesc", "正在校验压缩包完整性与密码：{0}", archivePath),
                ctx =>
                {
                    var archive = engine.OpenArchive(archivePath, passwordProvider);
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
                });
            if (dialog.Run())
            {
                if (isCurrentArchive && !string.IsNullOrEmpty(attemptPassword))
                    _archivePassword = attemptPassword;
                MessageDialog.Info(DialogOwner, LocalizationService.T("Cmd.TestPassed", "测试完成，未发现错误。"), LocalizationService.T("Cmd.TestArchiveTitle", "测试压缩包"));
                return;
            }
            // The cached password did not verify; the next attempt must prompt again.
            if (needsPassword)
                _archivePassword = string.Empty;
            if (dialog.WasCancelled || !needsPassword || attempt == 2 || dialog.ErrorMessage is null)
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
                _archivePassword = retry;
        }
        await Task.CompletedTask;
    }

    private async Task ExtractHereAsync()
    {
        var startedInFileSystem = _mode == ViewMode.FileSystem;
        string archivePath;
        string? password;
        if (_mode == ViewMode.Archive)
        {
            archivePath = _archivePath;
            password = _archivePassword;
        }
        else
        {
            var archive = SelectedItems().FirstOrDefault(item => !item.IsDirectory && item.IsArchive);
            if (archive is null)
                return;
            if (!OpenArchiveWithPrompt(archive.FullPath))
                return;
            archivePath = _archivePath;
            password = _archivePassword;
        }
        if (_archive is null)
            return;
        var indices = SelectedArchiveIndices();
        if (indices is { Count: 0 })
        {
            MessageDialog.Info(this, LocalizationService.T("Cmd.NoExtractableItems", "所选项目没有可提取的文件。"), LocalizationService.T("Cmd.ExtractHereTitle", "解压到当前文件夹"));
            if (startedInFileSystem && _mode == ViewMode.Archive)
                LoadFileSystem(_currentDirectory);
            return;
        }
        // Data-only encrypted archives need a password at read time; ask before extracting.
        if (string.IsNullOrEmpty(password) && ArchiveNeedsPassword())
        {
            var prompted = EnsureArchivePasswordForRead();
            if (prompted is { Length: 0 })
            {
                if (startedInFileSystem && _mode == ViewMode.Archive)
                    LoadFileSystem(_currentDirectory);
                return;
            }
            password = prompted;
        }
        var destination = Path.GetDirectoryName(archivePath) ?? _currentDirectory;
        var extracted = await ExecuteExtractAsync(new ExtractRequest(
            archivePath, indices, destination,
            _archive.HasSingleTopLevelItem, ExtractOverwriteMode.Rename,
            string.IsNullOrEmpty(password) ? null : password, OpenFolderAfter: false));
        if (!extracted && ArchiveNeedsPassword())
        {
            // Most likely a wrong password: forget it so the next attempt asks again.
            _archivePassword = string.Empty;
        }
        if (startedInFileSystem && _mode == ViewMode.Archive)
            LoadFileSystem(_currentDirectory);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
    {
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;
        if (_mode == ViewMode.Archive)
        {
            if (!CanMutateOpenArchive() || _engine is null || _archive is null)
                return;
            var indices = SelectedArchiveIndices();
            if (indices is null || indices.Count == 0)
                return;
            var pwd = EnsureArchivePasswordForMutation();
            if (pwd == string.Empty && (_archiveEntries.Any(entry => entry.IsEncrypted) || _archive.HeadersEncrypted))
                return;
            if (!MessageDialog.Confirm(
                    this,
                    LocalizationService.F("Cmd.DeleteEntriesConfirm", "确定从压缩包中永久删除选中的 {0} 个条目吗？", indices.Count),
                    LocalizationService.T("Cmd.DeleteEntriesTitle", "删除归档条目"),
                    LocalizationService.T("Common.Delete", "删除")))
                return;
            var arcPath = _archivePath;
            var engine = _engine;
            CancelInlineRename();
            // Release the browsing handle and reset every archive field before the rewrite.
            // The archive is reopened (or the window falls back to the file system) afterwards.
            ResetArchiveState();
            var progress = new ProgressWindow(
                this, LocalizationService.T("Cmd.DeletingEntriesTitle", "正在删除条目"), Path.GetFileName(arcPath),
                ctx =>
                {
                    engine.DeleteArchiveItems(arcPath, indices, ctx.Control, p => ctx.Report(p), pwd, encryptHeaders: -1);
                    return Task.CompletedTask;
                });
            if (!progress.Run() && progress.ErrorMessage is not null)
                MessageDialog.Error(this, progress.ErrorMessage, LocalizationService.T("Cmd.DeleteFailedTitle", "删除失败"));
            ReopenArchiveOrFallback(arcPath, pwd);
            return;
        }
        if (_mode != ViewMode.FileSystem)
            return;
        var message = selected.Count == 1
            ? LocalizationService.F("Cmd.RecycleSingleConfirm", "确定将“{0}”移至回收站吗？", selected[0].Name)
            : LocalizationService.F("Cmd.RecycleMultiConfirm", "确定将选中的 {0} 个项目移至回收站吗？", selected.Count);
        if (!MessageDialog.Confirm(this, message, LocalizationService.T("Common.Delete", "删除"), LocalizationService.T("Cmd.RecycleButton", "移至回收站")))
            return;
        var errors = new List<string>();
        foreach (var item in selected)
        {
            try
            {
                if (item.IsDirectory)
                    VBFileSystem.DeleteDirectory(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                else
                    VBFileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            }
            catch (Exception exception)
            {
                errors.Add(item.Name + ": " + exception.Message);
            }
        }
        LoadFileSystem(_currentDirectory);
        if (errors.Count > 0)
            MessageDialog.Error(this, LocalizationService.F("Cmd.DeletePartialFailed", "部分项目无法删除：\n{0}", string.Join("\n", errors)), LocalizationService.T("Common.Delete", "删除"));
    }

    /// <summary>
    /// Reopens an archive after a destructive edit. If reopening fails, explicitly leaves the
    /// window in a consistent file-system state inside the archive's directory instead of
    /// staying in Archive mode with no live archive.
    /// </summary>
    private void ReopenArchiveOrFallback(string archivePath, string? password)
    {
        if (OpenArchiveWithPrompt(archivePath, password, promptOnFailure: false))
            return;
        // OpenArchiveWithPrompt has already shown the error and restored the address text.
        ResetArchiveState();
        var directory = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            LoadFileSystem(directory);
        else
            RestoreAddressText();
    }

    private void RenameSelected()
    {
        var selected = SelectedItems();
        if (selected.Count != 1)
            return;
        if (_mode == ViewMode.Archive && !CanMutateOpenArchive())
            return;
        _renameTarget = selected[0];
        // Capture the navigation context so a stale target can never be applied to a different
        // directory/archive/prefix if some path forgot to cancel the bar.
        _renameContextDirectory = _currentDirectory;
        _renameContextArchivePath = _archivePath;
        _renameContextArchivePrefix = _archivePrefix;
        RenameTextBox.Text = _renameTarget.Name;
        RenameBar.Visibility = Visibility.Visible;
        RenameTextBox.Focus();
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
    {
        var item = _renameTarget;
        var newName = (RenameTextBox.Text ?? string.Empty).Trim();
        if (item is null)
        {
            CancelInlineRename();
            return;
        }
        // Never act on a stale target: the item must still be in the current list and the
        // view context captured by RenameSelected must still be the one on screen.
        var contextValid = _allItems.Contains(item) &&
            (_mode == ViewMode.Archive
                ? string.Equals(_archivePath, _renameContextArchivePath, StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(_archivePrefix, _renameContextArchivePrefix, StringComparison.OrdinalIgnoreCase)
                : PathSafety.IsSamePath(_currentDirectory, _renameContextDirectory));
        if (!contextValid)
        {
            CancelInlineRename();
            return;
        }
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, item.Name, StringComparison.Ordinal))
        {
            CancelInlineRename();
            return;
        }
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.Contains('\\') || newName.Contains('/'))
        {
            MessageDialog.Error(this, LocalizationService.T("Common.InvalidChars", "名称包含无效字符。"), LocalizationService.T("Common.Rename", "重命名"));
            return;
        }
        if (_mode == ViewMode.Archive)
        {
            if (!CanMutateOpenArchive() || _engine is null || _archive is null)
            {
                CancelInlineRename();
                return;
            }
            uint? targetIdx = item.ArchiveIndex;
            if (targetIdx is null)
            {
                var prefix = item.RelativePath.Replace('\\', '/').TrimEnd('/');
                var match = _archiveEntries.FirstOrDefault(e =>
                    string.Equals(e.RelativePath.Replace('\\', '/').TrimEnd('/'), prefix, StringComparison.OrdinalIgnoreCase));
                targetIdx = match?.Index;
            }
            if (targetIdx is null)
            {
                MessageDialog.Error(this, LocalizationService.T("Cmd.RenameVirtualMissing", "无法定位该虚拟目录对应的归档条目。"), LocalizationService.T("Common.Rename", "重命名"));
                return;
            }
            var pwd = EnsureArchivePasswordForMutation();
            if (pwd == string.Empty && (_archiveEntries.Any(entry => entry.IsEncrypted) || _archive.HeadersEncrypted))
            {
                CancelInlineRename();
                return;
            }
            var newRel = _renameContextArchivePrefix + newName;
            var arcPath = _archivePath;
            var engine = _engine;
            CancelInlineRename();
            // Reset every archive field before the rewrite; afterwards reopen or fall back to FS.
            ResetArchiveState();
            var progress = new ProgressWindow(
                this, LocalizationService.T("Cmd.RenamingTitle", "正在重命名条目"), item.Name + " → " + newName,
                ctx =>
                {
                    engine.RenameArchiveItem(arcPath, targetIdx.Value, newRel, ctx.Control, p => ctx.Report(p), pwd, encryptHeaders: -1);
                    return Task.CompletedTask;
                });
            if (!progress.Run() && progress.ErrorMessage is not null)
                MessageDialog.Error(this, progress.ErrorMessage, LocalizationService.T("Cmd.RenameFailedTitle", "重命名失败"));
            ReopenArchiveOrFallback(arcPath, pwd);
            return;
        }
        // Use the item's own path as the source (not current directory + old name) and the
        // validated context directory as the destination.
        var target = Path.Combine(_renameContextDirectory, newName);
        if (File.Exists(target) || Directory.Exists(target))
        {
            MessageDialog.Error(this, LocalizationService.T("Cmd.ItemExists", "同名项目已存在。"), LocalizationService.T("Common.Rename", "重命名"));
            return;
        }
        try
        {
            if (item.IsDirectory)
                Directory.Move(item.FullPath, target);
            else
                File.Move(item.FullPath, target);
            CancelInlineRename();
            LoadFileSystem(_currentDirectory);
            SelectFileByName(newName);
            FileList.Focus();
        }
        catch (Exception exception)
        {
            MessageDialog.Error(this, LocalizationService.F("Cmd.RenameFailedMsg", "重命名失败：{0}", exception.Message), LocalizationService.T("Common.Rename", "重命名"));
        }
    }

    private void CreateNewFolder()
    {
        if (_mode != ViewMode.FileSystem)
            return;
        var name = TextInputDialog.Prompt(
            this,
            LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"),
            LocalizationService.T("Cmd.NewFolderLabel", "文件夹名称："),
            LocalizationService.T("Cmd.NewFolderDefault", "新建文件夹"));
        if (string.IsNullOrWhiteSpace(name))
            return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') || name.Contains('/'))
        {
            MessageDialog.Error(this, LocalizationService.T("Common.InvalidChars", "名称包含无效字符。"), LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.Combine(_currentDirectory, name));
            LoadFileSystem(_currentDirectory);
            SelectFileByName(name);
        }
        catch (Exception exception)
        {
            MessageDialog.Error(this, LocalizationService.F("Cmd.NewFolderFailed", "无法创建文件夹：{0}", exception.Message), LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));
        }
    }

    private void SetClipboardFiles(bool cut)
    {
        if (_mode != ViewMode.FileSystem)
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
            MessageDialog.Error(this, LocalizationService.F("Cmd.ClipboardWriteFailed", "无法写入剪贴板：{0}", exception.Message), LocalizationService.T("Cmd.ClipboardTitle", "剪贴板"));
        }
    }

    private void PasteClipboard()
    {
        if (_mode != ViewMode.FileSystem || string.IsNullOrEmpty(_currentDirectory))
            return;
        try
        {
            if (!Clipboard.ContainsFileDropList())
                return;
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
            var errors = new List<string>();
            foreach (string? source in files)
            {
                if (string.IsNullOrEmpty(source) || (!File.Exists(source) && !Directory.Exists(source)))
                    continue;
                var target = Path.Combine(_currentDirectory, Path.GetFileName(source.TrimEnd('\\', '/')));
                if (PathSafety.IsSamePath(source, target))
                    continue;
                try
                {
                    if (Directory.Exists(source))
                    {
                        if (PathSafety.IsSameOrDescendant(target, source))
                            throw new IOException(LocalizationService.T("Cmd.MoveOrCopyIntoSelf", "不能将文件夹移动或复制到自身或自身的子目录中"));
                        if (Directory.Exists(target) || File.Exists(target))
                            throw new IOException(LocalizationService.T("Cmd.TargetFolderExists", "目标文件夹已存在"));
                        if (cut)
                            Directory.Move(source, target);
                        else
                            FileTreeCopier.CopyDirectory(source, target);
                    }
                    else
                    {
                        if (cut)
                        {
                            if (File.Exists(target) && !ConfirmFileOverwrite(target))
                                continue;
                            File.Move(source, target, overwrite: true);
                        }
                        else
                        {
                            if (File.Exists(target) && !ConfirmFileOverwrite(target))
                                continue;
                            File.Copy(source, target, overwrite: true);
                        }
                    }
                }
                catch (Exception exception)
                {
                    errors.Add(Path.GetFileName(source) + ": " + exception.Message);
                }
            }
            if (cut && errors.Count == 0)
                Clipboard.Clear();
            LoadFileSystem(_currentDirectory);
            if (errors.Count > 0)
                MessageDialog.Error(this, LocalizationService.F("Cmd.PastePartialFailed", "部分项目无法粘贴：\n{0}", string.Join("\n", errors)), LocalizationService.T("Cmd.PasteTitle", "粘贴"));
        }
        catch (Exception exception)
        {
            MessageDialog.Error(this, LocalizationService.F("Cmd.ClipboardReadFailed", "无法读取剪贴板：{0}", exception.Message), LocalizationService.T("Cmd.PasteTitle", "粘贴"));
        }
    }

    private bool ConfirmFileOverwrite(string targetPath)
        => MessageDialog.Confirm(
            this,
            LocalizationService.F("Cmd.ConfirmOverwriteMsg", "目标位置已存在同名文件：\n{0}\n\n是否覆盖该文件？", targetPath),
            LocalizationService.T("Cmd.ConfirmOverwriteTitle", "确认覆盖"),
            LocalizationService.T("Common.Overwrite", "覆盖"));

    private async void OpenArchiveEntry(FileItemViewModel item)
    {
        if (_archive is null || item.ArchiveIndex is null || _engine is null)
            return;
        var engine = _engine;
        var archivePath = _archivePath;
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
            var dialog = new ProgressWindow(
                this, LocalizationService.T("Cmd.OpeningEntryTitle", "正在打开条目"), item.Name,
                ctx =>
                {
                    var archive = engine.OpenArchive(archivePath, passwordProvider);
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
                                    zonePropagator.Propagate(path);
                                },
                            },
                        });
                    }
                    return Task.CompletedTask;
                });
            if (dialog.Run())
            {
                opened = true;
                break;
            }
            // A failed read of an encrypted archive most likely means the password was wrong.
            if (ArchiveNeedsPassword())
                _archivePassword = string.Empty;
            if (dialog.WasCancelled || !ArchiveNeedsPassword() || attempt == 2 || dialog.ErrorMessage is null)
            {
                if (dialog.ErrorMessage is not null)
                    MessageDialog.Error(this, dialog.ErrorMessage, LocalizationService.T("Cmd.OpenEntryFailedTitle", "打开条目失败"));
                return;
            }
            var retry = TextInputDialog.Prompt(
                this, LocalizationService.T("Common.WrongPasswordTitle", "密码可能不正确"),
                LocalizationService.F("Cmd.OpenEntryRetryPassword", "无法打开条目“{0}”：{1}\n\n请重新输入密码：", item.Name, dialog.ErrorMessage),
                isPassword: true);
            if (retry is null)
            {
                MessageDialog.Error(this, dialog.ErrorMessage, LocalizationService.T("Cmd.OpenEntryFailedTitle", "打开条目失败"));
                return;
            }
            _archivePassword = retry;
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
                    Process.Start(new ProcessStartInfo(viewer) { Arguments = CommandLineHelper.QuoteArgument(extracted), UseShellExecute = false });
                else
                    Process.Start(new ProcessStartInfo(extracted) { UseShellExecute = true });
            }
            catch (Exception exception)
            {
                MessageDialog.Error(this, LocalizationService.F("Cmd.OpenExtractedFailed", "无法打开已提取的条目：{0}", exception.Message), LocalizationService.T("Msg.OpenFileTitle", "打开文件"));
            }
        }
        await Task.CompletedTask;
    }

    private void OptionsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(this, _session);
        dialog.ShowDialog();
    }

    private void MoreSplit_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != ViewMode.FileSystem)
            return;
        var file = SelectedItems().FirstOrDefault(item => !item.IsDirectory)?.FullPath;
        if (string.IsNullOrEmpty(file))
        {
            var picker = new OpenFileDialog
            {
                Title = LocalizationService.T("Cmd.SplitPickFile", "选择要分卷的文件"),
                Filter = LocalizationService.T("Common.AllFilesFilter", "所有文件 (*.*)|*.*"),
            };
            if (picker.ShowDialog(this) != true)
                return;
            file = picker.FileName;
        }
        var dialog = new SplitWindow(this, file, combineMode: false);
        if (dialog.ShowDialog() != true)
            return;
        var parts = 0;
        var progress = new ProgressWindow(
            this, LocalizationService.T("Cmd.SplittingTitle", "正在分卷文件"), Path.GetFileName(file),
            ctx =>
            {
                parts = FileSplitter.Split(file, dialog.DestinationPath, dialog.VolumeBytes,
                    progress: (done, total, cur) => ctx.Report(new ArchiveProgress(done, total, cur, 0)));
                return Task.CompletedTask;
            });
        if (progress.Run())
        {
            LoadFileSystem(_currentDirectory);
            MessageDialog.Info(this, LocalizationService.F("Cmd.SplitDoneMsg", "已生成 {0} 个分卷到：\n{1}", parts, dialog.DestinationPath), LocalizationService.T("Cmd.SplitDoneTitle", "分卷完成"));
        }
        else if (progress.ErrorMessage is not null)
        {
            MessageDialog.Error(this, progress.ErrorMessage, LocalizationService.T("Cmd.SplitFailedTitle", "分卷失败"));
        }
    }

    private void MoreCombine_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != ViewMode.FileSystem)
            return;
        var file = SelectedItems().FirstOrDefault(item => !item.IsDirectory && item.Name.EndsWith(".001", StringComparison.OrdinalIgnoreCase))?.FullPath;
        if (string.IsNullOrEmpty(file))
        {
            var picker = new OpenFileDialog
            {
                Title = LocalizationService.T("Cmd.CombinePickFile", "选择第一个分卷文件（.001）"),
                Filter = LocalizationService.T("Cmd.CombineFilter", "分卷文件 (*.001)|*.001|所有文件 (*.*)|*.*"),
            };
            if (picker.ShowDialog(this) != true)
                return;
            file = picker.FileName;
        }
        var dialog = new SplitWindow(this, file, combineMode: true);
        if (dialog.ShowDialog() != true)
            return;
        var progress = new ProgressWindow(
            this, LocalizationService.T("Cmd.CombiningTitle", "正在合并分卷"), Path.GetFileName(file),
            ctx =>
            {
                FileSplitter.Combine(file, dialog.DestinationPath,
                    progress: (done, total, cur) => ctx.Report(new ArchiveProgress(done, total, cur, 0)));
                return Task.CompletedTask;
            });
        if (progress.Run())
        {
            LoadFileSystem(_currentDirectory);
            MessageDialog.Info(this, LocalizationService.F("Cmd.CombineDoneMsg", "合并完成：\n{0}", dialog.DestinationPath), LocalizationService.T("Cmd.CombineDoneTitle", "合并完成"));
        }
        else if (progress.ErrorMessage is not null)
        {
            MessageDialog.Error(this, progress.ErrorMessage, LocalizationService.T("Cmd.CombineFailedTitle", "合并失败"));
        }
    }

    private void ShowProperties()
    {
        if (_mode == ViewMode.Archive && _archive is not null)
        {
            var files = _archiveEntries.Count(entry => !entry.IsDirectory);
            var directories = _archiveEntries.Count - files;
            var total = _archiveEntries.Aggregate(0UL, (sum, entry) => sum + (!entry.IsDirectory ? entry.Size : 0));
            var packed = File.Exists(_archivePath) ? (ulong)new FileInfo(_archivePath).Length : 0;
            new ArchiveInfoWindow(
                this, _archivePath, _archive.FormatName, _archiveEntries.Count, files, directories,
                total, packed, _archive.HasSingleTopLevelItem, _archiveEntries.Any(entry => entry.IsEncrypted),
                _session.Settings.FileSizeUnit).ShowDialog();
            return;
        }
        var selected = SelectedItems();
        if (selected.Count == 0)
            return;

        // 文件系统模式统一使用 Windows 资源管理器的原生属性表（支持单选与多选，
        // 属性页由 shell 根据真实文件/文件夹动态生成）。这不需要任何安装或注册。
        var owner = new WindowInteropHelper(this).Handle;
        if (ShellItemProperties.TryShow(owner, selected.Select(item => item.FullPath).ToList()))
            return;

        if (selected.Count == 1)
        {
            var item = selected[0];
            var info = LocalizationService.F("Cmd.PropertiesFallback", "名称：{0}\n路径：{1}\n类型：{2}", item.Name, item.FullPath, item.TypeText);
            if (!item.IsDirectory)
                info += LocalizationService.F("Cmd.PropertiesSizeLine", "\n大小：{0}", item.SizeText);
            info += LocalizationService.F("Cmd.PropertiesModifiedLine", "\n修改时间：{0}", item.ModifiedText);
            MessageDialog.Info(this, info, LocalizationService.T("Cmd.PropertiesTitle", "属性"));
        }
        else if (selected.Count > 1)
        {
            MessageDialog.Error(
                this,
                LocalizationService.F("Cmd.PropertiesMultiFailed", "无法打开这 {0} 个项目的系统属性窗口，项目可能已被移动或删除。", selected.Count),
                LocalizationService.T("Cmd.PropertiesTitle", "属性"));
        }
    }

    private void HashSelected()
    {
        var file = SelectedItems().FirstOrDefault(item => !item.IsDirectory);
        if (file is null)
            return;
        new HashWindow(this, file.FullPath).ShowDialog();
    }

    private async void ContextMenuItem_Click(object sender, RoutedEventArgs e)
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
            case "extract": await HandleExtractCommandAsync(); break;
            case "extracthere": await ExtractHereAsync(); break;
            case "testarchive": await HandleTestCommandAsync(); break;
            case "hash": HashSelected(); break;
            case "properties": ShowProperties(); break;
        }
    }
}
