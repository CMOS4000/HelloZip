using System.IO;
using System.Windows;
using HelloZip.Services;

namespace HelloZip.Windows;

public sealed record OperationCompleteOptions(
    string Title,
    string PathMessage,
    string SummaryText,
    string? SizeDetail = null,
    string? WarningText = null,
    string? DeleteButtonText = null,
    string? DeleteConfirmTitle = null,
    string? DeleteConfirmMessage = null,
    Func<bool>? OnDelete = null,
    string? DeleteDoneText = null,
    string? HashTargetPath = null,
    string? HashButtonText = null);

public partial class OperationCompleteDialog : Window
{
    private readonly OperationCompleteOptions _options;

    public OperationCompleteDialog(Window? owner, OperationCompleteOptions options)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _options = options;

        Title = options.Title;
        TitleText.Text = options.Title;
        PathText.Text = options.PathMessage;
        SummaryText.Text = options.SummaryText;

        if (!string.IsNullOrWhiteSpace(options.SizeDetail))
        {
            SizeText.Text = options.SizeDetail;
            SizeText.Visibility = Visibility.Visible;
        }
        if (!string.IsNullOrWhiteSpace(options.WarningText))
        {
            WarningText.Text = options.WarningText;
            WarningText.Visibility = Visibility.Visible;
        }
        if (options.OnDelete is not null && !string.IsNullOrWhiteSpace(options.DeleteButtonText))
        {
            DeleteButton.Content = options.DeleteButtonText;
            DeleteButton.Visibility = Visibility.Visible;
        }
        if (!string.IsNullOrWhiteSpace(options.HashTargetPath) &&
            File.Exists(options.HashTargetPath) &&
            !string.IsNullOrWhiteSpace(options.HashButtonText))
        {
            HashButton.Content = options.HashButtonText;
            HashButton.Visibility = Visibility.Visible;
        }
    }

    public bool DeletedItems { get; private set; }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_options.OnDelete is null)
            return;
        if (!string.IsNullOrWhiteSpace(_options.DeleteConfirmMessage))
        {
            if (!MessageDialog.Confirm(
                    this,
                    _options.DeleteConfirmMessage,
                    _options.DeleteConfirmTitle ?? _options.Title,
                    LocalizationService.T("Cmd.RecycleButton", "移至回收站")))
            {
                return;
            }
        }
        if (_options.OnDelete())
        {
            DeletedItems = true;
            DeleteButton.IsEnabled = false;
            if (!string.IsNullOrWhiteSpace(_options.DeleteDoneText))
            {
                ActionStatusText.Text = _options.DeleteDoneText;
                ActionStatusText.Visibility = Visibility.Visible;
            }
        }
    }

    private void HashButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_options.HashTargetPath) || !File.Exists(_options.HashTargetPath))
            return;
        new HashWindow(this, _options.HashTargetPath).ShowDialog();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
