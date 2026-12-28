using System.Windows;
using System.Windows.Input;
using HelloZip.Services;
using HelloZip.Core;
using HelloZip.Core.Utilities;

namespace HelloZip.Windows;

public partial class OverwriteWindow : Window
{
    public OverwriteWindow(Window? owner, OverwriteContext context, uint fileSizeUnit)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // The comparison body scrolls; the six overwrite decisions in the footer stay reachable.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        PathText.Text = context.DestinationPath;
        ExistInfoText.Text = $"{FileSizeFormatter.Format(context.ExistingSize, fileSizeUnit)}  ·  {FormatTime(context.ExistingTimeUtc)}";
        NewInfoText.Text = $"{FileSizeFormatter.Format(context.NewSize, fileSizeUnit)}  ·  {FormatTime(context.NewTimeUtc)}";
        // Initial focus must never land on the destructive "Yes/Overwrite" button: an
        // accidental Enter must default to the safe Cancel action instead.
        FocusManager.SetFocusedElement(this, CancelButton);
        Loaded += (_, _) =>
        {
            if (!IsKeyboardFocusWithin)
                CancelButton.Focus();
        };
    }

    public OverwriteAction SelectedAction { get; private set; } = OverwriteAction.Cancel;

    private static string FormatTime(long fileTime)
    {
        if (fileTime <= 0)
            return "—";
        try
        {
            return DateTime.FromFileTimeUtc(fileTime).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        }
        catch
        {
            return "—";
        }
    }

    private void Pick(OverwriteAction action)
    {
        SelectedAction = action;
        DialogResult = action != OverwriteAction.Cancel;
    }

    private void Overwrite_Click(object sender, RoutedEventArgs e) => Pick(OverwriteAction.Overwrite);
    private void Skip_Click(object sender, RoutedEventArgs e) => Pick(OverwriteAction.Skip);
    private void OverwriteAll_Click(object sender, RoutedEventArgs e) => Pick(OverwriteAction.OverwriteAll);
    private void SkipAll_Click(object sender, RoutedEventArgs e) => Pick(OverwriteAction.SkipAll);
    private void Rename_Click(object sender, RoutedEventArgs e) => Pick(OverwriteAction.Rename);
    private void Cancel_Click(object sender, RoutedEventArgs e) => Pick(OverwriteAction.Cancel);
}
