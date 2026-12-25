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
        if (!_allowEmpty && string.IsNullOrWhiteSpace(Value))
        {
            MessageDialog.Error(this, LocalizationService.T("Common.EmptyNotAllowed", "内容不能为空。"), Title);
            return;
        }
        DialogResult = true;
    }
}
