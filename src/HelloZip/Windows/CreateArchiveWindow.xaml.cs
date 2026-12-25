using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using HelloZip.Services;
using HelloZip.Core.Storage;
using HelloZip.Core.Utilities;
using Microsoft.Win32;

namespace HelloZip.Windows;

public sealed record CreateArchiveRequest(
    IReadOnlyList<string> InputPaths,
    string OutputArchivePath,
    string FormatName,
    string Options,
    string? Password,
    bool EncryptHeaders,
    bool AppendExisting,
    bool DeleteAfterToRecycleBin = false,
    bool CreateSfx = false,
    string? SfxModulePath = null,
    bool CompressIndividually = false,
    string? OutputDirectory = null,
    bool WrapWithTar = false);

public partial class CreateArchiveWindow : Window
{
    private sealed class PreviewItem
    {
        public required string Name { get; init; }
        public required string SizeText { get; init; }
        public required string FullPath { get; init; }
        public ImageSource? IconImage { get; init; }
    }

    private readonly AppSession _session;
    private readonly IReadOnlyList<string> _inputPaths;
    private bool _initializing = true;
    private bool _updatingPassword;
    private string _format = "7z";
    private List<PasswordEntry> _passwordEntries = [];
    private AdvancedCompressOptions _advanced = new();
    private CompressPreset? _lastUsedSnapshot;

    public CreateArchiveWindow(Window? owner, AppSession session, IReadOnlyList<string> inputPaths)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _session = session;
        _inputPaths = inputPaths;

