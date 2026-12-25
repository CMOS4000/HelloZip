using System.Windows;
using System.Windows.Controls;
using HelloZip.Services;
using HelloZip.Core.Utilities;
using Microsoft.Win32;

namespace HelloZip.Windows;

public sealed class AdvancedCompressOptions
{
    public bool AppendExisting { get; set; }
    public string EncryptionMethod { get; set; } = string.Empty; // "" (auto AES256), "AES256", "ZipCrypto"
    public string WordSize { get; set; } = string.Empty;         // "" (auto), "16", "32", "64", "128", "256"
    public string CustomParameters { get; set; } = string.Empty;
    public bool DeleteAfterToRecycleBin { get; set; }
    public bool CreateSfx { get; set; }
    public string SfxModulePath { get; set; } = string.Empty;
    public bool? StoreMTime { get; set; }
    public bool? StoreCTime { get; set; }
    public bool? StoreATime { get; set; }

    public AdvancedCompressOptions Clone() => (AdvancedCompressOptions)MemberwiseClone();
}

public partial class AdvancedOptionsWindow : Window
{
    private readonly string _format;
    private readonly AdvancedCompressOptions _result;

    public AdvancedOptionsWindow(
        Window owner,
        string format,
        bool canAppend,
        AdvancedCompressOptions current,
        string? currentMethod = null)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        Owner = owner;
        _format = format.ToLowerInvariant();
        _result = current.Clone();

