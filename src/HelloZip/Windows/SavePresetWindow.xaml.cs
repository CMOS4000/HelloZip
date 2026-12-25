using System.Windows;
using HelloZip.Services;
using HelloZip.Core.Storage;

namespace HelloZip.Windows;

public partial class SavePresetWindow : Window
{
    private readonly AppSession _session;
    private readonly CompressPreset _candidate;
    private readonly List<CompressPreset> _presets;

    public SavePresetWindow(Window owner, AppSession session, CompressPreset candidate)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        Owner = owner;
        _session = session;
        _candidate = candidate;
        _presets = session.PresetStore.Load().ToList();
        SummaryText.Text = candidate.BuildSummary();
        NameBox.Text = candidate.Name;
        RefreshList();
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    public CompressPreset? SavedPreset { get; private set; }

    private void RefreshList()
    {
        PresetList.ItemsSource = null;
        PresetList.ItemsSource = _presets;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var title = LocalizationService.T("SavePreset.Title", "保存压缩参数");
        if (name.Length == 0)
        {
            MessageDialog.Error(this, LocalizationService.T("SavePreset.ErrNameRequired", "请输入参数名称。"), title);
            return;
        }
        _candidate.Name = name;
        // Deletions and the new/updated entry are local until the user presses 保存;
        // 取消 discards them and a failed write leaves the store untouched.
        var pending = new List<CompressPreset>(_presets);
        CompressPresetStore.Upsert(pending, _candidate);
        if (!_session.PresetStore.Save(pending))
        {
            MessageDialog.Error(this, LocalizationService.T("SavePreset.ErrSaveFailed", "无法保存压缩参数预设。"), title);
            return;
        }
        _presets.Clear();
        _presets.AddRange(pending);
        SavedPreset = _candidate;
        DialogResult = true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not CompressPreset selected)
            return;
        if (!MessageDialog.Confirm(
                this,
                LocalizationService.F("SavePreset.DeleteConfirm", "确定删除参数预设“{0}”吗？", selected.Name),
                LocalizationService.T("SavePreset.DeleteTitle", "删除参数"),
                LocalizationService.T("Common.Delete", "删除")))
            return;
        _presets.Remove(selected);
        RefreshList();
    }
}
