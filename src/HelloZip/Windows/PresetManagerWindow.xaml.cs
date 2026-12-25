using System.Windows;
using System.Windows.Input;
using HelloZip.Services;
using HelloZip.Core.Storage;

namespace HelloZip.Windows;

public sealed record PresetRow(string Name, string Summary);

public partial class PresetManagerWindow : Window
{
    private readonly AppSession _session;
    private readonly List<CompressPreset> _presets;

    public PresetManagerWindow(Window owner, AppSession session)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        Owner = owner;
        _session = session;
        _presets = session.PresetStore.Load().ToList();
        RefreshRows();
    }

    private void RefreshRows(int selectIndex = -1)
    {
        PresetsList.ItemsSource = _presets
            .Select(p => new PresetRow(p.Name, p.BuildSummary()))
            .ToList();
        EmptyText.Visibility = _presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_presets.Count == 0)
            return;
        PresetsList.SelectedIndex = selectIndex >= 0 && selectIndex < _presets.Count
            ? selectIndex
            : Math.Min(Math.Max(PresetsList.SelectedIndex, 0), _presets.Count - 1);
    }

    private void Rename_Click(object sender, RoutedEventArgs e) => RenameSelected();

    private void PresetsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => RenameSelected();

    private void RenameSelected()
    {
        var index = PresetsList.SelectedIndex;
        if (index < 0 || index >= _presets.Count)
            return;
        var current = _presets[index];
        var nextName = TextInputDialog.Prompt(
            this,
            LocalizationService.T("Preset.RenameTitle", "重命名预设"),
            LocalizationService.T("Preset.RenameLabel", "预设名称："),
            current.Name);
        if (string.IsNullOrWhiteSpace(nextName) || string.Equals(nextName, current.Name, StringComparison.Ordinal))
            return;
        var duplicate = _presets.FindIndex(item =>
            !ReferenceEquals(item, current) &&
            string.Equals(item.Name, nextName, StringComparison.OrdinalIgnoreCase));
        if (duplicate >= 0)
        {
            MessageDialog.Error(
                this,
                LocalizationService.F("Preset.DuplicateName", "预设“{0}”已存在。", nextName),
                LocalizationService.T("Preset.Title", "压缩参数预设"));
            return;
        }
        current.Name = nextName;
        RefreshRows(index);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var index = PresetsList.SelectedIndex;
        if (index < 0 || index >= _presets.Count)
            return;
        _presets.RemoveAt(index);
        RefreshRows(Math.Min(index, _presets.Count - 1));
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_presets.Count == 0)
            return;
        if (!MessageDialog.Confirm(
                this,
                LocalizationService.F("Preset.ClearConfirm", "确定清空全部 {0} 个压缩参数预设吗？", _presets.Count),
                LocalizationService.T("Preset.Title", "压缩参数预设"),
                LocalizationService.T("Common.Clear", "清空")))
            return;
        _presets.Clear();
        RefreshRows();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        var index = PresetsList.SelectedIndex;
        if (index <= 0 || index >= _presets.Count)
            return;
        (_presets[index - 1], _presets[index]) = (_presets[index], _presets[index - 1]);
        RefreshRows(index - 1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        var index = PresetsList.SelectedIndex;
        if (index < 0 || index + 1 >= _presets.Count)
            return;
        (_presets[index + 1], _presets[index]) = (_presets[index], _presets[index + 1]);
        RefreshRows(index + 1);
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if (!_session.PresetStore.Save(_presets))
        {
            MessageDialog.Error(
                this,
                LocalizationService.T("Preset.WriteFailed", "无法写入压缩参数预设。"),
                LocalizationService.T("Preset.Title", "压缩参数预设"));
            return;
        }
        DialogResult = true;
    }
}
