using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace HelloZip.Services;

/// <summary>
/// Configures Windows 11 DWM visual polish (rounded corners, seamless light caption bar,
/// matching background color) and paints WM_ERASEBKGND with the matching brush so native
/// Windows open/close animations play smoothly without a stark white flash.
/// </summary>
public static class WindowAppearanceHelper
{
    private const int DWMWA_USE_IMMUTABLE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int DWMWCP_ROUND = 2;
    private const int WM_ERASEBKGND = 0x0014;

    private static readonly ConcurrentDictionary<uint, nint> BackgroundBrushes = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(uint colorRef);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint hdc, in RECT lprc, nint hbr);

    private static nint GetOrCreateBrush(uint bgrColor)
        => BackgroundBrushes.GetOrAdd(bgrColor, static color => CreateSolidBrush(color));

    public static void ApplyModernChrome(Window window, bool dark = false, uint captionColorBgr = 0x00F3F3F3)
    {
        HwndSource? hwndSource = null;
        HwndSourceHook? eraseHook = null;

        void Apply()
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == 0)
                return;
            try
            {
                var useDark = dark ? 1 : 0;
                _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE, ref useDark, sizeof(int));

                var corner = DWMWCP_ROUND;
                _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

                var caption = unchecked((int)captionColorBgr);
                _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));

                var text = dark ? 0x00FFFFFF : 0x001A1A1A;
                _ = DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));

                // Paint the underlying client background with the exact chrome color so the
                // native Windows open animation and resize frames never flash stark #FFFFFF.
                if (eraseHook is null)
                {
                    hwndSource = HwndSource.FromHwnd(hwnd);
                    if (hwndSource is not null)
                    {
                        var brush = GetOrCreateBrush(captionColorBgr);
                        if (brush != 0)
                        {
                            eraseHook = (nint h, int msg, nint wParam, nint lParam, ref bool handled) =>
                            {
                                if (msg == WM_ERASEBKGND && wParam != 0 && GetClientRect(h, out var rect))
                                {
                                    _ = FillRect(wParam, in rect, brush);
                                    handled = true;
                                    return 1;
                                }
                                return 0;
                            };
                            hwndSource.AddHook(eraseHook);
                        }
                    }
                }
            }
            catch
            {
                // Non-fatal on older Windows 10 builds that ignore Win11 attributes.
            }
        }

        window.Closed += (_, _) =>
        {
            if (hwndSource is not null && eraseHook is not null)
            {
                hwndSource.RemoveHook(eraseHook);
                hwndSource = null;
                eraseHook = null;
            }
        };

        if (new WindowInteropHelper(window).Handle != 0)
            Apply();
        else
            window.SourceInitialized += (_, _) => Apply();
    }

    /// <summary>
    /// Attaches a dialog to a visible owner window, or promotes it to a standalone
    /// centered taskbar window when invoked headlessly (e.g. from Explorer context menus).
    /// </summary>
    public static void ApplyDialogOwner(Window dialog, Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
            dialog.ShowInTaskbar = false;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.Owner = null;
            dialog.ShowInTaskbar = true;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }
}
