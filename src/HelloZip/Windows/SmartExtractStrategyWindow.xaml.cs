using System.Windows;
using System.Windows.Input;
using HelloZip.Services;

namespace HelloZip.Windows;

public partial class SmartExtractStrategyWindow : Window
{
    private readonly Action<uint, uint, bool>? _onChanged;
    private bool _initializing = true;

    public SmartExtractStrategyWindow(
        Window owner,
        uint singleMode,
        uint multiMode,
        bool groupIntoFolder,
        Action<uint, uint, bool>? onChanged = null)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // The strategy options scroll inside the star row when the work area is very short.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _onChanged = onChanged;

        SingleCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("SmartStrategy.DirectIfSingle", "仅一项时直接解压"), "0"),
            new Choice(LocalizationService.T("SmartStrategy.AlwaysFolder", "总是新建同名文件夹"), "1"),
        };
        SingleCombo.SelectedIndex = singleMode == 1 ? 1 : 0;

        MultiCombo.ItemsSource = new[]
        {
            new Choice(LocalizationService.T("SmartStrategy.DirectIfSingle", "仅一项时直接解压"), "0"),
            new Choice(LocalizationService.T("SmartStrategy.EachFolder", "每个包新建文件夹"), "1"),
            new Choice(LocalizationService.T("SmartStrategy.AllDirect", "全部直接解压"), "2"),
        };
        MultiCombo.SelectedIndex = Math.Clamp((int)multiMode, 0, 2);
        GroupCheck.IsChecked = groupIntoFolder;

        SingleMode = singleMode == 1 ? 1u : 0u;
        MultiMode = (uint)Math.Clamp((int)multiMode, 0, 2);
        GroupIntoFolder = groupIntoFolder;
        _initializing = false;
    }

    public uint SingleMode { get; private set; }
    public uint MultiMode { get; private set; }
    public bool GroupIntoFolder { get; private set; }

    private void Strategy_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
            return;
        SingleMode = uint.TryParse((SingleCombo.SelectedItem as Choice)?.Value, out var s) ? s : 0;
        MultiMode = uint.TryParse((MultiCombo.SelectedItem as Choice)?.Value, out var m) ? m : 1;
        GroupIntoFolder = GroupCheck.IsChecked == true;
        _onChanged?.Invoke(SingleMode, MultiMode, GroupIntoFolder);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
            Close();
    }

    private void GroupHelp_Click(object sender, RoutedEventArgs e)
        => MessageDialog.Info(
            this,
            LocalizationService.T("SmartStrategy.GroupTooltip", "勾选后，全部解压结果会先放入以目标目录命名的新文件夹。"),
            LocalizationService.T("SmartStrategy.GroupHelpName", "分组选项说明"));
}
