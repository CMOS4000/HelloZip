using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using HelloZip;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core;
using HelloZip.Core.Diagnostics;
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
        Run("Operation gate admits one lease at a time and queues the next waiter in order", OperationGateExclusivity);
        Run("Command dispatcher enforces the busy gate and error boundary", CommandDispatcherGateAndErrorBoundary);
        Run("MainWindow busy gate rejects reentry, unlocks the root layout and queues forwarded work", MainWindowOperationGate);
        Run("Navigation service tracks back/forward stacks, limits and recent history", NavigationServiceBackForwardAndHistory);
        Run("Navigation service parses archive addresses and paths", NavigationServiceParsesAddresses);
        Run("Archive session controller opens, projects and resets archive state", ArchiveSessionControllerOpenProjectReset);
        Run("Archive session controller exposes mutation guards and password needs", ArchiveSessionControllerGuardsAndEncryption);
        Run("Archive session controller preserves prefixes and keeps state on open failures", ArchiveSessionControllerPrefixAndFailureState);
        Run("Archive session controller retries credentials with attempt limits", ArchiveSessionControllerPasswordRetries);
        Run("File operation service renames files and directories safely", FileOperationServiceRenames);
        Run("File operation service creates folders with name validation", FileOperationServiceNewFolder);
        Run("File operation service plans paste/drop transfers and clipboard clearing", FileOperationServiceTransferPlanning);
        Run("File operation service deletes filesystem items and reports failures", FileOperationServiceDelete);
        Run("FileSystem list service enumerates metadata in the background and honors cancellation", FileSystemListServiceBackgroundAndCancellation);
        Run("MainWindow discards stale directory loads and keeps the view on cancellation", MainWindowDirectoryLoadsDiscardStaleAndCanceledResults);
        Run("MainWindow keeps the open archive view when opening fails or is cancelled", MainWindowArchiveOpenFailureAndCancelKeepView);
        Run("Archive session controller async open retries credentials at most three times", ArchiveSessionControllerAsyncOpenRetries);
        Run("MainWindow async archive open prompts for passwords on the UI thread", MainWindowAsyncOpenPromptsOnUiThread);
        Run("MainWindow More menu and shortcut help contracts", MoreMenuAndShortcutHelpContracts);
        Run("Theme and XAML accessibility contracts", AccessibilityStyleContracts);
        Run("Localization keys used by code and XAML exist in both resw files", LocalizationKeysConsistent);
        Run("Diagnostics report from session redacts and pins backends", DiagnosticsReportFromSession);
        Run("User flow: open archive, extract conflicts, completion dialog deletes archive", UserFlowOpenExtractConflictsAndCompleteDialog);
        Run("User flow: startup --open A then forwarded --open B (including during a headless command)", UserFlowStartupOpenAndForwardedOpen);
        Run("User flow: overwriting the open archive reopens it (single and individual)", UserFlowOverwriteOpenArchiveReopens);
        Run("User flow: case-only rename of a file and a directory", UserFlowCaseOnlyRenameFileAndDirectory);
        Run("User flow: deleting the open archive after extraction exits archive mode", UserFlowDeleteOpenArchiveAfterExtractExitsArchiveMode);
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
        var tzst = OutputPathSafety.ResolveStreamOutputName("bundle.tzst", "zstd");
        Equal("bundle.tzst", tzst.FileName, "shared TAR alias .tzst is kept for zstd");
        Check(tzst.WrapWithTar, ".tzst requests a TAR layer like the CLI");
        var tzstForced = OutputPathSafety.ResolveStreamOutputName("bundle.tzst", "zstd", tarRequired: true);
        Equal("bundle.tzst", tzstForced.FileName, ".tzst is not doubled for directory inputs");
        Check(tzstForced.WrapWithTar, "forced .tzst keeps the TAR layer");
        var tgz = OutputPathSafety.ResolveStreamOutputName("bundle.tgz", "gzip");
        Equal("bundle.tgz", tgz.FileName, "shared TAR alias .tgz is kept for gzip");
        Check(tgz.WrapWithTar, ".tgz requests a TAR layer like the CLI");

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

    private static void OperationGateExclusivity()
    {
        var gate = new OperationGate();
        Check(!gate.IsBusy, "a fresh gate is idle");
        var first = gate.TryEnter();
        Check(first is not null && gate.IsBusy, "the first caller acquires the gate");
        Check(gate.TryEnter() is null, "a second caller is rejected while the gate is held");
        var waiting = gate.EnterAsync();
        Check(!waiting.IsCompleted, "a queued caller waits instead of being rejected");
        first!.Dispose();
        Check(waiting.IsCompleted, "disposing the active lease hands the gate to the queued caller");
        var second = waiting.GetAwaiter().GetResult();
        Check(gate.IsBusy && gate.TryEnter() is null, "the queued caller now owns the gate");

        // A late/duplicate dispose of the previous owner must not release the new owner's lease.
        first.Dispose();
        Check(gate.IsBusy, "a stale lease cannot release a newer lease");
        second.Dispose();
        Check(!gate.IsBusy, "the owning lease releases the gate");

        // Waiters are admitted FIFO and a TryEnter cannot steal a handed-off lease.
        var owner = gate.TryEnter()!;
        var w1 = gate.EnterAsync();
        var w2 = gate.EnterAsync();
        owner.Dispose();
        var l1 = w1.GetAwaiter().GetResult();
        Check(!w2.IsCompleted, "the second waiter is not admitted before the first releases");
        Check(gate.TryEnter() is null, "TryEnter cannot barge ahead of a queued waiter");
        l1.Dispose();
        var l2 = w2.GetAwaiter().GetResult();
        Check(gate.TryEnter() is null, "the second waiter owns the gate");
        l2.Dispose();
        Check(!gate.IsBusy, "the last waiter releases the gate");

        // Close(): queued waiters are cancelled and later entries are refused, while a lease
        // that is already active still releases normally.
        var closing = new OperationGate();
        var active = closing.TryEnter()!;
        var q1 = closing.EnterAsync();
        var q2 = closing.EnterAsync();
        closing.Close();
        Check(q1.IsCanceled && q2.IsCanceled, "closing the gate cancels every queued waiter");
        Check(closing.TryEnter() is null && closing.EnterAsync().IsCanceled,
            "after close no new waiter can acquire or queue");
        active.Dispose();
        Check(!closing.IsBusy, "a lease active at close still releases the gate");
    }

    private static void CommandDispatcherGateAndErrorBoundary()
    {
        var gate = new OperationGate();
        var busyStates = new List<bool>();
        var errors = new List<string>();
        var busyNotices = 0;
        var cancelledViews = 0;
        var commands = new CommandDispatcher(
            gate,
            () => cancelledViews++,
            busy => busyStates.Add(busy),
            (exception, title) => errors.Add(title + ":" + exception.Message),
            () => busyNotices++);

        commands.ExecuteSafeAsync(() => Task.CompletedTask).GetAwaiter().GetResult();
        Check(busyStates.SequenceEqual(new[] { true, false }), "async command brackets work with busy on/off");
        Check(cancelledViews == 1, "async command cancels pending view requests");

        var lease = gate.TryEnter()!;
        var ran = false;
        commands.ExecuteSafeAsync(() => { ran = true; return Task.CompletedTask; }).GetAwaiter().GetResult();
        Check(!ran && busyNotices == 1, "busy gate rejects a second command with the busy notice");
        commands.ExecuteExclusive(() => ran = true);
        Check(!ran && busyNotices == 2, "exclusive command also rejects while busy");
        commands.ExecuteNavigation(() => ran = true);
        Check(!ran && busyNotices == 2, "navigation is silently ignored while busy");
        lease.Dispose();

        commands.ExecuteSafeAsync(() => Task.FromException(new InvalidOperationException("boom")), "Title")
            .GetAwaiter().GetResult();
        Check(errors.Count == 1 && errors[0] == "Title:boom", "errors are reported through the boundary");
        Check(busyStates[^1] == false, "busy is cleared after a failed command");

        var held = gate.TryEnter()!;
        var queuedRan = false;
        var queued = commands.ExecuteWhenIdleAsync(() => { queuedRan = true; return Task.CompletedTask; });
        Check(!queuedRan && !queued.IsCompleted, "queued command waits for the active lease");
        held.Dispose();
        Check(queued.Wait(5000), "queued command completes after the lease is released");
        Check(queuedRan, "queued command executed");
    }

    private static void MainWindowOperationGate()
    {
        EnsureWpfApplication();
        // Match the real app: WPF installs a DispatcherSynchronizationContext, so awaits in
        // window code resume on the UI thread.
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var session = new AppSession(new InMemoryRegistryBackend());
        var window = new MainWindow(session, AppOptions.Parse([]));
        try
        {
            var notices = 0;
            var ran = 0;
            window.BusyNoticeSink = () => notices++;
            window.ExecuteExclusive(() =>
            {
                Check(window.RootLayout is { IsEnabled: false },
                    "the root layout is disabled while an operation owns the gate");
                window.ExecuteExclusive(() => ran++);
                window.ExecuteSafeAsync(() => { ran++; return Task.CompletedTask; })
                    .GetAwaiter().GetResult();
                Check((notices, ran) is (2, 0),
                    "both a sync and an async reentry are rejected with a busy notice");
            });
            Check(window.RootLayout.IsEnabled, "the root layout is enabled again after the operation");
            Equal(0, ran, "no rejected entry point ran its body");
            Equal(2, notices, "each rejected entry point informs the user");

            window.ExecuteExclusive(() => ran++);
            Equal(1, ran, "a later operation can acquire the gate again");

            // Real toolbar/context entry points must all be gated, not just the wrappers.
            notices = 0;
            window.ExecuteExclusive(() =>
            {
                var methods = new (string Name, object?[] Args)[]
                {
                    ("AddButton_Click", [null, new RoutedEventArgs()]),
                    ("ExtractButton_Click", [null, new RoutedEventArgs()]),
                    ("TestButton_Click", [null, new RoutedEventArgs()]),
                    ("DeleteButton_Click", [null, new RoutedEventArgs()]),
                    ("ContextMenuItem_Click", [new System.Windows.Controls.MenuItem { Tag = "delete" }, new RoutedEventArgs()]),
                };
                foreach (var (name, args) in methods)
                {
                    var method = typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
                    method.Invoke(window, args);
                }
            });
            Equal(5, notices, "each busy toolbar/context entry point reports busy instead of running");

            // A one-shot forwarded/startup command waits for the current lease rather than
            // being rejected like a manual reentry.
            var gate = (OperationGate)typeof(MainWindow)
                .GetField("_operationGate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var held = gate.TryEnter()!;
            var queuedRan = 0;
            var queued = window.ExecuteWhenIdleAsync(() => { queuedRan++; return Task.CompletedTask; });
            Check(!queued.IsCompleted && queuedRan == 0, "a forwarded command waits while the gate is held");
            held.Dispose();
            // The continuation must resume on the WPF dispatcher (the real app has a
            // DispatcherSynchronizationContext); this test has no dispatcher loop, so pump it.
            var pump = new DispatcherFrame();
            queued.ContinueWith(_ => pump.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(pump);
            queued.GetAwaiter().GetResult();
            Equal(1, queuedRan, "the forwarded command runs after the operation releases the gate");
            Check(window.RootLayout.IsEnabled, "the queued command restores the root layout when it finishes");

            // A focus target requested while the layout is disabled must not throw and is
            // applied when the gate releases (the inline rename box uses FocusWhenIdle).
            window.ExecuteExclusive(() => window.FocusWhenIdle(window.FileList));
            Check(window.RootLayout.IsEnabled, "a queued focus target still restores the enabled layout");
        }
        finally
        {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void NavigationServiceBackForwardAndHistory()
    {
        var nav = new NavigationService();
        nav.RecordTarget("", "a");
        Equal(0, nav.BackCount, "empty current target does not push");
        nav.RecordTarget("a", "A");
        Equal(0, nav.BackCount, "same target (case-insensitive) does not push");
        nav.RecordTarget("a", "b");
        Equal(1, nav.BackCount, "moving to a new target pushes the previous one");
        Equal(0, nav.ForwardCount, "new navigation clears the forward stack");

        var visited = new List<string>();
        var moved = nav.NavigateBack("b", target =>
        {
            visited.Add(target);
            nav.RecordTarget("b", "ignored-during-back");
        });
        Check(moved, "back with an entry navigates");
        Equal("a", visited.Single(), "back pops the previous target");
        Equal(0, nav.BackCount, "back pops the back stack");
        Equal(1, nav.ForwardCount, "back pushes current onto the forward stack");
        Equal(0, nav.BackCount, "recording a target during back is suppressed");

        visited.Clear();
        moved = nav.NavigateBack("a", target => visited.Add(target));
        Check(!moved, "back with an empty stack returns false");
        Equal(0, visited.Count, "empty back stack does not navigate");

        moved = nav.NavigateForward("a", target => visited.Add(target));
        Check(moved, "forward with an entry navigates");
        Equal("b", visited.Single(), "forward pops the forward target");
        Equal(1, nav.BackCount, "forward pushes current onto the back stack");
        Equal(0, nav.ForwardCount, "forward pops the forward stack");

        var limitNav = new NavigationService();
        for (var i = 0; i < 70; i++)
            limitNav.RecordTarget($"dir{i}", $"dir{i + 1}");
        Equal(64, limitNav.BackCount, "back stack is capped at 64 entries");
        var popped = new List<string>();
        while (limitNav.BackCount > 0)
        {
            var current = popped.Count == 0 ? "dir70" : popped[^1];
            Check(limitNav.NavigateBack(current, target => popped.Add(target)), "back pops until empty");
        }
        Equal(64, popped.Count, "all 64 retained entries are navigable");
        Equal("dir69", popped[0], "newest entry is first");
        Equal("dir6", popped[^1], "oldest entries beyond 64 were trimmed");

        nav.PushHistory("one");
        nav.PushHistory("two");
        nav.PushHistory("ONE");
        Equal(2, nav.History.Count, "history de-duplicates case-insensitively");
        Equal("ONE", nav.History[0], "recent history moves the entry to the front");
        Equal("two", nav.History[1], "older history stays after the newest");
        for (var i = 0; i < 30; i++)
            nav.PushHistory("item" + i);
        Equal(24, nav.History.Count, "recent history is capped at 24 entries");
        Equal("item29", nav.History[0], "newest history is first");
        nav.ClearBackForward();
        Equal(0, nav.BackCount + nav.ForwardCount, "clearing back/forward resets both stacks");
    }

    private static void NavigationServiceParsesAddresses()
    {
        foreach (var raw in new string?[] { null, "", "   ", "\"\"" })
            Equal(NavigationAddressKind.Empty, NavigationService.ParseAddress(raw).Kind, $"empty address [{raw}]");

        var archive = NavigationService.ParseAddress(@"C:\archives\demo.7z :: /sub/dir/");
        Equal(NavigationAddressKind.Archive, archive.Kind, "archive address kind");
        Equal(@"C:\archives\demo.7z", archive.ArchivePath, "archive path");
        Equal("sub/dir/", archive.Prefix, "archive prefix");
        Check(!archive.ArchivePathMissing, "archive path present");

        var root = NavigationService.ParseAddress(@"  ""C:\archives\demo.7z :: /""  ");
        Equal(NavigationAddressKind.Archive, root.Kind, "quoted archive root");
        Equal("", root.Prefix, "archive root has an empty prefix");
        var backslash = NavigationService.ParseAddress(@"C:\a.zip :: \sub\dir");
        Equal("sub/dir/", backslash.Prefix, "backslashes are normalized and a trailing slash is added");
        var missing = NavigationService.ParseAddress(":: /");
        Check(missing.Kind == NavigationAddressKind.Archive && missing.ArchivePathMissing, "trimmed :: / is reported as a missing archive path");
        var missingWithSpace = NavigationService.ParseAddress("  ::  / ");
        Check(missingWithSpace.ArchivePathMissing, ":: with whitespace is reported as a missing archive path");
        var path = NavigationService.ParseAddress(@"  C:\folder  ");
        Equal(NavigationAddressKind.Path, path.Kind, "plain path kind");
        Equal(@"C:\folder", path.Text, "plain path text is trimmed");
        Equal(@"C:\a.zip :: /sub/dir", NavigationService.ArchiveAddressForPrefix(@"C:\a.zip", "sub/dir/"), "archive display address trims the trailing slash");
        Equal(@"C:\a.zip :: /", NavigationService.ArchiveAddressForPrefix(@"C:\a.zip", ""), "archive root display address");
    }

    private static void ArchiveSessionControllerOpenProjectReset()
    {
        var root = CreateTestRoot("archive-session");
        try
        {
            var archivePath = Path.Combine(root, "demo.7z");
            var entries = new List<EntryInfo>
            {
                TestEntry(0, "sub/", isDirectory: true),
                TestEntry(1, "sub/a.txt", size: 10),
                TestEntry(2, "sub/b.zip", size: 20),
                TestEntry(3, "sub/a.txt", size: 99),
                TestEntry(4, "root.txt", size: 30),
                TestEntry(5, "empty/", isDirectory: true),
                TestEntry(6, "empty/child.txt", size: 1),
                TestEntry(7, "", isDirectory: false),
                TestEntry(8, "sub\\nested\\file.txt", size: 40),
            };
            var session = new FakeArchiveSession { Entries = entries, FormatName = "7z" };
            var engine = new FakeArchiveEngine { OpenHandler = (_, _) => session };
            var controller = new ArchiveSessionController();
            var errors = new List<(string Message, string Title)>();
            var prompts = new List<(string Title, string Message)>();
            var recorded = new List<string>();
            var callbacks = CreateOpenCallbacks(errors, prompts, recorded);

            var result = controller.OpenArchive(engine, archivePath, null, promptOnFailure: true, preservePrefix: false, callbacks);
            Check(result.Success, "open succeeds");
            Check(!result.RestoreAddress, "success does not restore the address text");
            Equal(ArchiveViewMode.Archive, controller.Mode, "controller enters archive mode");
            Equal(Path.GetFullPath(archivePath), controller.ArchivePath, "archive path stored as a full path");
            Equal(entries.Count, controller.ArchiveEntries.Count, "entries are cached");
            Equal(1, recorded.Count, "navigation target is recorded");
            Equal(Path.GetFullPath(archivePath) + " :: /", recorded[0], "root navigation target");
            Equal(0, errors.Count, "no errors");
            Equal(0, prompts.Count, "no password prompt");
            Equal("", controller.ArchivePassword, "no password stored");

            var rootView = controller.GetVisibleEntries();
            Equal(3, rootView.Count, "root view lists deduplicated top-level entries");
            Equal("sub", rootView[0].Name, "first directory name");
            Check(rootView[0].IsDirectory && rootView[0].RelativePath == "sub", "directory relative path");
            Equal("root.txt", rootView[1].Name, "file entry name");
            Check(!rootView[1].IsDirectory && rootView[1].Size == 30 && rootView[1].ArchiveIndex == 4, "file metadata");
            Equal("root.txt", rootView[1].RelativePath, "file relative path");
            Equal("empty", rootView[2].Name, "second directory name");

            controller.ArchivePrefix = "sub/";
            var subView = controller.GetVisibleEntries();
            Equal(3, subView.Count, "subdirectory view lists direct files and nested directories");
            Equal("a.txt", subView[0].Name, "deduplicated direct file");
            Equal("sub/a.txt", subView[0].RelativePath, "direct file keeps its archive relative path");
            Equal("b.zip", subView[1].Name, "second direct file");
            Check(subView[1].IsArchive, "zip entry is marked as an archive");
            Equal("nested", subView[2].Name, "backslash path projects a nested directory");
            Check(subView[2].IsDirectory && subView[2].RelativePath == "sub/nested", "nested directory relative path");

            controller.ArchivePrefix = "sub/nested/";
            Equal("sub/", controller.GetParentPrefix(), "parent prefix of a nested directory");
            controller.ArchivePrefix = "sub/";
            Equal("", controller.GetParentPrefix(), "parent prefix of a top-level directory");
            controller.ArchivePrefix = "";
            Equal("", controller.GetParentPrefix(), "parent prefix of the archive root");
            Equal("sub/nested/", controller.EnterDirectoryPrefix("sub/nested"), "directory prefix builder");

            controller.Reset();
            Check(session.Disposed, "reset disposes the open archive");
            Equal(ArchiveViewMode.FileSystem, controller.Mode, "reset returns to file-system mode");
            Check(controller.Archive is null && controller.ArchivePath.Length == 0 && controller.ArchivePassword.Length == 0 &&
                  controller.ArchivePrefix.Length == 0 && controller.ArchiveEntries.Count == 0, "reset clears all archive fields");

            var session2 = new FakeArchiveSession { Entries = entries, FormatName = "zip" };
            engine.OpenHandler = (_, _) => session2;
            Check(controller.OpenArchive(engine, archivePath, "pwd", promptOnFailure: false, preservePrefix: false, callbacks).Success,
                "second open succeeds");
            controller.ArchivePrefix = "sub/";
            controller.ReleaseLiveArchiveForRewrite();
            Check(session2.Disposed, "release disposes the live archive");
            Check(controller.Archive is null, "release clears the live archive reference");
            Equal(ArchiveViewMode.Archive, controller.Mode, "release keeps archive mode for reopen");
            Equal(Path.GetFullPath(archivePath), controller.ArchivePath, "release keeps the archive path");
            Equal("sub/", controller.ArchivePrefix, "release keeps the prefix");
            Equal("pwd", controller.ArchivePassword, "release keeps the password");
            Equal(entries.Count, controller.ArchiveEntries.Count, "release keeps cached entries");
            controller.Reset();
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void ArchiveSessionControllerGuardsAndEncryption()
    {
        var root = CreateTestRoot("archive-session-guards");
        try
        {
            var controller = new ArchiveSessionController();
            Check(!controller.CanMutateOpenArchive, "a fresh controller cannot mutate an archive");
            Check(!controller.NeedsPassword, "a fresh controller needs no password");

            var errors = new List<(string Message, string Title)>();
            var prompts = new List<(string Title, string Message)>();
            var recorded = new List<string>();
            var callbacks = CreateOpenCallbacks(errors, prompts, recorded);

            FakeArchiveSession? currentSession = null;
            var engine = new FakeArchiveEngine { OpenHandler = (_, _) => currentSession! };

            void Open(string fileName, string format, bool headersEncrypted = false, bool encryptedEntry = false)
            {
                var path = Path.Combine(root, fileName);
                currentSession = new FakeArchiveSession
                {
                    FormatName = format,
                    HeadersEncrypted = headersEncrypted,
                    Entries = encryptedEntry ? [TestEntry(0, "secret.txt", encrypted: true)] : [TestEntry(0, "plain.txt")],
                };
                Check(controller.OpenArchive(engine, path, null, promptOnFailure: false, preservePrefix: false, callbacks).Success,
                    $"open {fileName} ({format})");
            }

            Open("demo.7z", "7z");
            Check(controller.CanMutateOpenArchive, "plain 7z archive is mutable");
            Check(!controller.NeedsPassword, "plain archive needs no password");
            Open("demo.zip", "zip");
            Check(controller.CanMutateOpenArchive, "plain zip archive is mutable");
            Open("demo.rar", "rar");
            Check(!controller.CanMutateOpenArchive, "non 7z/zip archive is read-only");
            Open("setup.exe", "7z");
            Check(!controller.CanMutateOpenArchive, "SFX .exe container is read-only");
            Open("setup.exe.", "7z");
            Check(!controller.CanMutateOpenArchive, "SFX .exe with a trailing dot is read-only");
            Open("setup.sfx", "zip");
            Check(!controller.CanMutateOpenArchive, "SFX .sfx container is read-only");
            Open("encrypted.7z", "7z", encryptedEntry: true);
            Check(controller.NeedsPassword, "encrypted entry requires a password");
            Open("headers.7z", "7z", headersEncrypted: true);
            Check(controller.NeedsPassword, "encrypted headers require a password");
            controller.Reset();
            Check(!controller.CanMutateOpenArchive && !controller.NeedsPassword, "reset clears mutation and password guards");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void ArchiveSessionControllerPrefixAndFailureState()
    {
        var root = CreateTestRoot("archive-session-prefix");
        try
        {
            var pathA = Path.Combine(root, "a.7z");
            var pathB = Path.Combine(root, "b.7z");
            var fullA = Path.GetFullPath(pathA);
            var fullB = Path.GetFullPath(pathB);
            var entriesWithSub = new List<EntryInfo>
            {
                TestEntry(0, "sub/", isDirectory: true),
                TestEntry(1, "sub/file.txt", size: 5),
                TestEntry(2, "other.txt", size: 6),
            };
            var entriesWithoutSub = new List<EntryInfo> { TestEntry(0, "other.txt", size: 6) };
            var sessions = new Queue<FakeArchiveSession>();
            FakeArchiveSession Enqueue(IReadOnlyList<EntryInfo> entries)
            {
                var session = new FakeArchiveSession { Entries = entries, FormatName = "7z" };
                sessions.Enqueue(session);
                return session;
            }

            var engine = new FakeArchiveEngine { OpenHandler = (_, _) => sessions.Dequeue() };
            var controller = new ArchiveSessionController();
            var errors = new List<(string Message, string Title)>();
            var prompts = new List<(string Title, string Message)>();
            var recorded = new List<string>();
            var callbacks = CreateOpenCallbacks(errors, prompts, recorded);

            var session1 = Enqueue(entriesWithSub);
            Check(controller.OpenArchive(engine, pathA, null, promptOnFailure: true, preservePrefix: false, callbacks).Success,
                "initial open succeeds");
            Equal(fullA + " :: /", recorded[^1], "initial navigation target");

            controller.ArchivePrefix = "sub/";
            var session2 = Enqueue(entriesWithSub);
            Check(controller.OpenArchive(engine, pathA, null, promptOnFailure: true, preservePrefix: true, callbacks).Success,
                "F5 reopen succeeds");
            Equal("sub/", controller.ArchivePrefix, "F5 reopen preserves the existing subdirectory prefix");
            Equal(fullA + " :: /sub", recorded[^1], "F5 navigation target keeps the prefix");
            Check(session1.Disposed && !session2.Disposed, "reopen disposes only the previous session");

            var session3 = Enqueue(entriesWithoutSub);
            Check(controller.OpenArchive(engine, pathA, null, promptOnFailure: true, preservePrefix: true, callbacks).Success,
                "reopen without the subdirectory succeeds");
            Equal("", controller.ArchivePrefix, "missing subdirectory clears the preserved prefix");
            Equal(fullA + " :: /", recorded[^1], "cleared prefix navigates to the archive root");
            Check(session2.Disposed && !session3.Disposed, "second reopen disposes the previous session");

            controller.ArchivePrefix = "sub/";
            var session4 = Enqueue(entriesWithSub);
            Check(controller.OpenArchive(engine, pathB, null, promptOnFailure: true, preservePrefix: true, callbacks).Success,
                "opening a different archive succeeds");
            Equal("", controller.ArchivePrefix, "a different archive never keeps the previous prefix");
            Equal(fullB + " :: /", recorded[^1], "different archive navigation target");
            Check(session3.Disposed && !session4.Disposed, "switching archives disposes the previous session");

            var recordedBeforeFailure = recorded.Count;
            engine.OpenHandler = (_, _) => throw new HelloZipException("corrupt archive", ErrorSemantics.HResultFileCorrupt);
            var failed = controller.OpenArchive(engine, pathB, null, promptOnFailure: false, preservePrefix: false, callbacks);
            Check(!failed.Success && failed.RestoreAddress, "failed open reports failure and restores the address");
            Equal(recordedBeforeFailure, recorded.Count, "failed open does not record navigation");
            Equal(1, errors.Count, "failed open reports one error");
            Equal(LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"), errors[0].Title, "failed open error title");
            Equal(ArchiveViewMode.Archive, controller.Mode, "failed open keeps archive mode");
            Equal(fullB, controller.ArchivePath, "failed open keeps the archive path");
            Check(ReferenceEquals(session4, controller.Archive), "failed open keeps the live archive");
            Check(!session4.Disposed, "failed open does not dispose the live archive");
            Equal(entriesWithSub.Count, controller.ArchiveEntries.Count, "failed open keeps cached entries");

            errors.Clear();
            engine.OpenHandler = (_, _) => throw new IOException("boom");
            var genericFailed = controller.OpenArchive(engine, pathB, null, promptOnFailure: true, preservePrefix: false, callbacks);
            Check(!genericFailed.Success && genericFailed.RestoreAddress, "unexpected failure restores the address");
            Equal(LocalizationService.F("Msg.OpenArchiveFailed", "无法打开压缩包：{0}", "boom"), errors[0].Message, "unexpected failure message");
            Check(ReferenceEquals(session4, controller.Archive) && controller.Mode == ArchiveViewMode.Archive,
                "unexpected failure keeps the current archive state");

            errors.Clear();
            var nullEngine = controller.OpenArchive(null, pathB, null, promptOnFailure: true, preservePrefix: false, callbacks);
            Check(!nullEngine.Success && !nullEngine.RestoreAddress, "missing engine fails without restoring the address");
            Equal(LocalizationService.T("Common.EngineNotReady", "7z.dll 引擎尚未就绪。"), errors[0].Message, "missing engine message");

            errors.Clear();
            var emptyPath = controller.OpenArchive(engine, "   ", null, promptOnFailure: true, preservePrefix: false, callbacks);
            Check(!emptyPath.Success && emptyPath.RestoreAddress, "empty path fails and restores the address");
            Equal(LocalizationService.T("Msg.ArchivePathEmpty", "压缩包路径为空。"), errors[0].Message, "empty path message");
            controller.Reset();
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void ArchiveSessionControllerPasswordRetries()
    {
        var root = CreateTestRoot("archive-session-passwords");
        try
        {
            var archivePath = Path.Combine(root, "secret.7z");
            var fullPath = Path.GetFullPath(archivePath);
            var session = new FakeArchiveSession { Entries = [TestEntry(0, "secret.txt", encrypted: true)] };

            // Wrong password, then the retry succeeds on the second prompt (third attempt).
            var engine = new FakeArchiveEngine
            {
                OpenHandler = (_, password) =>
                {
                    if (!string.Equals(password, "secret", StringComparison.Ordinal))
                        throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                    return session;
                },
            };
            var controller = new ArchiveSessionController();
            var errors = new List<(string Message, string Title)>();
            var prompts = new List<(string Title, string Message)>();
            var recorded = new List<string>();
            var replies = new Queue<string?>();
            replies.Enqueue("bad");
            replies.Enqueue("secret");
            var callbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => replies.Count > 0 ? replies.Dequeue() : null);

            var result = controller.OpenArchive(engine, archivePath, null, promptOnFailure: true, preservePrefix: false, callbacks);
            Check(result.Success, "retry with the correct password succeeds");
            Equal(3, engine.OpenCalls, "open is attempted three times");
            Equal(2, prompts.Count, "the user is prompted twice");
            Equal(0, errors.Count, "a successful retry shows no error");
            Equal("secret", controller.ArchivePassword, "the working password is cached");
            Equal("secret", engine.PasswordsSeen[2], "third attempt uses the second entered password");
            Equal(LocalizationService.T("Common.EnterPasswordTitle", "输入密码"), prompts[0].Title, "first prompt title");
            Equal(LocalizationService.F("Msg.ArchiveNeedsPassword", "压缩包“{0}”需要密码：", Path.GetFileName(fullPath)),
                prompts[0].Message, "first prompt message");
            Equal(fullPath + " :: /", recorded[^1], "navigation target after password retry");

            // Three attempts maximum: only two prompts, then the error is shown.
            var limitEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure),
            };
            var limitController = new ArchiveSessionController();
            errors.Clear();
            prompts.Clear();
            recorded.Clear();
            var limitReplies = new Queue<string?>();
            limitReplies.Enqueue("p1");
            limitReplies.Enqueue("p2");
            limitReplies.Enqueue("p3");
            var limitCallbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => limitReplies.Count > 0 ? limitReplies.Dequeue() : null);
            var limitResult = limitController.OpenArchive(limitEngine, archivePath, null, promptOnFailure: true, preservePrefix: false, limitCallbacks);
            Check(!limitResult.Success && limitResult.RestoreAddress, "exhausted password retries fail and restore the address");
            Equal(3, limitEngine.OpenCalls, "credentials are tried at most three times");
            Equal(2, prompts.Count, "only two retry prompts are shown before the third attempt fails");
            Equal(1, errors.Count, "the final failure is reported once");
            Check(errors[0].Message.Contains("wrong password", StringComparison.Ordinal), "the final error keeps the engine message");
            Equal(LocalizationService.T("Msg.OpenArchiveTitle", "打开压缩包"), errors[0].Title, "final error title");
            Equal(ArchiveViewMode.FileSystem, limitController.Mode, "a failed open does not enter archive mode");

            // Cancelling the password prompt aborts silently (only the restore happens).
            var cancelEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure),
            };
            var cancelController = new ArchiveSessionController();
            errors.Clear();
            prompts.Clear();
            var cancelCallbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => null);
            var cancelResult = cancelController.OpenArchive(cancelEngine, archivePath, null, promptOnFailure: true, preservePrefix: false, cancelCallbacks);
            Check(!cancelResult.Success && cancelResult.RestoreAddress, "cancelled password prompt fails and restores the address");
            Equal(1, cancelEngine.OpenCalls, "cancellation stops after one attempt");
            Equal(1, prompts.Count, "cancellation happens on the first prompt");
            Equal(0, errors.Count, "cancellation does not show an error");

            // Non-credential errors are shown once without prompting.
            var corruptEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => throw new HelloZipException("corrupt archive", ErrorSemantics.HResultFileCorrupt),
            };
            var corruptController = new ArchiveSessionController();
            errors.Clear();
            prompts.Clear();
            var corruptCallbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => "unused");
            var corruptResult = corruptController.OpenArchive(corruptEngine, archivePath, null, promptOnFailure: true, preservePrefix: false, corruptCallbacks);
            Check(!corruptResult.Success && corruptResult.RestoreAddress, "non-credential failure fails and restores the address");
            Equal(1, corruptEngine.OpenCalls, "non-credential failure is not retried");
            Equal(0, prompts.Count, "non-credential failure does not prompt for a password");
            Equal(1, errors.Count, "non-credential failure is shown once");

            var accessDeniedEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => throw new HelloZipException("Access is denied", ErrorSemantics.HResultAccessDenied),
            };
            errors.Clear();
            prompts.Clear();
            corruptController.OpenArchive(accessDeniedEngine, archivePath, null, promptOnFailure: true, preservePrefix: false, corruptCallbacks);
            Equal(0, prompts.Count, "an ordinary access-denied error is not treated as a wrong password");

            var legacyPasswordEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, password) =>
                {
                    if (!string.Equals(password, "secret", StringComparison.Ordinal))
                        throw new HelloZipException("wrong password", ErrorSemantics.HResultAccessDenied);
                    return session;
                },
            };
            errors.Clear();
            prompts.Clear();
            var legacyReplies = new Queue<string?>();
            legacyReplies.Enqueue("secret");
            var legacyCallbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => legacyReplies.Count > 0 ? legacyReplies.Dequeue() : null);
            Check(corruptController.OpenArchive(legacyPasswordEngine, archivePath, null, promptOnFailure: true, preservePrefix: false, legacyCallbacks).Success,
                "legacy access-denied password phrase still retries");
            Equal(1, prompts.Count, "legacy password phrase triggers a prompt");

            // promptOnFailure=false never prompts, even for credential failures.
            var noPromptEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure),
            };
            errors.Clear();
            prompts.Clear();
            var noPromptCallbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => "unused");
            var noPromptResult = corruptController.OpenArchive(noPromptEngine, archivePath, null, promptOnFailure: false, preservePrefix: false, noPromptCallbacks);
            Check(!noPromptResult.Success && noPromptResult.RestoreAddress, "promptOnFailure=false fails without prompting");
            Equal(1, noPromptEngine.OpenCalls, "promptOnFailure=false does not retry");
            Equal(0, prompts.Count, "promptOnFailure=false suppresses password prompts");
            Equal(1, errors.Count, "promptOnFailure=false still reports the failure");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void FileOperationServiceRenames()
    {
        var root = CreateTestRoot("fileops-rename");
        try
        {
            var service = new FileOperationService();
            var errors = new List<(string Message, string Title)>();
            void ShowError(string message, string title) => errors.Add((message, title));

            var file = Path.Combine(root, "a.txt");
            File.WriteAllText(file, "content");
            Check(service.RenameFileSystemItem(file, root, "b.txt", isDirectory: false, ShowError), "file rename succeeds");
            Check(!File.Exists(file) && File.Exists(Path.Combine(root, "b.txt")), "file moved to the new name");
            Equal("content", File.ReadAllText(Path.Combine(root, "b.txt")), "file content preserved");

            var upperFile = Path.Combine(root, "B.TXT");
            Check(service.RenameFileSystemItem(Path.Combine(root, "b.txt"), root, "B.TXT", isDirectory: false, ShowError),
                "case-only file rename succeeds");
            Check(File.Exists(upperFile), "case-only file target exists");
            Equal("B.TXT", Path.GetFileName(Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly).Single()),
                "file entry has the new casing");
            Equal("content", File.ReadAllText(upperFile), "case-only file rename preserves content");

            var dir = Path.Combine(root, "Folder");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "inside.txt"), "inside");
            Check(service.RenameFileSystemItem(dir, root, "folder", isDirectory: true, ShowError), "case-only directory rename succeeds");
            var renamedDir = Directory.EnumerateDirectories(root).Single();
            Equal("folder", Path.GetFileName(renamedDir), "directory entry has the new casing");
            Equal("inside", File.ReadAllText(Path.Combine(renamedDir, "inside.txt")), "case-only directory rename preserves content");

            Check(service.RenameFileSystemItem(renamedDir, root, "Moved", isDirectory: true, ShowError), "directory rename succeeds");
            Check(Directory.Exists(Path.Combine(root, "Moved")), "directory moved to the new name");

            var other = Path.Combine(root, "other.txt");
            File.WriteAllText(other, "other");
            File.WriteAllText(Path.Combine(root, "taken.txt"), "taken");
            errors.Clear();
            Check(!service.RenameFileSystemItem(other, root, "taken.txt", isDirectory: false, ShowError), "conflicting rename fails");
            Check(File.Exists(other), "source remains after a conflict");
            Equal(1, errors.Count, "conflict reports one error");
            Equal(LocalizationService.T("Cmd.ItemExists", "同名项目已存在。"), errors[0].Message, "conflict message");
            Equal(LocalizationService.T("Common.Rename", "重命名"), errors[0].Title, "conflict title");

            errors.Clear();
            Equal(NameValidationResult.Unchanged, service.ValidateRenameName("  b.txt  ", "b.txt", ShowError, out var normalized),
                "same name after trimming is unchanged");
            Equal("b.txt", normalized, "normalized name is trimmed");
            Equal(0, errors.Count, "unchanged name shows no error");
            Equal(NameValidationResult.Unchanged, service.ValidateRenameName("   ", "b.txt", ShowError, out _), "blank name cancels rename");
            Equal(NameValidationResult.Invalid, service.ValidateRenameName("bad:name", "b.txt", ShowError, out _), "invalid name is rejected");
            Equal(1, errors.Count, "invalid name reports an error");
            Equal(LocalizationService.T("Common.InvalidName", "名称无效：不能包含非法字符、结尾的点或空格、保留设备名，且长度不能超过 255 个字符。"),
                errors[0].Message, "invalid name message");
            Equal(LocalizationService.T("Common.Rename", "重命名"), errors[0].Title, "invalid name title");
            Equal(NameValidationResult.Valid, service.ValidateRenameName("  new.txt  ", "b.txt", ShowError, out normalized), "valid name accepted");
            Equal("new.txt", normalized, "valid name is trimmed");

            var entries = new List<EntryInfo> { TestEntry(7, "sub/", isDirectory: true), TestEntry(8, "sub\\old.txt") };
            Equal((uint?)8, FileOperationService.FindArchiveEntryIndexForRename(entries, null, "sub/old.txt"), "archive index resolved from relative path");
            Equal((uint?)5, FileOperationService.FindArchiveEntryIndexForRename(entries, 5, "sub/old.txt"), "explicit archive index wins");
            Equal((uint?)null, FileOperationService.FindArchiveEntryIndexForRename(entries, null, "missing"), "missing archive entry returns null");
            Equal("sub/new.txt", FileOperationService.BuildArchiveRenameRelativePath("sub/", "new.txt"), "archive rename path uses the context prefix");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void FileOperationServiceNewFolder()
    {
        var root = CreateTestRoot("fileops-newfolder");
        try
        {
            var service = new FileOperationService();
            var errors = new List<(string Message, string Title)>();
            void ShowError(string message, string title) => errors.Add((message, title));

            Check(service.CreateNewFolder(root, "新建文件夹", ShowError), "valid folder is created");
            Check(Directory.Exists(Path.Combine(root, "新建文件夹")), "folder exists on disk");
            Equal(0, errors.Count, "valid folder shows no error");
            Check(!service.CreateNewFolder(root, "   ", ShowError), "blank name is ignored");
            Equal(0, errors.Count, "blank name shows no error");
            Check(!service.CreateNewFolder(root, "bad/name", ShowError), "invalid name is rejected");
            Equal(1, errors.Count, "invalid name reports an error");
            Equal(LocalizationService.T("Common.InvalidName", "名称无效：不能包含非法字符、结尾的点或空格、保留设备名，且长度不能超过 255 个字符。"),
                errors[0].Message, "invalid folder message");
            Equal(LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"), errors[0].Title, "invalid folder title");

            errors.Clear();
            var file = Path.Combine(root, "not-a-dir");
            File.WriteAllText(file, "x");
            Check(!service.CreateNewFolder(file, "child", ShowError), "creating under a file fails");
            Equal(1, errors.Count, "failure reports an error");
            Check(errors[0].Message.Length > 0, "failure message is populated");
            Equal(LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"), errors[0].Title, "failure title");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void FileOperationServiceTransferPlanning()
    {
        var root = CreateTestRoot("fileops-transfer");
        try
        {
            var service = new FileOperationService();
            var targetDir = Path.Combine(root, "target");
            Directory.CreateDirectory(targetDir);
            var sourceA = Path.Combine(root, "A");
            var sourceB = Path.Combine(root, "B");
            Directory.CreateDirectory(sourceA);
            Directory.CreateDirectory(sourceB);
            var srcA = Path.Combine(sourceA, "same.txt");
            var srcB = Path.Combine(sourceB, "same.txt");
            File.WriteAllText(srcA, "A");
            File.WriteAllText(srcB, "B");
            File.WriteAllText(Path.Combine(targetDir, "same.txt"), "existing");

            var confirmations = new List<string>();
            var plan = service.PlanPaste(targetDir, [srcA, srcB], target =>
            {
                confirmations.Add(target);
                return false;
            });
            Equal(1, confirmations.Count, "declined overwrite is asked once for the same target name");
            Equal(1, plan.Items.Count, "the second same-named source is kept");
            Check(plan.SkippedOrCancelled, "declined overwrite marks the paste as skipped");
            Equal(0, plan.Errors.Count, "declined overwrite is not an error");
            Equal(srcB, plan.Items[0].Source, "second source is planned");
            Equal(Path.Combine(targetDir, "same (1).txt"), plan.Items[0].Target, "later same-named item gets a unique target");
            Check(plan.ReservedTargets.Contains(Path.Combine(targetDir, "same.txt")), "declined target stays reserved");

            var accept = service.PlanPaste(targetDir, [srcA], _ => true);
            Equal(1, accept.Items.Count, "accepted overwrite plans the file");
            Equal(Path.Combine(targetDir, "same.txt"), accept.Items[0].Target, "accepted overwrite targets the existing file");
            Check(!accept.SkippedOrCancelled, "accepted overwrite is not skipped");

            var samePathPlan = service.PlanPaste(targetDir, [Path.Combine(targetDir, "same.txt"), Path.Combine(root, "missing.txt")], _ => true);
            Equal(0, samePathPlan.Items.Count, "same-path and missing sources are skipped");
            Equal(0, samePathPlan.Errors.Count, "skips are not errors");

            var folder = Path.Combine(root, "folder");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "inside.txt"), "inside");
            var inner = Path.Combine(folder, "inner");
            Directory.CreateDirectory(inner);
            var selfPlan = service.PlanPaste(inner, [folder], _ => true);
            Equal(0, selfPlan.Items.Count, "copying a folder into itself is rejected");
            Equal(1, selfPlan.Errors.Count, "self-copy is reported as an error");
            Check(selfPlan.Errors[0].StartsWith("folder: ", StringComparison.Ordinal), "self-copy error names the source");
            var otherParent = Path.Combine(root, "other");
            var otherFolder = Path.Combine(otherParent, "folder");
            Directory.CreateDirectory(otherFolder);
            var existingDirPlan = service.PlanPaste(root, [otherFolder], _ => true);
            Equal(0, existingDirPlan.Items.Count, "existing target folder is rejected");
            Equal(1, existingDirPlan.Errors.Count, "existing target folder reports an error");

            var dropConfirmations = 0;
            var dropPlan = service.PlanDrop(targetDir, [srcA, srcB], _ =>
            {
                dropConfirmations++;
                return false;
            });
            Equal(1, dropConfirmations, "drop asks once for the declined overwrite");
            Equal(1, dropPlan.Items.Count, "drop keeps the second same-named item");
            Equal(Path.Combine(targetDir, "same (1).txt"), dropPlan.Items[0].Target, "drop uses a unique target");
            Check(!dropPlan.SkippedOrCancelled, "drop does not set the paste-only skipped flag");
            var dropSelf = service.PlanDrop(inner, [folder], _ => true);
            Equal(1, dropSelf.Errors.Count, "drop rejects copying a folder into itself");
            var dropExistingDir = service.PlanDrop(root, [otherFolder], _ => true);
            Equal(1, dropExistingDir.Errors.Count, "drop rejects an existing target folder");
            var dropSame = service.PlanDrop(targetDir, [Path.Combine(targetDir, "same.txt")], _ => true);
            Equal(0, dropSame.Items.Count, "drop skips a same-path source");

            Check(FileOperationService.ShouldClearClipboard(cut: true, errorCount: 0, skippedOrCancelled: false, completedAll: true),
                "cut paste clears the clipboard after full success");
            Check(!FileOperationService.ShouldClearClipboard(cut: false, errorCount: 0, skippedOrCancelled: false, completedAll: true),
                "copy paste never clears the clipboard");
            Check(!FileOperationService.ShouldClearClipboard(cut: true, errorCount: 1, skippedOrCancelled: false, completedAll: true),
                "errors keep the clipboard");
            Check(!FileOperationService.ShouldClearClipboard(cut: true, errorCount: 0, skippedOrCancelled: true, completedAll: true),
                "skipped overwrite keeps the clipboard");
            Check(!FileOperationService.ShouldClearClipboard(cut: true, errorCount: 0, skippedOrCancelled: false, completedAll: false),
                "cancellation keeps the clipboard");

            var copyTarget = Path.Combine(targetDir, "copied.txt");
            FileOperationService.ExecuteTransferItem(new FileTransferItem(srcA, copyTarget, IsDirectory: false), cut: false);
            Equal("A", File.ReadAllText(copyTarget), "copy transfer copies file content");
            var copyDir = Path.Combine(targetDir, "copiedFolder");
            FileOperationService.ExecuteTransferItem(new FileTransferItem(folder, copyDir, IsDirectory: true), cut: false);
            Check(File.Exists(Path.Combine(copyDir, "inside.txt")), "copy transfer copies the directory tree");
            var moveSource = Path.Combine(root, "move-me.txt");
            File.WriteAllText(moveSource, "move");
            var moveTarget = Path.Combine(targetDir, "moved.txt");
            FileOperationService.ExecuteTransferItem(new FileTransferItem(moveSource, moveTarget, IsDirectory: false), cut: true);
            Check(!File.Exists(moveSource) && File.Exists(moveTarget), "cut transfer moves the file");
            Equal("move", File.ReadAllText(moveTarget), "cut transfer preserves content");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void FileOperationServiceDelete()
    {
        var root = CreateTestRoot("fileops-delete");
        try
        {
            var service = new FileOperationService();
            var a = Path.Combine(root, "a.txt");
            var b = Path.Combine(root, "b.txt");
            var dir = Path.Combine(root, "dir");
            Directory.CreateDirectory(dir);
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            var items = new List<FileSystemItemRef>
            {
                new("a.txt", a, false),
                new("b.txt", b, false),
                new("dir", dir, true),
            };
            var seen = new List<string>();
            var outcome = service.DeleteFileSystemItemsToRecycleBinCore(items, item =>
            {
                seen.Add(item.Name);
                if (item.Name == "b.txt")
                    throw new IOException("file is in use");
                if (item.IsDirectory)
                    Directory.Delete(item.FullPath, recursive: true);
                else
                    File.Delete(item.FullPath);
            });
            Check(!outcome.Succeeded, "partial delete is not success");
            Equal(3, seen.Count, "every item is attempted");
            Equal(1, outcome.Errors.Count, "one failure is reported");
            Check(outcome.Errors[0].StartsWith("b.txt: ", StringComparison.Ordinal), "failure includes the item name");
            Check(outcome.Errors[0].Contains("file is in use", StringComparison.Ordinal), "failure keeps the exception message");
            Check(!File.Exists(a) && File.Exists(b) && !Directory.Exists(dir), "successful items are deleted and the failed item remains");

            var success = service.DeleteFileSystemItemsToRecycleBinCore(
                [new FileSystemItemRef("b.txt", b, false)],
                item => File.Delete(item.FullPath));
            Check(success.Succeeded && success.Errors.Count == 0, "full delete reports success");
            Check(!File.Exists(b), "remaining item is deleted");
            var empty = service.DeleteFileSystemItemsToRecycleBinCore([], null);
            Check(empty.Succeeded, "empty delete list succeeds");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void FileSystemListServiceBackgroundAndCancellation()
    {
        var root = CreateTestRoot("fs-list-service");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            File.WriteAllText(Path.Combine(root, "a.txt"), "hello");
            File.WriteAllBytes(Path.Combine(root, "b.zip"), new byte[10]);
            var options = new FileSystemListOptions(0, "文件夹", "压缩包", "{0} 压缩包", "文件", "{0} 文件");
            var service = new FileSystemListService();
            var result = service.EnumerateAsync(root, options, CancellationToken.None).GetAwaiter().GetResult();
            Equal(FileSystemListStatus.Success, result.Status, "enumeration succeeds");
            Equal(Path.GetFullPath(root), result.FullPath, "full directory path is reported");
            Equal(3, result.Entries.Count, "all entries are returned");

            var directory = result.Entries.Single(entry => entry.Name == "sub");
            Check(directory.IsDirectory && !directory.IsArchive, "subdirectory flags");
            Equal("文件夹", directory.TypeText, "folder type text");
            Check(directory.Size is null && directory.SizeText.Length == 0, "folder has no size");
            Equal(new DirectoryInfo(Path.Combine(root, "sub")).LastWriteTime.Ticks, directory.ModifiedSortTicks, "folder modified time");

            var text = result.Entries.Single(entry => entry.Name == "a.txt");
            Check(!text.IsDirectory && !text.IsArchive, "plain file flags");
            Equal(5UL, text.Size, "file size");
            Equal("5 B", text.SizeText, "file size text");
            Equal("TXT 文件", text.TypeText, "file type text");

            var archive = result.Entries.Single(entry => entry.Name == "b.zip");
            Check(archive.IsArchive, "archive extension is detected");
            Equal("ZIP 压缩包", archive.TypeText, "archive type text");
            Equal("10 B", archive.SizeText, "archive size text");

            var missing = service.EnumerateAsync(Path.Combine(root, "missing"), options, CancellationToken.None).GetAwaiter().GetResult();
            Equal(FileSystemListStatus.NotFound, missing.Status, "missing directory is reported as NotFound");
            var invalid = service.EnumerateAsync("bad\0path", options, CancellationToken.None).GetAwaiter().GetResult();
            Equal(FileSystemListStatus.InvalidPath, invalid.Status, "invalid path is reported as InvalidPath");

            var preCanceled = new CancellationTokenSource();
            preCanceled.Cancel();
            var preCanceledThrown = false;
            try
            {
                service.EnumerateAsync(root, options, preCanceled.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                preCanceledThrown = true;
            }
            Check(preCanceledThrown, "a pre-cancelled token cancels enumeration");

            var mainThreadId = Environment.CurrentManagedThreadId;
            var cancelingService = new CancelingFileSystemListService();
            var cancelSource = new CancellationTokenSource();
            cancelingService.Source = cancelSource;
            var midCancellationThrown = false;
            try
            {
                cancelingService.EnumerateAsync(root, options, cancelSource.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                midCancellationThrown = true;
            }
            Check(midCancellationThrown, "cancelling during enumeration stops the background loop");
            Check(cancelingService.EnumerationThreadId != 0 && cancelingService.EnumerationThreadId != mainThreadId,
                "enumeration runs on a background thread");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void MainWindowDirectoryLoadsDiscardStaleAndCanceledResults()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var session = new AppSession(new InMemoryRegistryBackend());
        var root = CreateTestRoot("mainwindow-stale");
        try
        {
            var dirA = Path.Combine(root, "a");
            var dirB = Path.Combine(root, "b");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            var engine = new FakeArchiveEngine();
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                var service = new ControlledFileSystemListService();
                window.FileSystemList = service;
                var errors = new List<(string Message, string Title)>();
                window.ErrorNoticeSink = (message, title) => errors.Add((message, title));

                var first = window.LoadFileSystemAsync(dirA);
                var second = window.LoadFileSystemAsync(dirB);
                Equal(2, service.Requests.Count, "both directory requests reached the service");
                var firstRequest = service.Requests[0];
                var secondRequest = service.Requests[1];

                secondRequest.Complete(
                    FileSystemListStatus.Success,
                    Path.GetFullPath(dirB),
                    [new FileSystemListEntry("b.txt", Path.Combine(dirB, "b.txt"), false, false, 1, "1 B", "TXT 文件", "2026-01-01 00:00:00", 1)]);
                PumpUntil(second);
                Check(second.GetAwaiter().GetResult(), "the current directory load succeeds");
                Equal(Path.GetFullPath(dirB), CurrentDirectoryOf(window), "the second directory is applied");
                Check(ViewNamesOf(window).SequenceEqual(["b.txt"]), "the second directory's items are shown");
                Equal(Path.GetFullPath(dirB), window.AddressTextBox.Text, "the address bar shows the second directory");

                firstRequest.Complete(
                    FileSystemListStatus.Success,
                    Path.GetFullPath(dirA),
                    [new FileSystemListEntry("a.txt", Path.Combine(dirA, "a.txt"), false, false, 1, "1 B", "TXT 文件", "2026-01-01 00:00:00", 1)]);
                PumpUntil(first);
                Check(!first.GetAwaiter().GetResult(), "the stale directory load reports that it was discarded");
                Equal(Path.GetFullPath(dirB), CurrentDirectoryOf(window), "a stale directory result never changes the current directory");
                Check(ViewNamesOf(window).SequenceEqual(["b.txt"]), "a stale directory result never changes the visible items");
                Equal(Path.GetFullPath(dirB), window.AddressTextBox.Text, "a stale directory result never changes the address bar");

                var third = window.LoadFileSystemAsync(dirA);
                Equal(3, service.Requests.Count, "the third request reached the service");
                Equal(LocalizationService.T("Main.Loading", "正在加载…"), window.SelectionCountText.Text, "a lightweight loading status is shown");
                window.CancelPendingViewRequests();
                Equal(LocalizationService.F("Main.StatusCount", "共 {0} 个项目", 1), window.SelectionCountText.Text, "cancelling restores the previous status");
                var thirdRequest = service.Requests[2];
                thirdRequest.Complete(
                    FileSystemListStatus.Success,
                    Path.GetFullPath(dirA),
                    [new FileSystemListEntry("a.txt", Path.Combine(dirA, "a.txt"), false, false, 1, "1 B", "TXT 文件", "2026-01-01 00:00:00", 1)]);
                PumpUntil(third);
                Check(!third.GetAwaiter().GetResult(), "the cancelled directory load reports that it was discarded");
                Equal(Path.GetFullPath(dirB), CurrentDirectoryOf(window), "cancelling a load keeps the previous directory");
                Check(ViewNamesOf(window).SequenceEqual(["b.txt"]), "cancelling a load keeps the visible items");
                Equal(Path.GetFullPath(dirB), window.AddressTextBox.Text, "cancelling a load keeps the address bar");
                Equal(0, errors.Count, "stale or cancelled directory loads show no error");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void MainWindowArchiveOpenFailureAndCancelKeepView()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var session = new AppSession(new InMemoryRegistryBackend());
        var root = CreateTestRoot("mainwindow-archive-view");
        try
        {
            var pathA = Path.Combine(root, "a.7z");
            var pathB = Path.Combine(root, "b.7z");
            var pathC = Path.Combine(root, "c.7z");
            var sessionA = new FakeArchiveSession
            {
                FormatName = "7z",
                Entries =
                [
                    TestEntry(0, "a.txt", size: 1),
                    TestEntry(1, "sub/", isDirectory: true),
                    TestEntry(2, "sub/b.txt", size: 2),
                ],
            };
            var engine = new FakeArchiveEngine
            {
                OpenHandler = (path, _) =>
                {
                    Check(PathSafety.IsSamePath(path, pathA), "only archive A is expected for the initial open");
                    return sessionA;
                },
            };
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                var errors = new List<(string Message, string Title)>();
                window.ErrorNoticeSink = (message, title) => errors.Add((message, title));
                var prompts = 0;
                window.PasswordPromptOverride = (_, _) => { prompts++; return "unused"; };

                var openA = window.OpenArchiveWithPromptAsync(pathA);
                PumpUntil(openA);
                Check(openA.GetAwaiter().GetResult(), "archive A opens");
                var controller = ControllerOf(window);
                Equal(ArchiveViewMode.Archive, controller.Mode, "archive mode is entered");
                Equal(Path.GetFullPath(pathA), controller.ArchivePath, "archive A path is stored");
                Check(ReferenceEquals(sessionA, controller.Archive), "archive A session is live");
                var viewA = ViewNamesOf(window);
                Check(viewA.SequenceEqual(["sub", "a.txt"]), "archive A root view is shown");
                var addressA = window.AddressTextBox.Text;
                Equal(Path.GetFullPath(pathA) + " :: /", addressA, "archive A address is shown");

                // Prefix navigation and refresh go through the same async entry point.
                controller.ArchivePrefix = "sub/";
                var refreshSub = window.RefreshArchiveViewAsync();
                PumpUntil(refreshSub);
                Check(refreshSub.GetAwaiter().GetResult(), "async refresh inside the archive prefix succeeds");
                Check(ViewNamesOf(window).SequenceEqual(["b.txt"]), "prefix refresh projects the subdirectory");
                controller.ArchivePrefix = "";
                var refreshRoot = window.RefreshArchiveViewAsync();
                PumpUntil(refreshRoot);
                Check(refreshRoot.GetAwaiter().GetResult(), "async refresh at the archive root succeeds");
                Check(ViewNamesOf(window).SequenceEqual(viewA), "root refresh restores the root view");
                Equal(addressA, window.AddressTextBox.Text, "root refresh restores the archive address");

                // A non-credential failure must not prompt and must keep the current archive view.
                var callsBeforeFailure = engine.OpenCalls;
                engine.OpenHandler = (_, _) => throw new HelloZipException("corrupt archive", ErrorSemantics.HResultFileCorrupt);
                var failedTask = window.OpenArchiveWithPromptAsync(pathB);
                PumpUntil(failedTask);
                Check(!failedTask.GetAwaiter().GetResult(), "opening a corrupt archive fails");
                Equal(callsBeforeFailure + 1, engine.OpenCalls, "a non-credential failure is not retried");
                Equal(0, prompts, "a non-credential failure does not prompt for a password");
                Equal(1, errors.Count, "the failure is reported once");
                Check(errors[0].Message.Contains("corrupt archive", StringComparison.Ordinal), "the engine error message is kept");
                Check(ReferenceEquals(sessionA, controller.Archive) && !sessionA.Disposed, "failed open keeps the live archive");
                Equal(Path.GetFullPath(pathA), controller.ArchivePath, "failed open keeps the archive path");
                Check(ViewNamesOf(window).SequenceEqual(viewA), "failed open keeps the visible items");
                Equal(addressA, window.AddressTextBox.Text, "failed open restores the archive address");

                // Cancellation while the background open is still running keeps the view and disposes the opened session.
                var started = new ManualResetEventSlim(false);
                var release = new ManualResetEventSlim(false);
                var sessionC = new FakeArchiveSession
                {
                    FormatName = "zip",
                    Entries = [TestEntry(0, "c.txt", size: 3)],
                };
                engine.OpenHandler = (_, _) =>
                {
                    started.Set();
                    release.Wait(TimeSpan.FromSeconds(10));
                    return sessionC;
                };
                var cancelTask = window.OpenArchiveWithPromptAsync(pathC, promptOnFailure: false);
                Check(started.Wait(TimeSpan.FromSeconds(5)), "the background archive open started");
                window.CancelPendingViewRequests();
                release.Set();
                PumpUntil(cancelTask);
                Check(!cancelTask.GetAwaiter().GetResult(), "a cancelled archive open reports failure");
                Check(sessionC.Disposed, "a cancelled open disposes the session it opened");
                Check(ReferenceEquals(sessionA, controller.Archive) && !sessionA.Disposed, "cancelled open keeps the live archive");
                Equal(Path.GetFullPath(pathA), controller.ArchivePath, "cancelled open keeps the archive path");
                Check(ViewNamesOf(window).SequenceEqual(viewA), "cancelled open keeps the visible items");
                Equal(addressA, window.AddressTextBox.Text, "cancelled open keeps the archive address");
                Equal(1, errors.Count, "cancelling an open does not report an error");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void ArchiveSessionControllerAsyncOpenRetries()
    {
        var root = CreateTestRoot("archive-session-async");
        try
        {
            var archivePath = Path.Combine(root, "secret.7z");
            var fullPath = Path.GetFullPath(archivePath);
            var session = new FakeArchiveSession { Entries = [TestEntry(0, "secret.txt", encrypted: true)] };
            var engine = new FakeArchiveEngine
            {
                OpenHandler = (_, password) =>
                {
                    if (!string.Equals(password, "secret", StringComparison.Ordinal))
                        throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                    return session;
                },
            };
            var controller = new ArchiveSessionController();
            var errors = new List<(string Message, string Title)>();
            var prompts = new List<(string Title, string Message)>();
            var recorded = new List<string>();
            var replies = new Queue<string?>();
            replies.Enqueue("bad");
            replies.Enqueue("secret");
            var callbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => replies.Count > 0 ? replies.Dequeue() : null);

            var result = controller.OpenArchiveAsync(engine, archivePath, null, promptOnFailure: true, preservePrefix: false, callbacks)
                .GetAwaiter().GetResult();
            Check(result.Success, "async retry with the correct password succeeds");
            Equal(3, engine.OpenCalls, "async open is attempted three times");
            Equal(2, prompts.Count, "the user is prompted twice");
            Equal(0, errors.Count, "a successful retry shows no error");
            Equal("secret", controller.ArchivePassword, "the working password is cached");
            Equal(fullPath + " :: /", recorded[^1], "navigation target after password retry");

            // Three attempts maximum: only two prompts, then the error is shown and the archive view is unchanged.
            var limitEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure),
            };
            var limitController = new ArchiveSessionController();
            errors.Clear();
            prompts.Clear();
            recorded.Clear();
            var limitReplies = new Queue<string?>();
            limitReplies.Enqueue("p1");
            limitReplies.Enqueue("p2");
            limitReplies.Enqueue("p3");
            var limitCallbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => limitReplies.Count > 0 ? limitReplies.Dequeue() : null);
            var limitResult = limitController.OpenArchiveAsync(limitEngine, archivePath, null, promptOnFailure: true, preservePrefix: false, limitCallbacks)
                .GetAwaiter().GetResult();
            Check(!limitResult.Success && limitResult.RestoreAddress, "exhausted async password retries fail and restore the address");
            Equal(3, limitEngine.OpenCalls, "credentials are tried at most three times");
            Equal(2, prompts.Count, "only two retry prompts are shown before the third attempt fails");
            Equal(1, errors.Count, "the final failure is reported once");
            Check(errors[0].Message.Contains("wrong password", StringComparison.Ordinal), "the final error keeps the engine message");
            Equal(ArchiveViewMode.FileSystem, limitController.Mode, "a failed async open does not enter archive mode");

            // Non-credential failures are shown once without prompting.
            var corruptEngine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => throw new HelloZipException("corrupt archive", ErrorSemantics.HResultFileCorrupt),
            };
            var corruptController = new ArchiveSessionController();
            errors.Clear();
            prompts.Clear();
            var corruptCallbacks = CreateOpenCallbacks(errors, prompts, recorded, (_, _) => "unused");
            var corruptResult = corruptController.OpenArchiveAsync(corruptEngine, archivePath, null, promptOnFailure: true, preservePrefix: false, corruptCallbacks)
                .GetAwaiter().GetResult();
            Check(!corruptResult.Success && corruptResult.RestoreAddress, "a non-credential async failure restores the address");
            Equal(1, corruptEngine.OpenCalls, "a non-credential failure is not retried");
            Equal(0, prompts.Count, "a non-credential failure does not prompt for a password");
            Equal(1, errors.Count, "a non-credential failure is shown once");

            // Cancellation before the open starts aborts without touching state.
            var canceledController = new ArchiveSessionController();
            errors.Clear();
            prompts.Clear();
            var cancelEngine = new FakeArchiveEngine();
            var canceledSource = new CancellationTokenSource();
            canceledSource.Cancel();
            var canceledThrown = false;
            try
            {
                canceledController.OpenArchiveAsync(cancelEngine, archivePath, null, false, false, CreateOpenCallbacks(errors, prompts, recorded), canceledSource.Token)
                    .GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                canceledThrown = true;
            }
            Check(canceledThrown, "a cancelled token aborts the async open");
            Equal(0, cancelEngine.OpenCalls, "a pre-cancelled token never calls the engine");
            Equal(ArchiveViewMode.FileSystem, canceledController.Mode, "a cancelled open does not enter archive mode");
            Equal(0, errors.Count, "a cancelled open reports no error");

            // A stale request (canCommit=false) disposes the opened session and leaves the state untouched.
            var staleSession = new FakeArchiveSession { Entries = [TestEntry(0, "stale.txt", size: 1)] };
            var staleEngine = new FakeArchiveEngine { OpenHandler = (_, _) => staleSession };
            var staleController = new ArchiveSessionController();
            var staleThrown = false;
            try
            {
                staleController.OpenArchiveAsync(
                    staleEngine, archivePath, null, false, false,
                    CreateOpenCallbacks(errors, prompts, recorded),
                    CancellationToken.None,
                    canCommit: () => false).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                staleThrown = true;
            }
            Check(staleThrown, "a stale async open is discarded");
            Check(staleSession.Disposed, "a stale async open disposes the session it opened");
            Equal(ArchiveViewMode.FileSystem, staleController.Mode, "a stale open does not enter archive mode");
            Check(staleController.Archive is null && staleController.ArchivePath.Length == 0, "a stale open leaves archive state untouched");

            // Preserved prefixes still work through the async open path.
            var prefixEntries = new List<EntryInfo>
            {
                TestEntry(0, "sub/", isDirectory: true),
                TestEntry(1, "sub/file.txt", size: 4),
            };
            var prefixSessions = new Queue<FakeArchiveSession>(
            [
                new FakeArchiveSession { Entries = prefixEntries },
                new FakeArchiveSession { Entries = prefixEntries },
            ]);
            var prefixEngine = new FakeArchiveEngine { OpenHandler = (_, _) => prefixSessions.Dequeue() };
            var prefixController = new ArchiveSessionController();
            recorded.Clear();
            Check(prefixController.OpenArchiveAsync(prefixEngine, archivePath, null, false, false, CreateOpenCallbacks(errors, prompts, recorded))
                .GetAwaiter().GetResult().Success, "initial async open succeeds");
            prefixController.ArchivePrefix = "sub/";
            Check(prefixController.OpenArchiveAsync(prefixEngine, archivePath, null, false, preservePrefix: true, CreateOpenCallbacks(errors, prompts, recorded))
                .GetAwaiter().GetResult().Success, "async F5-style reopen succeeds");
            Equal("sub/", prefixController.ArchivePrefix, "async reopen preserves the existing prefix");
            Equal(fullPath + " :: /sub", recorded[^1], "async reopen navigation target keeps the prefix");
            prefixController.Reset();
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void MainWindowAsyncOpenPromptsOnUiThread()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root = CreateTestRoot("mainwindow-open-prompt");
        try
        {
            var archivePath = Path.Combine(root, "secret.7z");
            using (var session = new AppSession(new InMemoryRegistryBackend()))
            {
                var secretSession = new FakeArchiveSession
                {
                    FormatName = "7z",
                    Entries = [TestEntry(0, "secret.txt", encrypted: true)],
                };
                var engine = new FakeArchiveEngine
                {
                    OpenHandler = (_, password) =>
                    {
                        if (!string.Equals(password, "secret", StringComparison.Ordinal))
                            throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                        return secretSession;
                    },
                };
                var window = new MainWindow(session, AppOptions.Parse([]), engine);
                try
                {
                    var errors = new List<(string Message, string Title)>();
                    window.ErrorNoticeSink = (message, title) => errors.Add((message, title));
                    var prompts = new List<(string Title, string Message)>();
                    var onUiThread = new List<bool>();
                    var replies = new Queue<string?>();
                    replies.Enqueue("bad");
                    replies.Enqueue("secret");
                    window.PasswordPromptOverride = (title, message) =>
                    {
                        prompts.Add((title, message));
                        onUiThread.Add(window.Dispatcher.CheckAccess());
                        return replies.Count > 0 ? replies.Dequeue() : null;
                    };
                    var openTask = window.OpenArchiveWithPromptAsync(archivePath);
                    PumpUntil(openTask);
                    Check(openTask.GetAwaiter().GetResult(), "retrying the password opens the archive");
                    Equal(3, engine.OpenCalls, "the password is tried at most three times");
                    Equal(2, prompts.Count, "the password is prompted twice");
                    Check(onUiThread.Count == 2 && onUiThread.All(value => value), "password retry prompts run on the UI thread");
                    var controller = ControllerOf(window);
                    Equal(ArchiveViewMode.Archive, controller.Mode, "archive mode is entered after the retry");
                    Equal("secret", controller.ArchivePassword, "the working password is cached");
                    Equal(0, errors.Count, "a successful retry shows no error");
                }
                finally
                {
                    window.Close();
                }
            }

            using (var session = new AppSession(new InMemoryRegistryBackend()))
            {
                var failEngine = new FakeArchiveEngine
                {
                    OpenHandler = (_, _) => throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure),
                };
                var window = new MainWindow(session, AppOptions.Parse([]), failEngine);
                try
                {
                    var errors = new List<(string Message, string Title)>();
                    window.ErrorNoticeSink = (message, title) => errors.Add((message, title));
                    var prompts = new List<(string Title, string Message)>();
                    var onUiThread = new List<bool>();
                    var replies = new Queue<string?>();
                    replies.Enqueue("p1");
                    replies.Enqueue("p2");
                    replies.Enqueue("p3");
                    window.PasswordPromptOverride = (title, message) =>
                    {
                        prompts.Add((title, message));
                        onUiThread.Add(window.Dispatcher.CheckAccess());
                        return replies.Count > 0 ? replies.Dequeue() : null;
                    };
                    var openTask = window.OpenArchiveWithPromptAsync(archivePath);
                    PumpUntil(openTask);
                    Check(!openTask.GetAwaiter().GetResult(), "exhausted password retries fail");
                    Equal(3, failEngine.OpenCalls, "credentials are tried at most three times");
                    Equal(2, prompts.Count, "only two retry prompts are shown");
                    Check(onUiThread.Count == 2 && onUiThread.All(value => value), "all retry prompts run on the UI thread");
                    Equal(1, errors.Count, "the final failure is shown once");
                    Equal(ArchiveViewMode.FileSystem, ControllerOf(window).Mode, "a failed retry never enters archive mode");
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void PumpUntil(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private static string CurrentDirectoryOf(MainWindow window)
        => (string)typeof(MainWindow)
            .GetField("_currentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(window)!;

    private static List<string> ViewNamesOf(MainWindow window)
    {
        var source = (System.Collections.IEnumerable)typeof(MainWindow)
            .GetField("_viewItems", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(window)!;
        var names = new List<string>();
        foreach (var item in source)
            names.Add((string)item.GetType().GetProperty("Name")!.GetValue(item)!);
        return names;
    }

    private static ArchiveSessionController ControllerOf(MainWindow window)
        => (ArchiveSessionController)typeof(MainWindow)
            .GetField("_sessionController", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(window)!;

    private sealed class ControlledFileSystemListService : FileSystemListService
    {
        public sealed class PendingRequest
        {
            private readonly TaskCompletionSource<FileSystemListResult> _completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public string Path { get; init; } = string.Empty;
            public Task<FileSystemListResult> Task => _completion.Task;

            public void Complete(FileSystemListStatus status, string fullPath, IReadOnlyList<FileSystemListEntry> entries)
                => _completion.TrySetResult(new FileSystemListResult(status, fullPath, entries, null));
        }

        public List<PendingRequest> Requests { get; } = [];

        public override Task<FileSystemListResult> EnumerateAsync(
            string path,
            FileSystemListOptions options,
            CancellationToken cancellationToken)
        {
            var request = new PendingRequest { Path = path };
            Requests.Add(request);
            return request.Task;
        }
    }

    private sealed class CancelingFileSystemListService : FileSystemListService
    {
        public CancellationTokenSource? Source { get; set; }
        public int EnumerationThreadId { get; private set; }

        protected override void OnEntryEnumerated(int count)
        {
            EnumerationThreadId = Environment.CurrentManagedThreadId;
            if (count >= 1)
                Source?.Cancel();
        }
    }

    private static ArchiveOpenCallbacks CreateOpenCallbacks(
        List<(string Message, string Title)> errors,
        List<(string Title, string Message)> prompts,
        List<string> recorded,
        Func<string, string, string?>? promptResult = null)
        => new()
        {
            ShowError = (message, title) => errors.Add((message, title)),
            PromptPassword = (title, message) =>
            {
                prompts.Add((title, message));
                return promptResult?.Invoke(title, message);
            },
            RecordNavigationTarget = recorded.Add,
        };

    private static EntryInfo TestEntry(uint index, string relativePath, bool isDirectory = false, ulong size = 0, bool encrypted = false)
        => new(index, relativePath, isDirectory, encrypted, 0, 0, false, size, 0, 0);

    private sealed class FakeArchiveSession : IArchiveSession
    {
        public int Count => Entries.Count;
        public bool HasSingleTopLevelItem { get; init; } = true;
        public string FormatName { get; init; } = "7z";
        public string BackendName => "fake";
        public bool HeadersEncrypted { get; init; }
        public IReadOnlyList<EntryInfo> Entries { get; init; } = [];
        public bool Disposed { get; private set; }

        public IReadOnlyList<EntryInfo> GetEntries() => Entries;
        public void Extract(string destinationDirectory, ExtractOptions? options = null) { }
        public void Test(ExtractOptions? options = null) { }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeArchiveEngine : IArchiveEngine
    {
        public Func<string, string?, IArchiveSession> OpenHandler { get; set; } = (_, _) => new FakeArchiveSession();
        public int OpenCalls { get; private set; }
        public List<string?> PasswordsSeen { get; } = [];
        public string BackendPath => "fake-7z.dll";
        public string OfficialBackendPath => "fake-7z-official.dll";

        public IReadOnlyList<FormatInfo> GetFormats() => [];
        public IReadOnlyList<HelloZip.Core.MethodInfo> GetMethods() => [];

        public IArchiveSession OpenArchive(string archivePath, Func<string?>? passwordProvider = null)
        {
            OpenCalls++;
            var password = passwordProvider?.Invoke();
            PasswordsSeen.Add(password);
            return OpenHandler(archivePath, password);
        }

        public void CreateArchive(IEnumerable<string> inputPaths, string outputArchivePath, string formatName, CreateArchiveOptions? options = null) { }
        public void DeleteArchiveItems(string archivePath, IReadOnlyList<uint> indices, ArchiveControl? control = null, Action<ArchiveProgress>? progress = null, string? password = null, int encryptHeaders = -1) { }
        public void RenameArchiveItem(string archivePath, uint index, string newRelativePath, ArchiveControl? control = null, Action<ArchiveProgress>? progress = null, string? password = null, int encryptHeaders = -1) { }
        public string ComputeFileHash(string filePath, HashKind kind) => string.Empty;
        public void Dispose() { }
    }

    private static void ResetFlowTestHooks()
    {
        ProgressWindow.RunWorkHeadlessForTests = false;
        MessageDialog.ErrorSink = null;
        MessageDialog.InfoSink = null;
        MessageDialog.ConfirmSink = null;
        MessageDialog.DiagnosticsProvider = null;
    }

    private static void PumpUntilCondition(Func<bool> condition, int timeoutMilliseconds = 15000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static string ZipOptions() =>
        ArchiveOptionBuilder.Build("zip", "1", "Deflate", null, null, solid: false, null, null, null, null);

    private static void CreateRealArchive(IArchiveEngine engine, string archivePath, params (string Name, string Content)[] files)
    {
        var source = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", "flow-src-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            var inputs = new List<string>();
            foreach (var (name, content) in files)
            {
                var path = Path.Combine(source, name);
                File.WriteAllText(path, content, new UTF8Encoding(false));
                inputs.Add(path);
            }
            var format = archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "7z";
            var options = format == "zip"
                ? ZipOptions()
                : ArchiveOptionBuilder.Build("7z", "1", "LZMA2", null, null, solid: true, null, null, null, null);
            engine.CreateArchive(inputs, archivePath, format, new CreateArchiveOptions { Options = options });
        }
        finally
        {
            try { Directory.Delete(source, recursive: true); } catch { }
        }
    }

    private static bool RunExtract(MainWindow window, string archivePath, string destination, ExtractOverwriteMode mode)
    {
        var task = window.ExecuteExtractAsync(new ExtractRequest(archivePath, null, destination, false, mode, null, OpenFolderAfter: false));
        PumpUntil(task);
        return task.GetAwaiter().GetResult();
    }

    private static void UserFlowOpenExtractConflictsAndCompleteDialog()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ConfirmSink = (_, _) => false;
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressExtractCompletePrompt = false;
        session.Settings.SuppressCompressCompletePrompt = false;
        var root = CreateTestRoot("flow-extract");
        using var engine = ArchiveEngineFactory.CreateDefault();
        var window = new MainWindow(session, AppOptions.Parse([]), engine);
        try
        {
            window.TestUiMode = true;
            var archive = Path.Combine(root, "bundle.zip");
            CreateRealArchive(engine, archive, ("doc.txt", "from-archive"));
            var open = window.OpenArchiveWithPromptAsync(archive);
            PumpUntil(open);
            Check(open.GetAwaiter().GetResult(), "the archive opens");
            Equal(ArchiveViewMode.Archive, ControllerOf(window).Mode, "archive mode is entered");

            var completions = new List<OperationCompleteOptions>();
            window.CompletionDialogOverride = options =>
            {
                completions.Add(options);
                return false;
            };

            var destSkip = Path.Combine(root, "out-skip");
            Directory.CreateDirectory(destSkip);
            File.WriteAllText(Path.Combine(destSkip, "doc.txt"), "existing");
            Check(RunExtract(window, archive, destSkip, ExtractOverwriteMode.Skip), "skip extraction succeeds");
            Equal("existing", File.ReadAllText(Path.Combine(destSkip, "doc.txt")), "skip preserves the existing file");

            var destRename = Path.Combine(root, "out-rename");
            Directory.CreateDirectory(destRename);
            File.WriteAllText(Path.Combine(destRename, "doc.txt"), "existing");
            Check(RunExtract(window, archive, destRename, ExtractOverwriteMode.Rename), "rename extraction succeeds");
            Equal("existing", File.ReadAllText(Path.Combine(destRename, "doc.txt")), "rename keeps the original file");
            var renamed = Path.Combine(destRename, "doc (1).txt");
            Check(File.Exists(renamed), "rename writes the alternate file name");
            Equal("from-archive", File.ReadAllText(renamed), "renamed file has the archive content");

            var destOverwrite = Path.Combine(root, "out-overwrite");
            Directory.CreateDirectory(destOverwrite);
            File.WriteAllText(Path.Combine(destOverwrite, "doc.txt"), "existing");
            Check(RunExtract(window, archive, destOverwrite, ExtractOverwriteMode.Overwrite), "overwrite extraction succeeds");
            Equal("from-archive", File.ReadAllText(Path.Combine(destOverwrite, "doc.txt")), "overwrite replaces the existing file");

            Equal(3, completions.Count, "the completion dialog is shown for every extraction");
            Check(completions.All(o => !string.IsNullOrEmpty(o.DeleteButtonText) && o.OnDelete is not null),
                "the completion dialog offers deleting the original archive");

            // The final extraction deletes the original archive from the completion dialog.
            var deletedFiles = new List<string>();
            window.ArchiveRecycleOverride = files =>
            {
                foreach (var file in files)
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                        deletedFiles.Add(file);
                    }
                }
                return new OperationDeleteResult(true, deletedFiles.Count, 0);
            };
            OperationCompleteOptions? deleteOptions = null;
            window.CompletionDialogOverride = options =>
            {
                deleteOptions = options;
                if (options.OnDelete is null)
                    return false;
                var outcome = options.OnDelete();
                return outcome.DeletedCount > 0;
            };
            var destDelete = Path.Combine(root, "out-delete");
            Check(RunExtract(window, archive, destDelete, ExtractOverwriteMode.Overwrite), "the deleting extraction succeeds");
            Check(deleteOptions is not null, "the completion dialog was captured");
            Check(deleteOptions!.DeleteConfirmMessageFactory is not null &&
                  deleteOptions.DeleteConfirmMessageFactory(1).Contains('1'), "the delete confirmation uses the remaining count");
            Check(!File.Exists(archive), "deleting from the completion dialog removes the original archive");
            Equal(archive, deletedFiles.Single(), "only the original archive is deleted");
            Equal("from-archive", File.ReadAllText(Path.Combine(destDelete, "doc.txt")), "extracted content is intact");
            Equal(0, errors.Count, "no error dialogs: " + string.Join(" | ", errors.Select(e => e.Message)));
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void UserFlowStartupOpenAndForwardedOpen()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ConfirmSink = (_, _) => false;
        using var engine = ArchiveEngineFactory.CreateDefault();
        var root = CreateTestRoot("flow-forward");
        try
        {
            var archiveA = Path.Combine(root, "a.zip");
            var archiveB = Path.Combine(root, "b.zip");
            var archiveC = Path.Combine(root, "c.zip");
            CreateRealArchive(engine, archiveA, ("a.txt", "a"));
            CreateRealArchive(engine, archiveB, ("b.txt", "b"));
            CreateRealArchive(engine, archiveC, ("c.txt", "c"));
            var dirB = Path.Combine(root, "dir-b");
            Directory.CreateDirectory(dirB);
            File.WriteAllText(Path.Combine(dirB, "inside.txt"), "inside");

            using (var session = new AppSession(new InMemoryRegistryBackend()))
            {
                var window = new MainWindow(session, AppOptions.Parse(["--open", archiveA]), engine);
                try
                {
                    window.TestUiMode = true;
                    var startup = window.InitializeStartupViewAsync();
                    PumpUntil(startup);
                    Equal(ArchiveViewMode.Archive, ControllerOf(window).Mode, "startup --open A enters archive mode");
                    Check(PathSafety.IsSamePath(archiveA, ControllerOf(window).ArchivePath), "startup opens archive A");
                    window.SettleStartupAndDrainExternalArgs();

                    // Secondary launch forwarding another archive.
                    window.HandleExternalArgs(["--open", archiveB]);
                    PumpUntilCondition(() => ControllerOf(window).Mode == ArchiveViewMode.Archive &&
                                            PathSafety.IsSamePath(archiveB, ControllerOf(window).ArchivePath) &&
                                            ViewNamesOf(window).SequenceEqual(["b.txt"]));
                    Check(PathSafety.IsSamePath(archiveB, ControllerOf(window).ArchivePath), "forwarded --open B switches to archive B");
                    Check(ViewNamesOf(window).SequenceEqual(["b.txt"]), "forwarded archive B content is visible");

                    // Secondary launch forwarding a directory.
                    window.HandleExternalArgs(["--open", dirB]);
                    PumpUntilCondition(() => ControllerOf(window).Mode == ArchiveViewMode.FileSystem &&
                                            PathSafety.IsSamePath(dirB, CurrentDirectoryOf(window)) &&
                                            ViewNamesOf(window).SequenceEqual(["inside.txt"]));
                    Check(PathSafety.IsSamePath(dirB, CurrentDirectoryOf(window)), "forwarded --open <dir> shows the directory");
                    Check(ViewNamesOf(window).SequenceEqual(["inside.txt"]), "forwarded directory content is visible");
                }
                finally
                {
                    window.Close();
                }
            }

            // Forwarding a directory while a headless primary is still running a one-shot command.
            using (var session = new AppSession(new InMemoryRegistryBackend()))
            {
                var window = new MainWindow(session, AppOptions.Parse(["--test", "--", archiveC]), engine);
                try
                {
                    window.TestUiMode = true;
                    var gate = (OperationGate)typeof(MainWindow)
                        .GetField("_operationGate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                    var held = gate.TryEnter()!;
                    window.EnableHeadlessMode();
                    PumpUntilCondition(() => window.ActiveHeadlessCommands == 1);
                    Check(window.ActiveHeadlessCommands == 1, "the headless command is active while the gate is held");
                    Check(window.HeadlessModeActive, "the primary stays headless until the forwarded request is served");

                    window.HandleExternalArgs(["--open", dirB]);
                    Check(window.ShowWhenIdleRequested, "a forwarded open during a headless command is deferred until idle");
                    Check(window.HeadlessModeActive, "the window is not shown while the headless command is still running");

                    held.Dispose();
                    PumpUntilCondition(() => window.ActiveHeadlessCommands == 0 && !window.HeadlessModeActive &&
                                            ControllerOf(window).Mode == ArchiveViewMode.FileSystem &&
                                            PathSafety.IsSamePath(dirB, CurrentDirectoryOf(window)) &&
                                            ViewNamesOf(window).SequenceEqual(["inside.txt"]), 20000);
                    Check(!window.HeadlessModeActive, "the headless primary becomes interactive after the forwarded request");
                    Check(PathSafety.IsSamePath(dirB, CurrentDirectoryOf(window)),
                        "the forwarded directory is shown after the headless command finishes");
                    Check(ViewNamesOf(window).SequenceEqual(["inside.txt"]), "the forwarded directory content is visible");
                }
                finally
                {
                    window.Close();
                }
            }
            Equal(0, errors.Count, "no error dialogs: " + string.Join(" | ", errors.Select(e => e.Message)));
        }
        finally
        {
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void UserFlowOverwriteOpenArchiveReopens()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        var confirmations = 0;
        MessageDialog.ConfirmSink = (_, _) =>
        {
            confirmations++;
            return true;
        };
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressExtractCompletePrompt = false;
        session.Settings.SuppressCompressCompletePrompt = false;
        var root = CreateTestRoot("flow-overwrite");
        using var engine = ArchiveEngineFactory.CreateDefault();
        var window = new MainWindow(session, AppOptions.Parse([]), engine);
        try
        {
            window.TestUiMode = true;
            var completions = 0;
            window.CompletionDialogOverride = _ =>
            {
                completions++;
                return false;
            };

            // Single archive overwrite.
            var archive = Path.Combine(root, "current.zip");
            CreateRealArchive(engine, archive, ("old.txt", "old"));
            var open = window.OpenArchiveWithPromptAsync(archive);
            PumpUntil(open);
            Check(open.GetAwaiter().GetResult(), "the existing archive opens");
            var fresh = Path.Combine(root, "fresh.txt");
            File.WriteAllText(fresh, "new content", new UTF8Encoding(false));
            var create = window.ExecuteCreateAsync(new CreateArchiveRequest(
                [fresh], archive, "zip", ZipOptions(), null, false, false));
            PumpUntil(create);
            Equal(1, confirmations, "overwriting the existing archive asks for confirmation once");
            Equal(1, completions, "the compress completion dialog is shown");
            var controller = ControllerOf(window);
            Equal(ArchiveViewMode.Archive, controller.Mode, "the rewritten archive stays in archive mode");
            Check(controller.Archive is not null, "the rewritten archive is reopened");
            Check(PathSafety.IsSamePath(archive, controller.ArchivePath), "the reopened archive path is kept");
            Check(controller.ArchiveEntries.Any(e => e.RelativePath.Replace('\\', '/') == "fresh.txt"), "the reopened archive lists the new entry");
            Check(!controller.ArchiveEntries.Any(e => e.RelativePath.Replace('\\', '/') == "old.txt"), "the reopened archive no longer lists the old entry");
            Check(ViewNamesOf(window).SequenceEqual(["fresh.txt"]), "the reopened archive view shows the new entry");

            // Individual ("compress each item separately") overwrite of the open archive.
            var reportArchive = Path.Combine(root, "report.zip");
            CreateRealArchive(engine, reportArchive, ("old.txt", "old"));
            var openReport = window.OpenArchiveWithPromptAsync(reportArchive);
            PumpUntil(openReport);
            Check(openReport.GetAwaiter().GetResult(), "the second archive opens");
            var reportSource = Path.Combine(root, "report.txt");
            File.WriteAllText(reportSource, "individual content", new UTF8Encoding(false));
            confirmations = 0;
            completions = 0;
            var individual = window.ExecuteCreateAsync(new CreateArchiveRequest(
                [reportSource], reportArchive, "zip", ZipOptions(), null, false, false,
                CompressIndividually: true, OutputDirectory: root));
            PumpUntil(individual);
            Equal(1, confirmations, "the individual overwrite asks for confirmation once");
            Equal(1, completions, "the individual completion dialog is shown");
            Equal(ArchiveViewMode.Archive, controller.Mode, "the individually rewritten archive stays in archive mode");
            Check(controller.Archive is not null, "the individually rewritten archive is reopened");
            Check(PathSafety.IsSamePath(reportArchive, controller.ArchivePath), "the reopened individual archive path is kept");
            Check(controller.ArchiveEntries.Any(e => e.RelativePath.Replace('\\', '/') == "report.txt"), "the reopened individual archive lists the source file");
            Check(!controller.ArchiveEntries.Any(e => e.RelativePath.Replace('\\', '/') == "old.txt"), "the reopened individual archive drops the old entry");
            Equal(0, errors.Count, "no error dialogs: " + string.Join(" | ", errors.Select(e => e.Message)));
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void UserFlowCaseOnlyRenameFileAndDirectory()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ConfirmSink = (_, _) => false;
        using var session = new AppSession(new InMemoryRegistryBackend());
        var root = CreateTestRoot("flow-rename");
        using var engine = ArchiveEngineFactory.CreateDefault();
        var window = new MainWindow(session, AppOptions.Parse([]), engine);
        try
        {
            var sample = Path.Combine(root, "sample.txt");
            File.WriteAllText(sample, "keep me", new UTF8Encoding(false));
            var folder = Path.Combine(root, "folder");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "child.txt"), "child", new UTF8Encoding(false));
            var load = window.LoadFileSystemAsync(root);
            PumpUntil(load);
            Check(load.GetAwaiter().GetResult(), "the test directory loads");

            window.SelectFileByName("sample.txt");
            window.RenameSelectedCore();
            Equal("sample.txt", window.RenameTextBox.Text, "rename box starts with the current file name");
            window.RenameTextBox.Text = "SAMPLE.txt";
            var fileCommit = window.CommitInlineRenameCoreAsync();
            PumpUntil(fileCommit);
            var fileNames = Directory.EnumerateFiles(root).Select(Path.GetFileName).ToList();
            Check(fileNames.Contains("SAMPLE.txt", StringComparer.Ordinal), "the file is renamed to SAMPLE.txt: " + string.Join(",", fileNames));
            Check(!fileNames.Contains("sample.txt", StringComparer.Ordinal), "the old file name is gone");
            Equal("keep me", File.ReadAllText(Path.Combine(root, "SAMPLE.txt")), "file content survives the case-only rename");

            window.SelectFileByName("folder");
            window.RenameSelectedCore();
            window.RenameTextBox.Text = "FOLDER";
            var folderCommit = window.CommitInlineRenameCoreAsync();
            PumpUntil(folderCommit);
            var dirNames = Directory.EnumerateDirectories(root).Select(Path.GetFileName).ToList();
            Check(dirNames.Contains("FOLDER", StringComparer.Ordinal), "the directory is renamed to FOLDER: " + string.Join(",", dirNames));
            Check(!dirNames.Contains("folder", StringComparer.Ordinal), "the old directory name is gone");
            Equal("child", File.ReadAllText(Path.Combine(root, "FOLDER", "child.txt")), "directory content survives the case-only rename");
            Equal(0, errors.Count, "no error dialogs: " + string.Join(" | ", errors.Select(e => e.Message)));
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void UserFlowDeleteOpenArchiveAfterExtractExitsArchiveMode()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ConfirmSink = (_, _) => true;
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressExtractCompletePrompt = false;
        session.Settings.SuppressCompressCompletePrompt = false;
        var root = CreateTestRoot("flow-delete-open");
        using var engine = ArchiveEngineFactory.CreateDefault();
        var window = new MainWindow(session, AppOptions.Parse([]), engine);
        try
        {
            window.TestUiMode = true;
            var load = window.LoadFileSystemAsync(root);
            PumpUntil(load);
            Check(load.GetAwaiter().GetResult(), "the parent directory loads");
            var archive = Path.Combine(root, "open.zip");
            CreateRealArchive(engine, archive, ("inside.txt", "payload"));
            var open = window.OpenArchiveWithPromptAsync(archive);
            PumpUntil(open);
            Check(open.GetAwaiter().GetResult(), "the archive opens");
            Equal(ArchiveViewMode.Archive, ControllerOf(window).Mode, "archive mode is active");

            window.ArchiveRecycleOverride = files =>
            {
                var removed = 0;
                foreach (var file in files)
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                        removed++;
                    }
                }
                return new OperationDeleteResult(true, removed, 0);
            };
            window.CompletionDialogOverride = options =>
            {
                if (options.OnDelete is null)
                    return false;
                return options.OnDelete().DeletedCount > 0;
            };
            var destination = Path.Combine(root, "extracted");
            Check(RunExtract(window, archive, destination, ExtractOverwriteMode.Overwrite), "extraction succeeds");
            Check(!File.Exists(archive), "the open archive was deleted by the completion dialog");
            var controller = ControllerOf(window);
            Equal(ArchiveViewMode.FileSystem, controller.Mode, "deleting the open archive exits archive mode");
            Check(controller.Archive is null, "no stale archive session remains");
            Check(PathSafety.IsSamePath(root, CurrentDirectoryOf(window)), "the parent directory is shown instead");
            Check(ViewNamesOf(window).Contains("extracted"), "the refreshed file list shows the extraction folder");
            Check(!ViewNamesOf(window).Contains("open.zip"), "the deleted archive is no longer listed");
            Equal("payload", File.ReadAllText(Path.Combine(destination, "inside.txt")), "extracted content is intact");
            Equal(0, errors.Count, "no error dialogs: " + string.Join(" | ", errors.Select(e => e.Message)));
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HelloZip.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new Exception("Repository root (HelloZip.slnx) was not found above " + AppContext.BaseDirectory);
    }

    private static void MoreMenuAndShortcutHelpContracts()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var session = new AppSession(new InMemoryRegistryBackend());
        var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
        try
        {
            var keys = window.MoreMenuKeys();
            foreach (var required in new[]
                     {
                         "rename", "newfolder", "copy", "cut", "paste", "hash", "properties",
                         "split", "combine", "shortcuts", "options",
                     })
            {
                Check(keys.Contains(required), "More menu must contain the '" + required + "' action");
                Check(window.MoreMenuItem(required) is not null, "More menu exposes item '" + required + "'");
            }

            // The right-click visibility mask must not hide the More menu entries.
            session.Settings.ContextMenuMask = 0;
            var applyMenuMask = typeof(MainWindow).GetMethod("ApplyMenuMask", BindingFlags.NonPublic | BindingFlags.Instance)!;
            applyMenuMask.Invoke(window, null);
            var updateMenuStates = typeof(MainWindow).GetMethod("UpdateMenuStates", BindingFlags.NonPublic | BindingFlags.Instance)!;
            updateMenuStates.Invoke(window, null);
            foreach (var key in keys)
                Equal(Visibility.Visible, window.MoreMenuItem(key)!.Visibility, "More menu item '" + key + "' stays visible with a zero context mask");
            Check(window.MoreMenuItem("options")!.IsEnabled, "More/options is always enabled");
            Check(window.MoreMenuItem("shortcuts")!.IsEnabled, "More/shortcuts is always enabled");
            Check(window.MoreMenuItem("split")!.IsEnabled, "More/split is enabled while browsing the file system");
            Check(window.MoreMenuItem("combine")!.IsEnabled, "More/combine is enabled while browsing the file system");
            Check(!window.MoreMenuItem("rename")!.IsEnabled, "More/rename is disabled without a selection");
            Check(!window.MoreMenuItem("copy")!.IsEnabled, "More/copy is disabled without a selection");
            Check(!window.MoreMenuItem("hash")!.IsEnabled, "More/hash is disabled without a selection");
            Check(!window.MoreMenuItem("properties")!.IsEnabled, "More/properties is disabled without a selection");

            // Shortcut help lists the documented keys (F1/F2/Delete/Ctrl+C/X/V/Backspace/F5/Ctrl+L/Alt+D/Alt+Left).
            var notices = new List<(string Message, string Title)>();
            window.InfoNoticeSink = (message, title) => notices.Add((message, title));
            var showShortcutHelp = typeof(MainWindow).GetMethod("ShowShortcutHelp", BindingFlags.NonPublic | BindingFlags.Instance)!;
            showShortcutHelp.Invoke(window, null);
            Equal(1, notices.Count, "shortcut help shows exactly one notice");
            Check(notices[0].Title.Length > 0, "shortcut help has a localized title");
            foreach (var key in new[] { "F1", "F2", "Delete", "Ctrl+C", "Ctrl+X", "Ctrl+V", "Backspace", "F5", "Ctrl+L", "Alt+D", "Alt+Left" })
                Check(notices[0].Message.Contains(key, StringComparison.Ordinal), "shortcut help must mention " + key);
        }
        finally
        {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void AccessibilityStyleContracts()
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        var theme = Read("src", "HelloZip", "Themes", "Theme.xaml");
        string StyleBlock(string target)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                theme, "<Style TargetType=\"" + target + "\">(?<body>.*?)</Style>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            Check(match.Success, "Theme.xaml must define the default " + target + " style");
            return match.Groups["body"].Value;
        }
        Check(StyleBlock("MenuItem").Contains("IsKeyboardFocused", StringComparison.Ordinal),
            "MenuItem style must react to keyboard focus, not only mouse highlight");
        Check(StyleBlock("ComboBoxItem").Contains("IsKeyboardFocused", StringComparison.Ordinal),
            "ComboBoxItem style must react to keyboard focus");

        var main = Read("src", "HelloZip", "MainWindow.xaml");
        var more = System.Text.RegularExpressions.Regex.Match(
            main, "<Button[^>]*x:Name=\"MoreButton\"[^>]*>", System.Text.RegularExpressions.RegexOptions.Singleline);
        Check(more.Success, "MainWindow.xaml must define MoreButton");
        Check(more.Value.Contains("AutomationProperties.Name=", StringComparison.Ordinal),
            "MoreButton must expose a localized accessible name");
        Check(more.Value.Contains("Click=\"MoreButton_Click\"", StringComparison.Ordinal),
            "MoreButton must open the More menu");

        foreach (var xaml in new[] { "CreateArchiveWindow.xaml", "ExtractWindow.xaml" })
        {
            var text = Read("src", "HelloZip", "Windows", xaml);
            var button = System.Text.RegularExpressions.Regex.Match(
                text, "<Button[^>]*x:Name=\"PasswordDropdownButton\"[^>]*>", System.Text.RegularExpressions.RegexOptions.Singleline);
            Check(button.Success, xaml + " must contain PasswordDropdownButton");
            Check(button.Value.Contains("AutomationProperties.Name=", StringComparison.Ordinal),
                xaml + " PasswordDropdownButton must expose a localized accessible name");
        }

        var mainCode = Read("src", "HelloZip", "MainWindow.xaml.cs");
        Check(mainCode.Contains("e.Key == Key.F1", StringComparison.Ordinal), "Window_KeyDown must handle F1");
        Check(mainCode.Contains("e.SystemKey == Key.Left", StringComparison.Ordinal), "Window_KeyDown must handle Alt+Left");

        foreach (var locale in new[] { "zh-Hans", "en" })
        {
            var resw = Read("src", "HelloZip", "Resources", "Strings", locale, "HelloZip.resw");
            foreach (var key in new[]
                     {
                         "Toolbar.More", "Main.MoreRename", "Main.MoreShortcuts", "Main.ShortcutHelpBody",
                         "Common.CopyDiagnostics", "Common.PasswordDropdownName", "Settings.DiagnosticsTitle",
                     })
            {
                Check(resw.Contains("name=\"" + key + "\"", StringComparison.Ordinal), locale + " resw must define " + key);
            }
        }
    }

    private static void LocalizationKeysConsistent()
    {
        var root = FindRepoRoot();
        var zh = ReadReswKeys(Path.Combine(root, "src", "HelloZip", "Resources", "Strings", "zh-Hans", "HelloZip.resw"));
        var en = ReadReswKeys(Path.Combine(root, "src", "HelloZip", "Resources", "Strings", "en", "HelloZip.resw"));
        var used = new SortedSet<string>(StringComparer.Ordinal);
        var sourceRoot = Path.Combine(root, "src", "HelloZip");
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*.*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                continue;
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            var text = File.ReadAllText(file);
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                         text, "LocalizationService\\.[TF]\\(\\s*\"([A-Za-z0-9_.]+)\""))
                used.Add(match.Groups[1].Value);
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                         text, "\"(Loc\\.([A-Za-z0-9_.]+))\""))
                used.Add(match.Groups[2].Value);
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                         text, "\\{DynamicResource\\s+Loc\\.([A-Za-z0-9_.]+)\\}"))
                used.Add(match.Groups[1].Value);
        }
        var missing = used.Where(key => !zh.Contains(key) || !en.Contains(key)).ToList();
        Check(used.Count > 400, $"localization scan should find the expected number of keys (found {used.Count})");
        Check(missing.Count == 0,
            "localization keys used by code/XAML must exist in both resw files: " + string.Join(", ", missing));
    }

    private static HashSet<string> ReadReswKeys(string path)
    {
        var text = File.ReadAllText(path);
        return System.Text.RegularExpressions.Regex.Matches(text, "name=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static void DiagnosticsReportFromSession()
    {
        EnsureWpfApplication();
        using var session = new AppSession(new InMemoryRegistryBackend());
        DiagnosticsService.ResetLastError();
        DiagnosticsService.RecordError(new HelloZipException("simulated failure password=hidden-pw", unchecked((int)0x8007052E)));
        var report = DiagnosticsService.BuildReport(session);
        var version = typeof(AppSession).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        Check(report.Contains("HelloZip diagnostics", StringComparison.Ordinal), "report has a header");
        Check(report.Contains("version=" + version, StringComparison.Ordinal), "report includes the app version");
        Check(report.Contains("abi=3", StringComparison.Ordinal), "report includes the engine ABI");
        Check(report.Contains("backend_zs_path=" + session.EnginePath, StringComparison.Ordinal), "report includes the ZS backend path");
        Check(report.Contains("backend_official_path=" + session.OfficialEnginePath, StringComparison.Ordinal), "report includes the official backend path");
        Check(report.Contains("backend_zs_sha256_pinned=" + DiagnosticsReport.PinnedZsBackendSha256, StringComparison.Ordinal),
            "report includes the pinned ZS hash");
        Check(report.Contains("config=(in-memory)", StringComparison.Ordinal), "report describes the active config backend");
        Check(report.Contains("log_dir=", StringComparison.Ordinal), "report includes a log directory");
        Check(report.Contains("worker_restarts=0", StringComparison.Ordinal), "report includes worker restart count");
        Check(report.Contains("last_error_hresult=0x8007052E", StringComparison.Ordinal), "report includes the last error HRESULT");
        Check(!report.Contains("hidden-pw", StringComparison.Ordinal), "report must redact passwords from the last error");

        var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
        try
        {
            Check(MessageDialog.DiagnosticsProvider is not null, "MainWindow wires the error-dialog diagnostics provider");
            var dialogText = MessageDialog.DiagnosticsProvider!();
            Check(dialogText is not null && dialogText.Contains("HelloZip diagnostics", StringComparison.Ordinal),
                "error dialog diagnostics provider returns the report");
        }
        finally
        {
            window.Close();
            MessageDialog.DiagnosticsProvider = null;
            DiagnosticsService.ResetLastError();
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
        // Keep the test application alive when individual windows close; otherwise WPF's
        // default OnLastWindowClose shutdown clears Application.Current and a later test
        // cannot create another Application in the same AppDomain.
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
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
