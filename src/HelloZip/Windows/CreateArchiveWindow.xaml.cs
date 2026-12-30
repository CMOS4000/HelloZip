using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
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
    private bool _updatingSolidChoices;
    private readonly PasswordRevealFocusTracker _revealFocus;
    private bool _closed;
    private bool _updatingPreviewHeightLimit;
    private bool _isStackedLayout;
    private string _format = "7z";
    private List<PasswordEntry> _passwordEntries = [];
    private AdvancedCompressOptions _advanced = new();

    public CreateArchiveWindow(Window? owner, AppSession session, IReadOnlyList<string> inputPaths)
    {
        InitializeComponent();
        _revealFocus = new PasswordRevealFocusTracker(this, ShowPasswordCheck, PasswordInput, PasswordPlain);
        WindowAppearanceHelper.ApplyModernChrome(this);
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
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
            new Choice(LocalizationService.T("Common.Auto", "自动"), ""), new Choice("1 MB", "1m"), new Choice("4 MB", "4m"),
            new Choice("16 MB", "16m"), new Choice("32 MB", "32m"), new Choice("64 MB", "64m"),
            new Choice("128 MB", "128m"),
        };
        var logicalThreads = Math.Max(1, Environment.ProcessorCount);
        var threadChoices = new List<Choice> { new(LocalizationService.F("Common.AutoThreads", "{0}（自动）", logicalThreads), "") };
        var addedThreads = new HashSet<int>();
        foreach (var count in new[] { 1, 2, 4, 8, 16, 32, 64, 128 })
        {
            if (count <= logicalThreads && addedThreads.Add(count))
                threadChoices.Add(new Choice(count.ToString(), count.ToString()));
        }
        if (addedThreads.Add(logicalThreads))
            threadChoices.Add(new Choice(logicalThreads.ToString(), logicalThreads.ToString()));
        ThreadsCombo.ItemsSource = threadChoices;
        VolumeCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("Create.NoSplit", "不分卷"), ""), new Choice("10 MB", "10m"), new Choice("16 MB", "16m"),
            new Choice("32 MB", "32m"), new Choice("64 MB", "64m"), new Choice("100 MB", "100m"),
            new Choice("256 MB", "256m"), new Choice("512 MB", "512m"), new Choice("1 GB", "1g"),
            new Choice("4 GB", "4g"),
        };

        PopulatePreview(inputPaths);
        TargetFolderBox.Text = ResolveInitialOutputFolder(inputPaths, _session.Settings);
        NameBox.Text = DefaultStem(inputPaths);
        LoadPasswordBook();
        ApplyDeleteAfterModeText();
        ResetOptions();
        _initializing = false;
        ApplyResponsiveLayout();
        UpdateOutputPreview();
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout();
            NameBox.Focus();
            NameBox.SelectAll();
            UpdatePreviewListHeightLimit();
        };
        ContentRendered += (_, _) =>
            Dispatcher.BeginInvoke(new Action(() => _session.WarmUpEngine()), DispatcherPriority.ApplicationIdle);
        Closed += (_, _) =>
        {
            _closed = true;
            _updatingPassword = true;
            PasswordInput.Clear();
            PasswordPlain.Clear();
            _passwordEntries.Clear();
            _updatingPassword = false;
        };
    }

    public CreateArchiveRequest? Request { get; private set; }

    private void PopulatePreview(IReadOnlyList<string> paths)
    {
        var items = new List<PreviewItem>();
        var directoryPaths = new List<string>();
        ulong totalBytes = 0;
        var unit = _session.Settings.FileSizeUnit;
        foreach (var rawPath in paths)
        {
            var trimmed = rawPath.TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            var isDir = Directory.Exists(trimmed);
            ulong size = 0;
            if (isDir)
            {
                directoryPaths.Add(trimmed);
            }
            else
            {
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
        if (directoryPaths.Count > 0)
        {
            var baseBytes = totalBytes;
            var itemCount = items.Count;
            _ = Task.Run(() =>
            {
                ulong dirBytes = 0;
                var entriesScanned = 0;
                const int maxEntries = 200000;
                var truncated = false;
                var stack = new Stack<string>(directoryPaths);
                while (stack.Count > 0 && !_closed)
                {
                    var dir = stack.Pop();
                    try
                    {
                        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                            continue;
                        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                        {
                            if (_closed)
                                return;
                            try
                            {
                                if (++entriesScanned > maxEntries)
                                {
                                    truncated = true;
                                    stack.Clear();
                                    break;
                                }
                                var attrs = File.GetAttributes(entry);
                                if ((attrs & FileAttributes.ReparsePoint) != 0)
                                    continue;
                                if ((attrs & FileAttributes.Directory) != 0)
                                {
                                    stack.Push(entry);
                                }
                                else
                                {
                                    var fi = new FileInfo(entry);
                                    if (fi.Length > 0)
                                        dirBytes += (ulong)fi.Length;
                                }
                            }
                            catch
                            {
                                // Skip inaccessible entries during size preview.
                            }
                        }
                    }
                    catch
                    {
                        // Skip inaccessible directories during size preview.
                    }
                }
                if (_closed)
                    return;
                var finalBytes = baseBytes + dirBytes;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_closed)
                        return;
                    if (finalBytes > 0)
                    {
                        var formatted = FileSizeFormatter.Format(finalBytes, unit) + (truncated ? "+" : string.Empty);
                        PreviewSummaryText.Text = LocalizationService.F("Create.SummaryWithSize", "共 {0} 个项目，总大小：{1}", itemCount, formatted);
                    }
                });
            });
        }
    }

    internal static string DefaultStem(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1)
        {
            var trimmed = paths[0].TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            if (Directory.Exists(trimmed))
                return name;
            // Path.GetFileNameWithoutExtension(".gitignore") returns an empty string because the
            // whole dot-file is treated as its extension. A dot-file's default archive name must
            // stay ".gitignore" (not validate as blank when the user presses Create).
            var stem = Path.GetFileNameWithoutExtension(name);
            return string.IsNullOrEmpty(stem) ? name : stem;
        }
        var parent = Path.GetDirectoryName(paths[0].TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(parent) ? "Archive" : Path.GetFileName(parent);
    }

    private void MainScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.ViewportHeightChange) > 0.5 || Math.Abs(e.ViewportWidthChange) > 0.5)
        {
            ApplyResponsiveLayout();
            UpdatePreviewListHeightLimit();
        }
    }

    private double CurrentFontDip =>
        TryFindResource("AppFontSize") is double value && double.IsFinite(value) && value > 0
            ? value
            : 13.3333333333333;

    /// <summary>
    /// Reflows the two-pane body and the two-column lower options into a single vertical stack
    /// when the UI font is large enough that labels and dropdowns would clip side by side at the
    /// default window width (for example, 32pt). Normal sizes (6–13pt) keep the original 2-pane
    /// layout unchanged. Tab order stays identical because the XAML element order does not change.
    /// </summary>
    private void ApplyResponsiveLayout()
    {
        var fontDip = CurrentFontDip;
        var stacked = fontDip >= 22.0;
        var minListHeight = Math.Max(80.0, Math.Round(fontDip * 3.0));
        var minPreviewRow = Math.Max(140.0, minListHeight + fontDip * 1.7 + 20.0);
        if (PreviewList is not null && Math.Abs(PreviewList.MinHeight - minListHeight) > 0.5)
            PreviewList.MinHeight = minListHeight;
        if (PreviewRow is not null && Math.Abs(PreviewRow.MinHeight - minPreviewRow) > 0.5)
            PreviewRow.MinHeight = minPreviewRow;

        if (stacked == _isStackedLayout)
            return;
        _isStackedLayout = stacked;

        if (stacked)
        {
            MainPrimaryRow.Height = GridLength.Auto;
            MainGapColumn.Width = new GridLength(0);
            MainRightColumn.Width = new GridLength(0);
            Grid.SetRow(RightPaneCard, 1);
            Grid.SetColumn(RightPaneCard, 0);
            RightPaneCard.Margin = new Thickness(0, 14, 0, 0);

            LowerGapColumn.Width = new GridLength(0);
            LowerRightColumn.Width = new GridLength(0);
            Grid.SetRow(LowerRightPanel, 1);
            Grid.SetColumn(LowerRightPanel, 0);
            LowerRightPanel.Margin = new Thickness(0, 10, 0, 0);
        }
        else
        {
            MainPrimaryRow.Height = new GridLength(1, GridUnitType.Star);
            MainGapColumn.Width = new GridLength(16);
            MainRightColumn.Width = new GridLength(300);
            Grid.SetRow(RightPaneCard, 0);
            Grid.SetColumn(RightPaneCard, 2);
            RightPaneCard.Margin = new Thickness(0);

            LowerGapColumn.Width = new GridLength(18);
            LowerRightColumn.Width = new GridLength(1.18, GridUnitType.Star);
            Grid.SetRow(LowerRightPanel, 0);
            Grid.SetColumn(LowerRightPanel, 2);
            LowerRightPanel.Margin = new Thickness(0);
        }
    }

    /// <summary>
    /// The main pane is inside a ScrollViewer, which measures its child with infinite height;
    /// without a cap the preview ListView would grow to the full item extent and push the options
    /// off the page instead of scrolling itself. Limit it to whatever vertical space is left at
    /// the current viewport height (minimum 80 DIP, scaled for large UI fonts so rows stay
    /// readable); when even the minimum plus the fixed rows exceeds the viewport, the inner Grid's
    /// MinHeight binding to ViewportHeight lets the outer ScrollViewer show the remaining options
    /// and Advanced/OK/Cancel stay fixed in the footer.
    /// </summary>
    private void UpdatePreviewListHeightLimit()
    {
        if (_updatingPreviewHeightLimit)
            return;
        var viewport = MainScrollViewer.ViewportHeight;
        if (viewport <= 0 || LeftPaneGrid.RowDefinitions.Count < 3 || PreviewCard is null || PreviewHeader is null)
            return;
        var fixedRows = LeftPaneGrid.RowDefinitions[1].ActualHeight + LeftPaneGrid.RowDefinitions[2].ActualHeight;
        var chrome = PreviewHeader.ActualHeight
                     + PreviewList.Margin.Top + PreviewList.Margin.Bottom
                     + PreviewCard.BorderThickness.Top + PreviewCard.BorderThickness.Bottom;
        var minListHeight = Math.Max(80.0, Math.Round(CurrentFontDip * 3.0));
        var limit = Math.Max(minListHeight, viewport - fixedRows - chrome);
        if (Math.Abs(PreviewList.MaxHeight - limit) < 0.5)
            return;
        _updatingPreviewHeightLimit = true;
        try
        {
            PreviewList.MaxHeight = limit;
        }
        finally
        {
            _updatingPreviewHeightLimit = false;
        }
    }

    private void LoadPasswordBook()
    {
        _passwordEntries = _session.PasswordBook.Load().ToList();
        PasswordDropdownButton.IsEnabled = _passwordEntries.Count > 0;
    }

    /// <summary>
    /// Reflects the configured deletion mode in the checkbox label and tooltip: when the
    /// Recycle Bin setting is off, "delete sources" means permanent, irreversible deletion (HZ-03).
    /// </summary>
    private void ApplyDeleteAfterModeText()
    {
        var toRecycleBin = _session.Settings.DeleteSourceToRecycleBin;
        DeleteAfterCheck.SetResourceReference(ContentProperty, toRecycleBin ? "Loc.Create.DeleteAfter" : "Loc.Create.DeleteAfterPermanent");
        DeleteAfterCheck.SetResourceReference(
            FrameworkElement.ToolTipProperty,
            toRecycleBin ? "Loc.Create.DeleteAfterTooltipRecycle" : "Loc.Create.DeleteAfterTooltipPermanent");
    }

    private void ResetOptions()
    {
        SelectChoice(DictCombo, "");
        SelectChoice(VolumeCombo, "");
        SelectChoice(ThreadsCombo, "");
        _advanced.CreateSfx = false;
        ShowPasswordCheck.IsChecked = false;
        EncryptHeadersCheck.IsChecked = false;
        UpdateMethodChoices();
        UpdateSolidChoices(resetToDefault: true);
        UpdateLevelChoices(ResolvePreferredLevel(_format, CurrentMethod, _session.Settings.DefaultCompressLevel));
        UpdateOptionsUi();
    }

    private void UpdateSolidChoices(bool resetToDefault)
    {
        if (SolidCombo is null || SolidBlockSizeCombo is null)
            return;
        var method = CurrentMethod;
        var supportsSolid = ArchiveOptionBuilder.SupportsSolid(_format, method);
        var defaultSolid = ArchiveOptionBuilder.GetDefaultSolid(_format, method);
        var defaultBlock = ArchiveOptionBuilder.GetDefaultSolidBlockSize(_format, method);
        var prevSolid = (SolidCombo.SelectedItem as Choice)?.Value;
        var prevBlock = (SolidBlockSizeCombo.SelectedItem as Choice)?.Value;

        string FormatDefault(string label)
            => LocalizationService.F("Create.DefaultSuffixFmt", "{0}（默认）", label);

        var solidOnText = LocalizationService.T("Create.SolidOn", "固实");
        var solidOffText = LocalizationService.T("Create.SolidOff", "非固实");
        var unlimitedText = LocalizationService.T("Create.SolidUnlimited", "不限");

        _updatingSolidChoices = true;
        try
        {
            SolidCombo.ItemsSource = new[]
            {
                new Choice(defaultSolid ? FormatDefault(solidOnText) : solidOnText, "1"),
                new Choice(!defaultSolid ? FormatDefault(solidOffText) : solidOffText, "0"),
            };
            var targetSolid = (!resetToDefault && supportsSolid && prevSolid is "0" or "1")
                ? prevSolid
                : (defaultSolid ? "1" : "0");
            SelectChoice(SolidCombo, targetSolid);

            if (supportsSolid)
            {
                SolidBlockSizeCombo.ItemsSource = ArchiveOptionBuilder.SolidBlockSizeOptions
                    .Select(opt =>
                    {
                        var baseLabel = opt.DisplayLabel ?? unlimitedText;
                        var label = string.Equals(opt.Value, defaultBlock, StringComparison.OrdinalIgnoreCase)
                            ? FormatDefault(baseLabel)
                            : baseLabel;
                        return new Choice(label, opt.Value);
                    })
                    .ToArray();
                var targetBlock = (!resetToDefault && !string.IsNullOrEmpty(prevBlock))
                    ? prevBlock
                    : defaultBlock;
                SelectChoice(SolidBlockSizeCombo, targetBlock);
            }
            else
            {
                SolidBlockSizeCombo.ItemsSource = new[] { new Choice("—", "") };
                SolidBlockSizeCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            _updatingSolidChoices = false;
        }
    }

    internal static string ResolveInitialOutputFolder(
        IReadOnlyList<string> inputPaths,
        HelloZip.Core.Settings.HelloZipSettings settings)
    {
        var fallback = inputPaths.Count > 0
            ? Path.GetDirectoryName(inputPaths[0].TrimEnd('\\', '/')) ?? Environment.CurrentDirectory
            : Environment.CurrentDirectory;
        var candidate = settings.DefaultCompressFolderMode switch
        {
            1 => settings.LastCompressFolder,
            2 => settings.DefaultCompressFolderPath,
            _ => string.Empty,
        };
        return !string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate)
            ? candidate
            : fallback;
    }

    internal static string ResolvePreferredLevel(string? format, string? method, uint defaultTier)
    {
        var tiers = ArchiveOptionBuilder.GetLevelTiers(format, method);
        ArchiveOptionBuilder.LevelTierKind[] preference = defaultTier switch
        {
            1 => [ArchiveOptionBuilder.LevelTierKind.Store, ArchiveOptionBuilder.LevelTierKind.UltraFast, ArchiveOptionBuilder.LevelTierKind.Fast],
            2 => [ArchiveOptionBuilder.LevelTierKind.UltraFast, ArchiveOptionBuilder.LevelTierKind.Fast],
            3 => [ArchiveOptionBuilder.LevelTierKind.Fast],
            4 => [ArchiveOptionBuilder.LevelTierKind.Standard],
            5 => [ArchiveOptionBuilder.LevelTierKind.High],
            6 => [ArchiveOptionBuilder.LevelTierKind.Maximum],
            _ => [],
        };
        foreach (var kind in preference)
        {
            var match = tiers.FirstOrDefault(t => t.Kind == kind);
            if (match is not null)
                return match.Level.ToString();
        }
        return ArchiveOptionBuilder.GetDefaultLevel(format, method);
    }

    private string CurrentMethod => (MethodCombo?.SelectedItem as Choice)?.Value ?? ArchiveOptionBuilder.GetDefaultMethod(_format);

    /// <summary>
    /// True when the result of this dialog must be a TAR layer inside the stream format: folders
    /// or multiple inputs always need one, and a single regular file needs one when the user
    /// explicitly named the output "*.tar" or "*.tar.&lt;ext&gt;" (HZ-15). "Compress each item"
    /// decides per item (see <see cref="OutputPathSafety.GetIndividualOutputTarget"/>).
    /// </summary>
    private bool RequiresTarWrap
    {
        get
        {
            if (!ArchiveOptionBuilder.IsStreamFormat(_format) || CompressEachCheck?.IsChecked == true)
                return false;
            if (_inputPaths.Count > 1 || (_inputPaths.Count == 1 && Directory.Exists(_inputPaths[0].TrimEnd('\\', '/'))))
                return true;
            return OutputPathSafety.ResolveStreamOutputName(NameBox?.Text, _format, tarRequired: false).WrapWithTar;
        }
    }

    private bool IsSingleRegularFile =>
        _inputPaths.Count == 1 && !Directory.Exists(_inputPaths[0].TrimEnd('\\', '/'));

    private static string LevelTierLabel(ArchiveOptionBuilder.LevelTierKind kind) => kind switch
    {
        ArchiveOptionBuilder.LevelTierKind.Store => LocalizationService.T("Create.LevelStore", "打包文件"),
        ArchiveOptionBuilder.LevelTierKind.UltraFast => LocalizationService.T("Create.LevelUltraFast", "极速压缩"),
        ArchiveOptionBuilder.LevelTierKind.Fast => LocalizationService.T("Create.LevelFast", "快速压缩"),
        ArchiveOptionBuilder.LevelTierKind.Standard => LocalizationService.T("Create.LevelStandard", "标准压缩"),
        ArchiveOptionBuilder.LevelTierKind.High => LocalizationService.T("Create.LevelHigh", "较高压缩"),
        ArchiveOptionBuilder.LevelTierKind.Maximum => LocalizationService.T("Create.LevelMax", "极限压缩"),
        _ => LocalizationService.T("Create.LevelStandard", "标准压缩"),
    };

    private static Choice[] BuildLevelChoices(string format, string method) =>
        ArchiveOptionBuilder.GetLevelTiers(format, method)
            .Select(tier => new Choice(LevelTierLabel(tier.Kind), tier.Level.ToString()))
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
            var matched = !string.IsNullOrWhiteSpace(previous) &&
                          choices.Any(c => string.Equals(c.Value, previous, StringComparison.OrdinalIgnoreCase))
                ? previous
                : ArchiveOptionBuilder.GetDefaultLevel(_format, method);
            SelectChoice(LevelCombo, matched);
        }
        finally
        {
            _initializing = wasInit;
        }
    }

    private void UpdateMethodChoices(string? preferredMethod = null)
    {
        var supported = ArchiveOptionBuilder.GetSupportedMethods(_format);
        var defaultMethod = ArchiveOptionBuilder.GetDefaultMethod(_format);
        var target = string.IsNullOrWhiteSpace(preferredMethod) ? defaultMethod : preferredMethod;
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
            var selected = choices.FirstOrDefault(item => string.Equals(item.Value, target, StringComparison.OrdinalIgnoreCase))
                           ?? choices.FirstOrDefault(item => string.Equals(item.Value, defaultMethod, StringComparison.OrdinalIgnoreCase))
                           ?? choices[0];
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
        if (_format != "7z")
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
            EncryptHeadersCheck.IsChecked = false;
        }
        else if (_format != "7z")
        {
            EncryptHeadersCheck.IsChecked = false;
        }
        UpdateMethodChoices();
        UpdateSolidChoices(resetToDefault: true);
        UpdateLevelChoices();
        UpdateSfxSuffix();
        UpdateOptionsUi();
        UpdateOutputPreview();
    }

    /// <summary>
    /// Suffix shown next to the name box and appended to the typed name. A name that already
    /// ends in ".tar" only gets the stream extension so it never becomes "name.tar.tar.zst".
    /// </summary>
    private string EffectiveSuffix
    {
        get
        {
            if (_format == "7z" && _advanced.CreateSfx)
                return ".exe";
            if (!ArchiveOptionBuilder.IsStreamFormat(_format))
                return ArchiveOptionBuilder.GetExtension(_format, wrapWithTar: false);
            if (RequiresTarWrap)
            {
                var name = (NameBox?.Text ?? string.Empty).Trim();
                return name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)
                    ? ArchiveOptionBuilder.GetExtension(_format, wrapWithTar: false)
                    : ArchiveOptionBuilder.GetExtension(_format, wrapWithTar: true);
            }
            return ArchiveOptionBuilder.GetExtension(_format, wrapWithTar: false);
        }
    }

    private void UpdateSfxSuffix()
    {
        if (SuffixText is not null)
            SuffixText.Text = EffectiveSuffix;
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing)
            return;
        // Typing ".tar" (or removing it) changes whether a single file gets a TAR layer and
        // which suffix is appended, so refresh the suffix badge and preview together (HZ-15).
        UpdateSfxSuffix();
        UpdateOptionsUi();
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
        var supportsSolid = ArchiveOptionBuilder.SupportsSolid(_format, method);
        SolidCombo.IsEnabled = supportsSolid;
        if (SolidBlockSizeCombo is not null)
            SolidBlockSizeCombo.IsEnabled = supportsSolid && (SolidCombo.SelectedItem as Choice)?.Value != "0";
        if (MethodLabel is not null)
        {
            MethodLabel.Text = isTarOrWim
                ? LocalizationService.T("Create.TarMethodLabel", "打包方式：")
                : LocalizationService.T("Create.MethodLabel", "压缩算法：");
        }
        var supportsPwd = ArchiveOptionBuilder.SupportsPassword(_format);
        var hasPassword = supportsPwd && !string.IsNullOrEmpty(CurrentPassword);
        if (PasswordComboBorder is not null) PasswordComboBorder.IsEnabled = supportsPwd;
        if (PasswordInput is not null) PasswordInput.IsEnabled = supportsPwd;
        if (PasswordPlain is not null) PasswordPlain.IsEnabled = supportsPwd;
        if (ShowPasswordCheck is not null) ShowPasswordCheck.IsEnabled = supportsPwd;
        if (PasswordDropdownButton is not null) PasswordDropdownButton.IsEnabled = supportsPwd && _passwordEntries.Count > 0;
        if (!is7z)
            _advanced.CreateSfx = false;
        // Only 7z supports header encryption, and it requires a non-empty password.
        // Uncheck automatically when disabling so clearing the password never leaves a checked disabled box.
        var canEncryptHeaders = is7z && hasPassword;
        EncryptHeadersCheck.IsEnabled = canEncryptHeaders;
        if (!canEncryptHeaders)
            EncryptHeadersCheck.IsChecked = false;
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
        if (_initializing || _updatingSolidChoices || MemCompressText is null)
            return;
        if (ReferenceEquals(sender, MethodCombo))
        {
            UpdateSolidChoices(resetToDefault: true);
            UpdateLevelChoices();
            UpdateOptionsUi();
            return;
        }
        if (ReferenceEquals(sender, SolidCombo))
        {
            UpdateOptionsUi();
            UpdateOutputPreview();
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
            Title = LocalizationService.T("Create.PickFolderTooltip", "选择保存文件夹"),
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
        menu.PlacementTarget = PasswordComboBorder;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = -14;
        menu.VerticalOffset = -7;
        if (PasswordComboBorder.ActualWidth > 0)
        {
            var outerWidth = PasswordComboBorder.ActualWidth + 28;
            menu.MinWidth = outerWidth;
            menu.MaxWidth = Math.Max(outerWidth, 420);
        }
        menu.IsOpen = true;
    }

    private string CurrentPassword => ShowPasswordCheck?.IsChecked == true ? PasswordPlain.Text : PasswordInput.Password;

    private void SetPassword(string value)
    {
        _updatingPassword = true;
        PasswordInput.Password = value;
        PasswordPlain.Text = ShowPasswordCheck?.IsChecked == true ? value : string.Empty;
        _updatingPassword = false;
        UpdateOptionsUi();
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingPassword)
            return;
        // Never mirror the hidden PasswordPlain text box unless explicitly showing the password.
        if (ShowPasswordCheck?.IsChecked == true)
        {
            _updatingPassword = true;
            PasswordPlain.Text = PasswordInput.Password;
            _updatingPassword = false;
        }
        if (!_initializing)
            UpdateOptionsUi();
    }

    private void PasswordPlain_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingPassword)
            return;
        if (ShowPasswordCheck?.IsChecked == true)
        {
            _updatingPassword = true;
            PasswordInput.Password = PasswordPlain.Text;
            _updatingPassword = false;
        }
        if (!_initializing)
            UpdateOptionsUi();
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
            PasswordInput.Visibility = Visibility.Collapsed;
            PasswordPlain.Visibility = Visibility.Visible;
        }
        else
        {
            PasswordInput.Password = PasswordPlain.Text;
            PasswordPlain.Text = string.Empty;
            PasswordPlain.Visibility = Visibility.Collapsed;
            PasswordInput.Visibility = Visibility.Visible;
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
        if (!_initializing)
            UpdateOptionsUi();
    }

    private string BuildOptions()
    {
        var level = (LevelCombo.SelectedItem as Choice)?.Value ?? "5";
        var method = (MethodCombo.SelectedItem as Choice)?.Value ?? "LZMA2";
        var dict = (DictCombo.SelectedItem as Choice)?.Value ?? "";
        var threads = (ThreadsCombo.SelectedItem as Choice)?.Value ?? "";
        var supportsSolid = ArchiveOptionBuilder.SupportsSolid(_format, method);
        var solidOn = supportsSolid && (SolidCombo.SelectedItem as Choice)?.Value != "0";
        var solidBlockSize = solidOn ? (SolidBlockSizeCombo?.SelectedItem as Choice)?.Value : null;
        var volume = (VolumeCombo?.SelectedItem as Choice)?.Value ?? string.Empty;
        return ArchiveOptionBuilder.Build(
            _format, level, method, dict, threads, solidOn, _advanced.WordSize,
            _advanced.EncryptionMethod, volume, _advanced.CustomParameters,
            _advanced.StoreMTime, _advanced.StoreCTime, _advanced.StoreATime,
            string.IsNullOrWhiteSpace(solidBlockSize) ? null : solidBlockSize);
    }

    private bool CanAppendNow()
    {
        var each = CompressEachCheck?.IsChecked == true;
        return !each &&
               ArchiveOptionBuilder.SupportsAppend(_format) &&
               !(_format == "7z" && _advanced.CreateSfx) &&
               string.IsNullOrEmpty((VolumeCombo?.SelectedItem as Choice)?.Value) &&
               File.Exists(BuildOutputPath());
    }

    private void AdvancedOptions_Click(object sender, RoutedEventArgs e)
    {
        var canAppend = CanAppendNow();
        _advanced.AppendExisting = _advanced.AppendExisting && canAppend;
        var dialog = new AdvancedOptionsWindow(this, _format, canAppend, _advanced, CurrentMethod);
        if (dialog.ShowDialog() == true)
        {
            _advanced = dialog.Result;
            var append = _advanced.AppendExisting && CanAppendNow();
            _advanced.AppendExisting = append;
            if (append)
            {
                _advanced.DeleteAfterToRecycleBin = false;
                if (DeleteAfterCheck is not null)
                    DeleteAfterCheck.IsChecked = false;
            }
            UpdateSfxSuffix();
            UpdateOptionsUi();
            UpdateOutputPreview();
        }
    }

    private string BuildOutputPath()
    {
        var folder = TargetFolderBox.Text.Trim();
        var name = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(name))
            return string.Empty;
        if (ArchiveOptionBuilder.IsStreamFormat(_format))
        {
            // Stream naming (including an explicit ".tar" name that must become a real TAR layer)
            // lives in OutputPathSafety so the preview, the per-item loop and the actual creation
            // agree and never append a duplicate suffix (HZ-15).
            // RequiresTarWrap is also true for a single archive of a directory / multiple inputs:
            // pass it as tarRequired so the output name gets the ".tar.<ext>" suffix the suffix
            // badge and preview promise (R2-01). For a single regular file its third branch does
            // the name-based check with tarRequired:false, so there is no recursion.
            var (fileName, _) = OutputPathSafety.ResolveStreamOutputName(name, _format, tarRequired: RequiresTarWrap);
            return Path.Combine(folder, fileName);
        }
        var suffix = EffectiveSuffix;
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            name += suffix;
        return Path.Combine(folder, name);
    }

    private void UpdateOutputPreview()
    {
        if (OutputPreviewText is null)
            return;
        UpdateAppendAvailability();
        var folder = TargetFolderBox.Text.Trim();
        var each = CompressEachCheck?.IsChecked == true;
        var flags = new List<string>();
        if (_advanced.AppendExisting)
            flags.Add(LocalizationService.T("Create.PreviewTagAppend", "追加"));
        var flagSuffix = flags.Count > 0 ? $" · {string.Join(" · ", flags)}" : string.Empty;
        if (each)
        {
            var ext = EffectiveSuffix;
            if (ArchiveOptionBuilder.IsStreamFormat(_format))
            {
                // Per-item stream outputs mix ".tar.<ext>" (folders and "*.tar" file names with a
                // bare stream for ordinary files: show what the items will actually produce.
                var tarExt = ArchiveOptionBuilder.GetExtension(_format, wrapWithTar: true);
                var streamExt = ArchiveOptionBuilder.GetExtension(_format, wrapWithTar: false);
                var anyTar = false;
                var anyPlain = false;
                foreach (var input in _inputPaths)
                {
                    if (OutputPathSafety.GetIndividualOutputTarget(input, folder, _format).WrapWithTar)
                        anyTar = true;
                    else
                        anyPlain = true;
                }
                ext = anyTar && anyPlain ? tarExt + " / " + streamExt : anyTar ? tarExt : streamExt;
            }
            OutputPreviewText.Text = string.IsNullOrEmpty(folder)
                ? string.Empty
                : LocalizationService.F("Create.PreviewEachFmt", "将分别为 {0} 个项目生成独立 {1} 压缩包 → {2}", _inputPaths.Count, ext, folder) + flagSuffix;
            OutputPreviewText.ToolTip = folder;
            return;
        }
        var path = BuildOutputPath();
        var volume = (VolumeCombo?.SelectedItem as Choice)?.Value ?? string.Empty;
        OutputPreviewText.Text = string.IsNullOrEmpty(path)
            ? string.Empty
            : (_format == "7z" && _advanced.CreateSfx
                ? LocalizationService.F("Create.PreviewSfxFmt", "SFX 自解压输出：{0}", path)
                : string.IsNullOrEmpty(volume)
                    ? LocalizationService.F("Create.PreviewOutputFmt", "输出：{0}", path)
                    : LocalizationService.F("Create.PreviewVolumeFmt", "分卷输出：{0}.001 …", path)) + flagSuffix;
        OutputPreviewText.ToolTip = path;
    }

    private void UpdateAppendAvailability()
    {
        if (!CanAppendNow())
            _advanced.AppendExisting = false;
        if (DeleteAfterCheck is not null)
        {
            var append = _advanced.AppendExisting;
            if (append)
            {
                DeleteAfterCheck.IsChecked = false;
                _advanced.DeleteAfterToRecycleBin = false;
            }
            DeleteAfterCheck.IsEnabled = !append;
        }
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        UpdateOutputPreview();
        var folder = TargetFolderBox.Text.Trim();
        var name = NameBox.Text.Trim();
        var each = CompressEachCheck.IsChecked == true;
        var title = LocalizationService.T("Create.Title", "新建压缩包");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            MessageDialog.Error(this, LocalizationService.T("Create.ErrFolderMissing", "请选择存在的输出文件夹。"), title);
            return;
        }
        if (!each && !PathNameRules.IsValidSubfolderName(name))
        {
            MessageDialog.Error(this, LocalizationService.T("Create.ErrInvalidName", "请输入有效的压缩包名称（不能包含非法字符、结尾的点或空格、保留设备名，且长度不能超过 255 个字符）。"), title);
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
        // Volume creation writes "<output>.001/.002/…" and never the base path, so an existing
        // first volume must be detected here (not later in the main window) to keep the dialog open.
        if (!each && !string.IsNullOrEmpty(volume) &&
            (File.Exists(output) || Directory.Exists(output) || File.Exists(output + ".001")))
        {
            MessageDialog.Error(this, LocalizationService.T("Create.ErrVolumeExists", "分卷创建要求目标压缩包路径尚不存在。"), title);
            return;
        }
        var append = _advanced.AppendExisting && CanAppendNow();
        var deleteAfter = DeleteAfterCheck.IsChecked == true && !append;
        try
        {
            IReadOnlyList<string> outputs = each
                ? _inputPaths
                    .Select(path => OutputPathSafety.GetIndividualOutputTarget(path, folder, _format, createSfx).OutputPath)
                    .ToList()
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
        if (deleteAfter && !_session.Settings.DeleteSourceToRecycleBin)
        {
            // Permanent deletion is irreversible and does not go through the Recycle Bin: require
            // an explicit confirmation with a matching button label (HZ-03).
            if (!MessageDialog.Confirm(
                    this,
                    LocalizationService.F(
                        "Create.ConfirmPermanentDelete",
                        "确定在压缩完成后永久删除这 {0} 个源项目吗？\n\n永久删除不会将文件放入回收站，删除后无法恢复。",
                        _inputPaths.Count),
                    title,
                    LocalizationService.T("Cmd.DeletePermanentButton", "永久删除")))
            {
                return;
            }
        }
        _advanced.DeleteAfterToRecycleBin = deleteAfter;
        string builtOptions;
        try
        {
            builtOptions = BuildOptions();
        }
        catch (ArgumentException)
        {
            // Advanced values are validated when accepted, but Build() stays the authoritative
            // guard: never leak its raw English ArgumentException text to the user (HZ-35).
            MessageDialog.Error(
                this,
                LocalizationService.T("Create.ErrInvalidOptions", "压缩参数无效，请检查高级选项中的自定义参数（多个参数请用空格分隔，不能包含分号或换行）。"),
                title);
            return;
        }
        Request = new CreateArchiveRequest(
            _inputPaths, output, _format, builtOptions,
             string.IsNullOrEmpty(password) ? null : password, encryptHeaders,
            append,
            deleteAfter,
            createSfx, createSfx ? sfxModule : null,
            each, folder,
            RequiresTarWrap);
        if (_session.Settings.DefaultCompressFolderMode == 1 && Directory.Exists(folder))
            _ = _session.RecordLastCompressFolder(folder);
        DialogResult = true;
    }
}
