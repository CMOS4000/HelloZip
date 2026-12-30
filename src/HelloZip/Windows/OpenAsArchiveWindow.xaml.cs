using System.Windows;
using HelloZip.Core;
using HelloZip.Services;

namespace HelloZip.Windows;

/// <summary>
/// Advanced "open as archive" picker. Automatic detection is restricted to the
/// safe-archive allowlist; this dialog lets the user opt in to one exact handler
/// (for example PE, ELF, NSIS, CHM or Compound) without any fallback.
/// </summary>
public partial class OpenAsArchiveWindow : Window
{
    public sealed record Choice(string Name, string Label);

    internal OpenAsArchiveWindow(IReadOnlyList<FormatInfo> formats)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        var choices = formats
            .OrderBy(format => format.Name, StringComparer.OrdinalIgnoreCase)
            .Select(format => new Choice(
                format.Name,
                string.IsNullOrWhiteSpace(format.Extension)
                    ? format.Name
                    : $"{format.Name} — {format.Extension}"))
            .ToArray();
        FormatCombo.ItemsSource = choices;
        if (choices.Length > 0)
            FormatCombo.SelectedIndex = 0;
        Loaded += (_, _) => FormatCombo.Focus();
    }

    public string? SelectedFormat => (FormatCombo.SelectedItem as Choice)?.Name;

    public static string? Prompt(Window? owner, IReadOnlyList<FormatInfo> formats)
    {
        var dialog = new OpenAsArchiveWindow(formats);
        WindowAppearanceHelper.ApplyDialogOwner(dialog, owner);
        return dialog.ShowDialog() == true ? dialog.SelectedFormat : null;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFormat is null)
        {
            MessageDialog.Error(
                this,
                LocalizationService.T("OpenAs.NoFormats", "没有可用的压缩包格式。"),
                Title);
            return;
        }
        DialogResult = true;
    }
}
