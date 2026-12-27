using System.Windows;
using HelloZip.Services;

namespace HelloZip.Windows;

public partial class TextInputDialog : Window
{
    private readonly bool _isPassword;
    private readonly bool _allowEmpty;

    private TextInputDialog(string title, string label, string initialValue, bool isPassword, bool allowEmpty)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // Small confirmation dialog: its prompt scrolls only when a large font/short work area
        // needs it; OK/Cancel stay fixed in the footer.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        _isPassword = isPassword;
        _allowEmpty = allowEmpty;
        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;
        if (isPassword)
        {
            InputBox.Visibility = Visibility.Collapsed;
            PasswordInput.Visibility = Visibility.Visible;
            PasswordInput.Focus();
        }
        else
        {
            InputBox.Text = initialValue;
            InputBox.SelectAll();
            InputBox.Focus();
        }
        Loaded += (_, _) =>
        {
            if (isPassword)
                PasswordInput.Focus();
            else
            {
                InputBox.Focus();
                InputBox.SelectAll();
            }
        };
    }

    public string Value => _isPassword ? PasswordInput.Password : InputBox.Text.Trim();

    /// <summary>
    /// Name fields must not be blank. Passwords are taken verbatim (the same values the Create
    /// dialog accepts), so a password made only of spaces is valid; only a truly empty password
    /// is rejected when the caller did not allow an empty value.
    /// </summary>
    internal static bool IsAcceptedInput(string? value, bool isPassword, bool allowEmpty)
    {
        if (allowEmpty)
            return true;
        return isPassword ? !string.IsNullOrEmpty(value) : !string.IsNullOrWhiteSpace(value);
    }

    public static string? Prompt(
        Window? owner, string title, string label, string initialValue = "",
        bool isPassword = false, bool allowEmpty = false)
    {
        var dialog = new TextInputDialog(title, label, initialValue, isPassword, allowEmpty);
        WindowAppearanceHelper.ApplyDialogOwner(dialog, owner);
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        // Validate before setting DialogResult: a closed WPF window cannot be shown again.
        if (!IsAcceptedInput(Value, _isPassword, _allowEmpty))
        {
            MessageDialog.Error(this, LocalizationService.T("Common.EmptyNotAllowed", "内容不能为空。"), Title);
            return;
        }
        DialogResult = true;
    }
}
