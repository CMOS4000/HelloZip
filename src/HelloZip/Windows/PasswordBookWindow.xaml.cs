using System.Windows;
using System.Windows.Input;
using HelloZip.Services;
using HelloZip.Core.Storage;

namespace HelloZip.Windows;

public sealed record PasswordEntryRow(string Name, string Masked);

public partial class PasswordBookWindow : Window
{
    private readonly AppSession _session;
    private readonly List<PasswordEntry> _entries;

    public PasswordBookWindow(Window owner, AppSession session)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // EntriesList scrolls in the star-sized row; the footer stays outside it.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        Owner = owner;
        _session = session;
        _entries = session.PasswordBook.Load().ToList();
        RefreshRows();
    }

    private void RefreshRows(int selectIndex = -1)
    {
        EntriesList.ItemsSource = _entries.Select(entry => new PasswordEntryRow(entry.Name, "••••••••")).ToList();
        if (_entries.Count == 0)
            return;
        EntriesList.SelectedIndex = selectIndex >= 0 && selectIndex < _entries.Count
            ? selectIndex
            : Math.Min(Math.Max(EntriesList.SelectedIndex, 0), _entries.Count - 1);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PasswordEntryDialog(this, LocalizationService.T("PwdBook.AddTitle", "添加密码")) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } entry)
            return;
        var existing = _entries.FindIndex(item => string.Equals(item.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            if (!MessageDialog.Confirm(
                    this,
                    LocalizationService.F("PwdBook.OverwriteConfirm", "名称“{0}”已存在，是否覆盖该条目？", entry.Name),
                    LocalizationService.T("PwdBook.Title", "密码本"),
                    LocalizationService.T("Common.Overwrite", "覆盖")))
                return;
            _entries[existing] = entry;
            RefreshRows(existing);
        }
        else
        {
            _entries.Add(entry);
            RefreshRows(_entries.Count - 1);
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
        => EditSelected();

    private void EntriesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        => EditSelected();

    private void EditSelected()
    {
        var index = EntriesList.SelectedIndex;
        if (index < 0 || index >= _entries.Count)
            return;
        var current = _entries[index];
        var dialog = new PasswordEntryDialog(this, LocalizationService.T("PwdBook.EditTitle", "编辑密码"), current.Name, current.Password) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } entry)
            return;
        var duplicate = _entries.FindIndex(item =>
            !ReferenceEquals(item, current) &&
            string.Equals(item.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
        if (duplicate >= 0)
        {
            MessageDialog.Error(
                this,
                LocalizationService.F("PwdBook.DuplicateName", "名称“{0}”已存在。", entry.Name),
                LocalizationService.T("PwdBook.Title", "密码本"));
            return;
        }
        _entries[index] = entry;
        RefreshRows(index);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var index = EntriesList.SelectedIndex;
        if (index < 0 || index >= _entries.Count)
            return;
        if (!MessageDialog.Confirm(
                this,
                LocalizationService.F("PwdBook.ConfirmDeleteMsg", "确定删除密码条目“{0}”吗？", _entries[index].Name),
                LocalizationService.T("PwdBook.Title", "密码本"),
                LocalizationService.T("Common.Delete", "删除")))
            return;
        _entries.RemoveAt(index);
        RefreshRows(Math.Min(index, _entries.Count - 1));
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        var index = EntriesList.SelectedIndex;
        if (index <= 0 || index >= _entries.Count)
            return;
        (_entries[index - 1], _entries[index]) = (_entries[index], _entries[index - 1]);
        RefreshRows(index - 1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        var index = EntriesList.SelectedIndex;
        if (index < 0 || index + 1 >= _entries.Count)
            return;
        (_entries[index + 1], _entries[index]) = (_entries[index], _entries[index + 1]);
        RefreshRows(index + 1);
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if (!_session.PasswordBook.Save(_entries))
        {
            MessageDialog.Error(
                this,
                LocalizationService.T("PwdBook.SaveFailed", "无法写入密码本配置。"),
                LocalizationService.T("PwdBook.Title", "密码本"));
            return;
        }
        DialogResult = true;
    }
}
