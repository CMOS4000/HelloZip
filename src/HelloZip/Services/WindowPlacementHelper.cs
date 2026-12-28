using System.Windows;

namespace HelloZip.Services;

/// <summary>
/// Restored outer bounds of the main window in WPF device-independent units. Width/Height are
/// always positive after a successful resolve; IsMaximized records the saved window state and
/// applies only after the normal bounds have been validated and clamped.
/// </summary>
public readonly record struct WindowBounds(
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsMaximized);

/// <summary>
/// Pure placement restore/clamp logic for the main window. All coordinates are in the same DIP
/// coordinate space as the supplied work areas, so multi-monitor, unplugged-display and
/// resolution/DPI changes can be unit-tested without creating a visible window.
/// </summary>
public static class WindowPlacementHelper
{
    public const double DefaultWidth = 900;
    public const double DefaultHeight = 570;
    public const double MinimumWidth = 760;
    public const double MinimumHeight = 500;
    public const double WorkAreaMargin = WindowAppearanceHelper.DialogWorkAreaMargin;

    /// <summary>True when the saved placement has a finite position and a positive finite size.</summary>
    public static bool HasSavedPlacement(double left, double top, double width, double height)
        => double.IsFinite(left) && double.IsFinite(top) &&
           double.IsFinite(width) && double.IsFinite(height) &&
           width > 0 && height > 0;

    /// <summary>
    /// True when closing should persist the window placement. Hidden/headless/test windows and
    /// minimized windows have no meaningful restore bounds, so the previous placement is kept.
    /// </summary>
    public static bool ShouldPersistPlacement(bool testUiMode, bool isVisible, WindowState windowState)
        => !testUiMode && isVisible && windowState != WindowState.Minimized;

    /// <summary>
    /// Resolves the saved main-window placement against the currently available work areas.
    /// A saved window keeps its size/maximized state when possible, is clamped into the work area
    /// with the largest overlap (or the nearest work area after a secondary display was removed),
    /// and never leaves any part of the title bar or window outside the visible work area.
    /// Without a valid saved placement the default size is centered on the primary work area.
    /// </summary>
    public static WindowBounds Resolve(
        double savedLeft,
        double savedTop,
        double savedWidth,
        double savedHeight,
        bool savedMaximized,
        IReadOnlyList<Rect> workAreas,
        double preferredWidth = DefaultWidth,
        double preferredHeight = DefaultHeight,
        double minimumWidth = MinimumWidth,
        double minimumHeight = MinimumHeight,
        double margin = WorkAreaMargin)
    {
        if (margin < 0 || !double.IsFinite(margin))
            margin = 0;
        var hasSaved = HasSavedPlacement(savedLeft, savedTop, savedWidth, savedHeight);
        if (workAreas is null || workAreas.Count == 0)
        {
            return hasSaved
                ? new WindowBounds(savedLeft, savedTop, savedWidth, savedHeight, savedMaximized)
                : new WindowBounds(0, 0, SanitizeExtent(preferredWidth, DefaultWidth), SanitizeExtent(preferredHeight, DefaultHeight), false);
        }

        var target = hasSaved
            ? SelectWorkArea(new Rect(savedLeft, savedTop, savedWidth, savedHeight), workAreas)
            : workAreas[0];
        var allowedWidth = Math.Max(1.0, target.Width - 2 * margin);
        var allowedHeight = Math.Max(1.0, target.Height - 2 * margin);
        var effectiveMinWidth = Math.Min(Math.Max(0, minimumWidth), allowedWidth);
        var effectiveMinHeight = Math.Min(Math.Max(0, minimumHeight), allowedHeight);

        double width;
        double height;
        double left;
        double top;
        if (hasSaved)
        {
            width = Math.Clamp(savedWidth, effectiveMinWidth, allowedWidth);
            height = Math.Clamp(savedHeight, effectiveMinHeight, allowedHeight);
            left = savedLeft;
            top = savedTop;
        }
        else
        {
            width = Math.Clamp(SanitizeExtent(preferredWidth, DefaultWidth), effectiveMinWidth, allowedWidth);
            height = Math.Clamp(SanitizeExtent(preferredHeight, DefaultHeight), effectiveMinHeight, allowedHeight);
            left = target.Left + (target.Width - width) / 2;
            top = target.Top + (target.Height - height) / 2;
        }

        var minLeft = target.Left + margin;
        var minTop = target.Top + margin;
        var maxLeft = Math.Max(minLeft, target.Right - margin - width);
        var maxTop = Math.Max(minTop, target.Bottom - margin - height);
        left = Math.Clamp(left, minLeft, maxLeft);
        top = Math.Clamp(top, minTop, maxTop);
        return new WindowBounds(left, top, width, height, hasSaved && savedMaximized);
    }

    private static double SanitizeExtent(double value, double fallback)
        => double.IsFinite(value) && value > 0 ? value : fallback;

    private static Rect SelectWorkArea(Rect saved, IReadOnlyList<Rect> workAreas)
    {
        var best = workAreas[0];
        var bestIntersection = 0.0;
        foreach (var area in workAreas)
        {
            var overlap = Rect.Intersect(saved, area);
            var areaValue = overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
            if (areaValue > bestIntersection)
            {
                bestIntersection = areaValue;
                best = area;
            }
        }
        if (bestIntersection > 0)
            return best;

        // The saved display was unplugged or moved: use the geometrically nearest remaining
        // work area so the clamped window stays reachable on a connected display.
        var bestDistance = double.PositiveInfinity;
        foreach (var area in workAreas)
        {
            var dx = AxisDistance(saved.Left, saved.Right, area.Left, area.Right);
            var dy = AxisDistance(saved.Top, saved.Bottom, area.Top, area.Bottom);
            var distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = area;
            }
        }
        return best;
    }

    private static double AxisDistance(double aStart, double aEnd, double bStart, double bEnd)
    {
        if (aEnd < bStart)
            return bStart - aEnd;
        if (bEnd < aStart)
            return aStart - bEnd;
        return 0;
    }
}
