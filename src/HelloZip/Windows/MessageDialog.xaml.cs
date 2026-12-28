using System.Windows;
using HelloZip.Services;

namespace HelloZip.Windows;

#pragma warning disable CA1001 // Owned CancellationTokenSource is cancelled and disposed in the Closed handler.
public partial class MessageDialog : Window
{
    private string? _diagnostics;
    private Func<CancellationToken, Task<string?>>? _diagnosticsProvider;
    private readonly CancellationTokenSource _diagnosticsCts;
    private bool _diagnosticsBusy;
    private bool _closed;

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
        _diagnosticsCts = new CancellationTokenSource();
        Closed += (_, _) =>
        {
            _closed = true;
            try { _diagnosticsCts.Cancel(); } catch (ObjectDisposedException) { }
            _diagnosticsCts.Dispose();
        };
        Loaded += (_, _) => PrimaryButton.Focus();
    }

    /// <summary>Supplies the diagnostic text shown by the "copy diagnostics" button on error dialogs.</summary>
    internal static Func<CancellationToken, Task<string?>>? DiagnosticsProvider { get; set; }

    /// <summary>Test seam: observes error dialogs without showing a modal window.</summary>
    internal static Action<string, string>? ErrorSink { get; set; }

    /// <summary>Test seam: observes informational dialogs without showing a modal window.</summary>
    internal static Action<string, string>? InfoSink { get; set; }

    /// <summary>Test seam: answers confirmation dialogs without showing a modal window.</summary>
    internal static Func<string, string, bool>? ConfirmSink { get; set; }

    public static bool Show(
        Window? owner, string title, string message, string? primaryText = null,
        string? secondaryText = null, string? cancelText = null, string? diagnostics = null,
        Func<CancellationToken, Task<string?>>? diagnosticsProvider = null)
    {
        var dialog = Create(
            owner,
            title,
            message,
            primaryText ?? LocalizationService.T("Common.Ok", "确定"),
            secondaryText,
            cancelText,
            diagnostics,
            diagnosticsProvider);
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
        // Never invoke the diagnostics provider before ShowDialog: the dialog must appear
        // immediately and hashes are only computed on demand when "copy diagnostics" is clicked.
        Show(
            owner, title, message, LocalizationService.T("Common.Ok", "确定"), null, null,
            diagnostics: null, diagnosticsProvider: DiagnosticsProvider);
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
        string? diagnostics = null, Func<CancellationToken, Task<string?>>? diagnosticsProvider = null)
    {
        var dialog = new MessageDialog(title, message, primaryText, secondaryText, cancelText);
        dialog._diagnostics = diagnostics;
        dialog._diagnosticsProvider = diagnosticsProvider;
        if (!string.IsNullOrEmpty(diagnostics) || diagnosticsProvider is not null)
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

    private async void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_diagnosticsBusy || _closed)
                return;
            string? text = _diagnostics;
            if (string.IsNullOrEmpty(text) && _diagnosticsProvider is not null)
            {
                _diagnosticsBusy = true;
                CopyDiagnosticsButton.IsEnabled = false;
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_diagnosticsCts.Token);
                try
                {
                    text = await _diagnosticsProvider(linked.Token).ConfigureAwait(true);
                    _diagnostics = text;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    text = null;
                }
                finally
                {
                    _diagnosticsBusy = false;
                    if (!_closed && !Dispatcher.HasShutdownStarted)
                    {
                        CopyDiagnosticsButton.IsEnabled = true;
                        CopyDiagnosticsButton.Content = LocalizationService.T("Common.CopyDiagnostics", "复制诊断信息");
                    }
                }
            }
            if (_closed || Dispatcher.HasShutdownStarted)
                return;
            var copied = !string.IsNullOrEmpty(text) && DiagnosticsService.TryCopy(text);
            CopyDiagnosticsButton.Content = copied
                ? LocalizationService.T("Common.CopyDiagnosticsDone", "已复制")
                : LocalizationService.T("Common.CopyDiagnosticsFailed", "复制失败");
        }
        catch
        {
            // async void event handler: never let an exception escape to the dispatcher.
        }
    }
}
