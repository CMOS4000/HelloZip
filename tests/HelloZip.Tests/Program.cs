using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;
using HelloZip;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core.Storage;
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
        Run("OutputPathSafety validates delete-after output relationships", OutputPathSafetyValidation);
        Run("OutputPathSafety returns non-existing unique paths", OutputPathSafetyUniqueNames);
        Run("DeleteSourcePolicy detects outputs inside inputs", DeleteSourcePolicyInsideInput);
        Run("DeleteSourcePolicy recognizes volume options", DeleteSourcePolicyVolumeOptions);
        Run("DeleteSourcePolicy only recycles when output is safe", DeleteSourcePolicyCanRecycle);
        Run("DeleteSourcePolicy recognizes volume and SFX archive outputs", DeleteSourcePolicyArchiveOutput);
        Run("PathNameRules rejects unsafe subfolder names", PathNameRulesRejectsUnsafe);
        Run("PathNameRules accepts ordinary Chinese folder names", PathNameRulesAcceptsNormal);
        Run("Single-instance payloads reject null and oversized arguments", SingleInstancePayloadValidation);
        Run("Smart Extract destinations never escape the output root", SmartExtractDestinationsStayInsideRoot);
        Run("SourceDeletionService reports per-item failures and missing paths", SourceDeletionServiceReportsFailures);
        Run("Stream output names wrap *.tar with a single suffix", StreamOutputNamesWrapTarWithoutDuplication);
        Run("Combine default output uses a safe stem inside the volume folder", CombineDefaultOutputUsesSafeStem);
        Run("Single-instance pipe server identity is verified (same user only)", SingleInstancePipeServerIdentity);
        Run("Single-instance loopback forwards validated args to the same-user primary", SingleInstancePipeLoopback);
        Run("Completion delete state keeps the remaining count and the refresh flag", CompletionDeleteStateTransitions);
        Run("Completion dialog exposes partial-delete state with a dynamic confirm count", CompletionDialogPartialDeletionState);
        Run("CreateArchiveWindow stream outputs include .tar for folders and multiple inputs", CreateDialogStreamOutputNamesMatchTarWrap);
        Run("CreateArchiveWindow stream outputs stay consistent for single files and *.tar names", CreateDialogSingleFileStreamNames);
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
        var tag = SingleInstance.CurrentIdentityTag;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? string.Empty;
        var sidHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];
        var sessionId = Process.GetCurrentProcess().SessionId.ToString(CultureInfo.InvariantCulture);
        Equal($"u{sidHash}.s{sessionId}", tag, "identity tag derives from the current user SID and logon session id");
        Equal($@"Local\HelloZip.SingleInstance.{tag}", registryNames.MutexName, "registry mutex name is scoped to user + session");
        Equal($"HelloZip.SingleInstance.{tag}.Pipe", registryNames.PipeName, "registry pipe name is scoped to user + session");
        Check(registryNames.MutexName != @"Local\HelloZip.SingleInstance", "legacy machine-global mutex name is no longer used");
        Check(registryNames.PipeName != "HelloZip.SingleInstance.Pipe", "legacy machine-global pipe name is no longer used");
        Equal(scopeANames, scopeANormNames, "path normalization keeps the same scope");
        Check(scopeANames.MutexName != registryNames.MutexName && scopeANames.PipeName != registryNames.PipeName,
            "isolated scope never collides with registry scope");
        Check(scopeANames.MutexName != scopeBNames.MutexName && scopeANames.PipeName != scopeBNames.PipeName,
            "distinct data-dir scopes derive distinct names");
        Check(scopeANames.MutexName.StartsWith($@"Local\HelloZip.SingleInstance.{tag}.", StringComparison.Ordinal),
            "isolated mutex name keeps the user/session scope and adds the data-dir hash");
        Check(scopeANames.PipeName.StartsWith($"HelloZip.SingleInstance.{tag}.Pipe.", StringComparison.Ordinal),
            "isolated pipe name keeps the user/session scope and adds the data-dir hash");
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
        Equal(19, ArchiveOptionBuilder.GetLevelTiers("zstd", "ZSTD").Max(t => t.Level), "zstd UI max tier is 19");
        Equal(19, ArchiveOptionBuilder.GetLevelTiers("7z", "ZSTD").Max(t => t.Level), "7z+ZSTD UI max tier is 19");
        Equal(ArchiveOptionBuilder.LevelTierKind.UltraFast, ArchiveOptionBuilder.GetLevelTiers("brotli", "BROTLI")[0].Kind, "brotli level 0 maps to UltraFast");
        foreach (var fmt in ArchiveOptionBuilder.WritableFormats)
        {
            foreach (var method in ArchiveOptionBuilder.GetSupportedMethods(fmt.Name))
            {
                var def = int.Parse(ArchiveOptionBuilder.GetDefaultLevel(fmt.Name, method));
                Check(ArchiveOptionBuilder.GetLevelTiers(fmt.Name, method).Any(t => t.Level == def),
                    $"{fmt.Name}/{method} default level {def} must exist in UI tiers");
            }
        }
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

    private static void SingleInstancePayloadValidation()
    {
        var valid = SingleInstance.TryParseArguments("[\"--open\",\"C:\\\\a b\\\\x.zip\"]");
        Check(valid is not null && valid.Length == 2 && valid[0] == "--open" && valid[1] == @"C:\a b\x.zip",
            "a valid forwarded payload still parses");
        var max = SingleInstance.TryParseArguments("[\"" + new string('x', 32767) + "\"]");
        Check(max is not null && max.Length == 1 && max[0].Length == 32767, "an argument at the length limit is accepted");
        var noArgs = SingleInstance.TryParseArguments("[]");
        Check(noArgs is not null && noArgs.Length == 0, "an empty forwarded list means activate the primary window");

        string[] invalid =
        [
            "[null]",
            "null",
            "[null,\"a\"]",
            "[\"a\",null]",
            "{\"a\":1}",
            "not json",
            "\"str\"",
            "[1,2]",
            "[[]]",
            "[\"" + new string('x', 32768) + "\"]",
            "[" + string.Join(",", Enumerable.Repeat("\"a\"", 2049)) + "]",
        ];
        foreach (var payload in invalid)
        {
            Check(SingleInstance.TryParseArguments(payload) is null,
                $"invalid forwarded payload must be rejected: {payload[..Math.Min(payload.Length, 48)]}");
        }
        Check(SingleInstance.TryParseArguments(null) is null, "null payload rejected");
        Check(SingleInstance.TryParseArguments("   ") is null, "blank payload rejected");
        var empty = SingleInstance.TryParseArguments("[\"\"]");
        Check(empty is not null && empty.Length == 1 && empty[0] == "", "bounded empty string element is rejected by AppOptions, not by the parser");
    }

    private static void SmartExtractDestinationsStayInsideRoot()
    {
        var root = CreateTestRoot("smart-extract");
        var baseOut = Path.Combine(root, "downloads");
        var dottedBase = Path.Combine(root, "my.downloads.v1");
        Directory.CreateDirectory(baseOut);
        Directory.CreateDirectory(dottedBase);
        try
        {
            foreach (var name in new[] { "...zip", "...7z", "..zip", "....zip", ".. .zip", "foo...zip", "foo .zip" })
            {
                var archive = Path.Combine(baseOut, name);
                var destination = SmartExtractPlanner.ResolveDestination(baseOut, null, archive, createSubfolder: true);
                Check(PathSafety.IsSameOrDescendant(destination, baseOut), $"{name} destination must stay inside baseOut: {destination}");
                Check(!PathSafety.IsSamePath(destination, baseOut), $"{name} must create a subfolder");
                Check(!Path.GetRelativePath(baseOut, destination).StartsWith("..", StringComparison.Ordinal),
                    $"{name} relative destination must not climb out of the root");
                Equal(Path.Combine(baseOut, "Extracted"), destination, $"{name} falls back to the safe folder name");
            }
            Equal(Path.Combine(baseOut, "report"),
                SmartExtractPlanner.ResolveDestination(baseOut, null, Path.Combine(baseOut, "report.zip"), createSubfolder: true),
                "normal archive keeps its stem");
            Equal(Path.GetFullPath(baseOut),
                SmartExtractPlanner.ResolveDestination(baseOut, null, Path.Combine(baseOut, "...zip"), createSubfolder: false),
                "no-subfolder mode stays at baseOut");

            var groupRoot = SmartExtractPlanner.ResolveGroupRoot(baseOut);
            Equal(Path.Combine(baseOut, "downloads"), groupRoot, "group root is the safe leaf under baseOut");
            Equal(groupRoot,
                SmartExtractPlanner.ResolveDestination(baseOut, groupRoot, Path.Combine(baseOut, "normal.7z"), createSubfolder: false),
                "group root is used when no subfolder is created");
            var inGroup = SmartExtractPlanner.ResolveDestination(baseOut, groupRoot, Path.Combine(baseOut, "...7z"), createSubfolder: true);
            Equal(Path.Combine(groupRoot, "Extracted"), inGroup, "hostile archive inside the group root uses the safe folder name");
            Check(PathSafety.IsSameOrDescendant(inGroup, groupRoot), "group destination stays inside the group root");

            var dottedGroup = SmartExtractPlanner.ResolveGroupRoot(dottedBase);
            Equal(Path.Combine(dottedBase, "my.downloads.v1"), dottedGroup, "a dotted leaf keeps its full name for the group folder");
            var dottedChild = SmartExtractPlanner.ResolveDestination(dottedBase, dottedGroup, Path.Combine(dottedBase, "normal.zip"), createSubfolder: true);
            Equal(Path.Combine(dottedGroup, "normal"), dottedChild, "group destination stays inside the dotted group folder");

            // A base directory whose leaf is an alias of "." / ".." must not climb out either.
            var aliasBase = Path.Combine(root, "alias", "leaf");
            var aliased = SmartExtractPlanner.ResolveDestination(aliasBase, null, Path.Combine(aliasBase, "...zip"), createSubfolder: true);
            Check(PathSafety.IsSameOrDescendant(aliased, aliasBase), "alias base still contains the resolved destination");
            Check(PathSafety.IsSameOrDescendant(SmartExtractPlanner.ResolveGroupRoot(aliasBase), aliasBase),
                "group root stays under an aliased base directory");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void SourceDeletionServiceReportsFailures()
    {
        var root = CreateTestRoot("source-deletion");
        try
        {
            var file = Path.Combine(root, "a.txt");
            var dir = Path.Combine(root, "folder");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "inside.txt"), "x");
            File.WriteAllText(file, "source");
            var missing = Path.Combine(root, "missing.txt");

            var permanent = SourceDeletionService.Delete([file, dir, missing], toRecycleBin: false);
            Check(permanent.Succeeded, "permanent deletion succeeds for files and folders");
            Equal(2, permanent.DeletedCount, "deleted count");
            Equal(1, permanent.MissingCount, "already-missing item is counted separately");
            Equal(0, permanent.FailedCount, "no failures");
            Check(!File.Exists(file) && !Directory.Exists(dir), "items are really deleted");

            var retry = SourceDeletionService.Delete([file, dir, missing], toRecycleBin: false);
            Check(retry.Succeeded && retry.DeletedCount == 0 && retry.MissingCount == 3,
                "retry after success treats already-deleted items as missing, not as failures");

            // Failure seam: one item throws, the other is still processed, details are returned.
            var keep = Path.Combine(root, "keep.txt");
            var alsoKeep = Path.Combine(root, "also-keep.txt");
            File.WriteAllText(keep, "a");
            File.WriteAllText(alsoKeep, "b");
            var attempts = new List<string>();
            var partial = SourceDeletionService.DeleteCore([keep, alsoKeep], toRecycleBin: true, deleteOne: path =>
            {
                attempts.Add(path);
                if (string.Equals(path, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("file is in use");
                File.Delete(path);
            });
            Check(!partial.Succeeded, "partial failure is not reported as success");
            Equal(1, partial.DeletedCount, "the other item is still deleted");
            Equal(1, partial.FailedCount, "one failure is reported");
            Equal(Path.GetFullPath(keep), partial.Failures[0].Path, "the failed path is reported");
            Check(partial.Failures[0].Message.Contains("file is in use", StringComparison.Ordinal), "the failure message is preserved");
            Equal(2, attempts.Count, "every existing item is attempted");
            Check(File.Exists(keep) && !File.Exists(alsoKeep), "the failed item stays on disk, the successful one is gone");

            // A delete that silently leaves the item behind must not be reported as success.
            var stubborn = Path.Combine(root, "stubborn.txt");
            File.WriteAllText(stubborn, "still here");
            var silent = SourceDeletionService.DeleteCore([stubborn], toRecycleBin: true, deleteOne: _ => { });
            Check(!silent.Succeeded && silent.FailedCount == 1, "a no-op delete is verified and reported as failure");
            Check(File.Exists(stubborn), "the stubborn item is still there");

            // Recycle-mode missing path never touches the shell: already gone is not a failure.
            var recycleMissing = SourceDeletionService.Delete([Path.Combine(root, "nope.txt")], toRecycleBin: true);
            Check(recycleMissing.Succeeded && recycleMissing.MissingCount == 1, "missing path in recycle mode is already gone");

            // Duplicate inputs (case-insensitive) are attempted once.
            File.WriteAllText(keep, "c");
            var seen = 0;
            var duplicates = SourceDeletionService.DeleteCore([keep, keep.ToUpperInvariant()], toRecycleBin: false, deleteOne: path =>
            {
                seen++;
                File.Delete(path);
            });
            Equal(1, seen, "duplicate paths are attempted once");
            Check(duplicates.Succeeded && duplicates.DeletedCount == 1, "duplicate success is counted once");

            // An empty entry is a reported failure, not a silent skip.
            var blank = SourceDeletionService.Delete(["  "], toRecycleBin: false);
            Check(!blank.Succeeded && blank.FailedCount == 1, "blank path is reported as a failure");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void StreamOutputNamesWrapTarWithoutDuplication()
    {
        var plain = OutputPathSafety.ResolveStreamOutputName("report", "zstd");
        Equal("report.zst", plain.FileName, "ordinary stream name");
        Check(!plain.WrapWithTar, "ordinary stream name is a bare stream");
        var keepExtension = OutputPathSafety.ResolveStreamOutputName("report.txt", "zstd");
        Equal("report.txt.zst", keepExtension.FileName, "typed extension is kept for a bare stream");
        Check(!keepExtension.WrapWithTar, "report.txt.zst is a bare stream");
        var alreadySuffixed = OutputPathSafety.ResolveStreamOutputName("report.zst", "zstd");
        Equal("report.zst", alreadySuffixed.FileName, "existing stream suffix is not doubled");
        Check(!alreadySuffixed.WrapWithTar, "already-suffixed stream name does not wrap");

        var tar = OutputPathSafety.ResolveStreamOutputName("report.tar", "zstd");
        Equal("report.tar.zst", tar.FileName, "*.tar name gets only the stream extension appended");
        Check(tar.WrapWithTar, "*.tar name requests a TAR layer");
        var compound = OutputPathSafety.ResolveStreamOutputName("report.tar.zst", "zstd");
        Equal("report.tar.zst", compound.FileName, "compound name is kept as-is");
        Check(compound.WrapWithTar, "compound *.tar.zst name requests a TAR layer");
        var upper = OutputPathSafety.ResolveStreamOutputName("REPORT.TAR", "gzip");
        Equal("REPORT.TAR.gz", upper.FileName, "uppercase .TAR is recognized");
        Check(upper.WrapWithTar, "uppercase .TAR requests a TAR layer");
        var forced = OutputPathSafety.ResolveStreamOutputName("bundle", "zstd", tarRequired: true);
        Equal("bundle.tar.zst", forced.FileName, "directories/multiple inputs get .tar.<ext>");
        Check(forced.WrapWithTar, "forced wrap flag");
        var forcedTar = OutputPathSafety.ResolveStreamOutputName("bundle.tar", "gzip", tarRequired: true);
        Equal("bundle.tar.gz", forcedTar.FileName, "forced wrap never duplicates a .tar already present");
        var sevenZip = OutputPathSafety.ResolveStreamOutputName("report.tar", "7z");
        Equal("report.tar", sevenZip.FileName, "non-stream format keeps the name");
        Check(!sevenZip.WrapWithTar, "non-stream format never wraps");

        var root = CreateTestRoot("stream-targets");
        try
        {
            var dir = Path.Combine(root, "folder.tar");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(root, "single.tar");
            File.WriteAllText(file, "payload");
            var plainFile = Path.Combine(root, "plain.txt");
            File.WriteAllText(plainFile, "payload");
            var alreadyStream = Path.Combine(root, "already.zst");
            File.WriteAllText(alreadyStream, "payload");
            var alreadyCompound = Path.Combine(root, "already.tar.zst");
            File.WriteAllText(alreadyCompound, "payload");

            var dirTarget = OutputPathSafety.GetIndividualOutputTarget(dir, root, "zstd");
            Equal(Path.Combine(root, "folder.tar.zst"), dirTarget.OutputPath,
                "directory already ending in .tar gets a single .tar.zst suffix");
            Check(dirTarget.WrapWithTar, "directories always wrap in CompressEach");
            var fileTarget = OutputPathSafety.GetIndividualOutputTarget(file, root, "zstd");
            Equal(Path.Combine(root, "single.tar.zst"), fileTarget.OutputPath, "file named *.tar keeps a single .tar.zst name");
            Check(fileTarget.WrapWithTar, "file named *.tar is wrapped like the CLI");
            var plainTarget = OutputPathSafety.GetIndividualOutputTarget(plainFile, root, "zstd");
            Equal(Path.Combine(root, "plain.txt.zst"), plainTarget.OutputPath, "ordinary file keeps its extension");
            Check(!plainTarget.WrapWithTar, "ordinary file stays a bare stream");
            var streamTarget = OutputPathSafety.GetIndividualOutputTarget(alreadyStream, root, "zstd");
            Equal(Path.Combine(root, "already.zst.zst"), streamTarget.OutputPath,
                "per-item compression never chooses the input stream file as its own output");
            Check(!streamTarget.WrapWithTar, "recompressed .zst input stays a bare stream");
            var compoundTarget = OutputPathSafety.GetIndividualOutputTarget(alreadyCompound, root, "zstd");
            Equal(Path.Combine(root, "already.tar.zst.zst"), compoundTarget.OutputPath,
                "per-item compression never reuses a compound .tar.zst input path");
            Check(!compoundTarget.WrapWithTar, "recompressed .tar.zst input stays a bare stream");
            var sevenTarget = OutputPathSafety.GetIndividualOutputTarget(plainFile, root, "7z");
            Equal(Path.Combine(root, "plain.7z"), sevenTarget.OutputPath, "non-stream individual output strips the extension");
            var sfxTarget = OutputPathSafety.GetIndividualOutputTarget(plainFile, root, "7z", createSfx: true);
            Equal(Path.Combine(root, "plain.exe"), sfxTarget.OutputPath, "SFX individual output uses .exe");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void CombineDefaultOutputUsesSafeStem()
    {
        var root = CreateTestRoot("combine-default");
        var work = Path.Combine(root, "work");
        Directory.CreateDirectory(work);
        try
        {
            var hostile = Path.Combine(work, "...001");
            var output = OutputPathSafety.GetCombineDefaultOutput(hostile);
            Equal(Path.Combine(work, "Archive"), output, "hostile ...001 falls back to a safe name in the same folder");
            Equal(work, Path.GetDirectoryName(output), "output stays in the volume directory");
            Check(!Path.GetRelativePath(work, output).StartsWith("..", StringComparison.Ordinal),
                "output does not climb out of the volume directory");

            var named = Path.Combine(work, "data.zip.001");
            Equal(Path.Combine(work, "data.zip"), OutputPathSafety.GetCombineDefaultOutput(named),
                "ordinary volume merges to its unsuffixed name");
            File.WriteAllText(Path.Combine(work, "data.zip"), "existing");
            Equal(Path.Combine(work, "data.merged.zip"), OutputPathSafety.GetCombineDefaultOutput(named),
                "an existing target is never overwritten");

            var dotted = Path.Combine(work, "archive.7z.001");
            Equal(Path.Combine(work, "archive.7z"), OutputPathSafety.GetCombineDefaultOutput(dotted), "dotted stem is preserved");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void SingleInstancePipeServerIdentity()
    {
        var sid = SingleInstance.CurrentUserSid;
        Check(!string.IsNullOrWhiteSpace(sid), "the current user SID is available");
        var wrongSid = string.Equals(sid, "S-1-5-18", StringComparison.OrdinalIgnoreCase) ? "S-1-5-19" : "S-1-5-18";

        var pipeName = "HelloZip.Tests.PipeIdentity." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(
            pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var waitForClient = server.WaitForConnectionAsync();
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
        client.Connect(3000);
        Check(waitForClient.Wait(5000), "the test pipe server accepted the client");

        Check(SingleInstance.IsPipeServerOwnedBySid(client.SafePipeHandle, sid),
            "a same-user local named pipe server is recognized as the legitimate primary");
        Check(!SingleInstance.IsPipeServerOwnedBySid(client.SafePipeHandle, wrongSid),
            "a server running as another SID is rejected");
        Check(!SingleInstance.IsPipeServerOwnedBySid(null, sid), "a null pipe handle is rejected");
        using var invalid = new SafePipeHandle(new IntPtr(-1), ownsHandle: false);
        Check(!SingleInstance.IsPipeServerOwnedBySid(invalid, sid), "an invalid pipe handle is rejected");
        Check(!SingleInstance.IsPipeServerOwnedBySid(client.SafePipeHandle, null), "a null expected SID is rejected");
        Check(!SingleInstance.IsPipeServerOwnedBySid(client.SafePipeHandle, ""), "an empty expected SID is rejected");

        // A valid handle that is not a named pipe must be rejected (fail closed).
        var tempFile = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", "not-a-pipe-" + Guid.NewGuid().ToString("N") + ".txt");
        Directory.CreateDirectory(Path.GetDirectoryName(tempFile)!);
        File.WriteAllText(tempFile, "x");
        try
        {
            using var file = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var fakePipe = new SafePipeHandle(file.SafeFileHandle.DangerousGetHandle(), ownsHandle: false);
            Check(!SingleInstance.IsPipeServerOwnedBySid(fakePipe, sid), "a non-pipe handle is rejected");
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }

        // Process-level checks: current process matches, missing process and wrong SID are rejected.
        var currentPid = (uint)Environment.ProcessId;
        Check(SingleInstance.IsProcessOwnedBySid(currentPid, sid), "the current process token belongs to the current user");
        Check(!SingleInstance.IsProcessOwnedBySid(currentPid, wrongSid), "the current process does not match another SID");
        Check(!SingleInstance.IsProcessOwnedBySid(0, sid), "process id 0 is rejected");
        Check(!SingleInstance.IsProcessOwnedBySid(0xFFFFFFF0u, sid), "a missing process is rejected");
        Check(!SingleInstance.IsProcessOwnedBySid(currentPid, null), "a null expected SID is rejected");
        Check(!SingleInstance.IsProcessOwnedBySid(currentPid, ""), "an empty expected SID is rejected");
    }

    private static void SingleInstancePipeLoopback()
    {
        var scope = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", "pipe-loopback-" + Guid.NewGuid().ToString("N"));
        using var primary = new SingleInstance(enabled: true, scope);
        Check(primary.IsPrimary, "the test primary owns its isolated scope");
        using var received = new ManualResetEventSlim(false);
        string[]? got = null;
        Exception? handlerError = null;
        primary.ArgumentsReceived += args =>
        {
            try
            {
                got = args;
                received.Set();
            }
            catch (Exception exception)
            {
                handlerError = exception;
            }
        };

        var sent = false;
        for (var attempt = 0; attempt < 60 && !sent; attempt++)
        {
            sent = SingleInstance.TrySendToPrimary(["--open", "C:\\测试 路径\\a.zip"], scope);
            if (!sent) Thread.Sleep(50);
        }
        Check(sent, "TrySendToPrimary forwards to the same-user primary once its verified pipe server is listening");
        Check(received.Wait(5000), "the primary received the forwarded arguments");
        if (handlerError is not null) throw handlerError;
        Equal(2, got!.Length, "forwarded argument count");
        Equal("--open", got[0], "forwarded first argument");
        Equal("C:\\测试 路径\\a.zip", got[1], "forwarded second argument");

        // An empty argument list (the "activate the running instance" launch) is still accepted.
        received.Reset();
        got = null;
        var sentEmpty = false;
        for (var attempt = 0; attempt < 60 && !sentEmpty; attempt++)
        {
            sentEmpty = SingleInstance.TrySendToPrimary([], scope);
            if (!sentEmpty) Thread.Sleep(50);
        }
        Check(sentEmpty, "an empty activation payload is forwarded to the verified primary");
        Check(received.Wait(5000), "the primary received the empty activation");
        Equal(0, got!.Length, "the empty activation keeps an empty argument array");
    }

    private static void CompletionDeleteStateTransitions()
    {
        var partialResult = new SourceDeletionResult(
            DeletedCount: 2, MissingCount: 1, Failures: [new SourceDeletionFailure("C:\\x\\b.txt", "file is in use")]);
        var outcome = OperationDeleteResult.FromDeletion(partialResult);
        Check(!outcome.Succeeded, "a partial failure outcome is not success");
        Equal(2, outcome.DeletedCount, "deleted count is carried for the list refresh");
        Equal(1, outcome.RemainingCount, "only failed items remain to be retried");

        var successResult = new SourceDeletionResult(DeletedCount: 1, MissingCount: 2, Failures: []);
        var success = OperationDeleteResult.FromDeletion(successResult);
        Check(success.Succeeded, "full success is reported as success");
        Equal(1, success.DeletedCount, "success keeps the deleted count");
        Equal(0, success.RemainingCount, "success clears the remaining count");

        var state = new OperationDeleteState(5);
        Equal(5, state.RemainingCount, "initial remaining count");
        Check(!state.DeletedAny && !state.Completed, "a fresh state has done nothing");
        state.Record(outcome);
        Check(state.DeletedAny && !state.Completed, "partial failure: refresh flag on, not completed");
        Equal(1, state.RemainingCount, "remaining count follows the failed items");
        state.Record(new OperationDeleteResult(false, 0, 1));
        Check(state.DeletedAny && !state.Completed, "a retry that fails again stays retryable and keeps DeletedAny");
        Equal(1, state.RemainingCount, "still one item remaining");
        state.Record(new OperationDeleteResult(true, 1, 0));
        Check(state.Completed && state.DeletedAny, "the final success completes the action");
        Equal(0, state.RemainingCount, "no items remain after success");

        // Nothing deleted because everything was already missing: complete, but no refresh is needed.
        var missingOnly = new OperationDeleteState(3);
        missingOnly.Record(new OperationDeleteResult(true, 0, 0));
        Check(missingOnly.Completed && !missingOnly.DeletedAny, "all-missing success is complete without a deletion refresh");

        // Nothing deleted and everything failed: not complete, count unchanged.
        var nothingDone = new OperationDeleteState(2);
        nothingDone.Record(new OperationDeleteResult(false, 0, 2));
        Check(!nothingDone.Completed && !nothingDone.DeletedAny && nothingDone.RemainingCount == 2,
            "total failure keeps the state retryable with the same count");
    }

    private static void CompletionDialogPartialDeletionState()
    {
        EnsureWpfApplication();
        var sequence = new Queue<OperationDeleteResult>();
        sequence.Enqueue(new OperationDeleteResult(Succeeded: false, DeletedCount: 2, RemainingCount: 3));
        sequence.Enqueue(new OperationDeleteResult(Succeeded: true, DeletedCount: 3, RemainingCount: 0));
        var options = new OperationCompleteOptions(
            "Done", "C:\\out", "summary",
            DeleteButtonText: "Delete sources",
            DeleteConfirmTitle: "Delete sources",
            DeleteConfirmButtonText: "Delete",
            OnDelete: () => sequence.Dequeue(),
            DeleteDoneText: "Sources deleted.",
            DeleteConfirmMessageFactory: count => $"Confirm deleting {count} remaining item(s)?",
            DeleteItemCount: 5);
        var dialog = new OperationCompleteDialog(null, options);
        try
        {
            Equal(5, dialog.RemainingCount, "the dialog starts with the number of source items");
            Equal("Confirm deleting 5 remaining item(s)?", dialog.BuildDeleteConfirmMessage(),
                "the first confirmation uses the initial count");
            // Apply what DeleteButton_Click records after OnDelete (the click itself would show a
            // modal confirmation dialog, which a headless test cannot click).
            dialog.ApplyDeleteOutcome(sequence.Dequeue());
            Check(dialog.DeletedAny, "a partial failure still marks DeletedAny so the caller refreshes its list");
            Check(!dialog.DeletedItems, "a partial failure is not the completed success state");
            Equal(3, dialog.RemainingCount, "remaining count after the partial failure");
            Equal("Confirm deleting 3 remaining item(s)?", dialog.BuildDeleteConfirmMessage(),
                "the retry confirmation shows the remaining count, not the original total");
            Check(dialog.DeleteButton.IsEnabled, "the delete button stays enabled for a retry after a partial failure");
            dialog.ApplyDeleteOutcome(sequence.Dequeue());
            Check(dialog.DeletedAny && dialog.DeletedItems, "the retry completes the delete action");
            Equal(0, dialog.RemainingCount, "no items remain after the retry succeeds");
            Check(!dialog.DeleteButton.IsEnabled, "the delete button is disabled after completion");
            Equal("Sources deleted.", dialog.ActionStatusText.Text, "the done text is shown only when the action completes");
            Check(dialog.ActionStatusText.Visibility == Visibility.Visible, "the done text becomes visible when the action completes");
        }
        finally
        {
            dialog.Close();
        }
    }

    private static void EnsureWpfApplication()
    {
        if (Application.Current is not null)
            return;
        // The real dialogs resolve StaticResources from App.xaml, so the WPF tests load the app's
        // resource dictionary once. OnStartup/OnExit do not run because no dispatcher loop is started.
        var app = new HelloZip.Program();
        app.InitializeComponent();
    }

    private static CreateArchiveWindow SelectStreamFormat(CreateArchiveWindow window, string format)
    {
        var choice = window.FormatCombo.ItemsSource.Cast<Choice>()
            .First(c => string.Equals(c.Value, format, StringComparison.Ordinal));
        window.FormatCombo.SelectedItem = choice;
        return window;
    }

    private static string BuildOutputPath(CreateArchiveWindow window)
        => (string)typeof(CreateArchiveWindow)
            .GetMethod("BuildOutputPath", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(window, null)!;

    private static bool RequiresTarWrap(CreateArchiveWindow window)
        => (bool)typeof(CreateArchiveWindow)
            .GetProperty("RequiresTarWrap", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(window)!;

    private static void CreateDialogStreamOutputNamesMatchTarWrap()
    {
        EnsureWpfApplication();
        var root = CreateTestRoot("create-dialog-stream");
        using var session = new AppSession(new InMemoryRegistryBackend());
        try
        {
            var dir = Path.Combine(root, "mydir");
            Directory.CreateDirectory(dir);
            var a = Path.Combine(root, "a.txt");
            var b = Path.Combine(root, "b.txt");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");

            foreach (var (format, extension) in new[] { ("zstd", "zst"), ("gzip", "gz") })
            {
                var dirWindow = SelectStreamFormat(new CreateArchiveWindow(null, session, [dir]), format);
                try
                {
                    var suffix = dirWindow.SuffixText.Text;
                    var preview = dirWindow.OutputPreviewText.Text;
                    var build = BuildOutputPath(dirWindow);
                    Check(RequiresTarWrap(dirWindow), $"{format}: a directory input requires TAR wrapping");
                    Equal($".tar.{extension}", suffix, $"{format}: directory suffix badge");
                    Equal(Path.Combine(root, $"mydir.tar.{extension}"), build,
                        $"{format}: the directory output name carries the .tar suffix");
                    Check(preview.EndsWith(build, StringComparison.Ordinal),
                        $"{format}: the preview resolves to the same output path ({preview})");
                }
                finally
                {
                    dirWindow.Close();
                }

                var multiWindow = SelectStreamFormat(new CreateArchiveWindow(null, session, [a, b]), format);
                try
                {
                    var suffix = multiWindow.SuffixText.Text;
                    var preview = multiWindow.OutputPreviewText.Text;
                    var build = BuildOutputPath(multiWindow);
                    Check(RequiresTarWrap(multiWindow), $"{format}: multiple inputs require TAR wrapping");
                    Equal($".tar.{extension}", suffix, $"{format}: multi-input suffix badge");
                    var expected = Path.Combine(root, Path.GetFileName(root) + $".tar.{extension}");
                    Equal(expected, build, $"{format}: the multi-input output name carries the .tar suffix");
                    Check(preview.EndsWith(build, StringComparison.Ordinal),
                        $"{format}: the multi-input preview resolves to the same output path");
                }
                finally
                {
                    multiWindow.Close();
                }
            }
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void CreateDialogSingleFileStreamNames()
    {
        EnsureWpfApplication();
        var root = CreateTestRoot("create-dialog-single");
        using var session = new AppSession(new InMemoryRegistryBackend());
        try
        {
            var report = Path.Combine(root, "report.txt");
            File.WriteAllText(report, "report");
            var window = SelectStreamFormat(new CreateArchiveWindow(null, session, [report]), "zstd");
            try
            {
                Equal("report.txt", window.NameBox.Text, "switching to a stream format keeps the source file extension in the name");
                Equal(".zst", window.SuffixText.Text, "a plain single file shows the bare stream suffix");
                Check(!RequiresTarWrap(window), "a plain single file stays a bare stream");
                var plainBuild = BuildOutputPath(window);
                Equal(Path.Combine(root, "report.txt.zst"), plainBuild, "plain single file output is report.txt.zst");
                Check(window.OutputPreviewText.Text.EndsWith(plainBuild, StringComparison.Ordinal),
                    "the single-file preview matches the bare stream output");

                window.NameBox.Text = "bundle.tar";
                Equal(".zst", window.SuffixText.Text, "an explicit .tar name only needs the stream extension appended");
                Check(RequiresTarWrap(window), "an explicit .tar name requires TAR wrapping");
                var tarBuild = BuildOutputPath(window);
                Equal(Path.Combine(root, "bundle.tar.zst"), tarBuild, "bundle.tar becomes bundle.tar.zst without doubling .tar");
                Check(window.OutputPreviewText.Text.EndsWith(tarBuild, StringComparison.Ordinal),
                    "the preview matches the .tar-wrapped output");

                window.NameBox.Text = "bundle.tar.zst";
                Equal(".tar.zst", window.SuffixText.Text, "a full compound name shows the compound suffix");
                Check(RequiresTarWrap(window), "a full compound name requires TAR wrapping");
                Equal(Path.Combine(root, "bundle.tar.zst"), BuildOutputPath(window), "an existing .tar.zst name is not duplicated");
                Check(window.OutputPreviewText.Text.EndsWith(Path.Combine(root, "bundle.tar.zst"), StringComparison.Ordinal),
                    "the preview keeps the compound name");

                window.NameBox.Text = "bundle";
                Equal(".zst", window.SuffixText.Text, "a plain name returns to the bare stream suffix");
                Check(!RequiresTarWrap(window), "a plain name with a single file does not wrap");
                Equal(Path.Combine(root, "bundle.zst"), BuildOutputPath(window), "a plain name becomes bundle.zst");
            }
            finally
            {
                window.Close();
            }

            // A directory whose name already ends in .tar still gets exactly one .tar in the output name.
            var tarDir = Path.Combine(root, "folder.tar");
            Directory.CreateDirectory(tarDir);
            var dirWindow = SelectStreamFormat(new CreateArchiveWindow(null, session, [tarDir]), "zstd");
            try
            {
                Check(RequiresTarWrap(dirWindow), "a directory input always wraps");
                // Switching format strips the recognized archive suffix from the name ("folder"),
                // so the default output is the usual "<name>.tar.zst" with a single .tar layer.
                Equal(Path.Combine(root, "folder.tar.zst"), BuildOutputPath(dirWindow),
                    "a directory named *.tar gets a single .tar.zst output name");
                // If the user types the ".tar" back in, only the stream extension is appended.
                dirWindow.NameBox.Text = "folder.tar";
                Equal(".zst", dirWindow.SuffixText.Text, "an explicit *.tar directory name only shows the appended stream extension");
                Equal(Path.Combine(root, "folder.tar.zst"), BuildOutputPath(dirWindow),
                    "an explicit *.tar directory name still yields a single .tar.zst suffix");
            }
            finally
            {
                dirWindow.Close();
            }
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }
}
