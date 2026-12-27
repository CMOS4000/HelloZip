using System.Windows;
using HelloZip.Services;

namespace HelloZip.Windows;

public partial class MessageDialog : Window
{
    private string? _diagnostics;

    private MessageDialog(string title, string message, string primaryText, string? secondaryText, string? cancelText)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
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
        Loaded += (_, _) => PrimaryButton.Focus();
    }

    /// <summary>Supplies the diagnostic text shown by the "copy diagnostics" button on error dialogs.</summary>
    internal static Func<string?>? DiagnosticsProvider { get; set; }

    /// <summary>Test seam: observes error dialogs without showing a modal window.</summary>
    internal static Action<string, string>? ErrorSink { get; set; }

    /// <summary>Test seam: observes informational dialogs without showing a modal window.</summary>
    internal static Action<string, string>? InfoSink { get; set; }

    /// <summary>Test seam: answers confirmation dialogs without showing a modal window.</summary>
    internal static Func<string, string, bool>? ConfirmSink { get; set; }

    public static bool Show(
        Window? owner, string title, string message, string? primaryText = null,
        string? secondaryText = null, string? cancelText = null, string? diagnostics = null)
    {
        var dialog = Create(
            owner,
            title,
            message,
            primaryText ?? LocalizationService.T("Common.Ok", "确定"),
            secondaryText,
            cancelText,
            diagnostics);
        return dialog.ShowDialog() == true;
    }

    public static void Info(Window? owner, string message, string title = "HelloZip")
    {
        if (InfoSink is { } sink)
        {
            sink(message, title);
            return;
        }
        Show(owner, title, message, LocalizationService.T("Common.Ok", "确定"), null, null);
    }

    public static void Error(Window? owner, string message, string title = "HelloZip")
    {
        DiagnosticsService.RecordError(message);
        if (ErrorSink is { } sink)
        {
            sink(message, title);
            return;
        }
        Show(
            owner, title, message, LocalizationService.T("Common.Ok", "确定"), null, null,
            DiagnosticsProvider?.Invoke());
    }

    public static bool Confirm(
        Window? owner, string message, string title = "HelloZip", string? confirmText = null)
    {
        if (ConfirmSink is { } sink)
            return sink(message, title);
        return Show(
            owner,
            title,
            message,
            confirmText ?? LocalizationService.T("Common.Ok", "确定"),
            null,
            LocalizationService.T("Common.Cancel", "取消"));
    }

    private static MessageDialog Create(
        Window? owner, string title, string message, string primaryText, string? secondaryText, string? cancelText,
        string? diagnostics = null)
    {
        var dialog = new MessageDialog(title, message, primaryText, secondaryText, cancelText);
        dialog._diagnostics = diagnostics;
        if (!string.IsNullOrEmpty(diagnostics))
            dialog.CopyDiagnosticsButton.Visibility = Visibility.Visible;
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

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_diagnostics))
            return;
        CopyDiagnosticsButton.Content = DiagnosticsService.TryCopy(_diagnostics)
            ? LocalizationService.T("Common.CopyDiagnosticsDone", "已复制")
            : LocalizationService.T("Common.CopyDiagnosticsFailed", "复制失败");
    }
}