        TypeInfoText.Text = LocalizationService.F("Adv.TypeFmt", "类型：{0}", _format);
        UpdateModeCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("Adv.ModeReplace", "创建或替换归档"), "replace"),
            new Choice(LocalizationService.T("Adv.ModeAppend", "追加到已有归档（保留原内容）"), "append"),
        };
        UpdateModeCombo.SelectedIndex = (_result.AppendExisting && canAppend) ? 1 : 0;
        UpdateModeCombo.IsEnabled = canAppend;
        DeleteAfterCheck.IsChecked = _result.DeleteAfterToRecycleBin;
        UpdateDeleteAfterAvailability();

        var is7z = _format == "7z";
        var isZip = _format == "zip";
        EncryptionMethodCombo.ItemsSource = isZip
            ? new[]
            {
                new Choice(LocalizationService.T("Adv.AesRecommended", "AES-256（推荐）"), "AES256"),
                new Choice("AES-192", "AES192"),
                new Choice("AES-128", "AES128"),
                new Choice(LocalizationService.T("Adv.ZipCryptoLegacy", "ZipCrypto（兼容旧软件）"), "ZipCrypto"),
            }
            : is7z
                ? new[] { new Choice(LocalizationService.T("Adv.AesDefault", "AES-256（默认）"), "AES256") }
                : new[] { new Choice(LocalizationService.T("Adv.NoEncryption", "不支持加密"), "") };
        EncryptionMethodCombo.IsEnabled = isZip;
        SelectChoice(EncryptionMethodCombo, string.IsNullOrEmpty(_result.EncryptionMethod) ? "AES256" : _result.EncryptionMethod);

        WordSizeCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("Common.Auto", "* 自动"), ""),
            new Choice("16", "16"),
            new Choice("32", "32"),
            new Choice("64", "64"),
            new Choice("128", "128"),
            new Choice("256", "256"),
        };
        WordSizeCombo.IsEnabled = ArchiveOptionBuilder.SupportsWordSize(_format, currentMethod);
        SelectChoice(WordSizeCombo, _result.WordSize);

        ParametersBox.Text = _result.CustomParameters;
        CreateSfxCheck.IsEnabled = is7z;
        CreateSfxCheck.IsChecked = is7z && _result.CreateSfx;
        SfxModuleBox.Text = !string.IsNullOrWhiteSpace(_result.SfxModulePath)
            ? _result.SfxModulePath
            : (SfxBuilder.FindDefaultModule(AppContext.BaseDirectory) ?? string.Empty);
        SfxModuleRow.IsEnabled = CreateSfxCheck.IsChecked == true;

        StoreMTimeCheck.IsEnabled = ArchiveOptionBuilder.SupportsMTime(_format);
        StoreCTimeCheck.IsEnabled = ArchiveOptionBuilder.SupportsCTime(_format);
        StoreATimeCheck.IsEnabled = ArchiveOptionBuilder.SupportsATime(_format);
        StoreMTimeCheck.IsChecked = _result.StoreMTime ?? true;
        StoreCTimeCheck.IsChecked = _result.StoreCTime ?? false;
        StoreATimeCheck.IsChecked = _result.StoreATime ?? false;
    }

    public AdvancedCompressOptions Result => _result;

    private static void SelectChoice(System.Windows.Controls.ComboBox combo, string value)
    {
        var items = combo.ItemsSource as IEnumerable<Choice>;
        var match = items?.FirstOrDefault(item => string.Equals(item.Value, value, StringComparison.OrdinalIgnoreCase));
        combo.SelectedItem = match ?? items?.FirstOrDefault();
    }

    private void CreateSfxCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (SfxModuleRow is not null)
            SfxModuleRow.IsEnabled = CreateSfxCheck.IsChecked == true;
    }

    private void UpdateModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeleteAfterCheck is not null)
            UpdateDeleteAfterAvailability();
    }

    private void UpdateDeleteAfterAvailability()
    {
        var append = UpdateModeCombo.IsEnabled && (UpdateModeCombo.SelectedItem as Choice)?.Value == "append";
        if (append)
        {
            DeleteAfterCheck.IsChecked = false;
            _result.DeleteAfterToRecycleBin = false;
        }
        // Appending changes an existing archive; deleting the sources is only offered for a new archive.
        DeleteAfterCheck.IsEnabled = !append;
    }

    private void BrowseSfxModule_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = LocalizationService.T("Adv.PickSfxTitle", "选择 SFX 模块（推荐 7z.sfx / 7zCon.sfx；7zSD.sfx 需要安装器配置，不支持）"),
            Filter = LocalizationService.T("Adv.PickSfxFilter", "推荐 SFX 模块 (7z.sfx;7zCon.sfx;*.sfx)|7z.sfx;7zCon.sfx;*.sfx|所有文件 (*.*)|*.*"),
            CheckFileExists = true,
        };
        if (picker.ShowDialog(this) == true)
            SfxModuleBox.Text = picker.FileName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var append = UpdateModeCombo.IsEnabled && (UpdateModeCombo.SelectedItem as Choice)?.Value == "append";
        _result.AppendExisting = append;
        _result.EncryptionMethod = _format == "zip"
            ? ((EncryptionMethodCombo.SelectedItem as Choice)?.Value ?? "AES256")
            : string.Empty;
        _result.WordSize = (WordSizeCombo.SelectedItem as Choice)?.Value ?? string.Empty;
        _result.CustomParameters = ParametersBox.Text.Trim();
        _result.DeleteAfterToRecycleBin = !append && DeleteAfterCheck.IsChecked == true;
        _result.CreateSfx = _format == "7z" && CreateSfxCheck.IsChecked == true;
        _result.SfxModulePath = SfxModuleBox.Text.Trim();
        if (_result.CreateSfx && !SfxBuilder.IsValidSfxStub(_result.SfxModulePath, out var reason))
        {
            MessageDialog.Error(this, reason ?? LocalizationService.T("Create.ErrSfxModule", "请选择有效的 SFX 模块。"), LocalizationService.T("Adv.Title", "高级选项"));
            return;
        }
        if (ArchiveOptionBuilder.SupportsMTime(_format))
            _result.StoreMTime = StoreMTimeCheck.IsChecked == true;
        if (ArchiveOptionBuilder.SupportsCTime(_format))
            _result.StoreCTime = StoreCTimeCheck.IsChecked == true;
        if (ArchiveOptionBuilder.SupportsATime(_format))
            _result.StoreATime = StoreATimeCheck.IsChecked == true;
        DialogResult = true;
    }
}
