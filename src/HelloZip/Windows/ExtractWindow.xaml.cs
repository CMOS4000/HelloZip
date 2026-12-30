using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using HelloZip.Services;
using HelloZip.Core.Storage;
using HelloZip.Core.Utilities;
using Microsoft.Win32;

namespace HelloZip.Windows;

public enum ExtractOverwriteMode
{
    Ask,
    Overwrite,
    Skip,
    Rename,
}

public sealed record ExtractRequest(
    string ArchivePath,
    IReadOnlyList<uint>? Indices,
    string DestinationDirectory,
    bool StripSingleTopFolder,
    ExtractOverwriteMode OverwriteMode,
    string? Password,
    bool OpenFolderAfter,
    uint CodePage = 0,
    bool AllowLarge = false);

public partial class ExtractWindow : Window
{
    private readonly AppSession _session;
    private readonly string _archivePath;
    private bool _updatingPassword;
    private readonly PasswordRevealFocusTracker _revealFocus;
    private List<PasswordEntry> _passwordEntries = [];

    public ExtractWindow(
        Window? owner,
        AppSession session,
        string archivePath,
        IReadOnlyList<uint>? selectedIndices,
        bool singleTopFolder,
        string? initialPassword = null,
        uint initialCodePage = 0,
        bool encodingSupported = false)
    {
        InitializeComponent();
        _revealFocus = new PasswordRevealFocusTracker(this, ShowPasswordCheck, PasswordInput, PasswordPlain);
        WindowAppearanceHelper.ApplyModernChrome(this);
        // BodyScrollViewer keeps OK/Cancel in the footer reachable; the window grows back to its
        // content height when moved to a larger work area (declared Width/Height are untouched).
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _session = session;
        _archivePath = archivePath;
        SelectedIndices = selectedIndices;

        var fileName = Path.GetFileName(archivePath);
        var parent = Path.GetDirectoryName(archivePath) ?? Environment.CurrentDirectory;
        var (stem, _) = HelloZip.Core.Utilities.ArchivePathSplitter.Split(fileName, string.Empty);
        if (string.IsNullOrEmpty(stem))
            stem = "Extracted";
        DestinationBox.Text = parent;
        SubfolderNameBox.Text = stem;
        ArchiveSummaryText.Text = selectedIndices is null
            ? LocalizationService.F("Extract.SummaryAll", "压缩包：{0}", fileName)
            : LocalizationService.F("Extract.SummarySelected", "压缩包：{0} · 仅解压选中的 {1} 个项目", fileName, selectedIndices.Count);

        StripFolderCheck.IsEnabled = singleTopFolder;
        StripFolderCheck.IsChecked = singleTopFolder;
        OpenAfterCheck.IsChecked = _session.Settings.OpenFolderAfterExtract;
        OverwriteCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("Extract.ModeAsk", "询问覆盖（弹出对比确认窗口）"), "ask"),
            new Choice(LocalizationService.T("Extract.ModeOverwrite", "覆盖已存在的文件"), "overwrite"),
            new Choice(LocalizationService.T("Extract.ModeSkip", "跳过已存在的文件"), "skip"),
            new Choice(LocalizationService.T("Extract.ModeRename", "自动重命名已存在的文件"), "rename"),
        };
        OverwriteCombo.SelectedIndex = 0;
        HintText.Text = singleTopFolder
            ? LocalizationService.T("Extract.HintSingleTop", "该压缩包只有一个顶层文件夹。勾选“移除重复的顶层文件夹”时，将直接解压其内容到目标目录。")
            : LocalizationService.T("Extract.HintMultiTop", "该压缩包包含多个顶层项目，将保持原有目录结构解压。");
        var encodingOptions = ZipEncodingUi.CreateOptions();
        EncodingCombo.ItemsSource = encodingOptions
            .Select(o => new Choice(o.Label, o.CodePage.ToString(CultureInfo.InvariantCulture))).ToArray();
        EncodingCombo.SelectedItem = encodingOptions
            .Where(o => o.CodePage == (ZipEncodingCatalog.IsSupported(initialCodePage) ? initialCodePage : ZipEncodingCatalog.Auto))
            .Select(o => new Choice(o.Label, o.CodePage.ToString(CultureInfo.InvariantCulture)))
            .FirstOrDefault();
        if (EncodingCombo.SelectedItem is null)
            EncodingCombo.SelectedIndex = 0;
        if (!encodingSupported)
        {
            EncodingRow.Visibility = Visibility.Collapsed;
            EncodingHintText.Visibility = Visibility.Collapsed;
        }

        LoadPasswordBook();
        if (!string.IsNullOrEmpty(initialPassword))
            SetPassword(initialPassword);
        Closed += (_, _) =>
        {
            _updatingPassword = true;
            PasswordInput.Clear();
            PasswordPlain.Clear();
            _passwordEntries.Clear();
            _updatingPassword = false;
        };
    }

    private void SetPassword(string value)
    {
        _updatingPassword = true;
        PasswordInput.Password = value;
        PasswordPlain.Text = ShowPasswordCheck.IsChecked == true ? value : string.Empty;
        _updatingPassword = false;
    }

    public IReadOnlyList<uint>? SelectedIndices { get; }
    public ExtractRequest? Request { get; private set; }

    private string CurrentPassword => ShowPasswordCheck.IsChecked == true ? PasswordPlain.Text : PasswordInput.Password;

    private void LoadPasswordBook()
    {
        _passwordEntries = _session.PasswordBook.Load().ToList();
        PasswordDropdownButton.IsEnabled = _passwordEntries.Count > 0;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationService.T("Extract.PickDest", "选择解压目标文件夹"),
            InitialDirectory = Directory.Exists(DestinationBox.Text) ? DestinationBox.Text : Path.GetDirectoryName(_archivePath) ?? Environment.CurrentDirectory,
        };
        if (dialog.ShowDialog(this) == true)
            DestinationBox.Text = dialog.FolderName;
    }

    private void PasswordBook_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PasswordBookWindow(this, _session);
        if (dialog.ShowDialog() == true)
            LoadPasswordBook();
    }

    private void PasswordDropdownButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (_passwordEntries.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = LocalizationService.T("Common.PasswordBookEmpty", "密码本为空"), IsEnabled = false });
        }
        else
        {
            foreach (var entry in _passwordEntries)
            {
                var item = new MenuItem { Header = entry.Name };
                item.Click += (_, _) => SetPassword(entry.Password);
                menu.Items.Add(item);
            }
        }
        menu.PlacementTarget = PasswordInputContainer;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = -14;
        menu.VerticalOffset = -7;
        if (PasswordInputContainer.ActualWidth > 0)
        {
            var outerWidth = PasswordInputContainer.ActualWidth + 28;
            menu.MinWidth = outerWidth;
            menu.MaxWidth = Math.Max(outerWidth, 420);
        }
        menu.IsOpen = true;
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingPassword)
            return;
        // The hidden PasswordPlain text box must not keep a plaintext mirror.
        if (ShowPasswordCheck.IsChecked != true)
            return;
        _updatingPassword = true;
        PasswordPlain.Text = PasswordInput.Password;
        _updatingPassword = false;
    }

    private void PasswordPlain_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingPassword)
            return;
        if (ShowPasswordCheck.IsChecked != true)
            return;
        _updatingPassword = true;
        PasswordInput.Password = PasswordPlain.Text;
        _updatingPassword = false;
    }

    private void ShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (PasswordPlain is null || PasswordInput is null)
            return;
        var show = ShowPasswordCheck.IsChecked == true;
        var (maskedHadFocus, plainHadFocus, restoreTarget) = _revealFocus is not null
            ? _revealFocus.Consume(PasswordInput.IsKeyboardFocusWithin, PasswordPlain.IsKeyboardFocusWithin)
            : (PasswordInput.IsKeyboardFocusWithin, PasswordPlain.IsKeyboardFocusWithin, null);
        var transferFocus = PasswordRevealFocus.ShouldTransfer(show, maskedHadFocus, plainHadFocus);
        _updatingPassword = true;
        if (show)
        {
            PasswordPlain.Text = PasswordInput.Password;
            PasswordPlain.Visibility = Visibility.Visible;
            PasswordInput.Visibility = Visibility.Collapsed;
        }
        else
        {
            PasswordInput.Password = PasswordPlain.Text;
            PasswordPlain.Text = string.Empty;
            PasswordInput.Visibility = Visibility.Visible;
            PasswordPlain.Visibility = Visibility.Collapsed;
        }
        _updatingPassword = false;
        if (transferFocus)
        {
            if (show)
                PasswordPlain.Focus();
            else
                PasswordInput.Focus();
        }
        else if (restoreTarget is { } target)
        {
            PasswordRevealFocusTracker.RestoreFocus(target);
        }
    }

    private void SplitDestCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (SubfolderNameBox is not null)
            SubfolderNameBox.IsEnabled = SplitDestCheck.IsChecked == true;
    }

    private void Extract_Click(object sender, RoutedEventArgs e)
    {
        var destination = DestinationBox.Text.Trim();
        var title = LocalizationService.T("Extract.Title", "解压文件");
        if (string.IsNullOrEmpty(destination))
        {
            MessageDialog.Error(this, LocalizationService.T("Extract.ErrDestEmpty", "请选择解压目标文件夹。"), title);
            return;
        }
        try
        {
            destination = Path.GetFullPath(destination);
            if (SplitDestCheck.IsChecked == true)
            {
                var sub = SubfolderNameBox.Text;
                if (!PathNameRules.IsValidSubfolderName(sub))
                {
                    MessageDialog.Error(
                        this,
                        LocalizationService.T(
                            "Extract.ErrSubfolderInvalid",
                            "子文件夹名称无效：不能为空、不能是 . 或 ..，不能以点或空格结尾，不能包含路径分隔符、非法字符或 Windows 保留设备名。"),
                        title);
                    return;
                }
                destination = Path.Combine(destination, sub);
            }
        }
        catch (Exception)
        {
            MessageDialog.Error(this, LocalizationService.T("Extract.ErrDestInvalid", "目标文件夹路径无效。"), title);
            return;
        }
        var mode = (OverwriteCombo.SelectedItem as Choice)?.Value switch
        {
            "ask" => ExtractOverwriteMode.Ask,
            "skip" => ExtractOverwriteMode.Skip,
            "rename" => ExtractOverwriteMode.Rename,
            _ => ExtractOverwriteMode.Overwrite,
        };
        var password = CurrentPassword;
        var codePage = EncodingCombo.SelectedItem is Choice { Value: { } value } &&
                       uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : ZipEncodingCatalog.Auto;
        Request = new ExtractRequest(
            _archivePath,
            SelectedIndices,
            destination,
            StripFolderCheck.IsChecked == true,
            mode,
            string.IsNullOrEmpty(password) ? null : password,
            OpenAfterCheck.IsChecked == true,
            codePage);
        DialogResult = true;
    }
}
