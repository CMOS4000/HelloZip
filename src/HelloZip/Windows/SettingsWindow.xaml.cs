using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HelloZip.Services;
using HelloZip.Core.Settings;
using HelloZip.Core.Storage;
using HelloZip.Core.Utilities;
using Microsoft.Win32;

namespace HelloZip.Windows;

#pragma warning disable CA1001 // Owned CancellationTokenSource is cancelled and disposed in the Closed handler.
public partial class SettingsWindow : Window
{
    private sealed record SimplifiedMenuToggle(string LocKey, string FallbackLabel, ContextMenuCommands Flags);

    private sealed class MutableChoice : INotifyPropertyChanged
    {
        private string _label;

        public MutableChoice(string label, string value)
        {
            _label = label;
            Value = value;
        }

        public string Value { get; }

        public string Label
        {
            get => _label;
            set
            {
                if (string.Equals(_label, value, StringComparison.Ordinal))
                    return;
                _label = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public override string ToString() => _label;
    }

    // Simplified 10-item view over the 18-bit context-menu mask (preserves untouched bits on save).
    private static readonly SimplifiedMenuToggle[] SimplifiedMenuItems =
    [
        new("Settings.MenuOpen", "打开", ContextMenuCommands.Open),
        new("Settings.MenuRename", "重命名", ContextMenuCommands.Rename),
        new("Settings.MenuDelete", "删除", ContextMenuCommands.Delete),
        new("Settings.MenuCopyCutPaste", "复制 / 剪切 / 粘贴", ContextMenuCommands.Copy | ContextMenuCommands.Cut | ContextMenuCommands.Paste),
        new("Settings.MenuNewFolder", "新建文件夹", ContextMenuCommands.NewFolder),
        new("Settings.MenuAddToArchive", "添加到压缩包", ContextMenuCommands.AddToArchive),
        new("Settings.MenuExtract", "解压（解压到 / 当前文件夹）", ContextMenuCommands.Extract | ContextMenuCommands.ExtractHere),
        new("Settings.MenuTest", "测试压缩包", ContextMenuCommands.TestArchive),
        new("Settings.MenuHash", "哈希校验", ContextMenuCommands.Hash),
        new("Settings.MenuProperties", "属性 / 压缩包信息", ContextMenuCommands.Properties),
    ];

    internal static readonly IReadOnlyList<Choice> FileSizeUnitChoices =
    [
        new("B", "0"),
        new("KB", "1"),
        new("MB", "2"),
        new("GB", "3"),
    ];

    private readonly AppSession _session;
    private readonly DispatcherTimer _debouncedCommitTimer;
    private HelloZipSettings _working;
    private uint _contextMenuMask;
    private uint _smartSingle;
    private uint _smartMulti;
    private bool _smartGroup;
    private bool _initializing = true;
    private readonly List<CheckBox> _menuBoxes = [];
    private readonly List<(string Extension, CheckBox Box)> _assocBoxes = [];
    private bool _updatingAssociations;
    private readonly MutableChoice[] _languageChoices;
    private readonly MutableChoice[] _themeModeChoices;
    private readonly MutableChoice[] _zoneIdChoices;
    private readonly MutableChoice[] _defaultCompressLevelChoices;
    private readonly CancellationTokenSource _diagnosticsCts = new();
    private bool _diagnosticsBusy;
    private bool _closed;

    public SettingsWindow(Window? owner, AppSession session)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // ContentScrollViewer already scrolls the settings vertically; cap the window itself to the
        // monitor work area so a 520-DIP MinHeight/660-DIP Height cannot exceed a small or
        // high-DPI work area. At normal 100% sizes the declared values stay unchanged.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _session = session;
        _working = session.Settings.Clone();
        _debouncedCommitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _debouncedCommitTimer.Tick += (_, _) =>
        {
            _debouncedCommitTimer.Stop();
            CommitSettings();
        };

        if (_session.Backend is not WindowsRegistryBackend)
        {
            PortableIntegrationInfo.Visibility = Visibility.Visible;
            DefaultAssociationCard.Visibility = Visibility.Collapsed;
            ExplorerMenuCard.Visibility = Visibility.Collapsed;
        }
        else
        {
            BuildFileAssociationCheckboxes();
            RefreshFileAssociationStates();
            Activated += (_, _) =>
            {
                if (!_closed)
                    RefreshFileAssociationStates();
            };
        }

        foreach (var item in SimplifiedMenuItems)
        {
            var label = LocalizationService.T(item.LocKey, item.FallbackLabel);
            var box = new CheckBox
            {
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                Tag = item.Flags,
                Margin = new Thickness(0, 2, 14, 2),
                Style = (Style)FindResource("SettingsCheckBoxStyle"),
            };
            AutomationProperties.SetName(box, label);
            box.Checked += ContextBox_Changed;
            box.Unchecked += ContextBox_Changed;
            _menuBoxes.Add(box);
            ContextMenuGrid.Children.Add(box);
        }

        SizeUnitCombo.ItemsSource = FileSizeUnitChoices;
        // Keep ItemsSource instances stable for the lifetime of the window so switching
        // language never replaces a ComboBox's ItemsSource inside its own SelectionChanged handler.
        _languageChoices = _session.Localization.SelectableLocales
            .Select(l => new MutableChoice(
                string.IsNullOrEmpty(l.Code)
                    ? LocalizationService.T("Common.FollowSystem", "跟随系统")
                    : l.DisplayName,
                l.Code))
            .ToArray();
        LanguageCombo.ItemsSource = _languageChoices;

        _themeModeChoices =
        [
            new(LocalizationService.T("Common.FollowSystem", "跟随系统"), "0"),
            new(LocalizationService.T("Settings.ThemeLight", "浅色"), "1"),
            new(LocalizationService.T("Settings.ThemeDark", "深色"), "2"),
        ];
        ThemeModeCombo.ItemsSource = _themeModeChoices;

        _zoneIdChoices =
        [
            new(LocalizationService.T("Settings.ZoneNo", "否"), "0"),
            new(LocalizationService.T("Settings.ZoneYes", "是"), "1"),
            new(LocalizationService.T("Settings.ZoneOfficeExe", "仅办公与可执行文件"), "2"),
        ];
        ZoneIdCombo.ItemsSource = _zoneIdChoices;

        _defaultCompressLevelChoices =
        [
            new(LocalizationService.T("Settings.LevelFormatDefault", "跟随格式默认"), "0"),
            new(LocalizationService.T("Create.LevelStore", "打包文件"), "1"),
            new(LocalizationService.T("Create.LevelUltraFast", "极速压缩"), "2"),
            new(LocalizationService.T("Create.LevelFast", "快速压缩"), "3"),
            new(LocalizationService.T("Create.LevelStandard", "标准压缩"), "4"),
            new(LocalizationService.T("Create.LevelHigh", "较高压缩"), "5"),
            new(LocalizationService.T("Create.LevelMax", "极限压缩"), "6"),
        ];
        DefaultCompressLevelCombo.ItemsSource = _defaultCompressLevelChoices;

        ApplyLocalizedDynamicText(_working.Language, _working.PropagateZoneId);
        LoadSettingsIntoUi(_working);
        UpdateAssetSummaries();
        _session.SettingsChanged += Session_SettingsChanged;
        Closed += (_, _) =>
        {
            _session.SettingsChanged -= Session_SettingsChanged;
            _closed = true;
            try { _diagnosticsCts.Cancel(); } catch (ObjectDisposedException) { }
            _diagnosticsCts.Dispose();
        };
        ShowSection(0);
    }

