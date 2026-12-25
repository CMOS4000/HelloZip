using System.Windows;
using System.Windows.Controls;

namespace HelloZip.Services;

/// <summary>
/// Attached helpers providing WinUI-style placeholder text and inline clear buttons
/// for WPF TextBox / PasswordBox without custom subclasses.
/// </summary>
public static class InputAssist
{
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.RegisterAttached(
            "CornerRadius",
            typeof(CornerRadius),
            typeof(InputAssist),
            new PropertyMetadata(new CornerRadius(4)));

    public static CornerRadius GetCornerRadius(DependencyObject obj) => (CornerRadius)obj.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject obj, CornerRadius value) => obj.SetValue(CornerRadiusProperty, value);

    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.RegisterAttached(
            "Placeholder",
            typeof(string),
            typeof(InputAssist),
            new PropertyMetadata(string.Empty));

    public static string GetPlaceholder(DependencyObject obj) => (string)obj.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject obj, string value) => obj.SetValue(PlaceholderProperty, value);

    public static readonly DependencyProperty ShowClearButtonProperty =
        DependencyProperty.RegisterAttached(
            "ShowClearButton",
            typeof(bool),
            typeof(InputAssist),
            new PropertyMetadata(false));

    public static bool GetShowClearButton(DependencyObject obj) => (bool)obj.GetValue(ShowClearButtonProperty);
    public static void SetShowClearButton(DependencyObject obj, bool value) => obj.SetValue(ShowClearButtonProperty, value);

    public static readonly DependencyProperty AttachClearActionProperty =
        DependencyProperty.RegisterAttached(
            "AttachClearAction",
            typeof(bool),
            typeof(InputAssist),
            new PropertyMetadata(false, OnAttachClearActionChanged));

    public static bool GetAttachClearAction(DependencyObject obj) => (bool)obj.GetValue(AttachClearActionProperty);
    public static void SetAttachClearAction(DependencyObject obj, bool value) => obj.SetValue(AttachClearActionProperty, value);

    private static void OnAttachClearActionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Button button)
            return;
        if (e.NewValue is true)
            button.Click += OnClearButtonClick;
        else
            button.Click -= OnClearButtonClick;
    }

    private static void OnClearButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { TemplatedParent: TextBox textBox })
        {
            textBox.Clear();
            textBox.Focus();
        }
    }
}
