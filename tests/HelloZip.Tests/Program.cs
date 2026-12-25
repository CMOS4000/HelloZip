using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using HelloZip;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core.Utilities;

namespace HelloZip.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Run("AppOptions rejects missing or empty values", OptionsFailClosed);
        Run("AppOptions parses isolated profile and CLI", OptionsParsing);
        Run("Font weight labels are concise and unique", FontWeightLabels);
        Run("Font fallback chain covers CJK for Segoe UI", FontFallbackChain);
        Run("DPI resize cursor is created", DpiCursor);
        Run("Single-instance scope isolates data directories", SingleInstanceScopes);
        Run("Selection size summary skips folders", SelectionSizeSummaryPolicy);
        Run("Localized resources cover zh-Hans and en", LocalizedResourceCoverage);
        Run("zh-Hans and en resources have 1:1 key and placeholder parity", ZhEnResourceParity);
        Run("AppOptions treats arguments after -- as paths", OptionsDoubleDashPaths);
        Run("AppOptions keeps fail-closed errors around --", OptionsDoubleDashErrors);
        Run("ArchiveOptionBuilder omits TAR compression options", ArchiveOptionBuilderTar);
        Run("ArchiveOptionBuilder emits 7z options", ArchiveOptionBuilder7z);
        Run("ArchiveOptionBuilder emits zip and minimal options", ArchiveOptionBuilderZip);
        Run("ArchiveOptionBuilder covers all 12 writable formats and codecs", ArchiveOptionBuilderAllWritableFormats);
        Run("PresetMapping maps legacy combo labels", PresetMappingLegacyLabels);
        Run("PresetMapping normalizes level, word size and volume labels", PresetMappingSizeLabels);
        Run("PresetMapping preserves extended ZSTD/Brotli/LZ4/LZ5 levels", PresetMappingExtendedLevels);
        Run("PresetMapping separates generated options from raw parameters", PresetMappingParameters);
        Run("PresetMapping maps real legacy Chinese and English levels", PresetMappingLegacyZhEnLevels);
        Run("PresetMapping maps legacy level labels for all old locales", PresetMappingLegacyLocaleLevels);
        Run("PresetMapping maps out-of-range numeric levels to the nearest choice", PresetMappingNumericLevels);
        Run("PresetMapping parses structured legacy tm/tc/ta and raw", PresetMappingStructuredOptions);
        Run("PresetMapping validates preset volume support", PresetMappingVolumeSupport);
        Run("OutputPathSafety validates delete-after output relationships", OutputPathSafetyValidation);
        Run("OutputPathSafety returns non-existing unique paths", OutputPathSafetyUniqueNames);
        Run("DeleteSourcePolicy detects outputs inside inputs", DeleteSourcePolicyInsideInput);
        Run("DeleteSourcePolicy recognizes volume options", DeleteSourcePolicyVolumeOptions);
        Run("DeleteSourcePolicy only recycles when output is safe", DeleteSourcePolicyCanRecycle);
        Run("DeleteSourcePolicy recognizes volume and SFX archive outputs", DeleteSourcePolicyArchiveOutput);
        Run("PathNameRules rejects unsafe subfolder names", PathNameRulesRejectsUnsafe);
        Run("PathNameRules accepts ordinary Chinese folder names", PathNameRulesAcceptsNormal);
        Console.WriteLine($"Result: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine("FAIL  " + name + ": " + exception.Message);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Assertion failed ({message}): expected '{expected}', got '{actual}'.");
    }

    private static void OptionsFailClosed()
    {
        string[][] invalid =
        [
            ["--data-dir"],
            ["--data-dir", "--self-test"],
            ["--data-dir="],
            ["--data-dir=   "],
            ["--open", "some.zip", "--data-dir"],
            ["--screenshot"],
            ["--screenshot", "--self-test"],
            ["--unknown-option"],
            ["--compress"],
            ["--hash"],
        ];
        foreach (var args in invalid)
        {
            var parsed = AppOptions.Parse(args);
            Check(!string.IsNullOrWhiteSpace(parsed.Error), $"[{string.Join(' ', args)}] must be rejected, not fall back to the registry backend");
        }
        Check(AppOptions.Parse(["--data-dir"]).DataDirectory is null, "missing --data-dir value must not produce a directory");
    }

    private static void OptionsParsing()
    {
        var profile = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", Guid.NewGuid().ToString("N"));
        var viaEquals = AppOptions.Parse([$"--data-dir={profile}"]);
        Check(viaEquals.Error is null, "equals-form --data-dir accepted");
        Equal(profile, viaEquals.DataDirectory, "equals-form data directory");
        var mixed = AppOptions.Parse(["--open", "a.zip", "--data-dir", profile]);
        Check(mixed.Error is null, "mixed command + data-dir accepted");
        Equal(CliCommand.Open, mixed.Command, "open command");
        Equal("a.zip", mixed.CommandPaths.Single(), "open path");
        Equal(profile, mixed.DataDirectory, "separate data directory");
        var selfTest = AppOptions.Parse(["--self-test", "--data-dir", profile]);
        Check(selfTest.SelfTest && selfTest.Error is null, "self-test with separate --data-dir accepted");
        Equal(profile, selfTest.DataDirectory, "self-test data directory");
        var selfEq = AppOptions.Parse(["--self-test=C:\\reports\\r.txt"]);
        Equal("C:\\reports\\r.txt", selfEq.SelfTestReportPath, "self-test equals-form report path");
        var screenshot = AppOptions.Parse(["--self-test", "r.txt", "--screenshot=s.png", "--data-dir", profile]);
        Check(screenshot.Error is null, "screenshot equals-form accepted");
        Equal("s.png", screenshot.ScreenshotPath, "screenshot path");

        // Headless CLI action commands must not show the main window.
        foreach (var cmd in new[] { "--compress", "--extract", "--test", "--hash", "--smart-extract", "--smart-extract-to-folder" })
            Check(AppOptions.Parse([cmd, "--", "a.zip"]).IsHeadlessCommand, $"{cmd} must run headlessly without MainWindow");
        Check(!AppOptions.Parse([]).IsHeadlessCommand, "empty launch shows MainWindow");
        Check(!AppOptions.Parse(["--open", "a.zip"]).IsHeadlessCommand, "--open shows MainWindow");
        Check(!AppOptions.Parse(["--self-test", "--compress", "a.zip"]).IsHeadlessCommand, "--self-test stays non-headless");
    }

    private static void FontWeightLabels()
    {
        foreach (var family in new[] { "Segoe UI", "Microsoft YaHei UI", "HarmonyOS Sans SC" })
        {
            var weights = FontHelper.EnumerateWeights(family);
            Check(weights.Count is > 0 and <= 10, $"{family} weight count {weights.Count}");
            var labels = new HashSet<string>(StringComparer.Ordinal);
            foreach (var weight in weights)
            {
                Check(weight.ToString() == weight.Label, $"{family} uses concise Label as ToString");
                Check(!weight.Label.Contains('{') && labels.Add(weight.Label), $"{family} unique label {weight.Label}");
            }
            Check(weights.Any(w => w.Label == "Regular"), $"{family} exposes Regular");
        }
    }

    private static void DpiCursor()
    {
        foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            var cursor = DpiResizeCursor.Create(scale);
            Check(cursor is not null, $"cursor created for scale {scale}");
        }
        var invalid = DpiResizeCursor.Create(double.NaN);
        Check(invalid is not null, "non-finite DPI falls back to 1.0");
    }

    private static void FontFallbackChain()
    {
        var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        var resolved = FontHelper.Resolve("Segoe UI", 13.333);
        Equal("Segoe UI", resolved.FamilyName, "family name stays the selected primary");
        Check(resolved.DisplayName.StartsWith("Segoe UI", StringComparison.Ordinal), "display name stays concise");
        Check(resolved.Family.Source.StartsWith("Segoe UI,", StringComparison.Ordinal), "composite family starts with selected primary");
        Check(resolved.FallbackFamilies.Count > 0, "explicit fallback chain is not empty");
        var expectedInstalled = FontHelper.UiFallbackCandidates
            .Where(name => installed.Contains(name))
            .Where(name => !string.Equals(name, "Segoe UI", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Check(resolved.FallbackFamilies.SequenceEqual(expectedInstalled, StringComparer.OrdinalIgnoreCase), "all installed fallback candidates are appended in documented order");
        Check(!resolved.FallbackFamilies.Contains("Segoe UI", StringComparer.OrdinalIgnoreCase), "primary is not duplicated in fallback list");
        if (installed.Contains("Microsoft YaHei UI"))
            Equal("Microsoft YaHei UI", resolved.FallbackFamilies[0], "Microsoft YaHei UI is the first CJK fallback");
        Check(installed.Contains("Microsoft YaHei UI") && installed.Contains("Microsoft YaHei") && installed.Contains("Noto Sans SC"),
            "this Windows test environment exposes the common YaHei/Noto fallback fonts");

        // Inspect WPF's actual drawing output: Latin should use Segoe UI while Chinese
        // text with the same primary must be drawn from the first available CJK fallback.
        var latinFonts = DrawnFontFamilies("HelloZip 0123456789", resolved.Family);
        var cjkFonts = DrawnFontFamilies("显示类型文件大小压缩与解压", resolved.Family);
        Console.WriteLine("      drawn latin fonts: " + string.Join("; ", latinFonts.Distinct()));
        Console.WriteLine("      drawn CJK fonts  : " + string.Join("; ", cjkFonts.Distinct()));
        Check(latinFonts.Any(f => f.Contains("Segoe UI", StringComparison.OrdinalIgnoreCase)), "Latin glyphs use primary Segoe UI");
        Check(cjkFonts.Any(f => f.Contains("Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase)), "Chinese glyphs explicitly use Microsoft YaHei UI fallback");
        Check(!cjkFonts.Any(f => f.Contains("Segoe UI", StringComparison.OrdinalIgnoreCase)), "Chinese glyphs do not fall through to global Segoe UI fallback");

        var cjkPrimary = FontHelper.Resolve("Microsoft YaHei UI", 13.333);
        Equal("Microsoft YaHei UI", cjkPrimary.FamilyName, "CJK primary remains selectable");
        Check(cjkPrimary.FallbackFamilies.All(f => !string.Equals(f, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase)), "CJK primary removed from its own fallback list");
        var weights = FontHelper.EnumerateWeights("Segoe UI");
        Check(weights.Count > 0, "weight enumeration still uses the primary family typefaces");
    }

    private static List<string> DrawnFontFamilies(string text, FontFamily family)
    {
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
            FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            24,
            Brushes.Black,
            1.0);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawText(formatted, new Point(0, 0));
        var fonts = new List<string>();
        CollectGlyphFonts(visual.Drawing, fonts);
        return fonts;
    }

    private static void CollectGlyphFonts(Drawing? drawing, List<string> fonts)
    {
        switch (drawing)
        {
            case DrawingGroup group:
                foreach (var child in group.Children)
                    CollectGlyphFonts(child, fonts);
                break;
            case GlyphRunDrawing glyph:
                fonts.Add(string.Join("/", glyph.GlyphRun.GlyphTypeface.FamilyNames.Values));
                break;
        }
    }

    private static void SingleInstanceScopes()
    {
        var scopeA = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", "profile-" + Guid.NewGuid().ToString("N"));
        var scopeB = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", "profile-" + Guid.NewGuid().ToString("N"));
        using var first = new SingleInstance(enabled: true, scopeA);
        // A Mutex is re-entrant for the owning thread, so probe from another thread
        // just like a real secondary process would.
        SingleInstance? same = null;
        Exception? sameError = null;
        var probe = new Thread(() =>
        {
            try { same = new SingleInstance(enabled: true, scopeA); }
            catch (Exception exception) { sameError = exception; }
        });
        probe.Start();
        Check(probe.Join(TimeSpan.FromSeconds(5)), "same-scope probe thread finished");
        if (sameError is not null) throw sameError;
        using var sameScope = same!;
        using var other = new SingleInstance(enabled: true, scopeB);
        Check(first.IsPrimary, "first instance for scope A is primary");
        Check(!sameScope.IsPrimary, "second instance for the same scope is secondary");
        Check(other.IsPrimary, "different data-dir scope gets its own primary instance");

        // Verify registry scope naming without acquiring the live production mutex
        // (which may legitimately be held by an installed HelloZip instance).
        var registryNames = SingleInstance.BuildNames("registry");
        var emptyNames = SingleInstance.BuildNames(string.Empty);
        var scopeANames = SingleInstance.BuildNames(scopeA);
        var scopeANormNames = SingleInstance.BuildNames(scopeA.ToUpperInvariant() + "\\");
        var scopeBNames = SingleInstance.BuildNames(scopeB);
        Equal(registryNames, emptyNames, "empty scope maps to registry scope");
        Equal(@"Local\HelloZip.SingleInstance", registryNames.MutexName, "registry mutex name");
        Equal("HelloZip.SingleInstance.Pipe", registryNames.PipeName, "registry pipe name");
        Equal(scopeANames, scopeANormNames, "path normalization keeps the same scope");
        Check(scopeANames.MutexName != registryNames.MutexName && scopeANames.PipeName != registryNames.PipeName,
            "isolated scope never collides with registry scope");
        Check(scopeANames.MutexName != scopeBNames.MutexName && scopeANames.PipeName != scopeBNames.PipeName,
            "distinct data-dir scopes derive distinct names");
    }

    private static void SelectionSizeSummaryPolicy()
    {
        Check(!SelectionSizeSummary.CanAggregate(containsSelectedFolder: true), "folder selection disables recursive/archive size aggregation");
        Check(SelectionSizeSummary.CanAggregate(containsSelectedFolder: false), "file-only selection allows known-size aggregation");
        Equal(SelectionSizeSummary.NotCalculatedText, SelectionSizeSummary.Format(true, 987654321UL, 1), "folder selection shows an explicit dash, not 0 B or ≥ estimate");
        Equal("总计：1.5 KB", SelectionSizeSummary.Format(false, 1536UL, 1), "file-only selection formats known sizes in KB");
        Equal("总计：1536 B", SelectionSizeSummary.Format(false, 1536UL, 0), "file-only selection formats known sizes in B");
    }

    private static void LocalizedResourceCoverage()
    {
        var service = new LocalizationService();
        var locales = new[] { "zh-Hans", "en" };
        var keys = new[]
        {
            "HelloZip/Toolbar.Add", "HelloZip/Toolbar.Extract", "HelloZip/Toolbar.Test",
            "HelloZip/Toolbar.Delete", "HelloZip/Toolbar.Options", "HelloZip/FileList.Empty",
            "HelloZip/FileList.NameHeader", "HelloZip/FileList.SizeHeader",
            "HelloZip/FileList.TypeHeader", "HelloZip/FileList.ModifiedHeader",
        };
        foreach (var locale in locales)
        {
            service.Apply(locale);
            Equal(locale, service.ActiveLocale, $"active locale {locale}");
            foreach (var key in keys)
            {
                var value = service.Get(key, "__missing_fallback__");
                Check(!string.IsNullOrWhiteSpace(value) && value != "__missing_fallback__",
                    $"{locale} defines {key}");
            }
        }
        service.Apply("en");
        Equal("Add", service.Get("HelloZip/Toolbar.Add", string.Empty), "English toolbar Add");
        Equal("This folder is empty", service.Get("HelloZip/FileList.Empty", string.Empty), "English empty state");
        Equal("Modified", service.Get("HelloZip/FileList.ModifiedHeader", string.Empty), "English modified header");
        service.Apply("zh-Hans");
        Equal("添加", service.Get("HelloZip/Toolbar.Add", string.Empty), "Chinese toolbar Add");
        Equal("此文件夹为空", service.Get("HelloZip/FileList.Empty", string.Empty), "Chinese empty state");
        Equal("修改时间", service.Get("HelloZip/FileList.ModifiedHeader", string.Empty), "Chinese modified header");
        Equal("fallback-value", service.Get("__missing_key__", "fallback-value"), "missing key still falls back");
    }

    private static void ZhEnResourceParity()
    {
        var service = new LocalizationService();
        var selectable = service.SelectableLocales.Select(l => l.Code).ToArray();
        Check(selectable.SequenceEqual(["", "zh-Hans", "en"], StringComparer.Ordinal),
            $"UI picker must expose only Auto, zh-Hans, and en; got [{string.Join(", ", selectable)}]");
        Equal("zh-Hans", LocalizationService.ResolveUiLocale("zh-CN"), "zh-CN resolves to zh-Hans");
        Equal("en", LocalizationService.ResolveUiLocale("en-US"), "en-US resolves to en");
        Equal("en", LocalizationService.ResolveUiLocale("de"), "incomplete locale de resolves to en");

        var zh = service.GetBareEntries("zh-Hans");
        var en = service.GetBareEntries("en");
        Check(zh.Count >= 200, $"zh-Hans must contain full UI coverage, got {zh.Count} keys");
        var missingInEn = zh.Keys.Except(en.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k).ToList();
        var missingInZh = en.Keys.Except(zh.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k).ToList();
        Check(missingInEn.Count == 0, "Missing in en: " + string.Join(", ", missingInEn));
        Check(missingInZh.Count == 0, "Missing in zh-Hans: " + string.Join(", ", missingInZh));

        var placeholderRegex = new System.Text.RegularExpressions.Regex(@"\{\d+(?::[^}]+)?\}");
        foreach (var (key, zhValue) in zh)
        {
            var enValue = en[key];
            Check(!string.IsNullOrWhiteSpace(zhValue), $"zh-Hans[{key}] must not be empty");
            Check(!string.IsNullOrWhiteSpace(enValue), $"en[{key}] must not be empty");
            var zhPlaceholders = placeholderRegex.Matches(zhValue).Select(m => m.Value).OrderBy(s => s).ToArray();
            var enPlaceholders = placeholderRegex.Matches(enValue).Select(m => m.Value).OrderBy(s => s).ToArray();
            Check(zhPlaceholders.SequenceEqual(enPlaceholders, StringComparer.Ordinal),
                $"Placeholder mismatch for {key}: zh=[{string.Join(",", zhPlaceholders)}] en=[{string.Join(",", enPlaceholders)}]");
        }
        // Verify English resource values contain no accidental CJK leftovers.
        var cjkRegex = new System.Text.RegularExpressions.Regex(@"[\u4e00-\u9fff]");
        var cjkLeftovers = en.Where(kv => cjkRegex.IsMatch(kv.Value)).Select(kv => kv.Key).ToList();
        Check(cjkLeftovers.Count == 0, "CJK characters leaked into en: " + string.Join(", ", cjkLeftovers));
    }

    private static string CreateTestRoot(string tag)
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteTestRoot(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch
        {
            // best-effort cleanup for isolated test data
        }
    }

    private static void OptionsDoubleDashPaths()
    {
        var open = AppOptions.Parse(["--open", "--", "--file.7z"]);
        Check(open.Error is null, "--open -- --file.7z is accepted: " + open.Error);
        Equal(CliCommand.Open, open.Command, "--open -- command");
        Equal("--file.7z", open.CommandPaths.Single(), "--open -- path");

        var bare = AppOptions.Parse(["--", "--file.7z"]);
        Check(bare.Error is null, "bare -- <path> is accepted: " + bare.Error);
        Equal(CliCommand.Open, bare.Command, "bare -- implies open");
        Equal("--file.7z", bare.CommandPaths.Single(), "bare -- path");

        var compress = AppOptions.Parse(["--compress", "--", "a.zip", "b.txt", "--weird"]);
        Check(compress.Error is null, "--compress -- ... is accepted: " + compress.Error);
        Equal(CliCommand.Compress, compress.Command, "--compress -- command");
        Equal(3, compress.CommandPaths.Count, "--compress -- path count");
        Equal("a.zip", compress.CommandPaths[0], "--compress -- first path");
        Equal("b.txt", compress.CommandPaths[1], "--compress -- second path");
        Equal("--weird", compress.CommandPaths[2], "--compress -- option-like path");

        var dataDir = AppOptions.Parse(["--data-dir", "X", "--open", "--", "--file.7z"]);
        Check(dataDir.Error is null, "--data-dir before -- is accepted: " + dataDir.Error);
        Equal("X", dataDir.DataDirectory, "--data-dir value before --");
        Equal(CliCommand.Open, dataDir.Command, "--data-dir -- command");
        Equal("--file.7z", dataDir.CommandPaths.Single(), "--data-dir -- path");

        var optionLikePath = AppOptions.Parse(["--", "--self-test"]);
        Check(optionLikePath.Error is null, "-- --self-test is accepted as a path: " + optionLikePath.Error);
        Check(!optionLikePath.SelfTest, "-- --self-test does not enable SelfTest");
        Equal(CliCommand.Open, optionLikePath.Command, "-- --self-test command");
        Equal("--self-test", optionLikePath.CommandPaths.Single(), "-- --self-test path");
        Equal(AppOptions.Default.SelfTestReportPath, optionLikePath.SelfTestReportPath, "-- --self-test keeps default report path");
    }

    private static void OptionsDoubleDashErrors()
    {
        var openEmpty = AppOptions.Parse(["--open", "--"]);
        Check(openEmpty.Error is not null, "--open -- without a path is an error");
        Equal(0, openEmpty.CommandPaths.Count, "--open -- has no paths");

        var missingValue = AppOptions.Parse(["--open", "a.zip", "--data-dir"]);
        Check(missingValue.Error is not null, "--open a.zip --data-dir without a value is an error");
        Check(missingValue.Error!.Contains("--data-dir", StringComparison.Ordinal), "missing --data-dir value is reported");

        var unknown = AppOptions.Parse(["--unknown-option"]);
        Check(unknown.Error is not null, "--unknown-option is an error");
        Equal(CliCommand.None, unknown.Command, "--unknown-option leaves no command");
        Check(unknown.Error!.Contains("未知选项", StringComparison.Ordinal), "unknown option is reported");

        var missingDataDir = AppOptions.Parse(["--data-dir", "--open"]);
        Check(missingDataDir.Error is not null, "--data-dir followed by another option is missing a value");
        Equal((string?)null, missingDataDir.DataDirectory, "missing --data-dir value is not consumed as a path");
    }

    private static void ArchiveOptionBuilderTar()
    {
        var tar = ArchiveOptionBuilder.Build(
            format: "tar", level: "0", method: "Copy", dictionary: "16m", threads: "4",
            solid: true, wordSize: "64", encryptionMethod: "AES256", volume: "100m",
            customParameters: "s=off", storeMTime: true, storeCTime: true, storeATime: true);
        foreach (var forbidden in new[] { "method=", "level=", "solid=", "dict=", "fb=", "em=" })
            Check(!tar.Contains(forbidden, StringComparison.OrdinalIgnoreCase), "TAR must not emit " + forbidden + " but got: " + tar);
        Check(tar.Contains("tm=1;tc=1;ta=1", StringComparison.Ordinal), "TAR keeps verified tm/tc/ta");
        Check(tar.Contains("threads=4", StringComparison.Ordinal), "TAR keeps threads");
        Check(tar.Contains("volume=100m", StringComparison.Ordinal), "TAR keeps volume");
        Check(tar.Contains("raw=s=off", StringComparison.Ordinal), "TAR keeps raw parameters");
        Equal("method=pax", ArchiveOptionBuilder.Build("tar", "0", "pax", "", "", false, "", "", "", ""), "TAR accepts pax mode");
        Equal("method=gnu", ArchiveOptionBuilder.Build("tar", "0", "gnu", "", "", false, "", "", "", ""), "TAR accepts gnu mode");
        Equal("method=posix", ArchiveOptionBuilder.Build("tar", "0", "posix", "", "", false, "", "", "", ""), "TAR accepts posix mode");
        Equal("", ArchiveOptionBuilder.Build("tar", "0", "Copy", "", "", true, "", "", "", ""), "TAR omits Copy and empty advanced options");
    }

    private static void ArchiveOptionBuilder7z()
    {
        Equal("level=5;method=LZMA2;solid=1",
            ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "", "", true, "", "", "", ""),
            "7z basic options");
        Equal("level=0;method=Copy;solid=0",
            ArchiveOptionBuilder.Build("7z", "0", "Copy", "", "", false, "", "", "", ""),
            "7z non-solid options");
        var advanced = ArchiveOptionBuilder.Build(
            "7z", "5", "LZMA2", "16m", "4", true, "64", "AES256", "100m", "s=off mt=on", true, true, false);
        Equal("level=5;method=LZMA2;solid=1;dict=16m;tm=1;tc=1;ta=0;fb=64;threads=4;volume=100m;raw=s=off mt=on",
            advanced, "7z advanced exact options string");
        Equal("level=5;method=LZMA2;solid=1",
            ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "", "", true, "", "", "", "", null, null, null),
            "7z empty advanced options");
    }

    private static void ArchiveOptionBuilderZip()
    {
        var zip = ArchiveOptionBuilder.Build(
            "zip", "5", "ZSTD", "16m", "4", true, "32", "ZipCrypto", "100m", "x=1");
        Equal("level=5;method=ZSTD;dict=16m;fb=32;em=ZipCrypto;threads=4;volume=100m;raw=x=1",
            zip, "zip ZSTD keeps dict/fb/em/volume/threads and omits solid");
        Equal("level=5;method=Deflate",
            ArchiveOptionBuilder.Build("zip", "5", "Deflate", "16m", "", false, "", "", "", ""),
            "zip Deflate omits unsupported dict");
        Equal("level=5;method=BZip2;dict=1m",
            ArchiveOptionBuilder.Build("zip", "5", "BZip2", "1m", "", false, "64", "", "", ""),
            "zip BZip2 keeps dict and omits unsupported fb");
    }

    private static void ArchiveOptionBuilderAllWritableFormats()
    {
        Equal(12, ArchiveOptionBuilder.WritableFormats.Count, "all 12 writable formats exposed");
        Equal(13, ArchiveOptionBuilder.GetSupportedMethods("7z").Count, "7z exposes all 13 verified codecs");
        Equal(8, ArchiveOptionBuilder.GetSupportedMethods("zip").Count, "zip exposes all 8 verified codecs");
        Check(ArchiveOptionBuilder.GetSupportedLevels("zstd", "ZSTD").Contains(22), "zstd exposes level 22");
        Check(ArchiveOptionBuilder.GetSupportedLevels("7z", "ZSTD").Contains(22), "7z+ZSTD exposes level 22");
        Check(ArchiveOptionBuilder.GetSupportedLevels("zip", "ZSTD").Contains(22), "zip+ZSTD exposes level 22");
        Check(ArchiveOptionBuilder.GetSupportedLevels("brotli", "BROTLI").Contains(11), "brotli exposes level 11");
        Check(ArchiveOptionBuilder.GetSupportedLevels("lz4", "LZ4").Contains(12), "lz4 exposes level 12");
        Check(ArchiveOptionBuilder.GetSupportedLevels("lz5", "LZ5").Contains(15), "lz5 exposes level 15");
        Equal("level=9;tm=1;fb=64;threads=2",
            ArchiveOptionBuilder.Build("gzip", "9", "Deflate", "1m", "2", true, "64", "AES256", "", "", true, true, true),
            "gzip emits level/tm/fb/threads only");
        Equal("level=9;dict=1m;threads=2",
            ArchiveOptionBuilder.Build("bzip2", "9", "BZip2", "1m", "2", true, "64", "AES256", "", "", true, true, true),
            "bzip2 emits level/dict/threads only");
        Equal("tm=1;tc=0;ta=1;threads=2",
            ArchiveOptionBuilder.Build("wim", "5", "Copy", "1m", "2", true, "64", "AES256", "", "", true, false, true),
            "wim emits verified tm/tc/ta/threads only");
        Equal(".tar.zst", ArchiveOptionBuilder.GetExtension("zstd", wrapWithTar: true), "zstd tar wrap extension");
        Equal(".liz", ArchiveOptionBuilder.GetExtension("lizard", wrapWithTar: false), "lizard extension");
    }

    private static void PresetMappingLegacyLabels()
    {
        Equal("LZMA2", PresetMapping.NormalizeLabel("* LZMA2"), "leading star label");
        Equal("LZMA2", PresetMapping.NormalizeLabel("  *   LZMA2  "), "padded star label");
        var methods = new[] { new Choice("LZMA2", "LZMA2"), new Choice("ZSTD", "ZSTD"), new Choice("Copy", "Copy") };
        Equal("LZMA2", PresetMapping.MatchMethod("* LZMA2", methods), "legacy method label");
        Equal("ZSTD", PresetMapping.MatchMethod("ZSTD（推荐）", methods), "decorated method label");
        Equal("16m", PresetMapping.NormalizeDictionary("16 MB"), "dictionary '16 MB' -> 16m");
        Equal("16m", PresetMapping.NormalizeDictionary("16MB"), "dictionary '16MB' -> 16m");
        Equal("", PresetMapping.NormalizeDictionary("* 自动"), "dictionary auto -> empty");
        Equal("32", PresetMapping.NormalizeThreads("* 32"), "threads '* 32' -> 32");
        Equal("", PresetMapping.NormalizeThreads("自动"), "threads auto -> empty");
        Equal("AES256", PresetMapping.NormalizeEncryption("AES-256", "zip"), "encryption 'AES-256' -> AES256");
        Equal("ZipCrypto", PresetMapping.NormalizeEncryption("ZipCrypto", "zip"), "ZipCrypto kept");
        Equal("", PresetMapping.NormalizeEncryption("AES-256", "7z"), "7z ignores encryption combo");
        // The solid combo's off choice is "0"; CapturePreset persists it as "off".
        Equal("0", PresetMapping.NormalizeSolid("Non-solid"), "solid 'Non-solid' -> off choice");
        Equal("1", PresetMapping.NormalizeSolid("Solid"), "solid 'Solid' -> on choice");
        Equal("0", PresetMapping.NormalizeSolid("off"), "stored 'off' value");
        Equal("1", PresetMapping.NormalizeSolid("on"), "stored 'on' value");
        Equal("0", PresetMapping.NormalizeSolid("非固实（关闭）"), "localized non-solid label");
        Equal("1", PresetMapping.NormalizeSolid("固实（开启）"), "localized solid label");
    }

    private static void PresetMappingSizeLabels()
    {
        var levels = new[]
        {
            new Choice("0 - 仅存储", "0"), new Choice("5 - 标准压缩", "5"), new Choice("9 - 极限压缩", "9"),
        };
        Equal("5", PresetMapping.MatchLevel("5 - Normal", levels), "old English level label");
        Equal("9", PresetMapping.MatchLevel("* 9 - Ultra", levels), "starred level label");
        Equal("5", PresetMapping.MatchLevel("5", levels), "plain level value");
        Equal("128", PresetMapping.NormalizeWordSize("* 128"), "starred word size");
        Equal("", PresetMapping.NormalizeWordSize("* 自动"), "automatic word size");
        Equal("", PresetMapping.NormalizeWordSize("1024"), "unknown word size falls back to automatic");
        Equal("100m", PresetMapping.NormalizeVolume("100 MB"), "volume '100 MB' -> 100m");
        Equal("1g", PresetMapping.NormalizeVolume("1 GB"), "volume '1 GB' -> 1g");
        Equal("", PresetMapping.NormalizeVolume("不分卷"), "no-volume label -> empty");
        Equal("", PresetMapping.NormalizeVolume(""), "empty volume stays empty");
        Equal("AES192", PresetMapping.NormalizeEncryption("AES-192", "zip"), "encryption 'AES-192' -> AES192");
        Equal("AES128", PresetMapping.NormalizeEncryption("AES-128", "zip"), "encryption 'AES-128' -> AES128");
        Equal("zip", PresetMapping.NormalizeFormat(" ZIP "), "format normalization");
        Equal("zstd", PresetMapping.NormalizeFormat("zst"), "zst alias normalizes to zstd");
        Equal("gzip", PresetMapping.NormalizeFormat("gz"), "gz alias normalizes to gzip");
        Equal("bzip2", PresetMapping.NormalizeFormat("bz2"), "bz2 alias normalizes to bzip2");
        Equal("brotli", PresetMapping.NormalizeFormat("br"), "br alias normalizes to brotli");
        Equal("lizard", PresetMapping.NormalizeFormat("liz"), "liz alias normalizes to lizard");
        Equal("wim", PresetMapping.NormalizeFormat("wim"), "wim format supported");
        Equal((string?)null, PresetMapping.NormalizeFormat("rar"), "unknown format is not mapped");
    }

    private static void PresetMappingExtendedLevels()
    {
        var zstdChoices = new[]
        {
            new Choice("1", "1"), new Choice("3", "3"), new Choice("5", "5"),
            new Choice("9", "9"), new Choice("12", "12"), new Choice("19", "19"), new Choice("22", "22"),
        };
        Equal("22", PresetMapping.MatchLevel("22", zstdChoices), "ZSTD level 22 preserved");
        Equal("19", PresetMapping.MatchLevel("19 - Ultra", zstdChoices), "ZSTD level 19 preserved");
        Equal("12", PresetMapping.MatchLevel("12", zstdChoices), "ZSTD level 12 preserved");
        Equal("19", PresetMapping.MatchLevel("20", zstdChoices), "ZSTD level 20 snaps to nearest 19");
        var brotliChoices = ArchiveOptionBuilder.GetSupportedLevels("brotli", "BROTLI").Select(v => new Choice(v.ToString(), v.ToString())).ToArray();
        Equal("11", PresetMapping.MatchLevel("11", brotliChoices), "Brotli level 11 preserved");
        var lz4Choices = ArchiveOptionBuilder.GetSupportedLevels("lz4", "LZ4").Select(v => new Choice(v.ToString(), v.ToString())).ToArray();
        Equal("12", PresetMapping.MatchLevel("12", lz4Choices), "LZ4 level 12 preserved");
        var lz5Choices = ArchiveOptionBuilder.GetSupportedLevels("lz5", "LZ5").Select(v => new Choice(v.ToString(), v.ToString())).ToArray();
        Equal("15", PresetMapping.MatchLevel("15", lz5Choices), "LZ5 level 15 preserved");
    }

    private static void PresetMappingParameters()
    {
        Check(PresetMapping.LooksLikeGeneratedOptions("level=5;method=LZMA2;solid=1;dict=16m;raw=s=off"),
            "full generated BuildOptions string is detected");
        Check(PresetMapping.LooksLikeGeneratedOptions("method=Copy;volume=100m"),
            "generated options are detected without level first");
        Check(!PresetMapping.LooksLikeGeneratedOptions("s=off mt=on"),
            "raw 7-Zip parameters are not generated options");
        Equal("s=off", PresetMapping.ResolveCustomParameters("level=5;method=LZMA2;solid=1;volume=100m;raw=s=off"),
            "1.2.0 automatic string recovers its raw value");
        Equal("s=off mt=on", PresetMapping.ResolveCustomParameters("level=5;method=LZMA2;solid=1;raw=s=off mt=on"),
            "1.2.0 automatic string with spaces in raw recovers the full value");
        Equal("", PresetMapping.ResolveCustomParameters("level=5;method=LZMA2;solid=1"),
            "1.2.0 automatic string without raw yields empty");
        Equal("", PresetMapping.ResolveCustomParameters("level=5;method=LZMA2;solid=1;raw="),
            "1.2.0 automatic string with an empty raw token yields empty");
        Equal("s=off mt=on", PresetMapping.ResolveCustomParameters("s=off mt=on"), "raw parameters are kept");
        Equal("s=off mt=on", PresetMapping.ResolveCustomParameters("  s=off mt=on  "), "raw parameters are trimmed");
        Equal("", PresetMapping.ResolveCustomParameters(""), "empty parameters stay empty");
        Equal("", PresetMapping.ResolveCustomParameters(null), "null parameters stay empty");
    }

    private static void PresetMappingLegacyZhEnLevels()
    {
        var levels = new[]
        {
            new Choice("0 - 仅存储", "0"), new Choice("1 - 最快压缩", "1"), new Choice("3 - 较快压缩", "3"),
            new Choice("5 - 标准压缩", "5"), new Choice("7 - 较高压缩", "7"), new Choice("9 - 极限压缩", "9"),
        };
        var chinese = new (string Label, string Value)[]
        {
            ("仅存储", "0"), ("极速压缩", "1"), ("快速压缩", "3"),
            ("标准压缩", "5"), ("最大压缩", "7"), ("极限压缩", "9"),
        };
        foreach (var (label, expected) in chinese)
            Equal(expected, PresetMapping.MatchLevel(label, levels), $"zh-Hans legacy level '{label}'");

        var english = new (string Label, string Value)[]
        {
            ("Store", "0"), ("Fastest", "1"), ("Fast", "3"),
            ("Normal", "5"), ("Maximum", "7"), ("Ultra", "9"),
        };
        foreach (var (label, expected) in english)
            Equal(expected, PresetMapping.MatchLevel(label, levels), $"en legacy level '{label}'");

        // Starred/whitespace-padded legacy labels must not fall back to the default 5 either.
        Equal("0", PresetMapping.MatchLevel(" * Store ", levels), "padded English Store");
        Equal("3", PresetMapping.MatchLevel("* 快速压缩", levels), "starred Chinese Fast");
        Equal("7", PresetMapping.MatchLevel("Maximum", levels), "English Maximum must not fall back to 5");
    }

    private static void PresetMappingLegacyLocaleLevels()
    {
        var levels = new[]
        {
            new Choice("0 - 仅存储", "0"), new Choice("1 - 最快压缩", "1"), new Choice("3 - 较快压缩", "3"),
            new Choice("5 - 标准压缩", "5"), new Choice("7 - 较高压缩", "7"), new Choice("9 - 极限压缩", "9"),
        };
        var expected = new[] { "0", "1", "3", "5", "7", "9" };
        // Actual Legacy.resw Resource4050..Resource4055 labels of the ten HelloZip locales.
        var locales = new (string Locale, string[] Labels)[]
        {
            ("zh-Hans", new[] { "仅存储", "极速压缩", "快速压缩", "标准压缩", "最大压缩", "极限压缩" }),
            ("en", new[] { "Store", "Fastest", "Fast", "Normal", "Maximum", "Ultra" }),
            ("de", new[] { "Speichern", "Schnellste", "Schnell", "Normal", "Maximum", "Ultra" }),
            ("el", new[] { "Αποθήκευση", "Πολύ γρήγορη", "Γρήγορη", "Κανονική", "Μέγιστη", "Απόλυτη" }),
            ("hu", new[] { "Raktár", "Leggyorsabb", "Gyors", "Normál", "Legnagyobb", "Ultra" }),
            ("it", new[] { "Nessuna", "Velocissima", "Veloce", "Normale", "Massima", "Ultra" }),
            ("nl", new[] { "Opslaan", "Snelst", "Snel", "Normaal", "Maximaal", "Ultra" }),
            ("pl", new[] { "Bez kompresji", "Najszybsza", "Szybka", "Normalna", "Maksymalna", "Ultra" }),
            ("pt-BR", new[] { "Armazenar", "Mais rápida", "Rápida", "Normal", "Máximo", "Ultra" }),
            ("sq", new[] { "Ruaj", "Më i shpejti", "I shpejtë", "Normal", "Maksimal", "Ultra" }),
        };
        foreach (var (locale, labels) in locales)
        {
            Equal(6, labels.Length, $"{locale} has six legacy level labels");
            for (var i = 0; i < labels.Length; i++)
                Equal(expected[i], PresetMapping.MatchLevel(labels[i], levels), $"{locale} legacy level '{labels[i]}'");
        }
    }

    private static void PresetMappingNumericLevels()
    {
        var levels = new[]
        {
            new Choice("0 - 仅存储", "0"), new Choice("1 - 最快压缩", "1"), new Choice("3 - 较快压缩", "3"),
            new Choice("5 - 标准压缩", "5"), new Choice("7 - 较高压缩", "7"), new Choice("9 - 极限压缩", "9"),
        };
        var cases = new (int Input, string Value)[]
        {
            (0, "0"), (1, "1"), (2, "3"), (3, "3"), (4, "5"), (5, "5"),
            (6, "7"), (7, "7"), (8, "9"), (9, "9"), (12, "9"), (22, "9"),
        };
        foreach (var (input, expected) in cases)
        {
            Equal(expected, PresetMapping.MapNumericLevel(input), $"MapNumericLevel({input})");
            Equal(expected, PresetMapping.MatchLevel(input.ToString(), levels), $"MatchLevel numeric {input}");
        }
        Equal("3", PresetMapping.MatchLevel("2 - 高速", levels), "unsupported numbered level buckets to 3");
        Equal("9", PresetMapping.MatchLevel("ZSTD 12", levels), "decorated Zstd level 12 buckets to 9");
        Equal((string?)null, PresetMapping.MatchLevel("", levels), "empty level text stays unmapped");
    }

    private static void PresetMappingStructuredOptions()
    {
        var parsed = PresetMapping.ParseLegacyStructuredOptions("level=5;method=LZMA2;solid=1;tm=1;tc=0;ta=1;fb=64;raw=s=off mt=on");
        Check(parsed.IsStructured, "1.2.0 generated options are structured");
        Equal("s=off mt=on", parsed.RawParameters, "structured raw value is extracted");
        Equal<bool?>(true, parsed.StoreMTime, "tm=1 parsed as true");
        Equal<bool?>(false, parsed.StoreCTime, "tc=0 parsed as false");
        Equal<bool?>(true, parsed.StoreATime, "ta=1 parsed as true");

        var withoutTimes = PresetMapping.ParseLegacyStructuredOptions("level=5;method=LZMA2;solid=1;raw=s=off mt=on");
        Check(withoutTimes.IsStructured, "generated without time tokens is still structured");
        Equal("s=off mt=on", withoutTimes.RawParameters, "raw extracted without time tokens");
        Check(withoutTimes.StoreMTime is null && withoutTimes.StoreCTime is null && withoutTimes.StoreATime is null,
            "missing tm/tc/ta stay null/default");

        var noRaw = PresetMapping.ParseLegacyStructuredOptions("level=5;method=LZMA2;solid=1");
        Check(noRaw.IsStructured, "generated without raw is structured");
        Equal("", noRaw.RawParameters, "structured options without raw yield empty raw");
        Check(noRaw.StoreMTime is null && noRaw.StoreCTime is null && noRaw.StoreATime is null,
            "structured options without time tokens leave times null");

        var rawOnly = PresetMapping.ParseLegacyStructuredOptions("s=off mt=on");
        Check(!rawOnly.IsStructured, "real legacy raw is not structured");
        Equal("s=off mt=on", rawOnly.RawParameters, "real legacy raw is preserved");
        Check(rawOnly.StoreMTime is null && rawOnly.StoreCTime is null && rawOnly.StoreATime is null,
            "real legacy raw carries no time values");

        // New 24-field presets carry explicit tri-states; explicit values win over generated Parameters.
        Equal<bool?>(false, PresetMapping.PreferExplicitTriState(false, true), "explicit false beats legacy true");
        Equal<bool?>(true, PresetMapping.PreferExplicitTriState(true, false), "explicit true beats legacy false");
        Equal<bool?>(true, PresetMapping.PreferExplicitTriState(null, true), "null falls back to legacy true");
        Equal<bool?>(false, PresetMapping.PreferExplicitTriState(null, false), "null falls back to legacy false");
        Check(PresetMapping.PreferExplicitTriState(null, null) is null, "null + null stays null/default");
    }

    private static void PresetMappingVolumeSupport()
    {
        var volumes = new[]
        {
            new Choice("不分卷", ""), new Choice("10 MB", "10m"), new Choice("16 MB", "16m"),
            new Choice("32 MB", "32m"), new Choice("64 MB", "64m"), new Choice("100 MB", "100m"),
            new Choice("256 MB", "256m"), new Choice("512 MB", "512m"), new Choice("1 GB", "1g"),
            new Choice("4 GB", "4g"),
        };
        foreach (var supported in new[] { "16m", "16 MB", "32m", "256m", "256 MB", "100 MB", "1 GB", "不分卷", "" })
            Check(PresetMapping.IsVolumeSupported(supported, volumes), $"volume should be supported: [{supported}]");
        foreach (var unsupported in new[] { "3m", "200 MB", "bogus" })
            Check(!PresetMapping.IsVolumeSupported(unsupported, volumes), $"volume should be unsupported: [{unsupported}]");
    }

    private static void OutputPathSafetyValidation()
    {
        var root = CreateTestRoot("output-safety");
        var inputDir = Path.Combine(root, "input");
        var siblingDir = Path.Combine(root, "input2");
        Directory.CreateDirectory(inputDir);
        Directory.CreateDirectory(siblingDir);
        var inputFile = Path.Combine(inputDir, "a.txt");
        File.WriteAllText(inputFile, "source");
        try
        {
            var inside = Path.Combine(inputDir, "a.7z");
            Check(OutputPathSafety.Validate([inputDir], [inside], deleteAfter: true) is not null,
                "output inside input directory is rejected with deleteAfter=true");
            Check(OutputPathSafety.Validate([inputDir], [inside], deleteAfter: false) is null,
                "output inside input directory is allowed with deleteAfter=false");
            Check(OutputPathSafety.Validate([inputFile], [inputFile], deleteAfter: false) is not null,
                "output equal to input file is always rejected (deleteAfter=false)");
            Check(OutputPathSafety.Validate([inputFile], [inputFile], deleteAfter: true) is not null,
                "output equal to input file is always rejected (deleteAfter=true)");
            var siblingOutput = Path.Combine(siblingDir, "a.7z");
            Check(OutputPathSafety.Validate([inputDir], [siblingOutput], deleteAfter: true) is null,
                "sibling directory sharing a name prefix is not treated as inside the input");
            var siblingFile = Path.Combine(root, "input.7z");
            Check(OutputPathSafety.Validate([inputDir], [siblingFile], deleteAfter: true) is null,
                "name-prefix sibling file is not treated as inside the input directory");
            var unrelated = Path.Combine(root, "other.7z");
            Check(OutputPathSafety.Validate([inputFile], [unrelated], deleteAfter: true) is null,
                "unrelated output is allowed");
            Check(OutputPathSafety.IsInsideDirectory(inside, inputDir), "IsInsideDirectory recognizes a child file");
            Check(!OutputPathSafety.IsInsideDirectory(siblingOutput, inputDir), "IsInsideDirectory ignores a sibling prefix");
            Check(OutputPathSafety.IsInsideDirectory(inputDir, inputDir), "IsInsideDirectory recognizes the directory itself");

            // Core PathSafety canonicalizes Win32 extended/device prefixes and trailing aliases.
            var extendedInputDir = @"\\?\" + inputDir;
            var extendedInside = @"\\?\" + inside;
            var extendedInputFile = @"\\?\" + inputFile;
            Check(OutputPathSafety.Validate([extendedInputDir], [inside], deleteAfter: true) is not null,
                "extended-length input directory alias is recognized when deleting sources");
            Check(OutputPathSafety.Validate([inputDir], [extendedInside], deleteAfter: true) is not null,
                "extended-length output alias is recognized as inside the input directory");
            Check(OutputPathSafety.Validate([extendedInputFile], [inputFile], deleteAfter: false) is not null,
                "extended-length input alias equal to the output file is rejected");
            Check(OutputPathSafety.Validate([inputFile], [inputFile + " "], deleteAfter: false) is not null,
                "trailing-space alias equal to the input file is rejected");
            Check(OutputPathSafety.Validate([inputFile], [inputFile + "."], deleteAfter: false) is not null,
                "trailing-dot alias equal to the input file is rejected");
            Check(OutputPathSafety.IsInsideDirectory(inside, extendedInputDir),
                "IsInsideDirectory recognizes an extended-length input directory alias");
            Check(OutputPathSafety.IsInsideDirectory(extendedInside, inputDir),
                "IsInsideDirectory recognizes an extended-length child file alias");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void OutputPathSafetyUniqueNames()
    {
        var root = CreateTestRoot("unique-path");
        try
        {
            var existing = Path.Combine(root, "data.7z");
            File.WriteAllText(existing, "original");
            var first = OutputPathSafety.MakeUniqueFilePath(existing);
            Check(!string.Equals(first, existing, StringComparison.OrdinalIgnoreCase), "existing path is never returned");
            Check(!File.Exists(first) && !Directory.Exists(first), "returned unique candidate does not exist");
            Equal(Path.Combine(root, "data.merged.7z"), first, "first unique candidate is name.merged.ext");

            File.WriteAllText(first, "occupied");
            var second = OutputPathSafety.MakeUniqueFilePath(existing);
            Check(!File.Exists(second) && !Directory.Exists(second), "second unique candidate does not exist");
            Check(!string.Equals(second, existing, StringComparison.OrdinalIgnoreCase) &&
                  !string.Equals(second, first, StringComparison.OrdinalIgnoreCase), "second candidate avoids both existing files");
            Equal(Path.Combine(root, "data (1).7z"), second, "second unique candidate uses name (1).ext");

            var fresh = Path.Combine(root, "fresh.7z");
            Equal(fresh, OutputPathSafety.MakeUniqueFilePath(fresh), "non-existing desired path is kept");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void DeleteSourcePolicyInsideInput()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", "policy-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "input");
        var file = Path.Combine(dir, "a.txt");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, Path.Combine(dir, "out.7z")),
            "output directly inside input directory");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, Path.Combine(dir, "sub", "out.7z")),
            "output in a subdirectory of the input directory");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, dir), "output equal to input directory");
        Check(DeleteSourcePolicy.IsOutputInsideInput(file, file), "output equal to input file");
        Check(DeleteSourcePolicy.IsOutputInsideInput(file, file.ToUpperInvariant()),
            "same path with different case");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, Path.Combine(dir.ToUpperInvariant(), "SUB", "out.7z")),
            "descendant with different case");
        Check(DeleteSourcePolicy.IsOutputInsideInput(@"\\?\" + dir, Path.Combine(dir, "sub", "out.7z")),
            "extended-length input directory alias is recognized");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, @"\\?\" + Path.Combine(dir, "out.7z")),
            "extended-length output alias is recognized");
        Check(DeleteSourcePolicy.IsOutputInsideInput(file, @"\\?\" + file),
            "extended-length same-file alias is recognized");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, Path.Combine(dir + ".", "out.7z")),
            "trailing-dot input directory alias is recognized");
        Check(!DeleteSourcePolicy.IsOutputInsideInput(dir, @"\\?\" + Path.Combine(root, "input2", "out.7z")),
            "extended-length sibling prefix is still not inside");
        Check(!DeleteSourcePolicy.IsOutputInsideInput(dir, Path.Combine(root, "input2", "out.7z")),
            "sibling sharing a name prefix is not inside");
        Check(!DeleteSourcePolicy.IsOutputInsideInput(dir, Path.Combine(root, "input.7z")),
            "name-prefix sibling file is not inside");
        Check(!DeleteSourcePolicy.IsOutputInsideInput(file, Path.Combine(root, "out.7z")),
            "unrelated output is not inside");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, null), "null output fails closed");
        Check(DeleteSourcePolicy.IsOutputInsideInput(dir, ""), "empty output fails closed");
        Check(DeleteSourcePolicy.IsOutputInsideInput("", Path.Combine(dir, "out.7z")), "empty input fails closed");
    }

    private static void DeleteSourcePolicyVolumeOptions()
    {
        Check(DeleteSourcePolicy.OptionsContainVolume("volume=100m"), "bare volume option");
        Check(DeleteSourcePolicy.OptionsContainVolume("level=5;method=LZMA2;volume=100m"), "volume among options");
        Check(DeleteSourcePolicy.OptionsContainVolume("Level=5; Method=LZMA2; VOLUME=1g"), "volume key is case-insensitive");
        Check(DeleteSourcePolicy.OptionsContainVolume("volume = 100m"), "volume key ignores surrounding spaces");
        Check(!DeleteSourcePolicy.OptionsContainVolume("level=5;method=LZMA2"), "no volume option");
        Check(!DeleteSourcePolicy.OptionsContainVolume("novolume=1"), "key prefix is not volume");
        Check(!DeleteSourcePolicy.OptionsContainVolume("raw=volume=100m"), "volume text inside raw is not a volume option");
        Check(!DeleteSourcePolicy.OptionsContainVolume(""), "empty options contain no volume");
        Check(!DeleteSourcePolicy.OptionsContainVolume(null), "null options contain no volume");
    }

    private static void DeleteSourcePolicyCanRecycle()
    {
        var root = CreateTestRoot("recycle-policy");
        try
        {
            var inputDir = Path.Combine(root, "input");
            Directory.CreateDirectory(inputDir);
            var sourceFile = Path.Combine(root, "source.txt");
            File.WriteAllText(sourceFile, "source");
            var goodOutput = Path.Combine(root, "out.7z");
            File.WriteAllText(goodOutput, "archive");
            var siblingOutput = Path.Combine(root, "input.7z");
            File.WriteAllText(siblingOutput, "archive");
            var insideOutput = Path.Combine(inputDir, "out.7z");
            File.WriteAllText(insideOutput, "archive");
            try
            {
                Check(DeleteSourcePolicy.CanRecycle(sourceFile, goodOutput),
                    "file source can be recycled when a real output exists outside its tree");
                Check(!DeleteSourcePolicy.CanRecycle(sourceFile, Path.Combine(root, "missing.7z")),
                    "missing output cannot recycle the source");
                Check(!DeleteSourcePolicy.CanRecycle(sourceFile, sourceFile),
                    "output equal to the source cannot recycle it");
                Check(!DeleteSourcePolicy.CanRecycle(inputDir, insideOutput),
                    "folder source cannot be recycled when output lies inside it");
                Check(DeleteSourcePolicy.CanRecycle(inputDir, siblingOutput),
                    "folder source can be recycled when output is a name-prefix sibling outside");
                Check(!DeleteSourcePolicy.CanRecycle(sourceFile, null), "null output cannot recycle");
                Check(!DeleteSourcePolicy.CanRecycle(sourceFile, ""), "empty output cannot recycle");
                Check(!DeleteSourcePolicy.CanRecycle(null, goodOutput), "null input cannot recycle");
            }
            finally
            {
                DeleteTestRoot(root);
            }
        }
        catch
        {
            DeleteTestRoot(root);
            throw;
        }
    }

    private static void DeleteSourcePolicyArchiveOutput()
    {
        var root = CreateTestRoot("archive-output");
        try
        {
            var basePath = Path.Combine(root, "out.7z");
            var firstVolume = basePath + ".001";
            Check(!DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: false, "level=5;method=LZMA2"),
                "missing base output without volume= is reported missing");
            Check(!DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: false, "volume=10m"),
                "missing first volume is reported missing even if the volume option is present");

            // Volume creation only produces "<output>.001/.002/…", never the base path itself.
            File.WriteAllBytes(firstVolume, [1, 2, 3]);
            Check(DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: false, "volume=10m"),
                "volume output exists when <output>.001 exists even though the base path does not");
            Check(DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: false, "level=5;VOLUME = 10m"),
                "volume detection is case-insensitive and ignores surrounding spaces");
            Check(!DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: false, "level=5"),
                "without volume= only the base path counts (missing here)");
            Check(!DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: true, "volume=10m"),
                "SFX creation checks the base exe path, not the .001 volume");

            // Base output exists: non-volume and SFX creation succeed.
            File.WriteAllBytes(basePath, [4, 5, 6]);
            Check(DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: false, "level=5"),
                "non-volume output exists when the base path exists");
            Check(DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: false, null),
                "null options check the base path");
            Check(DeleteSourcePolicy.ArchiveOutputExists(basePath, createSfx: true, "volume=10m"),
                "SFX output exists when the base .exe path exists even if options mention volume");
            var sfxPath = Path.Combine(root, "setup.exe");
            Check(!DeleteSourcePolicy.ArchiveOutputExists(sfxPath, createSfx: true, "volume=10m"),
                "missing SFX base output is reported missing");
            Check(!DeleteSourcePolicy.ArchiveOutputExists("", createSfx: false, "volume=10m"),
                "empty output path is never considered present");
            Check(!DeleteSourcePolicy.ArchiveOutputExists(null, createSfx: true, null),
                "null output path is never considered present");

            // Volume/SFX-aware CanRecycle: existence plus the existing path-safety rule.
            var inputDir = Path.Combine(root, "input");
            Directory.CreateDirectory(inputDir);
            var volumeBase = Path.Combine(root, "volumed.7z");
            File.WriteAllBytes(volumeBase + ".001", [7]);
            Check(DeleteSourcePolicy.CanRecycle(inputDir, volumeBase, createSfx: false, "volume=10m"),
                "volume output can recycle the source when the first volume exists outside its tree");
            Check(!DeleteSourcePolicy.CanRecycle(inputDir, Path.Combine(root, "missing.7z"), createSfx: false, "volume=10m"),
                "missing first volume cannot recycle the source");
            var regularOutput = Path.Combine(root, "regular.7z");
            File.WriteAllBytes(regularOutput, [8]);
            Check(DeleteSourcePolicy.CanRecycle(inputDir, regularOutput, createSfx: false, "level=5"),
                "regular output can recycle the source when the base file exists outside its tree");
            var sfxOutput = Path.Combine(root, "setup.exe");
            File.WriteAllBytes(sfxOutput, [9]);
            Check(DeleteSourcePolicy.CanRecycle(inputDir, sfxOutput, createSfx: true, "volume=10m"),
                "SFX output can recycle the source when the base exe exists outside its tree");
            var insideVolumeBase = Path.Combine(inputDir, "inside.7z");
            File.WriteAllBytes(insideVolumeBase + ".001", [10]);
            Check(!DeleteSourcePolicy.CanRecycle(inputDir, insideVolumeBase, createSfx: false, "volume=10m"),
                "volume output inside the source tree still blocks recycling");
            Check(!DeleteSourcePolicy.CanRecycle(inputDir, sfxOutput, createSfx: false, "volume=10m"),
                "volume output without a .001 is missing even if the base path exists");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void PathNameRulesRejectsUnsafe()
    {
        foreach (var name in new[]
                 {
                     "..", ".", "...", "folder.", "folder ", "", "   ",
                     "CON", "NUL.txt", "com1.log", "LPT9", "CON.txt", "bad:name", "a\\b", "a/b",
                     "CONIN$", "CONOUT$.txt", "clock$", "COM¹", "com².log", "LPT³", "lpt¹.txt",
                 })
        {
            Check(!PathNameRules.IsValidSubfolderName(name), $"unsafe subfolder name rejected: [{name}]");
        }
        Check(!PathNameRules.IsValidSubfolderName(null), "null subfolder name rejected");
    }

    private static void PathNameRulesAcceptsNormal()
    {
        // Leading spaces are legal in a Windows directory name; only trailing spaces/dots alias another name.
        foreach (var name in new[] { "压缩文件", "报告 2026", "我的资料.v2", "folder", "CONSOLE", "COM10", " folder", "  leading space" })
            Check(PathNameRules.IsValidSubfolderName(name), $"valid subfolder name accepted: [{name}]");
    }
}