    private void Session_SettingsChanged(object? sender, EventArgs e)
    {
        void SyncFromSession()
        {
            // PersistSettings raises SettingsChanged synchronously before CommitSettings returns,
            // so always read the authoritative _session.Settings instead of a stale _working snapshot.
            _working = _session.Settings.Clone();
            ApplyLocalizedDynamicText(_working.Language, _working.PropagateZoneId);
            UpdateAssetSummaries();
        }
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(SyncFromSession));
            return;
        }
        SyncFromSession();
    }

    private string NormalizeSelectableLanguage(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
            return string.Empty;
        return _languageChoices.Any(c => string.Equals(c.Value, languageCode, StringComparison.OrdinalIgnoreCase))
            ? languageCode
            : LocalizationService.ResolveUiLocale(languageCode);
    }

    private void ApplyLocalizedDynamicText(string? selectedLanguageCode, uint? selectedZoneId = null)
    {
        var prevInit = _initializing;
        _initializing = true;
        try
        {
            for (var i = 0; i < SimplifiedMenuItems.Length && i < _menuBoxes.Count; i++)
            {
                var label = LocalizationService.T(SimplifiedMenuItems[i].LocKey, SimplifiedMenuItems[i].FallbackLabel);
                if (_menuBoxes[i].Content is TextBlock textBlock)
                    textBlock.Text = label;
                else
                    _menuBoxes[i].Content = label;
                AutomationProperties.SetName(_menuBoxes[i], label);
            }

            var selectable = _session.Localization.SelectableLocales;
            for (var i = 0; i < _languageChoices.Length && i < selectable.Count; i++)
            {
                _languageChoices[i].Label = string.IsNullOrEmpty(selectable[i].Code)
                    ? LocalizationService.T("Common.FollowSystem", "跟随系统")
                    : selectable[i].DisplayName;
            }
            var wantedLang = NormalizeSelectableLanguage(selectedLanguageCode ?? _session.Settings.Language);
            var targetLangItem = _languageChoices.FirstOrDefault(c => string.Equals(c.Value, wantedLang, StringComparison.OrdinalIgnoreCase))
                                 ?? _languageChoices[0];
            if (!ReferenceEquals(LanguageCombo.SelectedItem, targetLangItem))
                LanguageCombo.SelectedItem = targetLangItem;

            _themeModeChoices[0].Label = LocalizationService.T("Common.FollowSystem", "跟随系统");
            _themeModeChoices[1].Label = LocalizationService.T("Settings.ThemeLight", "浅色");
            _themeModeChoices[2].Label = LocalizationService.T("Settings.ThemeDark", "深色");
            var targetTheme = _session.Settings.ThemeMode.ToString();
            var targetThemeItem = _themeModeChoices.FirstOrDefault(c => c.Value == targetTheme) ?? _themeModeChoices[0];
            if (!ReferenceEquals(ThemeModeCombo.SelectedItem, targetThemeItem))
                ThemeModeCombo.SelectedItem = targetThemeItem;
            ThemeHighContrastNote.Visibility = SystemParameters.HighContrast ? Visibility.Visible : Visibility.Collapsed;

            _zoneIdChoices[0].Label = LocalizationService.T("Settings.ZoneNo", "否");
            _zoneIdChoices[1].Label = LocalizationService.T("Settings.ZoneYes", "是");
            _zoneIdChoices[2].Label = LocalizationService.T("Settings.ZoneOfficeExe", "仅办公与可执行文件");
            var targetZone = (selectedZoneId ?? _session.Settings.PropagateZoneId).ToString();
            var targetZoneItem = _zoneIdChoices.FirstOrDefault(c => c.Value == targetZone) ?? _zoneIdChoices[1];
            if (!ReferenceEquals(ZoneIdCombo.SelectedItem, targetZoneItem))
                ZoneIdCombo.SelectedItem = targetZoneItem;

            _defaultCompressLevelChoices[0].Label = LocalizationService.T("Settings.LevelFormatDefault", "跟随格式默认");
            _defaultCompressLevelChoices[1].Label = LocalizationService.T("Create.LevelStore", "打包文件");
            _defaultCompressLevelChoices[2].Label = LocalizationService.T("Create.LevelUltraFast", "极速压缩");
            _defaultCompressLevelChoices[3].Label = LocalizationService.T("Create.LevelFast", "快速压缩");
            _defaultCompressLevelChoices[4].Label = LocalizationService.T("Create.LevelStandard", "标准压缩");
            _defaultCompressLevelChoices[5].Label = LocalizationService.T("Create.LevelHigh", "较高压缩");
            _defaultCompressLevelChoices[6].Label = LocalizationService.T("Create.LevelMax", "极限压缩");

            var assemblyVersion = typeof(SettingsWindow).Assembly.GetName().Version;
            AboutVersionText.Text = LocalizationService.F(
                "Settings.AboutVersionFmt",
                "HelloZip {0}.{1}.{2}（x64）",
                assemblyVersion?.Major ?? 0,
                assemblyVersion?.Minor ?? 0,
                assemblyVersion?.Build ?? 0);

            if (_assocBoxes.Count > 0)
                RefreshFileAssociationStates();
        }
        finally
        {
            _initializing = prevInit;
        }
    }

    private void LoadSettingsIntoUi(HelloZipSettings settings)
    {
        _initializing = true;
        try
        {
            _working = settings.Clone();
            _contextMenuMask = _working.ContextMenuMask;
            _smartSingle = _working.SmartExtractSingleMode;
            _smartMulti = _working.SmartExtractMultiMode;
            _smartGroup = _working.SmartExtractGroupIntoFolder;

            // 3: 菜单与集成
            ExpOpenCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.Open) != 0;
            ExpTestCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.Test) != 0;
            ExpSmartExtractCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.SmartExtract) != 0;
            ExpSmartExtractFolderCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.SmartExtractToFolder) != 0;
            ExpExtractHereCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.ExtractHere) != 0;
            ExpExtractToFolderCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.ExtractToFolder) != 0;
            ExpCompressCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.Compress) != 0;
            ExpQuickCompressZipCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.QuickCompressZip) != 0;
            ExpQuickCompress7zCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.QuickCompress7z) != 0;
            ExpHashCheck.IsChecked = (_working.ExplorerMenuMask & (uint)ExplorerMenuCommands.Hash) != 0;
            CompressSingleCheck.IsChecked = _working.CompressSingleArchive;
            CascadedExplorerMenuCheck.IsChecked = _working.CascadedExplorerMenu;
            HideExplorerMenuIconsCheck.IsChecked = _working.HideExplorerMenuIcons;

            foreach (var box in _menuBoxes)
            {
                var flags = (uint)(ContextMenuCommands)box.Tag;
                box.IsChecked = (_contextMenuMask & flags) != 0;
            }

            // 0: 常规 — 界面语言与浏览/窗口行为
            var wantedLang = NormalizeSelectableLanguage(_working.Language);
            LanguageCombo.SelectedItem = _languageChoices.FirstOrDefault(c => string.Equals(c.Value, wantedLang, StringComparison.OrdinalIgnoreCase))
                                         ?? _languageChoices[0];
            ExitOnEscCheck.IsChecked = _working.ExitOnEsc;
            ShowFullPathInTitleCheck.IsChecked = _working.ShowFullPathInTitle;
            AutoEnterSingleRootCheck.IsChecked = _working.AutoEnterSingleRootFolder;
            RememberRecentFilesCheck.IsChecked = _working.RememberRecentFiles;

            // 1: 外观
            ThemeModeCombo.SelectedItem = _themeModeChoices.FirstOrDefault(c => c.Value == _working.ThemeMode.ToString())
                                          ?? _themeModeChoices[0];
            SizeUnitCombo.SelectedItem = SizeUnitCombo.ItemsSource.Cast<Choice>().FirstOrDefault(c => c.Value == _working.FileSizeUnit.ToString())
                                         ?? SizeUnitCombo.ItemsSource.Cast<Choice>().First();

            var fonts = FontHelper.EnumerateDisplayFontFamilies().ToList();
            var resolvedCurrent = FontHelper.Resolve(_working.FontFamily, _working.FontSizeTenths * 96.0 / 720.0);
            if (!fonts.Contains(resolvedCurrent.FamilyName, StringComparer.OrdinalIgnoreCase))
                fonts.Insert(0, resolvedCurrent.FamilyName);
            FontFamilyCombo.ItemsSource = fonts;
            FontFamilyCombo.SelectedItem = fonts.FirstOrDefault(f => string.Equals(f, resolvedCurrent.FamilyName, StringComparison.OrdinalIgnoreCase))
                                          ?? fonts.FirstOrDefault();
            PopulateFontWeights(resolvedCurrent.FamilyName, resolvedCurrent.Weight);
            FontSizeSlider.Value = Math.Clamp(_working.FontSizeTenths / 10.0, 6.0, 32.0);

            // 2: 压缩与解压
            SuppressCompressPromptCheck.IsChecked = _working.SuppressCompressCompletePrompt;
            SuppressExtractPromptCheck.IsChecked = _working.SuppressExtractCompletePrompt;
            OpenFolderAfterExtractCheck.IsChecked = _working.OpenFolderAfterExtract;
            TestAfterCompressCheck.IsChecked = _working.TestArchiveAfterCompress;
            OneStepExtractCheck.IsChecked = _working.OneStepExtractCompoundTar;
            OneStepMaxSizeBox.Text = _working.OneStepExtractMaxSizeMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
            OneStepMaxSizeBox.IsEnabled = _working.OneStepExtractCompoundTar;
            ExcludeThumbsDbCheck.IsChecked = _working.ExcludeThumbsDbOnCompress;
            ExcludePatternsBox.Text = _working.CompressExcludePatterns;
            CompressFolderSourceRadio.IsChecked = _working.DefaultCompressFolderMode == 0;
            CompressFolderLastRadio.IsChecked = _working.DefaultCompressFolderMode == 1;
            CompressFolderCustomRadio.IsChecked = _working.DefaultCompressFolderMode == 2;
            DefaultCompressFolderBox.Text = _working.DefaultCompressFolderPath;
            UpdateCompressFolderUi();
            DefaultCompressLevelCombo.SelectedItem = _defaultCompressLevelChoices.FirstOrDefault(c => c.Value == _working.DefaultCompressLevel.ToString())
                                                     ?? _defaultCompressLevelChoices[0];
            DeleteSourceToRecycleBinCheck.IsChecked = _working.DeleteSourceToRecycleBin;

            // 5: 工具与高级
            WorkTempRadio.IsChecked = _working.WorkFolderMode == 0;
            WorkCurrentRadio.IsChecked = _working.WorkFolderMode == 1;
            WorkCustomRadio.IsChecked = _working.WorkFolderMode == 2;
            WorkPathBox.Text = _working.WorkFolderPath;
            WorkRemovableCheck.IsChecked = _working.WorkFolderRemovableOnly;
            UpdateWorkFolderUi();

            ExtractOnOpenCheck.IsChecked = _working.ExtractOnOpen;
            ZoneIdCombo.SelectedItem = _zoneIdChoices.FirstOrDefault(c => c.Value == _working.PropagateZoneId.ToString())
                                       ?? _zoneIdChoices[1];

            ViewerPathBox.Text = _working.ViewerPath;
            EditorPathBox.Text = _working.EditorPath;
            DiffPathBox.Text = _working.DiffPath;
        }
        finally
        {
            _initializing = false;
        }
        UpdatePreview();
    }

    internal void SelectSection(int index)
    {
        NavList.SelectedIndex = Math.Clamp(index, 0, 6);
        ShowSection(NavList.SelectedIndex);
        ContentScrollViewer.ScrollToHome();
    }

    private void UpdateAssetSummaries()
    {
        var entries = _session.PasswordBook.Load();
        PasswordBookSummaryText.Text = _session.PasswordBook.ProtectedLoadFailed
            ? (_session.PasswordBook.ProtectedReadFailed
                ? LocalizationService.T("Settings.PasswordBookReadFailed", "密码本读取失败（只读）")
                : LocalizationService.T("Settings.PasswordBookUnreadable", "密码本无法解密（只读）"))
            : LocalizationService.F("Settings.PasswordCountFmt", "已保存 {0} 条密码", entries.Count);
    }

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GeneralPanel is null)
            return;
        ShowSection(NavList.SelectedIndex < 0 ? 0 : NavList.SelectedIndex);
        ContentScrollViewer?.ScrollToHome();
    }

    private void ShowSection(int index)
    {
        GeneralPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppearancePanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        CompressPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        IntegrationPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        PasswordsPanel.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;
        FilesAndToolsPanel.Visibility = index == 5 ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = index == 6 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
            Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!FlushDebouncedCommit())
            e.Cancel = true;
    }

    private void ScheduleDebouncedCommit()
    {
        if (_initializing)
            return;
        _debouncedCommitTimer.Stop();
        _debouncedCommitTimer.Start();
    }

    private bool FlushDebouncedCommit()
    {
        if (!_debouncedCommitTimer.IsEnabled)
            return true;
        _debouncedCommitTimer.Stop();
        return CommitSettings();
    }

    private void CompressFolderRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
            return;
        UpdateCompressFolderUi();
        CommitSettings();
    }

    private void UpdateCompressFolderUi()
    {
        var enabled = CompressFolderCustomRadio.IsChecked == true;
        DefaultCompressFolderBox.IsEnabled = enabled;
        DefaultCompressFolderBrowseButton.IsEnabled = enabled;
    }

    private void BrowseDefaultCompressFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog
        {
            Title = LocalizationService.T("Settings.PickDefaultCompressFolder", "选择默认压缩保存文件夹"),
            InitialDirectory = Directory.Exists(DefaultCompressFolderBox.Text) ? DefaultCompressFolderBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (picker.ShowDialog(this) == true)
        {
            DefaultCompressFolderBox.Text = picker.FolderName;
            _debouncedCommitTimer.Stop();
            CommitSettings();
        }
    }

    private void ClearRecentFiles_Click(object sender, RoutedEventArgs e)
    {
        if (!_session.ClearRecentFiles())
        {
            MessageDialog.Error(
                this,
                LocalizationService.T("Settings.SaveFailed", "保存设置失败：配置存储不可写。"),
                LocalizationService.T("Settings.Title", "设置"));
            return;
        }
        _working = _session.Settings.Clone();
        MessageDialog.Info(
            this,
            LocalizationService.T("Settings.RecentFilesCleared", "已清除最近打开的压缩包历史。"),
            LocalizationService.T("Settings.Title", "设置"));
    }

    private void ExportSettings_Click(object sender, RoutedEventArgs e)
    {
        FlushDebouncedCommit();
        var picker = new SaveFileDialog
        {
            Title = LocalizationService.T("Settings.ExportSettings", "导出设置..."),
            Filter = LocalizationService.T("Settings.JsonFilter", "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*"),
            FileName = "HelloZip-settings.json",
            DefaultExt = ".json",
        };
        if (picker.ShowDialog(this) != true)
            return;
        try
        {
            var json = SettingsExchange.ExportToJson(_session.Settings);
            File.WriteAllText(picker.FileName, json, System.Text.Encoding.UTF8);
            MessageDialog.Info(
                this,
                LocalizationService.T("Settings.ExportDone", "设置已成功导出。"),
                LocalizationService.T("Settings.ExchangeTitle", "导出与导入设置"));
        }
        catch (Exception ex)
        {
            MessageDialog.Error(
                this,
                LocalizationService.F("Settings.ExportFailedFmt", "导出设置失败：{0}", ex.Message),
                LocalizationService.T("Settings.ExchangeTitle", "导出与导入设置"));
        }
    }

    private void ImportSettings_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = LocalizationService.T("Settings.ImportSettings", "导入设置..."),
            Filter = LocalizationService.T("Settings.JsonFilter", "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*"),
        };
        if (picker.ShowDialog(this) != true)
            return;
        var result = SettingsExchange.ImportFromFile(picker.FileName, _session.Settings);
        if (!result.Succeeded || result.Settings is null)
        {
            MessageDialog.Error(
                this,
                LocalizationService.F("Settings.ImportFailedFmt", "导入设置失败：{0}", result.ErrorMessage ?? string.Empty),
                LocalizationService.T("Settings.ExchangeTitle", "导出与导入设置"));
            return;
        }
        _debouncedCommitTimer.Stop();
        if (!_session.PersistSettings(result.Settings))
        {
            MessageDialog.Error(
                this,
                LocalizationService.T("Settings.SaveFailed", "保存设置失败：配置存储不可写。"),
                LocalizationService.T("Settings.ExchangeTitle", "导出与导入设置"));
            return;
        }
        LoadSettingsIntoUi(_session.Settings);
        ApplyLocalizedDynamicText(_session.Settings.Language, _session.Settings.PropagateZoneId);
        MessageDialog.Info(
            this,
            LocalizationService.T("Settings.ImportDone", "设置已成功导入并应用。"),
            LocalizationService.T("Settings.ExchangeTitle", "导出与导入设置"));
    }

    private void OneStepExtractCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (OneStepMaxSizeBox is not null)
            OneStepMaxSizeBox.IsEnabled = OneStepExtractCheck.IsChecked == true;
        if (!_initializing)
            CommitSettings();
    }

    private void ImmediateSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initializing)
            CommitSettings();
    }

    private void ImmediateSetting_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing)
            CommitSettings();
    }

    private void PathBox_TextChanged(object sender, TextChangedEventArgs e) => ScheduleDebouncedCommit();

    private void PathBox_LostFocus(object sender, RoutedEventArgs e) => FlushDebouncedCommit();

    private void BuildFileAssociationCheckboxes()
    {
        FileAssociationGrid.Children.Clear();
        _assocBoxes.Clear();
        foreach (var entry in FileAssociationCatalog.Entries)
        {
            var label = "." + entry.Extension;
            var box = new CheckBox
            {
                Content = label,
                Tag = entry.Extension,
                MinWidth = 86,
                Margin = new Thickness(0, 2, 10, 2),
                ToolTip = entry.Description,
                Style = (Style)FindResource("SettingsCheckBoxStyle"),
            };
            AutomationProperties.SetName(box, label);
            box.Checked += AssociationCheck_Changed;
            box.Unchecked += AssociationCheck_Changed;
            _assocBoxes.Add((entry.Extension, box));
            FileAssociationGrid.Children.Add(box);
        }
    }

    private void RefreshFileAssociationStates()
    {
        if (_assocBoxes.Count == 0 || _updatingAssociations)
            return;
        _updatingAssociations = true;
        try
        {
            var statuses = FileAssociationService.QueryAllStatuses();
            var associatedCount = 0;
            var protectedTooltip = LocalizationService.T(
                "Settings.AssocProtectedTooltip",
                "已被 Windows 默认应用锁定，请在“打开系统设置”中确认");
            foreach (var (ext, box) in _assocBoxes)
            {
                var status = statuses.TryGetValue(ext, out var s)
                    ? s
                    : new FileAssociationStatus(false, false, null);
                box.IsChecked = status.IsAssociated;
                if (status.IsAssociated)
                    associatedCount++;
                var entry = FileAssociationCatalog.FindByExtension(ext);
                box.ToolTip = status.IsOverriddenByUserChoice
                    ? protectedTooltip
                    : entry?.Description ?? ("." + ext);
            }
            AssociationSummaryText.Text = LocalizationService.F(
                "Settings.AssocSummaryFmt",
                "已关联 {0} / {1} 种格式",
                associatedCount,
                _assocBoxes.Count);
            ClearAssociationsButton.IsEnabled = associatedCount > 0;
        }
        finally
        {
            _updatingAssociations = false;
        }
    }

    private void SetAssociationStatusMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            AssociationStatusText.Text = string.Empty;
            AssociationStatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            AssociationStatusText.Text = message;
            AssociationStatusText.Visibility = Visibility.Visible;
        }
    }

    private void AssociationCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || _updatingAssociations || sender is not CheckBox { Tag: string ext } box)
            return;
        var wantAssociated = box.IsChecked == true;
        var result = FileAssociationService.SetAssociated(ext, wantAssociated);
        RefreshFileAssociationStates();
        if (result.FailedExtensions.Count > 0)
        {
            SetAssociationStatusMessage(LocalizationService.F(
                "Settings.AssocFailedFmt",
                "更新文件关联失败：{0}",
                result.ErrorMessage ?? string.Join(", ", result.FailedExtensions.Select(x => "." + x))));
        }
        else if (wantAssociated && result.ProtectedExtensions.Count > 0)
        {
            SetAssociationStatusMessage(LocalizationService.F(
                "Settings.AssocProtectedSingleFmt",
                ".{0} 已被 Windows 默认应用锁定，请在“打开系统设置”中确认。",
                ext));
        }
        else
        {
            SetAssociationStatusMessage(null);
        }
    }

    private void AssociateCommon_Click(object sender, RoutedEventArgs e)
    {
        var result = FileAssociationService.RegisterCommon();
        ReportAssociationBatchResult(
            result,
            FileAssociationCatalog.CommonExtensions.Count,
            "Settings.AssocCommonDoneFmt",
            "已关联 {0} 种常用格式。");
    }

    private void AssociateAll_Click(object sender, RoutedEventArgs e)
    {
        var result = FileAssociationService.RegisterAll();
        ReportAssociationBatchResult(
            result,
            FileAssociationCatalog.Entries.Count,
            "Settings.AssocAllDoneFmt",
            "已关联全部 {0} 种支持格式。");
    }

    private void ReportAssociationBatchResult(
        FileAssociationBatchResult result,
        int totalRequested,
        string allDoneLocKey,
        string allDoneFallback)
    {
        RefreshFileAssociationStates();
        if (result.FailedExtensions.Count > 0 && result.AssociatedCount == 0 && result.ProtectedExtensions.Count == 0)
        {
            SetAssociationStatusMessage(LocalizationService.F(
                "Settings.AssocFailedFmt",
                "更新文件关联失败：{0}",
                result.ErrorMessage ?? string.Join(", ", result.FailedExtensions.Select(x => "." + x))));
        }
        else if (result.ProtectedExtensions.Count > 0)
        {
            var preview = string.Join("、", result.ProtectedExtensions.Take(10).Select(x => "." + x));
            if (result.ProtectedExtensions.Count > 10)
                preview += "…";
            SetAssociationStatusMessage(LocalizationService.F(
                "Settings.AssocProtectedFmt",
                "已关联 {0} / {1} 种格式；以下格式已被 Windows 默认应用锁定，请在“打开系统设置”中确认：{2}",
                result.AssociatedCount,
                totalRequested,
                preview));
        }
        else
        {
            SetAssociationStatusMessage(LocalizationService.F(allDoneLocKey, allDoneFallback, result.AssociatedCount));
        }
    }

    private void ClearAssociations_Click(object sender, RoutedEventArgs e)
    {
        var result = FileAssociationService.UnregisterAll();
        RefreshFileAssociationStates();
        if (result.FailedExtensions.Count > 0)
        {
            SetAssociationStatusMessage(LocalizationService.F(
                "Settings.AssocFailedFmt",
                "更新文件关联失败：{0}",
                result.ErrorMessage ?? string.Join(", ", result.FailedExtensions.Select(x => "." + x))));
        }
        else
        {
            SetAssociationStatusMessage(LocalizationService.T(
                "Settings.AssocClearDone",
                "已取消 HelloZip 的默认文件关联。"));
        }
    }

    private void OpenDefaultApps_Click(object sender, RoutedEventArgs e)
    {
        var registered = _session.Backend is WindowsRegistryBackend &&
                         FileAssociationService.EnsureCapabilitiesRegistered(null, out _);
        var uri = registered ? "ms-settings:defaultapps?registeredAppUser=HelloZip" : "ms-settings:defaultapps";
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageDialog.Error(
                    this,
                    LocalizationService.F("Settings.OpenWinSettingsFailed", "无法打开 Windows 设置：{0}", ex.Message),
                    LocalizationService.T("Settings.Title", "设置"));
            }
        }
    }

    private void SmartExtractStrategy_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SmartExtractStrategyWindow(this, _smartSingle, _smartMulti, _smartGroup, (single, multi, group) =>
        {
            _smartSingle = single;
            _smartMulti = multi;
            _smartGroup = group;
            CommitSettings();
        });
        dialog.ShowDialog();
    }

    private void OpenPasswordBook_Click(object sender, RoutedEventArgs e)
    {
        new PasswordBookWindow(this, _session).ShowDialog();
        UpdateAssetSummaries();
    }

    private void OpenLicenses_Click(object sender, RoutedEventArgs e)
    {
        var licenseDir = Path.Combine(AppContext.BaseDirectory, "licenses");
        var noticesFile = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.md");
        var target = Directory.Exists(licenseDir) ? licenseDir : File.Exists(noticesFile) ? noticesFile : null;
        if (target is null)
        {
            MessageDialog.Error(
                this,
                LocalizationService.T("Settings.LicensesMissing", "未找到许可文件目录。"),
                LocalizationService.T("Settings.LicenseTitle", "开源许可与声明"));
            return;
        }
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageDialog.Error(
                this,
                ex.Message,
                LocalizationService.T("Settings.LicenseTitle", "开源许可与声明"));
        }
    }

    private async void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_diagnosticsBusy || _closed)
                return;
            var title = LocalizationService.T("Settings.DiagnosticsTitle", "诊断信息");
            _diagnosticsBusy = true;
            CopyDiagnosticsButton.IsEnabled = false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_diagnosticsCts.Token);
            string report;
            try
            {
                report = await DiagnosticsService.BuildReportAsync(_session, linked.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                if (!_closed && !Dispatcher.HasShutdownStarted)
                {
                    MessageDialog.Error(
                        this,
                        LocalizationService.T("Settings.DiagnosticsCopyFailed", "无法访问剪贴板，诊断信息复制失败。"),
                        title);
                }
                return;
            }
            finally
            {
                _diagnosticsBusy = false;
                if (!_closed && !Dispatcher.HasShutdownStarted)
                    CopyDiagnosticsButton.IsEnabled = true;
            }
            if (_closed || Dispatcher.HasShutdownStarted)
                return;
            if (!DiagnosticsService.TryCopy(report))
            {
                MessageDialog.Error(
                    this,
                    LocalizationService.T("Settings.DiagnosticsCopyFailed", "无法访问剪贴板，诊断信息复制失败。"),
                    title);
                return;
            }
            CopyDiagnosticsButton.Content = LocalizationService.T("Common.CopyDiagnosticsDone", "已复制");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (!_closed && !Dispatcher.HasShutdownStarted)
                    CopyDiagnosticsButton.Content = LocalizationService.T("Common.CopyDiagnostics", "复制诊断信息");
            };
            timer.Start();
        }
        catch
        {
            // async void event handler: never let an exception escape to the dispatcher.
        }
    }

    internal const string ProjectGitHubUrl = "https://github.com/CMOS4000/HelloZip";
    internal const string AuthorTaijiUrl = "https://www.zhihu.com/people/Drivind";
    internal const string AuthorCmosUrl = "https://github.com/CMOS4000";

    private void AboutGitHubButton_Click(object sender, RoutedEventArgs e)
        => OpenExternalUrl(ProjectGitHubUrl);

    private void AuthorTaijiButton_Click(object sender, RoutedEventArgs e)
        => OpenExternalUrl(AuthorTaijiUrl);

    private void AuthorCmosButton_Click(object sender, RoutedEventArgs e)
        => OpenExternalUrl(AuthorCmosUrl);

    private void OpenExternalUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageDialog.Error(
                this,
                ex.Message,
                LocalizationService.T("Settings.NavAbout", "关于"));
        }
    }

    private void WorkFolderRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
            return;
        UpdateWorkFolderUi();
        CommitSettings();
    }

    private void UpdateWorkFolderUi()
    {
        var enabled = WorkCustomRadio.IsChecked == true;
        WorkPathBox.IsEnabled = enabled;
        WorkBrowseButton.IsEnabled = enabled;
        // The removable-drive restriction only applies when the work folder is not the system temp folder;
        // keep the stored value while the control is disabled so switching modes never loses it.
        WorkRemovableCheck.IsEnabled = WorkCurrentRadio.IsChecked == true || WorkCustomRadio.IsChecked == true;
    }

    private void BrowseWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog
        {
            Title = LocalizationService.T("Settings.PickWorkFolder", "选择工作文件夹"),
            InitialDirectory = Directory.Exists(WorkPathBox.Text) ? WorkPathBox.Text : Path.GetTempPath(),
        };
        if (picker.ShowDialog(this) == true)
        {
            WorkPathBox.Text = picker.FolderName;
            _debouncedCommitTimer.Stop();
            CommitSettings();
        }
    }

    private void BrowseTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;
        var target = tag switch
        {
            "viewer" => ViewerPathBox,
            "editor" => EditorPathBox,
            _ => DiffPathBox,
        };
        var picker = new OpenFileDialog
        {
            Title = LocalizationService.T("Settings.PickExternalTool", "选择外部程序"),
            Filter = LocalizationService.T("Settings.ExeFilter", "可执行文件 (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|所有文件 (*.*)|*.*"),
        };
        if (picker.ShowDialog(this) == true)
        {
            target.Text = picker.FileName;
            _debouncedCommitTimer.Stop();
            CommitSettings();
        }
    }

    private void PopulateFontWeights(string? familyName, FontWeight preferred)
    {
        var weights = FontHelper.EnumerateWeights(familyName);
        FontWeightCombo.ItemsSource = weights;
        var target = preferred.ToOpenTypeWeight();
        var best = weights
            .OrderBy(w => Math.Abs(w.Weight.ToOpenTypeWeight() - target))
            .FirstOrDefault() ?? weights[0];
        FontWeightCombo.SelectedItem = best;
    }

    private void FontFamilyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
            return;
        var currentWeight = (FontWeightCombo.SelectedItem as FontWeightChoice)?.Weight ?? FontWeights.Normal;
        _initializing = true;
        try
        {
            PopulateFontWeights(FontFamilyCombo.SelectedItem as string, currentWeight);
        }
        finally
        {
            _initializing = false;
        }
        UpdatePreview();
        CommitSettings();
    }

    private void FontWeightCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
            return;
        UpdatePreview();
        CommitSettings();
    }

    private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing)
            return;
        UpdatePreview();
        ScheduleDebouncedCommit();
    }

    private uint GetSelectedFontSizeTenths()
        => (uint)Math.Clamp(
            Math.Round(FontSizeSlider.Value * 10.0),
            HelloZipDefaults.MinimumFontSizeTenths,
            HelloZipDefaults.MaximumFontSizeTenths);

    private string GetSelectedFontFamilySpec()
    {
        var family = FontFamilyCombo.SelectedItem as string ?? HelloZipDefaults.DefaultFontFamily;
        var weight = (FontWeightCombo.SelectedItem as FontWeightChoice)?.Weight ?? FontWeights.Normal;
        return FontHelper.FormatFamilyWithWeight(family, weight);
    }

    private void UpdatePreview()
    {
        if (PreviewText is null || FontFamilyCombo is null)
            return;
        var tenths = GetSelectedFontSizeTenths();
        var dip = tenths * 96.0 / 720.0;
        var resolved = FontHelper.Resolve(GetSelectedFontFamilySpec(), dip);
        PreviewText.FontFamily = resolved.Family;
        PreviewText.FontWeight = resolved.Weight;
        PreviewText.FontSize = dip;
        FontSizeValueText.Text = $"{tenths / 10.0:0.0} pt";
        PreviewDetailText.Text = $"{resolved.DisplayName}  ·  {tenths / 10.0:0.0} pt";
    }

    private void ResetFont_Click(object sender, RoutedEventArgs e)
    {
        _debouncedCommitTimer.Stop();
        _initializing = true;
        try
        {
            var fonts = FontFamilyCombo.ItemsSource as IEnumerable<string>;
            var defFamily = fonts?.FirstOrDefault(f => string.Equals(f, HelloZipDefaults.DefaultFontFamily, StringComparison.OrdinalIgnoreCase))
                            ?? fonts?.FirstOrDefault();
            FontFamilyCombo.SelectedItem = defFamily;
            PopulateFontWeights(defFamily, FontWeights.Normal);
            FontSizeSlider.Value = HelloZipDefaults.DefaultFontSizeTenths / 10.0;
        }
        finally
        {
            _initializing = false;
        }
        UpdatePreview();
        CommitSettings();
    }

    private void ContextBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not CheckBox { Tag: ContextMenuCommands flag } box)
            return;
        var bits = (uint)flag;
        if (box.IsChecked == true)
            _contextMenuMask |= bits;
        else
            _contextMenuMask &= ~bits;
        CommitSettings();
    }

    private void ResetMenu_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        try
        {
            _contextMenuMask = HelloZipDefaults.DefaultContextMenuMask;
            foreach (var box in _menuBoxes)
            {
                var bits = (uint)(ContextMenuCommands)box.Tag;
                box.IsChecked = (_contextMenuMask & bits) != 0;
            }
        }
        finally
        {
            _initializing = false;
        }
        CommitSettings();
    }

    private void ResetAllSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!MessageDialog.Confirm(
                this,
                LocalizationService.T(
                    "Settings.ResetAllConfirm",
                    "确定要将所有设置恢复为出厂默认值吗？\n\n此操作会重置语言、字体、外观、菜单、压缩与解压、工作文件夹与外部工具等设置；已保存的密码本会保留。"),
                LocalizationService.T("Settings.ResetAllTitle", "恢复默认设置"),
                LocalizationService.T("Common.ResetDefault", "恢复默认")))
        {
            return;
        }
        _debouncedCommitTimer.Stop();
        if (!_session.ResetSettingsToDefaults())
        {
            MessageDialog.Error(
                this,
                LocalizationService.T("Settings.ResetAllFailed", "恢复默认设置失败：配置存储不可写。"),
                LocalizationService.T("Settings.ResetAllTitle", "恢复默认设置"));
            return;
        }
        LoadSettingsIntoUi(_session.Settings);
        ApplyLocalizedDynamicText(_session.Settings.Language, _session.Settings.PropagateZoneId);
    }

    private HelloZipSettings BuildSettingsSnapshot()
    {
        var updated = _session.Settings.Clone();
        uint explorerMask = 0;
        if (ExpOpenCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.Open;
        if (ExpTestCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.Test;
        if (ExpSmartExtractCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.SmartExtract;
        if (ExpSmartExtractFolderCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.SmartExtractToFolder;
        if (ExpExtractHereCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.ExtractHere;
        if (ExpExtractToFolderCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.ExtractToFolder;
        if (ExpCompressCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.Compress;
        if (ExpQuickCompressZipCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.QuickCompressZip;
        if (ExpQuickCompress7zCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.QuickCompress7z;
        if (ExpHashCheck.IsChecked == true) explorerMask |= (uint)ExplorerMenuCommands.Hash;

        updated.ExplorerMenuMask = explorerMask;
        updated.CompressSingleArchive = CompressSingleCheck.IsChecked == true;
        updated.CascadedExplorerMenu = CascadedExplorerMenuCheck.IsChecked == true;
        updated.HideExplorerMenuIcons = HideExplorerMenuIconsCheck.IsChecked == true;
        updated.SmartExtractSingleMode = _smartSingle;
        updated.SmartExtractMultiMode = _smartMulti;
        updated.SmartExtractGroupIntoFolder = _smartGroup;
        updated.ContextMenuMask = _contextMenuMask;

        updated.FileSizeUnit = uint.TryParse((SizeUnitCombo.SelectedItem as Choice)?.Value, out var unit) ? unit : HelloZipDefaults.DefaultFileSizeUnit;
        updated.ThemeMode = uint.TryParse((ThemeModeCombo.SelectedItem as MutableChoice)?.Value, out var tm) ? tm : 0u;
        updated.Language = (LanguageCombo.SelectedItem as MutableChoice)?.Value ?? string.Empty;
        updated.FontFamily = GetSelectedFontFamilySpec();
        updated.FontSizeTenths = GetSelectedFontSizeTenths();

        updated.SuppressCompressCompletePrompt = SuppressCompressPromptCheck.IsChecked == true;
        updated.SuppressExtractCompletePrompt = SuppressExtractPromptCheck.IsChecked == true;
        updated.OpenFolderAfterExtract = OpenFolderAfterExtractCheck.IsChecked == true;
        updated.TestArchiveAfterCompress = TestAfterCompressCheck.IsChecked == true;
        updated.OneStepExtractCompoundTar = OneStepExtractCheck.IsChecked == true;
        updated.OneStepExtractMaxSizeMb = uint.TryParse(OneStepMaxSizeBox.Text.Trim(), out var maxMb)
            ? Math.Clamp(maxMb, 0u, 65536u)
            : _session.Settings.OneStepExtractMaxSizeMb;
        updated.ExcludeThumbsDbOnCompress = ExcludeThumbsDbCheck.IsChecked == true;
        updated.CompressExcludePatterns = ExcludePatternsBox.Text.Trim();
        updated.DefaultCompressFolderMode = CompressFolderCustomRadio.IsChecked == true ? 2u : CompressFolderLastRadio.IsChecked == true ? 1u : 0u;
        updated.DefaultCompressFolderPath = DefaultCompressFolderBox.Text.Trim();
        updated.DefaultCompressLevel = uint.TryParse((DefaultCompressLevelCombo.SelectedItem as MutableChoice)?.Value, out var lvl) ? lvl : 0u;
        updated.AutoEnterSingleRootFolder = AutoEnterSingleRootCheck.IsChecked == true;
        updated.ExitOnEsc = ExitOnEscCheck.IsChecked == true;
        updated.ShowFullPathInTitle = ShowFullPathInTitleCheck.IsChecked == true;
        updated.RememberRecentFiles = RememberRecentFilesCheck.IsChecked == true;
        updated.DeleteSourceToRecycleBin = DeleteSourceToRecycleBinCheck.IsChecked == true;

        updated.WorkFolderMode = WorkCustomRadio.IsChecked == true ? 2u : WorkCurrentRadio.IsChecked == true ? 1u : 0u;
        updated.WorkFolderPath = WorkPathBox.Text.Trim();
        updated.WorkFolderRemovableOnly = WorkRemovableCheck.IsChecked == true;
        updated.ExtractOnOpen = ExtractOnOpenCheck.IsChecked == true;
        updated.PropagateZoneId = uint.TryParse((ZoneIdCombo.SelectedItem as MutableChoice)?.Value, out var z) ? z : 1u;
        updated.ViewerPath = ViewerPathBox.Text.Trim();
        updated.EditorPath = EditorPathBox.Text.Trim();
        updated.DiffPath = DiffPathBox.Text.Trim();
        return updated;
    }

    internal string? SelectedLanguageValue => (LanguageCombo.SelectedItem as MutableChoice)?.Value;

    internal string SelectedFollowSystemLabel => _languageChoices.Length > 0 ? _languageChoices[0].Label : string.Empty;

    internal void SelectLanguageForTest(string code)
    {
        var match = _languageChoices.FirstOrDefault(c => string.Equals(c.Value, code, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            throw new InvalidOperationException($"Language choice '{code}' not found.");
        LanguageCombo.SelectedItem = match;
    }

    private bool CommitSettings()
    {
        if (_initializing)
            return true;
        var updated = BuildSettingsSnapshot();
        if (!_session.PersistSettings(updated))
        {
            _debouncedCommitTimer.Stop();
            LoadSettingsIntoUi(_session.Settings);
            MessageDialog.Error(
                this,
                LocalizationService.T("Settings.SaveFailed", "保存设置失败：配置存储不可写。"),
                LocalizationService.T("Settings.Title", "设置"));
            return false;
        }
        _working = _session.Settings.Clone();
        return true;
    }
}
