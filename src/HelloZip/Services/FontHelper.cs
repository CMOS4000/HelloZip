using System.Windows;
using System.Windows.Media;

namespace HelloZip.Services;

public sealed record ResolvedFont(
    FontFamily Family,
    FontWeight Weight,
    string DisplayName,
    double GlyphLiftDip,
    string FamilyName,
    IReadOnlyList<string> FallbackFamilies);
public sealed record FontWeightChoice(string Label, FontWeight Weight, string Suffix)
{
    // ComboBox 的自定义项模板直接显示 Content 时会回退到 ToString()；
    // 始终返回面向用户的简短字重名，而不是 record 的调试字符串。
    public override string ToString() => Label;
}

/// <summary>
/// Resolves GDI/WinUI font names (including localized names with weight suffixes
/// such as "鸿蒙黑体 SemiBold" or "Segoe UI Semibold") to WPF FontFamily + FontWeight,
/// computes vertical-center alignment compensation, and builds explicit CJK fallback chains.
/// </summary>
public static class FontHelper
{
    /// <summary>
    /// Explicit UI fallback order after the user-selected primary family. It starts
    /// with the modern Simplified Chinese UI fonts shipped with Windows (YaHei UI,
    /// YaHei, Noto Sans SC), then progressively more conservative CJK fallbacks.
    /// Missing families are skipped when building the composite WPF FontFamily.
    /// </summary>
    public static readonly IReadOnlyList<string> UiFallbackCandidates =
    [
        "Microsoft YaHei UI",   // Windows 10/11 zh-CN UI 默认黑体
        "Microsoft YaHei",      // 广泛存在的微软雅黑
        "Noto Sans SC",         // Windows 11 / 常见可安装的思源黑体简体
        "Noto Sans CJK SC",     // 其他 Noto CJK 发行版本可能使用的家族名
        "Source Han Sans SC",   // Adobe 思源黑体命名（若已安装）
        "DengXian",             // 等线：中文 Windows 10/11 自带
        "SimSun",               // 宋体：最保守的中文保底字体
        "NSimSun",              // 新宋体
        "Microsoft JhengHei UI",// 繁体中文覆盖补充
        "Microsoft JhengHei",
        "Noto Sans TC",
        "Noto Sans CJK TC",
        "Yu Gothic UI",         // 日文假名/汉字覆盖补充
        "Segoe UI Emoji",       // Emoji 符号补充
        "Segoe UI",             // 最终拉丁/符号保底
    ];

    private static readonly (string Suffix, FontWeight Weight)[] WeightSuffixes =
    [
        (" ExtraLight", FontWeights.ExtraLight),
        (" UltraLight", FontWeights.UltraLight),
        (" SemiLight", FontWeight.FromOpenTypeWeight(350)),
        (" SemiBold", FontWeights.SemiBold),
        (" DemiBold", FontWeights.DemiBold),
        (" ExtraBold", FontWeights.ExtraBold),
        (" UltraBold", FontWeights.UltraBold),
        (" Regular", FontWeights.Normal),
        (" Medium", FontWeights.Medium),
        (" Light", FontWeights.Light),
        (" Heavy", FontWeights.Heavy),
        (" Black", FontWeights.Black),
        (" Bold", FontWeights.Bold),
        (" Thin", FontWeights.Thin),
    ];

