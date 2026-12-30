using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace HelloZip.Services;

/// <summary>
/// Configures Windows 11 DWM visual polish (rounded corners, seamless light caption bar,
/// matching background color) and paints WM_ERASEBKGND with the matching brush so native
/// Windows open/close animations play smoothly without a stark white flash.
/// </summary>
public static class WindowAppearanceHelper
{
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_USE_IMMUTABLE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int DWMWCP_ROUND = 2;
    private const int WM_ERASEBKGND = 0x0014;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorInfoPrimary = 1;
    private const int MdtEffectiveDpi = 0;
    private const int WorkAreaRecomputeThrottleMs = 120;

    /// <summary>Minimum gap (DIPs) kept between a constrained dialog and the work area edges.</summary>
    public const double DialogWorkAreaMargin = 16;

    private static readonly ConcurrentDictionary<uint, nint> BackgroundBrushes = new();
    private static readonly ConditionalWeakTable<Window, ChromeState> ChromeStates = new();
    private static readonly ConditionalWeakTable<Window, WorkAreaConstraintState> WorkAreaConstraints = new();

    private sealed class ChromeState
    {
        public bool Dark;
        public bool SkipDwmOverride;
        public bool AppliedCustomColors;
        public bool Attached;
        public uint EraseBrushColorBgr;
        public nint EraseBrush;
        public HwndSource? Source;
        public HwndSourceHook? EraseHook;
    }

    private sealed class WorkAreaConstraintState
    {
        public bool Attached;
        public bool CapHeight;
        public bool EnforceMaxLimits = true;
        public bool InitialFitApplied;
        public bool Applying;
        public bool SkipPositionClamp;
        public bool DeclaredCaptured;
        public double DeclaredMinWidth;
        public double DeclaredMinHeight;
        public double DeclaredMaxWidth = double.PositiveInfinity;
        public double DeclaredMaxHeight = double.PositiveInfinity;
        public DispatcherTimer? RecomputeTimer;
        public EventHandler? DisplaySettingsHandler;
        public bool DisplaySettingsSubscribed;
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

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out RECT pvAttribute, int cbAttribute);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(uint colorRef);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint hwnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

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

    internal static uint ColorToColorRef(Color color)
        => (uint)(color.R | (color.G << 8) | (color.B << 16));

    public static void ApplyModernChrome(Window window, bool dark = false)
    {
        var state = ChromeStates.GetOrCreateValue(window);
        state.Dark = dark || ThemeService.CurrentIsDark;
        state.SkipDwmOverride = ThemeService.CurrentIsHighContrast;

        if (!state.Attached)
        {
            state.Attached = true;
            window.Closed += (_, _) =>
            {
                if (state.Source is not null && state.EraseHook is not null)
                    state.Source.RemoveHook(state.EraseHook);
                state.Source = null;
                state.EraseHook = null;
            };
        }

        if (new WindowInteropHelper(window).Handle != 0)
            ApplyChrome(window, state);
        else
            window.SourceInitialized += (_, _) => ApplyChrome(window, state);
    }

    public static void ReapplyChrome(Window window, bool dark = false, bool skipDwmOverride = false)
    {
        if (!ChromeStates.TryGetValue(window, out var state))
            return;
        state.Dark = dark;
        state.SkipDwmOverride = skipDwmOverride;
        ApplyChrome(window, state);
    }

