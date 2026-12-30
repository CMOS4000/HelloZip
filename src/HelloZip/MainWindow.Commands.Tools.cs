using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using HelloZip.Core;
using HelloZip.Core.Interop;
using HelloZip.Core.Utilities;
using HelloZip.Services;
using HelloZip.Windows;
using Microsoft.Win32;
using ViewMode = HelloZip.Services.ArchiveViewMode;

namespace HelloZip;

public partial class MainWindow
{
    private static List<string> CollectVolumeFiles(string prefix)
    {
        var results = new List<string>();
        for (var index = 1; index < 10000; index++)
        {
            var part = $"{prefix}.{index:000}";
            if (!File.Exists(part))
                break;
            results.Add(part);
        }
        return results;
    }

    private static List<string> CollectArchiveOutputFiles(string baseOutputPath, bool createSfx, string options)
    {
        if (!createSfx && DeleteSourcePolicy.OptionsContainVolume(options))
            return CollectVolumeFiles(baseOutputPath);
        return File.Exists(baseOutputPath) ? [baseOutputPath] : [];
    }

    private static List<string> CollectArchiveFilesForDelete(string archivePath)
    {
        if (archivePath.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
            return CollectVolumeFiles(archivePath[..^4]);
        return File.Exists(archivePath) ? [archivePath] : [];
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

    private void OpenAsArchive_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedItems();
        if (_sessionController.Mode != ViewMode.FileSystem || selected.Count != 1 || selected[0].IsDirectory)
        {
            MessageDialog.Info(
                DialogOwner,
                LocalizationService.T("OpenAs.SelectFile", "请先在文件列表中选择一个文件。"),
                LocalizationService.T("OpenAs.Title", "以压缩包格式打开"));
            return;
        }
        if (_engine is null)
        {
            MessageDialog.Error(
                DialogOwner,
                LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"),
                LocalizationService.T("OpenAs.Title", "以压缩包格式打开"));
            return;
        }
        var formats = _engine.GetFormats();
        if (formats.Count == 0)
        {
            MessageDialog.Error(
                DialogOwner,
                LocalizationService.T("OpenAs.NoFormats", "没有可用的压缩包格式。"),
                LocalizationService.T("OpenAs.Title", "以压缩包格式打开"));
            return;
        }
        var formatName = OpenAsArchiveWindow.Prompt(DialogOwner, formats);
        if (formatName is null)
            return;
        _ = OpenArchiveWithPromptAsync(
            selected[0].FullPath,
            formatName: formatName,
            allowAutoEnterSingleRoot: true);
    }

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
