using System.IO;
using System.Windows;
using HelloZip.Services;

namespace HelloZip.Windows;

/// <summary>
/// Options for <see cref="OperationCompleteDialog"/>. <see cref="DeleteConfirmMessageFactory"/>
/// (preferred over the static <see cref="DeleteConfirmMessage"/>) builds the confirmation text
/// from the number of items still remaining, and <see cref="DeleteItemCount"/> is the initial
/// remaining count (R2-03).
/// </summary>
public sealed record OperationCompleteOptions(
    string Title,
    string PathMessage,
    string SummaryText,
    string? SizeDetail = null,
    string? WarningText = null,
    string? DeleteButtonText = null,
    string? DeleteConfirmTitle = null,
    string? DeleteConfirmMessage = null,
    string? DeleteConfirmButtonText = null,
    Func<OperationDeleteResult>? OnDelete = null,
    string? DeleteDoneText = null,
    string? HashTargetPath = null,
    string? HashButtonText = null,
    Func<int, string>? DeleteConfirmMessageFactory = null,
    int DeleteItemCount = 0);

public partial class OperationCompleteDialog : Window
{
    private readonly OperationCompleteOptions _options;
    private readonly OperationDeleteState _deleteState;

    public OperationCompleteDialog(Window? owner, OperationCompleteOptions options)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        _options = options;
        _deleteState = new OperationDeleteState(options.DeleteItemCount);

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

    /// <summary>True when every remaining item was deleted/recycled (the delete action is complete).</summary>
    public bool DeletedItems => _deleteState.Completed;

    /// <summary>
    /// True when at least one item was deleted/recycled, even if other items failed. Callers
    /// refresh their file list on this flag while still showing the failures (R2-03).
    /// </summary>
    public bool DeletedAny => _deleteState.DeletedAny;

    /// <summary>Number of items still expected on disk before the next attempt.</summary>
    internal int RemainingCount => _deleteState.RemainingCount;

    /// <summary>Confirmation message for the next attempt, using the current remaining count.</summary>
    internal string? BuildDeleteConfirmMessage()
        => _options.DeleteConfirmMessageFactory is not null
            ? _options.DeleteConfirmMessageFactory(_deleteState.RemainingCount)
            : _options.DeleteConfirmMessage;

    /// <summary>Applies the outcome of one delete attempt and updates the dialog state.</summary>
    internal void ApplyDeleteOutcome(OperationDeleteResult outcome)
    {
        _deleteState.Record(outcome);
        if (_deleteState.Completed)
        {
            DeleteButton.IsEnabled = false;
            if (!string.IsNullOrWhiteSpace(_options.DeleteDoneText))
            {
                ActionStatusText.Text = _options.DeleteDoneText;
                ActionStatusText.Visibility = Visibility.Visible;
            }
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_options.OnDelete is null)
            return;
        var confirmMessage = BuildDeleteConfirmMessage();
        if (!string.IsNullOrWhiteSpace(confirmMessage))
        {
            if (!MessageDialog.Confirm(
                    this,
                    confirmMessage,
                    _options.DeleteConfirmTitle ?? _options.Title,
                    _options.DeleteConfirmButtonText ?? LocalizationService.T("Cmd.RecycleButton", "移至回收站")))
            {
                return;
            }
        }
        // On partial failure the callback has already shown the per-item errors. The state keeps
        // DeletedAny (so the caller refreshes its list) and the remaining count (so the next
        // confirmation shows the real number), and the button stays enabled for a retry (R2-03).
        ApplyDeleteOutcome(_options.OnDelete());
    }

    private void HashButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_options.HashTargetPath) || !File.Exists(_options.HashTargetPath))
            return;
        new HashWindow(this, _options.HashTargetPath).ShowDialog();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
