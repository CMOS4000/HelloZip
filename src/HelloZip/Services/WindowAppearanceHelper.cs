using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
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
    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorInfoPrimary = 1;
    private const int MdtEffectiveDpi = 0;

    /// <summary>Minimum gap (DIPs) kept between a constrained dialog and the work area edges.</summary>
    public const double DialogWorkAreaMargin = 16;

    private static readonly ConcurrentDictionary<uint, nint> BackgroundBrushes = new();
    private static readonly ConditionalWeakTable<Window, WorkAreaConstraintState> WorkAreaConstraints = new();

    private sealed class WorkAreaConstraintState
    {
        public bool Attached;
        public bool CapHeight;
        public bool Applying;
        public bool DeclaredCaptured;
        public double DeclaredMinWidth;
        public double DeclaredMinHeight;
        public double DeclaredMaxWidth = double.PositiveInfinity;
        public double DeclaredMaxHeight = double.PositiveInfinity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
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

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdc, nint lprcMonitor, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>
    /// Current work areas of every connected monitor in WPF DIPs, primary display first.
    /// Used for restoring the main window placement before any HWND exists.
    /// </summary>
    public static IReadOnlyList<Rect> GetWorkAreasInDips()
    {
        var primary = new List<Rect>();
        var secondary = new List<Rect>();
        MonitorEnumProc callback = (monitor, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfoW(monitor, ref info))
            {
                var dpi = 96u;
                if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) != 0 || dpiX == 0)
                    dpi = 96;
                else
                    dpi = dpiX;
                var scale = dpi / 96.0;
                var area = new Rect(
                    info.rcWork.Left / scale,
                    info.rcWork.Top / scale,
                    (info.rcWork.Right - info.rcWork.Left) / scale,
                    (info.rcWork.Bottom - info.rcWork.Top) / scale);
                if ((info.dwFlags & MonitorInfoPrimary) != 0)
                    primary.Add(area);
                else
                    secondary.Add(area);
            }
            return true;
        };
        _ = EnumDisplayMonitors(0, 0, callback, 0);
        GC.KeepAlive(callback);
        var result = new List<Rect>(primary.Count + secondary.Count);
        result.AddRange(primary);
        result.AddRange(secondary);
        return result;
    }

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

    /// <summary>
    /// Keeps a dialog inside the work area of the monitor it is currently on, in DIPs. Only
    /// Min* and Max* are adjusted; the declared preferred Width/Height are never overwritten, so
    /// the window grows back to its intended size when it is moved from a small monitor back to
    /// a large one. The original Min*/Max* values are captured once and re-applied through
    /// <see cref="ComputeEffectiveLimits"/> on every SourceInitialized/Loaded/DpiChanged/
    /// LocationChanged, so moving between monitors (including same-DPI monitors with a different
    /// work area) always recomputes the limits for the current display.
    /// <paramref name="capHeight"/> additionally caps MaxHeight; pass it only for windows whose
    /// content scrolls or reflows so nothing is clipped. Before an HWND exists no guess is made
    /// from the primary monitor: SourceInitialized/Loaded apply the limits once the window is on
    /// its real monitor.
    /// </summary>
    public static void ConstrainToWorkArea(Window window, bool capHeight = false)
    {
        var state = WorkAreaConstraints.GetOrCreateValue(window);
        state.CapHeight |= capHeight;
        if (!state.DeclaredCaptured)
        {
            state.DeclaredMinWidth = window.MinWidth;
            state.DeclaredMinHeight = window.MinHeight;
            state.DeclaredMaxWidth = double.IsNaN(window.MaxWidth) ? double.PositiveInfinity : window.MaxWidth;
            state.DeclaredMaxHeight = double.IsNaN(window.MaxHeight) ? double.PositiveInfinity : window.MaxHeight;
            state.DeclaredCaptured = true;
        }
        if (!state.Attached)
        {
            state.Attached = true;
            window.SourceInitialized += (_, _) => ApplyWorkAreaConstraint(window, state);
            window.Loaded += (_, _) => ApplyWorkAreaConstraint(window, state);
            window.DpiChanged += (_, _) => ApplyWorkAreaConstraint(window, state);
            // Moving between monitors with the same DPI does not raise DpiChanged, so follow the
            // window position too; the current monitor's work area is recomputed each time.
            window.LocationChanged += (_, _) => ApplyWorkAreaConstraint(window, state);
        }
        // No handle yet: do not fall back to the primary monitor and permanently mask a dialog
        // that will actually open on another display. SourceInitialized/Loaded will apply it.
        if (new WindowInteropHelper(window).Handle != 0)
            ApplyWorkAreaConstraint(window, state);
    }

    /// <summary>
    /// Pure extent clamp used by <see cref="ConstrainToWorkArea"/>: never returns more than the
    /// work area minus the safety margin, and never a negative/zero extent.
    /// </summary>
    public static double LimitToWorkArea(double desiredExtent, double workAreaExtent, double margin = DialogWorkAreaMargin)
    {
        var available = Math.Max(1.0, workAreaExtent - 2 * Math.Max(0, margin));
        if (double.IsNaN(desiredExtent))
            return available;
        return Math.Min(desiredExtent, available);
    }

    /// <summary>
    /// Pure effective-constraint calculation used by <see cref="ConstrainToWorkArea"/>. Given the
    /// declared Min*/Max* and the current monitor's allowed extent, returns the values to assign
    /// to MinWidth/MinHeight/MaxWidth/MaxHeight. Min* are restored to their declared value when
    /// the allowed extent grows again; a declared Max* smaller than the allowed extent is kept.
    /// Width/Height (the preferred size) are intentionally not part of this calculation because
    /// they are never modified: Max* and Min* coerce the actual size and release the coercion
    /// again on a larger work area.
    /// </summary>
    public static (double MinWidth, double MinHeight, double MaxWidth, double MaxHeight) ComputeEffectiveLimits(
        double declaredMinWidth,
        double declaredMinHeight,
        double declaredMaxWidth,
        double declaredMaxHeight,
        double allowedWidth,
        double allowedHeight,
        bool capHeight)
    {
        var maxWidth = Math.Min(double.IsNaN(declaredMaxWidth) ? double.PositiveInfinity : declaredMaxWidth, allowedWidth);
        var maxHeight = capHeight
            ? Math.Min(double.IsNaN(declaredMaxHeight) ? double.PositiveInfinity : declaredMaxHeight, allowedHeight)
            : declaredMaxHeight;
        return (
            Math.Min(Math.Max(0, declaredMinWidth), allowedWidth),
            Math.Min(Math.Max(0, declaredMinHeight), allowedHeight),
            maxWidth,
            maxHeight);
    }

    private static void ApplyWorkAreaConstraint(Window window, WorkAreaConstraintState state)
    {
        if (state.Applying || !state.DeclaredCaptured)
            return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;
        var workArea = GetWorkAreaInDips(hwnd);
        if (workArea.Width <= 1 || workArea.Height <= 1)
            return;
        var allowedWidth = LimitToWorkArea(double.PositiveInfinity, workArea.Width);
        var allowedHeight = LimitToWorkArea(double.PositiveInfinity, workArea.Height);
        var limits = ComputeEffectiveLimits(
            state.DeclaredMinWidth, state.DeclaredMinHeight, state.DeclaredMaxWidth, state.DeclaredMaxHeight,
            allowedWidth, allowedHeight, state.CapHeight);
        state.Applying = true;
        try
        {
            if (window.MinWidth != limits.MinWidth)
                window.MinWidth = limits.MinWidth;
            if (window.MinHeight != limits.MinHeight)
                window.MinHeight = limits.MinHeight;
            if (window.MaxWidth != limits.MaxWidth)
                window.MaxWidth = limits.MaxWidth;
            if (state.CapHeight && window.MaxHeight != limits.MaxHeight)
                window.MaxHeight = limits.MaxHeight;
            // Never assign window.Width/Height here: they are the declared preferred size. Max*
            // and Min* coerce the actual size and release that coercion again on a larger monitor.
        }
        finally
        {
            state.Applying = false;
        }
    }

    /// <summary>
    /// Work area of the monitor nearest to the window's handle, converted from physical pixels
    /// to WPF device-independent units with that monitor's DPI. Falls back to the primary
    /// monitor's work area before a handle exists or if Win32 cannot report the monitor.
    /// </summary>
    private static Rect GetWorkAreaInDips(nint hwnd)
    {
        if (hwnd != 0)
        {
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != 0)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfoW(monitor, ref info))
                {
                    var dpi = GetDpiForWindow(hwnd);
                    var scale = dpi > 0 ? dpi / 96.0 : 1.0;
                    return new Rect(
                        info.rcWork.Left / scale,
                        info.rcWork.Top / scale,
                        (info.rcWork.Right - info.rcWork.Left) / scale,
                        (info.rcWork.Bottom - info.rcWork.Top) / scale);
                }
            }
        }
        // Do not guess from the primary monitor: an unknown work area means "leave the window
        // untouched until the next SourceInitialized/Loaded/LocationChanged/DpiChanged".
        return Rect.Empty;
    }
}
