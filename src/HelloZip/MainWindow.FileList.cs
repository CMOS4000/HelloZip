using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HelloZip;

public partial class MainWindow
{
    private void ApplySort()
    {
        // Sort and refresh both rebuild ItemsSource. Capture the selected rows by logical key
        // (absolute path on disk / archive-relative path) and the scroll offset first, then restore
        // them while _refreshingList suppresses SelectionChanged side effects (availability,
        // rename cancellation and any command that reacts to selection).
        // Restore only into the same container: opening another archive or navigating to another
        // folder must not select same-named rows there or jump to the previous scroll offset.
        var viewKey = CurrentViewRestoreKey();
        var sameView = string.Equals(viewKey, _lastAppliedViewKey, StringComparison.OrdinalIgnoreCase);
        var previousSelectionKeys = sameView
            ? SelectedItems().Select(SelectionKey).Where(key => key.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var previousScroll = sameView ? FindDescendant<ScrollViewer>(FileList) : null;
        var previousVerticalOffset = previousScroll?.VerticalOffset ?? 0;
        var previousHorizontalOffset = previousScroll?.HorizontalOffset ?? 0;
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var ordered = _allItems.OrderByDescending(item => item.IsDirectory);
        IOrderedEnumerable<FileItemViewModel> sorted = _sortKey switch
        {
            "Size" => _sortAscending
                ? ordered.ThenBy(item => item.Size ?? 0)
                : ordered.ThenByDescending(item => item.Size ?? 0),
            "Type" => _sortAscending
                ? ordered.ThenBy(item => item.TypeText, comparer)
                : ordered.ThenByDescending(item => item.TypeText, comparer),
            "Modified" => _sortAscending
                ? ordered.ThenBy(item => item.ModifiedSortTicks)
                : ordered.ThenByDescending(item => item.ModifiedSortTicks),
            "PackedSize" => _sortAscending
                ? ordered.ThenBy(item => item.PackedSizeSort)
                : ordered.ThenByDescending(item => item.PackedSizeSort),
            "Ratio" => _sortAscending
                ? ordered.ThenBy(item => item.RatioSort)
                : ordered.ThenByDescending(item => item.RatioSort),
            "Crc" => _sortAscending
                ? ordered.ThenBy(item => item.CrcSort)
                : ordered.ThenByDescending(item => item.CrcSort),
            "Encrypted" => _sortAscending
                ? ordered.ThenBy(item => item.IsEncryptedSort)
                : ordered.ThenByDescending(item => item.IsEncryptedSort),
            "Attributes" => _sortAscending
                ? ordered.ThenBy(item => item.AttributesSort)
                : ordered.ThenByDescending(item => item.AttributesSort),
            _ => _sortAscending
                ? ordered.ThenBy(item => item.Name, comparer)
                : ordered.ThenByDescending(item => item.Name, comparer),
        };
        _viewItems = sorted.ThenBy(item => item.Name, comparer).ToList();
        _refreshingList = true;
        try
        {
            FileList.ItemsSource = null;
            FileList.ItemsSource = _viewItems;
            if (previousSelectionKeys.Count > 0)
            {
                foreach (var item in _viewItems)
                {
                    if (previousSelectionKeys.Contains(SelectionKey(item)))
                        FileList.SelectedItems.Add(item);
                }
            }
        }
        finally
        {
            _refreshingList = false;
        }
        if (previousVerticalOffset > 0 || previousHorizontalOffset > 0)
        {
            // The new extent is only known after the list is measured. Restore the offset once
            // layout has run; the snapshot reference drops the request if another view has
            // replaced the list in the meantime. (With item scrolling this is an item-index
            // offset; it is the same "first visible row" after a re-sort of the same rows.)
            var viewSnapshot = _viewItems;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_windowClosed || !ReferenceEquals(_viewItems, viewSnapshot) ||
                    !string.Equals(_lastAppliedViewKey, viewKey, StringComparison.OrdinalIgnoreCase))
                    return;
                var viewer = FindDescendant<ScrollViewer>(FileList);
                if (viewer is null)
                    return;
                if (previousVerticalOffset > 0)
                    viewer.ScrollToVerticalOffset(previousVerticalOffset);
                if (previousHorizontalOffset > 0)
                    viewer.ScrollToHorizontalOffset(previousHorizontalOffset);
            }), DispatcherPriority.Loaded);
        }
        UpdateSortHeaders();
        UpdateSelectionStatus();
        UpdateCommandAvailability();
        _lastAppliedViewKey = viewKey;
    }

    private void UpdateSortHeaders()
    {
        var loc = _session.Localization;
        string Mark(string key) => _sortKey == key ? (_sortAscending ? " ▲" : " ▼") : string.Empty;
        NameColumn.Header = loc.Get("HelloZip/FileList.NameHeader", "名称") + Mark("Name");
        SizeColumn.Header = loc.Get("HelloZip/FileList.SizeHeader", "大小") + Mark("Size");
        TypeColumn.Header = loc.Get("HelloZip/FileList.TypeHeader", "类型") + Mark("Type");
        ModifiedColumn.Header = loc.Get("HelloZip/FileList.ModifiedHeader", "修改时间") + Mark("Modified");
        PackedSizeColumn.Header = loc.Get("HelloZip/FileList.PackedSizeHeader", "压缩后大小") + Mark("PackedSize");
        RatioColumn.Header = loc.Get("HelloZip/FileList.RatioHeader", "压缩率") + Mark("Ratio");
        CrcColumn.Header = loc.Get("HelloZip/FileList.CrcHeader", "CRC32") + Mark("Crc");
        EncryptedColumn.Header = loc.Get("HelloZip/FileList.EncryptedHeader", "加密") + Mark("Encrypted");
        AttributesColumn.Header = loc.Get("HelloZip/FileList.AttributesHeader", "属性") + Mark("Attributes");
    }

    private void ColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: not null } header)
            return;
        string? key = header.Column == NameColumn ? "Name"
            : header.Column == SizeColumn ? "Size"
            : header.Column == TypeColumn ? "Type"
            : header.Column == ModifiedColumn ? "Modified"
            : header.Column == PackedSizeColumn ? "PackedSize"
            : header.Column == RatioColumn ? "Ratio"
            : header.Column == CrcColumn ? "Crc"
            : header.Column == EncryptedColumn ? "Encrypted"
            : header.Column == AttributesColumn ? "Attributes"
            : null;
        if (key is null)
            return;
        if (_sortKey == key)
            _sortAscending = !_sortAscending;
        else
        {
            _sortKey = key;
            _sortAscending = true;
        }
        ApplySort();
    }

}
