using System.Globalization;
using System.Xml;

namespace HelloZip.Core.Utilities;

public sealed record LocaleInfo(string Code, string DisplayName);

/// <summary>
/// Loads Windows .resw localization tables from Strings\{locale}\*.resw with
/// ordered fallback: selected -> language prefix -> en -> zh-Hans -> fallbackText.
/// </summary>
public sealed class ReswLocalizationStore
{
    public static IReadOnlyList<LocaleInfo> SelectableLocales { get; } =
    [
        new("", "跟随系统"),
        new("zh-Hans", "简体中文 (zh-Hans)"),
        new("en", "English (en)"),
    ];

    public static IReadOnlyList<LocaleInfo> SupportedLocales { get; } =
    [
        new("", "跟随系统"),
        new("zh-Hans", "简体中文 (zh-Hans)"),
        new("en", "English (en)"),
    ];

    private readonly string _stringsRoot;
    private readonly Dictionary<string, Dictionary<string, string>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, string>> _bareCache = new(StringComparer.OrdinalIgnoreCase);
    private string _activeLocale = "zh-Hans";

    public ReswLocalizationStore(string stringsRoot)
    {
        _stringsRoot = stringsRoot ?? string.Empty;
    }

    public string ActiveLocale => _activeLocale;

    public IReadOnlyList<string> DiscoverAvailableLocales()
    {
        if (string.IsNullOrEmpty(_stringsRoot) || !Directory.Exists(_stringsRoot))
            return [];
        return Directory.EnumerateDirectories(_stringsRoot)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Cast<string>()
            .ToList();
    }

    public void SetLocale(string? requested)
    {
        _activeLocale = ResolveLocaleCode(requested);
        // Load only the active locale eagerly; fallback locales (en / zh-Hans) load lazily on miss.
        EnsureLoaded(_activeLocale);
    }

    /// <summary>
    /// Resolves a requested locale to one of the two fully adapted UI locales: zh-Hans or en.
    /// Incomplete locales fall back to English (or Simplified Chinese when the OS UI is Chinese).
    /// </summary>
    public static string ResolveUiLocaleCode(string? requested)
    {
        var candidate = string.IsNullOrWhiteSpace(requested)
            ? CultureInfo.CurrentUICulture.Name
            : requested.Trim();
        return candidate.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : "en";
    }

    /// <summary>Returns bare resource keys and values loaded for the specified locale.</summary>
    public IReadOnlyDictionary<string, string> GetBareEntries(string locale)
    {
        lock (_cache)
        {
            if (_bareCache.TryGetValue(locale, out var cachedBare))
                return cachedBare;
            var table = EnsureLoaded(locale);
            var result = new Dictionary<string, string>(table.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in table)
            {
                if (!key.Contains('/'))
                    result[key] = value;
            }
            _bareCache[locale] = result;
            return result;
        }
    }

    /// <summary>A locale code is a single safe path segment: letters, digits and '-' only.</summary>
    private static bool IsSafeLocaleCode(string value)
    {
        if (value.Length == 0 || value.Length > 16)
            return false;
        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-')
                return false;
        }
        return true;
    }

    public string ResolveLocaleCode(string? requested)
    {
        var candidate = string.IsNullOrWhiteSpace(requested)
            ? CultureInfo.CurrentUICulture.Name
            : requested.Trim();
        if (!IsSafeLocaleCode(candidate))
            candidate = string.Empty;
        var available = DiscoverAvailableLocales();
        if (available.Count == 0)
            return string.IsNullOrWhiteSpace(candidate) ? "zh-Hans" : candidate;

        var exact = available.FirstOrDefault(l => string.Equals(l, candidate, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;

        if (candidate.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            var zh = available.FirstOrDefault(l => string.Equals(l, "zh-Hans", StringComparison.OrdinalIgnoreCase));
            if (zh is not null)
                return zh;
        }

        var dash = candidate.IndexOf('-');
        var prefix = dash > 0 ? candidate[..dash] : candidate;
        if (!string.IsNullOrEmpty(prefix))
        {
            var byPrefix = available.FirstOrDefault(l =>
                string.Equals(l, prefix, StringComparison.OrdinalIgnoreCase) ||
                l.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase));
            if (byPrefix is not null)
                return byPrefix;
        }

        return available.FirstOrDefault(l => string.Equals(l, "en", StringComparison.OrdinalIgnoreCase))
               ?? available.FirstOrDefault(l => string.Equals(l, "zh-Hans", StringComparison.OrdinalIgnoreCase))
               ?? available[0];
    }

    /// <summary>Looks up "{page}/{key}" (or "{key}" if already qualified), falling back to en -> zh-Hans -> fallback.</summary>
    public string Get(string resourceKey, string fallback)
    {
        if (TryGetFromLocale(_activeLocale, resourceKey, out var value))
            return value;
        if (!string.Equals(_activeLocale, "en", StringComparison.OrdinalIgnoreCase) &&
            TryGetFromLocale("en", resourceKey, out value))
            return value;
        if (!string.Equals(_activeLocale, "zh-Hans", StringComparison.OrdinalIgnoreCase) &&
            TryGetFromLocale("zh-Hans", resourceKey, out value))
            return value;
        return fallback;
    }

    private bool TryGetFromLocale(string locale, string resourceKey, out string value)
    {
        var table = EnsureLoaded(locale);
        if (table.TryGetValue(resourceKey, out value!) && !string.IsNullOrEmpty(value))
            return true;
        value = string.Empty;
        return false;
    }

    private Dictionary<string, string> EnsureLoaded(string locale)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(locale, out var cached))
                return cached;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Never combine an arbitrary locale string into a path: only single-segment
            // alphanumeric/hyphen codes under the strings root are allowed.
            var dir = IsSafeLocaleCode(locale) ? Path.Combine(_stringsRoot, locale) : string.Empty;
            if (dir.Length > 0 && Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.resw"))
                {
                    var pageName = Path.GetFileNameWithoutExtension(file);
                    ParseReswFile(file, pageName, map);
                }
            }
            _cache[locale] = map;
            return map;
        }
    }

    private static void ParseReswFile(string path, string pageName, Dictionary<string, string> target)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                IgnoreComments = true,
                IgnoreWhitespace = true,
                DtdProcessing = DtdProcessing.Prohibit,
            };
            using var reader = XmlReader.Create(path, settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || !string.Equals(reader.Name, "data", StringComparison.Ordinal))
                    continue;
                var name = reader.GetAttribute("name");
                if (string.IsNullOrWhiteSpace(name) || reader.IsEmptyElement)
                    continue;
                string? val = null;
                var depth = reader.Depth;
                while (reader.Read() && reader.Depth > depth)
                {
                    if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.Name, "value", StringComparison.Ordinal))
                    {
                        val = reader.ReadElementContentAsString();
                        break;
                    }
                }
                if (val is null)
                    continue;
                target[pageName + "/" + name] = val;
                target.TryAdd(name, val);
            }
        }
        catch
        {
            // Ignore malformed .resw files gracefully so fallback locales still work.
        }
    }
}
