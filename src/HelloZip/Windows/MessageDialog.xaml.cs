using System.Windows;
using HelloZip.Services;

namespace HelloZip.Windows;

public partial class MessageDialog : Window
{
    private MessageDialog(string title, string message, string primaryText, string? secondaryText, string? cancelText)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryButton.Content = primaryText;
        if (!string.IsNullOrEmpty(secondaryText))
        {
            SecondaryButton.Content = secondaryText;
            SecondaryButton.Visibility = Visibility.Visible;
        }
        if (string.IsNullOrEmpty(cancelText))
        {
            CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            CancelButton.Content = cancelText;
        }
    }

    public static bool Show(
        Window? owner, string title, string message, string? primaryText = null,
        string? secondaryText = null, string? cancelText = null)
    {
        var dialog = Create(
            owner,
            title,
            message,
            primaryText ?? LocalizationService.T("Common.Ok", "确定"),
            secondaryText,
            cancelText);
        return dialog.ShowDialog() == true;
    }

    public static void Info(Window? owner, string message, string title = "HelloZip")
        => Show(owner, title, message, LocalizationService.T("Common.Ok", "确定"), null, null);

    public static void Error(Window? owner, string message, string title = "HelloZip")
        => Show(owner, title, message, LocalizationService.T("Common.Ok", "确定"), null, null);

    public static bool Confirm(
        Window? owner, string message, string title = "HelloZip", string? confirmText = null)
        => Show(
            owner,
            title,
            message,
            confirmText ?? LocalizationService.T("Common.Ok", "确定"),
            null,
            LocalizationService.T("Common.Cancel", "取消"));

    private static MessageDialog Create(
        Window? owner, string title, string message, string primaryText, string? secondaryText, string? cancelText)
    {
        var dialog = new MessageDialog(title, message, primaryText, secondaryText, cancelText);
        WindowAppearanceHelper.ApplyDialogOwner(dialog, owner);
        return dialog;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
