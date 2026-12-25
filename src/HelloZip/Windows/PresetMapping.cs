using System.Text.RegularExpressions;
using HelloZip.Core.Utilities;

namespace HelloZip.Windows;

/// <summary>
/// Result of inspecting a persisted CompressPreset.Parameters value. Generated options
/// (1.2.0 stored the whole options string there) also carry time tri-states; real raw
/// parameters have IsStructured=false and no time values.
/// </summary>
public sealed record LegacyStructuredOptions(
    bool IsStructured,
    string RawParameters,
    bool? StoreMTime,
    bool? StoreCTime,
    bool? StoreATime);

/// <summary>
/// Tolerant mapping between persisted preset combo labels (old versions/localized labels)
/// and the concrete values used by the create dialog. Pure helpers, no WPF dependency.
/// </summary>
public static class PresetMapping
{
    private static readonly string[] GeneratedOptionKeys = ["level", "method", "solid", "volume", "raw"];

    private static readonly Regex LeadingNumber = new(@"^\s*(\d+)", RegexOptions.Compiled);
    private static readonly Regex AnyNumber = new(@"\d+", RegexOptions.Compiled);
    private static readonly Regex SizePattern = new(@"^(\d+)([kmgt]?)(?:i?b)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Old NanaZip compress-dialog levels were persisted as localized display text without a
    // numeric prefix (Legacy.resw Resource4050..Resource4055) for the ten HelloZip locales.
    // Keep that data here instead of depending on the old source tree at runtime.
    private static readonly IReadOnlyDictionary<string, string> LevelAliases = CreateLevelAliases();

    private static IReadOnlyDictionary<string, string> CreateLevelAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string value, params string[] labels)
        {
            foreach (var label in labels)
                aliases[label] = value;
        }

