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
    private bool _readOnly;

    public PasswordBookWindow(Window owner, AppSession session)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // EntriesList scrolls in the star-sized row; the footer stays outside it.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _session = session;
        _entries = session.PasswordBook.Load().ToList();
        _readOnly = session.PasswordBook.ProtectedLoadFailed;
        if (_readOnly)
        {
            var readFailed = session.PasswordBook.ProtectedReadFailed;
            var reason = session.PasswordBook.ProtectedLoadError;
            if (string.IsNullOrWhiteSpace(reason))
            {
                reason = readFailed
                    ? LocalizationService.T("PwdBook.ReadOnlyReasonReadFailed", "无法读取密码本配置。")
                    : LocalizationService.T("PwdBook.ReadOnlyReasonDecryptFailed", "已保存的受保护密码本无法解密。");
            }
            ReadOnlyBanner.Visibility = Visibility.Visible;
            // The stored reason already names the cause (read failure vs. undecryptable data). Show it
            // verbatim exactly once, then add the cause-specific read-only and retention notice.
            ReadOnlyBannerText.Text = readFailed
                ? LocalizationService.F(
                    "PwdBook.ReadOnlyBannerReadFailedFmt",
                    "{0}\n本次为只读模式：修改不会被保存，原有数据不会被覆盖。",
                    reason)
                : LocalizationService.F(
                    "PwdBook.ReadOnlyBannerFmt",
                    "{0}\n本次为只读模式：修改不会被保存，原密文不会被覆盖。",
                    reason);
            AddButton.IsEnabled = false;
            EditButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
            MoveUpButton.IsEnabled = false;
            MoveDownButton.IsEnabled = false;
        }
        RefreshRows();
        Closed += (_, _) =>
        {
            _entries.Clear();
            EntriesList.ItemsSource = null;
        };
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
        if (_readOnly)
            return;
        var dialog = new PasswordEntryDialog(this, LocalizationService.T("PwdBook.AddTitle", "添加密码"));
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
        if (_readOnly)
            return;
        var index = EntriesList.SelectedIndex;
        if (index < 0 || index >= _entries.Count)
            return;
        var current = _entries[index];
        var dialog = new PasswordEntryDialog(this, LocalizationService.T("PwdBook.EditTitle", "编辑密码"), current.Name, current.Password);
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
        if (_readOnly)
            return;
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
        if (_readOnly)
            return;
        var index = EntriesList.SelectedIndex;
        if (index <= 0 || index >= _entries.Count)
            return;
        (_entries[index - 1], _entries[index]) = (_entries[index], _entries[index - 1]);
        RefreshRows(index - 1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (_readOnly)
            return;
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
            var reason = _session.PasswordBook.LastWriteResult.ErrorMessage
                         ?? _session.PasswordBook.ProtectedLoadError;
            var message = string.IsNullOrWhiteSpace(reason)
                ? LocalizationService.T("PwdBook.SaveFailed", "无法写入密码本配置。")
                : LocalizationService.F("PwdBook.SaveFailedFmt", "无法写入密码本配置：{0}", reason);
            MessageDialog.Error(this, message, LocalizationService.T("PwdBook.Title", "密码本"));
            return;
        }
        DialogResult = true;
    }

    private void Rebuild_Click(object sender, RoutedEventArgs e)
    {
        if (!_readOnly)
            return;
        if (!MessageDialog.Confirm(
                this,
                LocalizationService.T(
                    "PwdBook.RebuildConfirmMsg",
                    "重新建立密码本会清除当前无法解密的受保护数据（原密码本无法恢复），并保存当前列表。是否继续？"),
                LocalizationService.T("PwdBook.Title", "密码本"),
                LocalizationService.T("PwdBook.Rebuild", "重新建立密码本")))
            return;
        if (!_session.PasswordBook.Rebuild(_entries))
        {
            var reason = _session.PasswordBook.LastWriteResult.ErrorMessage
                         ?? _session.PasswordBook.ProtectedLoadError;
            var message = string.IsNullOrWhiteSpace(reason)
                ? LocalizationService.T("PwdBook.SaveFailed", "无法写入密码本配置。")
                : LocalizationService.F("PwdBook.SaveFailedFmt", "无法写入密码本配置：{0}", reason);
            MessageDialog.Error(this, message, LocalizationService.T("PwdBook.Title", "密码本"));
            return;
        }
        _readOnly = false;
        ReadOnlyBanner.Visibility = Visibility.Collapsed;
        AddButton.IsEnabled = true;
        EditButton.IsEnabled = true;
        DeleteButton.IsEnabled = true;
        MoveUpButton.IsEnabled = true;
        MoveDownButton.IsEnabled = true;
        RefreshRows();
    }
}
