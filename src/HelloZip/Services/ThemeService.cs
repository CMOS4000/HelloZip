using System.Windows;
using Microsoft.Win32;

namespace HelloZip.Services;

/// <summary>
/// Manages HelloZip runtime color theme selection (Follow System / Light / Dark),
/// swaps the active <c>Palette.*.xaml</c> resource dictionary in place so every
/// <c>DynamicResource</c> updates immediately, and reapplies DWM window chrome.
/// </summary>
public static class ThemeService
{
    public const uint ModeFollowSystem = 0;
    public const uint ModeLight = 1;
    public const uint ModeDark = 2;

    private const string LightPaletteSource = "/HelloZip;component/Themes/Palette.Light.xaml";
    private const string DarkPaletteSource = "/HelloZip;component/Themes/Palette.Dark.xaml";
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static AppSession? _subscribedSession;
    private static bool _systemEventsSubscribed;
    private static bool _currentIsDark;
    private static string _activePaletteSource = "Themes/Palette.Light.xaml";

    /// <summary>True when the currently applied palette is the dark theme.</summary>
    public static bool CurrentIsDark => _currentIsDark;

    /// <summary>Raised after the active palette dictionary changes.</summary>
    public static event EventHandler? ThemeChanged;

    /// <summary>Pure theme resolution for tests and runtime switching.</summary>
    public static bool ResolveIsDark(uint themeMode, bool systemPrefersDark) => themeMode switch
    {
        ModeLight => false,
        ModeDark => true,
        _ => systemPrefersDark,
    };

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
        if (appResources is null)
            return;

        var dark = ResolveIsDark(themeMode, IsSystemDarkTheme());
        var targetSource = dark ? DarkPaletteSource : LightPaletteSource;
        var currentDict = FindActivePaletteDictionary(appResources);
        var currentSource = currentDict?.Source?.OriginalString;
        var alreadyActive = currentSource is not null && IsSamePalette(currentSource, targetSource);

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

        var changed = !alreadyActive || _currentIsDark != dark;
        _currentIsDark = dark;
        _activePaletteSource = targetSource;

        if (!changed)
            return;

        if (Application.Current is { } app)
        {
            foreach (Window window in app.Windows)
                WindowAppearanceHelper.ReapplyChrome(window, dark);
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
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color))
            return;
        var session = _subscribedSession;
        var app = Application.Current;
        if (session is null || app is null)
            return;
        if (session.Settings.ThemeMode != ModeFollowSystem)
            return;
        try
        {
            if (app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
                return;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_subscribedSession is { } live && live.Settings.ThemeMode == ModeFollowSystem)
                    ApplyTheme(app.Resources, live.Settings.ThemeMode);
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