        FormatCombo.ItemsSource = ArchiveOptionBuilder.WritableFormats
            .Select(f => new Choice(f.DisplayName, f.Name))
            .ToArray();
        FormatCombo.SelectedIndex = 0;
        LevelCombo.ItemsSource = BuildLevelChoices("7z", "LZMA2");
        DictCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("Common.Auto", "* 自动"), ""), new Choice("1 MB", "1m"), new Choice("4 MB", "4m"),
            new Choice("16 MB", "16m"), new Choice("32 MB", "32m"), new Choice("64 MB", "64m"),
            new Choice("128 MB", "128m"),
        };
        SolidCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("Create.SolidOn", "固实（开启）"), "1"),
            new Choice(LocalizationService.T("Create.SolidOff", "非固实（关闭）"), "0"),
        };
        var logicalThreads = Environment.ProcessorCount;
        var threadChoices = new List<Choice> { new(LocalizationService.F("Common.AutoThreads", "* {0}（自动）", logicalThreads), "") };
        foreach (var count in new[] { 1, 2, 4, 8, 16 })
        {
            if (count <= Math.Max(8, logicalThreads * 2))
                threadChoices.Add(new Choice(count.ToString(), count.ToString()));
        }
        ThreadsCombo.ItemsSource = threadChoices;
        VolumeCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("Create.NoSplit", "不分卷"), ""), new Choice("10 MB", "10m"), new Choice("16 MB", "16m"),
            new Choice("32 MB", "32m"), new Choice("64 MB", "64m"), new Choice("100 MB", "100m"),
            new Choice("256 MB", "256m"), new Choice("512 MB", "512m"), new Choice("1 GB", "1g"),
            new Choice("4 GB", "4g"),
        };

        PopulatePreview(inputPaths);
        TargetFolderBox.Text = Path.GetDirectoryName(inputPaths[0].TrimEnd('\\', '/')) ?? Environment.CurrentDirectory;
        NameBox.Text = DefaultStem(inputPaths);
        LoadPasswordBook();
        ResetOptions();
        if (_session.Settings.RememberLastCompressParams &&
            !string.IsNullOrWhiteSpace(_session.Settings.LastCompressPreset))
        {
            var last = CompressPresetStore.Deserialize(_session.Settings.LastCompressPreset).FirstOrDefault();
            if (last is not null)
                ApplyPreset(last);
        }
        _lastUsedSnapshot = CapturePreset(LocalizationService.T("Create.LastUsed", "上次使用的参数"));
        LoadPresets();
        _initializing = false;
        UpdateOutputPreview();
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    public CreateArchiveRequest? Request { get; private set; }

    private void PopulatePreview(IReadOnlyList<string> paths)
    {
        var items = new List<PreviewItem>();
        ulong totalBytes = 0;
        var unit = _session.Settings.FileSizeUnit;
        foreach (var rawPath in paths)
        {
            var trimmed = rawPath.TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            var isDir = Directory.Exists(trimmed);
            ulong size = 0;
            try
            {
                if (File.Exists(trimmed))
                {
                    var info = new FileInfo(trimmed);
                    size = info.Length < 0 ? 0UL : (ulong)info.Length;
                }
            }
            catch
            {
                size = 0;
            }
            totalBytes += size;
            items.Add(new PreviewItem
            {
                Name = string.IsNullOrEmpty(name) ? trimmed : name,
                SizeText = isDir ? string.Empty : FileSizeFormatter.Format(size, unit),
                FullPath = trimmed,
                IconImage = ShellIconService.GetIconForPath(trimmed, isDir, isRealPath: true),
            });
        }
        PreviewList.ItemsSource = items;
        PreviewSummaryText.Text = totalBytes > 0
            ? LocalizationService.F("Create.SummaryWithSize", "共 {0} 个项目，总大小：{1}", items.Count, FileSizeFormatter.Format(totalBytes, unit))
            : LocalizationService.F("Create.SummaryNoSize", "共 {0} 个项目", items.Count);
    }

    private static string DefaultStem(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1)
        {
            var trimmed = paths[0].TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            return Directory.Exists(trimmed) ? name : Path.GetFileNameWithoutExtension(name);
        }
        var parent = Path.GetDirectoryName(paths[0].TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(parent) ? "Archive" : Path.GetFileName(parent);
    }

    private void LoadPasswordBook()
    {
        _passwordEntries = _session.PasswordBook.Load().ToList();
        PasswordDropdownButton.IsEnabled = _passwordEntries.Count > 0;
    }

    private void LoadPresets(string? selectName = null)
    {
        var items = new List<CompressPreset> { new() { Name = LocalizationService.T("Create.LastUsed", "上次使用的参数") } };
        items.AddRange(_session.PresetStore.Load());
        PresetCombo.ItemsSource = items;
        if (!string.IsNullOrWhiteSpace(selectName))
        {
            var idx = items.FindIndex(p => string.Equals(p.Name, selectName, StringComparison.OrdinalIgnoreCase));
            PresetCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            PresetCombo.SelectedIndex = 0;
        }
    }

    private void ResetOptions()
    {
        SelectChoice(DictCombo, "");
        SelectChoice(SolidCombo, _format == "7z" ? "1" : "0");
        SelectChoice(VolumeCombo, "");
        SelectChoice(ThreadsCombo, "");
        EncryptHeadersCheck.IsChecked = false;
        UpdateMethodChoices();
        UpdateLevelChoices(ArchiveOptionBuilder.GetDefaultLevel(_format, CurrentMethod));
        UpdateOptionsUi();
    }

    private string CurrentMethod => (MethodCombo?.SelectedItem as Choice)?.Value ?? ArchiveOptionBuilder.GetDefaultMethod(_format);

    private bool RequiresTarWrap =>
        ArchiveOptionBuilder.IsStreamFormat(_format) &&
        CompressEachCheck?.IsChecked != true &&
        (_inputPaths.Count > 1 || (_inputPaths.Count == 1 && Directory.Exists(_inputPaths[0].TrimEnd('\\', '/'))));

    private bool IsSingleRegularFile =>
        _inputPaths.Count == 1 && !Directory.Exists(_inputPaths[0].TrimEnd('\\', '/'));

    private static string LevelLabel(int level) => level switch
    {
        0 => LocalizationService.T("Create.Level0", "0 - 仅存储"),
        1 => LocalizationService.T("Create.Level1", "1 - 最快压缩"),
        3 => LocalizationService.T("Create.Level3", "3 - 较快压缩"),
        5 => LocalizationService.T("Create.Level5", "5 - 标准压缩"),
        6 => LocalizationService.T("Create.Level6", "6 - 较高压缩"),
        7 => LocalizationService.T("Create.Level7", "7 - 较高压缩"),
        9 => LocalizationService.T("Create.Level9", "9 - 极限压缩"),
        10 => LocalizationService.T("Create.Level10", "10 - 极高压缩（快速）"),
        11 => LocalizationService.T("Create.Level11", "11 - 最高压缩（Brotli）"),
        12 => LocalizationService.T("Create.Level12", "12 - 超高压缩"),
        15 => LocalizationService.T("Create.Level15", "15 - 深度压缩"),
        19 => LocalizationService.T("Create.Level19", "19 - 极限压缩（ZSTD）"),
        22 => LocalizationService.T("Create.Level22", "22 - 最大压缩（极慢）"),
        _ => level.ToString(),
    };

    private static Choice[] BuildLevelChoices(string format, string method) =>
        ArchiveOptionBuilder.GetSupportedLevels(format, method)
            .Select(lv => new Choice(LevelLabel(lv), lv.ToString()))
            .ToArray();

    private void UpdateLevelChoices(string? preferredLevel = null)
    {
        if (LevelCombo is null)
            return;
        var method = CurrentMethod;
        var previous = preferredLevel ?? (LevelCombo.SelectedItem as Choice)?.Value;
        var choices = BuildLevelChoices(_format, method);
        var wasInit = _initializing;
        _initializing = true;
        try
        {
            LevelCombo.ItemsSource = choices;
            var matched = PresetMapping.MatchLevel(previous, choices)
                ?? ArchiveOptionBuilder.GetDefaultLevel(_format, method);
            SelectChoice(LevelCombo, matched);
        }
        finally
        {
            _initializing = wasInit;
        }
    }

    private void UpdateMethodChoices()
    {
        var previous = (MethodCombo.SelectedItem as Choice)?.Value;
        var supported = ArchiveOptionBuilder.GetSupportedMethods(_format);
        var choices = supported.Select(m => _format switch
        {
            "tar" when m == "pax" => new Choice(LocalizationService.T("Create.TarPaxDefault", "PAX（推荐，兼容 Unicode）"), "pax"),
            "tar" when m == "posix" => new Choice("POSIX", "posix"),
            "tar" when m == "gnu" => new Choice("GNU", "gnu"),
            "wim" => new Choice(LocalizationService.T("Create.WimStoreOnly", "仅打包（WIM 存储）"), "Copy"),
            "gzip" => new Choice("Deflate (gzip)", "Deflate"),
            "xz" => new Choice("LZMA2 (xz)", "LZMA2"),
            _ => new Choice(m, m),
        }).ToArray();
        var wasInit = _initializing;
        _initializing = true;
        try
        {
            MethodCombo.ItemsSource = choices;
            var selected = choices.FirstOrDefault(item => string.Equals(item.Value, previous, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            MethodCombo.SelectedItem = selected;
        }
        finally
        {
            _initializing = wasInit;
        }
    }

    private void UpdateFormatSettingsHeader()
    {
        if (FormatSettingsHeader is null)
            return;
        FormatSettingsHeader.Text = _format switch
        {
            "tar" => LocalizationService.T("Create.TarSettings", "TAR 打包设置"),
            "wim" => LocalizationService.T("Create.WimSettings", "WIM 打包设置"),
            _ => LocalizationService.F("Create.FormatSettingsFmt", "{0} 压缩设置", _format.ToUpperInvariant()),
        };
    }

    private void FormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FormatCombo.SelectedItem is not Choice choice || SuffixText is null)
            return;
        var previousFormat = _format;
        _format = choice.Value;
        if (_format != "7z" && _advanced.CreateSfx)
            _advanced.CreateSfx = false;
        if (!_initializing)
        {
            var stripped = ArchivePathSplitter.StripKnownArchiveSuffix(NameBox.Text);
            if (!string.IsNullOrEmpty(stripped) && !string.Equals(stripped, NameBox.Text, StringComparison.Ordinal))
                NameBox.Text = stripped;

            // Keep the source file extension when switching to a single-file stream format
            // (bz2/xz/zst/br/lz4/lz5/liz do not store the original file name in their header).
            if (IsSingleRegularFile && CompressEachCheck?.IsChecked != true)
            {
                var leaf = Path.GetFileName(_inputPaths[0].TrimEnd('\\', '/'));
                var stem = Path.GetFileNameWithoutExtension(leaf);
                var nowStream = ArchiveOptionBuilder.IsStreamFormat(_format);
                var wasStream = ArchiveOptionBuilder.IsStreamFormat(previousFormat);
                if (nowStream && !wasStream && string.Equals(NameBox.Text, stem, StringComparison.OrdinalIgnoreCase) && !string.Equals(leaf, stem, StringComparison.OrdinalIgnoreCase))
                    NameBox.Text = leaf;
                else if (!nowStream && wasStream && string.Equals(NameBox.Text, leaf, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(stem))
                    NameBox.Text = stem;
            }
        }
        UpdateFormatSettingsHeader();
        if (_format is "tar" or "wim")
        {
            SelectChoice(DictCombo, "");
            SelectChoice(SolidCombo, "0");
            EncryptHeadersCheck.IsChecked = false;
        }
        else if (_format == "7z")
        {
            SelectChoice(SolidCombo, "1");
        }
        else
        {
            SelectChoice(SolidCombo, "0");
            EncryptHeadersCheck.IsChecked = false;
        }
        UpdateMethodChoices();
        UpdateLevelChoices();
        UpdateSfxSuffix();
        UpdateOptionsUi();
        UpdateOutputPreview();
    }

    private string EffectiveSuffix => _format == "7z" && _advanced.CreateSfx
        ? ".exe"
        : ArchiveOptionBuilder.GetExtension(_format, RequiresTarWrap);

    private void UpdateSfxSuffix()
    {
        if (SuffixText is not null)
            SuffixText.Text = EffectiveSuffix;
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_initializing)
            UpdateOutputPreview();
    }

    private void TargetFolderBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_initializing)
            UpdateOutputPreview();
    }

    private static void SelectChoice(ComboBox combo, string value)
    {
        var items = combo.ItemsSource as IEnumerable<Choice>;
        var match = items?.FirstOrDefault(item => string.Equals(item.Value, value, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
            combo.SelectedItem = match;
        else if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private void UpdateOptionsUi()
    {
        if (LevelCombo is null)
            return;
        var method = CurrentMethod;
        var isTarOrWim = _format is "tar" or "wim";
        var is7z = _format == "7z";
        var isStream = ArchiveOptionBuilder.IsStreamFormat(_format);
        var usesLevel = ArchiveOptionBuilder.UsesCompressionLevel(_format, method);
        LevelCombo.IsEnabled = usesLevel;
        MethodCombo.IsEnabled = _format is "7z" or "zip" or "tar";
        DictCombo.IsEnabled = ArchiveOptionBuilder.SupportsDictionary(_format, method);
        SolidCombo.IsEnabled = is7z;
        if (MethodLabel is not null)
        {
            MethodLabel.Text = isTarOrWim
                ? LocalizationService.T("Create.TarMethodLabel", "打包方式：")
                : LocalizationService.T("Create.MethodLabel", "压缩方法：");
        }
        var supportsPwd = ArchiveOptionBuilder.SupportsPassword(_format);
        if (PasswordInput is not null) PasswordInput.IsEnabled = supportsPwd;
        if (PasswordPlain is not null) PasswordPlain.IsEnabled = supportsPwd;
        if (PasswordDropdownButton is not null) PasswordDropdownButton.IsEnabled = supportsPwd && _passwordEntries.Count > 0;
        if (ShowPasswordCheck is not null) ShowPasswordCheck.IsEnabled = supportsPwd;
        // Only 7z encrypts headers. Keep the checkbox operable whenever 7z is selected:
        // disabling it while checked (for example after the password is cleared) would trap the user.
        if (!is7z)
        {
            EncryptHeadersCheck.IsChecked = false;
            EncryptHeadersCheck.IsEnabled = false;
        }
        else
        {
            EncryptHeadersCheck.IsEnabled = true;
        }
        if (StreamHintText is not null)
        {
            if (isStream)
            {
                var ext = ArchiveOptionBuilder.GetExtension(_format, wrapWithTar: false).TrimStart('.');
                StreamHintText.Text = RequiresTarWrap
                    ? LocalizationService.F("Create.StreamTarHint", "当前格式为单文件流；压缩文件夹或多个项目时将先打包为 TAR（.tar.{0}）。", ext)
                    : LocalizationService.T("Create.StreamFileHint", "当前格式为单文件流（不含加密）；已保留原扩展名以免解压后丢失后缀。");
                StreamHintText.Visibility = Visibility.Visible;
            }
            else
            {
                StreamHintText.Visibility = Visibility.Collapsed;
            }
        }
        UpdateEstimate();
        UpdateAppendAvailability();
    }

    private void UpdateEstimate()
    {
        if (MemCompressText is null || LevelCombo is null)
            return;
        var hw = Environment.ProcessorCount;
        var method = CurrentMethod;
        if (_format is "tar" or "wim" || method.Equals("Copy", StringComparison.OrdinalIgnoreCase))
        {
            MemCompressText.Text = "—";
            MemDecompressText.Text = "—";
            HwThreadsText.Text = $"/ {hw}";
            return;
        }
        var level = (LevelCombo.SelectedItem as Choice)?.Value ?? ArchiveOptionBuilder.GetDefaultLevel(_format, method);
        var dictText = DictCombo.IsEnabled ? ((DictCombo.SelectedItem as Choice)?.Value ?? string.Empty) : string.Empty;
        var threadsText = (ThreadsCombo.SelectedItem as Choice)?.Value ?? string.Empty;
        var estimate = CompressionEstimator.Estimate(_format, method, level, dictText, threadsText);
        MemCompressText.Text = $"{estimate.CompressMiB} MB";
        MemDecompressText.Text = $"{estimate.DecompressMiB} MB";
        HwThreadsText.Text = $"{estimate.Threads} / {hw}";
    }

    private void OptionsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing || MemCompressText is null)
            return;
        if (ReferenceEquals(sender, MethodCombo))
        {
            UpdateLevelChoices();
            UpdateOptionsUi();
            return;
        }
        UpdateEstimate();
        UpdateOutputPreview();
    }

    private void OptionsChanged(object sender, SelectionChangedEventArgs e) => OptionsChanged(sender, (RoutedEventArgs)e);

    private void DeleteAfterCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initializing && DeleteAfterCheck is not null)
            _advanced.DeleteAfterToRecycleBin = DeleteAfterCheck.IsChecked == true;
    }

    private void CompressEachCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || NameBox is null)
            return;
        var each = CompressEachCheck.IsChecked == true;
        NameBox.IsEnabled = !each;
        UpdateSfxSuffix();
        UpdateOptionsUi();
        UpdateOutputPreview();
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationService.T("Create.PickFolderTooltip", "选择保存压缩文件的文件夹"),
            InitialDirectory = Directory.Exists(TargetFolderBox.Text) ? TargetFolderBox.Text : Environment.CurrentDirectory,
        };
        if (dialog.ShowDialog(this) == true)
        {
            TargetFolderBox.Text = dialog.FolderName;
            UpdateOutputPreview();
        }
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
        menu.PlacementTarget = PasswordDropdownButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private string CurrentPassword => ShowPasswordCheck.IsChecked == true ? PasswordPlain.Text : PasswordInput.Password;

    private void SetPassword(string value)
    {
        _updatingPassword = true;
        PasswordInput.Password = value;
        PasswordPlain.Text = value;
        _updatingPassword = false;
        UpdateOptionsUi();
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingPassword)
            return;
        _updatingPassword = true;
        PasswordPlain.Text = PasswordInput.Password;
        _updatingPassword = false;
        UpdateOptionsUi();
    }

    private void PasswordPlain_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingPassword)
            return;
        _updatingPassword = true;
        PasswordInput.Password = PasswordPlain.Text;
        _updatingPassword = false;
        UpdateOptionsUi();
    }

    private void ShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (PasswordPlain is null || PasswordInput is null)
            return;
        if (ShowPasswordCheck.IsChecked == true)
        {
            PasswordPlain.Text = PasswordInput.Password;
            PasswordPlain.Visibility = Visibility.Visible;
            PasswordInput.Visibility = Visibility.Collapsed;
        }
        else
        {
            PasswordInput.Password = PasswordPlain.Text;
            PasswordInput.Visibility = Visibility.Visible;
            PasswordPlain.Visibility = Visibility.Collapsed;
        }
        UpdateOptionsUi();
    }

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || PresetCombo.SelectedItem is not CompressPreset preset)
            return;
        if (PresetCombo.SelectedIndex == 0)
        {
            if (_lastUsedSnapshot is not null)
                ApplyPreset(_lastUsedSnapshot);
            return;
        }
        var unsupported = GetUnsupportedPresetReason(preset);
        if (unsupported is not null)
        {
            MessageDialog.Error(this, unsupported, LocalizationService.T("Create.PresetTitle", "压缩参数预设"));
            // Revert to the last-used snapshot; selecting index 0 re-enters this handler on the supported path.
            PresetCombo.SelectedIndex = 0;
            return;
        }
        ApplyPreset(preset);
    }

    private string? GetUnsupportedPresetReason(CompressPreset preset)
    {
        if (PresetMapping.NormalizeFormat(preset.FormatName) is null)
            return LocalizationService.F("Create.PresetUnsupportedFormat", "预设“{0}”的压缩格式“{1}”在当前版本不受支持，未套用该预设。", preset.Name, preset.FormatName);
        if (VolumeCombo?.ItemsSource is IEnumerable<Choice> volumes &&
            !PresetMapping.IsVolumeSupported(preset.Volume, volumes))
            return LocalizationService.F("Create.PresetUnsupportedVolume", "预设“{0}”的分卷大小“{1}”在当前版本无法表示，未套用该预设。请选择其他预设或新建该预设。", preset.Name, preset.Volume);
        return null;
    }

    private void ApplyPreset(CompressPreset preset)
    {
        var normalizedFormat = PresetMapping.NormalizeFormat(preset.FormatName);
        if (normalizedFormat is null)
            return; // unsupported formats are refused with an explicit message by PresetCombo_SelectionChanged
        _initializing = true;
        var format = FormatCombo.ItemsSource is IEnumerable<Choice> formats
            ? formats.FirstOrDefault(item => item.Value.Equals(normalizedFormat, StringComparison.OrdinalIgnoreCase))
            : null;
        if (format is not null)
        {
            FormatCombo.SelectedItem = format;
            _format = format.Value;
            UpdateFormatSettingsHeader();
            UpdateMethodChoices();
        }
        var combos = preset.Combos;
        if (combos is not null && combos.Length > 4 && MethodCombo.ItemsSource is IEnumerable<Choice> methods)
        {
            var method = PresetMapping.MatchMethod(combos[4], methods);
            if (method is not null)
                SelectChoice(MethodCombo, method);
        }
        UpdateLevelChoices();
        if (combos is not null && combos.Length > 2 && LevelCombo.ItemsSource is IEnumerable<Choice> levels)
        {
            var level = PresetMapping.MatchLevel(combos[2], levels);
            if (level is not null)
                SelectChoice(LevelCombo, level);
        }
        if (combos is not null && combos.Length > 5 && DictCombo.ItemsSource is IEnumerable<Choice> dicts)
        {
            var dict = PresetMapping.NormalizeDictionary(combos[5]);
            if (dicts.Any(item => string.Equals(item.Value, dict, StringComparison.OrdinalIgnoreCase)))
                SelectChoice(DictCombo, dict);
        }
        if (VolumeCombo.ItemsSource is IEnumerable<Choice> volumes)
        {
            var volume = PresetMapping.NormalizeVolume(preset.Volume);
            if (volume is not null && volumes.Any(item => string.Equals(item.Value, volume, StringComparison.OrdinalIgnoreCase)))
                SelectChoice(VolumeCombo, volume);
            else
                SelectChoice(VolumeCombo, string.Empty); // never keep a stale, unrelated volume silently
        }
        if (combos is not null && combos.Length > 7)
        {
            var solid = PresetMapping.NormalizeSolid(combos[7]);
            if (solid is not null)
                SelectChoice(SolidCombo, solid);
        }
        if (combos is not null && combos.Length > 8 && ThreadsCombo.ItemsSource is IEnumerable<Choice> threads)
        {
            var threadValue = PresetMapping.NormalizeThreads(combos[8]);
            if (threads.Any(item => string.Equals(item.Value, threadValue, StringComparison.OrdinalIgnoreCase)))
                SelectChoice(ThreadsCombo, threadValue);
            else
                SelectChoice(ThreadsCombo, string.Empty);
        }

        _advanced.WordSize = combos is not null && combos.Length > 6
            ? PresetMapping.NormalizeWordSize(combos[6])
            : string.Empty;
        _advanced.EncryptionMethod = _format == "zip"
            ? PresetMapping.NormalizeEncryption(combos is not null && combos.Length > 10 ? combos[10] : string.Empty, "zip")
            : string.Empty;
        // 1.2.0 generated Parameters carried raw= and tm/tc/ta tokens. New 24-field presets have
        // explicit tri-states, which always take precedence; null falls back to the parsed value.
        var legacyParameters = PresetMapping.ParseLegacyStructuredOptions(preset.Parameters);
        _advanced.CustomParameters = legacyParameters.RawParameters;
        _advanced.StoreMTime = PresetMapping.PreferExplicitTriState(preset.StoreMTime, legacyParameters.StoreMTime);
        _advanced.StoreCTime = PresetMapping.PreferExplicitTriState(preset.StoreCTime, legacyParameters.StoreCTime);
        _advanced.StoreATime = PresetMapping.PreferExplicitTriState(preset.StoreATime, legacyParameters.StoreATime);

        // Restore SFX exactly as the preset recorded it (SfxMode=false turns it off).
        _advanced.CreateSfx = _format == "7z" && preset.SfxMode;
        _advanced.SfxModulePath = preset.SfxModulePath ?? string.Empty;
        if (_advanced.CreateSfx && string.IsNullOrWhiteSpace(_advanced.SfxModulePath))
            _advanced.SfxModulePath = SfxBuilder.FindDefaultModule(AppContext.BaseDirectory) ?? string.Empty;

        _advanced.DeleteAfterToRecycleBin = preset.DeleteAfterCompressing;
        if (DeleteAfterCheck is not null)
            DeleteAfterCheck.IsChecked = preset.DeleteAfterCompressing;
        EncryptHeadersCheck.IsChecked = preset.EncryptHeaders;
        _initializing = false;
        UpdateSfxSuffix();
        UpdateOptionsUi();
        UpdateOutputPreview();
    }

    private CompressPreset CapturePreset(string name)
    {
        var level = (LevelCombo.SelectedItem as Choice) ?? new Choice("5 - 标准压缩", "5");
        var method = (MethodCombo.SelectedItem as Choice) ?? new Choice("LZMA2", "LZMA2");
        var dict = (DictCombo.SelectedItem as Choice) ?? new Choice("* 自动", "");
        var threads = (ThreadsCombo.SelectedItem as Choice) ?? new Choice("自动", "");
        var solidOn = (SolidCombo.SelectedItem as Choice)?.Value != "0";
        var combos = new string[CompressPreset.ComboCount];
        combos[0] = _format;
        combos[1] = "add";
        combos[2] = level.Label;
        combos[3] = "relative";
        combos[4] = method.Value;
        combos[5] = dict.Value;
        combos[6] = _advanced.WordSize;
        combos[7] = solidOn ? "on" : "off";
        combos[8] = threads.Value;
        combos[10] = _format == "zip" ? _advanced.EncryptionMethod : (EncryptHeadersCheck.IsChecked == true ? "AES-256" : "");
        return new CompressPreset
        {
            Name = name,
            FormatName = _format,
            Volume = (VolumeCombo.SelectedItem as Choice)?.Value ?? string.Empty,
            // Only the user's raw custom parameters belong here. 1.2.0 stored the whole
            // generated options string in this field; ApplyPreset filters those legacy values.
            Parameters = _advanced.CustomParameters,
            SfxMode = _advanced.CreateSfx,
            SfxModulePath = _advanced.SfxModulePath ?? string.Empty,
            StoreMTime = _advanced.StoreMTime,
            StoreCTime = _advanced.StoreCTime,
            StoreATime = _advanced.StoreATime,
            EncryptHeaders = EncryptHeadersCheck.IsChecked == true,
            DeleteAfterCompressing = _advanced.DeleteAfterToRecycleBin,
            OpenShareForWrite = false,
            Combos = combos,
        };
    }

    private string BuildOptions()
    {
        var level = (LevelCombo.SelectedItem as Choice)?.Value ?? "5";
        var method = (MethodCombo.SelectedItem as Choice)?.Value ?? "LZMA2";
        var dict = (DictCombo.SelectedItem as Choice)?.Value ?? "";
        var threads = (ThreadsCombo.SelectedItem as Choice)?.Value ?? "";
        var solidOn = (SolidCombo.SelectedItem as Choice)?.Value != "0";
        var volume = (VolumeCombo?.SelectedItem as Choice)?.Value ?? string.Empty;
        return ArchiveOptionBuilder.Build(
            _format, level, method, dict, threads, solidOn, _advanced.WordSize,
            _advanced.EncryptionMethod, volume, _advanced.CustomParameters,
            _advanced.StoreMTime, _advanced.StoreCTime, _advanced.StoreATime);
    }

    private void AdvancedOptions_Click(object sender, RoutedEventArgs e)
    {
        var each = CompressEachCheck.IsChecked == true;
        var canAppend = !each &&
                        ArchiveOptionBuilder.SupportsAppend(_format) &&
                        !_advanced.CreateSfx &&
                        string.IsNullOrEmpty((VolumeCombo?.SelectedItem as Choice)?.Value) &&
                        File.Exists(BuildOutputPath());
        _advanced.AppendExisting = AppendCheck.IsChecked == true;
        _advanced.DeleteAfterToRecycleBin = DeleteAfterCheck.IsChecked == true;
        var dialog = new AdvancedOptionsWindow(this, _format, canAppend, _advanced, CurrentMethod);
        if (dialog.ShowDialog() == true)
        {
            _advanced = dialog.Result;
            var append = _advanced.AppendExisting && canAppend && !_advanced.CreateSfx;
            if (append)
            {
                _advanced.DeleteAfterToRecycleBin = false;
                DeleteAfterCheck.IsChecked = false;
            }
            else
            {
                DeleteAfterCheck.IsChecked = _advanced.DeleteAfterToRecycleBin;
            }
            UpdateSfxSuffix();
            AppendCheck.IsChecked = append;
            UpdateOptionsUi();
            UpdateOutputPreview();
        }
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        var initialName = PresetCombo.SelectedIndex > 0 && PresetCombo.SelectedItem is CompressPreset cur ? cur.Name : string.Empty;
        var candidate = CapturePreset(initialName);
        var dialog = new SavePresetWindow(this, _session, candidate);
        if (dialog.ShowDialog() == true)
            LoadPresets(dialog.SavedPreset?.Name);
    }

    private string BuildOutputPath()
    {
        var folder = TargetFolderBox.Text.Trim();
        var name = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(name))
            return string.Empty;
        var suffix = EffectiveSuffix;
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            name += suffix;
        return Path.Combine(folder, name);
    }

    private void UpdateOutputPreview()
    {
        if (OutputPreviewText is null)
            return;
        var folder = TargetFolderBox.Text.Trim();
        var each = CompressEachCheck?.IsChecked == true;
        if (each)
        {
            var ext = EffectiveSuffix;
            OutputPreviewText.Text = string.IsNullOrEmpty(folder)
                ? string.Empty
                : LocalizationService.F("Create.PreviewEachFmt", "将分别为 {0} 个项目生成独立 {1} 归档 → {2}", _inputPaths.Count, ext, folder);
            OutputPreviewText.ToolTip = folder;
            UpdateAppendAvailability();
            return;
        }
        var path = BuildOutputPath();
        var volume = (VolumeCombo?.SelectedItem as Choice)?.Value ?? string.Empty;
        OutputPreviewText.Text = string.IsNullOrEmpty(path)
            ? string.Empty
            : _format == "7z" && _advanced.CreateSfx
                ? LocalizationService.F("Create.PreviewSfxFmt", "SFX 自解压输出：{0}", path)
                : string.IsNullOrEmpty(volume)
                    ? LocalizationService.F("Create.PreviewOutputFmt", "输出：{0}", path)
                    : LocalizationService.F("Create.PreviewVolumeFmt", "分卷输出：{0}.001 …", path);
        OutputPreviewText.ToolTip = path;
        UpdateAppendAvailability();
    }

    private void UpdateAppendAvailability()
    {
        if (AppendCheck is null)
            return;
        var each = CompressEachCheck?.IsChecked == true;
        // Individual compression never appends; hide the option instead of just disabling it.
        AppendCheck.Visibility = each ? Visibility.Collapsed : Visibility.Visible;
        var canAppend = !each &&
                        ArchiveOptionBuilder.SupportsAppend(_format) &&
                        !(_format == "7z" && _advanced.CreateSfx) &&
                        string.IsNullOrEmpty((VolumeCombo?.SelectedItem as Choice)?.Value) &&
                        File.Exists(BuildOutputPath());
        AppendCheck.IsEnabled = canAppend;
        if (!canAppend)
            AppendCheck.IsChecked = false;
        UpdateDeleteAfterAvailability();
    }

    private void AppendCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initializing && AppendCheck is not null)
            UpdateDeleteAfterAvailability();
    }

    private void UpdateDeleteAfterAvailability()
    {
        if (DeleteAfterCheck is null)
            return;
        var append = AppendCheck?.IsChecked == true;
        if (append)
        {
            DeleteAfterCheck.IsChecked = false;
            _advanced.DeleteAfterToRecycleBin = false;
        }
        // Appending keeps existing archive content; deleting the sources would be an unfulfillable promise.
        DeleteAfterCheck.IsEnabled = !append;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        UpdateOutputPreview();
        var folder = TargetFolderBox.Text.Trim();
        var name = NameBox.Text.Trim();
        var each = CompressEachCheck.IsChecked == true;
        var title = LocalizationService.T("Create.Title", "新建压缩文件");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            MessageDialog.Error(this, LocalizationService.T("Create.ErrFolderMissing", "请选择存在的输出文件夹。"), title);
            return;
        }
        if (!each && (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('\\') || name.Contains('/')))
        {
            MessageDialog.Error(this, LocalizationService.T("Create.ErrInvalidName", "请输入有效的压缩文件名。"), title);
            return;
        }
        var supportsPwd = ArchiveOptionBuilder.SupportsPassword(_format);
        var password = supportsPwd ? CurrentPassword : string.Empty;
        var encryptHeaders = _format == "7z" && EncryptHeadersCheck.IsChecked == true;
        if (encryptHeaders && string.IsNullOrEmpty(password))
        {
            MessageDialog.Error(this, LocalizationService.T("Create.ErrHeaderPassword", "勾选“加密文件名”时必须输入密码。"), title);
            return;
        }
        var output = each ? folder : BuildOutputPath();
        var volume = (VolumeCombo.SelectedItem as Choice)?.Value ?? string.Empty;
        var createSfx = _format == "7z" && _advanced.CreateSfx;
        var sfxModule = (_advanced.SfxModulePath ?? string.Empty).Trim();
        if (createSfx)
        {
            if (!string.IsNullOrEmpty(volume))
            {
                MessageDialog.Error(this, LocalizationService.T("Create.ErrSfxVolume", "自解压文件（SFX）不能同时启用分卷。"), title);
                return;
            }
            if (!SfxBuilder.IsValidSfxStub(sfxModule, out var reason))
            {
                MessageDialog.Error(this, reason ?? LocalizationService.T("Create.ErrSfxModule", "请选择有效的 SFX 模块。"), title);
                return;
            }
            _advanced.SfxModulePath = sfxModule;
        }
        if (!each && !string.IsNullOrEmpty(volume) && File.Exists(output))
        {
            MessageDialog.Error(this, LocalizationService.T("Create.ErrVolumeExists", "分卷创建要求目标归档路径尚不存在。"), title);
            return;
        }
        var append = !each && !createSfx && AppendCheck.IsChecked == true;
        var deleteAfter = DeleteAfterCheck.IsChecked == true && !append;
        try
        {
            IReadOnlyList<string> outputs = each
                ? _inputPaths.Select(path =>
                {
                    var isStream = ArchiveOptionBuilder.IsStreamFormat(_format);
                    var wrap = isStream && Directory.Exists(path.TrimEnd('\\', '/'));
                    var itemExt = createSfx ? ".exe" : ArchiveOptionBuilder.GetExtension(_format, wrap);
                    return OutputPathSafety.GetIndividualOutputPath(path, folder, itemExt, keepFileExtension: isStream);
                }).ToList()
                : new[] { output };
            var pathError = OutputPathSafety.Validate(_inputPaths, outputs, deleteAfter);
            if (pathError is not null)
            {
                MessageDialog.Error(this, pathError, title);
                return;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            MessageDialog.Error(this, LocalizationService.F("Create.ErrInvalidOutput", "输出路径无效：{0}", exception.Message), title);
            return;
        }
        _advanced.DeleteAfterToRecycleBin = deleteAfter;
        if (_session.Settings.RememberLastCompressParams)
        {
            var last = CapturePreset("LastUsed");
            _session.Settings.LastCompressPreset = CompressPresetStore.Serialize([last]);
            HelloZip.Core.Settings.SettingsStore.SaveLastCompressPreset(_session.Backend, _session.Settings.LastCompressPreset);
        }
        Request = new CreateArchiveRequest(
            _inputPaths, output, _format, BuildOptions(),
            string.IsNullOrEmpty(password) ? null : password, encryptHeaders,
            append,
            deleteAfter,
            createSfx, createSfx ? sfxModule : null,
            each, folder,
            RequiresTarWrap);
        DialogResult = true;
    }
}
