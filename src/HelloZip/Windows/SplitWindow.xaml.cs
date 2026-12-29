using System.IO;
using System.Windows;
using System.Windows.Controls;
using HelloZip.Services;
using HelloZip.Core.Utilities;
using Microsoft.Win32;

namespace HelloZip.Windows;

public partial class SplitWindow : Window
{
    private readonly bool _combineMode;
    private readonly string _sourcePath;
    private bool _syncing;

    public SplitWindow(Window? owner, string sourcePath, bool combineMode)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // The split form scrolls; OK/Cancel stay outside the ScrollViewer in the footer.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _sourcePath = sourcePath;
        _combineMode = combineMode;

        Title = combineMode
            ? LocalizationService.T("Split.TitleCombine", "合并分卷")
            : LocalizationService.T("Split.TitleSplit", "分卷文件");
        TitleText.Text = Title;
        SourceSummaryText.Text = LocalizationService.F("Split.SourceFmt", "源文件：{0}", sourcePath);

        var dir = Path.GetDirectoryName(sourcePath) ?? Environment.CurrentDirectory;
        if (combineMode)
        {
            DestLabelText.Text = LocalizationService.T("Split.DestCombine", "合并输出文件：");
            // Never pre-fill the original archive (or any existing file) as the merge target;
            // use name.merged / name (N) instead so a confirm-less OK cannot overwrite it. The
            // stem is validated so "...001" never turns into a ".." path outside this directory.
            DestBox.Text = OutputPathSafety.GetCombineDefaultOutput(sourcePath);
            VolumeSizePanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            DestLabelText.Text = LocalizationService.T("Split.DestSplit", "分卷输出文件夹：");
            DestBox.Text = dir;
            VolumePresetCombo.ItemsSource = new[]
            {
                new Choice("10 MB", "10m"),
                new Choice("64 MB", "64m"),
                new Choice("100 MB", "100m"),
                new Choice("512 MB", "512m"),
                new Choice("1 GB", "1g"),
                new Choice("4 GB", "4g"),
            };
            VolumePresetCombo.SelectedIndex = 2;
        }
    }

    public string DestinationPath { get; private set; } = string.Empty;
    public ulong VolumeBytes { get; private set; }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (_combineMode)
        {
            var save = new SaveFileDialog
            {
                Title = LocalizationService.T("Split.PickOutputFile", "选择合并后的输出文件"),
                FileName = Path.GetFileName(DestBox.Text),
                InitialDirectory = Path.GetDirectoryName(DestBox.Text) ?? Environment.CurrentDirectory,
                // Do not promise an overwrite here: Combine refuses an existing destination, so OK
                // reports a clear error and asks for a new file name instead of confirming a doomed overwrite.
                OverwritePrompt = false,
            };
            if (save.ShowDialog(this) == true)
                DestBox.Text = save.FileName;
        }
        else
        {
            var folder = new OpenFolderDialog
            {
                Title = LocalizationService.T("Split.PickOutputFolder", "选择分卷输出文件夹"),
                InitialDirectory = Directory.Exists(DestBox.Text) ? DestBox.Text : Path.GetDirectoryName(_sourcePath) ?? Environment.CurrentDirectory,
            };
            if (folder.ShowDialog(this) == true)
                DestBox.Text = folder.FolderName;
        }
    }

    private void VolumePresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || VolumePresetCombo.SelectedItem is not Choice choice)
            return;
        _syncing = true;
        VolumeBox.Text = choice.Value;
        _syncing = false;
        ValidateVolume();
    }

    private void VolumeBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_syncing)
            ValidateVolume();
    }

    private bool ValidateVolume()
    {
        if (_combineMode || ErrorText is null || VolumeBox is null)
            return true;
        var ok = FileSplitter.TryParseSize(VolumeBox.Text, out var bytes);
        VolumeBytes = bytes;
        ErrorText.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        ErrorText.Text = ok ? string.Empty : LocalizationService.T("Split.ErrInvalidSize", "请输入有效的分卷大小（至少 1024 字节，如 10m、64m、1g）。");
        return ok;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var dest = DestBox.Text.Trim();
        if (string.IsNullOrEmpty(dest))
        {
            ErrorText.Text = _combineMode
                ? LocalizationService.T("Split.ErrEmptyCombine", "请指定输出文件路径。")
                : LocalizationService.T("Split.ErrEmptySplit", "请指定分卷输出文件夹。");
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (!_combineMode && !ValidateVolume())
            return;
        if (_combineMode)
        {
            if (!_sourcePath.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
            {
                ErrorText.Text = LocalizationService.T("Split.ErrMustBe001", "只能合并扩展名为 .001 的第一个分卷文件，请选择正确的首个分卷。");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            string fullDestination;
            try
            {
                fullDestination = Path.GetFullPath(dest);
            }
            catch (Exception)
            {
                ErrorText.Text = LocalizationService.T("Split.ErrInvalidDest", "合并输出文件路径无效。");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            if (string.Equals(fullDestination, Path.GetFullPath(_sourcePath), StringComparison.OrdinalIgnoreCase))
            {
                ErrorText.Text = LocalizationService.T("Split.ErrSameAsSource", "合并输出文件不能与输入的 .001 分卷相同，请另选输出文件名。");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            if (Directory.Exists(fullDestination))
            {
                ErrorText.Text = LocalizationService.T("Split.ErrDestIsDir", "合并输出路径是一个文件夹，请输入完整的输出文件名。");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            if (File.Exists(fullDestination))
            {
                ErrorText.Text = LocalizationService.F(
                    "Split.ErrDestExists",
                    "合并输出文件“{0}”已存在，请换一个新的输出文件名（默认已提供不冲突的名称）。",
                    Path.GetFileName(fullDestination));
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            DestinationPath = fullDestination;
        }
        else
        {
            DestinationPath = dest;
        }
        ErrorText.Visibility = Visibility.Collapsed;
        DialogResult = true;
    }
}