        Add("0",
            "仅存储", "Store", "Speichern", "Αποθήκευση", "Raktár", "Nessuna", "Opslaan", "Bez kompresji", "Armazenar", "Ruaj");
        Add("1",
            "极速压缩", "最快压缩", "Fastest", "Schnellste", "Πολύ γρήγορη", "Leggyorsabb", "Velocissima", "Snelst", "Najszybsza", "Mais rápida", "Më i shpejti");
        Add("3",
            "快速压缩", "较快压缩", "Fast", "Schnell", "Γρήγορη", "Gyors", "Veloce", "Snel", "Szybka", "Rápida", "I shpejtë");
        Add("5",
            "标准压缩", "Normal", "Κανονική", "Normál", "Normale", "Normaal", "Normalna");
        Add("7",
            "最大压缩", "较高压缩", "Maximum", "Μέγιστη", "Legnagyobb", "Massima", "Maximaal", "Maksymalna", "Máximo", "Maksimal");
        Add("9",
            "极限压缩", "Ultra", "Απόλυτη");
        return aliases;
    }

    /// <summary>Trims whitespace and any leading '*' markers ("* LZMA2" -> "LZMA2").</summary>
    public static string NormalizeLabel(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        while (value.StartsWith('*'))
            value = value[1..].TrimStart();
        return value.Trim();
    }

    private static bool IsAutoLabel(string text)
        => text.Equals("自动", StringComparison.OrdinalIgnoreCase)
           || text.Equals("auto", StringComparison.OrdinalIgnoreCase)
           || text.Equals("default", StringComparison.OrdinalIgnoreCase)
           || text.Equals("默认", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 1.2.0 wrote the whole BuildOptions() string into CompressPreset.Parameters
    /// ("level=...;method=...;solid=..."). The field is now raw custom parameters only.
    /// </summary>
    public static bool LooksLikeGeneratedOptions(string? parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
            return false;
        var text = parameters!;
        foreach (var token in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = token.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = token[..equals].Trim();
            if (GeneratedOptionKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
                return true;
        }
        return GeneratedOptionKeys.Any(key => text.Contains(key + "=", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Parses a persisted Parameters value. Real raw parameters are returned trimmed with
    /// IsStructured=false. For a 1.2.0 generated options string, the raw= token is recovered
    /// (raw itself contains no ';', the options separator) together with any tm/tc/ta tokens.
    /// Missing tokens stay null so the dialog keeps its default (unspecified) behavior.
    /// </summary>
    public static LegacyStructuredOptions ParseLegacyStructuredOptions(string? parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
            return new LegacyStructuredOptions(false, string.Empty, null, null, null);
        var text = parameters!;
        if (!LooksLikeGeneratedOptions(text))
            return new LegacyStructuredOptions(false, text.Trim(), null, null, null);

        var raw = string.Empty;
        bool? storeMTime = null;
        bool? storeCTime = null;
        bool? storeATime = null;
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
                continue;
            var key = part[..equals].Trim();
            var value = part[(equals + 1)..].Trim();
            if (key.Equals("raw", StringComparison.OrdinalIgnoreCase))
                raw = value;
            else if (key.Equals("tm", StringComparison.OrdinalIgnoreCase))
                storeMTime = ParseTriState(value);
            else if (key.Equals("tc", StringComparison.OrdinalIgnoreCase))
                storeCTime = ParseTriState(value);
            else if (key.Equals("ta", StringComparison.OrdinalIgnoreCase))
                storeATime = ParseTriState(value);
        }
        return new LegacyStructuredOptions(true, raw, storeMTime, storeCTime, storeATime);
    }

    private static bool? ParseTriState(string value)
    {
        if (value.Equals("1", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("yes", StringComparison.OrdinalIgnoreCase))
            return true;
        if (value.Equals("0", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        return null;
    }

    /// <summary>Returns the raw custom parameters to restore (empty when generated without raw=).</summary>
    public static string ResolveCustomParameters(string? parameters)
        => ParseLegacyStructuredOptions(parameters).RawParameters;

    /// <summary>New 24-field presets carry explicit tri-states; they win over values parsed from old Parameters.</summary>
    public static bool? PreferExplicitTriState(bool? explicitValue, bool? legacyValue)
        => explicitValue ?? legacyValue;

    public static string? NormalizeFormat(string? raw)
    {
        var text = ArchiveOptionBuilder.NormalizeFormatKey(NormalizeLabel(raw));
        return ArchiveOptionBuilder.GetFormatInfo(text)?.Name;
    }

    /// <summary>Maps an unsupported numeric level to the nearest selectable level (0,1,3,5,7,9).</summary>
    public static string MapNumericLevel(int level) => level switch
    {
        <= 0 => "0",
        1 => "1",
        <= 3 => "3",
        <= 5 => "5",
        <= 7 => "7",
        _ => "9",
    };

    /// <summary>True when the persisted volume label can be represented by the dialog's volume choices.</summary>
    public static bool IsVolumeSupported(string? rawVolume, IEnumerable<Choice> choices)
    {
        var volume = NormalizeVolume(rawVolume);
        return volume is not null &&
               choices.Any(choice => string.Equals(choice.Value, volume, StringComparison.OrdinalIgnoreCase));
    }

    public static string? MatchMethod(string? raw, IEnumerable<Choice> choices)
    {
        var text = NormalizeLabel(raw);
        if (text.Length == 0)
            return null;
        foreach (var choice in choices)
        {
            if (string.Equals(choice.Value, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeLabel(choice.Label), text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(choice.Label, text, StringComparison.OrdinalIgnoreCase))
            {
                return choice.Value;
            }
        }
        // Tolerate decorated old labels such as "LZMA2（推荐）" / "Copy（仅打包）".
        return choices
            .Where(choice => choice.Value.Length > 0 &&
                             (text.StartsWith(choice.Value, StringComparison.OrdinalIgnoreCase)
                              || NormalizeLabel(choice.Label).StartsWith(text, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(choice => choice.Value.Length)
            .Select(choice => choice.Value)
            .FirstOrDefault();
    }

    public static string? MatchLevel(string? raw, IEnumerable<Choice> choices)
    {
        var text = NormalizeLabel(raw);
        if (text.Length == 0)
            return null;
        var list = choices as IList<Choice> ?? choices.ToList();
        var exact = list.FirstOrDefault(choice =>
            string.Equals(choice.Value, text, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(NormalizeLabel(choice.Label), text, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact.Value;

        if (LevelAliases.TryGetValue(text, out var aliased))
            return list.FirstOrDefault(choice => choice.Value == aliased)?.Value;

        var leading = LeadingNumber.Match(text);
        if (leading.Success && TryMapNumericLevel(leading.Groups[1].Value, list, out var mapped))
            return mapped;

        // Labels differ between versions ("5 - Normal" vs "5 - 标准压缩"): fall back to containment.
        var contained = list.FirstOrDefault(choice =>
            NormalizeLabel(choice.Label).Contains(text, StringComparison.OrdinalIgnoreCase) ||
            text.Contains(NormalizeLabel(choice.Label), StringComparison.OrdinalIgnoreCase));
        if (contained is not null)
            return contained.Value;

        // Old Zstd/high levels can be numeric values above the dialog's 0..9 choices (for example 12).
        var anyNumber = AnyNumber.Match(text);
        return anyNumber.Success && TryMapNumericLevel(anyNumber.Value, list, out var mappedAny) ? mappedAny : null;
    }

    private static bool TryMapNumericLevel(string digits, IList<Choice> choices, out string value)
    {
        value = string.Empty;
        if (!int.TryParse(digits, out var numeric))
            return false;
        // Prefer exact or nearest numeric choice present in the active combo (so ZSTD 12/19/22,
        // Brotli 11, LZ4 12, LZ5 15 are preserved instead of clamping down to 9).
        var available = new List<(int Numeric, string Value)>();
        foreach (var choice in choices)
        {
            if (int.TryParse(choice.Value, out var cv))
                available.Add((cv, choice.Value));
        }
        if (available.Count > 0)
        {
            var exact = available.FirstOrDefault(a => a.Numeric == numeric);
            if (exact.Value is not null)
            {
                value = exact.Value;
                return true;
            }
            var hasExtended = available.Any(a => a.Numeric > 9);
            if (!hasExtended)
            {
                var mapped = MapNumericLevel(numeric);
                if (choices.Any(choice => choice.Value == mapped))
                {
                    value = mapped;
                    return true;
                }
            }
            var nearest = available
                .OrderBy(a => Math.Abs(a.Numeric - numeric))
                .ThenBy(a => a.Numeric)
                .First();
            value = nearest.Value;
            return true;
        }
        var fallback = MapNumericLevel(numeric);
        if (!choices.Any(choice => choice.Value == fallback))
            return false;
        value = fallback;
        return true;
    }

    private static bool TryNormalizeSize(string text, out string value)
    {
        var compact = text.Replace(" ", string.Empty).Replace("\u00A0", string.Empty);
        var match = SizePattern.Match(compact);
        if (!match.Success)
        {
            value = string.Empty;
            return false;
        }
        var unit = match.Groups[2].Value.ToLowerInvariant();
        if (unit.Length == 0)
            unit = "m";
        value = match.Groups[1].Value + unit;
        return true;
    }

    /// <summary>"16 MB" -> "16m"; "* 自动"/"自动"/unparseable -> "" (auto).</summary>
    public static string NormalizeDictionary(string? raw)
    {
        var text = NormalizeLabel(raw);
        if (text.Length == 0 || IsAutoLabel(text))
            return string.Empty;
        return TryNormalizeSize(text, out var size) ? size : string.Empty;
    }

    /// <summary>"* 32" -> "32"; "自动"/"*"/no digits -> "".</summary>
    public static string NormalizeThreads(string? raw)
    {
        var text = NormalizeLabel(raw);
        if (text.Length == 0 || IsAutoLabel(text) || text.Contains("自动", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var match = AnyNumber.Match(text);
        return match.Success ? match.Value : string.Empty;
    }

    /// <summary>"AES-256" -> "AES256"; "AES-192" -> "AES192"; "AES-128" -> "AES128"; "ZipCrypto" stays "ZipCrypto".</summary>
    public static string NormalizeEncryption(string? raw, string format)
    {
        if (!string.Equals(format, "zip", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var text = NormalizeLabel(raw);
        if (text.Length == 0 || IsAutoLabel(text))
            return "AES256";
        var compact = new string(text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (compact.StartsWith("zipcrypto", StringComparison.Ordinal))
            return "ZipCrypto";
        if (compact.StartsWith("aes192", StringComparison.Ordinal))
            return "AES192";
        if (compact.StartsWith("aes128", StringComparison.Ordinal))
            return "AES128";
        return "AES256";
    }

    /// <summary>Maps "Solid"/"Non-solid"/"on"/"off"/localized labels to the combo values "1"/"0".</summary>
    public static string? NormalizeSolid(string? raw)
    {
        var text = NormalizeLabel(raw);
        if (text.Length == 0)
            return null;
        var lower = text.ToLowerInvariant();
        if (lower is "0" or "off" or "false" or "no")
            return "0";
        if (lower is "1" or "on" or "true" or "yes")
            return "1";
        if (text.Contains("非固实") || text.Contains("不固实") || text.Contains("非")
            || lower.Contains("non") || lower.Contains("not") || lower.Contains("off") || lower.Contains("false"))
            return "0";
        if (text.Contains("固实") || lower.Contains("solid") || lower.Contains("on"))
            return "1";
        return null;
    }

    /// <summary>Word size (fb=) is one of 16/32/64/128/256; anything else falls back to automatic.</summary>
    public static string NormalizeWordSize(string? raw)
    {
        var text = NormalizeLabel(raw);
        if (text.Length == 0 || IsAutoLabel(text)
            || text.Contains("自动", StringComparison.OrdinalIgnoreCase)
            || text.Contains("auto", StringComparison.OrdinalIgnoreCase)
            || text.Contains("默认", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var match = AnyNumber.Match(text);
        if (!match.Success)
            return string.Empty;
        return match.Value is "16" or "32" or "64" or "128" or "256" ? match.Value : string.Empty;
    }

    /// <summary>"100 MB" -> "100m", "1 GB" -> "1g", "不分卷"/auto -> "". Null when unparseable.</summary>
    public static string? NormalizeVolume(string? raw)
    {
        var text = NormalizeLabel(raw);
        if (text.Length == 0 || IsAutoLabel(text) || text.Equals("不分卷", StringComparison.OrdinalIgnoreCase)
            || text.Equals("无", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return TryNormalizeSize(text, out var size) ? size : null;
    }
}
