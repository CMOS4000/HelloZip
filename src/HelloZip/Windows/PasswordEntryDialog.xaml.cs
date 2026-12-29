using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HelloZip.Services;
using HelloZip.Core.Storage;

namespace HelloZip.Windows;

public partial class PasswordEntryDialog : Window
{
    private bool _updating;
    private readonly PasswordRevealFocusTracker _revealFocus;

    public PasswordEntryDialog(Window owner, string title, string initialName = "", string initialPassword = "")
    {
        InitializeComponent();
        _revealFocus = new PasswordRevealFocusTracker(this, ShowPasswordCheck, PasswordInput, PasswordPlain);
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
        var (maskedHadFocus, plainHadFocus, restoreTarget) = _revealFocus is not null
            ? _revealFocus.Consume(PasswordInput.IsKeyboardFocusWithin, PasswordPlain.IsKeyboardFocusWithin)
            : (PasswordInput.IsKeyboardFocusWithin, PasswordPlain.IsKeyboardFocusWithin, null);
        var transferFocus = PasswordRevealFocus.ShouldTransfer(show, maskedHadFocus, plainHadFocus);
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
        else if (restoreTarget is { } target)
        {
            PasswordRevealFocusTracker.RestoreFocus(target);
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

/// <summary>
/// Preserves password-editor focus continuity across a ShowPasswordCheck toggle (mouse click or
/// UIA TogglePattern). When focus was on the masked/plaintext password editor, focus transfers
/// seamlessly to the newly visible editor without bouncing through the checkbox. When focus was
/// on any unrelated control (e.g. NameBox), focus is never pulled back or held there so clicking
/// ShowPasswordCheck behaves identically to every other checkbox and button. Explicit keyboard
/// activation (Space) keeps focus on the checkbox.
/// </summary>
internal sealed class PasswordRevealFocusTracker
{
    private enum ToggleSource
    {
        None,
        Pointer,
        KeyboardSpace,
        StayOnToggle,
    }

    private const long NavKeyWindowMs = 250;

    private readonly Window _window;
    private readonly CheckBox _toggle;
    private readonly PasswordBox _masked;
    private readonly TextBox _plain;
    private ToggleSource _source;
    private bool _focusedViaKeyboardNav;
    private bool _toggleFocused;
    private bool _suppressedFocusable;
    private long _lastNavKeyTick = long.MinValue / 2;
    private WeakReference<IInputElement>? _lastNonToggleFocus;
    private WeakReference<IInputElement>? _pendingPrevious;

    public PasswordRevealFocusTracker(Window window, CheckBox toggle, PasswordBox masked, TextBox plain)
    {
        _window = window;
        _toggle = toggle;
        _masked = masked;
        _plain = plain;

        _window.PreviewKeyDown += Window_PreviewKeyDown;
        _toggle.PreviewMouseLeftButtonDown += Toggle_PreviewMouseLeftButtonDown;
        _toggle.PreviewMouseLeftButtonUp += Toggle_PreviewMouseLeftButtonUp;
        _toggle.PreviewKeyDown += Toggle_PreviewKeyDown;
        Keyboard.AddGotKeyboardFocusHandler(_window, Window_GotKeyboardFocus);
        _window.Deactivated += Window_Deactivated;
        _window.Closed += Window_Closed;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        RestoreToggleFocusable();
        _source = ToggleSource.None;
        _pendingPrevious = null;
        _focusedViaKeyboardNav = false;
        _toggleFocused = false;
        _lastNavKeyTick = long.MinValue / 2;
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        RestoreToggleFocusable();
        _window.PreviewKeyDown -= Window_PreviewKeyDown;
        _toggle.PreviewMouseLeftButtonDown -= Toggle_PreviewMouseLeftButtonDown;
        _toggle.PreviewMouseLeftButtonUp -= Toggle_PreviewMouseLeftButtonUp;
        _toggle.PreviewKeyDown -= Toggle_PreviewKeyDown;
        Keyboard.RemoveGotKeyboardFocusHandler(_window, Window_GotKeyboardFocus);
        _window.Deactivated -= Window_Deactivated;
        _window.Closed -= Window_Closed;
        _lastNonToggleFocus = null;
        _pendingPrevious = null;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End)
            _lastNavKeyTick = Environment.TickCount64;
    }

    private void Toggle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_toggle.IsKeyboardFocusWithin)
        {
            _source = ToggleSource.StayOnToggle;
            _pendingPrevious = null;
            return;
        }
        _source = ToggleSource.Pointer;
        var current = Keyboard.FocusedElement;
        var editorTarget = IsInPasswordEditor(current)
            ? current
            : GetTarget(_lastNonToggleFocus) is { } last && IsInPasswordEditor(last) ? last : null;
        if (editorTarget is not null)
        {
            _pendingPrevious = new WeakReference<IInputElement>(editorTarget);
            // Only suppress CheckBox focus stealing when transferring directly between the
            // masked and plaintext password editors (avoids an intermediate flicker/bounce).
            // For unrelated controls (e.g. NameBox), let WPF move focus away naturally.
            if (_toggle.Focusable)
            {
                _suppressedFocusable = true;
                _toggle.Focusable = false;
                _window.Dispatcher.BeginInvoke(RestoreToggleFocusable, DispatcherPriority.Input);
            }
        }
        else
        {
            _pendingPrevious = null;
        }
    }

