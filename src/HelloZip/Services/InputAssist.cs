using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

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

    public static readonly DependencyProperty IsKeyboardFocusVisibleProperty =
        DependencyProperty.RegisterAttached(
            "IsKeyboardFocusVisible",
            typeof(bool),
            typeof(InputAssist),
            new PropertyMetadata(false));

    public static bool GetIsKeyboardFocusVisible(DependencyObject obj) => (bool)obj.GetValue(IsKeyboardFocusVisibleProperty);
    public static void SetIsKeyboardFocusVisible(DependencyObject obj, bool value) => obj.SetValue(IsKeyboardFocusVisibleProperty, value);

    private static bool _focusVisibleInstalled;
    private static bool _lastInputWasKeyboard;

    /// <summary>
    /// Tracks whether the most recent input came from keyboard navigation so focus rings behave
    /// like CSS :focus-visible / WinUI 3: mouse and touch clicks never leave a bold focus frame
    /// behind on buttons, checkboxes, radio buttons, nav items, combos, sliders, or list rows.
    /// </summary>
    public static void InstallKeyboardFocusVisibility()
    {
        if (_focusVisibleInstalled)
            return;
        _focusVisibleInstalled = true;

        InputManager.Current.PreProcessInput += (_, e) =>
        {
            switch (e.StagingItem.Input)
            {
                case MouseButtonEventArgs { ButtonState: MouseButtonState.Pressed }:
                case TouchEventArgs:
                case StylusDownEventArgs:
                    _lastInputWasKeyboard = false;
                    if (Keyboard.FocusedElement is DependencyObject current && GetIsKeyboardFocusVisible(current))
                        SetIsKeyboardFocusVisible(current, false);
                    break;
                case KeyEventArgs keyArgs when keyArgs.RoutedEvent == Keyboard.PreviewKeyDownEvent ||
                                               keyArgs.RoutedEvent == Keyboard.KeyDownEvent:
                    var key = keyArgs.Key == Key.System ? keyArgs.SystemKey : keyArgs.Key;
                    if (IsFocusNavigationKey(key))
                    {
                        _lastInputWasKeyboard = true;
                        if (key is not (Key.Tab) &&
                            Keyboard.FocusedElement is DependencyObject focused &&
                            !GetIsKeyboardFocusVisible(focused))
                            SetIsKeyboardFocusVisible(focused, true);
                    }
                    break;
            }
        };

        EventManager.RegisterClassHandler(
            typeof(UIElement),
            Keyboard.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler((sender, e) =>
            {
                if (ReferenceEquals(sender, e.NewFocus) && sender is DependencyObject target)
                    SetIsKeyboardFocusVisible(target, _lastInputWasKeyboard);
            }),
            handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(UIElement),
            Keyboard.LostKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler((sender, e) =>
            {
                if (ReferenceEquals(sender, e.OldFocus) &&
                    sender is DependencyObject target &&
                    GetIsKeyboardFocusVisible(target))
                    SetIsKeyboardFocusVisible(target, false);
            }),
            handledEventsToo: true);
    }

    private static bool IsFocusNavigationKey(Key key)
        => key is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right or
           Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.F6 or
           Key.LeftAlt or Key.RightAlt;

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