    private static void ApplyChrome(Window window, ChromeState state)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;
        try
        {
            var hwndSource = state.Source ?? HwndSource.FromHwnd(hwnd);
            if (hwndSource is { IsDisposed: false })
                state.Source = hwndSource;
            else
                hwndSource = null;

            if (state.SkipDwmOverride)
            {
                // Under Windows High Contrast, let the OS own title bar, border and erase colors.
                state.EraseBrush = 0;
                state.EraseBrushColorBgr = 0;
                if (hwndSource?.CompositionTarget is { } hcTarget)
                    hcTarget.BackgroundColor = SystemColors.WindowColor;
                if (state.AppliedCustomColors)
                {
                    var resetDark = 0;
                    _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE, ref resetDark, sizeof(int));
                    var dwmDefault = unchecked((int)0xFFFFFFFF);
                    _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref dwmDefault, sizeof(int));
                    _ = DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref dwmDefault, sizeof(int));
                    state.AppliedCustomColors = false;
                }
                return;
            }

            state.AppliedCustomColors = true;
            var useDark = state.Dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE, ref useDark, sizeof(int));

            var corner = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            if (window.TryFindResource("WindowChromeCaptionColor") is Color captionColor)
            {
                var captionBgr = ColorToColorRef(captionColor);
                var caption = unchecked((int)captionBgr);
                _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));

                // Sync WPF's MIL/DirectX redirection surface clear color (defaults to black)
                // with the palette caption color on every theme application so opening or
                // resizing windows never flashes a black frame before the first visual commit.
                if (hwndSource?.CompositionTarget is { } target)
                    target.BackgroundColor = captionColor;

                // Paint the underlying client background with the exact chrome color so the
                // native Windows open animation and resize frames never flash stark white.
                if (state.EraseBrushColorBgr != captionBgr || state.EraseBrush == 0)
                {
                    state.EraseBrush = GetOrCreateBrush(captionBgr);
                    state.EraseBrushColorBgr = captionBgr;
                }
            }

            if (window.TryFindResource("WindowChromeTextColor") is Color textColor)
            {
                var text = unchecked((int)ColorToColorRef(textColor));
                _ = DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
            }

            if (state.EraseHook is null && state.EraseBrush != 0 && hwndSource is not null)
            {
                state.EraseHook = (nint h, int msg, nint wParam, nint lParam, ref bool handled) =>
                {
                    if (msg == WM_ERASEBKGND && wParam != 0 && state.EraseBrush != 0 && GetClientRect(h, out var rect))
                    {
                        _ = FillRect(wParam, in rect, state.EraseBrush);
                        handled = true;
                        return 1;
                    }
                    return 0;
                };
                hwndSource.AddHook(state.EraseHook);
            }
        }
        catch
        {
            // Non-fatal on older Windows 10 builds that ignore Win11 attributes.
        }
    }

    /// <summary>
    /// True when an existing window is safe to use as a dialog owner: it must be visible and not
    /// minimized (a minimized owner makes CenterOwner place dialogs at unstable/off-screen
    /// coordinates and its owned window can be hidden behind the taskbar).
    /// </summary>
    public static bool IsValidDialogOwner(bool isVisible, WindowState state)
        => isVisible && state != WindowState.Minimized;

    /// <summary>
    /// Attaches a dialog to a visible, non-minimized owner window, or promotes it to a
    /// standalone centered taskbar window when invoked headlessly (e.g. from Explorer context
    /// menus) or when the owner is minimized.
    /// </summary>
    public static void ApplyDialogOwner(Window dialog, Window? owner)
    {
        if (owner is { IsVisible: true } && IsValidDialogOwner(owner.IsVisible, owner.WindowState))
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
    /// Pure position clamp used by <see cref="ConstrainToWorkArea"/>: keeps the full window inside
    /// the work area minus the safety margin. When the window is larger than the allowed extent,
    /// the top-left corner is pinned to the margin so the title bar stays reachable.
    /// </summary>
    public static (double Left, double Top) ClampPositionToWorkArea(
        double left,
        double top,
        double width,
        double height,
        Rect workArea,
        double margin = DialogWorkAreaMargin)
    {
        if (workArea.Width <= 1 || workArea.Height <= 1 ||
            !double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(width) || !double.IsFinite(height))
            return (left, top);
        if (double.IsNaN(margin) || margin < 0 || !double.IsFinite(margin))
            margin = 0;
        var allowedWidth = Math.Max(1.0, workArea.Width - 2 * margin);
        var allowedHeight = Math.Max(1.0, workArea.Height - 2 * margin);
        var effectiveWidth = Math.Min(Math.Max(1.0, width), allowedWidth);
        var effectiveHeight = Math.Min(Math.Max(1.0, height), allowedHeight);
        var minLeft = workArea.Left + margin;
        var minTop = workArea.Top + margin;
        var maxLeft = Math.Max(minLeft, workArea.Right - margin - effectiveWidth);
        var maxTop = Math.Max(minTop, workArea.Bottom - margin - effectiveHeight);
        return (Math.Clamp(left, minLeft, maxLeft), Math.Clamp(top, minTop, maxTop));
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
    /// content scrolls or reflows so nothing is clipped. <paramref name="enforceMaxLimits"/> caps
    /// MaxWidth (and MaxHeight when <paramref name="capHeight"/> is true) and clamps position on
    /// open/display changes; pass <c>false</c> for resizable top-level windows such as
    /// <c>MainWindow</c> so Windows Snap, full-height resizing and edge alignment are never blocked
    /// by work-area margins. Position is never clamped during user-driven LocationChanged/
    /// DpiChanged moves. Before an HWND exists no guess is made from the primary monitor:
    /// SourceInitialized/Loaded apply the limits once the window is on its real monitor.
    /// </summary>
    /// <summary>
    /// Returns true when work-area MaxWidth/MaxHeight caps should be enforced continuously.
    /// Resizable windows with manual sizing (<see cref="ResizeMode.CanResize"/> /
    /// <see cref="ResizeMode.CanResizeWithGrip"/> and <see cref="SizeToContent.Manual"/>) must
    /// keep MaxWidth/MaxHeight uncapped: in Win32/WPF, capping them below the monitor work area
    /// breaks both Windows Snap and maximized placement (especially with a left/top taskbar,
    /// where the maximized window shifts behind the taskbar and leaves a gap on the opposite side).
    /// Non-resizable or SizeToContent dialogs keep the cap so dynamic bodies scroll instead of
    /// clipping their footer buttons off-screen.
    /// </summary>
    public static bool ShouldEnforceMaxWorkAreaLimits(
        ResizeMode resizeMode,
        SizeToContent sizeToContent,
        bool enforceMaxLimits)
        => enforceMaxLimits &&
           (resizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ||
            sizeToContent != SizeToContent.Manual);

    /// <summary>
    /// Pure one-shot initial fit for resizable windows. Returns <c>null</c> when the visual
    /// window bounds already fit comfortably within <paramref name="workArea"/> (no resize or move
    /// needed). Otherwise returns shrunk/clamped visual bounds inside <paramref name="workArea"/>
    /// minus <paramref name="margin"/> so the window opens fully reachable on small/high-DPI
    /// screens or non-bottom taskbars without capping MaxWidth/MaxHeight.
    /// </summary>
    public static Rect? ComputeInitialWindowFit(
        Rect visualBounds,
        Rect workArea,
        double margin = DialogWorkAreaMargin)
    {
        if (workArea.Width <= 1 || workArea.Height <= 1 ||
            !double.IsFinite(visualBounds.Left) || !double.IsFinite(visualBounds.Top) ||
            !double.IsFinite(visualBounds.Width) || !double.IsFinite(visualBounds.Height) ||
            visualBounds.Width <= 0 || visualBounds.Height <= 0)
            return null;
        if (double.IsNaN(margin) || margin < 0 || !double.IsFinite(margin))
            margin = 0;

        var allowedWidth = Math.Max(1.0, workArea.Width - 2 * margin);
        var allowedHeight = Math.Max(1.0, workArea.Height - 2 * margin);
        var tooWide = visualBounds.Width > allowedWidth + 0.5;
        var tooTall = visualBounds.Height > allowedHeight + 0.5;
        var outside = visualBounds.Left < workArea.Left - 0.5 ||
                      visualBounds.Top < workArea.Top - 0.5 ||
                      visualBounds.Right > workArea.Right + 0.5 ||
                      visualBounds.Bottom > workArea.Bottom + 0.5;
        if (!tooWide && !tooTall && !outside)
            return null;

        var targetWidth = Math.Min(visualBounds.Width, allowedWidth);
        var targetHeight = Math.Min(visualBounds.Height, allowedHeight);
        var (clampedLeft, clampedTop) = ClampPositionToWorkArea(
            visualBounds.Left, visualBounds.Top, targetWidth, targetHeight, workArea, margin);
        return new Rect(clampedLeft, clampedTop, targetWidth, targetHeight);
    }

    /// <summary>
    /// Opts a window (for example an off-screen automated test or screenshot preview) out of
    /// work-area position clamping and initial SetWindowPos relocation so it stays at its
    /// caller-supplied coordinates instead of jumping onto the visible desktop.
    /// </summary>
    internal static void SetSkipPositionClamp(Window window, bool skip)
    {
        var state = WorkAreaConstraints.GetOrCreateValue(window);
        state.SkipPositionClamp = skip;
    }

    public static void ConstrainToWorkArea(Window window, bool capHeight = false, bool enforceMaxLimits = true)
    {
        var effectiveEnforceMax = ShouldEnforceMaxWorkAreaLimits(
            window.ResizeMode, window.SizeToContent, enforceMaxLimits);
        var state = WorkAreaConstraints.GetOrCreateValue(window);
        state.CapHeight |= capHeight;
        if (!state.Attached)
            state.EnforceMaxLimits = effectiveEnforceMax;
        else
            state.EnforceMaxLimits &= effectiveEnforceMax;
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
            window.SourceInitialized += (_, _) => ApplyWorkAreaConstraint(window, state, clampPosition: state.EnforceMaxLimits && !state.SkipPositionClamp);
            window.Loaded += (_, _) =>
            {
                ApplyWorkAreaConstraint(window, state, clampPosition: state.EnforceMaxLimits && !state.SkipPositionClamp);
                if (!state.EnforceMaxLimits && !state.SkipPositionClamp)
                    FitInitialBoundsToWorkArea(window, state);
                SubscribeDisplaySettings(window, state);
            };
            // Moving between monitors with the same DPI does not raise DpiChanged, so follow the
            // window position too. LocationChanged/DpiChanged are debounced and only recompute
            // size limits (never Left/Top) so dragging to edges, across monitors, past desktop
            // borders or using Windows Snap never bounces back.
            window.DpiChanged += (_, _) => ScheduleWorkAreaConstraint(window, state);
            window.LocationChanged += (_, _) => ScheduleWorkAreaConstraint(window, state);
            window.Closed += (_, _) => DetachWorkAreaConstraint(state);
        }
        // No handle yet: do not fall back to the primary monitor and permanently mask a dialog
        // that will actually open on another display. SourceInitialized/Loaded will apply it.
        if (new WindowInteropHelper(window).Handle != 0)
            ApplyWorkAreaConstraint(window, state, clampPosition: state.EnforceMaxLimits && !state.SkipPositionClamp);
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

    private static void ScheduleWorkAreaConstraint(Window window, WorkAreaConstraintState state)
    {
        if (state.Applying)
            return;
        state.RecomputeTimer ??= CreateRecomputeTimer(window, state);
        state.RecomputeTimer.Stop();
        state.RecomputeTimer.Start();
    }

    private static DispatcherTimer CreateRecomputeTimer(Window window, WorkAreaConstraintState state)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(WorkAreaRecomputeThrottleMs),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ApplyWorkAreaConstraint(window, state, clampPosition: false);
        };
        return timer;
    }

    private static void SubscribeDisplaySettings(Window window, WorkAreaConstraintState state)
    {
        if (state.DisplaySettingsSubscribed)
            return;
        state.DisplaySettingsHandler = (_, _) =>
        {
            try
            {
                if (window.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished)
                    return;
                window.Dispatcher.BeginInvoke(
                    new Action(() => ApplyWorkAreaConstraint(window, state, clampPosition: state.EnforceMaxLimits && !state.SkipPositionClamp)),
                    DispatcherPriority.Normal);
            }
            catch
            {
                // The window may already be closing while the system event is dispatched.
            }
        };
        SystemEvents.DisplaySettingsChanged += state.DisplaySettingsHandler;
        state.DisplaySettingsSubscribed = true;
    }

    private static void DetachWorkAreaConstraint(WorkAreaConstraintState state)
    {
        if (state.RecomputeTimer is { } timer)
        {
            timer.Stop();
            state.RecomputeTimer = null;
        }
        if (state.DisplaySettingsSubscribed && state.DisplaySettingsHandler is { } handler)
        {
            try
            {
                SystemEvents.DisplaySettingsChanged -= handler;
            }
            catch
            {
                // Best effort; SystemEvents teardown may already be in progress at shutdown.
            }
            state.DisplaySettingsSubscribed = false;
            state.DisplaySettingsHandler = null;
        }
    }

    private static void ApplyWorkAreaConstraint(Window window, WorkAreaConstraintState state, bool clampPosition)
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
            if (state.EnforceMaxLimits)
            {
                if (window.MaxWidth != limits.MaxWidth)
                    window.MaxWidth = limits.MaxWidth;
                if (state.CapHeight && window.MaxHeight != limits.MaxHeight)
                    window.MaxHeight = limits.MaxHeight;
            }
            else
            {
                if (window.MaxWidth != state.DeclaredMaxWidth)
                    window.MaxWidth = state.DeclaredMaxWidth;
                if (window.MaxHeight != state.DeclaredMaxHeight)
                    window.MaxHeight = state.DeclaredMaxHeight;
            }
            // Never assign window.Width/Height here: they are the declared preferred size. Max*
            // and Min* coerce the actual size and release that coercion again on a larger monitor.
            // Position is clamped only on initial open / display-settings change for constrained
            // dialogs, never on LocationChanged/DpiChanged so user drags and Windows Snap are free.
            if (clampPosition && !state.SkipPositionClamp && window.WindowState == WindowState.Normal)
            {
                var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
                var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
                if (double.IsFinite(width) && width > 0 && double.IsFinite(height) && height > 0)
                {
                    var (clampedLeft, clampedTop) = ClampPositionToWorkArea(
                        window.Left, window.Top, width, height, workArea);
                    if (!NearlyEqual(window.Left, clampedLeft))
                        window.Left = clampedLeft;
                    if (!NearlyEqual(window.Top, clampedTop))
                        window.Top = clampedTop;
                }
            }
        }
        finally
        {
            state.Applying = false;
        }
    }

    private static bool NearlyEqual(double a, double b)
        => Math.Abs(a - b) < 0.01;

    /// <summary>
    /// Work area of the monitor nearest to the window's handle, converted from physical pixels
    /// to WPF device-independent units with that monitor's DPI. Falls back to the primary
    /// monitor's work area before a handle exists or if Win32 cannot report the monitor.
    /// </summary>
    private static void FitInitialBoundsToWorkArea(Window window, WorkAreaConstraintState state)
    {
        if (state.InitialFitApplied || state.Applying || state.SkipPositionClamp || window.WindowState != WindowState.Normal)
            return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == 0)
            return;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(monitor, ref info))
            return;
        if (!GetWindowRect(hwnd, out var windowRect))
            return;

        state.InitialFitApplied = true;
        var hasVisual = DwmGetWindowAttribute(
            hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var visualRect, Marshal.SizeOf<RECT>()) == 0;
        var frameRef = hasVisual ? visualRect : windowRect;

        var dpi = GetMonitorDpi(monitor, hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var workAreaPx = new Rect(
            info.rcWork.Left,
            info.rcWork.Top,
            info.rcWork.Right - info.rcWork.Left,
            info.rcWork.Bottom - info.rcWork.Top);
        var visualBoundsPx = new Rect(
            frameRef.Left,
            frameRef.Top,
            frameRef.Right - frameRef.Left,
            frameRef.Bottom - frameRef.Top);
        var fit = ComputeInitialWindowFit(visualBoundsPx, workAreaPx, DialogWorkAreaMargin * scale);
        if (fit is not { } target)
            return;

        var frameLeft = windowRect.Left - frameRef.Left;
        var frameTop = windowRect.Top - frameRef.Top;
        var frameRight = windowRect.Right - frameRef.Right;
        var frameBottom = windowRect.Bottom - frameRef.Bottom;
        var winX = (int)Math.Round(target.Left) + frameLeft;
        var winY = (int)Math.Round(target.Top) + frameTop;
        var winW = Math.Max(1, (int)Math.Round(target.Width) + (frameRight - frameLeft));
        var winH = Math.Max(1, (int)Math.Round(target.Height) + (frameBottom - frameTop));
        state.Applying = true;
        try
        {
            _ = SetWindowPos(hwnd, 0, winX, winY, winW, winH, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        finally
        {
            state.Applying = false;
        }
    }

    private static uint GetMonitorDpi(nint monitor, nint hwnd)
    {
        // Prefer the target monitor's effective DPI. GetDpiForWindow can still report
        // the old monitor's DPI when LocationChanged arrives before WM_DPICHANGED.
        if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
            return dpiX;
        var windowDpi = GetDpiForWindow(hwnd);
        return windowDpi > 0 ? windowDpi : 96u;
    }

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
                    var dpi = GetMonitorDpi(monitor, hwnd);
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
