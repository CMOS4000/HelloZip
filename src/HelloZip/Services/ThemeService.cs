using System.Windows;
using Microsoft.Win32;

namespace HelloZip.Services;

/// <summary>Effective visual palette active in the WPF application.</summary>
public enum ThemeVariant
{
    Light,
    Dark,
    HighContrast,
}

/// <summary>
/// Manages HelloZip runtime color theme selection (Follow System / Light / Dark / Windows High Contrast),
/// swaps the active <c>Palette.*.xaml</c> resource dictionary in place so every
/// <c>DynamicResource</c> updates immediately, and reapplies DWM window chrome (skipping custom
/// DWM color overrides whenever Windows High Contrast is active).
/// </summary>
public static class ThemeService
{
    public const uint ModeFollowSystem = 0;
    public const uint ModeLight = 1;
    public const uint ModeDark = 2;

    private const string LightPaletteSource = "/HelloZip;component/Themes/Palette.Light.xaml";
    private const string DarkPaletteSource = "/HelloZip;component/Themes/Palette.Dark.xaml";
    private const string HighContrastPaletteSource = "/HelloZip;component/Themes/Palette.HighContrast.xaml";
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static AppSession? _subscribedSession;
    private static bool _systemEventsSubscribed;
    private static ThemeVariant _currentVariant = ThemeVariant.Light;
    private static string _activePaletteSource = LightPaletteSource;

    /// <summary>Currently applied theme variant.</summary>
    public static ThemeVariant CurrentVariant => _currentVariant;

    /// <summary>True when the currently applied palette is the dark theme.</summary>
    public static bool CurrentIsDark => _currentVariant == ThemeVariant.Dark;

    /// <summary>True when Windows High Contrast mode overrides the app palette.</summary>
    public static bool CurrentIsHighContrast => _currentVariant == ThemeVariant.HighContrast;

    /// <summary>Raised after the active palette dictionary changes.</summary>
    public static event EventHandler? ThemeChanged;

    /// <summary>Pure dark-mode resolution for tests and runtime switching.</summary>
    public static bool ResolveIsDark(uint themeMode, bool systemPrefersDark) => themeMode switch
    {
        ModeLight => false,
        ModeDark => true,
        _ => systemPrefersDark,
    };

    /// <summary>Pure variant resolution: Windows High Contrast always takes precedence.</summary>
    public static ThemeVariant ResolveVariant(uint themeMode, bool systemPrefersDark, bool highContrast)
    {
        if (highContrast)
            return ThemeVariant.HighContrast;
        return ResolveIsDark(themeMode, systemPrefersDark) ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    /// <summary>DWM caption/text color overrides must be skipped while High Contrast is active.</summary>
    public static bool ShouldApplyDwmChromeColors(ThemeVariant variant)
        => variant != ThemeVariant.HighContrast;

    /// <summary>Reads Windows app theme preference (AppsUseLightTheme == 0 means dark).</summary>
    public static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int intValue)
                return intValue == 0;
        }
        catch
        {
            // Fall back to light mode when the registry key is unavailable.
        }
        return false;
    }

    public static void ApplyTheme(ResourceDictionary? appResources, uint themeMode)
    {
        var variant = ResolveVariant(themeMode, IsSystemDarkTheme(), SystemParameters.HighContrast);
        ApplyVariant(appResources, variant, forceReload: false);
    }

    internal static void ApplyVariant(ResourceDictionary? appResources, ThemeVariant variant, bool forceReload = false)
    {
        if (appResources is null)
            return;

        var targetSource = variant switch
        {
            ThemeVariant.Dark => DarkPaletteSource,
            ThemeVariant.HighContrast => HighContrastPaletteSource,
            _ => LightPaletteSource,
        };
        var currentDict = FindActivePaletteDictionary(appResources);
        var currentSource = currentDict?.Source?.OriginalString;
        var alreadyActive = !forceReload && currentSource is not null && IsSamePalette(currentSource, targetSource);

        if (!alreadyActive)
        {
            var nextDict = new ResourceDictionary { Source = new Uri(targetSource, UriKind.Relative) };
            var merged = appResources.MergedDictionaries;
            // Insert before removing the previous dictionary so no lookup ever sees a missing key.
            var insertIndex = currentDict is not null ? merged.IndexOf(currentDict) : 0;
            merged.Insert(insertIndex, nextDict);
            if (currentDict is not null)
                merged.Remove(currentDict);
        }

        var changed = !alreadyActive || _currentVariant != variant;
        _currentVariant = variant;
        _activePaletteSource = targetSource;

        if (!changed)
            return;

        var dark = variant == ThemeVariant.Dark;
        var skipDwmOverride = !ShouldApplyDwmChromeColors(variant);
        if (Application.Current is { } app)
        {
            foreach (Window window in app.Windows)
                WindowAppearanceHelper.ReapplyChrome(window, dark, skipDwmOverride);
        }
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SubscribeSystemEvents(AppSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _subscribedSession = session;
        if (_systemEventsSubscribed)
            return;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _systemEventsSubscribed = true;
    }

    public static void UnsubscribeSystemEvents()
    {
        _subscribedSession = null;
        if (!_systemEventsSubscribed)
            return;
        try
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
        catch
        {
            // Best effort during shutdown.
        }
        _systemEventsSubscribed = false;
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (
                UserPreferenceCategory.General or
                UserPreferenceCategory.Color or
                UserPreferenceCategory.Accessibility or
                UserPreferenceCategory.VisualStyle))
            return;
        var session = _subscribedSession;
        var app = Application.Current;
        if (session is null || app is null)
            return;
        // Always respond when High Contrast toggles or is active (even if ThemeMode is fixed).
        var hcActive = SystemParameters.HighContrast;
        if (!hcActive && _currentVariant != ThemeVariant.HighContrast && session.Settings.ThemeMode != ModeFollowSystem)
            return;
        try
        {
            if (app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
                return;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_subscribedSession is not { } live)
                    return;
                var next = ResolveVariant(live.Settings.ThemeMode, IsSystemDarkTheme(), SystemParameters.HighContrast);
                // Reload HighContrast dictionary when system HC theme colors change (e.g. Desert -> Aquatic).
                var forceReload = next == ThemeVariant.HighContrast && _currentVariant == ThemeVariant.HighContrast;
                ApplyVariant(app.Resources, next, forceReload);
            }));
        }
        catch
        {
            // Ignore shutdown races.
        }
    }

    private static ResourceDictionary? FindActivePaletteDictionary(ResourceDictionary appResources)
    {
        foreach (var dict in appResources.MergedDictionaries)
        {
            var src = dict.Source?.OriginalString;
            if (src is not null && src.Contains("Themes/Palette.", StringComparison.OrdinalIgnoreCase))
                return dict;
        }
        return null;
    }

    private static bool IsSamePalette(string a, string b)
    {
        static string Name(string s)
        {
            var idx = Math.Max(s.LastIndexOf('/'), s.LastIndexOf('\\'));
            return idx >= 0 ? s[(idx + 1)..] : s;
        }
        return string.Equals(Name(a), Name(b), StringComparison.OrdinalIgnoreCase);
    }

    internal static string ActivePaletteSource => _activePaletteSource;
}
