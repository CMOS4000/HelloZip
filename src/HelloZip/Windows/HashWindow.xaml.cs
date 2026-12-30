using System.ComponentModel;
using System.IO;
using System.Windows;
using HelloZip.Services;
using HelloZip.Core.Utilities;
using Microsoft.Win32;

namespace HelloZip.Windows;

public sealed record HashRow(string Algorithm, string Hex);

public partial class HashWindow : Window
{
    private bool _busy;
    private bool _closed;
    private CancellationTokenSource? _computeCts;

    public HashWindow(Window? owner, string? initialPath = null)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // ResultsList is the star-sized row and the footer is outside it, so capping the window
        // height only shrinks the result area on a short/high-DPI work area.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        if (!string.IsNullOrWhiteSpace(initialPath))
            FilePathBox.Text = initialPath;
        Loaded += async (_, _) =>
        {
            if (!_closed && File.Exists(FilePathBox.Text))
                await ComputeAsync();
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Cancelling must never keep the user from closing the dialog.
        _closed = true;
        _computeCts?.Cancel();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _computeCts?.Cancel();
        base.OnClosed(e);
    }

    private void FilePathBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // Never leave the previous file's hashes on screen for a newly typed path.
        if (!_busy && !_closed)
            ClearResults();
    }

    private void ClearResults()
    {
        ResultsList.ItemsSource = null;
        ResultsList.SelectedItem = null;
        CopyButton.IsEnabled = false;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.T("Hash.PickFile", "选择要计算哈希的文件"),
            Filter = LocalizationService.T("Common.AllFilesFilter", "所有文件 (*.*)|*.*"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
            FilePathBox.Text = dialog.FileName;
    }

    private async void Compute_Click(object sender, RoutedEventArgs e)
    {
        await ComputeAsync();
    }

    private async Task ComputeAsync()
    {
        if (_closed || _busy)
            return;

        // A new computation never shows or copies hashes of the previous file.
        ClearResults();

        var path = FilePathBox.Text.Trim().Trim('"');
        var title = LocalizationService.T("Hash.Title", "哈希校验");
        if (!File.Exists(path))
        {
            MessageDialog.Error(this, LocalizationService.T("Hash.ErrNoFile", "请选择一个存在的文件。"), title);
            return;
        }
        var kinds = new List<HashKind>();
        if (Crc32Check.IsChecked == true) kinds.Add(HashKind.Crc32);
        if (Crc64Check.IsChecked == true) kinds.Add(HashKind.Crc64);
        if (Md5Check.IsChecked == true) kinds.Add(HashKind.Md5);
        if (Sha1Check.IsChecked == true) kinds.Add(HashKind.Sha1);
        if (Sha256Check.IsChecked == true) kinds.Add(HashKind.Sha256);
        if (Sha512Check.IsChecked == true) kinds.Add(HashKind.Sha512);
        if (XxHash64Check.IsChecked == true) kinds.Add(HashKind.XxHash64);
        if (Blake3Check.IsChecked == true) kinds.Add(HashKind.Blake3);
        if (kinds.Count == 0)
        {
            MessageDialog.Error(this, LocalizationService.T("Hash.ErrNoAlgo", "请至少选择一种哈希算法。"), title);
            return;
        }

        using var cts = new CancellationTokenSource();
        _computeCts = cts;
        var token = cts.Token;
        SetBusy(true);
        try
        {
            var progressReporter = new Progress<HashProgress>(ReportProgress);
            var results = await Task.Run(
                () => FileHasher.ComputeFile(path, kinds, progressReporter, token), token);

            if (_closed || token.IsCancellationRequested)
                return;
            ResultsList.ItemsSource = results.Select(r => new HashRow(r.Algorithm, r.Hex)).ToList();
            ResultsList.SelectedItem = null;
            CopyButton.IsEnabled = false;
        }
        catch (OperationCanceledException)
        {
            // The window was closed while computing; results stay cleared and no UI is touched.
        }
        catch (Exception exception)
        {
            if (!_closed && !token.IsCancellationRequested)
                MessageDialog.Error(this, LocalizationService.F("Hash.ErrFailed", "计算失败：{0}", exception.Message), LocalizationService.T("Hash.Title", "哈希校验"));
        }
        finally
        {
            _computeCts = null;
            if (!_closed)
                SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ComputeButton.IsEnabled = !busy;
        FilePathBox.IsEnabled = !busy;
        BrowseButton.IsEnabled = !busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.IsEnabled = !busy;
        CopyButton.IsEnabled = !busy && ResultsList.SelectedItem is HashRow;
        ProgressText.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            // The app's progress-bar template has no indeterminate animation, so an
            // IsIndeterminate bar would look like an empty track. Stay determinate at 0% while
            // the total is unknown and show the pending text instead; once a real total arrives
            // ReportProgress fills the bar normally.
            BusyBar.IsIndeterminate = false;
            BusyBar.Value = 0;
            ProgressText.Text = LocalizationService.T("Hash.ProgressPending", "正在计算哈希…");
        }
    }

    private void ReportProgress(HashProgress progress)
    {
        if (_closed || !_busy)
            return;
        var total = Math.Max(0, progress.TotalBytes);
        var processed = Math.Clamp(progress.BytesProcessed, 0, total > 0 ? total : long.MaxValue);
        var percent = total > 0 ? Math.Clamp(processed * 100.0 / total, 0, 100) : 0;
        BusyBar.IsIndeterminate = false;
        BusyBar.Value = total > 0 ? percent : 0;
        if (total <= 0)
        {
            ProgressText.Text = LocalizationService.T("Hash.ProgressPending", "正在计算哈希…");
            return;
        }
        var unit = total >= 1073741824L ? 3u : total >= 1048576L ? 2u : 1u;
        ProgressText.Text = LocalizationService.F(
            "Hash.Progress",
            "正在计算哈希：{0}%（{1} / {2}）",
            ((int)percent).ToString(System.Globalization.CultureInfo.InvariantCulture),
            FileSizeFormatter.Format(processed, unit),
            FileSizeFormatter.Format(total, unit));
    }

    private void ResultsList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        CopyButton.IsEnabled = !_busy && ResultsList.SelectedItem is HashRow;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed)
            return;
        if (ResultsList.SelectedItem is HashRow row)
        {
            try
            {
                Clipboard.SetText(row.Hex);
            }
            catch
            {
                MessageDialog.Error(this, LocalizationService.T("Hash.ErrClipboard", "无法访问剪贴板。"), LocalizationService.T("Hash.Title", "哈希校验"));
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        // Closing cancels any in-flight computation in OnClosing; it never blocks the close.
        DialogResult = true;
    }
}
