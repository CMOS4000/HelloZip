using System.Windows;
using System.Windows.Controls;
using HelloZip.Services;
using HelloZip.Core.Storage;

namespace HelloZip.Windows;

public partial class PasswordEntryDialog : Window
{
    private bool _updating;

    public PasswordEntryDialog(Window owner, string title, string initialName = "", string initialPassword = "")
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // The form scrolls; Save/Cancel stay fixed in the footer.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        Title = title;
        DialogTitleText.Text = title;
        _updating = true;
        NameBox.Text = initialName;
        PasswordInput.Password = initialPassword;
        PasswordPlain.Text = string.Empty;
        _updating = false;
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
        Closed += (_, _) =>
        {
            _updating = true;
            PasswordInput.Clear();
            PasswordPlain.Clear();
            _updating = false;
        };
    }

    public PasswordEntry? Result { get; private set; }

    private string CurrentPassword => ShowPasswordCheck.IsChecked == true ? PasswordPlain.Text : PasswordInput.Password;

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        // Never mirror the hidden plain-text control unless the user explicitly chose to show it.
        if (ShowPasswordCheck.IsChecked != true) return;
        _updating = true;
        PasswordPlain.Text = PasswordInput.Password;
        _updating = false;
    }

    private void PasswordPlain_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        if (ShowPasswordCheck.IsChecked != true) return;
        _updating = true;
        PasswordInput.Password = PasswordPlain.Text;
        _updating = false;
    }

    private void ShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (PasswordPlain is null || PasswordInput is null) return;
        var show = ShowPasswordCheck.IsChecked == true;
        var transferFocus = PasswordRevealFocus.ShouldTransfer(
            show, PasswordInput.IsKeyboardFocusWithin, PasswordPlain.IsKeyboardFocusWithin);
        _updating = true;
        if (show)
        {
            PasswordPlain.Text = PasswordInput.Password;
            PasswordPlain.Visibility = Visibility.Visible;
            PasswordInput.Visibility = Visibility.Collapsed;
        }
        else
        {
            PasswordInput.Password = PasswordPlain.Text;
            PasswordPlain.Text = string.Empty;
            PasswordInput.Visibility = Visibility.Visible;
            PasswordPlain.Visibility = Visibility.Collapsed;
        }
        _updating = false;
        if (transferFocus)
        {
            if (show)
                PasswordPlain.Focus();
            else
                PasswordInput.Focus();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var password = CurrentPassword;
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(password))
        {
            MessageDialog.Error(this, LocalizationService.T("PwdEntry.ErrRequired", "显示名称和密码都不能为空。"), Title);
            return;
        }
        Result = new PasswordEntry(name, password);
        DialogResult = true;
    }
}

internal static class PasswordRevealFocus
{
    // Move focus between the masked and visible editors only when the editor being hidden
    // actually held keyboard focus; never steal focus from another control.
    public static bool ShouldTransfer(bool showingPlaintext, bool maskedEditorHadFocus, bool plainEditorHadFocus)
        => showingPlaintext ? maskedEditorHadFocus : plainEditorHadFocus;
}
