using System.Globalization;
using System.IO;
using System.Windows;
using HelloZip.Core.Utilities;

namespace HelloZip.Services;

/// <summary>Application-level localization facade backed by Resources\Strings\{locale}\*.resw.</summary>
public sealed class LocalizationService
{
    public const string ResourcePrefix = "Loc.";

    private readonly ReswLocalizationStore _store;
    private ResourceDictionary? _localizationDictionary;

    public LocalizationService(string? baseDirectory = null)
        : this(baseDirectory, initialLocale: null, uiOnly: false)
    {
    }

    public LocalizationService(string? baseDirectory, string? initialLocale, bool uiOnly)
    {
        var root = Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "Resources", "Strings");
        _store = new ReswLocalizationStore(root);
        if (uiOnly)
            _store.SetLocale(ResolveUiLocale(initialLocale));
        else
            _store.SetLocale(initialLocale);
    }

    /// <summary>Active UI localization service registered into Application.Current.Resources.</summary>
    public static LocalizationService? Current { get; private set; }

    public string ActiveLocale => _store.ActiveLocale;

    public bool IsEnglish => string.Equals(_store.ActiveLocale, "en", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<LocaleInfo> SupportedLocales => ReswLocalizationStore.SupportedLocales;

    public IReadOnlyList<LocaleInfo> SelectableLocales => ReswLocalizationStore.SelectableLocales;

    public static string ResolveUiLocale(string? languageCode)
        => ReswLocalizationStore.ResolveUiLocaleCode(languageCode);

    public void Apply(string? languageCode) => _store.SetLocale(languageCode);

    /// <summary>Applies only a fully supported UI locale (zh-Hans or en).</summary>
    public void ApplyUi(string? languageCode) => _store.SetLocale(ResolveUiLocale(languageCode));

    public string Get(string resourceKey, string fallback) => _store.Get(resourceKey, fallback);

    public IReadOnlyDictionary<string, string> GetBareEntries(string locale) => _store.GetBareEntries(locale);

    /// <summary>
    /// Writes all localization keys into the WPF resource dictionary under "Loc.&lt;key&gt;" so
    /// XAML elements bound with {DynamicResource Loc.*} update instantly when the language changes.
    /// </summary>
    public void ApplyToResources(ResourceDictionary resources)
    {
        Current = this;
        var entries = new ResourceDictionary();
        foreach (var (key, value) in _store.GetBareEntries("zh-Hans"))
            entries[ResourcePrefix + key] = value;

        if (!string.Equals(_store.ActiveLocale, "zh-Hans", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (key, value) in _store.GetBareEntries(_store.ActiveLocale))
                entries[ResourcePrefix + key] = value;
        }

        if (_localizationDictionary is not null)
        {
            var index = resources.MergedDictionaries.IndexOf(_localizationDictionary);
            if (index >= 0)
            {
                resources.MergedDictionaries[index] = entries;
                _localizationDictionary = entries;
                return;
            }
        }
        resources.MergedDictionaries.Add(entries);
        _localizationDictionary = entries;
    }

    public static string T(string key, string fallback)
        => Current?.Get("HelloZip/" + key, fallback) ?? fallback;

    public static string F(string key, string fallback, params object[] args)
        => string.Format(CultureInfo.CurrentCulture, T(key, fallback), args);

    public static string StartupText(string zhHans, string en)
    {
        var locale = Current?.ActiveLocale ?? ResolveUiLocale(null);
        return string.Equals(locale, "zh-Hans", StringComparison.OrdinalIgnoreCase) ? zhHans : en;
    }
}