    public static IReadOnlyList<FontWeightChoice> EnumerateWeights(string? rawFamilyName)
    {
        var resolved = Resolve(rawFamilyName, 13.333);
        // Inspect the primary family's real typefaces, not the composite fallback list.
        var primaryFamily = FindSystemFamily(resolved.FamilyName) ?? resolved.Family;
        var map = new SortedDictionary<int, FontWeightChoice>();
        foreach (var typeface in primaryFamily.FamilyTypefaces)
        {
            if (typeface.Style != FontStyles.Normal || typeface.Stretch != FontStretches.Normal)
                continue;
            var code = typeface.Weight.ToOpenTypeWeight();
            if (map.ContainsKey(code))
                continue;
            map[code] = new FontWeightChoice(WeightLabel(code), typeface.Weight, WeightSuffix(code));
        }
        if (map.Count == 0)
            map[400] = new FontWeightChoice("Regular", FontWeights.Normal, "");

        // 字体文件里常有多个数值接近、同属一档的字重（例如 173 与 247 都显示为
        // ExtraLight）。下拉框只保留每个简洁名称一项，并选取最接近该档标准值
        // （100/200/…/900）的实际字重，避免同一名称重复出现。
        var unique = new Dictionary<string, (int Code, FontWeightChoice Choice)>(StringComparer.Ordinal);
        foreach (var (code, choice) in map)
        {
            var label = choice.Label;
            if (!unique.TryGetValue(label, out var existing) ||
                Math.Abs(code - CanonicalWeight(label)) < Math.Abs(existing.Code - CanonicalWeight(label)))
            {
                unique[label] = (code, choice);
            }
        }
        return unique.Values
            .OrderBy(item => item.Code)
            .Select(item => item.Choice)
            .ToList();
    }

    private static int CanonicalWeight(string label) => label switch
    {
        "Thin" => 100,
        "ExtraLight" => 200,
        "Light" => 300,
        "SemiLight" => 350,
        "Regular" => 400,
        "Medium" => 500,
        "SemiBold" => 600,
        "Bold" => 700,
        "ExtraBold" => 800,
        "Black" => 900,
        _ => 400,
    };

    public static string FormatFamilyWithWeight(string familyName, FontWeight weight)
    {
        var clean = StripWeightSuffix((familyName ?? "Segoe UI").Trim());
        var suffix = WeightSuffix(weight.ToOpenTypeWeight());
        if (string.IsNullOrEmpty(suffix))
            return clean;
        var candidate = clean + " " + suffix;
        // Preserve registry 32-char compatibility if a very long name + suffix overflows.
        return candidate.Length < 32 ? candidate : clean;
    }

    public static string StripWeightSuffix(string rawName)
    {
        var baseName = rawName;
        foreach (var (suffix, _) in WeightSuffixes)
        {
            if (baseName.Length > suffix.Length &&
                baseName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return baseName[..^suffix.Length].TrimEnd();
            }
        }
        return baseName;
    }

    private static string WeightLabel(int openTypeWeight) => openTypeWeight switch
    {
        <= 150 => "Thin",
        <= 250 => "ExtraLight",
        <= 325 => "Light",
        <= 375 => "SemiLight",
        <= 450 => "Regular",
        <= 550 => "Medium",
        <= 650 => "SemiBold",
        <= 750 => "Bold",
        <= 850 => "ExtraBold",
        _ => "Black",
    };

    private static string WeightSuffix(int openTypeWeight) => openTypeWeight switch
    {
        <= 150 => "Thin",
        <= 250 => "ExtraLight",
        <= 325 => "Light",
        <= 375 => "SemiLight",
        <= 450 => "",
        <= 550 => "Medium",
        <= 650 => "SemiBold",
        <= 750 => "Bold",
        <= 850 => "ExtraBold",
        _ => "Black",
    };

    private static readonly (string Alias, string Canonical)[] KnownAliases =
    [
        ("鸿蒙黑体", "HarmonyOS Sans SC"),
        ("HarmonyOS Sans SC", "HarmonyOS Sans SC"),
        ("微软雅黑", "Microsoft YaHei"),
        ("微软雅黑 UI", "Microsoft YaHei UI"),
        ("新宋体", "NSimSun"),
        ("宋体", "SimSun"),
        ("黑体", "SimHei"),
        ("楷体", "KaiTi"),
        ("仿宋", "FangSong"),
        ("等线", "DengXian"),
    ];

    private static FontFamily? _cachedIconFont;
    private static Dictionary<string, FontFamily>? _systemFontMap;
    private static readonly object FontCacheLock = new();