    private void RestoreToggleFocusable()
    {
        if (!_suppressedFocusable)
            return;
        _suppressedFocusable = false;
        _toggle.Focusable = true;
    }

    private void Toggle_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Cancelled click (pointer dragged off before release): clear stale pointer state after
        // the input turn completes so a later unrelated toggle cannot consume it.
        if (_source is ToggleSource.Pointer or ToggleSource.StayOnToggle && !_toggle.IsMouseOver)
        {
            _window.Dispatcher.BeginInvoke(() =>
            {
                if (_source is ToggleSource.Pointer or ToggleSource.StayOnToggle)
                {
                    _source = ToggleSource.None;
                    _pendingPrevious = null;
                }
            }, DispatcherPriority.Input);
        }
    }

    private void Toggle_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            _source = ToggleSource.KeyboardSpace;
            _pendingPrevious = null;
        }
    }

    private void Window_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var newFocus = e.NewFocus;
        if (IsInToggle(newFocus))
        {
            _toggleFocused = true;
            if (_source != ToggleSource.Pointer && _source != ToggleSource.KeyboardSpace)
            {
                _focusedViaKeyboardNav = Environment.TickCount64 - _lastNavKeyTick <= NavKeyWindowMs;
                if (!_focusedViaKeyboardNav)
                {
                    var oldFocus = e.OldFocus;
                    var editorTarget = IsInPasswordEditor(oldFocus)
                        ? oldFocus
                        : GetTarget(_lastNonToggleFocus) is { } last && IsInPasswordEditor(last) ? last : null;
                    _pendingPrevious = editorTarget is not null
                        ? new WeakReference<IInputElement>(editorTarget)
                        : null;
                }
                else
                {
                    _pendingPrevious = null;
                }
            }
            return;
        }

        if (IsRestorableNonToggle(newFocus))
        {
            _lastNonToggleFocus = new WeakReference<IInputElement>(newFocus!);
            _pendingPrevious = null;
            _source = ToggleSource.None;
            _focusedViaKeyboardNav = false;
            _toggleFocused = false;
            _lastNavKeyTick = long.MinValue / 2;
        }
    }

    public (bool MaskedHadFocus, bool PlainHadFocus, IInputElement? RestoreTarget) Consume(
        bool liveMaskedHasFocus, bool livePlainHasFocus)
    {
        var source = _source;
        var viaNav = _focusedViaKeyboardNav;
        var pending = GetTarget(_pendingPrevious);

        _source = ToggleSource.None;
        _pendingPrevious = null;
        _focusedViaKeyboardNav = false;

        if (source is ToggleSource.KeyboardSpace or ToggleSource.StayOnToggle)
            return (false, false, null);

        if (liveMaskedHasFocus || livePlainHasFocus)
            return (liveMaskedHasFocus, livePlainHasFocus, null);

        if (source == ToggleSource.Pointer || ((_toggle.IsKeyboardFocusWithin || _toggleFocused) && !viaNav))
        {
            if (pending is null)
                return (false, false, null);
            if (IsInElement(pending, _masked))
                return (true, false, null);
            if (IsInElement(pending, _plain))
                return (false, true, null);
            return (false, false, null);
        }

        return (false, false, null);
    }

    public static void RestoreFocus(IInputElement target)
    {
        if (ReferenceEquals(Keyboard.FocusedElement, target))
            return;
        if (target is UIElement ui && (!ui.IsEnabled || !ui.IsVisible || !ui.Focusable))
            return;
        if (target is ContentElement ce && (!ce.IsEnabled || !ce.Focusable))
            return;
        _ = Keyboard.Focus(target);
    }

    private bool IsInPasswordEditor(IInputElement? element)
        => IsInElement(element, _masked) || IsInElement(element, _plain);

    private bool IsInToggle(IInputElement? element)
        => element is DependencyObject obj && IsDescendantOrSelf(obj, _toggle);

    private static bool IsInElement(IInputElement? element, DependencyObject container)
        => element is DependencyObject obj && IsDescendantOrSelf(obj, container);

    private bool IsRestorableNonToggle(IInputElement? element)
        => element is DependencyObject obj &&
           !IsDescendantOrSelf(obj, _toggle) &&
           IsDescendantOrSelf(obj, _window);

    private static IInputElement? GetTarget(WeakReference<IInputElement>? weak)
        => weak is not null && weak.TryGetTarget(out var target) ? target : null;

    private static bool IsDescendantOrSelf(DependencyObject node, DependencyObject ancestor)
    {
        var current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }
}