    private static Dictionary<string, FontFamily> GetSystemFontMap()
    {
        var map = _systemFontMap;
        if (map is not null)
            return map;
        lock (FontCacheLock)
        {
            if (_systemFontMap is not null)
                return _systemFontMap;
            var built = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
            foreach (var family in Fonts.SystemFontFamilies)
            {
                if (!string.IsNullOrWhiteSpace(family.Source))
                    built.TryAdd(family.Source, family);
                foreach (var localized in family.FamilyNames.Values)
                {
                    if (!string.IsNullOrWhiteSpace(localized))
                        built.TryAdd(localized, family);
                }
            }
            _systemFontMap = built;
            return built;
        }
    }

    public static FontFamily GetIconFontFamily()
    {
        if (_cachedIconFont is not null)
            return _cachedIconFont;
        var hasFluent = GetSystemFontMap().ContainsKey("Segoe Fluent Icons");
        _cachedIconFont = new FontFamily(hasFluent ? "Segoe Fluent Icons, Segoe MDL2 Assets" : "Segoe MDL2 Assets");
        return _cachedIconFont;
    }

    public static IReadOnlyList<string> EnumerateDisplayFontFamilies()
    {
        var result = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var family in Fonts.SystemFontFamilies)
        {
            if (string.IsNullOrWhiteSpace(family.Source))
                continue;
            if (IsSymbolFont(family.Source))
                continue;
            result.Add(family.Source);
        }
        return result.ToList();
    }

    public static bool IsSymbolFont(string familyName)
        => familyName.StartsWith("Segoe MDL2", StringComparison.OrdinalIgnoreCase)
           || familyName.StartsWith("Segoe Fluent", StringComparison.OrdinalIgnoreCase)
           || familyName.StartsWith("Segoe UI Symbol", StringComparison.OrdinalIgnoreCase)
           || familyName.StartsWith("Segoe UI Emoji", StringComparison.OrdinalIgnoreCase)
           || familyName.StartsWith("Webdings", StringComparison.OrdinalIgnoreCase)
           || familyName.StartsWith("Wingdings", StringComparison.OrdinalIgnoreCase)
           || familyName.StartsWith("Marlett", StringComparison.OrdinalIgnoreCase);

    public static ResolvedFont Resolve(string? rawName, double fontDip)
    {
        var input = string.IsNullOrWhiteSpace(rawName) ? "Segoe UI" : rawName.Trim();
        var weight = FontWeights.Normal;
        var baseName = input;

        foreach (var (suffix, mappedWeight) in WeightSuffixes)
        {
            if (baseName.Length > suffix.Length &&
                baseName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                baseName = baseName[..^suffix.Length].TrimEnd();
                weight = mappedWeight;
                break;
            }
        }

        // First try matching exact WPF family source or localized family name.
        var matched = FindSystemFamily(input) ?? FindSystemFamily(baseName);
        if (matched is null)
        {
            foreach (var (alias, canonical) in KnownAliases)
            {
                if (string.Equals(baseName, alias, StringComparison.OrdinalIgnoreCase))
                {
                    matched = FindSystemFamily(canonical);
                    if (matched is not null)
                        break;
                }
            }
        }

        // Fallback cleanly to Segoe UI when the requested primary face is missing.
        if (matched is null)
        {
            matched = FindSystemFamily("Segoe UI") ?? new FontFamily("Segoe UI");
            weight = FontWeights.Normal;
        }

        var fallbackFamilies = new List<string>();
        foreach (var candidate in UiFallbackCandidates)
        {
            var family = FindSystemFamily(candidate);
            if (family is null)
                continue;
            if (string.Equals(family.Source, matched.Source, StringComparison.OrdinalIgnoreCase) ||
                fallbackFamilies.Contains(family.Source, StringComparer.OrdinalIgnoreCase))
                continue;
            fallbackFamilies.Add(family.Source);
        }
        // WPF composite FontFamily: per-glyph fallback in this exact order. The first
        // family still renders every glyph it owns (Latin etc.); only missing glyphs
        // move down the chain. This prevents the OS-language-dependent global fallback
        // from picking an unexpected CJK face when the primary is e.g. Segoe UI.
        var compositeSource = fallbackFamilies.Count > 0
            ? matched.Source + ", " + string.Join(", ", fallbackFamilies)
            : matched.Source;
        var composite = new FontFamily(compositeSource);

        var lift = MeasureGlyphLiftDip(matched, weight, fontDip);
        var displayName = matched.Source + (weight == FontWeights.Normal ? "" : " " + weight);
        return new ResolvedFont(
            composite, weight, displayName, lift, matched.Source, fallbackFamilies.AsReadOnly());
    }

    private static FontFamily? FindSystemFamily(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        return GetSystemFontMap().TryGetValue(name, out var family) ? family : null;
    }

    /// <summary>
    /// Positive when glyphs visually sit above the line-box midpoint (e.g. HarmonyOS Sans SC).
    /// Controls add top padding to push text down, while icons translate upward to align.
    /// </summary>
    private static double MeasureGlyphLiftDip(FontFamily family, FontWeight weight, double fontDip)
    {
        try
        {
            var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
            if (!typeface.TryGetGlyphTypeface(out var glyph))
                return 0.0;

            var height = glyph.Height;
            if (height <= 0.0)
                return 0.0;

            // WPF GlyphTypeface reports normalized metrics relative to em size.
            var baseline = glyph.Baseline;
            var capHeight = glyph.CapsHeight > 0.0 ? glyph.CapsHeight : 0.70;
            // Blend Latin cap-height midline and CJK ink midline (~0.38em above baseline).
            var visualMidAboveBaseline = (capHeight * 0.5 + 0.38) * 0.5;
            var visualCenterRatio = (baseline - visualMidAboveBaseline) / height;
            var lineHeightDip = height * fontDip;
            return Math.Clamp((0.5 - visualCenterRatio) * lineHeightDip, -4.0, 4.0);
        }
        catch
        {
            return 0.0;
        }
    }

    public static Thickness MakeCenteredPadding(double left, double baseVertical, double right, double glyphLiftDip)
    {
        var extraTop = Math.Max(0.0, glyphLiftDip);
        var extraBottom = Math.Max(0.0, -glyphLiftDip);
        return new Thickness(left, baseVertical + extraTop, right, baseVertical + extraBottom);
    }

    public static void ApplyToResources(ResourceDictionary resources, string? rawFamilyName, uint sizeTenths)
    {
        var fontDip = sizeTenths * 96.0 / 720.0;
        var resolved = Resolve(rawFamilyName, fontDip);
        var headingDip = Math.Round(fontDip * 1.65);
        var captionDip = Math.Max(11.0, Math.Round(fontDip * 0.90));
        var iconSize = Math.Max(16.0, Math.Round(fontDip * 1.2));

        resources["AppFontFamily"] = resolved.Family;
        resources["AppFontWeight"] = resolved.Weight;
        resources["AppFontSize"] = fontDip;
        resources["AppHeadingFontSize"] = headingDip;
        resources["AppCaptionFontSize"] = captionDip;
        resources["AppIconSize"] = iconSize;
        resources["AppIconOffsetY"] = -resolved.GlyphLiftDip;
        resources["AppIconFont"] = GetIconFontFamily();
        resources["AppControlPadding"] = MakeCenteredPadding(10.0, 5.0, 10.0, resolved.GlyphLiftDip);
        resources["AppButtonPadding"] = MakeCenteredPadding(12.0, 5.0, 12.0, resolved.GlyphLiftDip);
        resources["AppComboBoxPadding"] = MakeCenteredPadding(11.0, 5.0, 0.0, resolved.GlyphLiftDip);
        resources["AppRowPadding"] = MakeCenteredPadding(0.0, 3.0, 0.0, resolved.GlyphLiftDip * 0.5);
    }
}
