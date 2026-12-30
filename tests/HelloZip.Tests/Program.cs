using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using HelloZip;
using HelloZip.Services;
using HelloZip.Windows;
using HelloZip.Core;
using HelloZip.Core.Diagnostics;
using HelloZip.Core.Settings;
using HelloZip.Core.Storage;
using HelloZip.Core.Utilities;

namespace HelloZip.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static bool _currentTestFailed;
    private static readonly object TempSync = new();
    private static readonly List<string> _testRoots = new();
    private static readonly List<string> _trackedTempEntries = new();
    private static readonly List<string> _currentEvidence = new();
    private static readonly List<string> _cleanupFailures = new();
    private static bool _helloZipTestsParentExisted;
    private static bool _helloZipRootExisted;
    private static bool _helloZipOpenExisted;
    private static bool _helloZipToolExisted;
    private static bool _helloZipDragOutExisted;
    private static bool _helloZipTarExisted;
    private static bool _helloZipCliExisted;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var tempRoot = Path.GetTempPath();
        _helloZipTestsParentExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip.Tests"));
        _helloZipRootExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip"));
        _helloZipOpenExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip", "Open"));
        _helloZipToolExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip", "Tool"));
        _helloZipDragOutExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip", "DragOut"));
        _helloZipTarExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip", "Tar"));
        _helloZipCliExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip", "Cli"));
        Run("AppOptions rejects missing or empty values", OptionsFailClosed);
        Run("AppOptions parses isolated profile and CLI", OptionsParsing);
        Run("Font weight labels are concise and unique", FontWeightLabels);
        Run("Font fallback chain covers CJK for Segoe UI", FontFallbackChain);
        Run("DPI resize cursor is created", DpiCursor);
        Run("DPI resize cursor falls back when TEMP is unwritable and portable read-only window starts (R8-D2)", DpiResizeCursorFallsBackWhenTempUnwritableR8D2);
        Run("MainWindow.Show succeeds when TEMP is unwritable and keeps the portable read-only banner (R9-D1)", MainWindowShowSucceedsWhenTempUnwritableR9D1);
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
        Run("MainWindow busy gate rejects reentry, unlocks the root layout and queues forwarded work", MainWindowOperationGate);
        Run("Navigation service tracks back/forward stacks, limits and recent history", NavigationServiceBackForwardAndHistory);
        Run("Navigation service parses archive addresses and paths", NavigationServiceParsesAddresses);
        Run("Archive session controller opens, projects and resets archive state", ArchiveSessionControllerOpenProjectReset);
        Run("Archive session controller exposes mutation guards and password needs", ArchiveSessionControllerGuardsAndEncryption);
        Run("Archive session controller preserves prefixes and keeps state on open failures", ArchiveSessionControllerPrefixAndFailureState);
        Run("Archive session controller retries credentials with attempt limits", ArchiveSessionControllerPasswordRetries);
        Run("Archive entry prefix index matches projection and avoids per-navigation full scans", ArchiveEntryIndexMatchesProjectionAndCaches);
        Run("File operation service renames files and directories safely", FileOperationServiceRenames);
        Run("File operation service creates folders with name validation", FileOperationServiceNewFolder);
        Run("File operation service plans paste/drop transfers and clipboard clearing", FileOperationServiceTransferPlanning);
        Run("File operation service deletes filesystem items and reports failures", FileOperationServiceDelete);
        Run("FileSystem list service enumerates metadata in the background and honors cancellation", FileSystemListServiceBackgroundAndCancellation);
        Run("MainWindow discards stale directory loads and keeps the view on cancellation", MainWindowDirectoryLoadsDiscardStaleAndCanceledResults);
        Run("MainWindow keeps the open archive view when opening fails or is cancelled", MainWindowArchiveOpenFailureAndCancelKeepView);
        Run("MainWindow archive open failures and late switch keep the last committed view", MainWindowArchiveOpenFailuresAndLateSwitchKeepCommittedState);
        Run("Archive session controller async open retries credentials at most three times", ArchiveSessionControllerAsyncOpenRetries);
        Run("MainWindow async archive open prompts for passwords on the UI thread", MainWindowAsyncOpenPromptsOnUiThread);
        Run("MainWindow More menu and shortcut help contracts", MoreMenuAndShortcutHelpContracts);
        Run("ZIP file name encoding GUI integration contracts", ZipEncodingGuiIntegrationContracts);
        Run("MainWindow toolbar structure contract", MainWindowToolbarStructureContract);
        Run("Theme and XAML accessibility contracts", AccessibilityStyleContracts);
        Run("Theme: Palette.Light freezes the 97-key manifest and exact light values", ThemePaletteManifestContracts);
        Run("Theme: XAML and C# contain no hardcoded hex colors outside palette dictionaries", ThemeNoHardcodedHexContracts);
        Run("Theme: every palette key reference uses DynamicResource and resolves", ThemePaletteReferencesDynamicContracts);
        Run("Theme: chrome and icon colors are sourced from palette resources", ThemeCodeColorSourceContracts);
        Run("Theme: Palette key/type symmetry holds across all theme palettes", ThemePaletteSymmetryContracts);
        Run("Theme Phase 1: ThemeMode resolution, settings roundtrip, exchange and live Light/Dark switch", ThemePhase1DarkModeContracts);
        Run("Theme Phase 2: High Contrast precedence, DWM skip and live palette roundtrip", ThemePhase2HighContrastContracts);
        Run("Merged audit fixes: security, staging, HC contrast, history, columns and archive index", MergedAuditFixesRegressions);
        Run("Accessibility actual localized names, label objects and focus templates (S12)", AccessibilityActualNamesLabelsFocusAndLocalization);
        Run("Accessibility labeled forms, list row names and keyboard focus states (D1)", AccessibilityLabeledFormsListNamesAndFocusStatesD1);
        Run("Dynamic font resources follow 6/10/13/32pt without losing accessible names (D2)", DynamicFontResourcesPreserveAccessibleNamesD2);
        Run("FitColumnsToViewport keeps column widths valid at 6/10/13/32pt and 760/1800 DIP (R8-D1)", FitColumnsToViewportKeepsColumnWidthsSafeAcrossFontSizesAndViewportsR8D1);
        Run("HashWindow and CreateArchiveWindow layouts stay unclipped and non-overlapping at 6/10/13/32pt (R8-D4)", DynamicFontLayoutHashAndCreateWindowsR8D4);
        Run("SettingsWindow nav items, buttons and dropdowns scale vertically without clipping at 6/10/13/32pt (R9-F1)", DynamicFontLayoutSettingsWindowR9F1);
        Run("HashWindow exposes MD5 and SHA-512 algorithm options", HashWindowAlgorithmOptionsContract);
        Run("Password book read-only banner deduplicates causes and keeps safety notices (D2)", PasswordBookReadOnlyBannerDeduplicatesCauseD2);
        Run("Progress window accessible name and restrained notifications (D2)", ProgressWindowAnnouncementsD2);
        Run("Localization keys used by code and XAML exist in both resw files", LocalizationKeysConsistent);
        Run("Code fallbacks match zh-Hans resources and retired keys stay removed", CodeFallbackTextsMatchZhHans);
        Run("UI-01 rejected mutation passwords are never cached", MutationPasswordFailuresAreNotCached);
        Run("Settings window rolls back and reports repeated save failures", SettingsWindowSaveFailuresRollbackAndReport);
        Run("Settings window exposes seven pages in order", SettingsWindowSevenPagesContract);
        Run("Default file association catalog matches ArchiveTypes and Registry.wxi", FileAssociationCatalogAndRegistryContract);
        Run("Phase 1 Batch 1 settings, presets and helpers work without regressions", Phase1Batch1SettingsAndHelpersContract);
        Run("Phase 1 Batch 2 columns, exclusion rules and one-step TAR extract", Phase1Batch2ColumnsExclusionsAndOneStepTarContract);
        Run("Phase 1 Batch 3 recent history, settings exchange and compress defaults", Phase1Batch3HistoryExchangeAndCompressDefaultsContract);
        Run("Phase 1 Batches 1-3 real end-to-end engine, window and large-font matrix", Phase1Batches1To3RealEndToEndStress);
        Run("Settings removable-only option follows the work folder mode", SettingsWorkRemovableCheckFollowsWorkFolderMode);
        Run("zh-Hans UI terminology follows the unified glossary", TerminologyForbiddenWordsGuard);
        Run("Main window settings persistence failures are reported", MainWindowSettingsSaveFailuresAreReported);
        Run("GridView column order skips rebuild when the desired sequence already matches", GridViewColumnOrderSkipsRebuildWhenUnchanged);
        Run("Async diagnostics generation shows error dialog immediately and cancels on close", AsyncDiagnosticsGenerationInDialogAndSettings);
        Run("Archive empty-folder delete explains instead of silently returning", ArchiveEmptyFolderDeleteExplains);
        Run("Read-only archive F2 rename explains instead of silently returning", ReadOnlyArchiveRenameExplains);
        Run("Empty clipboard paste explains instead of silently returning", EmptyClipboardPasteExplains);
        Run("Toolbar command availability refreshes before the first directory load", ToolbarAvailabilityRefreshesBeforeFirstLoad);
        Run("UI-02 single-item commands reject multi-selection in rules, menus and handlers", SingleItemCommandRulesAndMainWindowAvailability);
        Run("UI-04 inline rename is cancelled when the selection changes", InlineRenameIsCancelledWhenSelectionChanges);
        Run("UI-05/06 dialogs stay inside the work area and scroll long bodies", DialogWorkAreaAndScrollContracts);
        Run("UI-05/06 main window stays inside 1366x768@150% work area without clipping", MainWindowWorkAreaConstraintBoundary);
        Run("main window placement restore/clamp and settings roundtrip", MainWindowPlacementRestoreAndClamp);
        Run("dialog owner minimization, unified ownership and work-area position clamp", DialogOwnerAndWorkAreaPositionClampBoundaries);
        Run("window placement edge matrix and minimized dialog ownership (S13)", WindowPlacementEdgeMatrixAndMinimizedDialogOwnership);
        Run("Portable read-only folder falls back to temp profile and saves settings", PortableReadOnlyFallbackTempProfileAndSave);
        Run("Portable read-only fallback degrades to memory read-only and shows localized notice", PortableReadOnlyFallbackMemoryAndNotice);
        Run("Password book unreadable state, rebuild confirmation and settings summary", PasswordBookReadOnlyUiAndRebuild);
        Run("Password dialogs clear inputs on close and do not mirror hidden plaintext", PasswordDialogsClearInputsOnClose);
        Run("Password reveal focus handles mouse click, UIA Toggle, and keyboard Space (R8-D5)", PasswordRevealFocusTransfersAcrossClickToggleAndSpaceR8D5);
        Run("Credential lifecycle static contracts (HZ_PASSWORD, protocol frame zeroing)", CredentialLifecycleStaticContracts);
        Run("Large selection --paths-file handoff validation, merge and immediate delete (SHELL-01)", LargeSelectionPathsFileHandoff);
        Run("UI-07 virtual archive folders fail fast before an inline rename", VirtualFolderRenameFailsFastAndArchiveAddressValidation);
        Run("UI-08 sort and refresh restore the selected rows", SortAndRefreshPreserveSelection);
        Run("UI-09 accessible names and keyboard help are wired into XAML", AccessibilityLabelContracts);
        Run("UI-10 low-priority dialog, password, default-name and localization consistency", LowPriorityDialogConsistencyContracts);
        Run("Round-3 navigation, forwarding, selection and drag-out hardening", Round3NavigationAndForwardingContracts);
        Run("Zone: FileCommitted propagation failures abort temp open/tool flows after Extract", ZonePropagationFailuresAbortTempOpenAndToolMaterialize);
        Run("Diagnostics report from session redacts and pins backends", DiagnosticsReportFromSession);
        Run("User flow: open archive, extract conflicts, completion dialog deletes archive", UserFlowOpenExtractConflictsAndCompleteDialog);
        Run("MainWindow ExecuteSafeAsync create/extract errors, cancel and retry restore controls and release temp sessions", MainWindowExecuteSafeCreateExtractErrorCancelRetry);
        Run("A3 extraction policy confirmation and allow-large retry", ExtractionPolicyLimitConfirmAndAllowLarge);
        Run("Opt-in quick compress and plain extract end-to-end flows", OptInQuickCompressAndPlainExtractFlows);
        Run("MainWindow individual compression partial success keeps actual outputs and session semantics (S08)", MainWindowIndividualPartialSuccessKeepsActualOutputsAndSessionSemantics);
        Run("MainWindow legacy ZIP encoding reopen, selected extraction, temp encoding and refresh (S09)", MainWindowLegacyEncodingReopenSelectedExtractionTempAndRefresh);
        Run("User flow: startup --open A then forwarded --open B (including during a headless command)", UserFlowStartupOpenAndForwardedOpen);
        Run("User flow: overwriting the open archive reopens it (single and individual)", UserFlowOverwriteOpenArchiveReopens);
        Run("Overwriting the open archive clears stale custom encoding only on success", RewriteOpenArchiveEncodingRecovery);
        Run("User flow: case-only rename of a file and a directory", UserFlowCaseOnlyRenameFileAndDirectory);
        Run("User flow: deleting the open archive after extraction exits archive mode", UserFlowDeleteOpenArchiveAfterExtractExitsArchiveMode);
        Run("User flow: compress with a reparse point in the source keeps every source", UserFlowCompressReparseSourceKeepsSources);
        Run("User flow: partially failed individual compression keeps every source", UserFlowCompressIndividuallyPartialFailureKeepsSources);
        Run("Accessibility: dialog initial focus, Esc cancel and input labels", AccessibilityFocusAndEscapeContracts);
        Run("Progress window pause toggle updates label, taskbar state and status", ProgressWindowPauseToggleUpdatesLabelAndState);
        Run("Progress window background toggle routes priority to the supplied target", ProgressWindowBackgroundToggleRoutesToTarget);
        Run("MainWindow progress windows are created through the engine/local factories", ProgressWindowsUseEngineOrLocalFactories);
        Run("Worker engine background priority lowers and restores the worker process", WorkerEngineBackgroundPriorityLowersWorkerProcess);
        Run("Worker killed mid-operation resets archive session and recovers headlessly", WorkerCrashResetsArchiveSessionAndRecovers);
        Run("Architecture: layer and worker-protocol boundaries stay enforced", ArchitectureLayersAndProtocolBoundaries);
        Run("Architecture: ABI version and backend SHA-256 pins stay in sync", AbiAndBackendPinsStayInSync);
        Run("Architecture: Core and Worker user-visible strings go through CoreText", CoreAndWorkerStringsUseCoreText);
        CompleteRun();
        Console.WriteLine($"Result: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static bool MarkFailed()
    {
        _currentTestFailed = true;
        return true;
    }

    private static bool TryDeleteTree(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var extended = full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full : @"\\?\" + full;
            if (!Directory.Exists(extended) && !File.Exists(extended))
                return true;
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    DeleteTreeCore(extended);
                    return true;
                }
                catch (Exception) when (attempt < 9)
                {
                    Thread.Sleep(100);
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void DeleteTreeCore(string path)
    {
        if (File.Exists(path))
        {
            try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
            File.Delete(path);
            return;
        }
        if (!Directory.Exists(path))
            return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            File.Delete(file);
        }
        foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.TopDirectoryOnly))
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(dir, recursive: false);
                continue;
            }
            DeleteTreeCore(dir);
        }
        try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
        Directory.Delete(path, recursive: false);
    }

    private static void RecordCleanupFailure(string path)
    {
        _cleanupFailures.Add(path);
        Console.WriteLine($"TEMP_CLEANUP_FAILED {path}");
    }

    private static void CompleteRun()
    {
        if (_cleanupFailures.Count > 0 && _failed == 0)
        {
            foreach (var path in _cleanupFailures)
            {
                _failed++;
                Console.WriteLine("FAIL  temp cleanup failed: " + path);
            }
        }
        if (_failed > 0)
            return;
        var tempRoot = Path.GetTempPath();
        var helloZipTestsParent = Path.Combine(tempRoot, "HelloZip.Tests");
        if (!_helloZipTestsParentExisted && Directory.Exists(helloZipTestsParent) &&
            !Directory.EnumerateFileSystemEntries(helloZipTestsParent).Any())
        {
            try { Directory.Delete(helloZipTestsParent); }
            catch
            {
                _failed++;
                Console.WriteLine("FAIL  temp cleanup failed: " + helloZipTestsParent);
            }
        }
        var helloZipRoot = Path.Combine(tempRoot, "HelloZip");
        foreach (var (existed, subPath) in new[]
                 {
                     (_helloZipOpenExisted, Path.Combine(helloZipRoot, "Open")),
                     (_helloZipToolExisted, Path.Combine(helloZipRoot, "Tool")),
                     (_helloZipDragOutExisted, Path.Combine(helloZipRoot, "DragOut")),
                     (_helloZipTarExisted, Path.Combine(helloZipRoot, "Tar")),
                     (_helloZipCliExisted, Path.Combine(helloZipRoot, "Cli")),
                 })
        {
            if (existed || !Directory.Exists(subPath) || Directory.EnumerateFileSystemEntries(subPath).Any())
                continue;
            try { Directory.Delete(subPath); }
            catch
            {
                _failed++;
                Console.WriteLine("FAIL  temp cleanup failed: " + subPath);
            }
        }
        if (!_helloZipRootExisted && Directory.Exists(helloZipRoot) &&
            !Directory.EnumerateFileSystemEntries(helloZipRoot).Any())
        {
            try { Directory.Delete(helloZipRoot); }
            catch
            {
                _failed++;
                Console.WriteLine("FAIL  temp cleanup failed: " + helloZipRoot);
            }
        }
    }

    private static void Run(string name, Action body)
    {
        lock (TempSync)
        {
            _testRoots.Clear();
            _trackedTempEntries.Clear();
            _currentEvidence.Clear();
        }
        _currentTestFailed = false;
        try
        {
            body();
            _passed++;
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception exception) when (MarkFailed())
        {
            _failed++;
            Console.WriteLine("FAIL  " + name + ": " + exception.Message);
            var printed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in _testRoots.Concat(_trackedTempEntries).Concat(_currentEvidence))
            {
                if (!printed.Add(path))
                    continue;
                if (Directory.Exists(path))
                    Console.WriteLine($"EVIDENCE_DIR={path}");
                else if (File.Exists(path))
                    Console.WriteLine($"EVIDENCE_FILE={path}");
            }
        }
        finally
        {
            if (!_currentTestFailed)
            {
                string[] roots;
                string[] tracked;
                lock (TempSync)
                {
                    roots = _testRoots.ToArray();
                    tracked = _trackedTempEntries.ToArray();
                }
                foreach (var root in roots)
                {
                    if (!TryDeleteTree(root))
                        RecordCleanupFailure(root);
                }
                foreach (var entry in tracked)
                {
                    if (!TryDeleteTree(entry))
                        RecordCleanupFailure(entry);
                }
            }
            lock (TempSync)
            {
                _testRoots.Clear();
                _trackedTempEntries.Clear();
                _currentEvidence.Clear();
            }
            _currentTestFailed = false;
        }
    }

    private static void TrackTempEntry(string path)
    {
        lock (TempSync)
        {
            _trackedTempEntries.Add(path);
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
        foreach (var cmd in new[]
                 {
                     "--compress", "--extract", "--test", "--hash", "--smart-extract", "--smart-extract-to-folder",
                     "--extract-here", "--extract-to-folder", "--compress-zip", "--compress-7z",
                 })
            Check(AppOptions.Parse([cmd, "--", "a.zip"]).IsHeadlessCommand, $"{cmd} must run headlessly without MainWindow");
        Equal(CliCommand.ExtractHere, AppOptions.Parse(["--extract-here", "--", "a.zip"]).Command, "--extract-here maps");
        Equal(CliCommand.ExtractToFolder, AppOptions.Parse(["--extract-to-folder", "--", "a.zip"]).Command, "--extract-to-folder maps");
        Equal(CliCommand.CompressZip, AppOptions.Parse(["--compress-zip", "--", "a.txt"]).Command, "--compress-zip maps");
        Equal(CliCommand.Compress7z, AppOptions.Parse(["--compress-7z", "--", "a.txt"]).Command, "--compress-7z maps");
        var quickTemp = Path.Combine(Path.GetTempPath(), "hz-quick-name-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(quickTemp);
        try
        {
            var sampleFile = Path.Combine(quickTemp, "report.txt");
            File.WriteAllText(sampleFile, "hello");
            var firstZip = MainWindow.ResolveUniqueQuickArchivePath(quickTemp, [sampleFile], "zip");
            Equal(Path.Combine(quickTemp, "report.zip"), firstZip, "quick zip uses source stem");
            File.WriteAllText(firstZip, "existing");
            var secondZip = MainWindow.ResolveUniqueQuickArchivePath(quickTemp, [sampleFile], "zip");
            Equal(Path.Combine(quickTemp, "report (2).zip"), secondZip, "quick zip avoids clobbering existing file");
            var first7z = MainWindow.ResolveUniqueQuickArchivePath(quickTemp, [sampleFile], "7z");
            Equal(Path.Combine(quickTemp, "report.7z"), first7z, "quick 7z uses .7z extension");
        }
        finally
        {
            try { Directory.Delete(quickTemp, recursive: true); } catch { }
        }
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

    private static void DpiResizeCursorFallsBackWhenTempUnwritableR8D2()
    {
        EnsureWpfApplication();
        var root = CreateTestRoot("d2-cursor-temp");
        var originalTemp = Environment.GetEnvironmentVariable("TEMP");
        var originalTmp = Environment.GetEnvironmentVariable("TMP");
        try
        {
            var appBase = Path.Combine(root, "portable-app");
            var dataDir = Path.Combine(appBase, "data");
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(appBase, "portable.mode"), "1");
            var profile = Path.Combine(dataDir, "profile.json");
            Check(new SettingsStore(new FileRegistryBackend(profile)).Save(new HelloZipSettings { Language = "zh-Hans" }),
                "seed portable profile for the read-only fallback startup");
            var tempRoot = Path.Combine(root, "temp-root");
            var resolution = PortableStorageResolver.Resolve(
                appBase, tempRoot, _ => RegistryWriteResult.Fail(RegistryOperationStatus.PermissionDenied, "simulated read-only filesystem"));
            Check(resolution.Mode == PortableStorageMode.ReadOnlyMemory,
                "both portable and temp storage unwritable must select the read-only memory fallback");

            var blockedTemp = Path.Combine(root, "temp-is-a-file");
            File.WriteAllText(blockedTemp, "not a directory");
            try
            {
                Environment.SetEnvironmentVariable("TEMP", blockedTemp);
                Environment.SetEnvironmentVariable("TMP", blockedTemp);
                Check(string.Equals(
                        Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        blockedTemp, StringComparison.OrdinalIgnoreCase),
                    "process TEMP override must point at the unwritable path for the cursor probe");

                var cursor = DpiResizeCursor.Create(1.0);
                Check(cursor is not null,
                    "cursor creation must fall back instead of throwing when the temp directory is unwritable");

                using var session = new AppSession(resolution.Backend);
                session.ApplyResources();
                var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
                try
                {
                    window.TestUiMode = true;
                    Check(window.TryFindResource(DpiResizeCursor.ResourceKey) is System.Windows.Input.Cursor,
                        "the main window applies a cursor resource even when the custom cursor cannot be created");
                    window.ShowPortableFallbackNotice(resolution);
                    Check(window.PortableFallbackBanner.Visibility == Visibility.Visible,
                        "the portable read-only fallback banner stays visible after startup");
                    Check(window.PortableFallbackNoticeText.Text.Contains("simulated read-only filesystem", StringComparison.Ordinal),
                        "the banner keeps the read-only fallback reason: " + window.PortableFallbackNoticeText.Text);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("TEMP", originalTemp);
                Environment.SetEnvironmentVariable("TMP", originalTmp);
            }
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void MainWindowShowSucceedsWhenTempUnwritableR9D1()
    {
        EnsureWpfApplication();
        var root = CreateTestRoot("r9d1-show-temp");
        var originalTemp = Environment.GetEnvironmentVariable("TEMP");
        var originalTmp = Environment.GetEnvironmentVariable("TMP");
        try
        {
            var appBase = Path.Combine(root, "portable-app");
            var dataDir = Path.Combine(appBase, "data");
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(appBase, "portable.mode"), "1");
            var profile = Path.Combine(dataDir, "profile.json");
            Check(new SettingsStore(new FileRegistryBackend(profile)).Save(new HelloZipSettings { Language = "zh-Hans" }),
                "seed portable profile for the read-only Show regression");
            var tempRoot = Path.Combine(root, "temp-root");
            var resolution = PortableStorageResolver.Resolve(
                appBase, tempRoot, _ => RegistryWriteResult.Fail(RegistryOperationStatus.PermissionDenied, "simulated read-only filesystem"));
            Check(resolution.Mode == PortableStorageMode.ReadOnlyMemory,
                "both portable and temp storage unwritable must select the read-only memory fallback");

            var blockedTemp = Path.Combine(root, "temp-is-a-file");
            File.WriteAllText(blockedTemp, "not a directory");
            try
            {
                Environment.SetEnvironmentVariable("TEMP", blockedTemp);
                Environment.SetEnvironmentVariable("TMP", blockedTemp);
                Check(string.Equals(
                        Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        blockedTemp, StringComparison.OrdinalIgnoreCase),
                    "process TEMP override must point at the unwritable path for the Show probe");

                using var session = new AppSession(resolution.Backend);
                session.ApplyResources();
                var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
                try
                {
                    window.TestUiMode = true;
                    window.ShowInTaskbar = false;
                    window.ShowActivated = false;
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = -20000;
                    window.Top = -20000;
                    WindowAppearanceHelper.SetSkipPositionClamp(window, true);
                    window.ShowPortableFallbackNotice(resolution);

                    // Real WPF Show() realizes the column headers. With the old template this
                    // reaches GridViewColumnHeader.get_SplitCursor() -> Cursor.LoadFromStream()
                    // and throws when %TEMP% is unwritable; the gripper-less template must keep
                    // Show() and the fallback banner working.
                    window.Show();
                    window.UpdateLayout();
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                    {
                        Interval = TimeSpan.FromMilliseconds(150),
                    };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        frame.Continue = false;
                    };
                    timer.Start();
                    Dispatcher.PushFrame(frame);

                    Check(window.IsVisible, "MainWindow.Show() must succeed when TEMP is unwritable");
                    Check(window.Left <= -10000 && window.Top <= -10000,
                        $"off-screen test MainWindow must stay off-screen instead of jumping onto the desktop (got {window.Left}, {window.Top})");
                    Check(Application.Current is not HelloZip.Program && HelloZip.Program.Session is null,
                        "HelloZip.Tests must never run HelloZip.Program.OnStartup() or pop a live MainWindow during Dispatcher.PushFrame");
                    Check(window.PortableFallbackBanner.Visibility == Visibility.Visible,
                        "the portable read-only fallback banner stays visible after Show()");
                    Check(window.PortableFallbackNoticeText.Text.Contains("simulated read-only filesystem", StringComparison.Ordinal),
                        "the banner keeps the read-only fallback reason: " + window.PortableFallbackNoticeText.Text);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("TEMP", originalTemp);
                Environment.SetEnvironmentVariable("TMP", originalTmp);
            }
        }
        finally
        {
            DeleteTestRoot(root);
        }

        // Normal writable TEMP keeps the original resizable column-header path untouched.
        using var normalSession = new AppSession(new InMemoryRegistryBackend());
        normalSession.ApplyResources();
        var normalWindow = new MainWindow(normalSession, AppOptions.Parse([]), new FakeArchiveEngine());
        try
        {
            Check(normalWindow.DetailsGridView.AllowsColumnReorder,
                "normal TEMP mode keeps column reorder/resize enabled");
            Check(normalWindow.DetailsGridView.ColumnHeaderContainerStyle is null,
                "normal TEMP mode leaves the default resizable column-header style in place");
        }
        finally
        {
            normalWindow.Close();
        }
    }

    private static void FontFallbackChain()
    {
        var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        var resolved = FontHelper.Resolve("Segoe UI", 13.333);
        Equal("Segoe UI", resolved.FamilyName, "family name stays the selected primary");
        Check(resolved.DisplayName.StartsWith("Segoe UI", StringComparison.Ordinal), "display name stays concise");
        Check(resolved.Family.Source.StartsWith("Segoe UI,", StringComparison.Ordinal), "composite family starts with selected primary");
        var expectedInstalled = FontHelper.UiFallbackCandidates
            .Where(name => installed.Contains(name))
            .Where(name => !string.Equals(name, "Segoe UI", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var expectedInstalledCount = expectedInstalled.Count;
        Check(resolved.FallbackFamilies.Count > 0 || expectedInstalledCount == 0, "explicit fallback chain is not empty");
        Check(resolved.FallbackFamilies.SequenceEqual(expectedInstalled, StringComparer.OrdinalIgnoreCase), "all installed fallback candidates are appended in documented order");
        Check(!resolved.FallbackFamilies.Contains("Segoe UI", StringComparer.OrdinalIgnoreCase), "primary is not duplicated in fallback list");
        // CI runners (Windows Server) may not ship any CJK font. Only assert CJK fallback
        // behavior when a CJK family is actually installed; the ordering/no-dup checks above
        // still run everywhere.
        var cjkCandidates = new[]
        {
            "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans SC", "DengXian",
            "SimSun", "NSimSun", "Microsoft JhengHei UI", "Yu Gothic UI",
        };
        var firstInstalledCjk = cjkCandidates.FirstOrDefault(name => installed.Contains(name));
        if (firstInstalledCjk is not null)
        {
            Equal(firstInstalledCjk, resolved.FallbackFamilies[0], "first installed CJK fallback is used in documented order");

            // Inspect WPF's actual drawing output: Latin should use Segoe UI while Chinese
            // text with the same primary must be drawn from the first available CJK fallback.
            var latinFonts = DrawnFontFamilies("HelloZip 0123456789", resolved.Family);
            var cjkFonts = DrawnFontFamilies("显示类型文件大小压缩与解压", resolved.Family);
            Console.WriteLine("      drawn latin fonts: " + string.Join("; ", latinFonts.Distinct()));
            Console.WriteLine("      drawn CJK fonts  : " + string.Join("; ", cjkFonts.Distinct()));
            Check(latinFonts.Any(f => f.Contains("Segoe UI", StringComparison.OrdinalIgnoreCase)), "Latin glyphs use primary Segoe UI");
            Check(cjkFonts.Any(f => f.Contains(firstInstalledCjk, StringComparison.OrdinalIgnoreCase)), $"Chinese glyphs explicitly use {firstInstalledCjk} fallback");
            Check(!cjkFonts.Any(f => f.Contains("Segoe UI", StringComparison.OrdinalIgnoreCase)), "Chinese glyphs do not fall through to global Segoe UI fallback");
        }
        else
        {
            Console.WriteLine("      (no CJK fallback font installed in this environment; CJK drawing assertions skipped)");
        }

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
        Equal("Compress", service.Get("HelloZip/Toolbar.Add", string.Empty), "English toolbar Add");
        Equal("This folder is empty", service.Get("HelloZip/FileList.Empty", string.Empty), "English empty state");
        Equal("Modified", service.Get("HelloZip/FileList.ModifiedHeader", string.Empty), "English modified header");
        service.Apply("zh-Hans");
        Equal("压缩", service.Get("HelloZip/Toolbar.Add", string.Empty), "Chinese toolbar Add");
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
        lock (TempSync)
        {
            _testRoots.Add(root);
        }
        return root;
    }

    private static void DeleteTestRoot(string root)
    {
        if (_currentTestFailed)
        {
            _currentEvidence.Add(root);
            return;
        }
        if (!TryDeleteTree(root))
            RecordCleanupFailure(root);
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
        Check(unknown.Error!.Contains("--unknown-option", StringComparison.Ordinal) &&
              (unknown.Error.Contains("未知选项", StringComparison.Ordinal) ||
               unknown.Error.Contains("Unknown option", StringComparison.OrdinalIgnoreCase)),
            "unknown option is reported");

        var missingDataDir = AppOptions.Parse(["--data-dir", "--open"]);
        Check(missingDataDir.Error is not null, "--data-dir followed by another option is missing a value");
        Equal((string?)null, missingDataDir.DataDirectory, "missing --data-dir value is not consumed as a path");

        // CRED-01: the GUI unknown-option error feeds both the message box and the --self-test
        // report, so password spellings must already be masked in Options.Error.
        const string guiSecret = "topsecret-cred01-gui";
        var passwordLike = AppOptions.Parse(["--self-test", "--password=" + guiSecret]);
        Check(passwordLike.Error is not null, "--password=... is rejected as an unknown GUI option");
        Check(!passwordLike.Error!.Contains(guiSecret, StringComparison.Ordinal),
            "GUI option error must not contain the plaintext password: " + passwordLike.Error);
        Check(passwordLike.Error.Contains("--password=***", StringComparison.Ordinal),
            "GUI option error should mask the password value: " + passwordLike.Error);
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
        Equal("level=5;method=LZMA2;dict=16m;tm=1;tc=1;ta=0;fb=64;threads=4;volume=100m;raw=s=off mt=on",
            advanced, "7z omits default solid= when raw= explicitly overrides s=");
        Equal("level=5;method=LZMA2;solid=256m",
            ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "", "", true, "", "", "", "", null, null, null, "256m"),
            "7z emits explicit solid block size when provided");
        Equal("level=5;method=LZMA2;solid=1",
            ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "", "", true, "", "", "", "", null, null, null),
            "7z empty advanced options");
    }

    private static void ArchiveOptionBuilderZip()
    {
        var zip = ArchiveOptionBuilder.Build(
            "zip", "5", "LZMA", "16m", "4", true, "32", "ZipCrypto", "100m", "x=1");
        Equal("level=5;method=LZMA;dict=16m;fb=32;em=ZipCrypto;threads=4;volume=100m;raw=x=1",
            zip, "zip LZMA keeps dict/fb/em/volume/threads and omits solid");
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
        Equal(12, ArchiveOptionBuilder.GetSupportedMethods("7z").Count, "7z exposes all 12 verified codecs (FLZMA2 retired)");
        Equal(7, ArchiveOptionBuilder.GetSupportedMethods("zip").Count, "zip exposes all 7 verified codecs (ZSTD write retired)");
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
        var pipeFixtureRoot = CreateTestRoot("pipe-identity");
        var tempFile = Path.Combine(pipeFixtureRoot, "not-a-pipe-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(tempFile, "x");
        using (var file = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var fakePipe = new SafePipeHandle(file.SafeFileHandle.DangerousGetHandle(), ownsHandle: false))
        {
            Check(!SingleInstance.IsPipeServerOwnedBySid(fakePipe, sid), "a non-pipe handle is rejected");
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

    private static void ArchiveEntryIndexMatchesProjectionAndCaches()
    {
        var root = CreateTestRoot("archive-entry-index");
        try
        {
            var archivePath = Path.Combine(root, "indexed.7z");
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
                TestEntry(9, "sub/nested/other.txt", size: 41),
                TestEntry(10, "sub/nested/deeper/file.txt", size: 42),
                TestEntry(11, "IMPLICIT/a/b/c.bin", size: 43),
                TestEntry(12, "root.txt", size: 31),
            };
            var index = new ArchiveEntryIndex(entries);
            var rootView = index.GetVisibleEntries("");
            Equal(4, rootView.Count, "root bucket count");
            Equal("sub", rootView[0].Name, "root first directory");
            Equal("root.txt", rootView[1].Name, "root direct file");
            Check(rootView[1].ArchiveIndex == 4 && rootView[1].Size == 30, "root direct file keeps first entry metadata");
            Equal("empty", rootView[2].Name, "explicit empty directory");
            Equal("IMPLICIT", rootView[3].Name, "implicit virtual directory");
            Check(rootView[3].IsDirectory && rootView[3].RelativePath == "IMPLICIT", "virtual directory relative path");

            var subView = index.GetVisibleEntries("sub/");
            Equal(3, subView.Count, "sub bucket count");
            Equal("a.txt", subView[0].Name, "sub duplicate file deduplicated");
            Check(subView[0].ArchiveIndex == 1 && subView[0].Size == 10, "duplicate file keeps first metadata");
            Equal("b.zip", subView[1].Name, "sub archive file");
            Equal("nested", subView[2].Name, "sub nested virtual directory");
            Check(subView[2].RelativePath == "sub/nested", "nested directory relative path");

            var nestedView = index.GetVisibleEntries("sub/nested/");
            Equal(3, nestedView.Count, "nested bucket count");
            Equal("file.txt", nestedView[0].Name, "nested file from backslash path");
            Equal("other.txt", nestedView[1].Name, "nested file");
            Equal("deeper", nestedView[2].Name, "nested deeper virtual directory");

            var implicitView = index.GetVisibleEntries("implicit/");
            Equal(1, implicitView.Count, "implicit directory bucket");
            Equal("a", implicitView[0].Name, "implicit nested directory");
            Equal("IMPLICIT/a", implicitView[0].RelativePath, "implicit nested relative path");
            var implicitDeep = index.GetVisibleEntries("implicit/a/b/");
            Equal(1, implicitDeep.Count, "implicit deep bucket");
            Equal("c.bin", implicitDeep[0].Name, "implicit deep direct file");
            Equal(0, index.GetVisibleEntries("missing/").Count, "missing prefix is empty");
            Equal(4, index.GetVisibleEntries(null).Count, "null prefix resolves to root bucket");

            // One lazily built index per opened entry list: repeated navigation must not rebuild it.
            var session = new FakeArchiveSession { Entries = entries, FormatName = "7z" };
            var engine = new FakeArchiveEngine { OpenHandler = (_, _) => session };
            var controller = new ArchiveSessionController();
            var callbacks = CreateOpenCallbacks([], [], []);
            Check(controller.OpenArchive(engine, archivePath, null, promptOnFailure: false, preservePrefix: false, callbacks).Success, "open indexed archive");
            for (var i = 0; i < 20; i++)
            {
                controller.ArchivePrefix = "";
                Equal(4, controller.GetVisibleEntries().Count, "root view from cache");
                controller.ArchivePrefix = "sub/";
                Equal(3, controller.GetVisibleEntries().Count, "sub view from cache");
                controller.ArchivePrefix = "sub/nested/";
                Equal(3, controller.GetVisibleEntries().Count, "nested view from cache");
            }
            Equal(1, controller.EntryIndexBuildCount, "index built exactly once across repeated navigation");
            controller.Reset();

            // Large archive: switching prefixes must not rescan all entries.
            var many = new List<EntryInfo>(40_000);
            uint entryIndex = 0;
            for (var dir = 0; dir < 2_000; dir++)
            {
                for (var file = 0; file < 20; file++)
                    many.Add(TestEntry(entryIndex++, $"dir{dir:0000}/file{file:00}.txt", size: 1));
            }
            var largeIndex = new ArchiveEntryIndex(many);
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var total = 0;
            for (var i = 0; i < 4_000; i++)
            {
                var dir = i % 2_000;
                total += largeIndex.GetVisibleEntries($"dir{dir:0000}/").Count;
            }
            stopwatch.Stop();
            Equal(80_000, total, "large archive prefix lookups return expected counts");
            Check(stopwatch.ElapsedMilliseconds < 1_500,
                $"4,000 prefix lookups on 40,000 entries should avoid full rescans (took {stopwatch.ElapsedMilliseconds} ms)");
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

            Equal(NewFolderResult.Created, service.CreateNewFolder(root, "新建文件夹", ShowError), "valid folder is created");
            Check(Directory.Exists(Path.Combine(root, "新建文件夹")), "folder exists on disk");
            Equal(0, errors.Count, "valid folder shows no error");
            Equal(NewFolderResult.Cancelled, service.CreateNewFolder(root, "   ", ShowError), "blank name is ignored");
            Equal(0, errors.Count, "blank name shows no error");
            Equal(NewFolderResult.InvalidName, service.CreateNewFolder(root, "bad/name", ShowError), "invalid name is rejected");
            Equal(1, errors.Count, "invalid name reports an error");
            Equal(LocalizationService.T("Common.InvalidName", "名称无效：不能包含非法字符、结尾的点或空格、保留设备名，且长度不能超过 255 个字符。"),
                errors[0].Message, "invalid folder message");
            Equal(LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"), errors[0].Title, "invalid folder title");

            // UI-03: an existing folder must never be silently reused as a successful create.
            File.WriteAllText(Path.Combine(root, "新建文件夹", "sentinel.txt"), "old");
            errors.Clear();
            Equal(NewFolderResult.AlreadyExists, service.CreateNewFolder(root, "新建文件夹", ShowError),
                "an existing directory with the same name is a conflict");
            Equal(1, errors.Count, "the directory conflict reports an error");
            Equal(LocalizationService.T("Cmd.NewFolderExists", "同名文件或文件夹已存在，请换一个名称。"), errors[0].Message,
                "the conflict message explains the name clash");
            Equal(LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"), errors[0].Title, "conflict title");
            Equal("old", File.ReadAllText(Path.Combine(root, "新建文件夹", "sentinel.txt")),
                "the existing folder's content is untouched");

            // Case differs only: Windows treats the names as the same object, so it is a conflict too.
            Directory.CreateDirectory(Path.Combine(root, "MixedCaseFolder"));
            errors.Clear();
            Equal(NewFolderResult.AlreadyExists, service.CreateNewFolder(root, "mixedcasefolder", ShowError),
                "a case-only alias cannot create/reuse a folder (precondition: case-insensitive volume)");
            Equal(1, errors.Count, "the case-only conflict reports an error");

            // An existing file with the target name is a conflict as well.
            var occupied = Path.Combine(root, "occupied-by-file");
            File.WriteAllText(occupied, "keep");
            errors.Clear();
            Equal(NewFolderResult.AlreadyExists, service.CreateNewFolder(root, "occupied-by-file", ShowError),
                "an existing file blocks folder creation");
            Equal(1, errors.Count, "the file conflict reports an error");
            Check(File.Exists(occupied) && new FileInfo(occupied).Length == 4, "the existing file is untouched");

            // Trailing-dot aliases are rejected by validation, never normalized into the existing name.
            errors.Clear();
            Equal(NewFolderResult.InvalidName, service.CreateNewFolder(root, "新建文件夹.", ShowError),
                "a trailing dot alias is rejected");
            Equal(1, errors.Count, "the trailing-dot alias reports an invalid name");
            Equal(2, Directory.GetDirectories(root).Length, "no alias directory was created");

            // Concurrent creation of the same name: exactly one wins, the other reports a conflict.
            var concurrentErrors = new List<string>();
            var results = new NewFolderResult[2];
            var tasks = Enumerable.Range(0, 2).Select(index => Task.Run(() =>
            {
                results[index] = service.CreateNewFolder(root, "并发文件夹", (message, _) =>
                {
                    lock (concurrentErrors) concurrentErrors.Add(message);
                });
            })).ToArray();
            Task.WaitAll(tasks);
            Equal(1, results.Count(result => result == NewFolderResult.Created), "exactly one concurrent create wins");
            Equal(1, results.Count(result => result == NewFolderResult.AlreadyExists), "the other concurrent create reports a conflict");
            Equal(1, concurrentErrors.Count, "one conflict error for the losing racer");
            Check(Directory.Exists(Path.Combine(root, "并发文件夹")), "the winning folder exists");

            errors.Clear();
            var file = Path.Combine(root, "not-a-dir");
            File.WriteAllText(file, "x");
            Equal(NewFolderResult.Failed, service.CreateNewFolder(file, "child", ShowError), "creating under a file fails");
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

    private static void MainWindowArchiveOpenFailuresAndLateSwitchKeepCommittedState()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var session = new AppSession(new InMemoryRegistryBackend());
        var root = CreateTestRoot("mainwindow-open-commit");
        try
        {
            var pathA = Path.Combine(root, "a.7z");
            var pathOpenFail = Path.Combine(root, "open-fail.7z");
            var pathEnumFail = Path.Combine(root, "enum-fail.7z");
            var pathRecover = Path.Combine(root, "recover.7z");
            var pathLateA = Path.Combine(root, "late-a.7z");
            var pathLateB = Path.Combine(root, "late-b.7z");
            var pathLateC = Path.Combine(root, "late-c.7z");
            var sessionA = new FakeArchiveSession { FormatName = "7z", Entries = [TestEntry(0, "a.txt", size: 1)] };
            var sessionEnumFail = new FakeArchiveSession
            {
                FormatName = "7z",
                GetEntriesException = new HelloZipException("enumeration failed", ErrorSemantics.HResultFileCorrupt),
            };
            var sessionRecover = new FakeArchiveSession { FormatName = "zip", Entries = [TestEntry(0, "recover.txt", size: 2)] };
            var sessionLateA = new FakeArchiveSession { FormatName = "7z", Entries = [TestEntry(0, "late-a.txt", size: 3)] };
            var sessionLateB = new FakeArchiveSession { FormatName = "7z", Entries = [TestEntry(0, "late-b.txt", size: 4)] };
            var sessionLateC = new FakeArchiveSession { FormatName = "zip", Entries = [TestEntry(0, "late-c.txt", size: 5)] };
            using var startedLateB = new ManualResetEventSlim(false);
            using var releaseLateB = new ManualResetEventSlim(false);
            using var engine = new FakeArchiveEngine
            {
                OpenWithCodePageHandler = (path, _, _) =>
                {
                    if (PathSafety.IsSamePath(path, pathA))
                        return sessionA;
                    if (PathSafety.IsSamePath(path, pathOpenFail))
                        throw new HelloZipException("open failed", ErrorSemantics.HResultFileCorrupt);
                    if (PathSafety.IsSamePath(path, pathEnumFail))
                        return sessionEnumFail;
                    if (PathSafety.IsSamePath(path, pathRecover))
                        return sessionRecover;
                    if (PathSafety.IsSamePath(path, pathLateA))
                        return sessionLateA;
                    if (PathSafety.IsSamePath(path, pathLateB))
                    {
                        startedLateB.Set();
                        releaseLateB.Wait(TimeSpan.FromSeconds(20));
                        return sessionLateB;
                    }
                    if (PathSafety.IsSamePath(path, pathLateC))
                        return sessionLateC;
                    throw new InvalidOperationException("Unexpected archive path: " + path);
                },
            };
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                var errors = new List<(string Message, string Title)>();
                window.ErrorNoticeSink = (message, title) => errors.Add((message, title));
                var prompts = new List<(string Title, string Message)>();
                window.PasswordPromptOverride = (title, message) => { prompts.Add((title, message)); return null; };
                var controller = ControllerOf(window);

                void AssertArchiveState(
                    FakeArchiveSession expectedSession,
                    string expectedPath,
                    uint expectedCodePage,
                    string[] expectedNames,
                    string expectedAddress,
                    string label)
                {
                    Equal(ArchiveViewMode.Archive, controller.Mode, label + ": controller mode");
                    Equal(Path.GetFullPath(expectedPath), controller.ArchivePath, label + ": controller path");
                    Equal(expectedCodePage, controller.ArchiveCodePage, label + ": controller code page");
                    Check(ReferenceEquals(expectedSession, controller.Archive), label + ": controller session");
                    Check(!expectedSession.Disposed, label + ": committed session remains live");
                    Check(ViewNamesOf(window).SequenceEqual(expectedNames), label + ": visible view");
                    Equal(expectedAddress, window.AddressTextBox.Text, label + ": address");
                    Check(!IsArchiveViewLoading(window), label + ": loading state ended");
                }

                var openA = window.OpenArchiveWithPromptAsync(pathA, codePage: 936);
                PumpUntilWithTimeout(openA, 15000, "initial archive open");
                Check(openA.GetAwaiter().GetResult(), "archive A opens");
                var addressA = Path.GetFullPath(pathA) + " :: /";
                AssertArchiveState(sessionA, pathA, 936u, ["a.txt"], addressA, "initial open A");

                // Open failure: no controller state is committed, and the loading state ends.
                var openCallsBefore = engine.OpenCalls;
                var openFail = window.OpenArchiveWithPromptAsync(pathOpenFail);
                PumpUntilWithTimeout(openFail, 15000, "open failure");
                Check(!openFail.GetAwaiter().GetResult(), "opening a failing archive returns false");
                Equal(openCallsBefore + 1, engine.OpenCalls, "a non-credential open failure is not retried");
                Equal(0, prompts.Count, "open failure does not prompt for a password");
                Equal(1, errors.Count, "open failure reports one error");
                Check(errors[0].Message.Contains("open failed", StringComparison.Ordinal), "open failure preserves the engine message");
                AssertArchiveState(sessionA, pathA, 936u, ["a.txt"], addressA, "after open failure");

                // Enumeration failure: the opened session is disposed and the previous archive/encoding/view stay committed.
                var enumFail = window.OpenArchiveWithPromptAsync(pathEnumFail);
                PumpUntilWithTimeout(enumFail, 15000, "enumeration failure");
                Check(!enumFail.GetAwaiter().GetResult(), "enumeration failure returns false");
                Check(sessionEnumFail.Disposed, "enumeration failure disposes the opened session");
                Equal(2, errors.Count, "enumeration failure reports one error");
                Check(errors[1].Message.Contains("enumeration failed", StringComparison.Ordinal), "enumeration failure preserves the engine message");
                AssertArchiveState(sessionA, pathA, 936u, ["a.txt"], addressA, "after enumeration failure");

                // The same window can open a healthy archive again after both failures.
                var recover = window.OpenArchiveWithPromptAsync(pathRecover, codePage: 0);
                PumpUntilWithTimeout(recover, 15000, "reopen after failures");
                Check(recover.GetAwaiter().GetResult(), "opening a healthy archive succeeds after failures");
                var addressRecover = Path.GetFullPath(pathRecover) + " :: /";
                AssertArchiveState(sessionRecover, pathRecover, 0u, ["recover.txt"], addressRecover, "after reopening");
                Check(sessionA.Disposed, "previous archive A is disposed after a successful new open");

                // A -> B (late) -> C: C commits first; late B must be discarded without overwriting view, address or encoding.
                var openLateA = window.OpenArchiveWithPromptAsync(pathLateA, codePage: 437);
                PumpUntilWithTimeout(openLateA, 15000, "late switch A");
                Check(openLateA.GetAwaiter().GetResult(), "late switch A opens");
                var addressLateA = Path.GetFullPath(pathLateA) + " :: /";
                AssertArchiveState(sessionLateA, pathLateA, 437u, ["late-a.txt"], addressLateA, "late switch A");
                Check(sessionRecover.Disposed, "recover session is disposed after late switch A");

                var openLateB = window.OpenArchiveWithPromptAsync(pathLateB, codePage: 1252);
                try
                {
                    Check(startedLateB.Wait(TimeSpan.FromSeconds(5)), "late B open started");
                    var openLateC = window.OpenArchiveWithPromptAsync(pathLateC, codePage: 932);
                    PumpUntilWithTimeout(openLateC, 15000, "late switch C");
                    Check(openLateC.GetAwaiter().GetResult(), "C succeeds while B is still in flight");
                    var addressLateC = Path.GetFullPath(pathLateC) + " :: /";
                    AssertArchiveState(sessionLateC, pathLateC, 932u, ["late-c.txt"], addressLateC, "C committed while B is late");
                    Check(sessionLateA.Disposed, "late switch A session is disposed after C commits");
                    var errorsBeforeLateB = errors.Count;

                    releaseLateB.Set();
                    PumpUntilWithTimeout(openLateB, 15000, "late B completion");
                    Check(!openLateB.GetAwaiter().GetResult(), "stale B reports failure after C committed");
                    Check(sessionLateB.Disposed, "stale B session is disposed");
                    Equal(errorsBeforeLateB, errors.Count, "stale B does not show an error");
                    AssertArchiveState(sessionLateC, pathLateC, 932u, ["late-c.txt"], addressLateC, "after stale B arrived late");
                }
                finally
                {
                    releaseLateB.Set();
                    if (!openLateB.IsCompleted)
                    {
                        try { PumpUntilWithTimeout(openLateB, 10000, "late B cleanup"); } catch { }
                    }
                }
            }
            finally
            {
                releaseLateB.Set();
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

    private static void PumpUntilWithTimeout(Task task, int timeoutMilliseconds, string label)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) =>
            {
                if (task.IsCompleted || Environment.TickCount64 >= deadline)
                {
                    timer.Stop();
                    frame.Continue = false;
                }
            };
            timer.Start();
            try
            {
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timer.Stop();
            }
        }
        if (!task.IsCompleted)
            throw new TimeoutException($"{label} did not complete within {timeoutMilliseconds} ms");
        task.GetAwaiter().GetResult();
    }

    private static bool IsArchiveViewLoading(MainWindow window)
        => typeof(MainWindow)
            .GetField("_statusTextBeforeLoading", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(window) is not null;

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
        public Action<string, ExtractOptions?>? ExtractHandler { get; set; }

        public Exception? GetEntriesException { get; set; }
        public IReadOnlyList<EntryInfo> GetEntries()
        {
            if (GetEntriesException is { } exception)
                throw exception;
            return Entries;
        }
        public void Extract(string destinationDirectory, ExtractOptions? options = null)
            => ExtractHandler?.Invoke(destinationDirectory, options);
        public void Test(ExtractOptions? options = null) { }
        public void Dispose() => Disposed = true;
    }

    private sealed class SimulatedReadOnlyRegistryBackend : IRegistryBackend
    {
        private readonly IRegistryBackend _inner;
        public SimulatedReadOnlyRegistryBackend(IRegistryBackend inner) => _inner = inner;
        public string? GetString(string subKey, string valueName) => _inner.GetString(subKey, valueName);
        public uint? GetDWord(string subKey, string valueName) => _inner.GetDWord(subKey, valueName);
        public RegistryWriteResult SetString(string subKey, string valueName, string value)
            => RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, "simulated read-only profile");
        public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
            => RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, "simulated read-only profile");
    }

    private sealed class ReadFailingRegistryBackend : IRegistryBackend
    {
        private readonly IRegistryBackend _inner;
        public ReadFailingRegistryBackend(IRegistryBackend inner) => _inner = inner;
        public string? GetString(string subKey, string valueName) => _inner.GetString(subKey, valueName);
        public uint? GetDWord(string subKey, string valueName) => _inner.GetDWord(subKey, valueName);
        public RegistryWriteResult SetString(string subKey, string valueName, string value)
            => _inner.SetString(subKey, valueName, value);
        public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
            => _inner.SetDWord(subKey, valueName, value);
        public RegistryStringResult ReadString(string subKey, string valueName)
            => new(null, RegistryOperationStatus.InvalidData, "simulated read failure");
    }

    private sealed class LongDetailReadFailingRegistryBackend : IRegistryBackend
    {
        private readonly IRegistryBackend _inner = new InMemoryRegistryBackend();
        private readonly string _detail;
        public LongDetailReadFailingRegistryBackend(string detail) => _detail = detail;
        public string? GetString(string subKey, string valueName) => _inner.GetString(subKey, valueName);
        public uint? GetDWord(string subKey, string valueName) => _inner.GetDWord(subKey, valueName);
        public RegistryWriteResult SetString(string subKey, string valueName, string value)
            => _inner.SetString(subKey, valueName, value);
        public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
            => _inner.SetDWord(subKey, valueName, value);
        public RegistryStringResult ReadString(string subKey, string valueName)
            => new(null, RegistryOperationStatus.InvalidData, _detail);
    }

    private sealed class FakeArchiveEngine : IArchiveEngine
    {
        public Func<string, string?, IArchiveSession> OpenHandler { get; set; } = (_, _) => new FakeArchiveSession();
        public Func<string, string?, uint, IArchiveSession>? OpenWithCodePageHandler { get; set; }
        public Action<string, IReadOnlyList<uint>, string?>? DeleteHandler { get; set; }
        public Action<string, uint, string, string?>? RenameHandler { get; set; }
        public Action<IEnumerable<string>, string, CreateArchiveOptions?>? CreateHandler { get; set; }
        public int OpenCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public int RenameCalls { get; private set; }
        public int CreateCalls { get; private set; }
        public List<string?> PasswordsSeen { get; } = [];
        public List<uint> CodePagesSeen { get; } = [];
        public List<string?> FormatsSeen { get; } = [];
        public List<string?> DeletePasswords { get; } = [];
        public List<string?> RenamePasswords { get; } = [];
        public List<string?> CreatePasswords { get; } = [];
        public string BackendPath => "fake-7z.dll";
        public string OfficialBackendPath => "fake-7z-official.dll";

        public IReadOnlyList<FormatInfo> GetFormats() => [];
        public IReadOnlyList<HelloZip.Core.MethodInfo> GetMethods() => [];

        public IArchiveSession OpenArchive(
            string archivePath, Func<string?>? passwordProvider = null, uint codePage = 0,
            string? formatName = null)
        {
            OpenCalls++;
            var password = passwordProvider?.Invoke();
            PasswordsSeen.Add(password);
            CodePagesSeen.Add(codePage);
            FormatsSeen.Add(formatName);
            return OpenWithCodePageHandler is { } handler
                ? handler(archivePath, password, codePage)
                : OpenHandler(archivePath, password);
        }

        public void CreateArchive(IEnumerable<string> inputPaths, string outputArchivePath, string formatName, CreateArchiveOptions? options = null)
        {
            CreateCalls++;
            CreatePasswords.Add(options?.Password);
            CreateHandler?.Invoke(inputPaths, outputArchivePath, options);
        }
        public void DeleteArchiveItems(string archivePath, IReadOnlyList<uint> indices, ArchiveControl? control = null, Action<ArchiveProgress>? progress = null, string? password = null, int encryptHeaders = -1)
        {
            DeleteCalls++;
            DeletePasswords.Add(password);
            DeleteHandler?.Invoke(archivePath, indices, password);
        }
        public void RenameArchiveItem(string archivePath, uint index, string newRelativePath, ArchiveControl? control = null, Action<ArchiveProgress>? progress = null, string? password = null, int encryptHeaders = -1)
        {
            RenameCalls++;
            RenamePasswords.Add(password);
            RenameHandler?.Invoke(archivePath, index, newRelativePath, password);
        }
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
        var source = CreateTestRoot("flow-src");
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
            DeleteTestRoot(source);
        }
    }

    private static bool RunExtract(MainWindow window, string archivePath, string destination, ExtractOverwriteMode mode)
    {
        var task = window.ExecuteExtractAsync(new ExtractRequest(archivePath, null, destination, false, mode, null, OpenFolderAfter: false));
        PumpUntil(task);
        return task.GetAwaiter().GetResult();
    }

    private static void ExtractionPolicyLimitConfirmAndAllowLarge()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var previousHeadless = ProgressWindow.RunWorkHeadlessForTests;
        var previousError = MessageDialog.ErrorSink;
        var previousConfirm = MessageDialog.ConfirmSink;
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        var confirmations = 0;
        var lastConfirmTitle = string.Empty;
        MessageDialog.ConfirmSink = (_, title) =>
        {
            confirmations++;
            lastConfirmTitle = title;
            return confirmations == 1;
        };
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressExtractCompletePrompt = true;
        var root = CreateTestRoot("a3-extract-policy-gui");
        var source = Path.Combine(root, "source.zip");
        File.WriteAllText(source, "placeholder", new UTF8Encoding(false));
        var calls = new List<bool>();
        using var engine = new FakeArchiveEngine
        {
            OpenHandler = (_, _) =>
            {
                var created = new FakeArchiveSession
                {
                    FormatName = "zip",
                    Entries = [TestEntry(0, "inside.txt", size: 7)],
                };
                created.ExtractHandler = (_, options) =>
                {
                    calls.Add(options?.AllowLarge == true);
                    if (options?.AllowLarge != true)
                        throw new HelloZipException("synthetic extraction policy limit",
                            ErrorSemantics.HResultExtractPolicyLimit);
                };
                return created;
            },
        };
        var window = new MainWindow(session, AppOptions.Parse([]), engine)
        {
            TestUiMode = true,
            CompletionDialogOverride = _ => false,
        };
        try
        {
            var destination = Path.Combine(root, "confirmed");
            Directory.CreateDirectory(destination);
            var first = window.ExecuteExtractAsync(new ExtractRequest(
                source, null, destination, false, ExtractOverwriteMode.Overwrite, null, false));
            PumpUntil(first);
            Check(first.GetAwaiter().GetResult(), "confirming the safety limit retries and succeeds");
            Equal(2, calls.Count, "one failed extraction followed by one confirmed retry");
            Check(!calls[0] && calls[1], "first attempt uses default policy, retry sets AllowLarge=true");
            Equal(1, confirmations, "the policy failure asks for confirmation exactly once");
            Equal(LocalizationService.T("Cmd.ExtractLargeLimitTitle", "解压安全限制"), lastConfirmTitle,
                "policy confirmation uses the safety-limit title");

            calls.Clear();
            confirmations = 0;
            MessageDialog.ConfirmSink = (_, title) =>
            {
                confirmations++;
                lastConfirmTitle = title;
                return false;
            };
            var destination2 = Path.Combine(root, "rejected");
            Directory.CreateDirectory(destination2);
            var second = window.ExecuteExtractAsync(new ExtractRequest(
                source, null, destination2, false, ExtractOverwriteMode.Overwrite, null, false));
            PumpUntil(second);
            Check(!second.GetAwaiter().GetResult(), "declining confirmation keeps the extraction failed");
            Equal(1, calls.Count, "declining confirmation must not retry");
            Check(!calls[0], "declined attempt never enables AllowLarge");
            Equal(1, confirmations, "declining confirmation still asks exactly once");
            Check(errors.Count > 0 && errors[^1].Message.Contains("synthetic extraction policy limit", StringComparison.Ordinal),
                "declined policy failure is reported to the user");
        }
        finally
        {
            try { window.Close(); } catch { }
            ProgressWindow.RunWorkHeadlessForTests = previousHeadless;
            MessageDialog.ErrorSink = previousError;
            MessageDialog.ConfirmSink = previousConfirm;
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void OptInQuickCompressAndPlainExtractFlows()
    {
        var root = CreateTestRoot("optin-quick-and-plain");
        // 1. ResolveUniqueQuickArchivePath edge matrix
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        var dottedDir = Path.Combine(root, "v1.2.3");
        Directory.CreateDirectory(dottedDir);
        var projDir = Path.Combine(root, "myproj");
        Directory.CreateDirectory(projDir);
        var fileA = Path.Combine(projDir, "a.txt");
        var fileB = Path.Combine(projDir, "b.txt");
        File.WriteAllText(fileA, "a");
        File.WriteAllText(fileB, "b");
        var reportFile = Path.Combine(outDir, "report.txt");
        File.WriteAllText(reportFile, "r");
        var conFile = Path.Combine(outDir, "CON.txt");
        var dotFile = Path.Combine(outDir, ".gitignore");
        var trailingFile = Path.Combine(outDir, ".. .txt");
        var tarGzFile = Path.Combine(outDir, "pkg.tar.gz");
        var nulFile = Path.Combine(outDir, "nul.log");
        var lptFile = Path.Combine(outDir, "LPT1.txt");

        Equal(Path.Combine(outDir, "report.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [reportFile], "zip"), "single file zip stem");
        Equal(Path.Combine(outDir, "report.7z"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [reportFile], "7z"), "single file 7z extension");
        Equal(Path.Combine(outDir, "v1.2.3.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [dottedDir], "zip"), "dotted directory preserves full name");
        Equal(Path.Combine(outDir, "myproj.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [fileA, fileB], "zip"), "multiple files use parent folder name");
        Equal(Path.Combine(outDir, "Archive.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [@"C:\a.txt", @"C:\b.txt"], "zip"), "multiple files at drive root fall back to Archive");
        Equal(Path.Combine(outDir, "Archive.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [conFile], "zip"), "DOS reserved name CON falls back to Archive");
        Equal(Path.Combine(outDir, "Archive.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [nulFile], "zip"), "DOS reserved name nul falls back to Archive");
        Equal(Path.Combine(outDir, "Archive.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [lptFile], "zip"), "DOS reserved name LPT1 falls back to Archive");
        Equal(Path.Combine(outDir, "Archive.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [trailingFile], "zip"), "dot/space-only stem falls back to Archive");
        Equal(Path.Combine(outDir, "Archive.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [dotFile], "zip"), "dotfile with empty stem falls back to Archive");
        Equal(Path.Combine(outDir, "pkg.tar.zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [tarGzFile], "zip"), "multi-ext file strips last extension");
        File.WriteAllText(Path.Combine(outDir, "report.zip"), "taken");
        Equal(Path.Combine(outDir, "report (2).zip"), MainWindow.ResolveUniqueQuickArchivePath(outDir, [reportFile], "zip"), "collision appends (2)");
        File.Delete(Path.Combine(outDir, "report.zip"));

        // 2. End-to-end MainWindow.ExecutePlainExtractAsync & ExecuteQuickCompressAsync
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var previousHeadless = ProgressWindow.RunWorkHeadlessForTests;
        var previousError = MessageDialog.ErrorSink;
        var previousConfirm = MessageDialog.ConfirmSink;
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.ConfirmSink = (_, _) => false;

        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressExtractCompletePrompt = true;
        session.Settings.SuppressCompressCompletePrompt = true;
        session.Settings.DefaultCompressFolderMode = 0; // SourceFolder
        session.Settings.DefaultCompressLevel = 6;      // Maximum tier

        var singleArchive = Path.Combine(outDir, "single.zip");
        File.WriteAllText(singleArchive, "placeholder");
        var dotDotDotArchive = Path.Combine(outDir, "...zip");
        File.WriteAllText(dotDotDotArchive, "placeholder");

        var extractCalls = new List<(string Destination, bool Strip, OverwriteAction? Overwrite)>();
        var createCalls = new List<(List<string> Inputs, string Output, string Format, string? Options)>();
        using var engine = new FakeArchiveEngine
        {
            OpenHandler = (path, _) =>
            {
                var fake = new FakeArchiveSession
                {
                    FormatName = "zip",
                    Entries = [TestEntry(0, "top/inside.txt", size: 5)],
                };
                fake.ExtractHandler = (dest, opts) =>
                {
                    var action = opts?.Callbacks?.Overwrite?.Invoke(new OverwriteContext(Path.Combine(dest, "top", "inside.txt"), 1, 0, 5, 0)).Action;
                    extractCalls.Add((dest, opts?.StripSingleTopFolder == true, action));
                };
                return fake;
            },
            CreateHandler = (inputs, output, opts) =>
            {
                var fmt = Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
                createCalls.Add((inputs.ToList(), output, fmt, opts?.Options));
                File.WriteAllText(output, "fake-archive");
            },
        };
        var window = new MainWindow(session, AppOptions.Parse([]), engine)
        {
            TestUiMode = true,
            CompletionDialogOverride = _ => false,
        };
        try
        {
            // Plain extract here (toSubFolder: false): keeps strip=false and targets parent dir
            var hereTask = window.ExecutePlainExtractAsync([singleArchive], toSubFolder: false);
            PumpUntil(hereTask);
            hereTask.GetAwaiter().GetResult();
            Equal(1, extractCalls.Count, "plain extract here invoked engine once");
            Equal(Path.GetFullPath(outDir), Path.GetFullPath(extractCalls[0].Destination), "plain extract here extracts directly into archive parent");
            Check(!extractCalls[0].Strip, "plain extract here must never strip single top folder");
            Check(extractCalls[0].Overwrite == OverwriteAction.Rename, "plain extract uses Rename overwrite mode");

            // Plain extract to folder (toSubFolder: true): keeps strip=false and targets <parent>\single
            extractCalls.Clear();
            var folderTask = window.ExecutePlainExtractAsync([singleArchive], toSubFolder: true);
            PumpUntil(folderTask);
            folderTask.GetAwaiter().GetResult();
            Equal(1, extractCalls.Count, "plain extract to folder invoked engine once");
            Equal(Path.GetFullPath(Path.Combine(outDir, "single")), Path.GetFullPath(extractCalls[0].Destination), "plain extract to folder targets stem subfolder");
            Check(!extractCalls[0].Strip, "plain extract to folder must never strip single top folder");

            // Hostile "...zip" archive name must never escape output root
            extractCalls.Clear();
            var hostileTask = window.ExecutePlainExtractAsync([dotDotDotArchive], toSubFolder: true);
            PumpUntil(hostileTask);
            hostileTask.GetAwaiter().GetResult();
            Equal(1, extractCalls.Count, "hostile ...zip extracts safely into fallback folder");
            Equal(Path.GetFullPath(Path.Combine(outDir, "Extracted")), Path.GetFullPath(extractCalls[0].Destination), "...zip resolves to contained Extracted subfolder");
            Check(!extractCalls[0].Strip, "hostile ...zip plain extract keeps strip=false");

            // Quick compress zip (DefaultCompressLevel=6 -> Maximum), collision, reserved name, source preservation
            var expectedZipLevel = CreateArchiveWindow.ResolvePreferredLevel("zip", ArchiveOptionBuilder.GetDefaultMethod("zip"), 6);
            var zipTask1 = window.ExecuteQuickCompressAsync([reportFile], "zip");
            PumpUntil(zipTask1);
            zipTask1.GetAwaiter().GetResult();
            var zipTask2 = window.ExecuteQuickCompressAsync([reportFile], "zip");
            PumpUntil(zipTask2);
            zipTask2.GetAwaiter().GetResult();
            File.WriteAllText(conFile, "reserved");
            var conTask = window.ExecuteQuickCompressAsync([conFile], "zip");
            PumpUntil(conTask);
            conTask.GetAwaiter().GetResult();

            Equal(3, createCalls.Count, "three quick zip calls recorded");
            Equal(Path.Combine(outDir, "report.zip"), createCalls[0].Output, "first quick zip output");
            Equal(Path.Combine(outDir, "report (2).zip"), createCalls[1].Output, "second quick zip avoids overwrite");
            Equal(Path.Combine(outDir, "Archive.zip"), createCalls[2].Output, "CON.txt quick zip falls back to Archive.zip");
            Check(createCalls[0].Options?.Contains($"level={expectedZipLevel}", StringComparison.Ordinal) == true,
                $"quick zip honors DefaultCompressLevel=6 (expected level={expectedZipLevel}, got '{createCalls[0].Options}')");
            Check(createCalls[0].Options?.Contains("solid=", StringComparison.Ordinal) != true,
                "quick zip must not emit solid= option");
            Check(File.Exists(reportFile) && File.Exists(conFile), "quick compress never deletes source files");

            // Quick compress 7z: honors DefaultCompressLevel=6 and enables solid=1
            createCalls.Clear();
            var expected7zLevel = CreateArchiveWindow.ResolvePreferredLevel("7z", ArchiveOptionBuilder.GetDefaultMethod("7z"), 6);
            var sevenZipTask = window.ExecuteQuickCompressAsync([reportFile], "7z");
            PumpUntil(sevenZipTask);
            sevenZipTask.GetAwaiter().GetResult();
            Equal(1, createCalls.Count, "quick 7z call recorded");
            Equal(Path.Combine(outDir, "report.7z"), createCalls[0].Output, "quick 7z output path");
            Check(createCalls[0].Options?.Contains($"level={expected7zLevel}", StringComparison.Ordinal) == true,
                $"quick 7z honors DefaultCompressLevel=6 (expected level={expected7zLevel}, got '{createCalls[0].Options}')");
            Check(createCalls[0].Options?.Contains("solid=1", StringComparison.Ordinal) == true,
                $"quick 7z must enable solid=1 matching CreateArchiveWindow default (got '{createCalls[0].Options}')");
            Check(File.Exists(reportFile), "quick 7z preserves source file");
            Equal(0, errors.Count, "no unexpected error dialogs during opt-in flows: " + string.Join("; ", errors.Select(e => e.Message)));

            // 3. SettingsExchange round-trip preserves all 10 ExplorerMenuCommands bits (0x3FFu)
            var exportBaseline = new HelloZipSettings { ExplorerMenuMask = (uint)ExplorerMenuCommands.All };
            var json = SettingsExchange.ExportToJson(exportBaseline);
            var imported = SettingsExchange.ImportFromJson(json, new HelloZipSettings());
            Check(imported.Succeeded && imported.Settings is not null, "SettingsExchange import succeeds for mask 0x3FFu");
            Equal(0x3FFu, imported.Settings!.ExplorerMenuMask, "SettingsExchange preserves all 10 ExplorerMenuCommands bits");

            // 4. SettingsWindow default load, opt-in toggle snapshot, and factory reset
            using var settingsSession = new AppSession(new InMemoryRegistryBackend());
            var settingsWin = new SettingsWindow(null!, settingsSession);
            try
            {
                Check(settingsWin.ExpOpenCheck.IsChecked == true &&
                      settingsWin.ExpTestCheck.IsChecked == true &&
                      settingsWin.ExpSmartExtractCheck.IsChecked == true &&
                      settingsWin.ExpSmartExtractFolderCheck.IsChecked == true &&
                      settingsWin.ExpCompressCheck.IsChecked == true &&
                      settingsWin.ExpHashCheck.IsChecked == true,
                    "SettingsWindow loads all 6 legacy explorer verbs checked by default");
                Check(settingsWin.ExpExtractHereCheck.IsChecked == false &&
                      settingsWin.ExpExtractToFolderCheck.IsChecked == false &&
                      settingsWin.ExpQuickCompressZipCheck.IsChecked == false &&
                      settingsWin.ExpQuickCompress7zCheck.IsChecked == false,
                    "SettingsWindow loads all 4 opt-in explorer verbs unchecked by default");

                settingsWin.ExpExtractHereCheck.IsChecked = true;
                settingsWin.ExpExtractToFolderCheck.IsChecked = true;
                settingsWin.ExpQuickCompressZipCheck.IsChecked = true;
                settingsWin.ExpQuickCompress7zCheck.IsChecked = true;
                var buildSnapshot = typeof(SettingsWindow).GetMethod("BuildSettingsSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var snapshot = (HelloZipSettings)buildSnapshot.Invoke(settingsWin, null)!;
                Equal(0x3FFu, snapshot.ExplorerMenuMask, "BuildSettingsSnapshot includes all 4 toggled opt-in bits (0x3FFu)");

                settingsSession.Settings.ExplorerMenuMask = 0x3FFu;
                MessageDialog.ConfirmSink = (_, _) => true;
                var resetAll = typeof(SettingsWindow).GetMethod("ResetAllSettings_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
                resetAll.Invoke(settingsWin, [settingsWin, new RoutedEventArgs()]);
                Equal(0x3Fu, settingsSession.Settings.ExplorerMenuMask, "ResetAllSettings_Click restores ExplorerMenuMask to 0x3Fu");
                Check(settingsWin.ExpExtractHereCheck.IsChecked == false &&
                      settingsWin.ExpExtractToFolderCheck.IsChecked == false &&
                      settingsWin.ExpQuickCompressZipCheck.IsChecked == false &&
                      settingsWin.ExpQuickCompress7zCheck.IsChecked == false,
                    "ResetAllSettings_Click unchecks all 4 opt-in explorer checkboxes");
            }
            finally
            {
                try { settingsWin.Close(); } catch { }
            }
        }
        finally
        {
            try { window.Close(); } catch { }
            ProgressWindow.RunWorkHeadlessForTests = previousHeadless;
            MessageDialog.ErrorSink = previousError;
            MessageDialog.ConfirmSink = previousConfirm;
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void MainWindowExecuteSafeCreateExtractErrorCancelRetry()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        var infos = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (message, title) => infos.Add((message, title));
        MessageDialog.ConfirmSink = (_, _) => false;
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressCompressCompletePrompt = false;
        session.Settings.SuppressExtractCompletePrompt = false;
        var root = CreateTestRoot("execute-safe-create-extract");
        var sourceFile = Path.Combine(root, "input.txt");
        File.WriteAllText(sourceFile, "source payload", new UTF8Encoding(false));
        var outputArchive = Path.Combine(root, "created.zip");
        var extractSource = Path.Combine(root, "source.zip");
        File.WriteAllText(extractSource, "placeholder archive", new UTF8Encoding(false));

        var allSessions = new List<FakeArchiveSession>();
        Action<string, ExtractOptions?>? currentExtractHandler = null;
        using var engine = new FakeArchiveEngine
        {
            OpenHandler = (_, _) =>
            {
                var created = new FakeArchiveSession
                {
                    FormatName = "zip",
                    Entries = [TestEntry(0, "inside.txt", size: 7)],
                };
                created.ExtractHandler = (destination, options) => currentExtractHandler?.Invoke(destination, options);
                allSessions.Add(created);
                return created;
            },
        };
        var window = new MainWindow(session, AppOptions.Parse([]), engine)
        {
            TestUiMode = true,
        };
        try
        {
            var busyNotices = 0;
            var reentryRan = 0;
            var completions = 0;
            window.BusyNoticeSink = () => busyNotices++;
            window.CompletionDialogOverride = _ =>
            {
                completions++;
                return false;
            };

            void AttemptReentry(string label)
            {
                Check(!window.RootLayout.IsEnabled, label + ": root layout is disabled while the flow owns the gate");
                var noticesBefore = busyNotices;
                window.ExecuteSafeAsync(() => { reentryRan++; return Task.CompletedTask; }, "Reentry")
                    .GetAwaiter().GetResult();
                Equal(noticesBefore + 1, busyNotices, label + ": reentrant entry reports busy once");
                Equal(0, reentryRan, label + ": reentrant action must not run");
            }

            void AssertRestored(string label)
            {
                Check(window.RootLayout.IsEnabled, label + ": root layout is enabled after completion");
                Equal(0, reentryRan, label + ": no reentrant action ran");
            }

            // Open a live archive first so extraction runs in archive mode (no filesystem refresh side effect).
            var open = window.OpenArchiveWithPromptAsync(extractSource);
            PumpUntilWithTimeout(open, 15000, "open extraction source");
            Check(open.GetAwaiter().GetResult(), "the source archive opens");
            var liveSession = allSessions[0];
            Check(!liveSession.Disposed, "live archive session remains active before operations");
            var createRequest = new CreateArchiveRequest(
                [sourceFile], outputArchive, "zip", ZipOptions(), null, false, false);

            // ---- Create flow: ordinary error through ExecuteSafeAsync.
            engine.CreateHandler = (_, _, _) =>
            {
                AttemptReentry("create error");
                throw new HelloZipException("simulated create failure", unchecked((int)0x80070005));
            };
            var createErrorTask = window.ExecuteSafeAsync(() => window.ExecuteCreateAsync(createRequest), "Create");
            PumpUntilWithTimeout(createErrorTask, 15000, "create error");
            AssertRestored("create error");
            Equal(1, errors.Count, "create error reports exactly one error dialog");
            Equal(LocalizationService.T("Cmd.CompressFailedTitle", "压缩失败"), errors[0].Title, "create error title");
            Check(errors[0].Message.Contains("simulated create failure", StringComparison.Ordinal), "create error message");
            Equal(0, completions, "create error shows no success dialog");
            Equal(0, infos.Count, "create error shows no extra information dialog");
            Check(!File.Exists(outputArchive), "create error leaves no output archive");

            // ---- Create flow: user cancellation through ExecuteSafeAsync.
            engine.CreateHandler = (_, _, options) =>
            {
                AttemptReentry("create cancel");
                options?.Control?.Cancel();
                throw new HelloZipException("cancelled", ErrorSemantics.HResultCancelled);
            };
            var createCancelTask = window.ExecuteSafeAsync(() => window.ExecuteCreateAsync(createRequest), "Create");
            PumpUntilWithTimeout(createCancelTask, 15000, "create cancel");
            AssertRestored("create cancel");
            Equal(1, errors.Count, "create cancel reports no error dialog");
            Equal(0, completions, "create cancel reports no success dialog");
            Equal(0, infos.Count, "create cancel reports no information dialog");
            Check(!File.Exists(outputArchive), "create cancel leaves no output archive");

            // ---- Create retry succeeds through ExecuteSafeAsync.
            engine.CreateHandler = (_, output, _) =>
            {
                AttemptReentry("create retry");
                File.WriteAllText(output, "fake archive", new UTF8Encoding(false));
            };
            var createSuccessTask = window.ExecuteSafeAsync(() => window.ExecuteCreateAsync(createRequest), "Create");
            PumpUntilWithTimeout(createSuccessTask, 15000, "create retry");
            AssertRestored("create retry");
            Equal(1, errors.Count, "create retry adds no error dialog");
            Equal(1, completions, "create retry reports success once");
            Check(File.Exists(outputArchive), "create retry produces the archive");
            Equal(3, engine.CreateCalls, "create flow invoked the engine three times");
            Check(!liveSession.Disposed, "live archive session remains active after create flow");

            // ---- Extract flow: ordinary error through ExecuteSafeAsync, temporary session disposed.
            var sessionsBeforeExtract = allSessions.Count;
            currentExtractHandler = (_, _) =>
            {
                AttemptReentry("extract error");
                throw new HelloZipException("simulated extract failure", unchecked((int)0x80070005));
            };
            bool? extractResult = null;
            var extractErrorTask = window.ExecuteSafeAsync(async () =>
            {
                extractResult = await window.ExecuteExtractAsync(new ExtractRequest(
                    extractSource, null, Path.Combine(root, "out-error"), false,
                    ExtractOverwriteMode.Overwrite, null, OpenFolderAfter: false));
            }, "Extract");
            PumpUntilWithTimeout(extractErrorTask, 15000, "extract error");
            AssertRestored("extract error");
            Equal(false, extractResult, "extract error returns false");
            Equal(2, errors.Count, "extract error reports exactly one error dialog");
            Equal(LocalizationService.T("Cmd.ExtractFailedTitle", "解压失败"), errors[1].Title, "extract error title");
            Check(errors[1].Message.Contains("simulated extract failure", StringComparison.Ordinal), "extract error message");
            Equal(1, completions, "extract error shows no success dialog");
            Equal(0, infos.Count, "extract error shows no information dialog");
            Equal(sessionsBeforeExtract + 1, allSessions.Count, "extract error opened one temporary session");
            var extractErrorSession = allSessions[^1];
            Check(!ReferenceEquals(extractErrorSession, liveSession), "extract error used a distinct temporary session");
            Check(extractErrorSession.Disposed, "extract error releases the temporary session");
            Check(!liveSession.Disposed, "extract error keeps the live archive session");

            // ---- Extract flow: user cancellation through ExecuteSafeAsync, temporary session disposed.
            var sessionsBeforeCancel = allSessions.Count;
            currentExtractHandler = (_, options) =>
            {
                AttemptReentry("extract cancel");
                options?.Control?.Cancel();
                throw new HelloZipException("cancelled", ErrorSemantics.HResultCancelled);
            };
            extractResult = null;
            var extractCancelTask = window.ExecuteSafeAsync(async () =>
            {
                extractResult = await window.ExecuteExtractAsync(new ExtractRequest(
                    extractSource, null, Path.Combine(root, "out-cancel"), false,
                    ExtractOverwriteMode.Overwrite, null, OpenFolderAfter: false));
            }, "Extract");
            PumpUntilWithTimeout(extractCancelTask, 15000, "extract cancel");
            AssertRestored("extract cancel");
            Equal(false, extractResult, "extract cancel returns false");
            Equal(2, errors.Count, "extract cancel reports no error dialog");
            Equal(1, completions, "extract cancel reports no success dialog");
            Equal(0, infos.Count, "extract cancel reports no information dialog");
            Equal(sessionsBeforeCancel + 1, allSessions.Count, "extract cancel opened one temporary session");
            var extractCancelSession = allSessions[^1];
            Check(extractCancelSession.Disposed, "extract cancel releases the temporary session");
            Check(!liveSession.Disposed, "extract cancel keeps the live archive session");

            // ---- Extract retry succeeds through ExecuteSafeAsync.
            var sessionsBeforeSuccess = allSessions.Count;
            currentExtractHandler = (destination, _) =>
            {
                AttemptReentry("extract retry");
                Directory.CreateDirectory(destination);
                File.WriteAllText(Path.Combine(destination, "inside.txt"), "extracted payload", new UTF8Encoding(false));
            };
            extractResult = null;
            var successDestination = Path.Combine(root, "out-success");
            var extractSuccessTask = window.ExecuteSafeAsync(async () =>
            {
                extractResult = await window.ExecuteExtractAsync(new ExtractRequest(
                    extractSource, null, successDestination, false,
                    ExtractOverwriteMode.Overwrite, null, OpenFolderAfter: false));
            }, "Extract");
            PumpUntilWithTimeout(extractSuccessTask, 15000, "extract retry");
            AssertRestored("extract retry");
            Equal(true, extractResult, "extract retry returns true");
            Equal(2, errors.Count, "extract retry adds no error dialog");
            Equal(2, completions, "extract retry reports success once");
            Equal(0, infos.Count, "extract retry adds no information dialog");
            Equal("extracted payload", File.ReadAllText(Path.Combine(successDestination, "inside.txt")),
                "extract retry writes the expected output");
            Equal(sessionsBeforeSuccess + 1, allSessions.Count, "extract retry opened one temporary session");
            var extractSuccessSession = allSessions[^1];
            Check(extractSuccessSession.Disposed, "extract retry releases the temporary session");
            Check(!liveSession.Disposed, "extract retry keeps the live archive session");
            Equal(6, busyNotices, "every operation rejected one reentrant entry with a busy notice");
            Check(window.RootLayout.IsEnabled, "main window remains usable after all retries");
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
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

    private static void RewriteOpenArchiveEncodingRecovery()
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
        session.Settings.SuppressCompressCompletePrompt = true;
        var root = CreateTestRoot("rewrite-encoding");
        var engine = new FakeArchiveEngine
        {
            OpenHandler = (path, _) => new FakeArchiveSession
            {
                FormatName = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "7z",
                Entries = [new EntryInfo(0, "folder/中文.txt", false, false, 32, 1, true, 4, 4, 133000000000000000)],
            },
        };
        var window = new MainWindow(session, AppOptions.Parse([]), engine)
        {
            TestUiMode = true,
            CompletionDialogOverride = _ => false,
        };
        try
        {
            var controller = ControllerOf(window);
            void OpenCustom(string archivePath)
            {
                File.WriteAllText(archivePath, "placeholder", new UTF8Encoding(false));
                var open = window.OpenArchiveWithPromptAsync(archivePath, null, promptOnFailure: false,
                    preservePrefix: false, suppressHistoryRecord: true, codePage: 936);
                PumpUntil(open);
                Check(open.GetAwaiter().GetResult(), "custom-encoding archive opens: " + archivePath);
                Equal(936u, engine.CodePagesSeen.Last(), "first open forwards codePage=936");
                Equal(936u, controller.ArchiveCodePage, "first open stores codePage=936");
            }
            void RunCreate(CreateArchiveRequest request)
            {
                var task = window.ExecuteCreateAsync(request);
                PumpUntil(task);
                task.GetAwaiter().GetResult();
            }

            // Pure policy matrix: only a successful non-append rewrite clears the old code page.
            Equal(0u, ArchiveSessionController.SelectCodePageForReopenAfterRewrite(true, false, 936u),
                "successful overwrite reopen uses automatic encoding");
            Equal(936u, ArchiveSessionController.SelectCodePageForReopenAfterRewrite(false, false, 936u),
                "failed or cancelled overwrite keeps the previous code page");
            Equal(936u, ArchiveSessionController.SelectCodePageForReopenAfterRewrite(true, true, 936u),
                "append keeps the previous code page");
            Equal(0u, ArchiveSessionController.SelectCodePageForReopenAfterRewrite(false, false, 0u),
                "failed rewrite on an automatic session keeps codePage=0");

            var singleArchive = Path.Combine(root, "single.zip");
            var singleSource = Path.Combine(root, "single-src.txt");
            File.WriteAllText(singleSource, "single payload", new UTF8Encoding(false));
            OpenCustom(singleArchive);

            // Normal view refresh and the F5-style reopen keep the custom code page.
            var refreshTask = window.RefreshArchiveViewAsync();
            PumpUntil(refreshTask);
            Check(refreshTask.GetAwaiter().GetResult(), "normal view refresh succeeds");
            Equal(936u, controller.ArchiveCodePage, "view refresh keeps the session codePage=936");
            var f5Reopen = window.OpenArchiveWithPromptAsync(controller.ArchivePath, controller.ArchivePassword,
                preservePrefix: true, suppressHistoryRecord: true, codePage: controller.ArchiveCodePage);
            PumpUntil(f5Reopen);
            Check(f5Reopen.GetAwaiter().GetResult(), "F5-style reopen succeeds");
            Equal(936u, engine.CodePagesSeen.Last(), "F5-style reopen forwards the session code page");
            Equal(936u, controller.ArchiveCodePage, "F5-style reopen keeps codePage=936");

            // Successful overwrite of the open archive clears the stale encoding lock.
            engine.CreateHandler = (_, _, _) => { };
            RunCreate(new CreateArchiveRequest([singleSource], singleArchive, "zip", ZipOptions(), null, false, false));
            Equal(0u, engine.CodePagesSeen.Last(), "successful overwrite reopens with automatic codePage=0");
            Equal(0u, controller.ArchiveCodePage, "successful overwrite clears the session encoding lock");
            Equal(ArchiveViewMode.Archive, controller.Mode, "successful overwrite stays in archive mode");
            Check(controller.Archive is not null, "successful overwrite reopens the archive");

            // Failed overwrite restores the old archive and its code page; the attempted password is not cached.
            OpenCustom(singleArchive);
            var errorCountBeforeFailure = errors.Count;
            engine.CreateHandler = (_, _, _) =>
                throw new HelloZipException("simulated compression failure", unchecked((int)0x80070005));
            RunCreate(new CreateArchiveRequest([singleSource], singleArchive, "zip", ZipOptions(), "attempted-secret", false, false));
            Equal(errorCountBeforeFailure + 1, errors.Count, "failed overwrite reports one error dialog");
            Equal(936u, engine.CodePagesSeen.Last(), "failed overwrite reopen keeps codePage=936");
            Equal(936u, controller.ArchiveCodePage, "failed overwrite restores the custom-encoding session");
            Check(engine.PasswordsSeen.Last() is null, "failed overwrite reopen does not reuse the attempted password");
            Equal(string.Empty, controller.ArchivePassword, "failed overwrite does not cache the untrusted password");
            Check(controller.Archive is not null, "failed overwrite restores the archive session");

            // Cancelled overwrite restores the old archive and its code page.
            OpenCustom(singleArchive);
            var errorCountBeforeCancel = errors.Count;
            engine.CreateHandler = (_, _, _) =>
                throw new HelloZipException("cancelled", ErrorSemantics.HResultCancelled);
            RunCreate(new CreateArchiveRequest([singleSource], singleArchive, "zip", ZipOptions(), null, false, false));
            Equal(errorCountBeforeCancel, errors.Count, "cancelled overwrite shows no error dialog");
            Equal(936u, engine.CodePagesSeen.Last(), "cancelled overwrite reopen keeps codePage=936");
            Equal(936u, controller.ArchiveCodePage, "cancelled overwrite restores the custom-encoding session");

            // Creating a new archive at another path leaves the open custom-encoding session untouched.
            OpenCustom(singleArchive);
            var otherSource = Path.Combine(root, "other-src.txt");
            File.WriteAllText(otherSource, "other payload", new UTF8Encoding(false));
            var otherArchive = Path.Combine(root, "other.zip");
            var openCallsBeforeOther = engine.OpenCalls;
            engine.CreateHandler = (_, output, _) => File.WriteAllText(output, "placeholder", new UTF8Encoding(false));
            RunCreate(new CreateArchiveRequest([otherSource], otherArchive, "zip", ZipOptions(), null, false, false));
            Equal(openCallsBeforeOther, engine.OpenCalls, "creating to another path does not reopen the current archive");
            Equal(936u, controller.ArchiveCodePage, "creating to another path keeps the current session code page");
            Check(PathSafety.IsSamePath(singleArchive, controller.ArchivePath), "creating to another path keeps the open archive path");

            // Individual compression: successful overwrite of the open archive clears the encoding lock.
            var eachArchive = Path.Combine(root, "each.zip");
            var eachSource = Path.Combine(root, "each.txt");
            File.WriteAllText(eachSource, "each payload", new UTF8Encoding(false));
            OpenCustom(eachArchive);
            engine.CreateHandler = (_, _, _) => { };
            RunCreate(new CreateArchiveRequest(
                [eachSource], Path.Combine(root, "unused-each-ok.zip"), "zip", ZipOptions(), null, false, false,
                CompressIndividually: true, OutputDirectory: root));
            Equal(0u, engine.CodePagesSeen.Last(), "successful individual overwrite reopens with automatic codePage=0");
            Equal(0u, controller.ArchiveCodePage, "successful individual overwrite clears the session encoding lock");
            Check(PathSafety.IsSamePath(eachArchive, controller.ArchivePath), "individual overwrite reopens the rewritten archive");

            // Individual compression failure restores the old archive and its code page.
            var eachFailArchive = Path.Combine(root, "each-fail.zip");
            var eachFailSource = Path.Combine(root, "each-fail.txt");
            File.WriteAllText(eachFailSource, "each failure payload", new UTF8Encoding(false));
            OpenCustom(eachFailArchive);
            engine.CreateHandler = (_, _, _) =>
                throw new HelloZipException("simulated individual failure", unchecked((int)0x80070005));
            RunCreate(new CreateArchiveRequest(
                [eachFailSource], Path.Combine(root, "unused-each-fail.zip"), "zip", ZipOptions(), null, false, false,
                CompressIndividually: true, OutputDirectory: root));
            Equal(936u, engine.CodePagesSeen.Last(), "failed individual overwrite reopens with codePage=936");
            Equal(936u, controller.ArchiveCodePage, "failed individual overwrite restores the custom-encoding session");
            Check(controller.Archive is not null, "failed individual overwrite restores the archive session");

            // Individual compression cancellation restores the old archive and its code page.
            var eachCancelArchive = Path.Combine(root, "each-cancel.zip");
            var eachCancelSource = Path.Combine(root, "each-cancel.txt");
            File.WriteAllText(eachCancelSource, "each cancel payload", new UTF8Encoding(false));
            OpenCustom(eachCancelArchive);
            var errorCountBeforeIndividualCancel = errors.Count;
            engine.CreateHandler = (_, _, options) =>
            {
                options?.Control?.Cancel();
                throw new HelloZipException("cancelled", ErrorSemantics.HResultCancelled);
            };
            RunCreate(new CreateArchiveRequest(
                [eachCancelSource], Path.Combine(root, "unused-each-cancel.zip"), "zip", ZipOptions(), null, false, false,
                CompressIndividually: true, OutputDirectory: root));
            Equal(936u, engine.CodePagesSeen.Last(), "cancelled individual overwrite reopens with codePage=936");
            Equal(936u, controller.ArchiveCodePage, "cancelled individual overwrite restores the custom-encoding session");
            Equal(errorCountBeforeIndividualCancel, errors.Count, "cancelled individual overwrite shows no error dialog");

            // Individual compression to another folder leaves the open session untouched.
            var otherEachDir = Path.Combine(root, "each-other");
            Directory.CreateDirectory(otherEachDir);
            var otherEachSource = Path.Combine(root, "each-other-src.txt");
            File.WriteAllText(otherEachSource, "other each payload", new UTF8Encoding(false));
            OpenCustom(eachArchive);
            var openCallsBeforeOtherEach = engine.OpenCalls;
            engine.CreateHandler = (_, output, _) => File.WriteAllText(output, "placeholder", new UTF8Encoding(false));
            RunCreate(new CreateArchiveRequest(
                [otherEachSource], Path.Combine(root, "unused-each-other.zip"), "zip", ZipOptions(), null, false, false,
                CompressIndividually: true, OutputDirectory: otherEachDir));
            Equal(openCallsBeforeOtherEach, engine.OpenCalls, "individual compression to another folder does not reopen the current archive");
            Equal(936u, controller.ArchiveCodePage, "individual compression to another folder keeps the session code page");
            Check(PathSafety.IsSamePath(eachArchive, controller.ArchivePath), "individual compression to another folder keeps the open archive path");
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void MainWindowIndividualPartialSuccessKeepsActualOutputsAndSessionSemantics()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        var infos = new List<(string Message, string Title)>();
        var confirmations = 0;
        var completions = 0;
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (message, title) => infos.Add((message, title));
        MessageDialog.ConfirmSink = (_, _) =>
        {
            confirmations++;
            return true;
        };
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.DeleteSourceToRecycleBin = false; // permanent delete is safe only in the isolated test root
        session.Settings.SuppressCompressCompletePrompt = false;
        var root = CreateTestRoot("each-partial-open");
        using var engine = new FakeArchiveEngine
        {
            OpenHandler = (_, _) => new FakeArchiveSession
            {
                FormatName = "zip",
                Entries = [new EntryInfo(0, "entry.txt", false, false, 16, 1, true, 5, 5, 133000000000000000)],
            },
        };
        var window = new MainWindow(session, AppOptions.Parse([]), engine)
        {
            TestUiMode = true,
        };
        try
        {
            window.CompletionDialogOverride = _ =>
            {
                completions++;
                return false;
            };
            var controller = ControllerOf(window);

            void OpenCustom(string archivePath, string oldContent)
            {
                File.WriteAllText(archivePath, oldContent, new UTF8Encoding(false));
                var open = window.OpenArchiveWithPromptAsync(
                    archivePath, null, promptOnFailure: false, preservePrefix: false,
                    suppressHistoryRecord: true, codePage: 936);
                PumpUntilWithTimeout(open, 15000, "open custom archive");
                Check(open.GetAwaiter().GetResult(), "custom-encoding archive opens: " + archivePath);
                Equal(936u, engine.CodePagesSeen.Last(), "initial open forwards codePage=936");
                Equal(936u, controller.ArchiveCodePage, "initial open stores codePage=936");
            }

            void RunCreate(CreateArchiveRequest request)
            {
                var task = window.ExecuteCreateAsync(request);
                PumpUntilWithTimeout(task, 15000, "individual create");
                task.GetAwaiter().GetResult();
            }

            // ---- Case A: the currently open archive succeeds, another item fails.
            var currentArchive = Path.Combine(root, "current.zip");
            var currentSource = Path.Combine(root, "current.txt");
            var otherFailArchive = Path.Combine(root, "other-fail.zip");
            var otherFailSource = Path.Combine(root, "other-fail.txt");
            File.WriteAllText(currentSource, "current source payload", new UTF8Encoding(false));
            File.WriteAllText(otherFailSource, "other source payload", new UTF8Encoding(false));
            OpenCustom(currentArchive, "old current archive bytes");
            engine.CreateHandler = (_, output, _) =>
            {
                if (PathSafety.IsSamePath(output, currentArchive))
                    File.WriteAllText(output, "rewritten current archive", new UTF8Encoding(false));
                else if (PathSafety.IsSamePath(output, otherFailArchive))
                    throw new IOException("simulated other item failure");
                else
                    throw new InvalidOperationException("unexpected individual output: " + output);
            };
            var confirmationsBeforeA = confirmations;
            var errorsBeforeA = errors.Count;
            RunCreate(new CreateArchiveRequest(
                [currentSource, otherFailSource], Path.Combine(root, "unused-a.zip"), "zip", ZipOptions(), null, false, false,
                DeleteAfterToRecycleBin: true, CompressIndividually: true, OutputDirectory: root));

            Equal("rewritten current archive", File.ReadAllText(currentArchive), "case A: current archive is actually overwritten");
            Check(!File.Exists(otherFailArchive), "case A: failed other item produces no archive");
            Equal(1, confirmations - confirmationsBeforeA, "case A: overwrite confirmation asked once");
            Equal(1, errors.Count - errorsBeforeA, "case A: partial failure summary shown once");
            Equal(0, completions, "case A: no completion dialog on partial failure");
            Equal(0, infos.Count, "case A: no informational summary on partial failure");
            var summaryA = errors[^1].Message;
            Equal(LocalizationService.T("Cmd.EachTitle", "分别压缩"), errors[^1].Title, "case A: summary title");
            Check(summaryA.Contains("1/2", StringComparison.Ordinal), "case A: summary counts one of two outputs: " + summaryA);
            Check(summaryA.Contains("other-fail.txt", StringComparison.Ordinal), "case A: failed other item is reported: " + summaryA);
            Check(!summaryA.Contains("current.txt", StringComparison.Ordinal), "case A: successful current item is not reported as failed: " + summaryA);
            Check(summaryA.Contains(LocalizationService.F(
                    "Cmd.EachDeleteSkippedErrors",
                    "\n\n由于本次分别压缩有 {0} 项失败，已跳过删除所有源文件（源文件均保留）。", 1)),
                "case A: delete decision skips all sources on partial failure: " + summaryA);
            Check(File.Exists(currentSource) && File.Exists(otherFailSource), "case A: no source deletion executed");
            Equal(0u, engine.CodePagesSeen.Last(), "case A: successful current overwrite reopens with automatic codePage=0");
            Equal(0u, controller.ArchiveCodePage, "case A: successful current overwrite clears session encoding lock");
            Check(PathSafety.IsSamePath(currentArchive, controller.ArchivePath), "case A: reopened path is the current archive");
            Check(controller.Archive is FakeArchiveSession { Disposed: false }, "case A: reopened archive session is live");

            // ---- Case B: another item succeeds, the currently open archive fails.
            var currentFailArchive = Path.Combine(root, "current-fail.zip");
            var currentFailSource = Path.Combine(root, "current-fail.txt");
            var otherOkArchive = Path.Combine(root, "other-ok.zip");
            var otherOkSource = Path.Combine(root, "other-ok.txt");
            File.WriteAllText(currentFailSource, "current fail source", new UTF8Encoding(false));
            File.WriteAllText(otherOkSource, "other ok source", new UTF8Encoding(false));
            OpenCustom(currentFailArchive, "old current fail archive bytes");
            var oldCurrentFailBytes = File.ReadAllBytes(currentFailArchive);
            engine.CreateHandler = (_, output, _) =>
            {
                if (PathSafety.IsSamePath(output, currentFailArchive))
                    throw new IOException("simulated current archive failure");
                else if (PathSafety.IsSamePath(output, otherOkArchive))
                    File.WriteAllText(output, "new other archive", new UTF8Encoding(false));
                else
                    throw new InvalidOperationException("unexpected individual output: " + output);
            };
            var confirmationsBeforeB = confirmations;
            var errorsBeforeB = errors.Count;
            var infosBeforeB = infos.Count;
            var codePagesBeforeB = engine.CodePagesSeen.Count;
            RunCreate(new CreateArchiveRequest(
                [currentFailSource, otherOkSource], Path.Combine(root, "unused-b.zip"), "zip", ZipOptions(), "attempted-secret", false, false,
                DeleteAfterToRecycleBin: true, CompressIndividually: true, OutputDirectory: root));

            Check(File.ReadAllBytes(currentFailArchive).SequenceEqual(oldCurrentFailBytes),
                "case B: failed current archive bytes remain unchanged");
            Equal("new other archive", File.ReadAllText(otherOkArchive), "case B: successful other item archive is actually written");
            Equal(1, confirmations - confirmationsBeforeB, "case B: overwrite confirmation asked once");
            Equal(1, errors.Count - errorsBeforeB, "case B: partial failure summary shown once");
            Equal(0, completions, "case B: no completion dialog on partial failure");
            Equal(infosBeforeB, infos.Count, "case B: no informational summary on partial failure");
            var summaryB = errors[^1].Message;
            Equal(LocalizationService.T("Cmd.EachTitle", "分别压缩"), errors[^1].Title, "case B: summary title");
            Check(summaryB.Contains("1/2", StringComparison.Ordinal), "case B: summary counts one of two outputs: " + summaryB);
            Check(summaryB.Contains("current-fail.txt", StringComparison.Ordinal), "case B: failed current item is reported: " + summaryB);
            Check(!summaryB.Contains("other-ok.txt", StringComparison.Ordinal), "case B: successful other item is not reported as failed: " + summaryB);
            Check(summaryB.Contains(LocalizationService.F(
                    "Cmd.EachDeleteSkippedErrors",
                    "\n\n由于本次分别压缩有 {0} 项失败，已跳过删除所有源文件（源文件均保留）。", 1)),
                "case B: delete decision skips all sources on partial failure: " + summaryB);
            Check(File.Exists(currentFailSource) && File.Exists(otherOkSource), "case B: no source deletion executed");
            Check(engine.CodePagesSeen.Count > codePagesBeforeB, "case B: failed current overwrite reopens the original archive");
            Equal(936u, engine.CodePagesSeen.Last(), "case B: failed current overwrite keeps codePage=936");
            Equal(936u, controller.ArchiveCodePage, "case B: failed current overwrite preserves original session encoding");
            Check(PathSafety.IsSamePath(currentFailArchive, controller.ArchivePath), "case B: reopened path is the original current archive");
            Check(controller.Archive is FakeArchiveSession { Disposed: false }, "case B: original archive session is restored live");
            Check(engine.PasswordsSeen.Last() is null, "case B: attempted password is not reused after failed current overwrite");
            Equal(string.Empty, controller.ArchivePassword, "case B: failed current overwrite does not cache attempted password");
            Equal(0, infos.Count, "no informational summary was shown in either partial-failure run");
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void MainWindowLegacyEncodingReopenSelectedExtractionTempAndRefresh()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        var infos = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (message, title) => infos.Add((message, title));
        MessageDialog.ConfirmSink = (_, _) => false;
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressExtractCompletePrompt = true;
        var root = CreateTestRoot("legacy-encoding-mainwindow");
        var zipPath = Path.Combine(root, "legacy.zip");
        File.WriteAllText(zipPath, "placeholder legacy zip", new UTF8Encoding(false));
        var extractCalls = new List<(uint CodePage, uint[] Indices)>();
        var failBig5Reopen = false;
        using var engine = new FakeArchiveEngine();
        engine.OpenWithCodePageHandler = (_, _, codePage) =>
        {
            if (failBig5Reopen && codePage == 950u)
                throw new HelloZipException("simulated Big5 reopen failure", unchecked((int)0x80070005));
            IReadOnlyList<EntryInfo> entries = codePage switch
            {
                932u => [TestEntry(0, "日本語_sjis.txt", size: 8), TestEntry(1, "中文_sjis.txt", size: 8)],
                950u => [TestEntry(0, "中文_big5.txt", size: 8), TestEntry(1, "日本語_big5.txt", size: 8)],
                _ => [TestEntry(0, "中文.txt", size: 8), TestEntry(1, "日本語.txt", size: 8)],
            };
            var created = new FakeArchiveSession { FormatName = "zip", Entries = entries };
            created.ExtractHandler = (destination, options) =>
            {
                var extractionCodePage = engine.CodePagesSeen[^1];
                var indices = options?.Indices;
                Check(indices is { Count: 1 } && indices[0] == 1u,
                    "selected-item extraction must request only the selected archive index");
                Directory.CreateDirectory(destination);
                var fileName = (extractionCodePage, indices![0]) switch
                {
                    (950u, 1u) => "日本語_big5.txt",
                    (936u, 1u) => "日本語.txt",
                    _ => throw new InvalidOperationException(
                        $"unexpected extraction codePage={extractionCodePage} index={indices[0]}"),
                };
                File.WriteAllText(Path.Combine(destination, fileName),
                    $"content-{extractionCodePage}-{indices[0]}", new UTF8Encoding(false));
                extractCalls.Add((extractionCodePage, indices.ToArray()));
            };
            return created;
        };
        var window = new MainWindow(session, AppOptions.Parse([]), engine)
        {
            TestUiMode = true,
            CompletionDialogOverride = _ => false,
        };
        try
        {
            var controller = ControllerOf(window);
            void AssertViewNames(params string[] expected)
            {
                var expectedSorted = expected.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                var actualSorted = ViewNamesOf(window).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                Check(actualSorted.SequenceEqual(expectedSorted),
                    "view names mismatch: " + string.Join(", ", actualSorted));
            }

            // Browse the archive with GBK 936.
            var open = window.OpenArchiveWithPromptAsync(
                zipPath, null, promptOnFailure: false, preservePrefix: false,
                suppressHistoryRecord: true, codePage: 936u);
            PumpUntilWithTimeout(open, 15000, "open GBK archive");
            Check(open.GetAwaiter().GetResult(), "legacy ZIP opens with GBK 936");
            Equal(936u, controller.ArchiveCodePage, "browsing code page is 936");
            AssertViewNames("中文.txt", "日本語.txt");
            var address936 = window.AddressTextBox.Text;
            Equal("zip", controller.Archive!.FormatName, "session format stays zip");

            // Select only index 1 in the main-window list.
            window.FileList.SelectedItems.Clear();
            object? selectedRow = null;
            foreach (var item in window.FileList.Items)
            {
                if ((string)item.GetType().GetProperty("Name")!.GetValue(item)! == "日本語.txt")
                {
                    selectedRow = item;
                    break;
                }
            }
            Check(selectedRow is not null, "the selected row exists in the archive list");
            window.FileList.SelectedItems.Add(selectedRow!);
            Equal(1, window.FileList.SelectedItems.Count, "exactly one archive row is selected");
            var selectedIndices = (IReadOnlyList<uint>?)typeof(MainWindow)
                .GetMethod("SelectedArchiveIndices", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, null);
            Check(selectedIndices is not null && selectedIndices.Count == 1 && selectedIndices[0] == 1u,
                "selected row resolves to index 1 only");

            // Extract window starts from browsing codePage 936; temporarily switch to Big5 950 for this extraction.
            var tempOut = Path.Combine(root, "temp-encoding-out");
            ExtractRequest? tempRequest = null;
            var extractWindow = new ExtractWindow(null, session, zipPath, selectedIndices, false, null, 936u, true);
            try
            {
                Equal("936", ((Choice)extractWindow.EncodingCombo.SelectedItem).Value,
                    "extract window starts from the browsing code page");
                extractWindow.EncodingCombo.SelectedIndex = 4; // Big5 950
                extractWindow.DestinationBox.Text = tempOut;
                try
                {
                    typeof(ExtractWindow).GetMethod("Extract_Click", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(extractWindow, [null!, new RoutedEventArgs()]);
                }
                catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException)
                {
                    // Request is assigned before DialogResult; a non-shown window rejects DialogResult.
                }
                tempRequest = extractWindow.Request;
            }
            finally
            {
                try { extractWindow.Close(); } catch { }
            }
            Check(tempRequest is not null, "extract window produced a request");
            Equal(950u, tempRequest!.CodePage, "temporary extraction request uses Big5 950");
            Check(tempRequest.Indices is { Count: 1 } && tempRequest.Indices[0] == 1u,
                "extract window request keeps only the selected index");
            var tempExtract = window.ExecuteExtractAsync(tempRequest);
            PumpUntilWithTimeout(tempExtract, 15000, "temporary-encoding extraction");
            Check(tempExtract.GetAwaiter().GetResult(), "temporary-encoding extraction succeeds");
            Equal(950u, engine.CodePagesSeen.Last(), "temporary extraction opens with Big5 950");
            Check(extractCalls.Count == 1 && extractCalls[0].CodePage == 950u &&
                  extractCalls[0].Indices.SequenceEqual([1u]),
                "temporary extraction requests only index 1 with Big5");
            var tempFiles = Directory.GetFiles(tempOut);
            Equal(1, tempFiles.Length, "only one selected entry is written to disk");
            Equal("日本語_big5.txt", Path.GetFileName(tempFiles[0]), "temp extraction writes Big5-decoded name");
            Equal("content-950-1", File.ReadAllText(tempFiles[0]), "temp extraction writes selected content");
            Check(!File.Exists(Path.Combine(tempOut, "中文_big5.txt")), "unselected item was not extracted");
            Check(!File.Exists(Path.Combine(tempOut, "日本語.txt")), "temporary code page did not use browsing name");
            Equal(936u, controller.ArchiveCodePage, "temporary extraction code page does not change browsing session");
            AssertViewNames("中文.txt", "日本語.txt");

            // Refresh still uses the browsing encoding (936), not the temporary extract-dialog encoding.
            var refresh = window.RefreshArchiveViewAsync();
            PumpUntilWithTimeout(refresh, 15000, "refresh after temp encoding");
            Check(refresh.GetAwaiter().GetResult(), "refresh succeeds after temporary encoding extraction");
            Equal(936u, controller.ArchiveCodePage, "refresh preserves browsing code page 936");
            AssertViewNames("中文.txt", "日本語.txt");
            Equal(address936, window.AddressTextBox.Text, "refresh preserves browsing address");

            // Next main-window extraction command still uses browsing codePage 936 and the selected index only.
            var extractHere = (Task)typeof(MainWindow)
                .GetMethod("ExtractHereAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, null)!;
            PumpUntilWithTimeout(extractHere, 15000, "extract here after refresh");
            Equal(936u, engine.CodePagesSeen.Last(), "next extraction uses browsing code page 936");
            Check(extractCalls.Count == 2 && extractCalls[1].CodePage == 936u &&
                  extractCalls[1].Indices.SequenceEqual([1u]),
                "next extraction requests only index 1 with GBK");
            Check(File.Exists(Path.Combine(root, "日本語.txt")), "next extraction writes GBK-decoded selected name");
            Equal("content-936-1", File.ReadAllText(Path.Combine(root, "日本語.txt")), "next extraction content");
            Check(!File.Exists(Path.Combine(root, "中文.txt")), "next extraction does not extract unselected item");
            Check(!File.Exists(Path.Combine(root, "日本語_big5.txt")), "next extraction does not reuse temporary Big5 code page");

            // Reopen with Shift-JIS 932 succeeds and updates the view.
            var reopenSuccess = (Task)typeof(MainWindow)
                .GetMethod("ReopenCurrentArchiveWithEncodingAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [932u])!;
            PumpUntilWithTimeout(reopenSuccess, 15000, "reopen Shift-JIS");
            Equal(932u, engine.CodePagesSeen.Last(), "encoding reopen forwards Shift-JIS 932");
            Equal(932u, controller.ArchiveCodePage, "reopen commits Shift-JIS 932");
            AssertViewNames("日本語_sjis.txt", "中文_sjis.txt");

            // Reopen failure (Big5 950) must not damage the original view, address, encoding or live session.
            var namesBeforeFailure = ViewNamesOf(window).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            var addressBeforeFailure = window.AddressTextBox.Text;
            var infosBeforeFailure = infos.Count;
            failBig5Reopen = true;
            var reopenFailure = (Task)typeof(MainWindow)
                .GetMethod("ReopenCurrentArchiveWithEncodingAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [950u])!;
            PumpUntilWithTimeout(reopenFailure, 15000, "reopen Big5 failure");
            var expectedReopenFailure = LocalizationService.T(
                "Cmd.LegacyEncodingReopenFailed",
                "无法以所选编码重新打开当前压缩包。带 UTF-8 标记或 Info-ZIP Unicode 路径的 ZIP 条目不受所选编码影响；非 ZIP 压缩包不支持指定编码。");
            Check(infos.Skip(infosBeforeFailure).Any(info => info.Message == expectedReopenFailure),
                "failed reopen reports the localized encoding notice once");
            Equal(932u, controller.ArchiveCodePage, "failed reopen preserves the original code page 932");
            Check(PathSafety.IsSamePath(zipPath, controller.ArchivePath), "failed reopen preserves the archive path");
            Check(controller.Archive is FakeArchiveSession { Disposed: false }, "failed reopen preserves the live archive session");
            var namesAfterFailure = ViewNamesOf(window).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Check(namesAfterFailure.SequenceEqual(namesBeforeFailure), "failed reopen preserves the original view entries");
            Equal(addressBeforeFailure, window.AddressTextBox.Text, "failed reopen preserves the original address");
            Check(!IsArchiveViewLoading(window), "failed reopen ends the loading state");
        }
        finally
        {
            window.Close();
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

    private static bool TryCreateJunction(string junctionPath, string targetPath)
    {
        try
        {
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Arguments = $"/d /c mklink /J \"{junctionPath}\" \"{targetPath}\"",
            };
            using var process = Process.Start(startInfo);
            if (process is null)
                return false;
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return process.ExitCode == 0 &&
                   Directory.Exists(junctionPath) &&
                   (File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static void RemoveJunction(string junctionPath)
    {
        try
        {
            if (!Directory.Exists(junctionPath) ||
                (File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) == 0)
                return;
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Arguments = $"/d /c rmdir \"{junctionPath}\"",
            };
            using var process = Process.Start(startInfo);
            if (process is not null && !process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            }
        }
        catch
        {
        }
    }

    private static void UserFlowCompressReparseSourceKeepsSources()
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
        session.Settings.DeleteSourceToRecycleBin = false; // never touch the real Recycle Bin in tests
        session.Settings.SuppressCompressCompletePrompt = true;
        var root = CreateTestRoot("flow-reparse-compress");
        var outside = Path.Combine(root, "outside-target");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "target.txt"), "outside sentinel", new UTF8Encoding(false));
        var sourceDir = Path.Combine(root, "source");
        Directory.CreateDirectory(sourceDir);
        File.WriteAllText(Path.Combine(sourceDir, "keep.txt"), "source payload", new UTF8Encoding(false));
        var junction = Path.Combine(sourceDir, "junction-link");
        var junctionReady = TryCreateJunction(junction, outside);
        using var engine = ArchiveEngineFactory.CreateDefault();
        var window = new MainWindow(session, AppOptions.Parse([]), engine);
        try
        {
            Check(junctionReady, "the junction fixture must be created");
            window.TestUiMode = true;
            window.CompletionDialogOverride = _ => false;
            var output = Path.Combine(root, "archive.zip");
            var create = window.ExecuteCreateAsync(new CreateArchiveRequest(
                [sourceDir], output, "zip", ZipOptions(), null, false, false, DeleteAfterToRecycleBin: true));
            PumpUntil(create);
            Equal(1, errors.Count, "compression with a reparse point in the source tree must report an error");
            Equal(LocalizationService.T("Cmd.CompressFailedTitle", "压缩失败"), errors[0].Title,
                "compression failure title");
            Check(errors[0].Message.Contains("重解析点", StringComparison.Ordinal) ||
                  errors[0].Message.Contains("reparse point", StringComparison.OrdinalIgnoreCase),
                "the error explains the reparse-point refusal: " + errors[0].Message);
            Check(!File.Exists(output), "no archive may be created when a source entry cannot be archived");
            Check(!Directory.EnumerateFiles(root, ".hz-tmp-*").Any(), "no staging temp may remain after the refused creation");
            Check(File.Exists(Path.Combine(sourceDir, "keep.txt")),
                "delete-after-compress must not run after the engine refused the source tree");
            Check(Directory.Exists(junction) && (File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0,
                "the junction must remain intact");
            Check(File.Exists(Path.Combine(outside, "target.txt")), "the junction target content must remain intact");
            Equal(2, Directory.GetFileSystemEntries(sourceDir).Length,
                "the source directory itself must remain untouched");
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            RemoveJunction(junction);
            DeleteTestRoot(root);
        }
    }

    private static void UserFlowCompressIndividuallyPartialFailureKeepsSources()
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
        session.Settings.DeleteSourceToRecycleBin = false; // permanent delete would destroy sources if the gate failed
        session.Settings.SuppressCompressCompletePrompt = true;
        var root = CreateTestRoot("flow-each-partial");
        var outside = Path.Combine(root, "outside-target");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "target.txt"), "outside sentinel", new UTF8Encoding(false));
        var goodDir = Path.Combine(root, "good-source");
        Directory.CreateDirectory(goodDir);
        File.WriteAllText(Path.Combine(goodDir, "good.txt"), "good payload", new UTF8Encoding(false));
        var badDir = Path.Combine(root, "bad-source");
        Directory.CreateDirectory(badDir);
        File.WriteAllText(Path.Combine(badDir, "bad.txt"), "bad payload", new UTF8Encoding(false));
        var junction = Path.Combine(badDir, "junction-link");
        var junctionReady = TryCreateJunction(junction, outside);
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        using var engine = ArchiveEngineFactory.CreateDefault();
        var window = new MainWindow(session, AppOptions.Parse([]), engine);
        try
        {
            Check(junctionReady, "the junction fixture must be created");
            window.TestUiMode = true;
            window.CompletionDialogOverride = _ => false;
            var request = new CreateArchiveRequest(
                [goodDir, badDir], Path.Combine(root, "unused.zip"), "zip", ZipOptions(), null, false, false,
                DeleteAfterToRecycleBin: true, CompressIndividually: true, OutputDirectory: outDir);
            var create = window.ExecuteCreateAsync(request);
            PumpUntil(create);

            // The first item succeeds while the second fails; the run's normal completion must
            // still block source deletion for EVERY item (errors.Count > 0).
            Check(File.Exists(Path.Combine(outDir, "good-source.zip")),
                "the good item must still produce its own archive");
            Equal(1, errors.Count, "the partially failed run reports its summary once");
            Equal(LocalizationService.T("Cmd.EachTitle", "分别压缩"), errors[0].Title,
                "individual compression summary title");
            Check(errors[0].Message.Contains("good-so", StringComparison.OrdinalIgnoreCase) == false,
                "the successful item is not listed as an error: " + errors[0].Message);
            Check(errors[0].Message.Contains("bad-source", StringComparison.OrdinalIgnoreCase) ||
                  errors[0].Message.Contains("重解析点", StringComparison.Ordinal) ||
                  errors[0].Message.Contains("reparse point", StringComparison.OrdinalIgnoreCase),
                "the failed item is reported: " + errors[0].Message);
            Check(errors[0].Message.Contains(LocalizationService.F(
                    "Cmd.EachDeleteSkippedErrors",
                    "\n\n由于本次分别压缩有 {0} 项失败，已跳过删除所有源文件（源文件均保留）。", 1)),
                "the summary explains why source deletion was skipped: " + errors[0].Message);
            Check(File.Exists(Path.Combine(goodDir, "good.txt")),
                "H1-P1-1: a partial failure must never delete sources of items that succeeded first");
            Check(Directory.Exists(goodDir), "the successful item's source directory must be kept");
            Check(File.Exists(Path.Combine(badDir, "bad.txt")), "the failed item's source must be kept");
            Check(Directory.Exists(junction) && (File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0,
                "the junction in the failed item must be kept");
            Check(File.Exists(Path.Combine(outside, "target.txt")), "the junction target content must be kept");
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            RemoveJunction(junction);
            DeleteTestRoot(root);
        }
    }

    private static ProgressWindowContext AttachProgressWindowContext(ProgressWindow window)
    {
        var context = new ProgressWindowContext(window);
        typeof(ProgressWindow).GetField("_context", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(window, context);
        return context;
    }

    private static void ClickButton(System.Windows.Controls.Primitives.ButtonBase button)
        => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));

    private static bool BackgroundModeOf(ProgressWindow window)
        => (bool)typeof(ProgressWindow).GetField("_backgroundMode", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(window)!;

    private static void AccessibilityFocusAndEscapeContracts()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            // OverwriteWindow: initial logical focus is the non-destructive Cancel action, not "Yes".
            var overwrite = new OverwriteWindow(
                null, new OverwriteContext(@"C:\tmp\sample.txt", 10, 0, 20, 0), 1);
            try
            {
                Check(ReferenceEquals(
                        overwrite.CancelButton,
                        System.Windows.Input.FocusManager.GetFocusedElement(overwrite)),
                    "OverwriteWindow initial focus must be the non-destructive Cancel button");
                Check(overwrite.CancelButton.IsCancel, "OverwriteWindow Cancel remains the Esc action");
                var overwriteCode = Read("src", "HelloZip", "Windows", "OverwriteWindow.xaml.cs");
                Check(overwriteCode.Contains("FocusManager.SetFocusedElement(this, CancelButton)", StringComparison.Ordinal) &&
                      overwriteCode.Contains("CancelButton.Focus()", StringComparison.Ordinal),
                    "OverwriteWindow applies the initial focus both declaratively and on Loaded");
            }
            finally
            {
                overwrite.Close();
            }

            // ProgressWindow: Esc triggers the same graceful cancel path as Cancel_Click.
            var progress = new ProgressWindow(null, "测试", "Esc 取消", _ => Task.CompletedTask);
            var progressContext = AttachProgressWindowContext(progress);
            try
            {
                Check(!progress.HandleKey(System.Windows.Input.Key.Enter),
                    "ProgressWindow does not intercept keys other than Esc");
                Check(progress.HandleKey(System.Windows.Input.Key.Escape),
                    "ProgressWindow handles Esc");
                Check(progressContext.Control.IsCancellationRequested,
                    "Esc in ProgressWindow must request cancellation through the shared control");
                Check(!progress.CancelButton.IsEnabled, "Esc disables the cancel button just like Cancel_Click");
                Equal(LocalizationService.T("Progress.Cancelling", "正在取消…"), progress.CurrentFileText.Text,
                    "Esc shows the canceling status line");
                Check(Read("src", "HelloZip", "Windows", "ProgressWindow.xaml")
                        .Contains("KeyDown=\"Window_KeyDown\"", StringComparison.Ordinal) &&
                      Read("src", "HelloZip", "Windows", "ProgressWindow.xaml.cs")
                        .Contains("Cancel_Click(this, new RoutedEventArgs())", StringComparison.Ordinal),
                    "ProgressWindow wires Esc to the same cancel path as Cancel_Click");
            }
            finally
            {
                progress.Close();
                progressContext.Control.Dispose();
            }

            // MainWindow: initial focus belongs to the file list, not the first toolbar button.
            using var session = new AppSession(new InMemoryRegistryBackend());
            var main = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
            try
            {
                main.TestUiMode = true;
                Check(ReferenceEquals(
                        main.FileList,
                        System.Windows.Input.FocusManager.GetFocusedElement(main)),
                    "MainWindow initial focus must be FileList");
                var mainCode = Read("src", "HelloZip", "MainWindow.xaml.cs");
                Check(mainCode.Contains("FocusManager.SetFocusedElement(this, FileList)", StringComparison.Ordinal) &&
                      mainCode.Contains("FileList.Focus()", StringComparison.Ordinal),
                    "MainWindow keeps the explicit FileList initial focus contract");
            }
            finally
            {
                main.Close();
            }

            // Input labels on the two dialogs are covered by AccessibilityLabelContracts (XAML).
            var passwordEntry = Read("src", "HelloZip", "Windows", "PasswordEntryDialog.xaml");
            var textInput = Read("src", "HelloZip", "Windows", "TextInputDialog.xaml");
            Check(passwordEntry.Contains("x:Name=\"NameLabel\"", StringComparison.Ordinal) &&
                  passwordEntry.Contains("x:Name=\"PasswordLabel\"", StringComparison.Ordinal) &&
                  textInput.Contains("x:Name=\"LabelText\"", StringComparison.Ordinal) &&
                  textInput.Contains("AutomationProperties.LabeledBy=\"{Binding ElementName=LabelText}\"", StringComparison.Ordinal),
                "password and text input dialogs label their editors through AutomationProperties.LabeledBy");
        }
        finally
        {
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void ProgressWindowPauseToggleUpdatesLabelAndState()
    {
        EnsureWpfApplication();
        var window = new ProgressWindow(null, "测试", "暂停切换", _ => Task.CompletedTask);
        var context = AttachProgressWindowContext(window);
        try
        {
            Check(!context.Control.IsPaused, "a new operation starts running");
            ClickButton(window.PauseButton);
            Check(context.Control.IsPaused, "the first click pauses the operation");
            Equal(LocalizationService.T("Progress.Resume", "继续"), window.PauseButton.Content,
                "the paused button must offer Resume");
            Equal(System.Windows.Shell.TaskbarItemProgressState.Paused, window.TaskbarProgress.ProgressState,
                "the taskbar must show the paused state");
            Equal(LocalizationService.T("Progress.Paused", "已暂停"), window.CurrentFileText.Text,
                "the status line must report the pause");

            ClickButton(window.PauseButton);
            Check(!context.Control.IsPaused, "the second click resumes the operation");
            Equal(LocalizationService.T("Progress.Pause", "暂停"), window.PauseButton.Content,
                "the resumed button must offer Pause");
            Equal(System.Windows.Shell.TaskbarItemProgressState.Normal, window.TaskbarProgress.ProgressState,
                "the taskbar must return to normal");
            Equal(string.Empty, window.CurrentFileText.Text, "the paused status is cleared on resume");
        }
        finally
        {
            window.Close();
            context.Control.Dispose();
        }
    }

    private static void ProgressWindowBackgroundToggleRoutesToTarget()
    {
        EnsureWpfApplication();
        var calls = new List<bool>();
        var window = new ProgressWindow(
            null, "测试", "后台优先级", _ => Task.CompletedTask,
            backgroundPriority: background =>
            {
                calls.Add(background);
                return true;
            });
        var context = AttachProgressWindowContext(window);
        var rejectedCalls = 0;
        var rejected = new ProgressWindow(
            null, "测试", "后台优先级拒绝", _ => Task.CompletedTask,
            backgroundPriority: _ =>
            {
                rejectedCalls++;
                return false;
            });
        var rejectedContext = AttachProgressWindowContext(rejected);
        try
        {
            ClickButton(window.BackgroundButton);
            Equal(1, calls.Count, "clicking Background invokes the work-process target once");
            Check(calls[0], "the work process is lowered on the first click");
            Equal(LocalizationService.T("Progress.Foreground", "前台"), window.BackgroundButton.Content,
                "the background button must offer Foreground");
            Check(BackgroundModeOf(window), "the window remembers background mode");

            ClickButton(window.BackgroundButton);
            Equal(2, calls.Count, "clicking Foreground invokes the work-process target once");
            Check(!calls[1], "the work process is restored on the second click");
            Equal(LocalizationService.T("Progress.Background", "后台"), window.BackgroundButton.Content,
                "the restored button must offer Background");
            Check(!BackgroundModeOf(window), "the window leaves background mode");

            ClickButton(rejected.BackgroundButton);
            Equal(1, rejectedCalls, "a rejected priority change is attempted once");
            Check(!BackgroundModeOf(rejected), "a rejected change keeps the window in foreground mode");
        }
        finally
        {
            window.Close();
            context.Control.Dispose();
            rejected.Close();
            rejectedContext.Control.Dispose();
        }
    }

    private static void ProgressWindowsUseEngineOrLocalFactories()
    {
        var root = FindRepoRoot();
        foreach (var name in new[] { "MainWindow.xaml.cs", "MainWindow.Commands.cs", "MainWindow.EdgeFeatures.cs" })
        {
            var text = File.ReadAllText(Path.Combine(root, "src", "HelloZip", name));
            Check(!text.Contains("new ProgressWindow(", StringComparison.Ordinal),
                name + " must create progress windows through CreateEngineProgressWindow/CreateLocalProgressWindow");
        }
        var mainXaml = File.ReadAllText(Path.Combine(root, "src", "HelloZip", "MainWindow.xaml.cs"));
        Check(mainXaml.Contains("CreateEngineProgressWindow(", StringComparison.Ordinal) &&
              mainXaml.Contains("=> new(owner, title, description, work, countItems, sizeUnit, EngineBackgroundPriority)", StringComparison.Ordinal),
            "the engine progress factory must wire the worker background priority hook");
        var commands = File.ReadAllText(Path.Combine(root, "src", "HelloZip", "MainWindow.Commands.cs"));
        Check(commands.Contains("CreateEngineProgressWindow(", StringComparison.Ordinal) &&
              commands.Contains("CreateLocalProgressWindow(", StringComparison.Ordinal),
            "MainWindow.Commands must use the engine and local progress factories");
    }

    private static void WorkerEngineBackgroundPriorityLowersWorkerProcess()
    {
        using var engine = (HelloZip.Core.Worker.WorkerEngine)ArchiveEngineFactory.CreateDefault();
        _ = engine.GetFormats();
        var pid = engine.WorkerProcessId;
        Check(pid > 0, "the worker process must be running");
        ProcessPriorityClass original;
        using (var worker = Process.GetProcessById(pid))
            original = worker.PriorityClass;
        try
        {
            Check(engine.SetBackgroundPriority(true), "background priority must be accepted");
            using (var worker = Process.GetProcessById(pid))
                Equal(ProcessPriorityClass.BelowNormal, worker.PriorityClass,
                    "the worker process must be lowered to BelowNormal");
            Check(engine.SetBackgroundPriority(false), "foreground priority must be accepted");
            using (var worker = Process.GetProcessById(pid))
                Equal(original, worker.PriorityClass,
                    "the worker process must return to its original priority class");
        }
        finally
        {
            engine.SetBackgroundPriority(false);
        }
    }

    private static void WorkerCrashResetsArchiveSessionAndRecovers()
    {
        var root = CreateTestRoot("worker-crash-session");
        try
        {
            using var engine = (HelloZip.Core.Worker.WorkerEngine)ArchiveEngineFactory.CreateDefault();
            var input = Path.Combine(root, "crash-payload.bin");
            var bytes = new byte[64 * 1024 * 1024];
            new Random(20261228).NextBytes(bytes);
            File.WriteAllBytes(input, bytes);
            var archive = Path.Combine(root, "crash-session.zip");
            engine.CreateArchive([input], archive, "zip", new CreateArchiveOptions { Options = "level=0;threads=1" });
            var originalPid = engine.WorkerProcessId;
            Check(originalPid > 0, "worker process id should be available before the kill");

            var controller = new ArchiveSessionController();
            var errors = new List<(string Message, string Title)>();
            var prompts = new List<(string Title, string Message)>();
            var recorded = new List<string>();
            var callbacks = CreateOpenCallbacks(errors, prompts, recorded);
            var opened = controller.OpenArchive(engine, archive, null, false, false, callbacks);
            Check(opened.Success && controller.Mode == ArchiveViewMode.Archive,
                "controller should open the archive on the live worker: " + string.Join(" | ", errors.Select(e => e.Message)));
            var session = controller.Archive!;
            var destination = Path.Combine(root, "crash-out");
            using var control = new ArchiveControl();

            // Kill the worker while an hz-ext-*.tmp staging file is actively open: the temp file
            // is armed delete-on-close at creation, so only the kernel closing the dead worker's
            // handle removes it (a normal error path never runs after a hard kill).
            var stagedTemp = (string?)null;
            using var tempSeen = new ManualResetEventSlim(false);
            using var tempWatcher = new FileSystemWatcher(root, "hz-ext-*.tmp")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            tempWatcher.Created += (_, e) =>
            {
                if (Path.GetFileName(e.FullPath).StartsWith("hz-ext-", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.CompareExchange(ref stagedTemp, e.FullPath, null);
                    tempSeen.Set();
                }
            };
            var extractTask = Task.Run(() => session.Extract(destination, new ExtractOptions { Control = control }));
            var tempDeadline = DateTime.UtcNow.AddSeconds(15);
            while (!tempSeen.IsSet && !extractTask.IsCompleted && DateTime.UtcNow < tempDeadline)
            {
                if (Directory.Exists(destination))
                {
                    var found = Directory.EnumerateFiles(destination, "hz-ext-*.tmp").FirstOrDefault();
                    if (found is not null)
                    {
                        Interlocked.CompareExchange(ref stagedTemp, found, null);
                        tempSeen.Set();
                        break;
                    }
                }
                Thread.Sleep(1);
            }
            var observedTemp = stagedTemp;
            Check(observedTemp is not null && File.Exists(observedTemp),
                "worker extraction should create a live hz-ext-*.tmp staging file before the kill");
            Check(!extractTask.IsCompleted,
                "worker extraction should still be running while hz-ext-*.tmp exists");
            using (var process = Process.GetProcessById(originalPid))
            {
                process.Kill();
                Check(process.WaitForExit(5000), "test should be able to kill the worker process");
            }
            var completed = Task.WhenAny(extractTask, Task.Delay(15000)).GetAwaiter().GetResult();
            Check(completed == extractTask, "pending extraction must fail promptly after the worker kill");
            Exception? crash = null;
            try { extractTask.GetAwaiter().GetResult(); }
            catch (Exception exception) { crash = exception; }
            Check(crash is HelloZipException, $"killed worker must surface as HelloZipException, got {crash?.GetType().Name ?? "success"}");
            Check(crash!.Message.Contains("工作进程", StringComparison.Ordinal) ||
                  crash.Message.Contains("异常退出", StringComparison.Ordinal) ||
                  crash.Message.Contains("worker", StringComparison.OrdinalIgnoreCase),
                "crash error should explicitly identify the worker failure: " + crash.Message);
            var tempDeleteDeadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < tempDeleteDeadline && observedTemp is not null && File.Exists(observedTemp))
                Thread.Sleep(20);
            Check(observedTemp is not null && !File.Exists(observedTemp),
                "kernel delete-on-close must remove the killed worker's hz-ext-*.tmp");

            // The old session belongs to the dead worker generation: its next operation reports an
            // explicit stale-session error instead of hanging or using cached entries as if valid.
            HelloZipException? stale = null;
            try { session.Test(); }
            catch (HelloZipException exception) { stale = exception; }
            Check(stale is not null &&
                  (stale.Message.Contains("归档会话已失效", StringComparison.Ordinal) ||
                   stale.Message.Contains("no longer valid", StringComparison.OrdinalIgnoreCase) ||
                   stale.Message.Contains("重启", StringComparison.Ordinal)),
                "stale archive session should report a clear reopen error: " + (stale?.Message ?? "<no error>"));
            Check(controller.Mode == ArchiveViewMode.Archive && controller.ArchiveEntries.Count > 0,
                "controller keeps the last visible state until it is explicitly reset");
            foreach (var pattern in new[] { ".hz-tmp-*", ".hz-lock-*", ".hz-vol-*", "hz-ext-*.tmp" })
            {
                Check(!Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories).Any(),
                    $"worker crash must leave no staging residue '{pattern}'");
            }

            controller.Reset();
            Check(controller.Mode == ArchiveViewMode.FileSystem && controller.Archive is null &&
                  controller.ArchiveEntries.Count == 0 && controller.ArchivePath.Length == 0 &&
                  controller.ArchivePassword.Length == 0 && controller.ArchivePrefix.Length == 0,
                "ArchiveSessionController.Reset must restore a consistent file-system state");
            Check(engine.GetFormats().Count > 0, "the same host engine should lazily restart a fresh worker");
            var newPid = engine.WorkerProcessId;
            Check(newPid > 0 && newPid != originalPid && engine.WorkerRestartCount >= 1,
                "a fresh worker process and restart counter should be visible after recovery");
            errors.Clear();
            var reopened = controller.OpenArchive(engine, archive, null, false, false, callbacks);
            Check(reopened.Success && controller.Mode == ArchiveViewMode.Archive,
                "reopening the archive on the recovered worker should succeed: " + string.Join(" | ", errors.Select(e => e.Message)));
            controller.Archive!.Test();
            var recoveredOut = Path.Combine(root, "recovered-out");
            controller.Archive.Extract(recoveredOut);
            Equal(bytes.Length, new FileInfo(Path.Combine(recoveredOut, "crash-payload.bin")).Length,
                "recovered worker extraction should write the full payload");
            controller.Reset();
        }
        finally
        {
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

    private static void ArchitectureLayersAndProtocolBoundaries()
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        static bool IsBuildOutput(string path) =>
            path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

        // Compile-time dependency direction: Core stays a UI-free leaf; Worker/CLI only see Core;
        // the WPF app is the only layer that references WPF.
        var coreProject = Read("src", "HelloZip.Core", "HelloZip.Core.csproj");
        Check(!coreProject.Contains("UseWPF", StringComparison.Ordinal) &&
              !coreProject.Contains("UseWindowsForms", StringComparison.Ordinal) &&
              !coreProject.Contains("<ProjectReference", StringComparison.Ordinal),
            "HelloZip.Core must stay a UI-free leaf project with no project references");
        foreach (var project in new[] { "HelloZip.Worker", "HelloZip.Cli" })
        {
            var text = Read("src", project, project + ".csproj");
            Check(!text.Contains("UseWPF", StringComparison.Ordinal) &&
                  !text.Contains("UseWindowsForms", StringComparison.Ordinal),
                project + " must not enable WPF or Windows Forms");
            Check(text.Contains(@"..\HelloZip.Core\HelloZip.Core.csproj", StringComparison.Ordinal) &&
                  !text.Contains(@"..\HelloZip\HelloZip.csproj", StringComparison.Ordinal),
                project + " must reference HelloZip.Core and never the WPF app project");
        }
        var appProject = Read("src", "HelloZip", "HelloZip.csproj");
        Check(appProject.Contains("<UseWPF>true</UseWPF>", StringComparison.Ordinal) &&
              appProject.Contains(@"..\HelloZip.Core\HelloZip.Core.csproj", StringComparison.Ordinal),
            "HelloZip must be the WPF layer over HelloZip.Core");

        // Source boundaries: production layers never bypass the isolated worker or the engine ABI.
        var protocolUsers = new HashSet<string>(StringComparer.Ordinal);
        var frameStreamUsers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in new[] { "HelloZip", "HelloZip.Cli", "HelloZip.Worker", "HelloZip.Core" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildOutput(file))
                    continue;
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                var name = Path.GetFileName(file);
                var text = File.ReadAllText(file);
                if (text.Contains("WorkerProtocol.", StringComparison.Ordinal))
                    protocolUsers.Add(relative);
                if (text.Contains("JsonFrameStream", StringComparison.Ordinal))
                    frameStreamUsers.Add(relative);
                if (project == "HelloZip.Core")
                    continue;
                Check(!text.Contains("InProcessEngine", StringComparison.Ordinal) &&
                      !text.Contains("InProcessArchiveSession", StringComparison.Ordinal),
                    name + " must use the isolated worker engine, not the in-process engine");
                Check(!text.Contains("NativeMethods.", StringComparison.Ordinal),
                    name + " must not call the engine P/Invoke surface outside HelloZip.Core");
            }
        }
        Check(protocolUsers.Count > 0 && protocolUsers.All(path =>
                path.StartsWith("src/HelloZip.Core/Worker/", StringComparison.Ordinal) ||
                path.StartsWith("src/HelloZip.Worker/", StringComparison.Ordinal)),
            "WorkerProtocol may only be used from the host/worker protocol layer");
        var expectedFrameStreamUsers = new HashSet<string>(StringComparer.Ordinal)
        {
            "src/HelloZip.Core/Worker/WorkerConnection.cs",
            "src/HelloZip.Core/Worker/WorkerProtocol.cs",
            "src/HelloZip.Worker/WorkerServer.cs",
        };
        Check(frameStreamUsers.SetEquals(expectedFrameStreamUsers),
            "JsonFrameStream must stay encapsulated in WorkerConnection/WorkerProtocol/WorkerServer");
    }

    private static void CoreAndWorkerStringsUseCoreText()
    {
        var root = FindRepoRoot();
        static bool IsBuildOutput(string path) =>
            path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
        // These two files intentionally hold paired Chinese/English display data (context-menu labels
        // and native locale names), not hard-coded single-language user messages.
        var exempt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "src/HelloZip.Core/Settings/HelloZipSettings.cs",
            "src/HelloZip.Core/Utilities/ReswLocalizationStore.cs",
        };
        var offenders = new List<string>();
        foreach (var project in new[] { "HelloZip.Core", "HelloZip.Worker" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildOutput(file))
                    continue;
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (exempt.Contains(relative))
                    continue;
                ScanCjkStringLiterals(File.ReadAllText(file), relative, offenders);
            }
        }
        Check(offenders.Count == 0,
            "Core/Worker Chinese string literals must be wrapped in CoreText.L/CoreText.F:\n" + string.Join("\n", offenders.Take(20)));
    }

    /// <summary>
    /// Minimal C# lexer for the bilingual-source contract: skips comments/char literals, reads
    /// string literals (regular, verbatim and interpolated) and flags any string containing CJK
    /// characters unless its enclosing call is CoreText.L(...) or CoreText.F(...).
    /// </summary>
    private static void ScanCjkStringLiterals(string text, string file, List<string> offenders)
    {
        static bool HasCjk(string value) => value.Any(c =>
            (c >= '\u4e00' && c <= '\u9fff') || (c >= '\u3400' && c <= '\u4dbf'));
        var callStack = new Stack<bool>();
        var line = 1;
        var i = 0;
        var lastToken = string.Empty;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                {
                    if (text[i] == '\n') line++;
                    i++;
                }
                i = Math.Min(text.Length, i + 2);
                continue;
            }
            if (c == '\'')
            {
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == '\'') { i++; break; }
                    if (text[i] == '\n') break;
                    i++;
                }
                lastToken = string.Empty;
                continue;
            }
            var isStringStart = c == '"' ||
                ((c == '$' || c == '@') && i + 1 < text.Length && text[i + 1] == '"') ||
                ((c == '$' || c == '@') && i + 2 < text.Length && (text[i + 1] == '$' || text[i + 1] == '@') && text[i + 2] == '"');
            if (isStringStart)
            {
                var startLine = line;
                var verbatim = false;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '@') verbatim = true;
                    i++;
                }
                if (i >= text.Length)
                    break;
                i++;
                var literal = new System.Text.StringBuilder();
                var braceDepth = 0;
                while (i < text.Length)
                {
                    var ch = text[i];
                    if (ch == '\n') line++;
                    if (!verbatim && ch == '\\' && i + 1 < text.Length)
                    {
                        literal.Append(text[i + 1]);
                        i += 2;
                        continue;
                    }
                    if (verbatim && ch == '"' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        literal.Append('"');
                        i += 2;
                        continue;
                    }
                    if (ch == '{')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '{')
                        {
                            i += 2;
                            continue;
                        }
                        braceDepth++;
                        i++;
                        continue;
                    }
                    if (ch == '}' && braceDepth > 0)
                    {
                        braceDepth--;
                        i++;
                        continue;
                    }
                    if (ch == '"' && braceDepth > 0)
                    {
                        // Nested string literal inside an interpolation expression: skip it.
                        i++;
                        while (i < text.Length)
                        {
                            if (text[i] == '\\') { i += 2; continue; }
                            if (text[i] == '"') { i++; break; }
                            i++;
                        }
                        continue;
                    }
                    if (ch == '"')
                    {
                        i++;
                        break;
                    }
                    literal.Append(ch);
                    i++;
                }
                var value = literal.ToString();
                if (HasCjk(value) && (callStack.Count == 0 || !callStack.Peek()))
                    offenders.Add($"{file}:{startLine}: \"{value}\"");
                lastToken = string.Empty;
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '.'))
                    i++;
                lastToken = text[start..i];
                continue;
            }
            if (c == '(')
            {
                callStack.Push(lastToken is "CoreText.L" or "CoreText.F");
                lastToken = string.Empty;
                i++;
                continue;
            }
            if (c == ')')
            {
                if (callStack.Count > 0)
                    callStack.Pop();
                lastToken = string.Empty;
                i++;
                continue;
            }
            lastToken = string.Empty;
            i++;
        }
    }

    private static void AbiAndBackendPinsStayInSync()
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));

        // The managed wrapper's ABI constant and the C header must agree; the header is what the
        // native engine implements, so a mismatch would only surface as a runtime failure.
        var header = Read("src", "HelloZip.Engine", "include", "hello_zip_engine.h");
        var abiMatch = System.Text.RegularExpressions.Regex.Match(header, @"#define\s+HZ_ABI_VERSION\s+(\d+)u");
        Check(abiMatch.Success, "hello_zip_engine.h must define HZ_ABI_VERSION");
        Equal(Engine.SupportedAbiVersion.ToString(CultureInfo.InvariantCulture), abiMatch.Groups[1].Value,
            "Engine.SupportedAbiVersion must match HZ_ABI_VERSION");

        // The official backend pin is intentionally duplicated (native loader, diagnostics, packaging
        // and verification scripts, notices). The codec plugin (HelloZip.Codecs.dll) is self-built.
        var official = DiagnosticsReport.PinnedOfficialBackendSha256;
        Equal("(self-built)", DiagnosticsReport.PinnedZsBackendSha256,
            "the plugin slot must be marked self-built instead of a legacy ZS hash");
        Equal(official, DiagnosticsReport.ComputeSha256(Path.Combine(root, "native", "x64", "7z-official.dll")),
            "the pinned official hash must match native/x64/7z-official.dll");

        var loader = Read("src", "HelloZip.Engine", "src", "engine_loader.cpp");
        static string CppDigest(string source, string symbol)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                source, symbol + @"\s*=\s*\{(?<bytes>[^}]*)\}",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            Check(match.Success, symbol + " must be defined in engine_loader.cpp");
            var bytes = System.Text.RegularExpressions.Regex.Matches(match.Groups["bytes"].Value, @"0x([0-9a-fA-F]{2})");
            Equal(32, bytes.Count, symbol + " must pin exactly 32 bytes");
            return string.Concat(bytes.Select(m => m.Groups[1].Value)).ToLowerInvariant();
        }
        Equal(official, CppDigest(loader, "kExpectedOfficialSha256"), "the native loader must pin the same official hash as diagnostics");

        foreach (var script in new[] { "Verify-HelloZip.ps1", "Package-HelloZip.ps1" })
        {
            var text = Read("tools", script);
            Check(text.Contains(official, StringComparison.Ordinal),
                script + " must pin the official backend hash");
        }
        var notices = Read("THIRD_PARTY_NOTICES.md");
        Check(notices.Contains(official, StringComparison.Ordinal),
            "THIRD_PARTY_NOTICES.md must list the pinned official backend hash");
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
                         "rename", "newfolder", "copy", "cut", "paste", "hash", "properties", "encoding",
                         "openas", "split", "combine", "shortcuts",
                     })
            {
                Check(keys.Contains(required), "More menu must contain the '" + required + "' action");
                Check(window.MoreMenuItem(required) is not null, "More menu exposes item '" + required + "'");
            }
            Check(!keys.Contains("options") && window.MoreMenuItem("options") is null,
                "More menu must not duplicate the Settings entry with an options item");

            // The right-click visibility mask must not hide the More menu entries.
            session.Settings.ContextMenuMask = 0;
            var applyMenuMask = typeof(MainWindow).GetMethod("ApplyMenuMask", BindingFlags.NonPublic | BindingFlags.Instance)!;
            applyMenuMask.Invoke(window, null);
            var updateMenuStates = typeof(MainWindow).GetMethod("UpdateMenuStates", BindingFlags.NonPublic | BindingFlags.Instance)!;
            updateMenuStates.Invoke(window, null);
            foreach (var key in keys)
                Equal(Visibility.Visible, window.MoreMenuItem(key)!.Visibility, "More menu item '" + key + "' stays visible with a zero context mask");
            Check(window.MoreMenuItem("shortcuts")!.IsEnabled, "More/shortcuts is always enabled");
            Check(window.MoreMenuItem("split")!.IsEnabled, "More/split is enabled while browsing the file system");
            Check(window.MoreMenuItem("combine")!.IsEnabled, "More/combine is enabled while browsing the file system");
            Check(!window.MoreMenuItem("rename")!.IsEnabled, "More/rename is disabled without a selection");
            Check(!window.MoreMenuItem("copy")!.IsEnabled, "More/copy is disabled without a selection");
            Check(!window.MoreMenuItem("hash")!.IsEnabled, "More/hash is disabled without a selection");
            Check(!window.MoreMenuItem("properties")!.IsEnabled, "More/properties is disabled without a selection");
            Check(!window.MoreMenuItem("openas")!.IsEnabled, "More/openas is disabled without a selected file");

            // A2: the advanced dialog lists every handler (including opt-in PE) and returns the choice.
            var openAsDialog = new OpenAsArchiveWindow(
            [
                new FormatInfo(0, "PE", "exe dll sys", false, 0),
                new FormatInfo(1, "7z", "7z", true, 0x80000000u),
            ]);
            try
            {
                var choices = openAsDialog.FormatCombo.ItemsSource.Cast<OpenAsArchiveWindow.Choice>().ToArray();
                Equal(2, choices.Length, "OpenAs dialog should list every provided handler");
                Equal("7z", choices[0].Name, "OpenAs dialog sorts handlers by name");
                Check(choices.Any(choice => choice.Name == "PE"), "OpenAs dialog must include opt-in PE");
                openAsDialog.FormatCombo.SelectedIndex = 1;
                Equal("PE", openAsDialog.SelectedFormat, "OpenAs dialog returns the selected handler");
            }
            finally
            {
                try { openAsDialog.Close(); } catch { }
            }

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

    private static void ZipEncodingGuiIntegrationContracts()
    {
        EnsureWpfApplication();
        var options = ZipEncodingUi.CreateOptions();
        Equal(8, options.Count, "encoding menu/extract presets count");
        Check(options.Select(o => o.CodePage).SequenceEqual(new uint[] { 0, 65001, 936, 932, 950, 949, 437, 1252 }),
            "encoding option order must be Auto, UTF-8, GBK, Shift-JIS, Big5, EUC-KR, CP437, Windows-1252");
        Check(options.All(o => !string.IsNullOrWhiteSpace(o.Label) && o.Label == ZipEncodingUi.LabelFor(o.CodePage)),
            "encoding labels are localized and consistent");

        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ErrorSink = (_, _) => { };
        MessageDialog.ConfirmSink = (_, _) => false;
        var root = CreateTestRoot("zip-encoding-gui");
        using var session = new AppSession(new InMemoryRegistryBackend());
        session.Settings.SuppressExtractCompletePrompt = true;
        var engine = new FakeArchiveEngine
        {
            OpenHandler = (path, _) => new FakeArchiveSession
            {
                FormatName = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "7z",
                Entries =
                [
                    new EntryInfo(0, "folder/中文.txt", false, false, 32, 1, true, 4, 4, 133000000000000000),
                ],
            },
        };
        var window = new MainWindow(session, AppOptions.Parse([]), engine)
        {
            TestUiMode = true,
            CompletionDialogOverride = _ => false,
        };
        try
        {
            // G2: More menu hosts the encoding submenu with eight targeted presets.
            var encodingItem = window.MoreMenuItem("encoding") as MenuItem;
            Check(encodingItem is not null, "More menu exposes the encoding submenu");
            Equal(8, encodingItem!.Items.Count, "encoding submenu has eight presets");
            var subItems = encodingItem.Items.Cast<MenuItem>().ToArray();
            Check(subItems.Select(i => (uint)i.Tag).SequenceEqual(options.Select(o => o.CodePage)),
                "encoding submenu tags follow the catalog order");
            foreach (var item in subItems)
                Equal(ZipEncodingUi.LabelFor((uint)item.Tag), (string)item.Header, "encoding submenu label matches catalog");

            // G3/G5: opening and menu-driven reopen pass codePage and preserve prefix.
            var zipPath = Path.Combine(root, "legacy.zip");
            File.WriteAllText(zipPath, "placeholder");
            var open = window.OpenArchiveWithPromptAsync(zipPath, null, promptOnFailure: false, preservePrefix: true, suppressHistoryRecord: true, codePage: 936);
            PumpUntil(open);
            Check(open.GetAwaiter().GetResult(), "zip archive opens with an explicit code page");
            Equal(936u, engine.CodePagesSeen.Last(), "G3 archive open forwards codePage=936 to the engine");
            var controller = ControllerOf(window);
            Equal(936u, controller.ArchiveCodePage, "G3 committed session stores codePage 936");
            Equal(ArchiveViewMode.Archive, controller.Mode, "G3 archive mode active");
            controller.ArchivePrefix = "folder";
            var reopen = (Task)typeof(MainWindow)
                .GetMethod("ReopenCurrentArchiveWithEncodingAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [932u])!;
            PumpUntil(reopen);
            reopen.GetAwaiter().GetResult();
            Equal(932u, engine.CodePagesSeen.Last(), "G3 encoding reopen forwards the chosen code page");
            Equal(932u, controller.ArchiveCodePage, "G3 reopened session commits codePage 932");
            Equal("folder/", controller.ArchivePrefix, "G5 reopen preserves the current archive prefix");

            // G4: a non-ZIP reopen failure leaves the existing session untouched and disables the menu.
            var sevenPath = Path.Combine(root, "plain.7z");
            File.WriteAllText(sevenPath, "placeholder");
            var open7z = window.OpenArchiveWithPromptAsync(sevenPath, null, promptOnFailure: false, preservePrefix: false, suppressHistoryRecord: true, codePage: 0);
            PumpUntil(open7z);
            Check(open7z.GetAwaiter().GetResult(), "7z archive opens normally");
            Equal(0u, controller.ArchiveCodePage, "7z session uses automatic code page");
            engine.OpenWithCodePageHandler = (path, _, cp) =>
            {
                if (path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) && cp != 0)
                    throw new HelloZipException("Specifying a file name encoding is supported only for ZIP archives.", unchecked((int)0x80004001), "zip only");
                return new FakeArchiveSession { FormatName = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "7z" };
            };
            var failedReopen = (Task)typeof(MainWindow)
                .GetMethod("ReopenCurrentArchiveWithEncodingAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [936u])!;
            PumpUntil(failedReopen);
            failedReopen.GetAwaiter().GetResult();
            Equal(0u, controller.ArchiveCodePage, "G4 failed non-ZIP reopen keeps codePage=0");
            Equal(ArchiveViewMode.Archive, controller.Mode, "G4 failed reopen keeps archive mode");
            Equal(sevenPath, controller.ArchivePath, "G4 failed reopen keeps the original archive path");
            typeof(MainWindow).GetMethod("UpdateMenuStates", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Check(!encodingItem.IsEnabled, "G4 encoding submenu is disabled for non-ZIP archives");

            // G7: extraction request inherits the current session code page.
            engine.OpenWithCodePageHandler = null;
            engine.OpenHandler = (path, _) => new FakeArchiveSession
            {
                FormatName = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "7z",
                Entries = [new EntryInfo(0, "folder/中文.txt", false, false, 32, 1, true, 4, 4, 133000000000000000)],
            };
            var zipOpen2 = window.OpenArchiveWithPromptAsync(zipPath, null, promptOnFailure: false, preservePrefix: false, suppressHistoryRecord: true, codePage: 936);
            PumpUntil(zipOpen2);
            Check(zipOpen2.GetAwaiter().GetResult(), "zip reopens for extraction codePage test");
            var outDir = Path.Combine(root, "out");
            var extract = window.ExecuteExtractAsync(new ExtractRequest(
                zipPath, null, outDir, false, ExtractOverwriteMode.Rename, null, OpenFolderAfter: false, CodePage: 936));
            PumpUntil(extract);
            Check(extract.GetAwaiter().GetResult(), "G7 extraction with inherited code page succeeds");
            Equal(936u, engine.CodePagesSeen.Last(), "G7 ExecuteExtractAsync forwards request.CodePage to the engine");

            // G6/G9: ExtractWindow shows all eight presets, defaults to the session code page,
            // hides the row for non-ZIP archives, and records the selected value.
            var extractWindow = new ExtractWindow(null, session, zipPath, null, false, null, 936, true);
            try
            {
                Equal(Visibility.Visible, extractWindow.EncodingRow.Visibility, "G6 ZIP extract window shows the encoding row");
                Equal(8, extractWindow.EncodingCombo.Items.Count, "G6 encoding combo has all presets");
                var selected = (Choice)extractWindow.EncodingCombo.SelectedItem;
                Equal("936", selected.Value, "G6 extract window preselects the current session code page");
                extractWindow.EncodingCombo.SelectedIndex = 4; // Big5 950
                extractWindow.DestinationBox.Text = Path.Combine(root, "extract-request-out");
                try
                {
                    typeof(ExtractWindow).GetMethod("Extract_Click", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(extractWindow, [null!, new RoutedEventArgs()]);
                }
                catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException)
                {
                    // Request is assigned before DialogResult; a non-shown window rejects DialogResult.
                }
                Equal(950u, extractWindow.Request!.CodePage, "G6 ExtractRequest captures the chosen code page");
            }
            finally
            {
                try { extractWindow.Close(); } catch { }
            }
            var nonZipExtractWindow = new ExtractWindow(null, session, sevenPath, null, false, null, 0, false);
            try
            {
                Equal(Visibility.Collapsed, nonZipExtractWindow.EncodingRow.Visibility,
                    "G6 non-ZIP extract window hides the encoding row");
                var defaultRequest = new ExtractRequest(zipPath, null, outDir, false, ExtractOverwriteMode.Rename, null, false);
                Equal(0u, defaultRequest.CodePage, "G9 ExtractRequest.CodePage defaults to auto 0");
            }
            finally
            {
                try { nonZipExtractWindow.Close(); } catch { }
            }

            // G8: write-protection and wiring source guard.
            var repo = FindRepoRoot();
            var commands = File.ReadAllText(Path.Combine(repo, "src", "HelloZip", "MainWindow.Commands.cs"));
            Check(commands.Contains("Cmd.MutateLegacyEncodingUnsupported", StringComparison.Ordinal) &&
                  commands.Split("ArchiveCodePage != 0").Length - 1 >= 4,
                "G8 create-append, delete, rename and inline rename are guarded for custom-encoding sessions");
            Check(commands.Contains("OpenArchive(request.ArchivePath, passwordProvider, request.CodePage)", StringComparison.Ordinal),
                "G8 extraction forwards request.CodePage");
            var xaml = File.ReadAllText(Path.Combine(repo, "src", "HelloZip", "Windows", "ExtractWindow.xaml"));
            Check(xaml.Contains("x:Name=\"EncodingCombo\"", StringComparison.Ordinal) &&
                  xaml.Contains("{DynamicResource Loc.Extract.EncodingLabel}", StringComparison.Ordinal),
                "G8 ExtractWindow has the localized encoding combo");
            var mainSource = File.ReadAllText(Path.Combine(repo, "src", "HelloZip", "MainWindow.xaml.cs"));
            var edgeSource = File.ReadAllText(Path.Combine(repo, "src", "HelloZip", "MainWindow.EdgeFeatures.cs"));
            Check(mainSource.Contains("choice.Click += EncodingMenuItem_Click;", StringComparison.Ordinal) &&
                  mainSource.Contains("ReopenCurrentArchiveWithEncodingAsync(codePage)", StringComparison.Ordinal) &&
                  mainSource.Contains("_moreEncodingMenuItem", StringComparison.Ordinal),
                "G8 More menu encoding handlers are wired");
            Check(edgeSource.Contains("engine.OpenArchive(archivePath, pwdProvider, codePage)", StringComparison.Ordinal) &&
                  edgeSource.Contains("engine.OpenArchive(archivePath, passwordProvider, codePage)", StringComparison.Ordinal),
                "G8 drag-out and tool materialization inherit the session code page");
            Check(commands.Split("SelectCodePageForReopenAfterRewrite(").Length - 1 == 2 &&
                  commands.Contains("OpenArchiveWithPromptAsync(request.OutputArchivePath, reopenPassword, promptOnFailure: false, codePage: reopenCodePage)", StringComparison.Ordinal) &&
                  commands.Contains("OpenArchiveWithPromptAsync(_sessionController.ArchivePath, reopenPassword, promptOnFailure: false, codePage: reopenCodePage)", StringComparison.Ordinal),
                "G8 rewrite reopen uses automatic encoding only after a successful overwrite (single and individual)");
            var menuTheme = File.ReadAllText(Path.Combine(repo, "src", "HelloZip", "Themes", "Theme.xaml"));
            Check(menuTheme.Contains("x:Name=\"PART_Popup\"", StringComparison.Ordinal) &&
                  menuTheme.Contains("IsSubmenuOpen", StringComparison.Ordinal) &&
                  menuTheme.Contains("TargetName=\"SubmenuArrow\"", StringComparison.Ordinal),
                "G8 MenuItem template keeps the submenu popup so Reopen with Encoding is reachable");

            // A2: the advanced open path forwards an explicit handler through the GUI controller.
            var forcedPath = Path.Combine(root, "forced.bin");
            File.WriteAllText(forcedPath, "placeholder");
            var forcedOpen = window.OpenArchiveWithPromptAsync(
                forcedPath, null, promptOnFailure: false, suppressHistoryRecord: true, formatName: "PE");
            PumpUntil(forcedOpen);
            Check(forcedOpen.GetAwaiter().GetResult(), "GUI explicit format open succeeds");
            Equal("PE", engine.FormatsSeen.Last(), "GUI explicit format forwards the selected handler to the engine");
        }
        finally
        {
            window.Close();
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void MainWindowToolbarStructureContract()
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        var xaml = Read("src", "HelloZip", "MainWindow.xaml");
        var theme = Read("src", "HelloZip", "Themes", "Theme.xaml");

        Check(theme.Contains("<Style x:Key=\"ToolbarLabelButtonStyle\" TargetType=\"Button\" BasedOn=\"{StaticResource ToolbarButtonStyle}\">",
                StringComparison.Ordinal),
            "Theme.xaml must define ToolbarLabelButtonStyle based on ToolbarButtonStyle");
        var labelStyle = System.Text.RegularExpressions.Regex.Match(
            theme, "<Style x:Key=\"ToolbarLabelButtonStyle\"[^>]*>(?<body>.*?)</Style>",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Check(labelStyle.Success && labelStyle.Groups["body"].Value.Contains("<Setter Property=\"Width\" Value=\"Auto\"", StringComparison.Ordinal),
            "ToolbarLabelButtonStyle must auto-size labeled toolbar buttons");

        var leftStart = xaml.IndexOf("<StackPanel Grid.Column=\"0\" Orientation=\"Horizontal\"", StringComparison.Ordinal);
        var rightStart = xaml.IndexOf("<StackPanel Grid.Column=\"2\" Orientation=\"Horizontal\"", StringComparison.Ordinal);
        Check(leftStart >= 0 && rightStart > leftStart, "toolbar must have left Grid.Column=0 and right Grid.Column=2 StackPanels");
        var rightEnd = xaml.IndexOf("</Grid>", rightStart, StringComparison.Ordinal);
        var left = xaml.Substring(leftStart, rightStart - leftStart);
        var right = xaml.Substring(rightStart, rightEnd - rightStart);

        foreach (var (name, tooltipKey) in new[]
                 {
                     ("AddButton", "Toolbar.Add"), ("ExtractButton", "Toolbar.Extract"),
                     ("TestButton", "Toolbar.Test"), ("DeleteButton", "Toolbar.Delete"),
                 })
        {
            var button = System.Text.RegularExpressions.Regex.Match(
                left, "<Button[^>]*x:Name=\"" + name + "\"[^>]*>", System.Text.RegularExpressions.RegexOptions.Singleline);
            Check(button.Success, name + " must be in the left toolbar group");
            Check(button.Value.Contains("Style=\"{StaticResource ToolbarLabelButtonStyle}\"", StringComparison.Ordinal),
                name + " must use ToolbarLabelButtonStyle");
            Check(!button.Value.Contains("Width=\"46\"", StringComparison.Ordinal),
                name + " must not override Width inline");
            Check(left.Contains("Text=\"{DynamicResource Loc." + tooltipKey + "}\"", StringComparison.Ordinal),
                name + " must show the localized " + tooltipKey + " label");
        }

        var badgeIndex = right.IndexOf("x:Name=\"ArchiveModeBadge\"", StringComparison.Ordinal);
        var optionsIndex = right.IndexOf("x:Name=\"OptionsButton\"", StringComparison.Ordinal);
        var moreIndex = right.IndexOf("x:Name=\"MoreButton\"", StringComparison.Ordinal);
        Check(badgeIndex >= 0 && optionsIndex > badgeIndex && moreIndex > optionsIndex,
            "right toolbar group must order ArchiveModeBadge, OptionsButton, MoreButton");
        Check(right.Contains("Text=\"&#xE713;\"", StringComparison.Ordinal),
            "OptionsButton must keep the gear icon");
        Check(right.Contains("{DynamicResource Loc.Toolbar.Options}", StringComparison.Ordinal),
            "OptionsButton must use the Settings label");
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
        // ContextMenu MinWidth must be a style setter (never hardcoded inside the ControlTemplate
        // Border), otherwise callers overriding MinWidth/MaxWidth get right-edge clipping.
        var contextMenuStyle = StyleBlock("ContextMenu");
        var contextMenuTemplate = contextMenuStyle.IndexOf("<ControlTemplate", StringComparison.Ordinal);
        Check(contextMenuTemplate > 0 &&
              contextMenuStyle[..contextMenuTemplate].Contains("Property=\"MinWidth\"", StringComparison.Ordinal) &&
              !contextMenuStyle[contextMenuTemplate..].Contains("MinWidth=", StringComparison.Ordinal),
            "ContextMenu MinWidth must live on the Style, never hardcoded inside the template Border");
        Check(contextMenuStyle.Contains("Margin=\"14,10,14,18\"", StringComparison.Ordinal),
            "ContextMenu inner Border reserves unclipped space for PopupShadowEffect");
        Check(contextMenuStyle.Contains("Property=\"HorizontalOffset\" Value=\"-14\"", StringComparison.Ordinal) &&
              contextMenuStyle.Contains("Property=\"VerticalOffset\" Value=\"-10\"", StringComparison.Ordinal),
            "ContextMenu style offsets compensate for its inner shadow margin");
        // Direct Popup children (ComboBox Popup / MenuItem PART_Popup) automatically compensate for
        // their Border.Margin in WPF; never double-subtract the shadow margin on those Popups.
        Check(theme.Contains("x:Name=\"Popup\"\r\n                               Placement=\"Bottom\"\r\n                               HorizontalOffset=\"0\"\r\n                               VerticalOffset=\"3\"", StringComparison.Ordinal) ||
              theme.Contains("x:Name=\"Popup\"\n                               Placement=\"Bottom\"\n                               HorizontalOffset=\"0\"\n                               VerticalOffset=\"3\"", StringComparison.Ordinal),
            "ComboBox popup uses HorizontalOffset=0, VerticalOffset=3 because WPF Popup already compensates for Border.Margin");
        Check(theme.Contains("<Border Margin=\"14,10,14,18\"", StringComparison.Ordinal),
            "ComboBox popup reserves unclipped shadow margin");
        Check(theme.Contains("x:Name=\"PART_Popup\"\r\n                               AllowsTransparency=\"True\"\r\n                               Focusable=\"False\"\r\n                               Placement=\"Right\"\r\n                               HorizontalOffset=\"2\"\r\n                               VerticalOffset=\"-5\"", StringComparison.Ordinal) ||
              theme.Contains("x:Name=\"PART_Popup\"\n                               AllowsTransparency=\"True\"\n                               Focusable=\"False\"\n                               Placement=\"Right\"\n                               HorizontalOffset=\"2\"\n                               VerticalOffset=\"-5\"", StringComparison.Ordinal),
            "MenuItem submenu popup does not double-subtract shadow margin");
        var createDropdownCode = Read("src", "HelloZip", "Windows", "CreateArchiveWindow.xaml.cs");
        Check(createDropdownCode.Contains("menu.HorizontalOffset = -14;", StringComparison.Ordinal) &&
              createDropdownCode.Contains("menu.VerticalOffset = -7;", StringComparison.Ordinal) &&
              createDropdownCode.Contains("var outerWidth = PasswordComboBorder.ActualWidth + 28;", StringComparison.Ordinal),
            "CreateArchiveWindow password dropdown matches ContextMenu margin/offset and avoids right-edge clipping");
        var extractDropdownCode = Read("src", "HelloZip", "Windows", "ExtractWindow.xaml.cs");
        Check(extractDropdownCode.Contains("menu.PlacementTarget = PasswordInputContainer;", StringComparison.Ordinal) &&
              extractDropdownCode.Contains("menu.HorizontalOffset = -14;", StringComparison.Ordinal) &&
              extractDropdownCode.Contains("menu.VerticalOffset = -7;", StringComparison.Ordinal) &&
              extractDropdownCode.Contains("var outerWidth = PasswordInputContainer.ActualWidth + 28;", StringComparison.Ordinal),
            "ExtractWindow password dropdown anchors to PasswordInputContainer and aligns consistently");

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

        // The create dialog intentionally has no confirm-password field: masked input is the default,
        // the explicit "show password" option covers typo checking, and password-book values are loaded
        // directly. Keep this contract enforced so the extra field/validation is never reintroduced.
        var createXaml = Read("src", "HelloZip", "Windows", "CreateArchiveWindow.xaml");
        var createCode = Read("src", "HelloZip", "Windows", "CreateArchiveWindow.xaml.cs");
        Check(!createXaml.Contains("ConfirmPassword", StringComparison.Ordinal) &&
              !createXaml.Contains("再次输入密码", StringComparison.Ordinal) &&
              !createXaml.Contains("确认密码", StringComparison.Ordinal),
            "CreateArchiveWindow.xaml must not contain a confirm-password field");
        Check(!createCode.Contains("ConfirmPassword", StringComparison.Ordinal) &&
              !createCode.Contains("Create.PasswordMismatch", StringComparison.Ordinal) &&
              !createCode.Contains("Create.ConfirmPassword", StringComparison.Ordinal),
            "CreateArchiveWindow code must not contain confirm-password validation or resources");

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
            Check(!resw.Contains("name=\"Create.ConfirmPassword\"", StringComparison.Ordinal) &&
                  !resw.Contains("name=\"Create.PasswordMismatch\"", StringComparison.Ordinal),
                locale + " resw must not define retired confirm-password resources");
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

    private static void CodeFallbackTextsMatchZhHans()
    {
        var root = FindRepoRoot();
        var service = new LocalizationService();
        var zh = service.GetBareEntries("zh-Hans");
        var en = service.GetBareEntries("en");
        Check(!zh.ContainsKey("Common.InvalidChars") && !en.ContainsKey("Common.InvalidChars"),
            "retired Common.InvalidChars must stay removed from both resw files");
        var sourceRoot = Path.Combine(root, "src", "HelloZip");
        var callPattern = new System.Text.RegularExpressions.Regex(
            "LocalizationService\\.[TF]\\(\\s*\"([A-Za-z0-9_.]+)\"\\s*,\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
        var parsed = 0;
        var mismatches = new List<string>();
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            var text = File.ReadAllText(file);
            foreach (System.Text.RegularExpressions.Match match in callPattern.Matches(text))
            {
                var key = match.Groups[1].Value;
                var fallback = System.Text.RegularExpressions.Regex.Unescape(match.Groups[2].Value);
                if (!zh.TryGetValue(key, out var expected))
                    continue;
                parsed++;
                if (!string.Equals(fallback, expected, StringComparison.Ordinal))
                    mismatches.Add($"{Path.GetFileName(file)}:{key}: '{fallback}' != '{expected}'");
            }
        }
        Check(parsed > 400, $"fallback scan should cover the expected calls (found {parsed})");
        Check(mismatches.Count == 0,
            "code fallbacks must match zh-Hans resources: " + string.Join(" | ", mismatches));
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
        Equal(report, DiagnosticsService.BuildReportAsync(session).GetAwaiter().GetResult(),
            "BuildReportAsync must produce output byte-identical to the synchronous BuildReport");
        var version = typeof(AppSession).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        Check(report.Contains("HelloZip diagnostics", StringComparison.Ordinal), "report has a header");
        Check(report.Contains("version=" + version, StringComparison.Ordinal), "report includes the app version");
        Check(report.Contains("abi=3", StringComparison.Ordinal), "report includes the engine ABI");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var expectedZsPath = DiagnosticsReport.Redact(session.EnginePath, profile);
        var expectedOfficialPath = DiagnosticsReport.Redact(session.OfficialEnginePath, profile);
        Check(report.Contains("backend_zs_path=" + expectedZsPath, StringComparison.Ordinal), "report includes the redacted ZS backend path");
        Check(report.Contains("backend_official_path=" + expectedOfficialPath, StringComparison.Ordinal), "report includes the redacted official backend path");
        if (!string.IsNullOrEmpty(profile))
            Check(!report.Contains(profile, StringComparison.OrdinalIgnoreCase), "diagnostic paths do not expose the raw user profile");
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
            var dialogText = MessageDialog.DiagnosticsProvider!(CancellationToken.None).GetAwaiter().GetResult();
            Check(dialogText is not null && dialogText.Contains("HelloZip diagnostics", StringComparison.Ordinal),
                "error dialog diagnostics provider returns the report asynchronously");
            Equal(report, dialogText, "error dialog async diagnostics provider matches the synchronous report");
        }
        finally
        {
            window.Close();
            MessageDialog.DiagnosticsProvider = null;
            DiagnosticsService.ResetLastError();
        }
    }

    private static void ZonePropagationFailuresAbortTempOpenAndToolMaterialize()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ConfirmSink = (_, _) => true;
        var root = CreateTestRoot("zone-propagation-failure");
        try
        {
            // Pure post-Extract guard: zero failures is a no-op; N failures produce a clear IOException.
            MainWindow.ThrowIfZonePropagationFailed(0);
            var thrown = false;
            try
            {
                MainWindow.ThrowIfZonePropagationFailed(2);
            }
            catch (IOException exception)
            {
                thrown = exception.Message == LocalizationService.F(
                    "Zone.PropagationFailed",
                    "有 {0} 个已解压文件未能写入来源区域标记（Zone.Identifier），操作已中止。", 2);
            }
            Check(thrown, "the post-Extract guard throws the localized IOException with the failure count");

            // All three synchronous FileCommitted call sites record the Propagate result and check
            // the counter after Extract returns (drag-out + tool materialize in EdgeFeatures, temp
            // open-entry in Commands). Normal extraction keeps its warning-only count.
            var edge = Read("src", "HelloZip", "MainWindow.EdgeFeatures.cs");
            var commands = Read("src", "HelloZip", "MainWindow.Commands.cs");
            Equal(2, System.Text.RegularExpressions.Regex.Matches(edge, @"Interlocked\.Add\(ref zoneFailures, failed\)").Count,
                "drag-out and MaterializeForTool both record Propagate failures");
            Equal(2, System.Text.RegularExpressions.Regex.Matches(commands, @"Interlocked\.Add\(ref zoneFailures, failed\)").Count,
                "normal extraction keeps its warning count and temp open-entry records failures too");
            Equal(2, System.Text.RegularExpressions.Regex.Matches(edge, @"ThrowIfZonePropagationFailed\(Volatile\.Read\(ref zoneFailures\)\)").Count,
                "drag-out and MaterializeForTool check the counter after Extract returns");
            Equal(1, System.Text.RegularExpressions.Regex.Matches(commands, @"ThrowIfZonePropagationFailed\(Volatile\.Read\(ref zoneFailures\)\)").Count,
                "temp open-entry checks the counter after Extract returns while normal extraction stays warning-only");

            // Headless flow with an archive carrying a Zone.Identifier stream. The fake engine's
            // Extract commits a real temp file and reports an invalid committed path so the
            // synchronous Propagate call fails; the post-Extract check must abort the operation.
            var archivePath = Path.Combine(root, "zoned.7z");
            File.WriteAllText(archivePath, "fake-archive", new UTF8Encoding(false));
            File.WriteAllText(archivePath + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", new UTF8Encoding(false));
            using var session = new AppSession(new InMemoryRegistryBackend());
            session.Settings.PropagateZoneId = 1;
            FakeArchiveSession NewSession() => new()
            {
                FormatName = "7z",
                Entries = [TestEntry(0, "secret.txt", size: 1)],
                ExtractHandler = (destination, options) =>
                {
                    Directory.CreateDirectory(destination);
                    var target = Path.Combine(destination, "secret.txt");
                    File.WriteAllText(target, "payload", new UTF8Encoding(false));
                    // An empty/invalid committed path makes ZoneIdPropagator.Propagate return 1
                    // while the extracted file itself exists.
                    options?.Callbacks?.FileCommitted?.Invoke(string.Empty);
                },
            };
            var engine = new FakeArchiveEngine { OpenHandler = (_, _) => NewSession() };
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                window.TestUiMode = true;
                var open = window.OpenArchiveWithPromptAsync(archivePath);
                PumpUntil(open);
                Check(open.GetAwaiter().GetResult(), "the test archive opens");
                window.SelectFileByName("secret.txt");
                object CurrentItem()
                {
                    var source = (System.Collections.IEnumerable)typeof(MainWindow)
                        .GetField("_viewItems", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                    return source.Cast<object>().First(item =>
                        (string)item.GetType().GetProperty("Name")!.GetValue(item)! == "secret.txt");
                }
                var expectedZoneError = LocalizationService.F(
                    "Zone.PropagationFailed",
                    "有 {0} 个已解压文件未能写入来源区域标记（Zone.Identifier），操作已中止。", 1);

                // 1) Open entry to a temp folder: must fail with the zone error and never continue.
                typeof(MainWindow).GetMethod("OpenArchiveEntryCore", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(window, [CurrentItem()]);
                Equal(1, errors.Count, "the temp open-entry reports the Zone.Identifier failure");
                Equal(expectedZoneError, errors[0].Message, "temp open-entry surfaces the localized post-Extract guard error");
                Equal(LocalizationService.T("Cmd.OpenEntryFailedTitle", "打开条目失败"), errors[0].Title,
                    "temp open-entry uses the open-failure title");
                errors.Clear();

                // 2) MaterializeForTool: same guard; returns null instead of giving an unmarked file to a tool.
                var materialized = typeof(MainWindow).GetMethod("MaterializeForTool", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(window, [CurrentItem()]);
                Check(materialized is null, "MaterializeForTool refuses an extracted file whose Zone.Identifier mark failed");
                Equal(1, errors.Count, "MaterializeForTool reports the Zone.Identifier failure");
                Equal(expectedZoneError, errors[0].Message, "MaterializeForTool surfaces the localized post-Extract guard error");
                errors.Clear();
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void InlineRenameIsCancelledWhenSelectionChanges()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root = CreateTestRoot("mainwindow-rename-selection");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
            try
            {
                window.TestUiMode = true;
                var errors = new List<(string Message, string Title)>();
                MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
                MessageDialog.InfoSink = (_, _) => { };
                var a = Path.Combine(root, "a.txt");
                var b = Path.Combine(root, "b.txt");
                File.WriteAllText(a, "A", new UTF8Encoding(false));
                File.WriteAllText(b, "B", new UTF8Encoding(false));
                var load = window.LoadFileSystemAsync(root);
                PumpUntil(load);
                Check(load.GetAwaiter().GetResult(), "the test directory loads");

                window.SelectFileByName("a.txt");
                window.RenameSelectedCore();
                Equal(Visibility.Visible, window.RenameBar.Visibility, "F2 opens the rename editor for A");
                window.RenameTextBox.Text = "renamed-a.txt";
                window.SelectFileByName("b.txt");
                Equal(Visibility.Collapsed, window.RenameBar.Visibility, "UI-04: selecting B cancels A's rename editor");
                var renameTarget = typeof(MainWindow).GetField("_renameTarget", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window);
                Check(renameTarget is null, "the rename target is cleared when the selection changes");
                var staleCommit = window.CommitInlineRenameCoreAsync();
                PumpUntil(staleCommit);
                Check(File.Exists(a) && File.Exists(b) && !File.Exists(Path.Combine(root, "renamed-a.txt")),
                    "confirming after selecting B cannot rename the old target A");
                Check(SelectedNamesOf(window).SequenceEqual(["b.txt"]), "B remains the selected row");

                // Clearing the selection (for example right-click on empty space) cancels as well.
                window.SelectFileByName("a.txt");
                window.RenameSelectedCore();
                Equal(Visibility.Visible, window.RenameBar.Visibility, "the rename editor opens again for A");
                window.SelectFilesByName();
                Equal(Visibility.Collapsed, window.RenameBar.Visibility, "clearing the selection cancels the rename editor");
                staleCommit = window.CommitInlineRenameCoreAsync();
                PumpUntil(staleCommit);
                Check(File.Exists(a) && !File.Exists(Path.Combine(root, "renamed-a.txt")), "commit with no selection is a no-op");
                Equal(0, errors.Count, "cancelling an inline rename shows no error");
            }
            finally
            {
                window.Close();
                ResetFlowTestHooks();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void DialogWorkAreaAndScrollContracts()
    {
        EnsureWpfApplication();
        // Pure work-area clamp: the allowed extent is the work area minus the safety margin and
        // never larger than the declared size.
        Equal(448.0, WindowAppearanceHelper.LimitToWorkArea(590.0, 480.0), "590 DIP declared height is capped to 480-2*16");
        Equal(590.0, WindowAppearanceHelper.LimitToWorkArea(590.0, 720.0), "a normal work area keeps the declared 590 DIP height");
        Equal(660.0, WindowAppearanceHelper.LimitToWorkArea(660.0, 1080.0), "Settings keeps its 660 DIP height at 100%");
        Equal(288.0, WindowAppearanceHelper.LimitToWorkArea(double.NaN, 320.0), "NaN (SizeToContent) is capped to the work area");
        foreach (var workArea in new[] { 320.0, 480.0, 540.0, 720.0, 1080.0 })
        {
            foreach (var desired in new[] { 460.0, 590.0, 660.0, 700.0 })
            {
                var limited = WindowAppearanceHelper.LimitToWorkArea(desired, workArea);
                Check(limited <= Math.Max(1.0, workArea - 2 * WindowAppearanceHelper.DialogWorkAreaMargin) + 0.001,
                    $"limited extent {limited} must not exceed work area {workArea} minus the margin");
                Check(limited <= desired || double.IsNaN(desired), "capping never enlarges the declared dialog");
            }
        }

        var repo = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { repo }.Concat(parts).ToArray()));
        var messageXaml = Read("src", "HelloZip", "Windows", "MessageDialog.xaml");
        var messageCode = Read("src", "HelloZip", "Windows", "MessageDialog.xaml.cs");
        var messageRoot = System.Text.RegularExpressions.Regex.Match(messageXaml, "<Window[\\s\\S]*?>").Value;
        Check(!messageRoot.Contains(" Height=\"", StringComparison.Ordinal), "MessageDialog still sizes to its content height (no fixed Height)");
        Check(messageXaml.Contains("x:Name=\"MessageScrollViewer\"", StringComparison.Ordinal), "UI-05: MessageDialog body is inside a named ScrollViewer");
        Check(messageXaml.Contains("VerticalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal), "the message body scrollbar appears when needed");
        var messageBodyEnd = messageXaml.IndexOf("</ScrollViewer>", StringComparison.Ordinal);
        var messageFooter = messageXaml.IndexOf("x:Name=\"CopyDiagnosticsButton\"", StringComparison.Ordinal);
        Check(messageBodyEnd > 0 && messageFooter > messageBodyEnd, "UI-05: MessageDialog buttons live outside the scrolling body");
        Check(messageCode.Contains("ConstrainToWorkArea(this, capHeight: true)", StringComparison.Ordinal),
            "MessageDialog caps its height to the monitor work area");
        Check(messageCode.Contains("PrimaryButton.Focus()", StringComparison.Ordinal), "the primary error action receives initial keyboard focus");
        Check(messageXaml.Contains("IsDefault=\"True\"", StringComparison.Ordinal), "Enter activates the primary action");

        var completeXaml = Read("src", "HelloZip", "Windows", "OperationCompleteDialog.xaml");
        var completeCode = Read("src", "HelloZip", "Windows", "OperationCompleteDialog.xaml.cs");
        Check(completeXaml.Contains("x:Name=\"BodyScrollViewer\"", StringComparison.Ordinal), "UI-05: completion dialog body is inside a named ScrollViewer");
        var completeBodyEnd = completeXaml.IndexOf("</ScrollViewer>", StringComparison.Ordinal);
        var completeFooter = completeXaml.IndexOf("x:Name=\"DeleteButton\"", StringComparison.Ordinal);
        Check(completeBodyEnd > 0 && completeFooter > completeBodyEnd, "UI-05: completion dialog footer/buttons stay outside the scrolling body");
        Check(completeCode.Contains("ConstrainToWorkArea(this, capHeight: true)", StringComparison.Ordinal),
            "OperationCompleteDialog caps its height to the monitor work area");

        // UI-06: fixed-size CreateArchiveWindow / SettingsWindow opt into the shared work-area clamp.
        var createXaml = Read("src", "HelloZip", "Windows", "CreateArchiveWindow.xaml");
        var createCode = Read("src", "HelloZip", "Windows", "CreateArchiveWindow.xaml.cs");
        Check(createCode.Contains("ConstrainToWorkArea(this, capHeight: true)", StringComparison.Ordinal),
            "CreateArchiveWindow opts into the shared work-area constraint (Min*/Max* only, preferred size preserved)");
        Check(createXaml.Contains("x:Name=\"MainScrollViewer\"", StringComparison.Ordinal) &&
              createXaml.Contains("VerticalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal),
            "CreateArchiveWindow wraps its main pane in a vertical ScrollViewer");
        Check(createXaml.Contains("Width=\"{Binding ViewportWidth, ElementName=MainScrollViewer}\"", StringComparison.Ordinal) &&
              createXaml.Contains("MinHeight=\"{Binding ViewportHeight, ElementName=MainScrollViewer}\"", StringComparison.Ordinal) &&
              createXaml.Contains("MinWidth=\"720\"", StringComparison.Ordinal),
            "the main pane keeps a finite width and fills the viewport height while remaining horizontally scrollable when narrower");
        Check(createXaml.Contains("ScrollChanged=\"MainScrollViewer_ScrollChanged\"", StringComparison.Ordinal),
            "the preview list height is re-limited when the viewport changes");
        // The file also has a small ScrollViewer inside the PasswordBox control template, so use
        // the last closing tag (the main pane) as the boundary before the fixed footer.
        var createBodyEnd = createXaml.LastIndexOf("</ScrollViewer>", StringComparison.Ordinal);
        var createFooter = createXaml.IndexOf("x:Name=\"AdvancedOptionsButton\"", StringComparison.Ordinal);
        Check(createBodyEnd > 0 && createFooter > createBodyEnd, "CreateArchiveWindow footer (Advanced/OK/Cancel) stays outside the scrolling body");
        Check(createCode.Contains("PreviewList.MaxHeight = limit", StringComparison.Ordinal),
            "the preview ListView keeps its own scrollbar instead of stretching the outer page");

        var settingsXaml = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml");
        var settingsCode = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml.cs");
        Check(settingsCode.Contains("ConstrainToWorkArea(this, capHeight: true)", StringComparison.Ordinal),
            "SettingsWindow lowers its 520 DIP MinHeight/660 DIP Height when the work area is smaller");
        Check(settingsXaml.Contains("x:Name=\"ContentScrollViewer\"", StringComparison.Ordinal) &&
              settingsXaml.Contains("VerticalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal),
            "SettingsWindow already keeps its content in a vertical scroll viewer");
        Check(settingsXaml.Contains("<ColumnDefinition Width=\"Auto\" MinWidth=\"220\" MaxWidth=\"280\" />", StringComparison.Ordinal) &&
              !settingsXaml.Contains("<ColumnDefinition Width=\"220\" />", StringComparison.Ordinal),
            "the Settings navigation column adapts to larger English labels at 13pt while keeping the 220px default width");
        var extractOnOpenStart = settingsXaml.IndexOf("x:Name=\"ExtractOnOpenCheck\"", StringComparison.Ordinal);
        var extractOnOpenEnd = extractOnOpenStart >= 0
            ? settingsXaml.IndexOf("</CheckBox>", extractOnOpenStart, StringComparison.Ordinal)
            : -1;
        Check(extractOnOpenStart > 0 && extractOnOpenEnd > extractOnOpenStart,
            "SettingsWindow must contain the ExtractOnOpenCheck block");
        var extractOnOpenBlock = settingsXaml[extractOnOpenStart..(extractOnOpenEnd + "</CheckBox>".Length)];
        Check(!extractOnOpenBlock.Contains("Content=\"{DynamicResource Loc.Settings.ExtractOnOpen}\"", StringComparison.Ordinal) &&
              extractOnOpenBlock.Contains("<TextBlock Text=\"{DynamicResource Loc.Settings.ExtractOnOpen}\" TextWrapping=\"Wrap\" />", StringComparison.Ordinal) &&
              extractOnOpenBlock.Contains("AutomationProperties.Name=\"{DynamicResource Loc.Settings.ExtractOnOpen}\"", StringComparison.Ordinal),
            "the long English ExtractOnOpen checkbox wraps inside the card at 13pt/740px and keeps its accessible name");
        Check(extractOnOpenBlock.Contains("Checked=\"ImmediateSetting_Changed\"", StringComparison.Ordinal) &&
              extractOnOpenBlock.Contains("Unchecked=\"ImmediateSetting_Changed\"", StringComparison.Ordinal),
            "the wrapped ExtractOnOpen checkbox keeps its immediate-save handlers");

        // UI-06 round 2: every remaining top-level dialog that is SizeToContent=Height or has a
        // fixed tall height scrolls its body in the star row (or has a star content area) and
        // keeps its footer buttons outside the ScrollViewer. These are small dialogs as well, so
        // the list is explicit instead of relying on "the main ones".
        foreach (var (file, footerMarker) in new[]
                 {
                     ("ExtractWindow", "Click=\"Extract_Click\""),
                     ("AdvancedOptionsWindow", "Click=\"Ok_Click\""),
                     ("ArchiveInfoWindow", "Click=\"Close_Click\""),
                     ("OverwriteWindow", "Click=\"Overwrite_Click\""),
                     ("PasswordEntryDialog", "Click=\"Save_Click\""),
                     ("ProgressWindow", "x:Name=\"BackgroundButton\""),
                     ("SmartExtractStrategyWindow", ""),
                     ("SplitWindow", "Click=\"Ok_Click\""),
                     ("TextInputDialog", "Click=\"Primary_Click\""),
                 })
        {
            var xaml = Read("src", "HelloZip", "Windows", file + ".xaml");
            var code = Read("src", "HelloZip", "Windows", file + ".xaml.cs");
            Check(xaml.Contains("<ScrollViewer x:Name=\"BodyScrollViewer\"", StringComparison.Ordinal),
                "UI-06: " + file + " wraps its body in a named ScrollViewer");
            Check(xaml.Contains("VerticalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal),
                "UI-06: " + file + "'s body scrollbar appears when needed");
            var bodyEnd = xaml.LastIndexOf("</ScrollViewer>", StringComparison.Ordinal);
            Check(bodyEnd > 0, file + " must close its BodyScrollViewer");
            if (footerMarker.Length > 0)
            {
                var footer = xaml.IndexOf(footerMarker, StringComparison.Ordinal);
                Check(footer > bodyEnd, "UI-06: " + file + "'s footer actions stay outside the scrolling body");
            }
            else
            {
                // SmartExtractStrategyWindow has no footer (changes apply immediately); its
                // scrollable body must still be the last row content before the root Grid closes.
                Check(bodyEnd < xaml.LastIndexOf("</Grid>", StringComparison.Ordinal),
                    "UI-06: " + file + "'s options scroll in the last row without a clipped footer");
            }
            Check(code.Contains("ConstrainToWorkArea(this, capHeight: true)", StringComparison.Ordinal),
                "UI-06: " + file + " opts into the shared work-area constraint");
        }

        // Round 2: only Min*/Max* are computed; the declared preferred Width/Height are never
        // modified, so moving from a small monitor back to a large one restores the intended size.
        var small = WindowAppearanceHelper.ComputeEffectiveLimits(960, 550, double.PositiveInfinity, double.PositiveInfinity, 700, 448, capHeight: true);
        Equal(700.0, small.MinWidth, "small work area: MinWidth is temporarily lowered to the allowed width");
        Equal(448.0, small.MinHeight, "small work area: MinHeight is temporarily lowered to the allowed height");
        Equal(700.0, small.MaxWidth, "small work area: MaxWidth is bounded by the allowed width");
        Equal(448.0, small.MaxHeight, "small work area: MaxHeight is bounded by the allowed height");
        var large = WindowAppearanceHelper.ComputeEffectiveLimits(960, 550, double.PositiveInfinity, double.PositiveInfinity, 1200, 900, capHeight: true);
        Equal(960.0, large.MinWidth, "large work area: declared MinWidth is restored (never permanently shrunk)");
        Equal(550.0, large.MinHeight, "large work area: declared MinHeight is restored");
        Equal(1200.0, large.MaxWidth, "large work area: MaxWidth grows back with the allowed width");
        Equal(900.0, large.MaxHeight, "large work area: MaxHeight grows back with the allowed height");
        var declaredMax = WindowAppearanceHelper.ComputeEffectiveLimits(0, 0, 600, 500, 1200, 900, capHeight: true);
        Equal(600.0, declaredMax.MaxWidth, "a declared smaller MaxWidth is preserved");
        Equal(500.0, declaredMax.MaxHeight, "a declared smaller MaxHeight is preserved");
        var noCap = WindowAppearanceHelper.ComputeEffectiveLimits(0, 0, double.PositiveInfinity, 480, 700, 448, capHeight: false);
        Equal(700.0, noCap.MaxWidth, "MaxWidth is always bounded");
        Equal(480.0, noCap.MaxHeight, "without capHeight the declared MaxHeight is untouched");

        var helper = Read("src", "HelloZip", "Services", "WindowAppearanceHelper.cs");
        Check(helper.Contains("window.SourceInitialized +=", StringComparison.Ordinal) &&
              helper.Contains("window.Loaded +=", StringComparison.Ordinal) &&
              helper.Contains("window.DpiChanged +=", StringComparison.Ordinal) &&
              helper.Contains("window.LocationChanged +=", StringComparison.Ordinal),
            "the work-area limit is recomputed on SourceInitialized, Loaded, DpiChanged and LocationChanged");
        Check(helper.Contains("if (hwnd == 0)", StringComparison.Ordinal) &&
              helper.Contains("return Rect.Empty;", StringComparison.Ordinal),
            "an unknown HWND/monitor never falls back to the primary monitor work area");
        Check(!System.Text.RegularExpressions.Regex.IsMatch(helper, @"window\.(Width|Height)\s*="),
            "ConstrainToWorkArea never overwrites the declared preferred Width/Height");

        // No HWND yet: the constructor call must not apply a primary-monitor guess; the declared
        // preferred size and Min*/Max* stay exactly as declared until SourceInitialized/Loaded.
        var probe = new Window { Width = 980, Height = 590, MinWidth = 960, MinHeight = 550 };
        try
        {
            WindowAppearanceHelper.ConstrainToWorkArea(probe, capHeight: true);
            Equal(980.0, probe.Width, "the declared preferred Width is not modified before/without an HWND");
            Equal(590.0, probe.Height, "the declared preferred Height is not modified before/without an HWND");
            Equal(960.0, probe.MinWidth, "MinWidth is not lowered from a primary-monitor guess before an HWND exists");
            Equal(550.0, probe.MinHeight, "MinHeight is not lowered from a primary-monitor guess before an HWND exists");
            Check(double.IsPositiveInfinity(probe.MaxHeight), "MaxHeight is not set from a primary-monitor guess before an HWND exists");
        }
        finally
        {
            probe.Close();
        }
    }

    private static void MainWindowWorkAreaConstraintBoundary()
    {
        var repo = FindRepoRoot();
        var mainCode = File.ReadAllText(Path.Combine(repo, "src", "HelloZip", "MainWindow.xaml.cs"));
        var ctorStart = mainCode.IndexOf(
            "internal MainWindow(AppSession session, AppOptions options, IArchiveEngine? engineOverride)",
            StringComparison.Ordinal);
        Check(ctorStart >= 0, "MainWindow constructor must exist");
        var ctorInit = mainCode.IndexOf("InitializeComponent();", ctorStart, StringComparison.Ordinal);
        var ctorConstrain = mainCode.IndexOf(
            "WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true, enforceMaxLimits: false);", ctorInit, StringComparison.Ordinal);
        var ctorSession = ctorInit >= 0
            ? mainCode.IndexOf("_session = session;", ctorInit, StringComparison.Ordinal)
            : -1;
        Check(ctorInit > ctorStart && ctorConstrain > ctorInit && ctorSession > ctorConstrain,
            "MainWindow must call ConstrainToWorkArea(capHeight: true, enforceMaxLimits: false) after InitializeComponent and before session field setup so Windows Snap is not blocked");

        const double margin = WindowAppearanceHelper.DialogWorkAreaMargin;
        Check(Math.Abs(margin - 16.0) < 0.001, "work-area safety margin stays 16 DIP");
        var mainXaml = File.ReadAllText(Path.Combine(repo, "src", "HelloZip", "MainWindow.xaml"));
        Check(mainXaml.Contains("Width=\"900\"", StringComparison.Ordinal) &&
              mainXaml.Contains("Height=\"570\"", StringComparison.Ordinal) &&
              mainXaml.Contains("MinWidth=\"760\"", StringComparison.Ordinal) &&
              mainXaml.Contains("MinHeight=\"500\"", StringComparison.Ordinal),
            "MainWindow declared preferred/minimum size stays unchanged");

        // 1366x768 at 150% scaling with a 40 px taskbar:
        // physical work area 1366x728 -> logical 910.67x485.33 DIP; allowed 878.67x453.33 DIP.
        const double workWidth1366 = 1366 / 1.5;
        const double workHeight768 = (768 - 40) / 1.5;
        var allowedWidth1366 = WindowAppearanceHelper.LimitToWorkArea(double.PositiveInfinity, workWidth1366);
        var allowedHeight768 = WindowAppearanceHelper.LimitToWorkArea(double.PositiveInfinity, workHeight768);
        Check(Math.Abs(allowedWidth1366 - (workWidth1366 - 2 * margin)) < 0.001, "1366@150% allowed width excludes both margins");
        Check(Math.Abs(allowedHeight768 - (workHeight768 - 2 * margin)) < 0.001, "768@150% allowed height excludes taskbar and both margins");

        var tight = WindowAppearanceHelper.ComputeEffectiveLimits(
            760, 500, double.PositiveInfinity, double.PositiveInfinity,
            allowedWidth1366, allowedHeight768, capHeight: true);
        Check(Math.Abs(tight.MinWidth - 760) < 0.001, "1366@150% keeps MinWidth 760 because it fits in 878.67 DIP");
        Check(Math.Abs(tight.MaxWidth - allowedWidth1366) < 0.001, "1366@150% caps MaxWidth to the allowed width");
        Check(Math.Abs(tight.MinHeight - allowedHeight768) < 0.001, "768@150% lowers MinHeight from 500 to the 453.33 DIP allowed height");
        Check(Math.Abs(tight.MaxHeight - allowedHeight768) < 0.001, "768@150% caps MaxHeight to the allowed height");
        Check(tight.MinHeight <= tight.MaxHeight + 0.001, "MinHeight must never exceed the capped MaxHeight");
        var effectiveWidth1366 = Math.Min(900, tight.MaxWidth);
        var effectiveHeight768 = Math.Min(570, tight.MaxHeight);
        Check(effectiveWidth1366 <= workWidth1366 - 2 * margin + 0.001 &&
              effectiveHeight768 <= workHeight768 - 2 * margin + 0.001,
            "main window 900x570 is coerced inside the 1366x768@150% work area");
        Check(effectiveHeight768 + 2 * margin <= workHeight768 + 0.001 &&
              effectiveWidth1366 + 2 * margin <= workWidth1366 + 0.001,
            "bottom/right edges plus margin stay inside the 1366x768@150% work area");

        // Narrower 1024x768@150% (682.67 DIP wide) must also lower MinWidth instead of overflowing.
        var narrowWorkWidth = 1024 / 1.5;
        var narrowAllowed = WindowAppearanceHelper.LimitToWorkArea(double.PositiveInfinity, narrowWorkWidth);
        var narrow = WindowAppearanceHelper.ComputeEffectiveLimits(
            760, 500, double.PositiveInfinity, double.PositiveInfinity,
            narrowAllowed, allowedHeight768, capHeight: true);
        Check(Math.Abs(narrow.MinWidth - narrowAllowed) < 0.001, "1024@150% lowers MinWidth below 760 to the 650.67 DIP allowed width");
        Check(Math.Abs(narrow.MaxWidth - narrowAllowed) < 0.001, "1024@150% caps MaxWidth to the allowed width");
        Check(Math.Min(900, narrow.MaxWidth) + 2 * margin <= narrowWorkWidth + 0.001,
            "1024x768@150% effective width stays inside the work area with margin");

        // Normal 1920x1080@150% work area (1280x693.33 DIP): declared main size 900x570 is untouched.
        var normalWorkWidth = 1920 / 1.5;
        var normalWorkHeight = (1080 - 40) / 1.5;
        var normal = WindowAppearanceHelper.ComputeEffectiveLimits(
            760, 500, double.PositiveInfinity, double.PositiveInfinity,
            WindowAppearanceHelper.LimitToWorkArea(double.PositiveInfinity, normalWorkWidth),
            WindowAppearanceHelper.LimitToWorkArea(double.PositiveInfinity, normalWorkHeight),
            capHeight: true);
        Check(Math.Abs(normal.MinWidth - 760) < 0.001 && Math.Abs(normal.MinHeight - 500) < 0.001,
            "normal work area restores declared MinWidth/MinHeight");
        Check(Math.Min(900, normal.MaxWidth) == 900 && Math.Min(570, normal.MaxHeight) == 570,
            "normal work area keeps the 900x570 preferred main-window size unchanged");

        // Moving back from a small monitor to a large one restores the original minimums.
        var restored = WindowAppearanceHelper.ComputeEffectiveLimits(
            760, 500, double.PositiveInfinity, double.PositiveInfinity,
            allowedWidth1366 + 400, allowedHeight768 + 300, capHeight: true);
        Check(Math.Abs(restored.MinWidth - 760) < 0.001 && Math.Abs(restored.MinHeight - 500) < 0.001,
            "declared minimums are restored when the work area grows again");
    }

    private static void MainWindowPlacementRestoreAndClamp()
    {
        const double margin = WindowPlacementHelper.WorkAreaMargin;
        var primary = new Rect(0, 0, 1920, 1040);
        var secondary = new Rect(1920, 40, 1920, 1000);
        var multi = new[] { primary, secondary };

        // No saved placement (or invalid/missing legacy fields): default size centered on the
        // primary work area, clamped inside the margin, never maximized.
        var noSaved = WindowPlacementHelper.Resolve(0, 0, 0, 0, false, multi);
        Equal(WindowPlacementHelper.DefaultWidth, noSaved.Width, "default width");
        Equal(WindowPlacementHelper.DefaultHeight, noSaved.Height, "default height");
        Check(!noSaved.IsMaximized, "no saved placement is never maximized");
        Check(noSaved.Left >= primary.Left + margin - 0.001 &&
              noSaved.Top >= primary.Top + margin - 0.001 &&
              noSaved.Left + noSaved.Width <= primary.Right - margin + 0.001 &&
              noSaved.Top + noSaved.Height <= primary.Bottom - margin + 0.001,
            "default placement is fully inside the primary work area");

        // Saved on a secondary monitor: preserved when that monitor is still present.
        var onSecondary = WindowPlacementHelper.Resolve(2200, 120, 1000, 700, false, multi);
        Equal(2200.0, onSecondary.Left, "secondary saved left preserved");
        Equal(120.0, onSecondary.Top, "secondary saved top preserved");
        Equal(1000.0, onSecondary.Width, "secondary saved width preserved");
        Equal(700.0, onSecondary.Height, "secondary saved height preserved");
        Check(!onSecondary.IsMaximized, "normal state preserved");
        var maximized = WindowPlacementHelper.Resolve(2200, 120, 1000, 700, true, multi);
        Check(maximized.IsMaximized, "maximized state preserved when placement is valid");
        Equal(2200.0, maximized.Left, "maximized restore bounds stay on the saved monitor");

        // Secondary unplugged: fall back to the nearest remaining work area and clamp the full
        // window (including the title bar) inside it.
        var unplugged = WindowPlacementHelper.Resolve(2200, 120, 1000, 700, false, new[] { primary });
        Check(IsInside(unplugged, primary, margin), "unplugged secondary window is clamped into the primary work area");
        Equal(1000.0, unplugged.Width, "unplugged secondary keeps a fitting size");
        Equal(700.0, unplugged.Height, "unplugged secondary keeps a fitting size");

        // Resolution/DPI change shrinks the work area: size and position are both clamped.
        var small = new Rect(0, 0, 853, 440);
        var shrunk = WindowPlacementHelper.Resolve(100, 100, 900, 570, false, new[] { small });
        Equal(853 - 2 * margin, shrunk.Width, "shrunken work area caps the window width");
        Equal(440 - 2 * margin, shrunk.Height, "shrunken work area caps the window height");
        Check(IsInside(shrunk, small, margin), "DPI/resolution shrink keeps the full window visible");

        // Partially off-screen: clamp right/bottom edges into the work area.
        var edge = WindowPlacementHelper.Resolve(1800, 900, 900, 570, false, new[] { primary });
        Check(IsInside(edge, primary, margin), "partially off-screen placement is clamped inside");
        Check(edge.Left <= primary.Right - margin - edge.Width + 0.001,
            "right edge is clamped to the work area margin");

        // Invalid saved values fall back to the default centered placement (never maximized).
        var invalidWidth = WindowPlacementHelper.Resolve(100, 100, 0, 570, true, multi);
        Equal(WindowPlacementHelper.DefaultWidth, invalidWidth.Width, "zero saved width falls back to default");
        Check(!invalidWidth.IsMaximized, "invalid saved placement does not restore maximized");
        var nonFinite = WindowPlacementHelper.Resolve(double.NaN, 0, 900, 570, true, multi);
        Check(!nonFinite.IsMaximized && IsInside(nonFinite, primary, margin),
            "non-finite saved left falls back to a visible default placement");

        // Below-minimum saved size grows to the declared minimum when it fits.
        var tiny = WindowPlacementHelper.Resolve(100, 100, 100, 100, false, new[] { primary });
        Equal(WindowPlacementHelper.MinimumWidth, tiny.Width, "tiny saved width respects minimum width");
        Equal(WindowPlacementHelper.MinimumHeight, tiny.Height, "tiny saved height respects minimum height");

        // No work areas: defaults stay finite and positive.
        var empty = WindowPlacementHelper.Resolve(0, 0, 0, 0, false, Array.Empty<Rect>());
        Equal(WindowPlacementHelper.DefaultWidth, empty.Width, "empty work area list keeps finite default width");
        Equal(WindowPlacementHelper.DefaultHeight, empty.Height, "empty work area list keeps finite default height");

        // Settings roundtrip, missing-config compatibility and normalize invalid values.
        var backend = new InMemoryRegistryBackend();
        var legacy = new SettingsStore(backend).Load();
        Equal(0.0, legacy.MainWindowWidth, "missing config width defaults to no saved placement");
        Equal(0.0, legacy.MainWindowHeight, "missing config height defaults to no saved placement");
        Check(!legacy.MainWindowIsMaximized, "missing config maximized flag defaults to false");
        var store = new SettingsStore(backend);
        var loaded = store.Load();
        loaded.MainWindowLeft = -1280.5;
        loaded.MainWindowTop = 42.25;
        loaded.MainWindowWidth = 1100.5;
        loaded.MainWindowHeight = 720.25;
        loaded.MainWindowIsMaximized = true;
        Check(store.Save(loaded), "main window placement saves through SettingsStore");
        var reloaded = new SettingsStore(backend).Load();
        Equal(-1280.5, reloaded.MainWindowLeft, "negative left coordinate roundtrips");
        Equal(42.25, reloaded.MainWindowTop, "top coordinate roundtrips");
        Equal(1100.5, reloaded.MainWindowWidth, "width roundtrips");
        Equal(720.25, reloaded.MainWindowHeight, "height roundtrips");
        Check(reloaded.MainWindowIsMaximized, "maximized flag roundtrips");
        var normalized = SettingsStore.Normalize(new HelloZipSettings
        {
            MainWindowLeft = double.NaN,
            MainWindowWidth = 900,
            MainWindowHeight = double.PositiveInfinity,
            MainWindowIsMaximized = true,
        });
        Equal(0.0, normalized.MainWindowLeft, "normalize clears non-finite coordinates");
        Equal(0.0, normalized.MainWindowWidth, "normalize clears invalid extents");
        Equal(0.0, normalized.MainWindowHeight, "normalize clears invalid extents");
        Check(!normalized.MainWindowIsMaximized, "normalize clears maximized for invalid placement");

        static bool IsInside(WindowBounds bounds, Rect workArea, double margin)
            => bounds.Left >= workArea.Left + margin - 0.001 &&
               bounds.Top >= workArea.Top + margin - 0.001 &&
               bounds.Left + bounds.Width <= workArea.Right - margin + 0.001 &&
               bounds.Top + bounds.Height <= workArea.Bottom - margin + 0.001;
    }

    private static void DialogOwnerAndWorkAreaPositionClampBoundaries()
    {
        // Owner rule: only a visible, non-minimized window may own modal dialogs.
        Check(WindowAppearanceHelper.IsValidDialogOwner(true, WindowState.Normal), "visible normal owner is valid");
        Check(WindowAppearanceHelper.IsValidDialogOwner(true, WindowState.Maximized), "visible maximized owner is valid");
        Check(!WindowAppearanceHelper.IsValidDialogOwner(true, WindowState.Minimized), "minimized owner is rejected");
        Check(!WindowAppearanceHelper.IsValidDialogOwner(false, WindowState.Normal), "hidden owner is rejected");

        const double margin = WindowAppearanceHelper.DialogWorkAreaMargin;
        var primary = new Rect(0, 0, 1920, 1040);
        // Right/bottom edge clamp.
        var right = WindowAppearanceHelper.ClampPositionToWorkArea(1800, 100, 400, 300, primary);
        Equal(1920 - margin - 400, right.Left, "right edge position is clamped");
        Equal(100.0, right.Top, "top stays unchanged when already inside");
        var bottom = WindowAppearanceHelper.ClampPositionToWorkArea(100, 900, 400, 300, primary);
        Equal(100.0, bottom.Left, "left stays unchanged when already inside");
        Equal(1040 - margin - 300, bottom.Top, "bottom edge position is clamped");
        var topLeft = WindowAppearanceHelper.ClampPositionToWorkArea(-200, -100, 400, 300, primary);
        Equal(margin, topLeft.Left, "negative left is clamped to the margin");
        Equal(margin, topLeft.Top, "negative top is clamped to the margin");
        // Larger than the work area: pin the top-left corner so the title bar stays reachable.
        var oversized = WindowAppearanceHelper.ClampPositionToWorkArea(100, 100, 3000, 2000, primary);
        Equal(margin, oversized.Left, "oversized window pins left to the margin");
        Equal(margin, oversized.Top, "oversized window pins top to the margin");
        // Secondary monitor offset (including negative virtual-screen coordinates).
        var secondary = new Rect(1920, 40, 1280, 984);
        var onSecondary = WindowAppearanceHelper.ClampPositionToWorkArea(1500, -20, 400, 300, secondary);
        Equal(1920 + margin, onSecondary.Left, "window clamped onto the secondary work area left edge");
        Equal(40 + margin, onSecondary.Top, "window clamped onto the secondary work area top edge");
        var leftMonitor = new Rect(-1920, 0, 1920, 1040);
        var onLeft = WindowAppearanceHelper.ClampPositionToWorkArea(-2000, 100, 400, 300, leftMonitor);
        Equal(-1920 + margin, onLeft.Left, "negative-coordinate monitor position is clamped");
        // Invalid inputs are left untouched.
        Equal(1234.0, WindowAppearanceHelper.ClampPositionToWorkArea(1234, 100, 400, 300, Rect.Empty).Left,
            "empty work area leaves position unchanged");
        Equal(double.NaN, WindowAppearanceHelper.ClampPositionToWorkArea(double.NaN, 100, 400, 300, primary).Left,
            "non-finite left leaves position unchanged");

        // Every dialog that used to bypass ApplyDialogOwner now uses the shared owner path,
        // PasswordBookWindow no longer double-assigns PasswordEntryDialog.Owner, and the main
        // window never hands a minimized window to CenterOwner dialogs.
        var expectedOwnedDialogs = new[]
        {
            "SettingsWindow", "SmartExtractStrategyWindow", "SplitWindow", "PasswordBookWindow",
            "PasswordEntryDialog", "ArchiveInfoWindow", "AdvancedOptionsWindow",
        };
        foreach (var dialogName in expectedOwnedDialogs)
        {
            var code = Read("src", "HelloZip", "Windows", dialogName + ".xaml.cs");
            Check(code.Contains("WindowAppearanceHelper.ApplyDialogOwner(this, owner);", StringComparison.Ordinal),
                dialogName + " must use the unified ApplyDialogOwner path");
            Check(!code.Contains("Owner = owner;", StringComparison.Ordinal),
                dialogName + " must not assign Owner directly");
        }
        var passwordBook = Read("src", "HelloZip", "Windows", "PasswordBookWindow.xaml.cs");
        Check(!passwordBook.Contains("{ Owner = this }", StringComparison.Ordinal),
            "PasswordBookWindow must not duplicate PasswordEntryDialog.Owner assignment");
        var mainCode = Read("src", "HelloZip", "MainWindow.xaml.cs");
        Check(mainCode.Contains("IsVisible && WindowState != WindowState.Minimized ? this : null;", StringComparison.Ordinal),
            "MainWindow.DialogOwner rejects a minimized main window");
        var helper = Read("src", "HelloZip", "Services", "WindowAppearanceHelper.cs");
        Check(helper.Contains("IsValidDialogOwner(owner.IsVisible, owner.WindowState)", StringComparison.Ordinal),
            "ApplyDialogOwner checks owner visibility and minimized state");
        Check(helper.Contains("window.Left = clampedLeft;", StringComparison.Ordinal) &&
              helper.Contains("window.Top = clampedTop;", StringComparison.Ordinal),
            "ApplyWorkAreaConstraint clamps Left/Top on initial open / display-settings change");
        Check(helper.Contains("ApplyWorkAreaConstraint(window, state, clampPosition: false);", StringComparison.Ordinal),
            "LocationChanged/DpiChanged recomputation must not clamp Left/Top so dragging and Windows Snap never bounce back");
        Check(helper.Contains("clampPosition: state.EnforceMaxLimits", StringComparison.Ordinal) &&
              helper.Contains("if (state.EnforceMaxLimits)", StringComparison.Ordinal) &&
              helper.Contains("ShouldEnforceMaxWorkAreaLimits(", StringComparison.Ordinal) &&
              helper.Contains("FitInitialBoundsToWorkArea(", StringComparison.Ordinal),
            "resizable windows keep MaxWidth/MaxHeight uncapped, fit initially inside rcWork, and do not clamp position on drag/snap");
        // Every resizable window with manual sizing must leave MaxWidth/MaxHeight uncapped so
        // maximize (including left/top taskbars) and Windows Snap behave identically to MainWindow.
        Check(!WindowAppearanceHelper.ShouldEnforceMaxWorkAreaLimits(ResizeMode.CanResize, SizeToContent.Manual, true),
            "CanResize + Manual windows never enforce MaxWidth/MaxHeight work-area caps");
        Check(!WindowAppearanceHelper.ShouldEnforceMaxWorkAreaLimits(ResizeMode.CanResizeWithGrip, SizeToContent.Manual, true),
            "CanResizeWithGrip + Manual windows never enforce MaxWidth/MaxHeight work-area caps");
        Check(!WindowAppearanceHelper.ShouldEnforceMaxWorkAreaLimits(ResizeMode.NoResize, SizeToContent.Height, false),
            "explicit enforceMaxLimits=false disables MaxWidth/MaxHeight caps");
        Check(WindowAppearanceHelper.ShouldEnforceMaxWorkAreaLimits(ResizeMode.NoResize, SizeToContent.Height, true),
            "NoResize + SizeToContent=Height dialogs keep MaxWidth/MaxHeight caps so footers never clip");
        Check(WindowAppearanceHelper.ShouldEnforceMaxWorkAreaLimits(ResizeMode.CanMinimize, SizeToContent.Manual, true),
            "CanMinimize dialogs keep MaxWidth/MaxHeight caps");
        // Verify pure one-shot initial fit logic including left-edge taskbar work areas.
        var leftTaskbarWork = new Rect(60, 0, 1860, 1080);
        Check(WindowAppearanceHelper.ComputeInitialWindowFit(new Rect(400, 150, 860, 660), leftTaskbarWork) is null,
            "normal SettingsWindow bounds inside left-taskbar work area are left untouched");
        var underLeftTaskbar = WindowAppearanceHelper.ComputeInitialWindowFit(
            new Rect(0, 100, 860, 660), leftTaskbarWork);
        Check(underLeftTaskbar is { } shifted && shifted.Left >= leftTaskbarWork.Left + margin - 0.001,
            "initial window positioned behind a left taskbar is nudged clear of the taskbar");
        var smallLaptopWork = new Rect(0, 0, 1366 / 1.5, (768 - 40) / 1.5);
        var fittedSettings = WindowAppearanceHelper.ComputeInitialWindowFit(
            new Rect(10, 10, 860, 660), smallLaptopWork);
        Check(fittedSettings is { } fs && fs.Height <= smallLaptopWork.Height - 2 * margin + 0.001 &&
              fs.Width <= smallLaptopWork.Width - 2 * margin + 0.001,
            "initial SettingsWindow 860x660 shrinks to fit a 1366x768@150% work area without capping MaxHeight");
        var fittedCreate = WindowAppearanceHelper.ComputeInitialWindowFit(
            new Rect(10, 10, 980, 590), smallLaptopWork);
        Check(fittedCreate is { } fc && fc.Width <= smallLaptopWork.Width - 2 * margin + 0.001 &&
              fc.Height <= smallLaptopWork.Height - 2 * margin + 0.001,
            "initial CreateArchiveWindow 980x590 shrinks to fit a 1366x768@150% work area without capping MaxWidth/MaxHeight");
        // Verify all 4 resizable secondary windows actually resolve to uncapped MaxWidth/MaxHeight.
        EnsureWpfApplication();
        using (var probeSession = new AppSession(new InMemoryRegistryBackend()))
        {
            foreach (var resizable in new Window[]
                     {
                         new SettingsWindow(null!, probeSession),
                         new CreateArchiveWindow(null!, probeSession, [Path.Combine(Path.GetTempPath(), "probe.txt")]),
                         new HashWindow(null!),
                         new PasswordBookWindow(null!, probeSession),
                     })
            {
                try
                {
                    Check(resizable.ResizeMode == ResizeMode.CanResize &&
                          resizable.SizeToContent == SizeToContent.Manual,
                        resizable.GetType().Name + " is resizable with manual sizing");
                    Check(!WindowAppearanceHelper.ShouldEnforceMaxWorkAreaLimits(
                            resizable.ResizeMode, resizable.SizeToContent, true),
                        resizable.GetType().Name + " must not enforce MaxWidth/MaxHeight work-area caps");
                    Check(double.IsPositiveInfinity(resizable.MaxWidth) &&
                          double.IsPositiveInfinity(resizable.MaxHeight),
                        resizable.GetType().Name + " keeps MaxWidth/MaxHeight uncapped");
                }
                finally
                {
                    resizable.Close();
                }
            }
        }
        Check(helper.Contains("DispatcherTimer", StringComparison.Ordinal) &&
              helper.Contains("WorkAreaRecomputeThrottleMs", StringComparison.Ordinal),
            "LocationChanged/DpiChanged recomputation is debounced/throttled");
        Check(helper.Contains("SystemEvents.DisplaySettingsChanged +=", StringComparison.Ordinal) &&
              helper.Contains("SystemEvents.DisplaySettingsChanged -=", StringComparison.Ordinal),
            "DisplaySettingsChanged is subscribed and unsubscribed on close");
        Check(helper.Contains("GetDpiForMonitor(monitor, MdtEffectiveDpi", StringComparison.Ordinal),
            "work-area DPI prefers the target monitor instead of the window's stale DPI");
    }

    private static void WindowPlacementEdgeMatrixAndMinimizedDialogOwnership()
    {
        const double margin = WindowPlacementHelper.WorkAreaMargin;
        static bool IsInside(WindowBounds bounds, Rect workArea, double margin)
            => bounds.Left >= workArea.Left + margin - 0.001 &&
               bounds.Top >= workArea.Top + margin - 0.001 &&
               bounds.Left + bounds.Width <= workArea.Right - margin + 0.001 &&
               bounds.Top + bounds.Height <= workArea.Bottom - margin + 0.001;
        static bool IsTitleBarReachable(WindowBounds bounds, Rect workArea, double margin)
            => IsInside(bounds, workArea, margin) &&
               bounds.Top >= workArea.Top + margin - 0.001 &&
               bounds.Left >= workArea.Left + margin - 0.001 &&
               bounds.Top <= workArea.Bottom - margin + 0.001 &&
               bounds.Left <= workArea.Right - margin + 0.001;

        var primary = new Rect(0, 0, 1920, 1040);
        var leftSecondary = new Rect(-1920, 40, 1920, 1000);
        var negativeAreas = new[] { primary, leftSecondary };

        // Negative-coordinate secondary monitor still connected: exact placement is preserved.
        var negativeSaved = WindowPlacementHelper.Resolve(-1600, 120, 1000, 700, false, negativeAreas);
        Check(negativeSaved.Left == -1600 && negativeSaved.Top == 120 &&
              negativeSaved.Width == 1000 && negativeSaved.Height == 700,
            "negative-coordinate secondary placement is preserved while connected");
        Check(IsInside(negativeSaved, leftSecondary, margin) && IsTitleBarReachable(negativeSaved, leftSecondary, margin),
            "negative-coordinate secondary window and title bar stay reachable");

        // Negative edges clamp inside the left secondary monitor.
        var negativeEdge = WindowPlacementHelper.Resolve(-2300, -80, 1000, 700, false, negativeAreas);
        Check(negativeEdge.Left == -1920 + margin && negativeEdge.Top == 40 + margin,
            "negative work-area left/top edges clamp to the secondary margin");
        Check(IsInside(negativeEdge, leftSecondary, margin) && IsTitleBarReachable(negativeEdge, leftSecondary, margin),
            "negative-edge placement keeps the title bar reachable");

        // Saved rect straddles two monitors: the work area with the largest intersection wins even
        // when it is not the first candidate in the list.
        var secondary = new Rect(1920, 0, 1280, 984);
        var straddle = WindowPlacementHelper.Resolve(1600, 100, 1000, 700, false, new[] { primary, secondary });
        Equal(1936.0, straddle.Left, "largest-overlap secondary monitor is selected and clamped into it");
        Check(IsInside(straddle, secondary, margin) && !IsInside(straddle, primary, 0),
            "largest-overlap placement goes to the monitor with more overlap, not the first candidate");
        var topMonitor = new Rect(0, -1080, 1920, 1040);
        var verticalStraddle = WindowPlacementHelper.Resolve(100, -400, 900, 570, false, new[] { primary, topMonitor });
        Equal(-626.0, verticalStraddle.Top, "largest vertical overlap selects the top monitor and clamps it inside");
        Check(IsInside(verticalStraddle, topMonitor, margin) && IsTitleBarReachable(verticalStraddle, topMonitor, margin),
            "top-monitor vertical overlap keeps the title bar reachable");

        // Unplugged display with several remaining candidates: the nearest work area is chosen by
        // edge distance, independent of candidate ordering.
        var left = new Rect(-1920, 0, 1920, 1040);
        var right = new Rect(1920, 0, 1280, 984);
        var farLeftWindow = WindowPlacementHelper.Resolve(-3400, 100, 900, 600, false, new[] { right, primary, left });
        Check(IsInside(farLeftWindow, left, margin) && farLeftWindow.Left == -1920 + margin,
            "unplugged display with three candidates selects the nearest negative-coordinate monitor (third in list)");
        var farRightWindow = WindowPlacementHelper.Resolve(3300, 100, 900, 570, false, new[] { left, topMonitor, primary });
        Equal(1004.0, farRightWindow.Left, "unplugged display with three candidates selects the nearest primary monitor (third in list)");
        Equal(100.0, farRightWindow.Top, "nearest primary placement preserves the saved top when it fits");
        Check(IsInside(farRightWindow, primary, margin) && IsTitleBarReachable(farRightWindow, primary, margin),
            "nearest-candidate placement keeps the title bar reachable");

        // Small work area: clamp dimensions and maximize flag, keeping the entire title bar inside.
        var small = new Rect(0, 0, 853, 440);
        var smallMaximized = WindowPlacementHelper.Resolve(100, 100, 900, 570, true, new[] { small });
        Equal(853 - 2 * margin, smallMaximized.Width, "small work area constrains the restored width");
        Equal(440 - 2 * margin, smallMaximized.Height, "small work area constrains the restored height");
        Check(smallMaximized.IsMaximized, "maximized restart flag is preserved when clamped into a small work area");
        Check(IsInside(smallMaximized, small, margin) && IsTitleBarReachable(smallMaximized, small, margin),
            "small maximized restore keeps the title bar reachable");
        var smallNegative = new Rect(-853, -440, 853, 440);
        var smallNegativeResolved = WindowPlacementHelper.Resolve(-100, -100, 900, 570, false, new[] { smallNegative });
        Check(IsInside(smallNegativeResolved, smallNegative, margin) &&
              IsTitleBarReachable(smallNegativeResolved, smallNegative, margin),
            "small negative-origin work area keeps the title bar reachable");

        // Minimized close must not overwrite the previously saved placement.
        Check(WindowPlacementHelper.ShouldPersistPlacement(false, true, WindowState.Normal),
            "visible normal window may persist placement");
        Check(WindowPlacementHelper.ShouldPersistPlacement(false, true, WindowState.Maximized),
            "visible maximized window may persist placement");
        Check(!WindowPlacementHelper.ShouldPersistPlacement(false, true, WindowState.Minimized),
            "minimized close must not overwrite the saved placement");
        Check(!WindowPlacementHelper.ShouldPersistPlacement(false, false, WindowState.Normal),
            "hidden window must not overwrite the saved placement");
        Check(!WindowPlacementHelper.ShouldPersistPlacement(true, true, WindowState.Normal),
            "headless/test window must not overwrite the saved placement");

        // Actual MainWindow restore constructor applies a seeded maximized placement, and a
        // minimized/hidden save attempt preserves the original settings.
        EnsureWpfApplication();
        var workAreas = WindowAppearanceHelper.GetWorkAreasInDips();
        Check(workAreas.Count > 0, "test host exposes at least one work area for the main-window restore check");
        if (workAreas.Count > 0)
        {
            var hostWorkArea = workAreas[0];
            var seedLeft = hostWorkArea.Left + 24;
            var seedTop = hostWorkArea.Top + 24;
            const double seedWidth = 870;
            const double seedHeight = 550;
            var expected = WindowPlacementHelper.Resolve(
                seedLeft, seedTop, seedWidth, seedHeight, true, workAreas);
            var backend = new InMemoryRegistryBackend();
            var store = new SettingsStore(backend);
            var seed = store.Load();
            seed.MainWindowLeft = seedLeft;
            seed.MainWindowTop = seedTop;
            seed.MainWindowWidth = seedWidth;
            seed.MainWindowHeight = seedHeight;
            seed.MainWindowIsMaximized = true;
            Check(store.Save(seed), "maximized placement seed saves");
            using (var session = new AppSession(backend))
            {
                var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
                try
                {
                    Check(window.WindowStartupLocation == WindowStartupLocation.Manual,
                        "restored main window uses manual placement");
                    Equal(expected.Left, window.Left, "main window restores resolved left");
                    Equal(expected.Top, window.Top, "main window restores resolved top");
                    Equal(expected.Width, window.Width, "main window restores resolved width");
                    Equal(expected.Height, window.Height, "main window restores resolved height");
                    Equal(WindowState.Maximized, window.WindowState,
                        "maximized restart sets WindowState after restoring normal bounds");
                    window.Left = 17;
                    window.Top = 19;
                    window.Width = 765;
                    window.Height = 505;
                    window.WindowState = WindowState.Minimized;
                    typeof(MainWindow)
                        .GetMethod("SavePersistedWindowPlacement", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(window, null);
                }
                finally
                {
                    window.Close();
                }
            }
            var persisted = new SettingsStore(backend).Load();
            Equal(seedLeft, persisted.MainWindowLeft, "minimized exit preserves original left");
            Equal(seedTop, persisted.MainWindowTop, "minimized exit preserves original top");
            Equal(seedWidth, persisted.MainWindowWidth, "minimized exit preserves original width");
            Equal(seedHeight, persisted.MainWindowHeight, "minimized exit preserves original height");
            Check(persisted.MainWindowIsMaximized, "minimized exit preserves the original maximized flag");
        }

        // Actual owner helper behavior on unshown windows: hidden/minimized owners are not attached
        // and the dialog stays reachable, standalone and centered.
        Check(!WindowAppearanceHelper.IsValidDialogOwner(true, WindowState.Minimized),
            "minimized main window is rejected as a dialog owner");
        using (var dialogSession = new AppSession(new InMemoryRegistryBackend()))
        {
            var owner = new Window { Width = 400, Height = 300, WindowState = WindowState.Minimized };
            var dialog = new SettingsWindow(null!, dialogSession);
            try
            {
                WindowAppearanceHelper.ApplyDialogOwner(dialog, owner);
                Check(dialog.Owner is null, "minimized/hidden owner is never attached to the dialog");
                Check(dialog.ShowInTaskbar, "dialog with a minimized/hidden owner stays reachable in the taskbar");
                Equal(WindowStartupLocation.CenterScreen, dialog.WindowStartupLocation,
                    "dialog with a minimized/hidden owner centers as a standalone window");
                WindowAppearanceHelper.ApplyDialogOwner(dialog, null);
                Check(dialog.Owner is null && dialog.ShowInTaskbar,
                    "null owner keeps the dialog standalone");
            }
            finally
            {
                dialog.Close();
                owner.Close();
            }
        }

        // Every non-selftest MainWindow dialog/prompt/progress call honors DialogOwner instead of
        // bypassing it with the main window instance.
        foreach (var file in new[] { "MainWindow.xaml.cs", "MainWindow.Commands.cs", "MainWindow.EdgeFeatures.cs" })
        {
            var code = Read("src", "HelloZip", file);
            Check(!System.Text.RegularExpressions.Regex.IsMatch(
                    code, @"MessageDialog\.(?:Info|Error|Confirm)\(\s*this\b"),
                file + " must not pass this as a MessageDialog owner");
            Check(!System.Text.RegularExpressions.Regex.IsMatch(
                    code, @"new\s+\w+Window\(\s*this\b"),
                file + " must not pass this as a WPF dialog owner");
            Check(!System.Text.RegularExpressions.Regex.IsMatch(
                    code, @"(?:ShowDialog|TextInputDialog\.Prompt|CreateLocalProgressWindow|CreateEngineProgressWindow)\(\s*this\b"),
                file + " must not pass this to a dialog/prompt/progress owner call");
        }
        var mainCode = Read("src", "HelloZip", "MainWindow.xaml.cs");
        Check(mainCode.Contains(
                "WindowPlacementHelper.ShouldPersistPlacement(TestUiMode, IsVisible, WindowState)",
                StringComparison.Ordinal),
            "MainWindow save path uses WindowPlacementHelper.ShouldPersistPlacement");
    }

    private static void PortableReadOnlyFallbackTempProfileAndSave()
    {
        var root = CreateTestRoot("portable-ro-temp");
        try
        {
            var appBase = Path.Combine(root, "portable-app");
            Directory.CreateDirectory(appBase);
            File.WriteAllText(Path.Combine(appBase, "portable.mode"), "1");
            var tempRoot = Path.Combine(root, "temp-root");
            var portablePrefix = Path.GetFullPath(appBase) + Path.DirectorySeparatorChar;
            RegistryWriteResult Probe(string directory)
            {
                var full = Path.GetFullPath(directory);
                if (full.StartsWith(portablePrefix, StringComparison.OrdinalIgnoreCase))
                    return RegistryWriteResult.Fail(RegistryOperationStatus.PermissionDenied, "simulated read-only portable folder");
                return PortableStorageResolver.ProbeWritableDirectory(directory);
            }

            var resolution = PortableStorageResolver.Resolve(appBase, tempRoot, Probe);
            Check(resolution.Mode == PortableStorageMode.TempFallback, "read-only portable folder must fall back to a temp profile");
            Check(resolution.Backend is FileRegistryBackend, "temp fallback uses the JSON file backend");
            Check(!string.IsNullOrEmpty(resolution.FallbackProfilePath) &&
                  resolution.FallbackProfilePath!.StartsWith(Path.GetFullPath(tempRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "fallback profile must live under the temp root");
            Check(resolution.FallbackProfilePath!.Contains(PortableStorageResolver.TempFallbackFolderName, StringComparison.Ordinal),
                "fallback profile uses the dedicated PortableFallback folder");
            Check(resolution.Reason is not null && resolution.Reason.Contains("simulated", StringComparison.Ordinal),
                "fallback reason is preserved for the notice");
            Check(!Directory.Exists(Path.Combine(appBase, "data")), "the read-only portable folder must not be created or written");

            bool savedValue;
            using (var session = new AppSession(resolution.Backend))
            {
                var changed = session.Settings.Clone();
                changed.ShowTypeColumn = !changed.ShowTypeColumn;
                savedValue = changed.ShowTypeColumn;
                Check(session.PersistSettings(changed), "saving settings through the temp fallback must succeed");
                Check(session.LastPersistResult.Succeeded, "persist result reports success for the temp fallback");
            }
            var reloaded = new SettingsStore(new FileRegistryBackend(resolution.FallbackProfilePath!)).Load();
            Check(reloaded.ShowTypeColumn == savedValue, "saved setting must persist in the temp profile");
            Check(!Directory.Exists(Path.Combine(appBase, "data")), "saving must never write into the portable folder");

            var again = PortableStorageResolver.Resolve(appBase, tempRoot, Probe);
            Check(again.Mode == PortableStorageMode.TempFallback && again.FallbackProfilePath == resolution.FallbackProfilePath,
                "temp fallback path must be stable for the same portable folder");
            using (var session2 = new AppSession(again.Backend))
                Check(session2.Settings.ShowTypeColumn == savedValue, "temp fallback profile is reloaded on the next launch");

            // Real filesystem probe: a regular file occupying the data path makes the portable
            // directory unusable without relying on ACLs or administrator permissions.
            var blockedBase = Path.Combine(root, "portable-blocked");
            Directory.CreateDirectory(blockedBase);
            File.WriteAllText(Path.Combine(blockedBase, "portable.mode"), "1");
            File.WriteAllText(Path.Combine(blockedBase, "data"), "blocker");
            var blockedResolution = PortableStorageResolver.Resolve(blockedBase, tempRoot, PortableStorageResolver.ProbeWritableDirectory);
            Check(blockedResolution.Mode == PortableStorageMode.TempFallback,
                "a non-directory data path must trigger temp fallback through the real writability probe");
            Check(!File.Exists(Path.Combine(blockedBase, "data", "profile.json")), "the blocker file must stay untouched");

            // Writable portable folder keeps the normal portable profile and no fallback.
            var writableBase = Path.Combine(root, "portable-writable");
            Directory.CreateDirectory(writableBase);
            File.WriteAllText(Path.Combine(writableBase, "portable.mode"), "1");
            var writable = PortableStorageResolver.Resolve(writableBase, tempRoot, PortableStorageResolver.ProbeWritableDirectory);
            Check(writable.Mode == PortableStorageMode.Portable && writable.FallbackProfilePath is null,
                "writable portable folder keeps the normal portable profile");
            Check(writable.Backend is FileRegistryBackend fileBackend &&
                  string.Equals(fileBackend.FilePath, Path.Combine(writableBase, "data", "profile.json"), StringComparison.OrdinalIgnoreCase),
                "writable portable backend points at <app>/data/profile.json");
            Check(!Directory.EnumerateFiles(Path.Combine(writableBase, "data"), ".hz-write-probe-*").Any(),
                "writability probe must clean up its temporary probe file");
        }
        finally
        {
            DeleteTestRoot(root);
        }
    }

    private static void PortableReadOnlyFallbackMemoryAndNotice()
    {
        EnsureWpfApplication();
        var root = CreateTestRoot("portable-ro-memory");
        var previousDiagnosticsProvider = MessageDialog.DiagnosticsProvider;
        try
        {
            var appBase = Path.Combine(root, "portable-app");
            var dataDir = Path.Combine(appBase, "data");
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(appBase, "portable.mode"), "1");
            var profile = Path.Combine(dataDir, "profile.json");
            var seed = new HelloZipSettings { ShowTypeColumn = true };
            Check(new SettingsStore(new FileRegistryBackend(profile)).Save(seed), "seed portable profile");
            var originalBytes = File.ReadAllBytes(profile);
            var tempRoot = Path.Combine(root, "temp-root");

            var resolution = PortableStorageResolver.Resolve(
                appBase, tempRoot, _ => RegistryWriteResult.Fail(RegistryOperationStatus.PermissionDenied, "simulated read-only filesystem"));
            Check(resolution.Mode == PortableStorageMode.ReadOnlyMemory,
                "fallback must use memory read-only when neither portable nor temp storage is writable");
            Check(resolution.Backend is ReadOnlyRegistryBackend, "read-only memory fallback uses the read-only backend wrapper");
            Check(!Directory.Exists(Path.Combine(tempRoot, "HelloZip")), "no temp directory should be created when the temp probe fails");
            using (var session = new AppSession(resolution.Backend))
            {
                Check(session.Settings.ShowTypeColumn, "readable existing portable settings are shown in read-only memory mode");
                var changed = session.Settings.Clone();
                changed.ShowTypeColumn = false;
                Check(!session.PersistSettings(changed), "settings save must be refused in read-only memory mode");
                Check(session.LastPersistResult.Status == RegistryOperationStatus.ReadOnly,
                    "read-only refusal reports RegistryOperationStatus.ReadOnly");
                Check(session.Settings.ShowTypeColumn, "in-memory settings stay unchanged after a refused save");
            }
            Check(File.ReadAllBytes(profile).SequenceEqual(originalBytes), "the original portable profile must stay byte-identical");

            // The resw keys exist in both languages and keep the required placeholders.
            var localization = new LocalizationService();
            localization.Apply("zh-Hans");
            Check(localization.Get("HelloZip/Portable.FallbackTitle", "__missing__") == "便携模式提示", "zh-Hans notice title");
            Check(localization.Get("HelloZip/Portable.FallbackTempMessage", "__missing__").Contains("临时配置", StringComparison.Ordinal) &&
                  localization.Get("HelloZip/Portable.FallbackTempMessage", "__missing__").Contains("{0}", StringComparison.Ordinal) &&
                  localization.Get("HelloZip/Portable.FallbackTempMessage", "__missing__").Contains("{1}", StringComparison.Ordinal),
                "zh-Hans temp fallback notice has path and reason placeholders");
            Check(localization.Get("HelloZip/Portable.FallbackReadOnlyMessage", "__missing__").Contains("只读模式", StringComparison.Ordinal),
                "zh-Hans read-only fallback notice");
            localization.Apply("en");
            Check(localization.Get("HelloZip/Portable.FallbackTitle", "__missing__") == "Portable mode notice", "en notice title");
            Check(localization.Get("HelloZip/Portable.FallbackTempMessage", "__missing__").Contains("temporary profile", StringComparison.Ordinal) &&
                  localization.Get("HelloZip/Portable.FallbackTempMessage", "__missing__").Contains("{0}", StringComparison.Ordinal) &&
                  localization.Get("HelloZip/Portable.FallbackTempMessage", "__missing__").Contains("{1}", StringComparison.Ordinal),
                "en temp fallback notice has path and reason placeholders");
            Check(localization.Get("HelloZip/Portable.FallbackReadOnlyMessage", "__missing__").Contains("read-only mode", StringComparison.Ordinal),
                "en read-only fallback notice");

            // MainWindow shows a non-blocking, dismissible banner and re-localizes it on language change.
            using var uiSession = new AppSession(new InMemoryRegistryBackend());
            Check(uiSession.PersistSettings(new HelloZipSettings { Language = "zh-Hans" }), "set UI language to zh-Hans");
            uiSession.ApplyResources();
            var window = new MainWindow(uiSession, AppOptions.Parse([]), new FakeArchiveEngine());
            try
            {
                window.ShowPortableFallbackNotice(resolution);
                Check(window.PortableFallbackBanner.Visibility == Visibility.Visible, "fallback notice banner is visible");
                var zhNotice = window.PortableFallbackNoticeText.Text;
                Check(zhNotice.Contains("只读模式", StringComparison.Ordinal) &&
                      zhNotice.Contains("simulated read-only filesystem", StringComparison.Ordinal),
                    "Chinese banner shows the read-only message and reason: " + zhNotice);

                var english = uiSession.Settings.Clone();
                english.Language = "en";
                Check(uiSession.PersistSettings(english), "switch UI language to en");
                var enNotice = window.PortableFallbackNoticeText.Text;
                Check(enNotice.Contains("read-only mode", StringComparison.Ordinal) &&
                      enNotice.Contains("simulated read-only filesystem", StringComparison.Ordinal),
                    "English banner re-localizes with the stored fallback state: " + enNotice);
                Check(!enNotice.Any(c => c >= '\u4e00' && c <= '\u9fff'), "English fallback banner must not contain CJK text");

                window.PortableFallbackDismissButton.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(window.PortableFallbackBanner.Visibility == Visibility.Collapsed,
                    "dismissing the notice hides the non-blocking banner");
                window.ShowPortableFallbackNotice(resolution);
                Check(window.PortableFallbackBanner.Visibility == Visibility.Visible,
                    "a new fallback notice re-shows the banner");
            }
            finally
            {
                window.Close();
                MessageDialog.DiagnosticsProvider = null;
            }
        }
        finally
        {
            MessageDialog.DiagnosticsProvider = previousDiagnosticsProvider;
            DeleteTestRoot(root);
        }
    }

    private static void LargeSelectionPathsFileHandoff()
    {
        var tempRoot = Path.GetTempPath();
        string CreateList(string content)
        {
            var path = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            File.WriteAllText(path, content, new UTF8Encoding(false));
            TrackTempEntry(path);
            return path;
        }
        var expected = new[]
        {
            @"C:\folder with spaces\quote""file.txt",
            @"\\?\C:\long\中文 文件.txt",
            @"C:\dir with trailing backslash\",
            "--leading-option.zip",
            @"relative\path.txt",
        };
        // Parse defers reading so a secondary single-instance process can forward the raw
        // arguments untouched; the primary resolves, merges and deletes the temp list.
            var listPath = CreateList(string.Join("\n", expected) + "\n");
            var parsed = AppOptions.Parse(["--compress", "--paths-file", listPath]);
            Check(parsed.Error is null, "valid --paths-file parses without inline paths: " + parsed.Error);
            Check(File.Exists(listPath), "parse must not read or delete the paths file before primary resolution");
            Equal(0, parsed.CommandPaths.Count, "paths stay deferred until ResolvePathsFile");
            var resolved = parsed.ResolvePathsFile();
            Check(resolved.Error is null, "valid path list resolves: " + resolved.Error);
            Check(!File.Exists(listPath), "ResolvePathsFile deletes the handoff file immediately after reading");
            Check(resolved.CommandPaths.SequenceEqual(expected),
                "resolved paths preserve exact lines including quotes, trailing backslash, -- prefix and Unicode");
            Check(resolved.Command == CliCommand.Compress && resolved.IsHeadlessCommand,
                "resolved options keep the shell compress command headless");
            Check(resolved.PathsFile is null, "resolved options clear PathsFile after the single consumption");
            var consumedAgain = resolved.ResolvePathsFile();
            Check(consumedAgain.Error is null && consumedAgain.PathsFile is null &&
                  consumedAgain.CommandPaths.SequenceEqual(expected) && !File.Exists(listPath),
                "a second ResolvePathsFile is a no-op after primary consumption");

            // Inline paths and CRLF list lines combine in order.
            var listPath2 = CreateList(string.Join("\r\n", expected) + "\r\n");
            var combined = AppOptions.Parse(["--hash", @"C:\inline.txt", "--paths-file", listPath2]).ResolvePathsFile();
            Check(combined.Error is null, "combined inline + list paths resolve: " + combined.Error);
            Equal(expected.Length + 1, combined.CommandPaths.Count, "combined path count");
            Equal(@"C:\inline.txt", combined.CommandPaths[0], "inline path stays first");
            Check(combined.CommandPaths.Skip(1).SequenceEqual(expected), "list paths follow inline paths in order");
            Check(!File.Exists(listPath2), "combined list file is deleted");

            // Missing, empty, invalid UTF-8 and invalid entry cases fail closed.
            var missing = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            var missingResolved = AppOptions.Parse(["--compress", "--paths-file", missing]).ResolvePathsFile();
            Check(missingResolved.Error is not null && missingResolved.CommandPaths.Count == 0,
                "missing path list reports an error");

            var emptyList = CreateList("");
            var emptyResolved = AppOptions.Parse(["--compress", "--paths-file", emptyList]).ResolvePathsFile();
            Check(emptyResolved.Error is not null, "empty path list is rejected");
            Check(!File.Exists(emptyList), "empty handoff list is deleted");

            var badUtf8 = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            File.WriteAllBytes(badUtf8, new byte[] { 0xC3, 0x28, 0x0A });
            TrackTempEntry(badUtf8);
            var badParsed = AppOptions.Parse(["--compress", "--paths-file", badUtf8]);
            Check(badParsed.Error is null && badParsed.CommandPaths.Count == 0 && File.Exists(badUtf8),
                "parse must not read or delete an invalid UTF-8 list; the primary instance resolves it");
            var badResolved = badParsed.ResolvePathsFile();
            Check(badResolved.Error is not null, "invalid UTF-8 path list is rejected");
            Check(!File.Exists(badUtf8), "invalid UTF-8 handoff list is deleted");

            var nulList = CreateList("C:\\bad\0name.txt\n");
            var nulResolved = AppOptions.Parse(["--compress", "--paths-file", nulList]).ResolvePathsFile();
            Check(nulResolved.Error is not null, "NUL path entry is rejected");
            Check(!File.Exists(nulList), "invalid-entry handoff list is deleted");

            // UTF-8 BOM is stripped; App path lists have no comment syntax ('#' lines stay literal)
            // and preserve spaces. Parsing still defers all file access to the primary instance.
            var bomList = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            TrackTempEntry(bomList);
            File.WriteAllBytes(bomList, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(
                "# literal hash path.txt\r\nC:\\folder with spaces\\bom.txt\n")).ToArray());
            var bomParsed = AppOptions.Parse(["--compress", "--paths-file", bomList]);
            Check(bomParsed.Error is null && bomParsed.CommandPaths.Count == 0 && File.Exists(bomList),
                "parse must not read or delete a UTF-8 BOM list");
            var bomResolved = bomParsed.ResolvePathsFile();
            Check(bomResolved.Error is null, "UTF-8 BOM path list resolves: " + bomResolved.Error);
            Check(bomResolved.CommandPaths.SequenceEqual(["# literal hash path.txt", @"C:\folder with spaces\bom.txt"]),
                "UTF-8 BOM is stripped; '#' is a literal path and spaces are preserved");
            Check(!File.Exists(bomList), "successfully consumed UTF-8 BOM handoff list is deleted");

            // Strict UTF-8: UTF-16/32 BOMs must be rejected rather than auto-detected.
            var badBomCases = new (string Label, byte[] Bytes)[]
            {
                ("utf16le", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("C:\\bom.txt\n")).ToArray()),
                ("utf16be", Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("C:\\bom.txt\n")).ToArray()),
                ("utf32le", new UTF32Encoding(false, true).GetPreamble().Concat(new UTF32Encoding(false, false).GetBytes("C:\\bom.txt\n")).ToArray()),
                ("utf32be", new UTF32Encoding(true, true).GetPreamble().Concat(new UTF32Encoding(true, false).GetBytes("C:\\bom.txt\n")).ToArray()),
            };
            foreach (var (label, bytes) in badBomCases)
            {
                var badBomList = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
                File.WriteAllBytes(badBomList, bytes);
                TrackTempEntry(badBomList);
                var badBomParsed = AppOptions.Parse(["--compress", "--paths-file", badBomList]);
                Check(badBomParsed.Error is null && File.Exists(badBomList),
                    $"{label}: parse must not touch the BOM list");
                var badBomResolved = badBomParsed.ResolvePathsFile();
                Check(badBomResolved.Error is not null && badBomResolved.Error.Contains("UTF-8", StringComparison.Ordinal) &&
                      badBomResolved.CommandPaths.Count == 0,
                    $"{label} BOM must be rejected as non-UTF-8 instead of auto-detected");
                Check(!File.Exists(badBomList), $"{label} invalid owned handoff list is deleted");
            }

            // 32 MiB exact size is accepted; 32 MiB + 1 is rejected and the owned list deleted.
            var exactSizeList = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            TrackTempEntry(exactSizeList);
            var maxLineBytes = new byte[32768];
            Array.Fill(maxLineBytes, (byte)'a');
            maxLineBytes[^1] = (byte)'\n';
            using (var stream = new FileStream(exactSizeList, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                for (var i = 0; i < 1024; i++)
                    stream.Write(maxLineBytes);
            }
            Equal(32L * 1024 * 1024, new FileInfo(exactSizeList).Length, "exact-size fixture is 32 MiB");
            var exactResolved = AppOptions.Parse(["--compress", "--paths-file", exactSizeList]).ResolvePathsFile();
            Check(exactResolved.Error is null, "32 MiB path list is accepted: " + exactResolved.Error);
            Equal(1024, exactResolved.CommandPaths.Count, "32 MiB list yields all 1024 lines");
            Equal(32767, exactResolved.CommandPaths[0].Length, "32 MiB list preserves full line length");
            Check(!File.Exists(exactSizeList), "accepted 32 MiB handoff list is deleted after consumption");

            var overSizeList = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            TrackTempEntry(overSizeList);
            using (var stream = new FileStream(overSizeList, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                for (var i = 0; i < 1024; i++)
                    stream.Write(maxLineBytes);
                stream.WriteByte((byte)'b');
            }
            Equal(32L * 1024 * 1024 + 1, new FileInfo(overSizeList).Length, "oversize fixture is 32 MiB + 1");
            var overResolved = AppOptions.Parse(["--compress", "--paths-file", overSizeList]).ResolvePathsFile();
            Check(overResolved.Error is not null && overResolved.CommandPaths.Count == 0,
                "32 MiB + 1 path list is rejected");
            Check(!File.Exists(overSizeList), "oversized owned handoff list is deleted");

            // App list count limit is independent of CLI combined input counting.
            var maxEntryList = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            TrackTempEntry(maxEntryList);
            File.WriteAllLines(maxEntryList, Enumerable.Range(0, 100_000).Select(i => "C:\\entry" + i), new UTF8Encoding(false));
            var maxEntryResolved = AppOptions.Parse(["--compress", "--paths-file", maxEntryList]).ResolvePathsFile();
            Check(maxEntryResolved.Error is null && maxEntryResolved.CommandPaths.Count == 100_000,
                "exactly 100000 listed paths are accepted: " + maxEntryResolved.Error);
            Check(!File.Exists(maxEntryList), "accepted 100000-entry handoff list is deleted");
            var tooManyEntries = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
            TrackTempEntry(tooManyEntries);
            File.WriteAllLines(tooManyEntries, Enumerable.Range(0, 100_001).Select(i => "C:\\entry" + i), new UTF8Encoding(false));
            var tooManyResolved = AppOptions.Parse(["--compress", "--paths-file", tooManyEntries]).ResolvePathsFile();
            Check(tooManyResolved.Error is not null && tooManyResolved.CommandPaths.Count == 0,
                "100001 listed paths are rejected");
            Check(!File.Exists(tooManyEntries), "over-limit owned handoff list is deleted");

            // Security: only plain hz-paths-*.lst files directly in the current user's temp root
            // may be read/deleted. Anything else is rejected without touching the file.
            var outsideRoot = CreateTestRoot("paths-file-security");
            try
            {
                var outside = Path.Combine(outsideRoot, "hz-paths-outside.lst");
                File.WriteAllText(outside, @"C:\x.txt");
                var outsideResolved = AppOptions.Parse(["--compress", "--paths-file", outside]).ResolvePathsFile();
                Check(outsideResolved.Error is not null, "path list outside the temp directory is rejected");
                Check(File.Exists(outside), "rejected outside file must not be deleted");

                var wrongName = Path.Combine(tempRoot, "user-notes-" + Guid.NewGuid().ToString("N") + ".txt");
                File.WriteAllText(wrongName, @"C:\x.txt");
                TrackTempEntry(wrongName);
                var wrongNameResolved = AppOptions.Parse(["--compress", "--paths-file", wrongName]).ResolvePathsFile();
                Check(wrongNameResolved.Error is not null, "file without the hz-paths-*.lst name is rejected");
                Check(File.Exists(wrongName), "wrong-name file must not be deleted");

                var dirNamedList = Path.Combine(tempRoot, "hz-paths-" + Guid.NewGuid().ToString("N") + ".lst");
                Directory.CreateDirectory(dirNamedList);
                TrackTempEntry(dirNamedList);
                var dirResolved = AppOptions.Parse(["--compress", "--paths-file", dirNamedList]).ResolvePathsFile();
                Check(dirResolved.Error is not null, "directory named like a path list is rejected");
                Check(Directory.Exists(dirNamedList), "rejected directory must not be deleted");
            }
            finally
            {
                DeleteTestRoot(outsideRoot);
            }
    }

    private static void PasswordBookReadOnlyUiAndRebuild()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var errors = new List<(string Message, string Title)>();
        var confirms = new List<(string Message, string Title)>();
        var confirmResult = false;
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ConfirmSink = (message, title) =>
        {
            confirms.Add((message, title));
            return confirmResult;
        };
        static int Occurrences(string text, string value)
        {
            if (string.IsNullOrEmpty(value))
                return 0;
            var count = 0;
            for (var index = 0; (index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length)
                count++;
            return count;
        }
        try
        {
            var backend = new InMemoryRegistryBackend();
            const string oldCipher = "!!!not-base64!!!";
            backend.SetString("Software\\HelloZip\\PasswordBook", "EntriesProtected", oldCipher);
            using var session = new AppSession(backend);
            Check(session.PasswordBook.ProtectedLoadFailed, "unreadable protected ciphertext enters read-only state");

            // Settings summary must not misreport an unreadable book as "0 passwords".
            var settings = new SettingsWindow(null!, session);
            try
            {
                Equal(LocalizationService.T("Settings.PasswordBookUnreadable", "密码本无法解密（只读）"),
                    settings.PasswordBookSummaryText.Text,
                    "settings page shows the read-only/undecryptable summary instead of a misleading count");
            }
            finally
            {
                settings.Close();
            }

            var window = new PasswordBookWindow(null!, session);
            try
            {
                Check(window.ReadOnlyBanner.Visibility == Visibility.Visible,
                    "read-only banner is visible for an unreadable protected password book");
                Check((window.ReadOnlyBannerText.Text.Contains("只读", StringComparison.Ordinal) ||
                       window.ReadOnlyBannerText.Text.Contains("read-only", StringComparison.OrdinalIgnoreCase)) &&
                      window.ReadOnlyBannerText.Text.Contains(session.PasswordBook.ProtectedLoadError ?? "\0", StringComparison.Ordinal),
                    "read-only banner explains the state and includes the load error: " + window.ReadOnlyBannerText.Text);
                Check(!window.AddButton.IsEnabled && !window.EditButton.IsEnabled &&
                      !window.DeleteButton.IsEnabled && !window.MoveUpButton.IsEnabled &&
                      !window.MoveDownButton.IsEnabled,
                    "edit controls are disabled in read-only mode");

                // OK still surfaces the real reason instead of the generic save failure text.
                window.OkButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Equal(1, errors.Count, "saving a read-only book reports the save failure");
                Check(errors[0].Message.Contains(session.PasswordBook.ProtectedLoadError ?? "\0", StringComparison.Ordinal),
                    "save failure includes the real read-only reason: " + errors[0].Message);
                Equal(1, Occurrences(errors[0].Message, session.PasswordBook.ProtectedLoadError ?? "\0"),
                    "decrypt-failure save error includes the reason exactly once");
                Equal(oldCipher, backend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected"),
                    "failed read-only save leaves the original ciphertext untouched");
                errors.Clear();

                // Rebuild requires explicit confirmation: declining changes nothing.
                confirmResult = false;
                window.RebuildButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Equal(1, confirms.Count, "rebuild asks for confirmation first");
                Equal(oldCipher, backend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected"),
                    "declining confirmation leaves the old ciphertext untouched");
                Check(window.ReadOnlyBanner.Visibility == Visibility.Visible, "declined rebuild keeps the read-only state");

                // Confirming rebuild replaces the unreadable ciphertext and clears read-only mode.
                confirmResult = true;
                window.RebuildButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Equal(2, confirms.Count, "rebuild asks for confirmation again on retry");
                Check(!session.PasswordBook.ProtectedLoadFailed, "confirmed rebuild clears the read-only state");
                var newCipher = backend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected");
                Check(!string.IsNullOrEmpty(newCipher) && newCipher != oldCipher,
                    "confirmed rebuild writes a fresh protected value");
                Equal(string.Empty, backend.GetString("Software\\HelloZip\\PasswordBook", "Entries") ?? string.Empty,
                    "rebuild leaves no legacy plaintext value");
                Check(window.ReadOnlyBanner.Visibility == Visibility.Collapsed, "rebuild hides the read-only banner");
                Check(window.AddButton.IsEnabled && window.EditButton.IsEnabled && window.DeleteButton.IsEnabled,
                    "rebuild re-enables editing controls");
                Equal(0, errors.Count, "successful rebuild reports no error");
            }
            finally
            {
                window.Close();
            }

            // Read failure (not decrypt failure): the backend cannot read the value. Load returns
            // a read-only empty list without legacy fallback, and every UI surface says "read".
            var readFailInner = new InMemoryRegistryBackend();
            readFailInner.SetString("Software\\HelloZip\\PasswordBook", "Entries",
                PasswordBookStore.Serialize([new PasswordEntry("legacy-visible", "legacy-secret")]));
            using var readFailSession = new AppSession(new ReadFailingRegistryBackend(readFailInner));
            Check(readFailSession.PasswordBook.ProtectedLoadFailed && readFailSession.PasswordBook.ProtectedReadFailed,
                "backend read failure enters the read-only state and is flagged as a read failure");
            Check(readFailSession.PasswordBook.Load().Count == 0,
                "read failure returns a read-only empty list instead of legacy plaintext entries");
            var readFailSettings = new SettingsWindow(null!, readFailSession);
            try
            {
                Equal(LocalizationService.T("Settings.PasswordBookReadFailed", "密码本读取失败（只读）"),
                    readFailSettings.PasswordBookSummaryText.Text,
                    "settings summary distinguishes a read failure from a decryption failure");
            }
            finally
            {
                readFailSettings.Close();
            }
            var readFailWindow = new PasswordBookWindow(null!, readFailSession);
            try
            {
                var banner = readFailWindow.ReadOnlyBannerText.Text;
                Check((banner.Contains("无法读取密码本配置", StringComparison.Ordinal) ||
                       banner.Contains("Could not read the password book configuration", StringComparison.OrdinalIgnoreCase)) &&
                      !banner.Contains("只显示旧版明文", StringComparison.Ordinal) &&
                      !banner.Contains("legacy plaintext", StringComparison.OrdinalIgnoreCase) &&
                      banner.Contains("simulated read failure", StringComparison.Ordinal),
                    "read-failure banner uses read-failure wording and includes the backend reason: " + banner);
                var readLegacyBefore = readFailInner.GetString("Software\\HelloZip\\PasswordBook", "Entries");
                Check(!string.IsNullOrEmpty(readLegacyBefore), "read-failure fixture keeps its original legacy record");
                var errorsBeforeReadOk = errors.Count;
                readFailWindow.OkButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Equal(errorsBeforeReadOk + 1, errors.Count, "OK on a read-failure book reports the save failure once");
                var readReason = readFailSession.PasswordBook.ProtectedLoadError ?? "\0";
                Check(errors[^1].Message.Contains(readReason, StringComparison.Ordinal) &&
                      Occurrences(errors[^1].Message, readReason) == 1,
                    "read-failure save error includes the read reason exactly once");
                Equal(readLegacyBefore, readFailInner.GetString("Software\\HelloZip\\PasswordBook", "Entries"),
                    "read-failure OK click leaves the original record untouched");
                Check(!errors.Skip(errorsBeforeReadOk).Any(error =>
                        error.Message.Contains("legacy-secret", StringComparison.Ordinal) ||
                        error.Title.Contains("legacy-secret", StringComparison.Ordinal)),
                    "read-failure dialog must not echo stored entry passwords");
                Check(readFailWindow.ReadOnlyBanner.Visibility == Visibility.Visible,
                    "failed read-only OK keeps the banner visible");
            }
            finally
            {
                readFailWindow.Close();
            }

            // Save failure on a readable book: backend refuses writes, original protected value remains.
            var saveFailInner = new InMemoryRegistryBackend();
            var seedStore = new PasswordBookStore(saveFailInner);
            Check(seedStore.Save([new PasswordEntry("fictional-site", "fictional-password-77")]),
                "fictional password book seed saves for the save-failure fixture");
            var originalProtected = saveFailInner.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected");
            Check(!string.IsNullOrEmpty(originalProtected), "seed protected record exists");
            using var saveFailSession = new AppSession(new SimulatedReadOnlyRegistryBackend(saveFailInner));
            Check(!saveFailSession.PasswordBook.ProtectedLoadFailed,
                "readable password book loads before the simulated write failure");
            var saveFailWindow = new PasswordBookWindow(null!, saveFailSession);
            try
            {
                var saveErrorsBefore = errors.Count;
                saveFailWindow.OkButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Equal(saveErrorsBefore + 1, errors.Count, "save failure reports one error");
                Check(errors[^1].Message.Contains("simulated read-only profile", StringComparison.Ordinal) &&
                      Occurrences(errors[^1].Message, "simulated read-only profile") == 1,
                    "save failure includes the backend reason exactly once");
                Equal(originalProtected, saveFailInner.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected"),
                    "failed save leaves the original protected record untouched");
                Check(!errors.Skip(saveErrorsBefore).Any(error =>
                        error.Message.Contains("fictional-password-77", StringComparison.Ordinal) ||
                        error.Title.Contains("fictional-password-77", StringComparison.Ordinal)),
                    "save failure dialog must not echo entry passwords");
            }
            finally
            {
                saveFailWindow.Close();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            ResetFlowTestHooks();
        }
    }

    private static void PasswordDialogsClearInputsOnClose()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var dialogErrors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => dialogErrors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        var root = CreateTestRoot("password-dialog-clear");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            const string secret = "dialog-secret-2026";

            var entryDialog = new PasswordEntryDialog(null!, "title", "name", secret);
            try
            {
                Equal(secret, entryDialog.PasswordInput.Password, "entry dialog keeps the masked password");
                Equal(string.Empty, entryDialog.PasswordPlain.Text, "hidden plain-text box is not mirrored");
                entryDialog.ShowPasswordCheck.IsChecked = true;
                Equal(secret, entryDialog.PasswordPlain.Text, "showing the password copies it once to the visible box");
                entryDialog.ShowPasswordCheck.IsChecked = false;
                Check(entryDialog.PasswordPlain.Text.Length == 0, "hiding the password clears the plain-text box");
                Equal(secret, entryDialog.PasswordInput.Password, "hiding keeps the masked password after clearing plaintext");
            }
            finally
            {
                entryDialog.Close();
            }
            Check(entryDialog.PasswordInput.Password.Length == 0 && entryDialog.PasswordPlain.Text.Length == 0,
                "closing PasswordEntryDialog clears both password controls");

            var archivePath = Path.Combine(root, "sample.zip");
            File.WriteAllText(archivePath, "placeholder");
            var extractWindow = new ExtractWindow(null, session, archivePath, null, false, secret);
            try
            {
                Equal(secret, extractWindow.PasswordInput.Password, "extract window receives the initial password in the masked box");
                Equal(string.Empty, extractWindow.PasswordPlain.Text, "extract window hidden plain-text box is not mirrored");
                extractWindow.ShowPasswordCheck.IsChecked = true;
                Equal(secret, extractWindow.PasswordPlain.Text, "extract window showing mirrors the masked password");
                extractWindow.ShowPasswordCheck.IsChecked = false;
                Check(extractWindow.PasswordPlain.Text.Length == 0, "extract window hiding clears the plain-text box");
                Equal(secret, extractWindow.PasswordInput.Password, "extract window hiding keeps the masked password");
            }
            finally
            {
                extractWindow.Close();
            }
            Check(extractWindow.PasswordInput.Password.Length == 0 && extractWindow.PasswordPlain.Text.Length == 0,
                "closing ExtractWindow clears both password controls");

            var input = Path.Combine(root, "input.txt");
            File.WriteAllText(input, "payload");
            var createWindow = new CreateArchiveWindow(null, session, [input]);
            try
            {
                createWindow.PasswordInput.Password = secret;
                Check(createWindow.PasswordInput.Password == secret, "create window masked input holds the password");
                Equal(string.Empty, createWindow.PasswordPlain.Text, "create window hidden plain-text box is not mirrored");
                createWindow.ShowPasswordCheck.IsChecked = true;
                Equal(secret, createWindow.PasswordPlain.Text, "showing the password mirrors the visible box");
                createWindow.ShowPasswordCheck.IsChecked = false;
                Check(createWindow.PasswordPlain.Text.Length == 0, "hiding the password clears the plain-text box");
                Equal(secret, createWindow.PasswordInput.Password, "hiding keeps the masked password in create window");
            }
            finally
            {
                createWindow.Close();
            }
            Check(createWindow.PasswordInput.Password.Length == 0 && createWindow.PasswordPlain.Text.Length == 0,
                "closing CreateArchiveWindow clears both password controls");

            // Focus transfer policy: only the editor that actually held keyboard focus moves;
            // focus on other controls is never stolen when toggling visibility.
            Check(PasswordRevealFocus.ShouldTransfer(true, true, false), "show moves focus from focused masked editor");
            Check(!PasswordRevealFocus.ShouldTransfer(true, false, false), "show keeps focus outside when masked editor unfocused");
            Check(!PasswordRevealFocus.ShouldTransfer(true, false, true), "show ignores stale plaintext focus");
            Check(PasswordRevealFocus.ShouldTransfer(false, false, true), "hide moves focus from focused plaintext editor");
            Check(!PasswordRevealFocus.ShouldTransfer(false, false, false), "hide keeps focus outside when plaintext editor unfocused");
            Check(!PasswordRevealFocus.ShouldTransfer(false, true, false), "hide ignores masked focus");
            Check(!ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, entryDialog.PasswordPlain) &&
                  !ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, entryDialog.PasswordInput) &&
                  !ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, extractWindow.PasswordPlain) &&
                  !ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, extractWindow.PasswordInput) &&
                  !ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, createWindow.PasswordPlain) &&
                  !ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, createWindow.PasswordInput),
                "unfocused unshown dialogs do not acquire keyboard focus on toggle");
            Check(dialogErrors.Count == 0, "password toggle test emits no error dialog");
            Check(dialogErrors.All(error =>
                    !error.Message.Contains(secret, StringComparison.Ordinal) &&
                    !error.Title.Contains(secret, StringComparison.Ordinal)),
                "password dialog errors never echo input content");

            var repoRoot = FindRepoRoot();
            foreach (var fileName in new[] { "PasswordEntryDialog.xaml.cs", "CreateArchiveWindow.xaml.cs", "ExtractWindow.xaml.cs" })
            {
                var code = File.ReadAllText(Path.Combine(repoRoot, "src", "HelloZip", "Windows", fileName));
                var start = code.IndexOf("private void ShowPassword_Changed", StringComparison.Ordinal);
                Check(start >= 0, fileName + " defines ShowPassword_Changed");
                var next = code.IndexOf("private void ", start + 10, StringComparison.Ordinal);
                var handler = next > start ? code[start..next] : code[start..];
                Check(handler.Contains("PasswordRevealFocus.ShouldTransfer(", StringComparison.Ordinal) &&
                      handler.Contains("IsKeyboardFocusWithin", StringComparison.Ordinal) &&
                      handler.Contains("if (transferFocus)", StringComparison.Ordinal),
                    fileName + " must transfer focus only when the previous editor held keyboard focus");
            }
        }
        finally
        {
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void PasswordRevealFocusTransfersAcrossClickToggleAndSpaceR8D5()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root = CreateTestRoot("r8-d5-pwd-focus");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var archivePath = Path.Combine(root, "sample.zip");
            var input = Path.Combine(root, "input.txt");
            File.WriteAllText(archivePath, "placeholder");
            File.WriteAllText(input, "payload");
            const string fictional = "fictional-r8d5-pass";

            static void RaiseGotFocus(Window window, IInputElement? oldFocus, IInputElement newFocus)
            {
                var args = new System.Windows.Input.KeyboardFocusChangedEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    Environment.TickCount,
                    oldFocus,
                    newFocus)
                {
                    RoutedEvent = System.Windows.Input.Keyboard.GotKeyboardFocusEvent,
                    Source = newFocus,
                };
                window.RaiseEvent(args);
            }

            static void RaiseKey(UIElement target, System.Windows.Input.Key key)
            {
                var source = PresentationSource.FromVisual(target)
                    ?? new System.Windows.Interop.HwndSource(0, 0, 0, 0, 0, 0, 0, "probe", IntPtr.Zero);
                try
                {
                    var args = new System.Windows.Input.KeyEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice,
                        source,
                        Environment.TickCount,
                        key)
                    {
                        RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent,
                        Source = target,
                    };
                    target.RaiseEvent(args);
                }
                finally
                {
                    if (PresentationSource.FromVisual(target) is null && source is IDisposable d)
                        d.Dispose();
                }
            }

            static void RaiseMouseLeftDown(UIElement target)
            {
                var args = new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,
                    System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                    Source = target,
                };
                target.RaiseEvent(args);
            }

            static void VerifyTracker(
                string label,
                Window window,
                CheckBox toggle,
                PasswordBox masked,
                TextBox plain,
                UIElement other)
            {
                var field = window.GetType().GetField("_revealFocus", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new InvalidOperationException(label + ": _revealFocus field missing");
                var tracker = (PasswordRevealFocusTracker)(field.GetValue(window)
                    ?? throw new InvalidOperationException(label + ": _revealFocus is null"));

                // 1a. Mouse click on toggle while masked editor held focus -> transfer to plaintext editor
                RaiseGotFocus(window, other, masked);
                RaiseMouseLeftDown(toggle);
                RaiseGotFocus(window, masked, toggle);
                var (m1, p1, r1) = tracker.Consume(false, false);
                Check(PasswordRevealFocus.ShouldTransfer(true, m1, p1) && r1 is null,
                    label + " mouse click (masked -> show) must transfer to PasswordPlain");

                // 1b. Mouse click on toggle while plaintext editor held focus -> transfer to masked editor
                RaiseGotFocus(window, toggle, plain);
                RaiseMouseLeftDown(toggle);
                RaiseGotFocus(window, plain, toggle);
                var (m2, p2, r2) = tracker.Consume(false, false);
                Check(PasswordRevealFocus.ShouldTransfer(false, m2, p2) && r2 is null,
                    label + " mouse click (plain -> hide) must transfer to PasswordInput");

                // 1c. Mouse click on toggle while another control held focus -> do NOT transfer to
                // the password editor and do NOT force focus back onto the unrelated control.
                RaiseGotFocus(window, masked, other);
                RaiseMouseLeftDown(toggle);
                RaiseGotFocus(window, other, toggle);
                var (m3, p3, r3) = tracker.Consume(false, false);
                Check(!PasswordRevealFocus.ShouldTransfer(true, m3, p3) && r3 is null,
                    label + " mouse click (other control -> show) must let focus leave naturally without restoring the unrelated control");

                // 2a. UIA TogglePattern when focus jumped to toggle (no Tab/Space/Pointer) from masked editor
                RaiseGotFocus(window, other, masked);
                RaiseGotFocus(window, masked, toggle);
                var peer = new System.Windows.Automation.Peers.CheckBoxAutomationPeer(toggle);
                var toggleProvider = (System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(
                    System.Windows.Automation.Peers.PatternInterface.Toggle);
                // Direct Consume check for UIA jump from masked
                var (m4, p4, r4) = tracker.Consume(false, false);
                Check(PasswordRevealFocus.ShouldTransfer(true, m4, p4) && r4 is null,
                    label + " UIA focus jump (masked -> show) must transfer to PasswordPlain");

                // 2b. Real UIA TogglePattern toggles checkbox and clears plaintext on hide
                masked.Password = fictional;
                toggleProvider.Toggle();
                Equal(true, toggle.IsChecked == true, label + " UIA Toggle must check ShowPasswordCheck");
                Equal(fictional, plain.Text, label + " UIA Toggle show must mirror password");
                toggleProvider.Toggle();
                Equal(false, toggle.IsChecked == true, label + " UIA Toggle must uncheck ShowPasswordCheck");
                Equal(string.Empty, plain.Text, label + " UIA Toggle hide must clear PasswordPlain");
                Equal(fictional, masked.Password, label + " UIA Toggle hide must keep masked password");

                // 2c. UIA focus jump from another control (even shortly after an earlier Tab that landed on other)
                // must NOT steal focus to the password editor or yank focus back onto the unrelated control.
                RaiseKey(window, System.Windows.Input.Key.Tab);
                RaiseGotFocus(window, masked, other);
                RaiseGotFocus(window, other, toggle);
                var (m5, p5, r5) = tracker.Consume(false, false);
                Check(!PasswordRevealFocus.ShouldTransfer(true, m5, p5) && r5 is null,
                    label + " UIA focus jump (other control) must not force focus back onto the unrelated control");

                // 2d. UIA Toggle without moving focus away from live masked editor
                var (m6, p6, r6) = tracker.Consume(liveMaskedHasFocus: true, livePlainHasFocus: false);
                Check(PasswordRevealFocus.ShouldTransfer(true, m6, p6) && r6 is null,
                    label + " UIA Toggle with live masked focus must transfer to PasswordPlain");

                // 3. Keyboard Tab to toggle + Space -> stay on checkbox
                RaiseGotFocus(window, other, masked);
                RaiseKey(window, System.Windows.Input.Key.Tab);
                RaiseGotFocus(window, masked, toggle);
                RaiseKey(toggle, System.Windows.Input.Key.Space);
                var (m7, p7, r7) = tracker.Consume(false, false);
                Check(!PasswordRevealFocus.ShouldTransfer(true, m7, p7) && r7 is null,
                    label + " keyboard Space activation must keep focus on ShowPasswordCheck");

                // 4. Space directly after toggle already focused -> stay on checkbox
                RaiseKey(toggle, System.Windows.Input.Key.Space);
                var (m8, p8, r8) = tracker.Consume(false, false);
                Check(!PasswordRevealFocus.ShouldTransfer(false, m8, p8) && r8 is null,
                    label + " repeated Space activation must keep focus on ShowPasswordCheck");

                // 5. Cancelled pointer click does not leak pending restore target
                RaiseGotFocus(window, toggle, other);
                RaiseMouseLeftDown(toggle);
                var up = new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,
                    System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                    Source = toggle,
                };
                toggle.RaiseEvent(up);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Check(toggle.Focusable, label + " toggle Focusable must be restored after pointer click");
                var (m9, p9, r9) = tracker.Consume(false, false);
                Check(!m9 && !p9 && r9 is null,
                    label + " cancelled pointer click must clear pending capture state");
            }

            // Exercise PasswordEntryDialog
            var entry = new PasswordEntryDialog(null!, "title", "name", "");
            try
            {
                VerifyTracker("PasswordEntryDialog", entry, entry.ShowPasswordCheck, entry.PasswordInput, entry.PasswordPlain, entry.NameBox);
            }
            finally
            {
                entry.Close();
            }

            // Exercise ExtractWindow
            var extract = new ExtractWindow(null, session, archivePath, null, false, "");
            try
            {
                VerifyTracker("ExtractWindow", extract, extract.ShowPasswordCheck, extract.PasswordInput, extract.PasswordPlain, extract.DestinationBox);
            }
            finally
            {
                extract.Close();
            }

            // Exercise CreateArchiveWindow
            var create = new CreateArchiveWindow(null, session, [input]);
            try
            {
                VerifyTracker("CreateArchiveWindow", create, create.ShowPasswordCheck, create.PasswordInput, create.PasswordPlain, create.TargetFolderBox);
            }
            finally
            {
                create.Close();
            }

            // Static contract: all three dialogs wire PasswordRevealFocusTracker and RestoreFocus
            var repoRoot = FindRepoRoot();
            foreach (var fileName in new[] { "PasswordEntryDialog.xaml.cs", "CreateArchiveWindow.xaml.cs", "ExtractWindow.xaml.cs" })
            {
                var code = File.ReadAllText(Path.Combine(repoRoot, "src", "HelloZip", "Windows", fileName));
                Check(code.Contains("new PasswordRevealFocusTracker(this, ShowPasswordCheck, PasswordInput, PasswordPlain)", StringComparison.Ordinal),
                    fileName + " must wire PasswordRevealFocusTracker");
                Check(code.Contains("_revealFocus.Consume(", StringComparison.Ordinal) &&
                      code.Contains("PasswordRevealFocusTracker.RestoreFocus(", StringComparison.Ordinal),
                    fileName + " must consume captured focus and restore non-editor targets");
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void CredentialLifecycleStaticContracts()
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));

        // CRED-04: CLI clears HZ_PASSWORD from the current process after reading it.
        var cli = Read("src", "HelloZip.Cli", "CliApplication.cs");
        var readEnv = cli.IndexOf("Environment.GetEnvironmentVariable(\"HZ_PASSWORD\")", StringComparison.Ordinal);
        var clearEnv = cli.IndexOf("Environment.SetEnvironmentVariable(\"HZ_PASSWORD\", null)", StringComparison.Ordinal);
        Check(readEnv >= 0 && clearEnv > readEnv,
            "CLI must clear HZ_PASSWORD from the process environment right after reading it");

        // CRED-04: protocol frame byte[] buffers are zeroed on write and after parsing a read frame.
        var protocol = Read("src", "HelloZip.Core", "Worker", "WorkerProtocol.cs");
        var writeStart = protocol.IndexOf("public async Task WriteAsync", StringComparison.Ordinal);
        var readStart = protocol.IndexOf("public async Task<JsonElement?> ReadAsync", StringComparison.Ordinal);
        Check(writeStart >= 0 && readStart > writeStart, "WorkerProtocol must define WriteAsync before ReadAsync");
        Check(protocol[writeStart..readStart].Contains("CryptographicOperations.ZeroMemory(bytes)", StringComparison.Ordinal),
            "protocol write path must zero serialized frame buffers");
        Check(protocol[readStart..].Contains("CryptographicOperations.ZeroMemory(bytes)", StringComparison.Ordinal),
            "protocol read path must zero the received frame buffer after parsing");
        var connection = Read("src", "HelloZip.Core", "Worker", "WorkerConnection.cs");
        Check(connection.Contains("CryptographicOperations.ZeroMemory(frame)", StringComparison.Ordinal),
            "host request frames must be zeroed after sending");
    }

    private static void VirtualFolderRenameFailsFastAndArchiveAddressValidation()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());

        // Pure prefix existence helper (UI-10 archive sub-path): a prefix exists only when an
        // explicit directory entry or a child path backs it; a missing sub-path is not a folder.
        var projected = new List<EntryInfo>
        {
            TestEntry(3, "dir/file.txt", size: 1),
            TestEntry(4, "other/", isDirectory: true),
            TestEntry(5, "plain-file", size: 1),
        };
        Check(ArchiveSessionController.ArchivePrefixExists(projected, string.Empty), "the archive root always exists");
        Check(ArchiveSessionController.ArchivePrefixExists(projected, "dir/"), "a prefix implied by child files exists");
        Check(ArchiveSessionController.ArchivePrefixExists(projected, "other/"), "an explicit directory entry exists");
        Check(ArchiveSessionController.ArchivePrefixExists(projected, "DIR/"), "prefix existence is case-insensitive");
        Check(!ArchiveSessionController.ArchivePrefixExists(projected, "missing/"), "a missing archive sub-path does not exist");
        Check(!ArchiveSessionController.ArchivePrefixExists(projected, "di/"), "a partial segment is not a folder");
        Check(!ArchiveSessionController.ArchivePrefixExists(projected, "plain-file/"),
            "a file entry with exactly the requested path is not an existing folder");
        Check(!ArchiveSessionController.ArchivePrefixExists(projected, "dir/file.txt/"),
            "a file path must not be mistaken for its own folder prefix");

        var root = CreateTestRoot("mainwindow-virtual-rename");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var archivePath = Path.Combine(root, "virtual.zip");
            var engine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => new FakeArchiveSession
                {
                    FormatName = "zip",
                    Entries = [TestEntry(1, "dir/file.txt", size: 1)],
                },
            };
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                window.TestUiMode = true;
                var errors = new List<(string Message, string Title)>();
                window.ErrorNoticeSink = (message, title) => errors.Add((message, title));
                MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
                MessageDialog.InfoSink = (_, _) => { };
                var open = window.OpenArchiveWithPromptAsync(archivePath);
                PumpUntil(open);
                Check(open.GetAwaiter().GetResult(), "the archive opens");
                Check(ViewNamesOf(window).SequenceEqual(["dir"]), "the implicit directory is projected as a virtual folder");
                Equal(LocalizationService.T("Main.MoreArchiveInfo", "压缩包信息"), window.MoreMenuItem("properties")!.Header,
                    "archive mode labels the properties action as archive info");

                window.SelectFileByName("dir");
                Check(!window.MoreMenuItem("rename")!.IsEnabled, "UI-07: rename is disabled for a virtual folder without an archive entry");
                window.RenameSelectedCore();
                Equal(Visibility.Collapsed, window.RenameBar.Visibility, "UI-07: no rename editor is left dangling for a virtual folder");
                Check(typeof(MainWindow).GetField("_renameTarget", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window) is null,
                    "no rename target is set for the rejected virtual folder");
                Equal(0, engine.RenameCalls, "no archive rename is attempted");
                Check(errors.Count == 1, "one explicit explanation is shown");
                Equal(LocalizationService.T("Cmd.RenameVirtualMissing", "该文件夹由压缩包中的文件路径推导而来，没有独立的目录条目，无法重命名。"), errors[0].Message,
                    "the explanation states why the virtual folder cannot be renamed");

                var controller = ControllerOf(window);
                var expectedAddress = window.AddressTextBox.Text;
                var missingTask = (Task)typeof(MainWindow)
                    .GetMethod("NavigateToAddressCoreAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(window, [archivePath + " :: /missing", false])!;
                PumpUntil(missingTask);
                Equal(string.Empty, controller.ArchivePrefix, "UI-10: a nonexistent archive sub-path is not entered or shown as an empty folder");
                Check(ViewNamesOf(window).SequenceEqual(["dir"]), "the previous archive view is kept after rejecting a missing sub-path");
                Check(errors.Any(error => error.Message == LocalizationService.F("Msg.ArchiveFolderNotFound", "压缩包内不存在文件夹：{0}", "missing")),
                    "a clear folder-not-found error is shown for the missing sub-path");
                Equal(expectedAddress, window.AddressTextBox.Text, "the address bar is restored to the current archive folder");

                var validTask = (Task)typeof(MainWindow)
                    .GetMethod("NavigateToAddressCoreAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(window, [archivePath + " :: /dir", false])!;
                PumpUntil(validTask);
                Equal("dir/", controller.ArchivePrefix, "an existing archive sub-path still navigates");
                Check(ViewNamesOf(window).SequenceEqual(["file.txt"]), "the existing sub-folder's file is shown");
            }
            finally
            {
                window.Close();
                ResetFlowTestHooks();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void SortAndRefreshPreserveSelection()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root = CreateTestRoot("mainwindow-selection-restore");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
            try
            {
                window.TestUiMode = true;
                var errors = new List<(string Message, string Title)>();
                window.ErrorNoticeSink = (message, title) => errors.Add((message, title));
                foreach (var name in new[] { "alpha.txt", "beta.txt", "gamma.txt" })
                    File.WriteAllText(Path.Combine(root, name), name, new UTF8Encoding(false));
                var load = window.LoadFileSystemAsync(root);
                PumpUntil(load);
                Check(load.GetAwaiter().GetResult(), "the test directory loads");
                window.SelectFilesByName("alpha.txt", "gamma.txt");
                Check(SelectedNamesOf(window).OrderBy(name => name).SequenceEqual(["alpha.txt", "gamma.txt"]),
                    "two rows are selected before sorting");

                // Same-key ApplySort (the ItemsSource is cleared and rebuilt).
                InvokeAndPump(window, "ApplySort");
                Check(SelectedNamesOf(window).OrderBy(name => name).SequenceEqual(["alpha.txt", "gamma.txt"]),
                    "UI-08: ApplySort restores the selected rows after rebuilding ItemsSource");

                // Different sort key/order (simulates clicking the Size column header).
                typeof(MainWindow).GetField("_sortKey", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, "Size");
                typeof(MainWindow).GetField("_sortAscending", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, false);
                InvokeAndPump(window, "ApplySort");
                Check(SelectedNamesOf(window).OrderBy(name => name).SequenceEqual(["alpha.txt", "gamma.txt"]),
                    "UI-08: sorting by another column keeps the same selected rows");
                Check(window.SelectionCountText.Text.Contains('2'), "the status line reflects the restored selection count");

                // Refresh of the same directory (new view-model instances; logical path keys).
                var reload = window.LoadFileSystemAsync(root);
                PumpUntil(reload);
                Check(reload.GetAwaiter().GetResult(), "the directory reloads");
                Check(SelectedNamesOf(window).OrderBy(name => name).SequenceEqual(["alpha.txt", "gamma.txt"]),
                    "UI-08: refreshing the same directory restores selection by full path");

                // A different directory that contains the same names must not inherit the selection.
                var other = Path.Combine(root, "other");
                Directory.CreateDirectory(other);
                File.WriteAllText(Path.Combine(other, "alpha.txt"), "other alpha", new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(other, "gamma.txt"), "other gamma", new UTF8Encoding(false));
                var navigate = window.LoadFileSystemAsync(other);
                PumpUntil(navigate);
                Check(navigate.GetAwaiter().GetResult(), "another directory loads");
                Equal(0, window.FileList.SelectedItems.Count,
                    "UI-08: navigating to another folder never carries the selection over by matching names");
                Equal(0, errors.Count, "sorting/refreshing shows no error");
            }
            finally
            {
                window.Close();
                ResetFlowTestHooks();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void AccessibilityLabelContracts()
    {
        var repo = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { repo }.Concat(parts).ToArray()));

        static void CheckElementHasAttribute(string xaml, string elementName, string attribute, string file)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                xaml, "<[A-Za-z][^>]*x:Name=\"" + System.Text.RegularExpressions.Regex.Escape(elementName) + "\"[^>]*>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            Check(match.Success, file + " must contain an element named " + elementName);
            Check(match.Value.Contains(attribute, StringComparison.Ordinal),
                file + ": " + elementName + " must carry " + attribute);
        }

        static void CheckLabeledByTargetsExist(string xaml, string file)
        {
            var references = System.Text.RegularExpressions.Regex.Matches(
                xaml, "AutomationProperties\\.LabeledBy=\"\\{Binding ElementName=([^}]+)\\}\"");
            Check(references.Count > 0, file + " must use AutomationProperties.LabeledBy for its form fields");
            foreach (System.Text.RegularExpressions.Match reference in references)
            {
                var target = reference.Groups[1].Value;
                Check(xaml.Contains("x:Name=\"" + target + "\"", StringComparison.Ordinal),
                    file + ": LabeledBy target " + target + " must exist");
            }
        }

        var main = Read("src", "HelloZip", "MainWindow.xaml");
        CheckElementHasAttribute(main, "AddressTextBox", "AutomationProperties.Name=\"{DynamicResource Loc.Main.AddressAccessibleName}\"", "MainWindow.xaml");
        CheckElementHasAttribute(main, "RenameTextBox", "AutomationProperties.Name=\"{DynamicResource Loc.Main.RenameAccessibleName}\"", "MainWindow.xaml");
        CheckElementHasAttribute(main, "FileList", "AutomationProperties.Name=\"{DynamicResource Loc.FileList.AccessibleName}\"", "MainWindow.xaml");
        Check(main.Contains("x:Key=\"AccessibleFileListViewItemStyle\"", StringComparison.Ordinal) &&
              main.Contains("<Setter Property=\"AutomationProperties.Name\" Value=\"{Binding Name}\" />", StringComparison.Ordinal),
            "UI-09: file list rows expose their item name to UI Automation");
        Check(main.Contains("ItemContainerStyle=\"{StaticResource AccessibleFileListViewItemStyle}\"", StringComparison.Ordinal),
            "the accessible row style is applied to the details list");
        Check(Read("src", "HelloZip", "MainWindow.xaml.cs").Contains("FindResource(\"AccessibleFileListViewItemStyle\")", StringComparison.Ordinal),
            "switching back to details view keeps the accessible row style");

        var create = Read("src", "HelloZip", "Windows", "CreateArchiveWindow.xaml");
        foreach (var control in new[]
                 {
                     "TargetFolderBox", "NameBox", "FormatCombo", "LevelCombo", "VolumeCombo", "PasswordInput",
                     "PasswordPlain", "MethodCombo", "DictCombo", "SolidCombo", "SolidBlockSizeCombo", "ThreadsCombo",
                 })
            CheckElementHasAttribute(create, control, "AutomationProperties.LabeledBy=", "CreateArchiveWindow.xaml");
        CheckElementHasAttribute(create, "PreviewList", "AutomationProperties.Name=\"{DynamicResource Loc.Create.PreviewAccessibleName}\"", "CreateArchiveWindow.xaml");
        CheckLabeledByTargetsExist(create, "CreateArchiveWindow.xaml");

        var extract = Read("src", "HelloZip", "Windows", "ExtractWindow.xaml");
        foreach (var control in new[] { "DestinationBox", "OverwriteCombo", "PasswordInput", "PasswordPlain" })
            CheckElementHasAttribute(extract, control, "AutomationProperties.LabeledBy=", "ExtractWindow.xaml");
        CheckElementHasAttribute(extract, "SubfolderNameBox", "AutomationProperties.Name=\"{DynamicResource Loc.Extract.SubfolderNameAccessibleName}\"", "ExtractWindow.xaml");
        CheckLabeledByTargetsExist(extract, "ExtractWindow.xaml");

        var settings = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml");
        foreach (var control in new[]
                 {
                     "SizeUnitCombo", "LanguageCombo", "FontFamilyCombo", "FontWeightCombo", "FontSizeSlider",
                     "WorkPathBox", "ZoneIdCombo", "ViewerPathBox", "EditorPathBox", "DiffPathBox",
                 })
            CheckElementHasAttribute(settings, control, "AutomationProperties.LabeledBy=", "SettingsWindow.xaml");
        CheckLabeledByTargetsExist(settings, "SettingsWindow.xaml");

        var passwordEntry = Read("src", "HelloZip", "Windows", "PasswordEntryDialog.xaml");
        foreach (var control in new[] { "NameBox", "PasswordInput", "PasswordPlain" })
            CheckElementHasAttribute(passwordEntry, control, "AutomationProperties.LabeledBy=", "PasswordEntryDialog.xaml");
        CheckLabeledByTargetsExist(passwordEntry, "PasswordEntryDialog.xaml");

        var textInput = Read("src", "HelloZip", "Windows", "TextInputDialog.xaml");
        foreach (var control in new[] { "InputBox", "PasswordInput" })
            CheckElementHasAttribute(textInput, control, "AutomationProperties.LabeledBy=", "TextInputDialog.xaml");
        CheckLabeledByTargetsExist(textInput, "TextInputDialog.xaml");

        var strategy = Read("src", "HelloZip", "Windows", "SmartExtractStrategyWindow.xaml");
        foreach (var control in new[] { "SingleCombo", "MultiCombo" })
            CheckElementHasAttribute(strategy, control, "AutomationProperties.LabeledBy=", "SmartExtractStrategyWindow.xaml");
        Check(!strategy.Contains("GroupHelpButton", StringComparison.Ordinal) &&
              strategy.Contains("Text=\"{DynamicResource Loc.SmartStrategy.GroupTooltip}\"", StringComparison.Ordinal) &&
              strategy.Contains("Style=\"{StaticResource CaptionTextStyle}\"", StringComparison.Ordinal),
            "SmartExtractStrategyWindow uses a consistent inline caption instead of a '?' help button");
        Check(!Read("src", "HelloZip", "Windows", "SmartExtractStrategyWindow.xaml.cs")
              .Contains("GroupHelp_Click", StringComparison.Ordinal), "GroupHelp_Click handler removed");

        foreach (var locale in new[] { "zh-Hans", "en" })
        {
            var resw = Read("src", "HelloZip", "Resources", "Strings", locale, "HelloZip.resw");
            foreach (var key in new[]
                     {
                         "Main.AddressAccessibleName", "Main.RenameAccessibleName", "FileList.AccessibleName",
                         "Create.PreviewAccessibleName", "Extract.SubfolderNameAccessibleName",
                         "SmartStrategy.GroupHelpName", "Cmd.ExtractSingleOnly", "Cmd.TestSingleOnly",
                         "Cmd.HashSingleOnly", "Cmd.SplitSingleSelection", "Cmd.CombineSingleSelection",
                         "Cmd.NewFolderExists", "Hash.ProgressPending", "Main.MoreArchiveInfo",
                     })
                Check(resw.Contains("name=\"" + key + "\"", StringComparison.Ordinal), locale + " resw must define " + key);
        }
    }

    private static void LowPriorityDialogConsistencyContracts()
    {
        // UI-10: password input accepts spaces (the Create dialog accepts them), names still reject blank.
        Check(TextInputDialog.IsAcceptedInput("   ", isPassword: true, allowEmpty: false), "a password made of spaces is accepted");
        Check(!TextInputDialog.IsAcceptedInput(string.Empty, isPassword: true, allowEmpty: false), "an empty password is still rejected");
        Check(!TextInputDialog.IsAcceptedInput("   ", isPassword: false, allowEmpty: false), "a blank name is still rejected");
        Check(TextInputDialog.IsAcceptedInput("  name  ", isPassword: false, allowEmpty: false), "a non-blank name is accepted");
        Check(TextInputDialog.IsAcceptedInput(string.Empty, isPassword: false, allowEmpty: true), "allowEmpty keeps its explicit override");
        Check(Read("src", "HelloZip", "Windows", "TextInputDialog.xaml.cs").Contains("IsAcceptedInput(Value, _isPassword, _allowEmpty)", StringComparison.Ordinal),
            "TextInputDialog validates through the testable policy");

        // UI-10: dot-file inputs produce a non-empty default archive name.
        Equal(".gitignore", CreateArchiveWindow.DefaultStem([".gitignore"]), "a .gitignore dot-file keeps its full name as the default archive name");
        Equal(".env", CreateArchiveWindow.DefaultStem([".env.local"]), "a dot-file with another extension keeps its leading dot stem");
        Equal("report", CreateArchiveWindow.DefaultStem(["report.txt"]), "an ordinary file still strips its extension");
        var root = CreateTestRoot("dialog-default-stem");
        try
        {
            var folder = Path.Combine(root, "folder");
            Directory.CreateDirectory(folder);
            Equal("folder", CreateArchiveWindow.DefaultStem([folder]), "a directory keeps its full name");
            Equal("folder", CreateArchiveWindow.DefaultStem([Path.Combine(folder, ".gitignore"), Path.Combine(folder, "b.txt")]),
                "multiple inputs still default to the parent folder name");
        }
        finally
        {
            DeleteTestRoot(root);
        }
        var createXamlRoot = Read("src", "HelloZip", "Windows", "CreateArchiveWindow.xaml");
        var createXamlTag = System.Text.RegularExpressions.Regex.Match(createXamlRoot, "<Window[\\s\\S]*?>").Value;
        Check(createXamlTag.Contains("Title=\"{DynamicResource Loc.Create.Title}\"", StringComparison.Ordinal), "CreateArchiveWindow title is localized");

        // UI-10: HashWindow never relies on the custom template's missing indeterminate animation.
        var hashXaml = Read("src", "HelloZip", "Windows", "HashWindow.xaml");
        var hashCode = Read("src", "HelloZip", "Windows", "HashWindow.xaml.cs");
        Check(!hashXaml.Contains("IsIndeterminate=\"True\"", StringComparison.Ordinal), "HashWindow's BusyBar is not indeterminate by default");
        Check(!hashCode.Contains("IsIndeterminate = true", StringComparison.Ordinal), "HashWindow never switches the template-less bar to indeterminate");
        Check(hashCode.Contains("Hash.ProgressPending", StringComparison.Ordinal), "HashWindow shows a pending status while the total is unknown");
        Check(hashCode.Contains("BusyBar.IsIndeterminate = false", StringComparison.Ordinal), "HashWindow keeps the progress bar determinate");

        string ValueOf(string locale, string key)
        {
            var resw = Read("src", "HelloZip", "Resources", "Strings", locale, "HelloZip.resw");
            var match = System.Text.RegularExpressions.Regex.Match(
                resw, "<data name=\"" + System.Text.RegularExpressions.Regex.Escape(key) + "\"[^>]*><value>(.*?)</value></data>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            Check(match.Success, locale + " resw must define " + key);
            return match.Groups[1].Value;
        }
        Equal("传播 Zone.Identifier 标记", ValueOf("zh-Hans", "Settings.ZoneIdTitle"), "Zone.Id typo is corrected to Zone.Identifier");
        Check(ValueOf("en", "Settings.ZoneIdTitle").Contains("Zone.Identifier", StringComparison.Ordinal), "the English Zone.Id typo is corrected as well");
        Equal("字大小：", ValueOf("zh-Hans", "Adv.WordSize"), "word size is no longer mistranslated as 单词大小");
        var compressEach = ValueOf("zh-Hans", "Create.CompressEach");
        Check(compressEach.Contains("项目", StringComparison.Ordinal) && !compressEach.Contains("每个文件", StringComparison.Ordinal),
            "the Chinese 'compress each separately' label covers folders as well as files: " + compressEach);
        Check(ValueOf("zh-Hans", "Cmd.NewFolderExists").Length > 0, "the new-folder conflict message is localized");
    }

    private static void Round3NavigationAndForwardingContracts()
    {
        var main = Read("src", "HelloZip", "MainWindow.xaml.cs");
        var edge = Read("src", "HelloZip", "MainWindow.EdgeFeatures.cs");
        var single = Read("src", "HelloZip", "SingleInstance.cs");

        Equal("sub/nested/", ArchiveSessionController.DirectoryPrefixForRelativePath("sub\\nested"), "archive folder prefix comes from the clicked relative path");
        Equal("A/B/", ArchiveSessionController.DirectoryPrefixForRelativePath("/A/B/"), "folder prefix normalizes slashes and trimming");
        Equal(string.Empty, ArchiveSessionController.DirectoryPrefixForRelativePath("  "), "an empty relative path has no folder prefix");
        Check(main.Contains("return await RefreshArchiveViewCoreAsync(version, token, pushHistory: true)", StringComparison.Ordinal),
            "archive open reports the real refresh result so a superseded navigation stops");
        Check(main.Contains("ArchiveSessionController.DirectoryPrefixForRelativePath(item.RelativePath)", StringComparison.Ordinal) &&
              main.Contains("ArchivePrefixExists(_sessionController.ArchiveEntries, nextPrefix)", StringComparison.Ordinal),
            "folder double-click derives and validates its target from the clicked row");
        Check(main.Contains("IsVisible && WindowState != WindowState.Minimized ? this : null;", StringComparison.Ordinal),
            "a visible, non-minimized main window owns dialogs from forwarded Explorer commands");
        Check(main.Contains("IsVisible && (_activeHeadlessCommands > 0 || _externalActionDepth > 0)", StringComparison.Ordinal),
            "closing the visible main window is blocked while a forwarded command is active");
        Check(main.Contains("item.ArchiveIndex?.ToString(CultureInfo.InvariantCulture)", StringComparison.Ordinal) &&
              main.Contains("(item.IsDirectory ? \"D\" : \"F\")", StringComparison.Ordinal),
            "archive selection identity distinguishes directory, file and duplicate entries");
        Check(edge.Contains(".OrderBy(f => f.Name.Count(c => c == '/'))", StringComparison.Ordinal),
            "drag-out folder descriptors sort by normalized slash depth");
        var maxField = typeof(SingleInstance).GetField("MaxPayloadChars", BindingFlags.NonPublic | BindingFlags.Static);
        Check(maxField is not null && maxField.IsLiteral, "SingleInstance keeps a compile-time payload bound");
        var maxChars = maxField?.GetRawConstantValue() as int? ?? 0;
        Check(maxChars >= 6 * 32767 + 4096, "single-instance JSON payload covers worst-case escaped shell command lines");
        Check(single.Contains("MaxPayloadChars = 262144", StringComparison.Ordinal), "single-instance bound is documented as 256K characters");
    }

    private static string Read(string first, params string[] rest)
        => File.ReadAllText(Path.Combine(new[] { FindRepoRoot(), first }.Concat(rest).ToArray()));

    private static void InvokeAndPump(MainWindow window, string methodName, params object?[] args)
    {
        var result = typeof(MainWindow).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, args);
        if (result is Task task)
            PumpUntil(task);
    }

    private static List<string> SelectedNamesOf(MainWindow window)
        => window.FileList.SelectedItems.Cast<object>()
            .Select(item => (string)item.GetType().GetProperty("Name")!.GetValue(item)!)
            .ToList();

    private static void MutationPasswordFailuresAreNotCached()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        ProgressWindow.RunWorkHeadlessForTests = true;
        var errors = new List<(string Message, string Title)>();
        var infoMessages = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (message, title) => infoMessages.Add((message, title));
        MessageDialog.ConfirmSink = (_, _) => true;
        var root = CreateTestRoot("flow-mutation-password");
        try
        {
            using (var session = new AppSession(new InMemoryRegistryBackend()))
            {
                var archivePath = Path.Combine(root, "data-only.7z");
                var engine = new FakeArchiveEngine
                {
                    OpenHandler = (_, _) => new FakeArchiveSession
                    {
                        FormatName = "7z",
                        Entries = [TestEntry(0, "secret.txt", size: 1, encrypted: true)],
                    },
                };
                var window = new MainWindow(session, AppOptions.Parse([]), engine);
                try
                {
                    window.TestUiMode = true;
                    window.CompletionDialogOverride = _ => false;
                    var open = window.OpenArchiveWithPromptAsync(archivePath);
                    PumpUntil(open);
                    Check(open.GetAwaiter().GetResult(), "the data-only encrypted archive opens for listing without a password");
                    var controller = ControllerOf(window);
                    Equal(string.Empty, controller.ArchivePassword, "nothing is cached before the first mutation");

                    var promptReplies = new Queue<string?>();
                    promptReplies.Enqueue("bad");
                    promptReplies.Enqueue("secret");
                    promptReplies.Enqueue("bad");
                    promptReplies.Enqueue("secret");
                    promptReplies.Enqueue("bad");
                    promptReplies.Enqueue("secret");
                    var promptCount = 0;
                    window.PasswordPromptOverride = (_, _) =>
                    {
                        promptCount++;
                        return promptReplies.Count > 0 ? promptReplies.Dequeue() : null;
                    };
                    engine.DeleteHandler = (_, _, password) =>
                    {
                        if (password != "secret")
                            throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                    };

                    // Delete with a wrong password: the prompt's value must not be cached and the
                    // data-only archive must reopen for listing with no password.
                    window.SelectFileByName("secret.txt");
                    InvokeAndPump(window, "DeleteSelectedCoreAsync");
                    Equal(1, promptCount, "the first delete prompts for a password");
                    Equal(1, engine.DeleteCalls, "delete is attempted once with the rejected password");
                    Equal("bad", engine.DeletePasswords[0], "the typed password is used for the attempt");
                    Equal(string.Empty, controller.ArchivePassword, "UI-01: the rejected delete password is not cached after failure/reopen");
                    Equal(ArchiveViewMode.Archive, controller.Mode, "the data-only archive reopens for listing");
                    Check(errors.Count > 0 && errors[0].Message.Contains("wrong password", StringComparison.Ordinal),
                        "the delete failure is reported");
                    errors.Clear();

                    // The next delete must prompt again; success then caches the working password.
                    window.SelectFileByName("secret.txt");
                    InvokeAndPump(window, "DeleteSelectedCoreAsync");
                    Equal(2, promptCount, "the second delete prompts again after a rejected password");
                    Equal(2, engine.DeleteCalls, "the retry is attempted");
                    Equal("secret", engine.DeletePasswords[1], "the retry uses the newly entered password");
                    Equal("secret", controller.ArchivePassword, "the working delete password is cached after success");
                    Equal(ArchiveViewMode.Archive, controller.Mode, "the archive stays open after a successful delete");

                    // Rename: wrong password -> failure -> not cached and the editor is dismissed.
                    engine.RenameHandler = (_, _, _, password) =>
                    {
                        if (password != "secret")
                            throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                    };
                    controller.ArchivePassword = string.Empty; // force a fresh prompt
                    window.SelectFileByName("secret.txt");
                    window.RenameSelectedCore();
                    Equal(Visibility.Visible, window.RenameBar.Visibility, "the rename editor opens for a real archive entry");
                    window.RenameTextBox.Text = "renamed.txt";
                    var failedRename = window.CommitInlineRenameCoreAsync();
                    PumpUntil(failedRename);
                    Equal(3, promptCount, "the rename prompts for a password");
                    Equal(string.Empty, controller.ArchivePassword, "UI-01: a rejected rename password is not cached");
                    Equal(Visibility.Collapsed, window.RenameBar.Visibility, "the failed rename editor is dismissed");
                    Check(errors.Count > 0 && errors[0].Message.Contains("wrong password", StringComparison.Ordinal),
                        "the rename failure is reported");
                    errors.Clear();

                    window.SelectFileByName("secret.txt");
                    window.RenameSelectedCore();
                    window.RenameTextBox.Text = "renamed.txt";
                    var okRename = window.CommitInlineRenameCoreAsync();
                    PumpUntil(okRename);
                    Equal(4, promptCount, "the rename retry prompts again");
                    Equal("secret", engine.RenamePasswords[^1], "the retry sends the correct password");
                    Equal("secret", controller.ArchivePassword, "the working rename password is cached after success");

                    // Drag-append: wrong password must not survive a failed rewrite.
                    var dropped = Path.Combine(root, "dropped.txt");
                    File.WriteAllText(dropped, "payload", new UTF8Encoding(false));
                    engine.CreateHandler = (_, _, options) =>
                    {
                        if (options?.Password != "secret")
                            throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                    };
                    controller.ArchivePassword = string.Empty;
                    var failedDrop = window.HandleArchiveModeDropAsync([dropped]);
                    PumpUntil(failedDrop);
                    Equal(5, promptCount, "the drag-append prompts for a password");
                    Equal(string.Empty, controller.ArchivePassword, "UI-01: a rejected append password is not cached");
                    Check(errors.Count > 0 && errors[0].Message.Contains("wrong password", StringComparison.Ordinal),
                        "the append failure is reported");
                    errors.Clear();
                    var okDrop = window.HandleArchiveModeDropAsync([dropped]);
                    PumpUntil(okDrop);
                    Equal(6, promptCount, "a second drag-append prompts again");
                    Equal("secret", engine.CreatePasswords[^1], "the retry append sends the verified password");
                    Equal("secret", controller.ArchivePassword, "the working append password is cached after success");
                    Check(infoMessages.Count == 0, "no informational fallback was needed in the delete/rename/append flows");
                }
                finally
                {
                    window.Close();
                }
            }

            // Header-encrypted archive with a stale wrong cache: a credential failure may not
            // write that value back during the reopen; the fallback leaves no cached password.
            using (var session = new AppSession(new InMemoryRegistryBackend()))
            {
                var archivePath = Path.Combine(root, "header.7z");
                var engine = new FakeArchiveEngine
                {
                    OpenHandler = (_, password) =>
                    {
                        if (password != "secret")
                            throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                        return new FakeArchiveSession
                        {
                            FormatName = "7z",
                            HeadersEncrypted = true,
                            Entries = [TestEntry(0, "h.txt", size: 1, encrypted: true)],
                        };
                    },
                };
                var window = new MainWindow(session, AppOptions.Parse([]), engine);
                try
                {
                    window.TestUiMode = true;
                    var open = window.OpenArchiveWithPromptAsync(archivePath, "secret");
                    PumpUntil(open);
                    Check(open.GetAwaiter().GetResult(), "the header-encrypted archive opens with its password");
                    var controller = ControllerOf(window);
                    Equal("secret", controller.ArchivePassword, "opening caches the verified password");
                    controller.ArchivePassword = "bad"; // simulate the stale value left by the old bug
                    engine.DeleteHandler = (_, _, _) =>
                        throw new HelloZipException("wrong password", ErrorSemantics.HResultCredentialFailure);
                    window.SelectFileByName("h.txt");
                    InvokeAndPump(window, "DeleteSelectedCoreAsync");
                    Equal(1, engine.DeleteCalls, "delete is attempted once");
                    Equal("bad", engine.DeletePasswords[0], "the stale cached password is what the engine saw");
                    Check(controller.ArchivePassword != "bad", "UI-01: the wrong password is not written back by the failed header-encrypted reopen");
                    Equal(string.Empty, controller.ArchivePassword, "the fallback clears the password cache");
                    Equal(ArchiveViewMode.FileSystem, controller.Mode, "the failed header-encrypted reopen falls back to the file system");
                }
                finally
                {
                    window.Close();
                }
            }

            // Pure policy table for the reopen password.
            Equal("new", ArchiveSessionController.SelectPasswordForReopenAfterMutation(true, "new", null, false),
                "a successful mutation reuses the attempted password");
            Equal("old", ArchiveSessionController.SelectPasswordForReopenAfterMutation(false, "new", "old", false),
                "a non-credential failure reuses only the previously cached password");
            Equal<string?>(null, ArchiveSessionController.SelectPasswordForReopenAfterMutation(false, "new", null, false),
                "a failed mutation never reuses a newly prompted password");
            Equal<string?>(null, ArchiveSessionController.SelectPasswordForReopenAfterMutation(false, "old", "old", true),
                "a credential failure drops even a previously cached password");
        }
        finally
        {
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void SettingsWindowSaveFailuresRollbackAndReport()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        SettingsWindow? window = null;
        try
        {
            using var session = new AppSession(new SimulatedReadOnlyRegistryBackend(new InMemoryRegistryBackend()));
            window = new SettingsWindow(null!, session);
            var before = window.CascadedExplorerMenuCheck.IsChecked;
            window.CascadedExplorerMenuCheck.IsChecked = !before;
            Check(window.CascadedExplorerMenuCheck.IsChecked == before,
                "a failed settings save rolls the changed control back to the persisted value");
            Equal(before, session.Settings.CascadedExplorerMenu, "a failed save leaves the session settings unchanged");
            Check(!session.LastPersistResult.Succeeded, "the failed save records a non-success result");
            Equal(1, errors.Count, "the first failed save reports an error");
            Equal(LocalizationService.T("Settings.SaveFailed", "保存设置失败：配置存储不可写。"), errors[0].Message,
                "the save failure uses the localized Settings.SaveFailed message");
            Equal(LocalizationService.T("Settings.Title", "设置"), errors[0].Title, "the save failure uses the settings title");

            window.CascadedExplorerMenuCheck.IsChecked = !before;
            Equal(2, errors.Count, "a second failed save reports again instead of being suppressed");
            Check(window.CascadedExplorerMenuCheck.IsChecked == before, "the second failure also rolls the control back");

            window.WorkPathBox.Text = @"C:\temp\unsaved-work-folder";
            var closing = new System.ComponentModel.CancelEventArgs();
            typeof(SettingsWindow).GetMethod("Window_Closing", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [null, closing]);
            Check(closing.Cancel, "closing is cancelled when the debounced pending edit fails to save");
            Equal(3, errors.Count, "the closing flush failure is reported");
            Equal(session.Settings.WorkFolderPath, window.WorkPathBox.Text,
                "the closing flush failure rolls the pending path edit back");
            var closingAgain = new System.ComponentModel.CancelEventArgs();
            typeof(SettingsWindow).GetMethod("Window_Closing", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, [null, closingAgain]);
            Check(!closingAgain.Cancel, "closing is allowed again once no pending edit remains");
        }
        finally
        {
            try { window?.Close(); } catch { }
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void SettingsWindowSevenPagesContract()
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        var xaml = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml");
        var code = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml.cs");

        var navStart = xaml.IndexOf("<ListBox x:Name=\"NavList\"", StringComparison.Ordinal);
        var navEnd = navStart >= 0 ? xaml.IndexOf("</ListBox>", navStart, StringComparison.Ordinal) : -1;
        Check(navStart >= 0 && navEnd > navStart, "SettingsWindow.xaml must define NavList");
        var navBlock = xaml[navStart..navEnd];
        var navKeys = System.Text.RegularExpressions.Regex.Matches(
                navBlock, "Content=\"\\{DynamicResource Loc\\.Settings\\.(Nav[A-Za-z]+)\\}\"")
            .Select(m => m.Groups[1].Value).ToArray();
        Check(navKeys.SequenceEqual(new[]
            {
                "NavGeneral", "NavAppearance", "NavCompress", "NavIntegration",
                "NavPasswords", "NavFilesTools", "NavAbout",
            }),
            "SettingsWindow NavList must contain the 7 navigation items in order: " + string.Join(",", navKeys));

        foreach (var panel in new[]
                 {
                     "GeneralPanel", "AppearancePanel", "CompressPanel", "IntegrationPanel",
                     "PasswordsPanel", "FilesAndToolsPanel", "AboutPanel",
                 })
            Check(xaml.Contains("x:Name=\"" + panel + "\"", StringComparison.Ordinal),
                "SettingsWindow.xaml must define " + panel);

        Check(!xaml.Contains("ShowTypeColumnCheck", StringComparison.Ordinal) &&
              !xaml.Contains("ShowRealIconsCheck", StringComparison.Ordinal) &&
              !code.Contains("ShowTypeColumnCheck", StringComparison.Ordinal) &&
              !code.Contains("ShowRealIconsCheck", StringComparison.Ordinal),
            "SettingsWindow must not duplicate the column-layout view toggles");
        Check(code.Contains("TextWrapping = TextWrapping.Wrap", StringComparison.Ordinal) &&
              code.Contains("AutomationProperties.SetName", StringComparison.Ordinal),
            "context menu checkboxes must use wrapped TextBlock content with an accessible name");

        foreach (var key in new[]
                 {
                     "Settings.NavIntegration", "Settings.NavPasswords", "Settings.ResetMenu",
                     "Settings.ResetAllButton", "Settings.SmartExtractStrategyNote",
                 })
            Check(xaml.Contains("Loc." + key, StringComparison.Ordinal) || code.Contains(key, StringComparison.Ordinal),
                "SettingsWindow must use the new key " + key);

        foreach (var locale in new[] { "zh-Hans", "en" })
        {
            var resw = Read("src", "HelloZip", "Resources", "Strings", locale, "HelloZip.resw");
            foreach (var retired in new[] { "Main.MoreOptions", "Settings.ShowRealIcons", "Settings.ShowTypeColumn" })
                Check(!resw.Contains("name=\"" + retired + "\"", StringComparison.Ordinal),
                    locale + " resw must not define retired key " + retired);
            foreach (var key in new[]
                     {
                         "Settings.NavIntegration", "Settings.NavPasswords", "Settings.ResetMenu",
                         "Settings.ResetAllButton", "Settings.SmartExtractStrategyNote",
                     })
                Check(resw.Contains("name=\"" + key + "\"", StringComparison.Ordinal),
                    locale + " resw must define " + key);
        }

        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        SettingsWindow? window = null;
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            window = new SettingsWindow(null!, session);
            Equal(7, window.NavList.Items.Count, "NavList exposes seven settings pages");
            var panels = new (string Name, UIElement Panel)[]
            {
                ("General", window.GeneralPanel), ("Appearance", window.AppearancePanel),
                ("Compress", window.CompressPanel), ("Integration", window.IntegrationPanel),
                ("Passwords", window.PasswordsPanel), ("FilesAndTools", window.FilesAndToolsPanel),
                ("About", window.AboutPanel),
            };
            Check(panels[0].Panel.Visibility == Visibility.Visible, "settings opens on the General page");
            for (var index = 0; index < panels.Length; index++)
            {
                window.SelectSection(index);
                Equal(index, window.NavList.SelectedIndex, "SelectSection selects index " + index);
                for (var other = 0; other < panels.Length; other++)
                    Equal(other == index ? Visibility.Visible : Visibility.Collapsed,
                        panels[other].Panel.Visibility,
                        $"page {index} shows only {panels[index].Name} (checked {panels[other].Name})");
            }
            window.SelectSection(99);
            Equal(6, window.NavList.SelectedIndex, "SelectSection clamps to the last page");
            Check(window.AboutPanel.Visibility == Visibility.Visible, "clamped upper section shows the About page");
            window.SelectSection(-5);
            Equal(0, window.NavList.SelectedIndex, "SelectSection clamps to the first page");
            Check(window.GeneralPanel.Visibility == Visibility.Visible, "clamped lower section shows the General page");
        }
        finally
        {
            try { window?.Close(); } catch { }
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void SettingsWorkRemovableCheckFollowsWorkFolderMode()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        SettingsWindow? window = null;
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            session.Settings.WorkFolderMode = 1;
            session.Settings.WorkFolderRemovableOnly = true;
            window = new SettingsWindow(null!, session);
            Check(window.WorkRemovableCheck.IsChecked == true, "stored removable-only value is loaded");
            Check(window.WorkRemovableCheck.IsEnabled, "removable-only is enabled in current-folder mode");

            window.WorkTempRadio.IsChecked = true;
            Check(!window.WorkRemovableCheck.IsEnabled, "removable-only is disabled in system temp mode");
            Check(window.WorkRemovableCheck.IsChecked == true, "stored removable-only value is kept while disabled");
            Equal(0u, session.Settings.WorkFolderMode, "switching to temp mode persists the mode");
            Check(session.Settings.WorkFolderRemovableOnly, "switching to temp mode keeps the removable-only setting");

            window.WorkCustomRadio.IsChecked = true;
            Check(window.WorkRemovableCheck.IsEnabled, "removable-only is enabled in custom folder mode");
            Check(window.WorkRemovableCheck.IsChecked == true, "stored removable-only value survives mode changes");

            window.WorkCurrentRadio.IsChecked = true;
            Check(window.WorkRemovableCheck.IsEnabled, "removable-only is enabled in current-folder mode again");
        }
        finally
        {
            try { window?.Close(); } catch { }
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void TerminologyForbiddenWordsGuard()
    {
        var service = new LocalizationService();
        var zh = service.GetBareEntries("zh-Hans");
        Check(zh.Count > 400, "zh-Hans resw should expose all UI entries");
        var optionWhitelist = new HashSet<string>(StringComparer.Ordinal)
        {
            "Adv.Title", "Create.AdvancedBtn", "Create.ErrInvalidOptions",
            "Adv.MetadataNote", "SmartStrategy.GroupHelpName", "Settings.CascadedNote",
        };
        var violations = new List<string>();
        foreach (var (key, value) in zh)
        {
            if (value.Contains("提取", StringComparison.Ordinal))
                violations.Add(key + ": 提取");
            if (value.Contains("归档", StringComparison.Ordinal))
                violations.Add(key + ": 归档");
            if (key != "Create.StreamTarHint" && value.Contains("压缩文件", StringComparison.Ordinal))
                violations.Add(key + ": 压缩文件");
            // "所选项目" contains the 选项 substring but is not the word "option(s)".
            var withoutSelectedItems = value.Replace("所选项目", string.Empty, StringComparison.Ordinal);
            if (!optionWhitelist.Contains(key) && withoutSelectedItems.Contains("选项", StringComparison.Ordinal))
                violations.Add(key + ": 选项");
        }
        Check(violations.Count == 0,
            "zh-Hans UI strings must follow the unified terminology: " + string.Join(" | ", violations));
        Check(zh.ContainsKey("Create.StreamTarHint"), "the whitelisted Create.StreamTarHint entry stays present");
    }

    private static void AsyncDiagnosticsGenerationInDialogAndSettings()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        var createDialog = typeof(MessageDialog).GetMethod("Create", BindingFlags.NonPublic | BindingFlags.Static)!;
        try
        {
            var calls = 0;
            Func<CancellationToken, Task<string?>> provider = async ct =>
            {
                Interlocked.Increment(ref calls);
                await Task.Delay(80, ct).ConfigureAwait(false);
                return "diagnostics password=secret";
            };
            var dialog = (MessageDialog)createDialog.Invoke(
                null, new object?[] { null, "title", "message", "OK", null, null, null, provider })!;
            try
            {
                Check(dialog.CopyDiagnosticsButton.Visibility == Visibility.Visible,
                    "provider-backed error dialog shows the copy diagnostics button immediately");
                Equal(0, calls, "showing the error dialog must not invoke the async provider");
                dialog.CopyDiagnosticsButton.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Equal(1, calls, "first copy click starts async diagnostics generation");
                Check(!dialog.CopyDiagnosticsButton.IsEnabled, "copy button is disabled while diagnostics are generated");
                dialog.CopyDiagnosticsButton.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Equal(1, calls, "clicking again while busy must not start a second generation");
                var doneText = LocalizationService.T("Common.CopyDiagnosticsDone", "已复制");
                var failedText = LocalizationService.T("Common.CopyDiagnosticsFailed", "复制失败");
                PumpUntilCondition(() => dialog.CopyDiagnosticsButton.IsEnabled &&
                    ((dialog.CopyDiagnosticsButton.Content as string) == doneText ||
                     (dialog.CopyDiagnosticsButton.Content as string) == failedText));
                Equal(1, calls, "diagnostics generation runs exactly once");
            }
            finally
            {
                dialog.Close();
            }

            // Closing the dialog while generation is in flight cancels the token.
            var started = new ManualResetEventSlim();
            var canceled = new ManualResetEventSlim();
            var never = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<CancellationToken, Task<string?>> slowProvider = ct =>
            {
                started.Set();
                ct.Register(() =>
                {
                    canceled.Set();
                    never.TrySetCanceled(ct);
                });
                return never.Task;
            };
            var cancellable = (MessageDialog)createDialog.Invoke(
                null, new object?[] { null, "title", "message", "OK", null, null, null, slowProvider })!;
            try
            {
                cancellable.CopyDiagnosticsButton.RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(started.Wait(2000), "async provider starts on copy click");
                cancellable.Close();
                Check(canceled.Wait(2000), "closing the error dialog cancels in-flight diagnostics generation");
            }
            finally
            {
                try { cancellable.Close(); } catch { }
            }

            // Settings page copy also goes through the async report path and the button recovers.
            using (var session = new AppSession(new InMemoryRegistryBackend()))
            {
                var settings = new SettingsWindow(null!, session);
                try
                {
                    errors.Clear();
                    settings.CopyDiagnosticsButton.RaiseEvent(
                        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    var doneText = LocalizationService.T("Common.CopyDiagnosticsDone", "已复制");
                    PumpUntilCondition(() => settings.CopyDiagnosticsButton.IsEnabled &&
                        ((settings.CopyDiagnosticsButton.Content as string) == doneText || errors.Count > 0));
                    Check(settings.CopyDiagnosticsButton.IsEnabled, "settings copy diagnostics re-enables the button");
                    Check((settings.CopyDiagnosticsButton.Content as string) == doneText || errors.Count > 0,
                        "settings diagnostics copy either succeeds or reports the clipboard failure without hanging");
                }
                finally
                {
                    settings.Close();
                }
            }

            // Static contracts: no synchronous SHA on UI paths, and dialog/provider + cancellation wiring.
            var root = FindRepoRoot();
            var messageCode = File.ReadAllText(Path.Combine(root, "src", "HelloZip", "Windows", "MessageDialog.xaml.cs"));
            var settingsCode = File.ReadAllText(Path.Combine(root, "src", "HelloZip", "Windows", "SettingsWindow.xaml.cs"));
            Check(!messageCode.Contains("DiagnosticsProvider?.Invoke()", StringComparison.Ordinal),
                "MessageDialog.Error must not invoke DiagnosticsProvider synchronously before showing");
            Check(messageCode.Contains("Func<CancellationToken, Task<string?>>?", StringComparison.Ordinal) &&
                  messageCode.Contains("_diagnosticsCts.Cancel()", StringComparison.Ordinal),
                "MessageDialog uses an async provider with close cancellation");
            Check(settingsCode.Contains("DiagnosticsService.BuildReportAsync", StringComparison.Ordinal) &&
                  !settingsCode.Contains("DiagnosticsService.BuildReport(", StringComparison.Ordinal),
                "SettingsWindow copy diagnostics must use BuildReportAsync");
        }
        finally
        {
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void GridViewColumnOrderSkipsRebuildWhenUnchanged()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var session = new AppSession(new InMemoryRegistryBackend());
        var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
        try
        {
            window.TestUiMode = true;
            var apply = typeof(MainWindow).GetMethod("ApplySettingsToUi", BindingFlags.NonPublic | BindingFlags.Instance)!;
            apply.Invoke(window, null);
            Equal(3, window.DetailsGridView.Columns.Count, "default settings hide the Type column");
            Check(ReferenceEquals(window.DetailsGridView.Columns[0], window.NameColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[1], window.SizeColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[2], window.ModifiedColumn),
                "default column sequence is Name, Size, Modified");

            var columnChanges = 0;
            window.DetailsGridView.Columns.CollectionChanged += (_, _) => columnChanges++;
            apply.Invoke(window, null);
            Equal(0, columnChanges, "re-applying identical settings must skip Columns.Clear/Add entirely");

            var unrelated = session.Settings.Clone();
            unrelated.DeleteSourceToRecycleBin = !unrelated.DeleteSourceToRecycleBin;
            Check(session.PersistSettings(unrelated), "persist an unrelated setting");
            Equal(0, columnChanges, "changing an unrelated setting must not rebuild GridView columns");
            Equal(3, window.DetailsGridView.Columns.Count, "columns stay unchanged after unrelated setting");
            apply.Invoke(window, null);
            Equal(0, columnChanges, "repeated unrelated settings still skip column rebuild");

            var toggle = typeof(MainWindow).GetMethod("TrySetShowTypeColumn", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Check((bool)toggle.Invoke(window, [true])!, "showing the Type column succeeds");
            Equal(4, window.DetailsGridView.Columns.Count, "Type column is added when enabled");
            Check(ReferenceEquals(window.DetailsGridView.Columns[0], window.NameColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[1], window.SizeColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[2], window.TypeColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[3], window.ModifiedColumn),
                "Type column is inserted after Size");
            Check(columnChanges > 0, "an actual column layout change still rebuilds the columns");

            // Persisting a drag order must not trigger a second Clear/Add rebuild.
            window.DetailsGridView.Columns.Move(0, 1);
            PumpUntilCondition(() => session.Settings.ColumnOrder == "1,0,3,2");
            var changesAfterDrag = columnChanges;
            Equal(4, window.DetailsGridView.Columns.Count, "dragged column count stays 4");
            Check(ReferenceEquals(window.DetailsGridView.Columns[0], window.SizeColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[1], window.NameColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[2], window.TypeColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[3], window.ModifiedColumn),
                "dragged column objects remain in place");
            Equal(changesAfterDrag, columnChanges,
                "persisting the dragged order must skip redundant column rebuild");

            Check((bool)toggle.Invoke(window, [false])!, "hiding the Type column succeeds");
            Equal(3, window.DetailsGridView.Columns.Count, "Type column is removed when disabled");
            Check(ReferenceEquals(window.DetailsGridView.Columns[0], window.SizeColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[1], window.NameColumn) &&
                  ReferenceEquals(window.DetailsGridView.Columns[2], window.ModifiedColumn),
                "hiding Type preserves the persisted relative order of the visible columns");
            Check(columnChanges > changesAfterDrag, "hiding Type column is a real layout change");
        }
        finally
        {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void MainWindowSettingsSaveFailuresAreReported()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var errors = new List<(string Message, string Title)>();
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        var root = CreateTestRoot("mainwindow-settings-readonly");
        try
        {
            using var session = new AppSession(new SimulatedReadOnlyRegistryBackend(new InMemoryRegistryBackend()));
            var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
            try
            {
                window.TestUiMode = true;
                var typeColumnResult = (bool)typeof(MainWindow)
                    .GetMethod("TrySetShowTypeColumn", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(window, [true])!;
                Check(!typeColumnResult, "a read-only profile rejects the Type column toggle");
                Check(!session.Settings.ShowTypeColumn, "the rejected Type column toggle does not mutate the session");
                Equal(1, errors.Count, "the rejected Type column toggle reports a save failure");

                var realIconsResult = (bool)typeof(MainWindow)
                    .GetMethod("TrySetShowRealIcons", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(window, [!session.Settings.ShowRealFileIcons])!;
                Check(!realIconsResult, "a read-only profile rejects the real icons toggle");
                Check(session.Settings.ShowRealFileIcons, "the rejected real icons toggle does not mutate the session");
                Equal(2, errors.Count, "the rejected real icons toggle reports a save failure");

                var remembered = (bool)typeof(MainWindow)
                    .GetMethod("TryRememberSmartExtractFolder", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(window, [root])!;
                Check(!remembered, "a read-only profile rejects remembering the smart extract folder");
                Equal(string.Empty, session.Settings.SmartExtractLastFolder,
                    "the rejected smart extract folder save does not mutate the session");
                Equal(3, errors.Count, "the rejected smart extract folder save reports a failure");

                window.DetailsGridView.Columns.Move(0, 1);
                PumpUntilCondition(() => errors.Count >= 4);
                Equal(4, errors.Count, "a failed column-order persistence reports a save failure");
                Equal("0,1,2", session.Settings.ColumnOrder,
                    "a failed column-order persistence does not mutate the session order");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            ResetFlowTestHooks();
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void ArchiveEmptyFolderDeleteExplains()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var info = new List<(string Message, string Title)>();
        var errors = new List<(string Message, string Title)>();
        MessageDialog.InfoSink = (message, title) => info.Add((message, title));
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        var root = CreateTestRoot("archive-empty-folder-delete");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var archivePath = Path.Combine(root, "empty.zip");
            File.WriteAllText(archivePath, "placeholder", new UTF8Encoding(false));
            var engine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => new FakeArchiveSession
                {
                    FormatName = "zip",
                    Entries = [TestEntry(0, "empty", isDirectory: true)],
                },
            };
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                window.TestUiMode = true;
                var open = window.OpenArchiveWithPromptAsync(archivePath);
                PumpUntil(open);
                Check(open.GetAwaiter().GetResult(), "the archive with an empty folder opens");
                window.SelectFileByName("empty");
                InvokeAndPump(window, "DeleteSelectedCoreAsync");
                Equal(1, info.Count, "deleting an empty archive folder shows one information notice");
                Equal(LocalizationService.T("Cmd.NoDeletableItems", "所选项目没有可删除的文件数据。"), info[0].Message,
                    "the empty archive folder delete explanation is localized");
                Equal(LocalizationService.T("Common.Delete", "删除"), info[0].Title, "the explanation uses the Delete title");
                Equal(0, engine.DeleteCalls, "no archive rewrite is attempted for an empty folder selection");
                Equal(0, errors.Count, "the empty folder delete does not report an error");
            }
            finally
            {
                window.Close();
                ResetFlowTestHooks();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void ReadOnlyArchiveRenameExplains()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var info = new List<(string Message, string Title)>();
        MessageDialog.InfoSink = (message, title) => info.Add((message, title));
        MessageDialog.ErrorSink = (_, _) => { };
        var root = CreateTestRoot("readonly-archive-rename");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var archivePath = Path.Combine(root, "readonly.rar");
            File.WriteAllText(archivePath, "placeholder", new UTF8Encoding(false));
            var engine = new FakeArchiveEngine
            {
                OpenHandler = (_, _) => new FakeArchiveSession
                {
                    FormatName = "rar",
                    Entries = [TestEntry(0, "a.txt", size: 1)],
                },
            };
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                window.TestUiMode = true;
                var open = window.OpenArchiveWithPromptAsync(archivePath);
                PumpUntil(open);
                Check(open.GetAwaiter().GetResult(), "the read-only archive opens");
                Check(!ControllerOf(window).CanMutateOpenArchive, "the rar archive is read-only for mutations");
                window.SelectFileByName("a.txt");
                window.RenameSelectedCore();
                Equal(1, info.Count, "F2 on a read-only archive shows one information notice");
                Equal(LocalizationService.T("Cmd.RenameReadOnlyArchive", "当前压缩包为只读格式，无法重命名其中的项目。"), info[0].Message,
                    "the read-only rename explanation is localized");
                Equal(LocalizationService.T("Common.Rename", "重命名"), info[0].Title, "the explanation uses the Rename title");
                Equal(Visibility.Collapsed, window.RenameBar.Visibility, "no inline rename editor opens for a read-only archive");
                Check(typeof(MainWindow).GetField("_renameTarget", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window) is null,
                    "no rename target is retained for a read-only archive");
                Equal(0, engine.RenameCalls, "no archive rename is attempted for a read-only archive");
            }
            finally
            {
                window.Close();
                ResetFlowTestHooks();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void EmptyClipboardPasteExplains()
    {
        var commandsSource = Read("src", "HelloZip", "MainWindow.Commands.cs");
        Check(commandsSource.Contains("Cmd.ClipboardNoFiles", StringComparison.Ordinal),
            "PasteClipboardCore reports an empty-file clipboard instead of returning silently");
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var info = new List<(string Message, string Title)>();
        MessageDialog.InfoSink = (message, title) => info.Add((message, title));
        MessageDialog.ErrorSink = (_, _) => { };
        var root = CreateTestRoot("empty-clipboard-paste");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
            try
            {
                window.TestUiMode = true;
                var load = window.LoadFileSystemAsync(root);
                PumpUntil(load);
                Check(load.GetAwaiter().GetResult(), "the paste target directory loads");
                bool clipboardHasFiles;
                try { clipboardHasFiles = Clipboard.ContainsFileDropList(); }
                catch { clipboardHasFiles = true; }
                if (!clipboardHasFiles)
                {
                    InvokeAndPump(window, "PasteClipboardCore");
                    Equal(1, info.Count, "pasting with an empty clipboard shows one information notice");
                    Equal(LocalizationService.T("Cmd.ClipboardNoFiles", "剪贴板中没有可粘贴的文件。"), info[0].Message,
                        "the empty clipboard explanation is localized");
                    Equal(LocalizationService.T("Cmd.PasteTitle", "粘贴"), info[0].Title, "the explanation uses the Paste title");
                }
            }
            finally
            {
                window.Close();
                ResetFlowTestHooks();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void ToolbarAvailabilityRefreshesBeforeFirstLoad()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        using var session = new AppSession(new InMemoryRegistryBackend());
        var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
        try
        {
            window.TestUiMode = true;
            var service = new ControlledFileSystemListService();
            window.FileSystemList = service;
            window.PreloadStartupDirectory();
            Equal(1, service.Requests.Count, "the startup directory load is still pending");
            Check(window.AddButton.IsEnabled, "Add stays available in file-system mode before the first load completes");
            Check(!window.ExtractButton.IsEnabled, "Extract is disabled while the first directory load is pending");
            Check(!window.TestButton.IsEnabled, "Test is disabled while the first directory load is pending");
            Check(!window.DeleteButton.IsEnabled, "Delete is disabled while the first directory load is pending");
            Check(window.OptionsButton.IsEnabled, "Options remains available before the first directory load");
            window.CancelPendingViewRequests();
        }
        finally
        {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void SingleItemCommandRulesAndMainWindowAvailability()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var none = Array.Empty<FileSelectionInfo>();
        var oneArchive = new[] { new FileSelectionInfo(false, true) };
        var twoArchives = new[] { new FileSelectionInfo(false, true), new FileSelectionInfo(false, true) };
        var oneFile = new[] { new FileSelectionInfo(false, false) };
        var mixed = new[] { new FileSelectionInfo(false, true), new FileSelectionInfo(false, false) };
        var folder = new[] { new FileSelectionInfo(true, false) };

        Check(FileSelectionRules.CanExtractOrTest(ArchiveViewMode.FileSystem, oneArchive), "extract/test allow exactly one archive");
        Check(!FileSelectionRules.CanExtractOrTest(ArchiveViewMode.FileSystem, twoArchives), "two archives disable extract/test");
        Check(!FileSelectionRules.CanExtractOrTest(ArchiveViewMode.FileSystem, mixed), "an archive plus another item disables extract/test");
        Check(!FileSelectionRules.CanExtractOrTest(ArchiveViewMode.FileSystem, oneFile), "a non-archive file disables extract/test");
        Check(!FileSelectionRules.CanExtractOrTest(ArchiveViewMode.FileSystem, folder), "a folder disables extract/test");
        Check(!FileSelectionRules.CanExtractOrTest(ArchiveViewMode.FileSystem, none), "no selection disables extract/test in file-system mode");
        Check(FileSelectionRules.CanExtractOrTest(ArchiveViewMode.Archive, none), "archive mode always allows extract/test");
        Check(FileSelectionRules.CanExtractOrTest(ArchiveViewMode.Archive, twoArchives), "archive mode supports multi-entry extraction");

        Check(FileSelectionRules.CanHash(ArchiveViewMode.FileSystem, oneFile), "hash allows exactly one ordinary file");
        Check(FileSelectionRules.CanHash(ArchiveViewMode.FileSystem, oneArchive), "hash allows a single archive file");
        Check(!FileSelectionRules.CanHash(ArchiveViewMode.FileSystem, twoArchives), "two files disable hash");
        Check(!FileSelectionRules.CanHash(ArchiveViewMode.FileSystem, mixed), "file+archive disables hash");
        Check(!FileSelectionRules.CanHash(ArchiveViewMode.FileSystem, folder), "a folder alone disables hash");
        Check(!FileSelectionRules.CanHash(ArchiveViewMode.FileSystem, none), "no selection disables hash");
        Check(!FileSelectionRules.CanHash(ArchiveViewMode.Archive, oneFile), "hash is unavailable in archive mode");

        Check(FileSelectionRules.CanSplit(ArchiveViewMode.FileSystem, none), "split with no selection opens the file picker");
        Check(FileSelectionRules.CanCombine(ArchiveViewMode.FileSystem, none), "combine with no selection opens the file picker");
        Check(FileSelectionRules.CanSplit(ArchiveViewMode.FileSystem, oneFile, "data.bin"), "split allows one ordinary file");
        Check(!FileSelectionRules.CanCombine(ArchiveViewMode.FileSystem, oneFile, "data.bin"), "combine rejects a non-.001 file");
        Check(!FileSelectionRules.CanSplit(ArchiveViewMode.FileSystem, oneFile, "data.bin.001"), "split rejects a .001 volume");
        Check(FileSelectionRules.CanCombine(ArchiveViewMode.FileSystem, oneFile, "data.bin.001"), "combine allows one .001 first volume");
        Check(!FileSelectionRules.CanSplit(ArchiveViewMode.FileSystem, twoArchives, "a.zip"), "split rejects multi-selection");
        Check(!FileSelectionRules.CanCombine(ArchiveViewMode.FileSystem, twoArchives, "a.001"), "combine rejects multi-selection");
        Check(!FileSelectionRules.CanSplit(ArchiveViewMode.FileSystem, folder), "split rejects a folder selection");
        Check(!FileSelectionRules.CanCombine(ArchiveViewMode.FileSystem, folder), "combine rejects a folder selection");
        Check(!FileSelectionRules.CanSplit(ArchiveViewMode.Archive, none), "split is unavailable in archive mode");
        Check(!FileSelectionRules.CanCombine(ArchiveViewMode.Archive, none), "combine is unavailable in archive mode");

        Check(FileSelectionRules.CanRename(ArchiveViewMode.FileSystem, false, false, oneFile), "rename allows one file on disk");
        Check(!FileSelectionRules.CanRename(ArchiveViewMode.FileSystem, false, false, twoArchives), "rename rejects multi-selection");
        Check(!FileSelectionRules.CanRename(ArchiveViewMode.Archive, true, false, oneArchive), "rename rejects a virtual archive folder without an entry");
        Check(FileSelectionRules.CanRename(ArchiveViewMode.Archive, true, true, oneArchive), "rename allows a real archive entry");
        Check(!FileSelectionRules.CanRename(ArchiveViewMode.Archive, false, true, oneArchive), "rename respects the archive mutation guard");

        var root = CreateTestRoot("mainwindow-command-availability");
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            var engine = new FakeArchiveEngine();
            var window = new MainWindow(session, AppOptions.Parse([]), engine);
            try
            {
                window.TestUiMode = true;
                var info = new List<(string Message, string Title)>();
                MessageDialog.InfoSink = (message, title) => info.Add((message, title));
                window.ErrorNoticeSink = (_, _) => { };
                foreach (var name in new[] { "alpha.zip", "beta.zip", "plain.txt", "vol.bin.001", "vol.bin.002" })
                    File.WriteAllText(Path.Combine(root, name), "data");
                Directory.CreateDirectory(Path.Combine(root, "folder"));
                var load = window.LoadFileSystemAsync(root);
                PumpUntil(load);
                Check(load.GetAwaiter().GetResult(), "the test directory loads");
                Equal(LocalizationService.T("Main.MoreProperties", "属性"), window.MoreMenuItem("properties")!.Header,
                    "file-system mode keeps the Properties label");

                // Multi-archive selection: toolbar and menus are disabled, and a direct handler
                // invocation explains the limit instead of opening/using only the first archive.
                window.SelectFilesByName("alpha.zip", "beta.zip");
                Equal(2, window.FileList.SelectedItems.Count, "two archives are selected");
                Check(!window.ExtractButton.IsEnabled && !window.TestButton.IsEnabled, "UI-02: extract/test buttons are disabled for two archives");
                foreach (var key in new[] { "hash", "rename" })
                    Check(!window.MoreMenuItem(key)!.IsEnabled, "More/" + key + " is disabled for two archives");
                foreach (var key in new[] { "extract", "extracthere", "testarchive", "hash", "rename" })
                    Check(!window.ContextMenuItemForKey(key)!.IsEnabled, "context/" + key + " is disabled for two archives");
                Check(window.DeleteButton.IsEnabled, "delete remains available for multi-selection");
                window.RenameSelectedCore();
                Equal(1, info.Count, "F2-style rename on two rows explains the single-item limit");
                Equal(LocalizationService.T("Cmd.RenameSingleOnly", "一次仅支持重命名一个项目。请只选择一个项目。"), info[0].Message,
                    "rename handler explains that only one item can be renamed");
                info.Clear();
                InvokeAndPump(window, "HandleExtractCommandAsync");
                Equal(1, info.Count, "direct extract invocation on two archives explains the limit instead of prompting for a folder");
                Equal(LocalizationService.T("Cmd.ExtractSingleOnly", "一次仅支持解压一个压缩包。请只选择一个压缩包，或先打开压缩包后再操作。"), info[0].Message,
                    "extract handler explains that only one archive is supported");
                Equal(0, engine.OpenCalls, "extract handler does not silently open the first archive");
                InvokeAndPump(window, "HandleTestCommandAsync");
                Equal(2, info.Count, "direct test invocation on two archives explains the limit");
                Equal(LocalizationService.T("Cmd.TestSingleOnly", "一次仅支持测试一个压缩包。请只选择一个压缩包，或先打开压缩包后再操作。"), info[1].Message,
                    "test handler explains that only one archive is supported");
                Equal(0, engine.OpenCalls, "test handler does not silently open the first archive");
                info.Clear();

                // Mixed selection behaves like a multi-selection for single-item commands.
                window.SelectFilesByName("alpha.zip", "plain.txt");
                Check(!window.ExtractButton.IsEnabled && !window.TestButton.IsEnabled, "mixed archive+file selection disables extract/test");
                Check(!window.MoreMenuItem("hash")!.IsEnabled, "mixed archive+file selection disables hash");
                info.Clear();
                InvokeAndPump(window, "HandleExtractCommandAsync");
                InvokeAndPump(window, "HashSelectedCore");
                Equal(2, info.Count, "both handlers explain the single-item limit for mixed selections");
                Equal(LocalizationService.T("Cmd.HashSingleOnly", "一次仅支持对一个文件计算哈希。请只选择一个文件。"), info[^1].Message,
                    "hash handler explains that only one file can be hashed");

                // Exactly one archive: extract/test/hash are available.
                window.SelectFilesByName("alpha.zip");
                Check(window.ExtractButton.IsEnabled && window.TestButton.IsEnabled, "one archive enables extract/test");
                Check(window.MoreMenuItem("hash")!.IsEnabled, "one archive file allows hashing the archive file");
                Check(window.MoreMenuItem("split")!.IsEnabled, "one archive file can be split");
                Check(!window.MoreMenuItem("combine")!.IsEnabled, "a non-.001 file cannot be combined");
                Check(window.MoreMenuItem("rename")!.IsEnabled, "one archive file can be renamed");

                // A plain file: extract/test disabled, hash enabled.
                window.SelectFilesByName("plain.txt");
                Check(!window.ExtractButton.IsEnabled && !window.TestButton.IsEnabled, "a plain file disables extract/test");
                Check(window.MoreMenuItem("hash")!.IsEnabled, "a single plain file enables hash");
                info.Clear();
                InvokeAndPump(window, "HandleExtractCommandAsync");
                Equal(1, info.Count, "direct extract on a non-archive file explains the limit");
                Check(info[0].Message == LocalizationService.T("Cmd.ExtractSingleOnly", "一次仅支持解压一个压缩包。请只选择一个压缩包，或先打开压缩包后再操作。"),
                    "non-archive direct extract uses the same explicit explanation");
                info.Clear();

                // Split/combine with multiple files: disabled, handler explains instead of picker.
                window.SelectFilesByName("plain.txt", "vol.bin.001");
                Check(!window.MoreMenuItem("hash")!.IsEnabled, "two files disable hash");
                Check(!window.MoreMenuItem("split")!.IsEnabled, "two files disable split");
                Check(!window.MoreMenuItem("combine")!.IsEnabled, "two files disable combine");
                InvokeAndPump(window, "MoreSplitCore");
                Equal(1, info.Count, "split handler explains the single-file limit");
                Equal(LocalizationService.T("Cmd.SplitSingleSelection", "分卷一次仅支持处理一个文件。请只选择一个非 .001 分卷的文件，或取消选择后使用文件选择器。"), info[0].Message,
                    "split explanation is explicit");
                info.Clear();
                InvokeAndPump(window, "MoreCombineCore");
                Equal(1, info.Count, "combine handler explains the single-volume limit");
                Equal(LocalizationService.T("Cmd.CombineSingleSelection", "合并分卷一次仅支持选择一个 .001 起始分卷。请只选择一个 .001 文件，或取消选择后使用文件选择器。"), info[0].Message,
                    "combine explanation is explicit");
                info.Clear();

                // One .001 file: combine enabled, split disabled, hash enabled.
                window.SelectFilesByName("vol.bin.001");
                Check(window.MoreMenuItem("combine")!.IsEnabled, "one .001 first volume enables combine");
                Check(!window.MoreMenuItem("split")!.IsEnabled, "a .001 volume disables split");
                Check(window.MoreMenuItem("hash")!.IsEnabled, "one .001 file can still be hashed");
                InvokeAndPump(window, "MoreSplitCore");
                Equal(1, info.Count, "split handler refuses a .001 volume with an explanation");
                info.Clear();
                // One non-first volume: split enabled, combine disabled.
                window.SelectFilesByName("vol.bin.002");
                Check(window.MoreMenuItem("split")!.IsEnabled, "a non-first volume enables split");
                Check(!window.MoreMenuItem("combine")!.IsEnabled, "a non-first volume disables combine");

                // A folder: hash/split/combine disabled.
                window.SelectFilesByName("folder");
                Check(!window.MoreMenuItem("hash")!.IsEnabled, "a folder disables hash");
                Check(!window.MoreMenuItem("split")!.IsEnabled, "a folder disables split");
                Check(!window.MoreMenuItem("combine")!.IsEnabled, "a folder disables combine");
                info.Clear();
                InvokeAndPump(window, "MoreCombineCore");
                Equal(1, info.Count, "combine handler refuses a folder with an explanation");
                info.Clear();

                // No selection: split/combine are allowed to open the file picker; extract/test/hash are not.
                window.SelectFilesByName();
                Equal(0, window.FileList.SelectedItems.Count, "selection is cleared");
                Check(!window.ExtractButton.IsEnabled && !window.TestButton.IsEnabled, "no selection disables extract/test");
                Check(!window.MoreMenuItem("hash")!.IsEnabled, "no selection disables hash");
                Check(window.MoreMenuItem("split")!.IsEnabled, "no selection allows split to open the picker");
                Check(window.MoreMenuItem("combine")!.IsEnabled, "no selection allows combine to open the picker");
            }
            finally
            {
                window.Close();
                ResetFlowTestHooks();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DeleteTestRoot(root);
        }
    }

    private static void AccessibilityActualNamesLabelsFocusAndLocalization()
    {
        EnsureWpfApplication();
        var resources = Application.Current!.Resources;
        var localization = new LocalizationService();
        var previousLocale = localization.ActiveLocale;
        var root = CreateTestRoot("a11y-s12-sta");
        var archivePath = Path.Combine(root, "sample.zip");
        var input = Path.Combine(root, "input.txt");
        File.WriteAllText(archivePath, "placeholder");
        File.WriteAllText(input, "payload");
        using var session = new AppSession(new InMemoryRegistryBackend());
        try
        {
            static T Named<T>(FrameworkElement rootElement, string name) where T : class
                => rootElement.FindName(name) as T
                   ?? throw new InvalidOperationException("Missing named element: " + name);

            static bool TemplateHasFocusTrigger(Control control)
            {
                var template = control.Template;
                if (template is null)
                {
                    control.ApplyTemplate();
                    template = control.Template;
                }
                return template is not null &&
                       (template.Triggers.OfType<Trigger>().Any(trigger =>
                            trigger.Property == UIElement.IsKeyboardFocusedProperty ||
                            trigger.Property == UIElement.IsKeyboardFocusWithinProperty) ||
                        template.Triggers.OfType<MultiTrigger>().Any(multi =>
                            multi.Conditions.Any(c =>
                                (c.Property == UIElement.IsKeyboardFocusedProperty ||
                                 c.Property == UIElement.IsKeyboardFocusWithinProperty) &&
                                Equals(c.Value, true)) &&
                            multi.Conditions.Any(c =>
                                c.Property == InputAssist.IsKeyboardFocusVisibleProperty &&
                                Equals(c.Value, true))));
            }

            static bool StyleHasFocusTrigger(Style? style)
            {
                if (style is null)
                    return false;
                if (style.Triggers.OfType<Trigger>().Any(trigger =>
                        trigger.Property == UIElement.IsKeyboardFocusedProperty ||
                        trigger.Property == UIElement.IsKeyboardFocusWithinProperty))
                    return true;
                return StyleHasFocusTrigger(style.BasedOn);
            }

            void VerifyLocale(
                string locale, string workName, string viewerName, string editorName, string diffName,
                string pickDestName, string createPickName, string dropdownName, string workTitle, string destLabelText)
            {
                localization.Apply(locale);
                localization.ApplyToResources(resources);
                var settings = new SettingsWindow(null!, session);
                var extract = new ExtractWindow(null, session, archivePath, null, false, null);
                var create = new CreateArchiveWindow(null, session, [input]);
                try
                {
                    var workBrowse = Named<Button>(settings, "WorkBrowseButton");
                    var viewerBrowse = Named<Button>(settings, "ViewerBrowseButton");
                    var editorBrowse = Named<Button>(settings, "EditorBrowseButton");
                    var diffBrowse = Named<Button>(settings, "DiffBrowseButton");
                    var extractBrowse = Named<Button>(extract, "DestinationBrowseButton");
                    var createBrowse = Named<Button>(create, "TargetFolderBrowseButton");

                    void AssertButtonName(Button button, string expected, string label)
                    {
                        Equal(expected, AutomationProperties.GetName(button), locale + " " + label + " actual name");
                        Equal(expected, button.ToolTip as string ?? string.Empty, locale + " " + label + " actual tooltip");
                    }
                    AssertButtonName(workBrowse, workName, "settings work-folder browse");
                    AssertButtonName(viewerBrowse, viewerName, "settings viewer browse");
                    AssertButtonName(editorBrowse, editorName, "settings editor browse");
                    AssertButtonName(diffBrowse, diffName, "settings diff browse");
                    var settingsNames = new[] { workBrowse, viewerBrowse, editorBrowse, diffBrowse }
                        .Select(AutomationProperties.GetName).ToArray();
                    Equal(4, settingsNames.Distinct(StringComparer.Ordinal).Count(),
                        locale + " four settings browse buttons must have distinct accessible names");
                    Check(!settingsNames.Contains("Browse...", StringComparer.Ordinal) &&
                          !settingsNames.Contains("浏览...", StringComparer.Ordinal),
                        locale + " settings browse names must not reuse the generic ellipsis label");
                    AssertButtonName(extractBrowse, pickDestName, "extract destination browse");
                    AssertButtonName(createBrowse, createPickName, "create target-folder browse");
                    foreach (var (dropdown, label) in new[]
                             {
                                 (Named<Button>(create, "PasswordDropdownButton"), "create password dropdown"),
                                 (Named<Button>(extract, "PasswordDropdownButton"), "extract password dropdown")
                             })
                    {
                        Equal(dropdownName, AutomationProperties.GetName(dropdown), locale + " " + label + " actual name");
                        Check(!string.IsNullOrWhiteSpace(dropdown.ToolTip as string),
                            locale + " " + label + " actual tooltip must not be empty");
                    }

                    void AssertLabeledBy(Control control, TextBlock expected, string label)
                    {
                        var actual = AutomationProperties.GetLabeledBy(control);
                        Check(ReferenceEquals(actual, expected),
                            locale + " " + label + " LabeledBy must point to the actual label object");
                        Check(!string.IsNullOrWhiteSpace(expected.Text),
                            locale + " " + label + " label must have resolved localized text");
                    }
                    var workLabel = Named<TextBlock>(settings, "WorkFolderTitleText");
                    Equal(workTitle, workLabel.Text, locale + " settings work-folder label text");
                    AssertLabeledBy(Named<TextBox>(settings, "WorkPathBox"), workLabel, "settings work path");
                    AssertLabeledBy(Named<TextBox>(settings, "ViewerPathBox"), Named<TextBlock>(settings, "ViewerLabelText"), "settings viewer path");
                    AssertLabeledBy(Named<TextBox>(settings, "EditorPathBox"), Named<TextBlock>(settings, "EditorLabelText"), "settings editor path");
                    AssertLabeledBy(Named<TextBox>(settings, "DiffPathBox"), Named<TextBlock>(settings, "DiffLabelText"), "settings diff path");

                    AssertLabeledBy(Named<TextBox>(create, "TargetFolderBox"), Named<TextBlock>(create, "SaveToLabel"), "create target folder");
                    AssertLabeledBy(Named<TextBox>(create, "NameBox"), Named<TextBlock>(create, "FileNameLabel"), "create archive name");
                    AssertLabeledBy(Named<ComboBox>(create, "FormatCombo"), Named<TextBlock>(create, "FormatLabel"), "create format");
                    AssertLabeledBy(Named<ComboBox>(create, "LevelCombo"), Named<TextBlock>(create, "LevelLabel"), "create level");
                    AssertLabeledBy(Named<ComboBox>(create, "VolumeCombo"), Named<TextBlock>(create, "VolumeSizeLabel"), "create volume size");
                    AssertLabeledBy(Named<PasswordBox>(create, "PasswordInput"), Named<TextBlock>(create, "PasswordLabel"), "create masked password");
                    AssertLabeledBy(Named<TextBox>(create, "PasswordPlain"), Named<TextBlock>(create, "PasswordLabel"), "create plaintext password");
                    AssertLabeledBy(Named<ComboBox>(create, "MethodCombo"), Named<TextBlock>(create, "MethodLabel"), "create method");
                    AssertLabeledBy(Named<ComboBox>(create, "DictCombo"), Named<TextBlock>(create, "DictSizeLabel"), "create dictionary");
                    AssertLabeledBy(Named<ComboBox>(create, "SolidCombo"), Named<TextBlock>(create, "SolidLabel"), "create solid mode");
                    AssertLabeledBy(Named<ComboBox>(create, "SolidBlockSizeCombo"), Named<TextBlock>(create, "SolidBlockSizeLabel"), "create solid block size");
                    AssertLabeledBy(Named<ComboBox>(create, "ThreadsCombo"), Named<TextBlock>(create, "ThreadsLabel"), "create threads");

                    var destinationLabel = Named<TextBlock>(extract, "DestinationLabel");
                    Equal(destLabelText, destinationLabel.Text, locale + " extract destination label text");
                    AssertLabeledBy(Named<TextBox>(extract, "DestinationBox"), destinationLabel, "extract destination");
                    AssertLabeledBy(Named<ComboBox>(extract, "OverwriteCombo"), Named<TextBlock>(extract, "OverwriteLabel"), "extract overwrite");
                    AssertLabeledBy(Named<ComboBox>(extract, "EncodingCombo"), Named<TextBlock>(extract, "EncodingLabel"), "extract encoding");
                    AssertLabeledBy(Named<PasswordBox>(extract, "PasswordInput"), Named<TextBlock>(extract, "PasswordLabel"), "extract masked password");
                    AssertLabeledBy(Named<TextBox>(extract, "PasswordPlain"), Named<TextBlock>(extract, "PasswordLabel"), "extract plaintext password");

                    void AssertFocusTrigger(Control control, string label)
                        => Check(TemplateHasFocusTrigger(control),
                            locale + " " + label + " must expose a visible keyboard focus template trigger");
                    AssertFocusTrigger(workBrowse, "settings work browse");
                    AssertFocusTrigger(viewerBrowse, "settings viewer browse");
                    AssertFocusTrigger(editorBrowse, "settings editor browse");
                    AssertFocusTrigger(diffBrowse, "settings diff browse");
                    AssertFocusTrigger(extractBrowse, "extract destination browse");
                    AssertFocusTrigger(createBrowse, "create target-folder browse");
                    AssertFocusTrigger(Named<Button>(create, "PasswordDropdownButton"), "create password dropdown");
                    AssertFocusTrigger(Named<Button>(extract, "PasswordDropdownButton"), "extract password dropdown");
                    AssertFocusTrigger(Named<TextBox>(settings, "WorkPathBox"), "settings work path input");
                    AssertFocusTrigger(Named<TextBox>(create, "TargetFolderBox"), "create target folder input");
                    AssertFocusTrigger(Named<TextBox>(create, "NameBox"), "create archive name input");
                    AssertFocusTrigger(Named<TextBox>(create, "PasswordPlain"), "create plaintext password input");
                    AssertFocusTrigger(Named<ComboBox>(create, "FormatCombo"), "create format combo");
                    AssertFocusTrigger(Named<TextBox>(extract, "DestinationBox"), "extract destination input");
                    AssertFocusTrigger(Named<ComboBox>(extract, "OverwriteCombo"), "extract overwrite combo");
                    AssertFocusTrigger(Named<ComboBox>(extract, "EncodingCombo"), "extract encoding combo");
                    AssertFocusTrigger(Named<PasswordBox>(extract, "PasswordInput"), "extract masked password input");
                    AssertFocusTrigger(Named<TextBox>(extract, "PasswordPlain"), "extract plaintext password input");
                    Check(StyleHasFocusTrigger(Named<Border>(create, "PasswordComboBorder").Style),
                        locale + " create password combo wrapper style must expose a keyboard focus-within trigger");
                }
                finally
                {
                    settings.Close();
                    extract.Close();
                    create.Close();
                }
            }

            VerifyLocale("zh-Hans",
                "选择工作文件夹", "选择查看器程序", "选择编辑器程序", "选择文件比较工具",
                "选择解压目标文件夹", "选择保存文件夹", "从密码本选择已保存密码", "工作文件夹", "解压到：");
            VerifyLocale("en",
                "Choose work folder", "Choose viewer app", "Choose editor app", "Choose diff tool",
                "Choose destination folder", "Choose destination folder", "Choose a saved password from the password vault",
                "Work folder", "Extract to:");
        }
        finally
        {
            localization.Apply(previousLocale);
            localization.ApplyToResources(resources);
            DeleteTestRoot(root);
        }
    }

    private static void AccessibilityLabeledFormsListNamesAndFocusStatesD1()
    {
        EnsureWpfApplication();
        var resources = Application.Current!.Resources;
        var localization = new LocalizationService();
        var previousLocale = localization.ActiveLocale;
        var root = CreateTestRoot("a11y-d1-sta");
        var splitSource = Path.Combine(root, "sample.bin");
        var inputA = Path.Combine(root, "alpha-report.txt");
        var inputB = Path.Combine(root, "beta-notes.txt");
        File.WriteAllBytes(splitSource, [1, 2, 3, 4]);
        File.WriteAllText(inputA, "payload-a");
        File.WriteAllText(inputB, "payload-b");
        const string fictionalPassword = "FICTIONAL-PASSWORD-NEVER-SPOKEN";
        using var session = new AppSession(new InMemoryRegistryBackend());
        try
        {
            static T Named<T>(FrameworkElement rootElement, string name) where T : class
                => rootElement.FindName(name) as T
                   ?? throw new InvalidOperationException("Missing named element: " + name);

            static bool IsLogicalDescendant(DependencyObject element, DependencyObject ancestor)
            {
                for (var current = element; current is not null; current = LogicalTreeHelper.GetParent(current))
                {
                    if (ReferenceEquals(current, ancestor))
                        return true;
                }
                return false;
            }

            static void AssertLabeledBy(
                Window window, FrameworkElement control, TextBlock expected, string expectedText, string locale, string label)
            {
                var actual = AutomationProperties.GetLabeledBy(control);
                Check(ReferenceEquals(actual, expected),
                    locale + " " + label + ": LabeledBy must reference the real label element");
                Check(IsLogicalDescendant(expected, window),
                    locale + " " + label + ": the label element must be part of the window element tree");
                Check(!string.IsNullOrWhiteSpace(expected.Text), locale + " " + label + ": label text must be localized and non-empty");
                Equal(expectedText, expected.Text, locale + " " + label + ": label text");
            }

            void VerifyLocale(string locale)
            {
                localization.Apply(locale);
                localization.ApplyToResources(resources);
                var split = new SplitWindow(null!, splitSource, false);
                var advanced = new AdvancedOptionsWindow(null!, "7z", true, new AdvancedCompressOptions());
                var hash = new HashWindow(null);
                try
                {
                    AssertLabeledBy(split, Named<TextBox>(split, "DestBox"), Named<TextBlock>(split, "DestLabelText"),
                        LocalizationService.T("Split.DestSplit", ""), locale, "split destination");
                    AssertLabeledBy(split, Named<TextBox>(split, "VolumeBox"), Named<TextBlock>(split, "VolumeLabelText"),
                        LocalizationService.T("Split.VolumeLabel", ""), locale, "split volume size");
                    AssertLabeledBy(split, Named<ComboBox>(split, "VolumePresetCombo"), Named<TextBlock>(split, "VolumeLabelText"),
                        LocalizationService.T("Split.VolumeLabel", ""), locale, "split volume preset");
                    AssertLabeledBy(advanced, Named<ComboBox>(advanced, "UpdateModeCombo"), Named<TextBlock>(advanced, "UpdateModeLabelText"),
                        LocalizationService.T("Adv.UpdateMode", ""), locale, "advanced update mode");
                    AssertLabeledBy(advanced, Named<ComboBox>(advanced, "EncryptionMethodCombo"), Named<TextBlock>(advanced, "EncryptionLabelText"),
                        LocalizationService.T("Adv.Encryption", ""), locale, "advanced encryption");
                    AssertLabeledBy(advanced, Named<TextBox>(advanced, "SfxModuleBox"), Named<TextBlock>(advanced, "SfxModuleLabelText"),
                        LocalizationService.T("Adv.SfxModule", ""), locale, "advanced SFX module");
                    AssertLabeledBy(advanced, Named<ComboBox>(advanced, "WordSizeCombo"), Named<TextBlock>(advanced, "WordSizeLabelText"),
                        LocalizationService.T("Adv.WordSize", ""), locale, "advanced word size");
                    AssertLabeledBy(advanced, Named<TextBox>(advanced, "ParametersBox"), Named<TextBlock>(advanced, "CustomParamsLabelText"),
                        LocalizationService.T("Adv.CustomParams", ""), locale, "advanced custom parameters");
                    AssertLabeledBy(hash, Named<TextBox>(hash, "FilePathBox"), Named<TextBlock>(hash, "FilePathLabelText"),
                        LocalizationService.T("Hash.FilePathLabel", ""), locale, "hash file path");
                }
                finally
                {
                    split.Close();
                    advanced.Close();
                    hash.Close();
                }
            }

            VerifyLocale("zh-Hans");
            VerifyLocale("en");
            localization.Apply(previousLocale);
            localization.ApplyToResources(resources);

            Check(session.PasswordBook.Save([
                    new PasswordEntry("Fictional Account", fictionalPassword),
                    new PasswordEntry("Fictional Backup", fictionalPassword + "-2")]),
                "fictional password entries are saved for the accessible-row regression");

            var passwordBook = new PasswordBookWindow(null!, session);
            var hashWindow = new HashWindow(null);
            hashWindow.ResultsList.ItemsSource = new[]
            {
                new HashRow("SHA-256", "DEADBEEF0123456789"),
                new HashRow("BLAKE3", "CAFEBABE9876543210"),
            };
            var create = new CreateArchiveWindow(null, session, [inputA, inputB]);
            var settings = new SettingsWindow(null!, session);
            try
            {
                static void Realize(ItemsControl list)
                {
                    list.ApplyTemplate();
                    list.Measure(new Size(700, 520));
                    list.Arrange(new Rect(0, 0, 700, 520));
                    list.UpdateLayout();
                }

                static FrameworkElement RealizeContainer(ItemsControl list, int index)
                {
                    Realize(list);
                    var container = list.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
                    if (container is null)
                    {
                        list.UpdateLayout();
                        container = list.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
                    }
                    Check(container is not null,
                        list.Name + ": the real item container for row " + index + " must be generated");
                    container!.ApplyTemplate();
                    return container;
                }

                static IEnumerable<DependencyObject> VisualDescendants(DependencyObject rootElement)
                {
                    var count = VisualTreeHelper.GetChildrenCount(rootElement);
                    for (var i = 0; i < count; i++)
                    {
                        var child = VisualTreeHelper.GetChild(rootElement, i);
                        yield return child;
                        foreach (var descendant in VisualDescendants(child))
                            yield return descendant;
                    }
                }

                static void AssertAccessibleRow(
                    ItemsControl list, int index, string expectedName, string label, params string[] forbidden)
                {
                    var container = RealizeContainer(list, index);
                    var containerName = AutomationProperties.GetName(container);
                    Equal(expectedName, containerName,
                        label + ": item container accessible name must be the display name");
                    var item = list.Items[index];
                    Check(!string.Equals(containerName, item?.ToString(), StringComparison.Ordinal),
                        label + ": container name must not be an object dump");
                    var elements = new List<FrameworkElement> { container };
                    elements.AddRange(VisualDescendants(container).OfType<FrameworkElement>());
                    var namedRows = elements.Where(element =>
                        string.Equals(AutomationProperties.GetName(element), expectedName, StringComparison.Ordinal)).ToList();
                    Check(namedRows.Any(element => !ReferenceEquals(element, container)),
                        label + ": the row element inside the container must also carry the accessible name");
                    foreach (var element in elements)
                    {
                        var name = AutomationProperties.GetName(element);
                        if (name.Length == 0)
                            continue;
                        foreach (var bad in forbidden)
                        {
                            Check(!name.Contains(bad, StringComparison.OrdinalIgnoreCase),
                                label + ": accessible name must not expose password/object dump (" + bad + "): " + name);
                        }
                    }
                }

                AssertAccessibleRow(passwordBook.EntriesList, 0, "Fictional Account", "password book row",
                    fictionalPassword, "••••", "PasswordEntryRow", "Masked");
                AssertAccessibleRow(passwordBook.EntriesList, 1, "Fictional Backup", "password book row",
                    fictionalPassword, "••••", "PasswordEntryRow", "Masked");
                AssertAccessibleRow(hashWindow.ResultsList, 0, "SHA-256", "hash results row",
                    "DEADBEEF0123456789", "HashRow", "Hex =");
                AssertAccessibleRow(create.PreviewList, 0, "alpha-report.txt", "create preview row",
                    inputA, "PreviewItem", "FullPath");
                AssertAccessibleRow(create.PreviewList, 1, "beta-notes.txt", "create preview row",
                    inputB, "PreviewItem", "FullPath");

                static Trigger RequireTrigger(ControlTemplate template, DependencyProperty property, string label)
                {
                    var trigger = template.Triggers.OfType<Trigger>()
                        .FirstOrDefault(candidate => candidate.Property == property);
                    Check(trigger is not null, label + ": missing template trigger for " + property.Name);
                    return trigger!;
                }

                static bool IsLayoutProperty(DependencyProperty property)
                    => property == FrameworkElement.WidthProperty ||
                       property == FrameworkElement.HeightProperty ||
                       property == FrameworkElement.MinWidthProperty ||
                       property == FrameworkElement.MinHeightProperty ||
                       property == FrameworkElement.MaxWidthProperty ||
                       property == FrameworkElement.MaxHeightProperty ||
                       property == FrameworkElement.MarginProperty ||
                       property == Control.PaddingProperty ||
                       property == Border.BorderThicknessProperty ||
                       property == FrameworkElement.LayoutTransformProperty;

                static TriggerBase RequireFocusVisibleTrigger(ControlTemplate template, string label)
                {
                    var multi = template.Triggers.OfType<MultiTrigger>().FirstOrDefault(candidate =>
                        candidate.Conditions.Any(c => c.Property == UIElement.IsKeyboardFocusedProperty && Equals(c.Value, true)) &&
                        candidate.Conditions.Any(c => c.Property == InputAssist.IsKeyboardFocusVisibleProperty && Equals(c.Value, true)));
                    Check(multi is not null, label + ": missing keyboard-only focus-visible MultiTrigger");
                    return multi!;
                }

                static void AssertFocusTriggerDoesNotShiftLayout(TriggerBase trigger, string label)
                {
                    var setters = (trigger switch
                    {
                        Trigger t => t.Setters,
                        MultiTrigger mt => mt.Setters,
                        _ => null,
                    })?.OfType<Setter>().ToList() ?? [];
                    Check(setters.Count > 0, label + ": keyboard focus trigger must set a visible visual property");
                    foreach (var setter in setters)
                    {
                        Check(!IsLayoutProperty(setter.Property),
                            label + ": keyboard focus trigger must not change layout metric " + setter.Property.Name);
                    }
                }

                var accentBrush = Application.Current.TryFindResource("AccentBrush") as SolidColorBrush;
                var disabledBrush = Application.Current.TryFindResource("TextDisabledBrush") as SolidColorBrush;
                Check(accentBrush is not null && accentBrush.Color.A > 0, "accent brush must be a visible resource");
                Check(disabledBrush is not null && disabledBrush.Color.A > 0, "disabled text brush must exist");

                static SolidColorBrush? ResolveSetterBrush(FrameworkElement owner, object? value) => value switch
                {
                    SolidColorBrush brush => brush,
                    DynamicResourceExtension dyn when dyn.ResourceKey is not null =>
                        (owner.TryFindResource(dyn.ResourceKey) ?? Application.Current.TryFindResource(dyn.ResourceKey)) as SolidColorBrush,
                    _ => null,
                };

                // Slider: real control template, visible focus ring, distinct hover/disabled states, no layout shift.
                var slider = Named<Slider>(settings, "FontSizeSlider");
                slider.ApplyTemplate();
                var sliderTemplate = slider.Template;
                Check(sliderTemplate is not null, "slider template must be applied");
                var sliderFocus = (MultiTrigger)RequireFocusVisibleTrigger(sliderTemplate!, "slider");
                AssertFocusTriggerDoesNotShiftLayout(sliderFocus, "slider");
                var sliderFocusSetter = sliderFocus.Setters.OfType<Setter>().FirstOrDefault(setter =>
                    setter.Property == Border.BorderBrushProperty &&
                    string.Equals(setter.TargetName, "FocusRing", StringComparison.Ordinal));
                Check(sliderFocusSetter is not null, "slider focus trigger must paint the FocusRing border");
                Check(ResolveSetterBrush(slider, sliderFocusSetter!.Value) is { } sliderFocusBrush &&
                      sliderFocusBrush.Color.A > 0 && sliderFocusBrush.Color == accentBrush!.Color,
                    "slider keyboard focus ring must use the visible accent brush");
                var sliderRing = sliderTemplate!.FindName("FocusRing", slider) as Border;
                Check(sliderRing is not null, "slider template must contain the real FocusRing element");
                Equal(new Thickness(1), sliderRing!.BorderThickness,
                    "slider focus ring thickness stays constant to avoid layout shift");
                Check(sliderRing.BorderBrush is SolidColorBrush sliderRestBrush && sliderRestBrush.Color.A == 0,
                    "slider focus ring is invisible at rest");
                var sliderDisabled = RequireTrigger(sliderTemplate!, UIElement.IsEnabledProperty, "slider");
                var sliderDisabledSetters = sliderDisabled.Setters.OfType<Setter>().ToList();
                Check(sliderDisabledSetters.Any(setter => setter.Property == UIElement.OpacityProperty &&
                                                         setter.Value is double opacity && opacity < 1.0),
                    "slider disabled state must be visibly distinct via reduced opacity");
                Check(sliderDisabledSetters.Any(setter => setter.Property == Border.BackgroundProperty &&
                                                         ResolveSetterBrush(slider, setter.Value) is { } disabledTrack &&
                                                         disabledTrack.Color == disabledBrush!.Color),
                    "slider disabled state must recolor the track with the disabled brush");
                var track = sliderTemplate!.FindName("PART_Track", slider) as Track;
                Check(track is not null, "slider template must expose PART_Track");
                var thumb = track!.Thumb;
                thumb.ApplyTemplate();
                var thumbTemplate = thumb.Template;
                Check(thumbTemplate is not null, "slider thumb template must be applied");
                var thumbHover = RequireTrigger(thumbTemplate!, UIElement.IsMouseOverProperty, "slider thumb");
                Check(thumbHover.Setters.OfType<Setter>().Any(setter => setter.Value is double width && Math.Abs(width - 12) < 0.01),
                    "slider hover state must remain visible via the larger thumb dot");
                Check(slider.Height == 24.0, "slider outer height must stay unchanged");

                // SettingsNavItemStyle: selected, hover, disabled and keyboard focus must be distinguishable.
                var nav = Named<ListBox>(settings, "NavList");
                var navItem = RealizeContainer(nav, 0) as ListBoxItem;
                Check(navItem is not null, "settings nav container must be a ListBoxItem");
                Equal(38.0, navItem!.MinHeight, "settings nav item min height stays 38");
                Check(double.IsNaN(navItem.Height), "settings nav item height must stay Auto so 32pt text never clips (R9-F1)");
                Equal(new Thickness(0, 1, 0, 1), navItem.Margin, "settings nav item margin is unchanged");
                navItem.ApplyTemplate();
                var navTemplate = navItem.Template;
                Check(navTemplate is not null, "settings nav item template must be applied");
                var navSelected = RequireTrigger(navTemplate!, ListBoxItem.IsSelectedProperty, "settings nav item selected");
                var navHover = RequireTrigger(navTemplate!, UIElement.IsMouseOverProperty, "settings nav item hover");
                var navFocus = (MultiTrigger)RequireFocusVisibleTrigger(navTemplate!, "settings nav item focus");
                var navDisabled = RequireTrigger(navTemplate!, UIElement.IsEnabledProperty, "settings nav item disabled");
                AssertFocusTriggerDoesNotShiftLayout(navFocus, "settings nav item");
                var navSelectedBackground = navSelected.Setters.OfType<Setter>().FirstOrDefault(setter =>
                    setter.Property == Border.BackgroundProperty &&
                    string.Equals(setter.TargetName, "Bd", StringComparison.Ordinal));
                Check(ResolveSetterBrush(navItem, navSelectedBackground?.Value) is { } selectedBrush &&
                      selectedBrush.Color == Color.FromRgb(0xE8, 0xE8, 0xE8),
                    "settings nav selected state must use the distinct selected background");
                var navIndicator = navSelected.Setters.OfType<Setter>().FirstOrDefault(setter =>
                    setter.TargetName == "Indicator" && setter.Property == UIElement.VisibilityProperty);
                Check(navIndicator is not null && Equals(navIndicator.Value, Visibility.Visible),
                    "settings nav selected state must show the selection indicator");
                var navHoverBackground = navHover.Setters.OfType<Setter>().FirstOrDefault(setter =>
                    setter.Property == Border.BackgroundProperty &&
                    string.Equals(setter.TargetName, "Bd", StringComparison.Ordinal));
                Check(ResolveSetterBrush(navItem, navHoverBackground?.Value) is { } hoverBrush &&
                      ResolveSetterBrush(navItem, navSelectedBackground?.Value) is { } selectedBrush2 &&
                      hoverBrush.Color != selectedBrush2.Color,
                    "settings nav hover state must be distinguishable from selected");
                var navFocusSetter = navFocus.Setters.OfType<Setter>().FirstOrDefault(setter =>
                    setter.Property == Border.BorderBrushProperty &&
                    string.Equals(setter.TargetName, "FocusRing", StringComparison.Ordinal));
                Check(ResolveSetterBrush(navItem, navFocusSetter?.Value) is { } navFocusBrush &&
                      navFocusBrush.Color == accentBrush!.Color,
                    "settings nav keyboard focus must paint a visible accent ring");
                var navRing = navTemplate!.FindName("FocusRing", navItem) as Border;
                Check(navRing is not null, "settings nav template must contain the real FocusRing overlay");
                Equal(new Thickness(2), navRing!.BorderThickness,
                    "settings nav focus ring thickness stays constant to avoid layout shift");
                Check(navRing.BorderBrush is SolidColorBrush navRestBrush && navRestBrush.Color.A == 0,
                    "settings nav focus ring is invisible at rest");
                var navDisabledSetters = navDisabled.Setters.OfType<Setter>().ToList();
                Check(navDisabledSetters.Any(setter => setter.Property == Control.ForegroundProperty &&
                                                      ResolveSetterBrush(navItem, setter.Value) is { } navDisabledForeground &&
                                                      navDisabledForeground.Color == disabledBrush!.Color),
                    "settings nav disabled state must use the disabled foreground");
                Check(navDisabledSetters.Any(setter => setter.Property == UIElement.OpacityProperty &&
                                                      setter.Value is double navOpacity && navOpacity < 1.0),
                    "settings nav disabled state must be visibly distinct via reduced opacity");
                foreach (var trigger in new TriggerBase[] { navSelected, navHover, navFocus, navDisabled })
                {
                    var triggerSetters = trigger switch
                    {
                        Trigger t => t.Setters,
                        MultiTrigger mt => mt.Setters,
                        _ => null,
                    };
                    foreach (var setter in triggerSetters!.OfType<Setter>())
                    {
                        Check(!IsLayoutProperty(setter.Property),
                            "settings nav state trigger must not change layout metric " + setter.Property.Name);
                    }
                }
                Check(navItem.FocusVisualStyle is null,
                    "settings nav item renders keyboard focus through its template ring");
            }
            finally
            {
                passwordBook.Close();
                hashWindow.Close();
                create.Close();
                settings.Close();
            }
        }
        finally
        {
            localization.Apply(previousLocale);
            localization.ApplyToResources(resources);
            DeleteTestRoot(root);
        }
    }

    private static void FitColumnsToViewportKeepsColumnWidthsSafeAcrossFontSizesAndViewportsR8D1()
    {
        EnsureWpfApplication();
        var resources = Application.Current!.Resources;
        var fit = typeof(MainWindow).GetMethod("FitColumnsToViewport", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("MainWindow.FitColumnsToViewport is missing");
        var apply = typeof(MainWindow).GetMethod("ApplySettingsToUi", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("MainWindow.ApplySettingsToUi is missing");
        var columns = new (string Name, Func<MainWindow, GridViewColumn> Column)[]
        {
            ("Name", w => w.NameColumn),
            ("Size", w => w.SizeColumn),
            ("Type", w => w.TypeColumn),
            ("Modified", w => w.ModifiedColumn),
        };
        try
        {
            foreach (var points in new[] { 6u, 10u, 13u, 32u })
            {
                FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, points * 10);
                foreach (var viewportWidth in new[] { 760.0, 1800.0 })
                {
                    foreach (var showTypeColumn in new[] { false, true })
                    {
                        var label = $"{points}pt/{viewportWidth:0} DIP/type={showTypeColumn}";
                        var backend = new InMemoryRegistryBackend();
                        var store = new SettingsStore(backend);
                        var seed = store.Load();
                        seed.ShowTypeColumn = showTypeColumn;
                        Check(store.Save(seed), label + ": seed settings save");
                        using var session = new AppSession(backend);
                        var window = new MainWindow(session, AppOptions.Parse([]), new FakeArchiveEngine());
                        try
                        {
                            window.TestUiMode = true;
                            apply.Invoke(window, null);

                            // Realize the actual MainWindow content tree at the requested viewport
                            // width. This runs the same SizeChanged -> FitColumnsToViewport path as a
                            // real 760/1800 DIP window without showing it on the desktop.
                            var root = window.RootLayout;
                            root.Measure(new Size(viewportWidth, 600));
                            root.Arrange(new Rect(0, 0, viewportWidth, 600));
                            root.UpdateLayout();
                            Check(Math.Abs(window.FileList.ActualWidth - viewportWidth) < 0.5,
                                $"{label}: FileList must be realized at the requested viewport width (actual {window.FileList.ActualWidth:0.##})");

                            Exception? failure = null;
                            try
                            {
                                fit.Invoke(window, null);
                            }
                            catch (TargetInvocationException exception)
                            {
                                failure = exception.InnerException ?? exception;
                            }
                            Check(failure is null,
                                $"{label}: FitColumnsToViewport must not throw ({failure?.GetType().Name}: {failure?.Message})");

                            Equal(showTypeColumn ? 4 : 3, window.DetailsGridView.Columns.Count,
                                label + ": visible column count preserved");
                            foreach (var (name, getColumn) in columns)
                            {
                                var column = getColumn(window);
                                Check(double.IsFinite(column.Width),
                                    $"{label}: {name} column width must be finite (was {column.Width})");
                                Check(column.Width >= 0.0,
                                    $"{label}: {name} column width must be >= 0 (was {column.Width})");
                            }
                        }
                        finally
                        {
                            window.Close();
                        }
                    }
                }
            }
        }
        finally
        {
            FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, HelloZipDefaults.DefaultFontSizeTenths);
        }
    }

    private static void HashWindowAlgorithmOptionsContract()
    {
        EnsureWpfApplication();
        var window = new HashWindow(null);
        try
        {
            Check(window.Md5Check.Content?.ToString() == "MD5", "HashWindow exposes an MD5 checkbox");
            Check(window.Sha512Check.Content?.ToString() == "SHA-512", "HashWindow exposes a SHA-512 checkbox");
            Check(window.Md5Check.IsChecked == true && window.Sha512Check.IsChecked == true,
                "MD5 and SHA-512 are selected by default like the existing algorithms");
        }
        finally
        {
            try { window.Close(); } catch { }
        }
        var code = Read("src", "HelloZip", "Windows", "HashWindow.xaml.cs");
        Check(code.Contains("HashKind.Md5", StringComparison.Ordinal) &&
              code.Contains("HashKind.Sha512", StringComparison.Ordinal),
            "HashWindow ComputeAsync must collect the MD5 and SHA-512 selections");
    }

    private static void DynamicFontLayoutSettingsWindowR9F1()
    {
        EnsureWpfApplication();
        var resources = Application.Current!.Resources;
        var localization = new LocalizationService();
        var previousLocale = localization.ActiveLocale;

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var nested in Descendants(child))
                    yield return nested;
            }
        }

        static void Layout(FrameworkElement content, double width, double height)
        {
            for (var pass = 0; pass < 3; pass++)
            {
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
            }
        }

        try
        {
            foreach (var locale in new[] { "zh-Hans", "en" })
            {
                foreach (var tenths in new uint[] { 60, 100, 130, 320 })
                {
                    var fontDip = tenths * 96.0 / 720.0;
                    using var session = new AppSession(new InMemoryRegistryBackend());
                    session.Settings.Language = locale;
                    session.Settings.FontSizeTenths = tenths;
                    session.ApplyResources();
                    var win = new SettingsWindow(null, session);
                    try
                    {
                        var content = (FrameworkElement)win.Content;
                        Layout(content, win.Width, win.Height);

                        // Every nav item must grow tall enough to hold its font line height (previously fixed Height=38 clipped 32pt).
                        foreach (var raw in win.NavList.Items)
                        {
                            if (raw is ListBoxItem item)
                            {
                                Check(item.ActualHeight + 1.0 >= fontDip,
                                    $"SettingsWindow nav item ({locale} {tenths / 10.0:0.#}pt) clipped vertically: {item.ActualHeight:0.#} < {fontDip:0.#}");
                            }
                        }

                        // Walk all 7 pages and confirm visible buttons and dropdowns do not clip below font height.
                        for (var tab = 0; tab < 7; tab++)
                        {
                            win.SelectSection(tab);
                            Layout(content, win.Width, win.Height);
                            foreach (var button in Descendants(content).OfType<Button>())
                            {
                                if (button.Visibility != Visibility.Visible || button.ActualWidth <= 0)
                                    continue;
                                if (button.Content is Viewbox)
                                {
                                    Check(Math.Abs(button.ActualWidth - button.ActualHeight) < 0.5 && button.ActualWidth >= 36,
                                        $"SettingsWindow icon button '{button.Name}' tab={tab} ({locale} {tenths / 10.0:0.#}pt) must remain square: {button.ActualWidth:0.#}x{button.ActualHeight:0.#}");
                                    continue;
                                }
                                Check(button.ActualHeight + 1.0 >= fontDip,
                                    $"SettingsWindow button '{button.Name}' tab={tab} ({locale} {tenths / 10.0:0.#}pt) clipped vertically: {button.ActualHeight:0.#} < {fontDip:0.#}");
                            }
                            foreach (var combo in Descendants(content).OfType<ComboBox>())
                            {
                                if (combo.Visibility != Visibility.Visible || combo.ActualWidth <= 0)
                                    continue;
                                Check(combo.ActualHeight + 1.0 >= fontDip,
                                    $"SettingsWindow combo '{combo.Name}' tab={tab} ({locale} {tenths / 10.0:0.#}pt) clipped vertically: {combo.ActualHeight:0.#} < {fontDip:0.#}");
                            }
                        }
                        // Verify About page rounded-square icon buttons in tab 6.
                        Check(win.AboutGitHubButton.ToolTip?.ToString()?.Contains(SettingsWindow.ProjectGitHubUrl, StringComparison.Ordinal) == true,
                            $"SettingsWindow AboutGitHubButton tooltip ({locale})");
                        Check(win.AuthorTaijiButton.ToolTip?.ToString()?.Contains(SettingsWindow.AuthorTaijiUrl, StringComparison.Ordinal) == true,
                            $"SettingsWindow AuthorTaijiButton tooltip ({locale})");
                        Check(win.AuthorCmosButton.ToolTip?.ToString()?.Contains(SettingsWindow.AuthorCmosUrl, StringComparison.Ordinal) == true,
                            $"SettingsWindow AuthorCmosButton tooltip ({locale})");
                    }
                    finally
                    {
                        win.Close();
                    }
                }
            }
        }
        finally
        {
            localization.ApplyUi(previousLocale);
            localization.ApplyToResources(resources);
            FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, HelloZipDefaults.DefaultFontSizeTenths);
        }
    }

    private static void DynamicFontLayoutHashAndCreateWindowsR8D4()
    {
        EnsureWpfApplication();
        var resources = Application.Current!.Resources;
        var localization = new LocalizationService();
        var previousLocale = localization.ActiveLocale;
        var root = CreateTestRoot("r8-d4-font-layout");
        var inputA = Path.Combine(root, "alpha.txt");
        var inputB = Path.Combine(root, "beta-report.txt");
        File.WriteAllText(inputA, new string('A', 40));
        File.WriteAllText(inputB, new string('B', 2048));
        using var session = new AppSession(new InMemoryRegistryBackend());
        var updatePreviewLimit = typeof(CreateArchiveWindow).GetMethod(
            "UpdatePreviewListHeightLimit", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("CreateArchiveWindow.UpdatePreviewListHeightLimit is missing");
        var applyResponsive = typeof(CreateArchiveWindow).GetMethod(
            "ApplyResponsiveLayout", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("CreateArchiveWindow.ApplyResponsiveLayout is missing");

        static IEnumerable<DependencyObject> VisualDescendants(DependencyObject rootElement)
        {
            var count = VisualTreeHelper.GetChildrenCount(rootElement);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(rootElement, i);
                yield return child;
                foreach (var descendant in VisualDescendants(child))
                    yield return descendant;
            }
        }

        static Rect BoundsIn(FrameworkElement element, Visual ancestor)
        {
            var topLeft = element.TransformToAncestor(ancestor).Transform(new Point(0, 0));
            return new Rect(topLeft, new Size(element.ActualWidth, element.ActualHeight));
        }

        static void LayoutWindowContent(FrameworkElement content, double width, double height)
        {
            for (var pass = 0; pass < 3; pass++)
            {
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
            }
        }

        static void CheckNoHorizontalOverlap(Rect left, Rect right, string label)
        {
            Check(left.Right <= right.Left + 0.5,
                $"{label}: horizontal overlap ({left.Left:0.#}..{left.Right:0.#} vs {right.Left:0.#}..{right.Right:0.#})");
        }

        static void CheckTextFits(TextBlock textBlock, string label)
        {
            var text = textBlock.Text;
            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(textBlock.FontFamily, textBlock.FontStyle, textBlock.FontWeight, textBlock.FontStretch),
                textBlock.FontSize,
                Brushes.Black,
                1.0);
            Check(textBlock.ActualWidth + 1.5 >= formatted.WidthIncludingTrailingWhitespace,
                $"{label}: text '{text}' clipped horizontally (actual {textBlock.ActualWidth:0.#} < needed {formatted.WidthIncludingTrailingWhitespace:0.#})");
            Check(textBlock.ActualHeight + 1.5 >= formatted.Height * 0.9,
                $"{label}: text '{text}' clipped vertically (actual {textBlock.ActualHeight:0.#} < needed {formatted.Height:0.#})");
        }

        var sampleHashes = new[]
        {
            new HashRow("Crc32", "A1B2C3D4"),
            new HashRow("Crc64", "0123456789ABCDEF"),
            new HashRow("Sha1", "0123456789ABCDEF0123456789ABCDEF01234567"),
            new HashRow("Sha256", "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF"),
            new HashRow("XxHash64", "FEDCBA9876543210"),
            new HashRow("Blake3", "89ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF01234567"),
        };

        try
        {
            foreach (var locale in new[] { "zh-Hans", "en" })
            {
                localization.Apply(locale);
                localization.ApplyToResources(resources);

                foreach (var points in new[] { 6u, 10u, 13u, 32u })
                {
                    FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, points * 10);
                    var fontDip = (double)resources["AppFontSize"];

                    // --- HashWindow at default window size (800x520 DIP -> ~784x481 client) ---
                    var hash = new HashWindow(null);
                    try
                    {
                        var hashContent = hash.Content as FrameworkElement
                            ?? throw new InvalidOperationException("HashWindow.Content missing");
                        hash.ResultsList.ItemsSource = sampleHashes;
                        var clientW = hash.Width - 16.0;
                        var clientH = hash.Height - 39.0;
                        LayoutWindowContent(hashContent, clientW, clientH);

                        var label = $"HashWindow {locale} {points}pt";
                        var bodyScroll = (ScrollViewer)hash.FindName("BodyScrollViewer");
                        var resultsCard = (Border)hash.FindName("ResultsCard");
                        var resultsHeader = (Border)hash.FindName("ResultsHeader");
                        var computeBtn = hash.ComputeButton;
                        var copyBtn = hash.CopyButton;

                        Check(bodyScroll.Visibility == Visibility.Visible && bodyScroll.ActualHeight > 0,
                            $"{label}: BodyScrollViewer must be visible with positive height");
                        Check(resultsCard.ActualHeight >= 180.0 - 0.5,
                            $"{label}: ResultsCard must not collapse (actual {resultsCard.ActualHeight:0.#})");
                        Check(hash.ResultsList.ActualWidth > 400.0,
                            $"{label}: ResultsList width must stay wide (actual {hash.ResultsList.ActualWidth:0.#})");
                        Check(hash.ResultsList.ActualHeight >= Math.Min(120.0, fontDip * 2.5),
                            $"{label}: ResultsList height must remain usable (actual {hash.ResultsList.ActualHeight:0.#})");
                        Check(resultsHeader.ActualHeight >= fontDip,
                            $"{label}: ResultsHeader height must fit font (actual {resultsHeader.ActualHeight:0.#}, font {fontDip:0.#})");

                        var headerTexts = VisualDescendants(resultsHeader).OfType<TextBlock>().ToList();
                        Check(headerTexts.Count >= 2, $"{label}: ResultsHeader must expose algorithm and result headers");
                        CheckTextFits(headerTexts[0], $"{label} header '{headerTexts[0].Text}'");
                        CheckNoHorizontalOverlap(BoundsIn(headerTexts[0], resultsHeader), BoundsIn(headerTexts[1], resultsHeader),
                            $"{label} header columns");

                        var prevBottom = double.NegativeInfinity;
                        for (var i = 0; i < sampleHashes.Length; i++)
                        {
                            var container = hash.ResultsList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                            Check(container is not null, $"{label}: row {i} container must be generated");
                            var rowRect = BoundsIn(container!, hash.ResultsList);
                            Check(rowRect.Height >= fontDip,
                                $"{label}: row {i} height {rowRect.Height:0.#} must fit font {fontDip:0.#}");
                            Check(rowRect.Width > 300.0,
                                $"{label}: row {i} width {rowRect.Width:0.#} must stay readable");
                            if (i > 0)
                                Check(rowRect.Top >= prevBottom - 0.5,
                                    $"{label}: row {i} overlaps row {i - 1} ({rowRect.Top:0.#} < {prevBottom:0.#})");
                            prevBottom = rowRect.Bottom;

                            var rowTexts = VisualDescendants(container!).OfType<TextBlock>().ToList();
                            Check(rowTexts.Count >= 2, $"{label}: row {i} must have algorithm and hex texts");
                            CheckTextFits(rowTexts[0], $"{label} row {i} algo '{rowTexts[0].Text}'");
                            CheckNoHorizontalOverlap(BoundsIn(rowTexts[0], container!), BoundsIn(rowTexts[1], container!),
                                $"{label} row {i} algo vs hex");
                        }

                        var scrollRect = BoundsIn(bodyScroll, hashContent);
                        var computeRect = BoundsIn(computeBtn, hashContent);
                        var copyRect = BoundsIn(copyBtn, hashContent);
                        Check(computeRect.Top >= scrollRect.Bottom - 0.5,
                            $"{label}: footer ComputeButton must stay outside BodyScrollViewer");
                        Check(computeRect.Height >= fontDip && copyRect.Height >= fontDip,
                            $"{label}: footer buttons must fit font height");
                        CheckNoHorizontalOverlap(computeRect, copyRect, $"{label} footer buttons");
                    }
                    finally
                    {
                        hash.Close();
                    }

                    // --- CreateArchiveWindow at default window size (980x590 DIP -> ~964x551 client) ---
                    var create = new CreateArchiveWindow(null, session, [inputA, inputB]);
                    try
                    {
                        var createContent = create.Content as FrameworkElement
                            ?? throw new InvalidOperationException("CreateArchiveWindow.Content missing");
                        var clientW = create.Width - 16.0;
                        var clientH = create.Height - 39.0;
                        applyResponsive.Invoke(create, null);
                        LayoutWindowContent(createContent, clientW, clientH);
                        updatePreviewLimit.Invoke(create, null);
                        LayoutWindowContent(createContent, clientW, clientH);

                        var label = $"CreateArchiveWindow {locale} {points}pt";
                        var mainScroll = (ScrollViewer)create.FindName("MainScrollViewer");
                        var mainGrid = (Grid)create.FindName("MainContentGrid");
                        var leftPane = (Grid)create.FindName("LeftPaneGrid");
                        var rightCard = (Border)create.FindName("RightPaneCard");
                        var previewHeader = (Border)create.FindName("PreviewHeader");
                        var previewList = (ListView)create.FindName("PreviewList");
                        var suffixBadge = (Border)create.FindName("SuffixBadge");
                        var suffixText = (TextBlock)create.FindName("SuffixText");
                        var folderBox = (TextBox)create.FindName("TargetFolderBox");
                        var folderBtn = (Button)create.FindName("TargetFolderBrowseButton");
                        var pwdBorder = (Border)create.FindName("PasswordComboBorder");

                        Check(mainGrid.ActualWidth <= mainScroll.ViewportWidth + 1.5,
                            $"{label}: MainContentGrid must fit viewport width without horizontal overflow ({mainGrid.ActualWidth:0.#} vs {mainScroll.ViewportWidth:0.#})");

                        var leftRect = BoundsIn(leftPane, mainGrid);
                        var rightRect = BoundsIn(rightCard, mainGrid);
                        if (points == 32u)
                        {
                            Check(rightRect.Top >= leftRect.Bottom - 0.5,
                                $"{label}: RightPaneCard must stack below LeftPaneGrid at 32pt (rightTop={rightRect.Top:0.#}, leftBottom={leftRect.Bottom:0.#})");
                        }
                        else
                        {
                            Check(rightRect.Left >= leftRect.Right - 0.5,
                                $"{label}: RightPaneCard must sit beside LeftPaneGrid at {points}pt");
                        }

                        // Preview header & rows: no clipping or column overlap
                        Check(previewHeader.ActualHeight >= fontDip,
                            $"{label}: PreviewHeader height must fit font ({previewHeader.ActualHeight:0.#} vs {fontDip:0.#})");
                        var previewHeaderTexts = VisualDescendants(previewHeader).OfType<TextBlock>().ToList();
                        Check(previewHeaderTexts.Count == 3, $"{label}: PreviewHeader must have 3 column headers");
                        CheckNoHorizontalOverlap(
                            BoundsIn(previewHeaderTexts[0], previewHeader),
                            BoundsIn(previewHeaderTexts[1], previewHeader),
                            $"{label} preview header Name vs Size");
                        CheckNoHorizontalOverlap(
                            BoundsIn(previewHeaderTexts[1], previewHeader),
                            BoundsIn(previewHeaderTexts[2], previewHeader),
                            $"{label} preview header Size vs Path");
                        CheckTextFits(previewHeaderTexts[1], $"{label} preview header Size");

                        Check(previewList.ActualHeight >= Math.Max(80.0, Math.Round(fontDip * 3.0)) - 2.0,
                            $"{label}: PreviewList must keep usable height ({previewList.ActualHeight:0.#})");
                        var row0 = previewList.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
                        Check(row0 is not null, $"{label}: PreviewList row 0 must be generated");
                        var row0Texts = VisualDescendants(row0!).OfType<TextBlock>().ToList();
                        Check(row0Texts.Count == 3, $"{label}: PreviewList row 0 must have 3 text columns");
                        CheckNoHorizontalOverlap(BoundsIn(row0Texts[0], row0!), BoundsIn(row0Texts[1], row0!),
                            $"{label} preview row 0 Name vs Size");
                        CheckNoHorizontalOverlap(BoundsIn(row0Texts[1], row0!), BoundsIn(row0Texts[2], row0!),
                            $"{label} preview row 0 Size vs Path");
                        CheckTextFits(row0Texts[1], $"{label} preview row 0 Size '{row0Texts[1].Text}'");

                        // Suffix badge, folder button, password combo border must grow with font
                        Check(suffixBadge.ActualHeight >= suffixText.ActualHeight + 1.0 &&
                              suffixBadge.ActualWidth >= suffixText.ActualWidth + 1.0,
                            $"{label}: SuffixBadge must contain SuffixText without clipping ({suffixBadge.ActualWidth:0.#}x{suffixBadge.ActualHeight:0.#} vs {suffixText.ActualWidth:0.#}x{suffixText.ActualHeight:0.#})");
                        CheckTextFits(suffixText, $"{label} SuffixText");
                        Check(Math.Abs(folderBtn.ActualHeight - folderBox.ActualHeight) <= 2.0,
                            $"{label}: TargetFolderBrowseButton height must match TargetFolderBox ({folderBtn.ActualHeight:0.#} vs {folderBox.ActualHeight:0.#})");
                        Check(pwdBorder.ActualHeight >= fontDip + 4.0,
                            $"{label}: PasswordComboBorder height must fit font ({pwdBorder.ActualHeight:0.#} vs {fontDip:0.#})");

                        // Every labeled ComboBox/Password control must remain visible inside MainContentGrid
                        var fieldPairs = new (string Name, string LabelName, string ControlName)[]
                        {
                            ("Format", "FormatLabel", "FormatCombo"),
                            ("Level", "LevelLabel", "LevelCombo"),
                            ("Volume", "VolumeSizeLabel", "VolumeCombo"),
                            ("Password", "PasswordLabel", "PasswordComboBorder"),
                            ("Method", "MethodLabel", "MethodCombo"),
                            ("Dict", "DictSizeLabel", "DictCombo"),
                            ("Solid", "SolidLabel", "SolidCombo"),
                            ("SolidBlockSize", "SolidBlockSizeLabel", "SolidBlockSizeCombo"),
                            ("Threads", "ThreadsLabel", "ThreadsCombo"),
                        };
                        foreach (var (fieldName, labelName, controlName) in fieldPairs)
                        {
                            var lbl = (TextBlock)create.FindName(labelName);
                            var ctrl = (FrameworkElement)create.FindName(controlName);
                            var lblRect = BoundsIn(lbl, mainGrid);
                            var ctrlRect = BoundsIn(ctrl, mainGrid);
                            Check(ctrlRect.Width >= 80.0,
                                $"{label}: {fieldName} control width too small ({ctrlRect.Width:0.#})");
                            Check(ctrlRect.Height >= fontDip + 4.0,
                                $"{label}: {fieldName} control height clipped ({ctrlRect.Height:0.#} vs font {fontDip:0.#})");
                            Check(ctrlRect.Left >= -0.5 && ctrlRect.Right <= mainGrid.ActualWidth + 0.5,
                                $"{label}: {fieldName} control overflows MainContentGrid ({ctrlRect.Left:0.#}..{ctrlRect.Right:0.#} vs 0..{mainGrid.ActualWidth:0.#})");
                            CheckNoHorizontalOverlap(lblRect, ctrlRect, $"{label} {fieldName} label vs control");
                        }

                        var advBtn = (Button)create.FindName("AdvancedOptionsButton");
                        var mainScrollRect = BoundsIn(mainScroll, createContent);
                        var advRect = BoundsIn(advBtn, createContent);
                        Check(advRect.Top >= mainScrollRect.Bottom - 0.5,
                            $"{label}: AdvancedOptionsButton must stay outside MainScrollViewer");
                        Check(advRect.Height >= fontDip,
                            $"{label}: footer button height must fit font");
                    }
                    finally
                    {
                        create.Close();
                    }
                }
            }
        }
        finally
        {
            FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, HelloZipDefaults.DefaultFontSizeTenths);
            localization.Apply(previousLocale);
            localization.ApplyToResources(resources);
            DeleteTestRoot(root);
        }
    }

    private static void DynamicFontResourcesPreserveAccessibleNamesD2()
    {
        EnsureWpfApplication();
        var resources = Application.Current!.Resources;
        var localization = new LocalizationService();
        var previousLocale = localization.ActiveLocale;
        var root = CreateTestRoot("d2-font");
        using var session = new AppSession(new InMemoryRegistryBackend());
        try
        {
            static MessageDialog NewMessageDialog(string title, string message)
            {
                var ctor = typeof(MessageDialog).GetConstructor(
                    BindingFlags.NonPublic | BindingFlags.Instance, null,
                    [typeof(string), typeof(string), typeof(string), typeof(string), typeof(string)], null)
                    ?? throw new InvalidOperationException("MessageDialog constructor missing");
                return (MessageDialog)ctor.Invoke(new object?[] { title, message, "确定", null, null });
            }

            static TextInputDialog NewTextInputDialog(string title, string label, string initial)
            {
                var ctor = typeof(TextInputDialog).GetConstructor(
                    BindingFlags.NonPublic | BindingFlags.Instance, null,
                    [typeof(string), typeof(string), typeof(string), typeof(bool), typeof(bool)], null)
                    ?? throw new InvalidOperationException("TextInputDialog constructor missing");
                return (TextInputDialog)ctor.Invoke(new object?[] { title, label, initial, false, false });
            }

            foreach (var points in new[] { 6u, 10u, 13u, 32u })
            {
                FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, points * 10);
                var heading = (double)resources["AppHeadingFontSize"];
                var caption = (double)resources["AppCaptionFontSize"];
                var iconSize = (double)resources["AppIconSize"];
                var iconFont = resources["AppIconFont"] as FontFamily
                    ?? throw new InvalidOperationException("AppIconFont resource missing");
                var message = NewMessageDialog("标题甲", "正文甲");
                var typed = NewTextInputDialog("标题乙", "名称", "初始值");
                var hash = new HashWindow(null);
                var book = new PasswordBookWindow(null!, session);
                var progress = new ProgressWindow(null, "进度", "描述", _ => Task.CompletedTask);
                try
                {
                    Equal(heading, message.TitleText.FontSize, points + "pt MessageDialog title follows AppHeadingFontSize");
                    Equal("标题甲", message.TitleText.Text, points + "pt MessageDialog title text preserved");
                    Equal("标题甲", message.Title, points + "pt MessageDialog window title preserved");
                    Equal(heading, typed.TitleText.FontSize, points + "pt TextInputDialog title follows AppHeadingFontSize");
                    Equal("标题乙", typed.TitleText.Text, points + "pt TextInputDialog title text preserved");
                    Equal("名称", typed.LabelText.Text, points + "pt TextInputDialog label preserved");
                    Check(ReferenceEquals(AutomationProperties.GetLabeledBy(typed.InputBox), typed.LabelText),
                        points + "pt TextInputDialog editor keeps its label link");
                    Equal(caption, hash.ProgressText.FontSize, points + "pt HashWindow progress text follows AppCaptionFontSize");
                    Check(ReferenceEquals(AutomationProperties.GetLabeledBy(hash.FilePathBox), hash.FilePathLabelText),
                        points + "pt HashWindow path field keeps its label link");
                    Equal(LocalizationService.T("Common.MoveUp", "上移"), AutomationProperties.GetName(book.MoveUpButton),
                        points + "pt MoveUp accessible name preserved");
                    Equal(LocalizationService.T("Common.MoveDown", "下移"), AutomationProperties.GetName(book.MoveDownButton),
                        points + "pt MoveDown accessible name preserved");
                    Equal(LocalizationService.T("Common.MoveUp", "上移"), book.MoveUpButton.ToolTip as string ?? string.Empty,
                        points + "pt MoveUp tooltip preserved");
                    Equal(iconSize, book.MoveUpButton.FontSize, points + "pt MoveUp icon follows AppIconSize");
                    Equal(iconSize, book.MoveDownButton.FontSize, points + "pt MoveDown icon follows AppIconSize");
                    Equal(iconFont.Source, book.MoveUpButton.FontFamily.Source, points + "pt MoveUp icon uses AppIconFont");
                    Equal(iconFont.Source, book.MoveDownButton.FontFamily.Source, points + "pt MoveDown icon uses AppIconFont");
                    Equal("\uE70E", book.MoveUpButton.Content as string ?? string.Empty, points + "pt MoveUp glyph");
                    Equal("\uE70D", book.MoveDownButton.Content as string ?? string.Empty, points + "pt MoveDown glyph");
                    Equal(LocalizationService.T("Progress.ProgressBarName", "操作进度"),
                        AutomationProperties.GetName(progress.Progress), points + "pt progress bar accessible name preserved");
                    Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(progress.Progress),
                        points + "pt progress bar live setting preserved");

                    // Existing controls must follow later resource switches without being recreated.
                    var nextPoints = points == 32u ? 10u : 32u;
                    FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, nextPoints * 10);
                    Equal((double)resources["AppHeadingFontSize"], message.TitleText.FontSize,
                        points + "pt MessageDialog title updates dynamically");
                    Equal((double)resources["AppHeadingFontSize"], typed.TitleText.FontSize,
                        points + "pt TextInputDialog title updates dynamically");
                    Equal((double)resources["AppCaptionFontSize"], hash.ProgressText.FontSize,
                        points + "pt HashWindow progress text updates dynamically");
                    Equal((double)resources["AppIconSize"], book.MoveUpButton.FontSize,
                        points + "pt MoveUp icon size updates dynamically");
                    Equal((double)resources["AppIconSize"], book.MoveDownButton.FontSize,
                        points + "pt MoveDown icon size updates dynamically");
                    Equal(LocalizationService.T("Common.MoveUp", "上移"), AutomationProperties.GetName(book.MoveUpButton),
                        points + "pt MoveUp accessible name survives a live resource switch");
                }
                finally
                {
                    message.Close();
                    typed.Close();
                    hash.Close();
                    book.Close();
                    progress.Close();
                }
            }
        }
        finally
        {
            FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, HelloZipDefaults.DefaultFontSizeTenths);
            localization.Apply(previousLocale);
            localization.ApplyToResources(resources);
            DeleteTestRoot(root);
        }
    }

    private static void PasswordBookReadOnlyBannerDeduplicatesCauseD2()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var errors = new List<(string Message, string Title)>();
        var confirms = new List<(string Message, string Title)>();
        var confirmResult = false;
        MessageDialog.ErrorSink = (message, title) => errors.Add((message, title));
        MessageDialog.InfoSink = (_, _) => { };
        MessageDialog.ConfirmSink = (message, title) =>
        {
            confirms.Add((message, title));
            return confirmResult;
        };
        static int Occurrences(string text, string value)
        {
            if (string.IsNullOrEmpty(value))
                return 0;
            var count = 0;
            for (var index = 0; (index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length)
                count++;
            return count;
        }
        static void Click(Button button)
            => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        try
        {
            // Decryption failure: the stored reason names the cause, so the banner must not state it twice.
            var backend = new InMemoryRegistryBackend();
            const string oldCipher = "!!!not-base64!!!";
            backend.SetString("Software\\HelloZip\\PasswordBook", "EntriesProtected", oldCipher);
            using (var decryptSession = new AppSession(backend))
            {
                Check(decryptSession.PasswordBook.ProtectedLoadFailed && !decryptSession.PasswordBook.ProtectedReadFailed,
                    "corrupt ciphertext enters the decrypt-failure read-only state");
                var reason = decryptSession.PasswordBook.ProtectedLoadError ?? "\0";
                var window = new PasswordBookWindow(null!, decryptSession);
                try
                {
                    var banner = window.ReadOnlyBannerText.Text;
                    var isEn = decryptSession.Localization.IsEnglish;
                    Equal(1, Occurrences(banner, reason), "decrypt banner shows the full stored reason exactly once");
                    Equal(1, Occurrences(banner, isEn ? "could not be decrypted" : "无法解密"), "decrypt banner states 'cannot decrypt' once");
                    Check(isEn
                            ? banner.Contains("read-only", StringComparison.OrdinalIgnoreCase) &&
                              banner.Contains("original ciphertext will not be overwritten", StringComparison.OrdinalIgnoreCase)
                            : banner.Contains("只读模式", StringComparison.Ordinal) &&
                              banner.Contains("原密文不会被覆盖", StringComparison.Ordinal),
                        "decrypt banner keeps the read-only and original-ciphertext retention notice: " + banner);
                    Check(isEn
                            ? !banner.Contains("existing data will not be overwritten", StringComparison.OrdinalIgnoreCase) &&
                              !banner.Contains("Could not read the password book configuration", StringComparison.OrdinalIgnoreCase)
                            : !banner.Contains("原有数据不会被覆盖", StringComparison.Ordinal) &&
                              !banner.Contains("无法读取密码本配置", StringComparison.Ordinal),
                        "decrypt banner does not reuse the read-failure wording");
                    Check(!window.AddButton.IsEnabled && !window.EditButton.IsEnabled && !window.DeleteButton.IsEnabled &&
                          !window.MoveUpButton.IsEnabled && !window.MoveDownButton.IsEnabled,
                        "decrypt read-only banner keeps every edit control disabled");
                    Click(window.OkButton);
                    Equal(1, errors.Count, "OK on the decrypt read-only book reports the save failure once");
                    Check(errors[0].Message.Contains(reason, StringComparison.Ordinal) &&
                          Occurrences(errors[0].Message, reason) == 1,
                        "decrypt save failure includes the stored reason exactly once");
                    Equal(oldCipher, backend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected"),
                        "failed OK keeps the original ciphertext untouched");
                    errors.Clear();
                    confirmResult = false;
                    Click(window.RebuildButton);
                    Equal(1, confirms.Count, "rebuild still asks for confirmation");
                    Equal(oldCipher, backend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected"),
                        "declined rebuild keeps the original ciphertext untouched");
                    Check(window.ReadOnlyBanner.Visibility == Visibility.Visible, "declined rebuild keeps the banner visible");
                    confirmResult = true;
                    Click(window.RebuildButton);
                    Equal(2, confirms.Count, "confirmed rebuild follows the same confirmation gate");
                    Equal(Visibility.Collapsed, window.ReadOnlyBanner.Visibility, "confirmed rebuild hides the banner");
                    Check(window.AddButton.IsEnabled && window.EditButton.IsEnabled && window.DeleteButton.IsEnabled &&
                          window.MoveUpButton.IsEnabled && window.MoveDownButton.IsEnabled,
                        "confirmed rebuild re-enables every edit control");
                }
                finally
                {
                    window.Close();
                }
            }

            // Read failure with a long backend detail: the reason is shown verbatim once, never truncated.
            var longDetail = new string('d', 240) + " permission denied tail-END";
            using (var readSession = new AppSession(new LongDetailReadFailingRegistryBackend(longDetail)))
            {
                Check(readSession.PasswordBook.ProtectedLoadFailed && readSession.PasswordBook.ProtectedReadFailed,
                    "backend read failure enters the read-only state and is flagged as a read failure");
                var reason = readSession.PasswordBook.ProtectedLoadError ?? "\0";
                Check(reason.Contains(longDetail, StringComparison.Ordinal),
                    "store reason carries the full long backend detail");
                var window = new PasswordBookWindow(null!, readSession);
                try
                {
                    var banner = window.ReadOnlyBannerText.Text;
                    var isEn = readSession.Localization.IsEnglish;
                    Equal(1, Occurrences(banner, reason), "read-failure banner shows the full stored reason exactly once");
                    Check(banner.Contains(longDetail, StringComparison.Ordinal),
                        "read-failure banner keeps the complete long detail untruncated");
                    Equal(1, Occurrences(banner, isEn ? "Could not read the password book configuration" : "无法读取密码本配置"), "read-failure banner states the read failure once");
                    Check(isEn
                            ? banner.Contains("read-only", StringComparison.OrdinalIgnoreCase) &&
                              banner.Contains("existing data will not be overwritten", StringComparison.OrdinalIgnoreCase)
                            : banner.Contains("只读模式", StringComparison.Ordinal) &&
                              banner.Contains("原有数据不会被覆盖", StringComparison.Ordinal),
                        "read-failure banner keeps the read-only and existing-data retention notice: " + banner);
                    Check(isEn
                            ? !banner.Contains("original ciphertext will not be overwritten", StringComparison.OrdinalIgnoreCase) &&
                              !banner.Contains("could not be decrypted", StringComparison.OrdinalIgnoreCase)
                            : !banner.Contains("原密文不会被覆盖", StringComparison.Ordinal) &&
                              !banner.Contains("无法解密", StringComparison.Ordinal),
                        "read-failure banner is distinguishable from the decrypt-failure wording");
                    Check(!window.AddButton.IsEnabled && !window.EditButton.IsEnabled && !window.DeleteButton.IsEnabled &&
                          !window.MoveUpButton.IsEnabled && !window.MoveDownButton.IsEnabled,
                        "read-failure banner keeps every edit control disabled");
                    confirms.Clear();
                    confirmResult = false;
                    Click(window.RebuildButton);
                    Equal(1, confirms.Count, "read-failure rebuild still asks for confirmation");
                    Check(window.ReadOnlyBanner.Visibility == Visibility.Visible && !window.AddButton.IsEnabled,
                        "declined read-failure rebuild keeps the read-only state");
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
            ResetFlowTestHooks();
        }
    }

    private static void ProgressWindowAnnouncementsD2()
    {
        EnsureWpfApplication();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var previousSink = ProgressWindow.AnnouncementSink;
        var localization = new LocalizationService();
        var resources = Application.Current!.Resources;
        var previousLocale = localization.ActiveLocale;
        var announcements = new List<string>();
        ProgressWindow.AnnouncementSink = text => announcements.Add(text);
        var window = new ProgressWindow(null, "测试", "播报", _ => Task.CompletedTask, countItems: true);
        var context = AttachProgressWindowContext(window);
        var now = new DateTime(2026, 12, 29, 13, 0, 0, DateTimeKind.Utc);
        window.AnnouncementClock = () => now;
        try
        {
            static void DrainDispatcher()
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }

            void Post(ulong completed, ulong total, string? path)
            {
                typeof(ProgressWindow).GetField("_lastUiUpdate", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .SetValue(window, DateTime.MinValue);
                window.PostProgress(completed, total, path);
                DrainDispatcher();
            }

            foreach (var locale in new[] { "zh-Hans", "en" })
            {
                localization.Apply(locale);
                localization.ApplyToResources(resources);
                Equal(LocalizationService.T("Progress.ProgressBarName", "操作进度"),
                    AutomationProperties.GetName(window.Progress), locale + " progress bar accessible name");
                Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(window.Progress),
                    locale + " progress bar polite live setting");
            }
            localization.Apply(previousLocale);
            localization.ApplyToResources(resources);

            Post(1, 0, "unknown-total.bin");
            Check(window.Progress.IsIndeterminate, "unknown total keeps the progress bar indeterminate");
            Equal(string.Empty, window.PercentText.Text, "unknown total shows no fabricated percentage");
            Equal(System.Windows.Shell.TaskbarItemProgressState.Indeterminate, window.TaskbarProgress.ProgressState,
                "unknown total shows an indeterminate taskbar state");
            Equal(0, announcements.Count, "unknown total produces no milestone announcement");

            var stage = LocalizationService.T("Cmd.PackingTar", "正在打包为 TAR…");
            window.PostStatus(stage);
            DrainDispatcher();
            Equal(1, announcements.Count, "stage change is announced once");
            Equal(stage, announcements[0], "stage announcement text");
            window.PostStatus(stage);
            DrainDispatcher();
            Equal(1, announcements.Count, "identical stage change is deduplicated");
            window.PostStatus("[1/3] report.zip");
            window.PostStatus(@"C:\Users\secret\report.zip");
            window.PostStatus("unknown-total.bin");
            window.PostStatus("bare-file.zip");
            DrainDispatcher();
            Equal(1, announcements.Count, "per-file index, paths, file names and extension-like per-file labels are not announced");

            Post(1, 4, "a.txt");
            Check(!window.Progress.IsIndeterminate, "known total switches to determinate");
            Equal("25%", window.PercentText.Text, "known total shows the true percentage");
            Equal(0.25, window.TaskbarProgress.ProgressValue, "known total shows the true taskbar fraction");
            Equal(2, announcements.Count, "the 25% milestone is announced once");
            Equal(LocalizationService.F("Progress.AnnounceMilestoneFmt", "已完成 {0}%", 25), announcements[^1],
                "25% milestone announcement text");

            now = now.AddSeconds(1);
            Post(2, 4, "b.txt");
            Equal(2, announcements.Count, "milestones inside the throttle window are suppressed");
            Equal("50%", window.PercentText.Text, "the visual percentage still shows real progress while throttled");
            now = now.AddSeconds(3);
            Post(3, 4, "c.txt");
            Equal(3, announcements.Count, "a later milestone after the throttle window is announced");
            Equal(LocalizationService.F("Progress.AnnounceMilestoneFmt", "已完成 {0}%", 75), announcements[^1],
                "the highest crossed milestone is announced once per eligible refresh");
            Post(3, 4, "c.txt");
            Equal(3, announcements.Count, "the same milestone is not repeated");
            now = now.AddSeconds(10);
            Post(4, 4, "done.txt");
            Equal(3, announcements.Count, "100% is left to the terminal announcement, not a milestone");

            ClickButton(window.CancelButton);
            Equal(4, announcements.Count, "a cancel request is announced once");
            Check(context.Control.IsCancellationRequested, "cancel request reaches the shared control");
            Equal(LocalizationService.T("Progress.Cancelling", "正在取消…"), announcements[^1], "cancel announcement text");
            window.HandleKey(System.Windows.Input.Key.Escape);
            Equal(4, announcements.Count, "a repeated cancel request is deduplicated");
            now = now.AddSeconds(10);
            Post(4, 4, "after-cancel.txt");
            window.PostStatus(LocalizationService.T("Cmd.ExtractDoneTitle", "解压完成"));
            DrainDispatcher();
            Equal(4, announcements.Count, "no progress or stage announcements after cancellation is requested");
            window.PublishTerminal(ProgressTerminalState.Cancelled);
            Equal(5, announcements.Count, "the cancelled terminal state is announced once");
            Equal(LocalizationService.T("Progress.AnnounceCancelled", "操作已取消"), announcements[^1],
                "cancelled terminal announcement text");
            window.PublishTerminal(ProgressTerminalState.Cancelled);
            window.PublishTerminal(ProgressTerminalState.Completed);
            Equal(5, announcements.Count, "terminal state is never announced twice");
            window.PostStatus(LocalizationService.T("Cmd.ExtractDoneTitle", "解压完成"));
            DrainDispatcher();
            Equal(5, announcements.Count, "no stage announcements after the terminal state");

            window.Close();
            window.PostStatus(stage);
            Post(1, 4, "after-close.txt");
            window.PublishTerminal(ProgressTerminalState.Failed);
            Equal(5, announcements.Count, "window close stops all notifications");
        }
        finally
        {
            window.Close();
            context.Control.Dispose();
            ProgressWindow.AnnouncementSink = previousSink;
            localization.Apply(previousLocale);
            localization.ApplyToResources(resources);
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        var lateAnnouncements = new List<string>();
        ProgressWindow.AnnouncementSink = text => lateAnnouncements.Add(text);
        var closingWindow = new ProgressWindow(null, "测试", "关闭停止", _ => Task.CompletedTask, countItems: true);
        var closingContext = AttachProgressWindowContext(closingWindow);
        closingWindow.AnnouncementClock = () => now;
        try
        {
            closingWindow.PostStatus(LocalizationService.T("Cmd.PackingTar", "正在打包为 TAR…"));
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Equal(1, lateAnnouncements.Count, "a fresh window announces its stage");
            // A running progress window turns Closing into a cancellation request (HZ-27). Mark the
            // work as finished first so Close actually reaches the Closed teardown path.
            typeof(ProgressWindow).GetField("_finished", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(closingWindow, true);
            closingWindow.Close();
            closingWindow.PostStatus(LocalizationService.T("Cmd.ExtractDoneTitle", "解压完成"));
            closingWindow.PostProgress(1, 4, "after-close.bin");
            frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            closingWindow.PublishTerminal(ProgressTerminalState.Completed);
            Equal(1, lateAnnouncements.Count, "a closed window raises no further notifications");
        }
        finally
        {
            closingWindow.Close();
            closingContext.Control.Dispose();
            ProgressWindow.AnnouncementSink = previousSink;
        }
    }

    private static void EnsureWpfApplication()
    {
        if (Application.Current is not null)
            return;
        // Never instantiate HelloZip.Program here: Application's constructor queues DoStartup()
        // on the dispatcher, so the first Dispatcher.PushFrame (R9-D1) executed real OnStartup(),
        // grabbed SingleInstance, read the real registry profile and popped a live center-screen
        // MainWindow onto the desktop. Load App.xaml's exact resource dictionaries onto a plain
        // Application instead so OnStartup/OnExit can never run in tests.
        var app = new Application
        {
            // Keep the test application alive when individual windows close; otherwise WPF's
            // default OnLastWindowClose shutdown clears Application.Current and a later test
            // cannot create another Application in the same AppDomain.
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/HelloZip;component/Themes/Palette.Light.xaml", UriKind.Relative),
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/HelloZip;component/Themes/Theme.xaml", UriKind.Relative),
        });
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

    private static void FileAssociationCatalogAndRegistryContract()
    {
        // Exact 1:1 count and extension match against ArchiveTypes.
        Equal(ArchiveTypes.ExtensionCount, FileAssociationCatalog.Entries.Count,
            "FileAssociationCatalog entry count must match ArchiveTypes.ExtensionCount");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in FileAssociationCatalog.Entries)
        {
            Check(seen.Add(entry.Extension), "duplicate extension in catalog: " + entry.Extension);
            Check(ArchiveTypes.IsArchiveExtension(entry.Extension),
                "catalog extension must exist in ArchiveTypes: " + entry.Extension);
            Check(FileAssociationCatalog.IsHelloZipProgId(entry.ProgId),
                "catalog ProgID must use HelloZip.Archive namespace: " + entry.ProgId);
        }

        // Exact 1:1 extension -> ProgID match against installer/Registry.wxi.
        var wxi = Read("installer", "Registry.wxi");
        var wxiMatches = System.Text.RegularExpressions.Regex.Matches(
            wxi,
            @"Capabilities\\FileAssociations""\s+Name=""\.([^""]+)""\s+Value=""([^""]+)""");
        Equal(FileAssociationCatalog.Entries.Count, wxiMatches.Count,
            "installer/Registry.wxi FileAssociations count must match FileAssociationCatalog");
        foreach (System.Text.RegularExpressions.Match m in wxiMatches)
        {
            var ext = m.Groups[1].Value;
            var progId = m.Groups[2].Value;
            var entry = FileAssociationCatalog.FindByExtension(ext);
            Check(entry is not null, "Registry.wxi extension missing from catalog: ." + ext);
            Equal(progId, entry!.ProgId, "ProgID mismatch for ." + ext);
        }

        // Normalization & ProgID guard helpers.
        var normalized = FileAssociationCatalog.NormalizeExtensions([".7Z", "7z", "ZIP", "exe", "../evil", "", "  .Tar "]);
        Equal(3, normalized.Count, "NormalizeExtensions deduplicates and filters unknown extensions");
        Equal("7z", normalized[0], "normalized lowercase without dot");
        Equal("zip", normalized[1], "normalized zip");
        Equal("tar", normalized[2], "normalized trimmed tar");
        Check(FileAssociationCatalog.IsHelloZipProgId("HelloZip.Archive"), "base ProgID recognized");
        Check(FileAssociationCatalog.IsHelloZipProgId("HelloZip.Archive.zip"), "typed ProgID recognized");
        Check(!FileAssociationCatalog.IsHelloZipProgId("HelloZip.ArchiveEvil"), "prefix lookalike rejected");
        Check(!FileAssociationCatalog.IsHelloZipProgId("CompressedFolder"), "foreign ProgID rejected");
        Check(!FileAssociationCatalog.IsHelloZipProgId(null), "null ProgID rejected");

        // Pure status evaluation rules (read-only UserChoice precedence).
        var ucOurs = FileAssociationCatalog.EvaluateStatus("HelloZip.Archive.7z", "CompressedFolder", "CompressedFolder");
        Check(ucOurs.IsAssociated && !ucOurs.IsOverriddenByUserChoice, "our UserChoice counts as associated");
        var ucOther = FileAssociationCatalog.EvaluateStatus("CompressedFolder", "HelloZip.Archive.zip", "HelloZip.Archive.zip");
        Check(!ucOther.IsAssociated && ucOther.IsOverriddenByUserChoice, "foreign UserChoice overrides HKCU and reports protected");
        var hkcuOurs = FileAssociationCatalog.EvaluateStatus(null, "HelloZip.Archive.rar", "WinRAR");
        Check(hkcuOurs.IsAssociated && !hkcuOurs.IsOverriddenByUserChoice, "HKCU default counts when no UserChoice exists");
        var hkcuOther = FileAssociationCatalog.EvaluateStatus(null, "WinRAR", "HelloZip.Archive.rar");
        Check(!hkcuOther.IsAssociated && !hkcuOther.IsOverriddenByUserChoice, "HKCU foreign default overrides HKCR");
        var hkcrOurs = FileAssociationCatalog.EvaluateStatus(null, null, "HelloZip.Archive.tar");
        Check(hkcrOurs.IsAssociated && !hkcrOurs.IsOverriddenByUserChoice, "HKCR fallback counts when HKCU/UserChoice absent");
        var empty = FileAssociationCatalog.EvaluateStatus(null, null, null);
        Check(!empty.IsAssociated && !empty.IsOverriddenByUserChoice, "empty state is unassociated");

        // SettingsWindow UI wiring contract (direct HKCU toggle, no extra confirm button, never writes real registry in portable/test mode).
        var settingsXaml = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml");
        Check(settingsXaml.Contains("x:Name=\"AssociateAllButton\"", StringComparison.Ordinal) &&
              settingsXaml.Contains("x:Name=\"ClearAssociationsButton\"", StringComparison.Ordinal) &&
              settingsXaml.Contains("x:Name=\"FileAssociationGrid\"", StringComparison.Ordinal) &&
              settingsXaml.Contains("x:Name=\"OpenDefaultAppsButton\"", StringComparison.Ordinal),
            "SettingsWindow DefaultAssociationCard must expose one-click associate, clear-all, checkbox grid and Open Settings");
        var settingsCode = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml.cs");
        Check(settingsCode.Contains("FileAssociationService.RegisterAll()", StringComparison.Ordinal) &&
              settingsCode.Contains("FileAssociationService.UnregisterAll()", StringComparison.Ordinal) &&
              settingsCode.Contains("FileAssociationService.SetAssociated(", StringComparison.Ordinal),
            "SettingsWindow wires one-click, clear-all and immediate per-checkbox association calls");
        // Verify portable/in-memory SettingsWindow keeps DefaultAssociationCard collapsed and never populates checkboxes.
        EnsureWpfApplication();
        using var testSession = new AppSession(new InMemoryRegistryBackend());
        var settings = new SettingsWindow(null, testSession);
        try
        {
            Equal(Visibility.Collapsed, settings.DefaultAssociationCard.Visibility,
                "portable/test SettingsWindow hides DefaultAssociationCard and never touches the real registry");
            Equal(0, settings.FileAssociationGrid.Children.Count,
                "portable/test SettingsWindow does not query or populate registry checkboxes");
        }
        finally
        {
            settings.Close();
        }
    }

    private static void Phase1Batch1SettingsAndHelpersContract()
    {
        // 1. Essential-only file association preset matches IsCommon entries.
        var common = FileAssociationCatalog.CommonExtensions;
        var expectedCommon = FileAssociationCatalog.Entries.Where(e => e.IsCommon).Select(e => e.Extension).ToArray();
        Check(common.Count > 0 && common.Count < FileAssociationCatalog.Entries.Count,
            "CommonExtensions is a non-empty strict subset of all supported extensions");
        Check(common.SequenceEqual(expectedCommon, StringComparer.OrdinalIgnoreCase),
            "CommonExtensions matches FileAssociationCatalog.Entries marked IsCommon");
        Check(common.Contains("7z", StringComparer.OrdinalIgnoreCase) &&
              common.Contains("zip", StringComparer.OrdinalIgnoreCase) &&
              common.Contains("rar", StringComparer.OrdinalIgnoreCase) &&
              common.Contains("tar", StringComparer.OrdinalIgnoreCase) &&
              !common.Contains("cb7", StringComparer.OrdinalIgnoreCase) &&
              !common.Contains("vmdk", StringComparer.OrdinalIgnoreCase),
            "CommonExtensions includes core archive formats and excludes niche image/comic formats");

        // 2. SettingsStore defaults and round-trip persistence for all 5 new flags.
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var initial = store.Load();
        Check(!initial.ExitOnEsc && !initial.ShowFullPathInTitle && !initial.AutoEnterSingleRootFolder &&
              !initial.OpenFolderAfterExtract && !initial.TestArchiveAfterCompress,
            "All five new Phase 1 Batch 1 flags default to false to preserve existing v0.2.2 behavior");

        var updated = initial.Clone();
        updated.ExitOnEsc = true;
        updated.ShowFullPathInTitle = true;
        updated.AutoEnterSingleRootFolder = true;
        updated.OpenFolderAfterExtract = true;
        updated.TestArchiveAfterCompress = true;
        Check(store.Save(updated), "SettingsStore saves all five new flags");

        var reloaded = new SettingsStore(backend).Load();
        Check(reloaded.ExitOnEsc && reloaded.ShowFullPathInTitle && reloaded.AutoEnterSingleRootFolder &&
              reloaded.OpenFolderAfterExtract && reloaded.TestArchiveAfterCompress,
            "All five new flags survive reload from a fresh SettingsStore");

        // 3. Window title formatter respects ShowFullPathInTitle.
        var archivePath = @"C:\Users\Demo\Downloads\release.zip";
        Equal("release.zip - HelloZip",
            MainWindow.FormatWindowTitle(false, true, archivePath, string.Empty, string.Empty),
            "Short archive title uses filename");
        Equal("release.zip/sub - HelloZip",
            MainWindow.FormatWindowTitle(false, true, archivePath, "sub/", string.Empty),
            "Short archive title preserves inner prefix without trailing slash");
        Equal(archivePath + " - HelloZip",
            MainWindow.FormatWindowTitle(true, true, archivePath, string.Empty, string.Empty),
            "Full-path archive title displays the complete archive path");
        Equal(archivePath + "/sub - HelloZip",
            MainWindow.FormatWindowTitle(true, true, archivePath, "sub/", string.Empty),
            "Full-path archive title appends inner prefix cleanly");
        Equal("Temp",
            MainWindow.FormatWindowTitle(false, false, string.Empty, string.Empty, @"C:\Temp"),
            "Short file-system title shows current folder name only");
        Equal("Temp",
            MainWindow.FormatWindowTitle(false, false, string.Empty, string.Empty, @"C:\Temp\"),
            "Short file-system title trims trailing separator");
        Equal(@"C:\Temp",
            MainWindow.FormatWindowTitle(true, false, string.Empty, string.Empty, @"C:\Temp"),
            "Full-path file-system title shows full directory path");
        Equal(@"C:\",
            MainWindow.FormatWindowTitle(false, false, string.Empty, string.Empty, @"C:\"),
            "Short file-system title keeps drive root intact");
        Equal("dir",
            MainWindow.FormatWindowTitle(false, false, string.Empty, string.Empty, @"\\server\share\dir"),
            "Short file-system title extracts UNC subfolder name");
        Equal(@"\\server\share",
            MainWindow.FormatWindowTitle(false, false, string.Empty, string.Empty, @"\\server\share"),
            "Short file-system title keeps UNC share root intact");
        Equal("HelloZip",
            MainWindow.FormatWindowTitle(true, false, string.Empty, string.Empty, string.Empty),
            "Empty file-system title falls back to HelloZip");

        // 4. Single-root-folder detection pure helper.
        static EntryInfo MakeEntry(uint index, string path, bool isDir)
            => new(index, path, isDir, false, 0, 0, false, 0, 0, 0);

        Equal(string.Empty, ArchiveSessionController.DetectSingleRootFolderPrefix([]),
            "Empty archive has no single root folder");
        Equal("pkg/", ArchiveSessionController.DetectSingleRootFolderPrefix([
            MakeEntry(0, "pkg/bin/app.exe", false),
            MakeEntry(1, "pkg/readme.txt", false),
        ]), "Single implicit root folder is detected");
        Equal("pkg/", ArchiveSessionController.DetectSingleRootFolderPrefix([
            MakeEntry(0, "pkg", true),
        ]), "Single explicit empty root folder is detected");
        Equal(string.Empty, ArchiveSessionController.DetectSingleRootFolderPrefix([
            MakeEntry(0, "readme.txt", false),
        ]), "Single root file is not treated as a root folder");
        Equal(string.Empty, ArchiveSessionController.DetectSingleRootFolderPrefix([
            MakeEntry(0, "pkg/a.txt", false),
            MakeEntry(1, "other.txt", false),
        ]), "Root folder plus root file does not auto-enter");
        Equal(string.Empty, ArchiveSessionController.DetectSingleRootFolderPrefix([
            MakeEntry(0, "a/1.txt", false),
            MakeEntry(1, "b/2.txt", false),
        ]), "Multiple root folders do not auto-enter");

        // 5. SettingsWindow wiring and ExtractWindow initial OpenAfterCheck state.
        var settingsXaml = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml");
        var settingsCode = Read("src", "HelloZip", "Windows", "SettingsWindow.xaml.cs");
        Check(settingsXaml.Contains("x:Name=\"AssociateCommonButton\"", StringComparison.Ordinal) &&
              settingsCode.Contains("FileAssociationService.RegisterCommon()", StringComparison.Ordinal),
            "SettingsWindow wires the essential-only association preset button");

        EnsureWpfApplication();
        var prevCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        SettingsWindow? sw = null;
        ExtractWindow? ew = null;
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            session.Settings.OpenFolderAfterExtract = true;
            session.Settings.TestArchiveAfterCompress = true;
            session.Settings.AutoEnterSingleRootFolder = true;
            session.Settings.ExitOnEsc = true;
            session.Settings.ShowFullPathInTitle = true;

            sw = new SettingsWindow(null, session);
            Check(sw.ExitOnEscCheck.IsChecked == true &&
                  sw.ShowFullPathInTitleCheck.IsChecked == true &&
                  sw.AutoEnterSingleRootCheck.IsChecked == true &&
                  sw.OpenFolderAfterExtractCheck.IsChecked == true &&
                  sw.TestAfterCompressCheck.IsChecked == true,
                "SettingsWindow loads all five new checkboxes from session settings");

            sw.ExitOnEscCheck.IsChecked = false;
            Check(!session.Settings.ExitOnEsc, "Unchecking ExitOnEscCheck persists immediately");

            ew = new ExtractWindow(null, session, @"C:\Temp\sample.zip", null, singleTopFolder: false);
            Check(ew.OpenAfterCheck.IsChecked == true,
                "ExtractWindow initializes OpenAfterCheck from OpenFolderAfterExtract setting");
        }
        finally
        {
            try { ew?.Close(); } catch { }
            try { sw?.Close(); } catch { }
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }
    }

    private static void Phase1Batch2ColumnsExclusionsAndOneStepTarContract()
    {
        // 1. ArchiveEntryFormatter pure helpers.
        Equal("50.0%", ArchiveEntryFormatter.FormatRatio(200, 100, isDirectory: false), "50% compression ratio");
        Equal(string.Empty, ArchiveEntryFormatter.FormatRatio(200, 0, isDirectory: false), "solid entry with 0 packed size hides ratio");
        Equal(string.Empty, ArchiveEntryFormatter.FormatRatio(0, 0, isDirectory: false), "zero-byte file hides ratio");
        Equal(string.Empty, ArchiveEntryFormatter.FormatRatio(200, 100, isDirectory: true), "directory hides ratio");
        Equal("999.9%", ArchiveEntryFormatter.FormatRatio(10, 5000, isDirectory: false), "ratio clamps upper bound");
        Equal("0A1B2C3D", ArchiveEntryFormatter.FormatCrc32(0x0A1B2C3D, true), "CRC32 formats uppercase hex");
        Equal(string.Empty, ArchiveEntryFormatter.FormatCrc32(0x0A1B2C3D, false), "undefined CRC32 formats empty");
        Equal("DRHSA", ArchiveEntryFormatter.FormatAttributes(0x01 | 0x02 | 0x04 | 0x10 | 0x20, true), "all DOS flags format cleanly");
        Equal("D", ArchiveEntryFormatter.FormatAttributes(0, true), "directory sets D flag");
        Equal(string.Empty, ArchiveEntryFormatter.FormatAttributes(0, false), "zero file attributes format empty");

        // 2. CompressionExclusionRules parsing, matching and real temp-dir staging.
        var patterns = CompressionExclusionRules.ParsePatterns("*.bak; *.tmp\r\n..\\evil; a/b; ; *.bak");
        Equal(2, patterns.Count, "ParsePatterns deduplicates and rejects traversal/separators");
        Check(CompressionExclusionRules.ShouldExclude("thumbs.db", true, []), "Thumbs.db matches case-insensitively");
        Check(!CompressionExclusionRules.ShouldExclude("thumbs.db", false, []), "Thumbs.db ignored when disabled");
        Check(CompressionExclusionRules.ShouldExclude("note.TMP", false, patterns), "wildcard matches case-insensitively");
        Check(!CompressionExclusionRules.ShouldExclude("keep.txt", true, patterns), "non-matching file kept");

        var tempRoot = Path.Combine(Path.GetTempPath(), "HelloZip.Tests.Excl." + Guid.NewGuid().ToString("N"));
        try
        {
            var srcDir = Path.Combine(tempRoot, "src");
            var subDir = Path.Combine(srcDir, "sub");
            Directory.CreateDirectory(subDir);
            File.WriteAllText(Path.Combine(srcDir, "keep.txt"), "hello");
            File.WriteAllText(Path.Combine(srcDir, "Thumbs.db"), "thumb");
            File.WriteAllText(Path.Combine(subDir, "cache.tmp"), "tmp");
            File.WriteAllText(Path.Combine(subDir, "doc.md"), "doc");

            using (var noMatch = CompressionExclusionRules.Prepare([srcDir], false, "*.xyz", tempRoot))
            {
                Check(!noMatch.UsedStaging && noMatch.ExcludedFileCount == 0, "no matches skips staging completely");
                Equal(srcDir, noMatch.EffectiveInputs[0], "original input path preserved when nothing excluded");
            }

            string? stagedDir;
            using (var plan = CompressionExclusionRules.Prepare([srcDir], true, "*.tmp", tempRoot))
            {
                stagedDir = plan.StagingDirectory;
                Check(plan.UsedStaging, "matching exclusions trigger private staging");
                Equal(2, plan.ExcludedFileCount, "Thumbs.db and cache.tmp excluded");
                Equal(2, plan.IncludedFileCount, "keep.txt and doc.md kept");
                var stagedFiles = Directory.GetFiles(plan.EffectiveInputs[0], "*", SearchOption.AllDirectories)
                    .Select(Path.GetFileName)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                Check(stagedFiles.SequenceEqual(["doc.md", "keep.txt"], StringComparer.OrdinalIgnoreCase),
                    "staged tree contains only non-excluded files");
            }
            Check(stagedDir is not null && !Directory.Exists(stagedDir), "disposing plan deletes staging directory");
            Check(File.Exists(Path.Combine(srcDir, "Thumbs.db")) && File.Exists(Path.Combine(subDir, "cache.tmp")),
                "source directory remains untouched");

            using (var allExcluded = CompressionExclusionRules.Prepare([Path.Combine(srcDir, "Thumbs.db")], true, "", tempRoot))
            {
                Equal(0, allExcluded.EffectiveInputs.Count, "all-excluded input yields empty effective list");
                Equal(1, allExcluded.ExcludedFileCount, "excluded count reported");
                Equal(0, allExcluded.IncludedFileCount, "included count zero");
            }
        }
        finally
        {
            try
            {
                var ro = Path.Combine(tempRoot, "project", "readonly.txt");
                if (File.Exists(ro))
                    File.SetAttributes(ro, FileAttributes.Normal);
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch { }
        }

        // 3. ArchivePathSplitter.TryGetSingleInnerTarEntry guard rules.
        static EntryInfo MakeTarEntry(uint index, string path, bool isDir, ulong size)
            => new(index, path, isDir, false, 0, 0, false, size, 0, 0);

        Check(ArchivePathSplitter.TryGetSingleInnerTarEntry("a.tgz", [MakeTarEntry(0, "a.tar", false, 1024)], 1024 * 1024, out var inner) && inner is not null,
            ".tgz with single .tar within limit is eligible");
        Check(ArchivePathSplitter.TryGetSingleInnerTarEntry("a.tar.zst", [MakeTarEntry(0, "payload.tar", false, 4096)], 0, out _),
            ".tar.zst with maxBytes=0 disables extra cap");
        Check(!ArchivePathSplitter.TryGetSingleInnerTarEntry("a.tbz2", [MakeTarEntry(0, "a.tar", false, 2048)], 1024, out _),
            "inner .tar exceeding maxBytes is rejected");
        Check(!ArchivePathSplitter.TryGetSingleInnerTarEntry("a.zip", [MakeTarEntry(0, "a.tar", false, 100)], 0, out _),
            "non-compound .zip is rejected");
        Check(!ArchivePathSplitter.TryGetSingleInnerTarEntry("a.tgz", [MakeTarEntry(0, "a.tar", false, 100), MakeTarEntry(1, "b.txt", false, 10)], 0, out _),
            "multi-entry outer archive is rejected");
        Check(!ArchivePathSplitter.TryGetSingleInnerTarEntry("a.txz", [MakeTarEntry(0, "readme.txt", false, 100)], 0, out _),
            "non-.tar inner entry is rejected");

        // 4. SettingsStore defaults, round-trip and clamping for all 9 Batch 2 settings.
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var s0 = store.Load();
        Check(!s0.ShowPackedSizeColumn && !s0.ShowRatioColumn && !s0.ShowCrcColumn &&
              !s0.ShowEncryptedColumn && !s0.ShowAttributesColumn &&
              !s0.ExcludeThumbsDbOnCompress && s0.CompressExcludePatterns.Length == 0 &&
              !s0.OneStepExtractCompoundTar && s0.OneStepExtractMaxSizeMb == 512,
            "Batch 2 settings default safely to preserve v0.2.2 behavior");

        var s1 = s0.Clone();
        s1.ShowPackedSizeColumn = true;
        s1.ShowRatioColumn = true;
        s1.ShowCrcColumn = true;
        s1.ShowEncryptedColumn = true;
        s1.ShowAttributesColumn = true;
        s1.ExcludeThumbsDbOnCompress = true;
        s1.CompressExcludePatterns = "*.bak; *.tmp;";
        s1.OneStepExtractCompoundTar = true;
        s1.OneStepExtractMaxSizeMb = 1024;
        Check(store.Save(s1), "SettingsStore saves Batch 2 settings");

        var reloaded = new SettingsStore(backend).Load();
        Check(reloaded.ShowPackedSizeColumn && reloaded.ShowRatioColumn && reloaded.ShowCrcColumn &&
              reloaded.ShowEncryptedColumn && reloaded.ShowAttributesColumn &&
              reloaded.ExcludeThumbsDbOnCompress && reloaded.CompressExcludePatterns == "*.bak; *.tmp;" &&
              reloaded.OneStepExtractCompoundTar && reloaded.OneStepExtractMaxSizeMb == 1024,
            "Batch 2 settings round-trip cleanly");

        backend.SetDWord(HelloZipDefaults.RegistryRoot + "\\Options", "OneStepExtractMaxSizeMb", 999999u);
        Equal(512u, new SettingsStore(backend).Load().OneStepExtractMaxSizeMb,
            "out-of-range OneStepExtractMaxSizeMb normalizes to safe default 512 MB");

        // 5. SettingsWindow binds the new Batch 2 controls properly.
        EnsureWpfApplication();
        var prevCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        SettingsWindow? sw = null;
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            sw = new SettingsWindow(null, session);
            Check(!sw.OneStepMaxSizeBox.IsEnabled, "OneStepMaxSizeBox disabled when OneStepExtractCheck is unchecked");
            sw.OneStepExtractCheck.IsChecked = true;
            Check(sw.OneStepMaxSizeBox.IsEnabled && session.Settings.OneStepExtractCompoundTar,
                "checking OneStepExtractCheck enables limit box and persists immediately");
            sw.ExcludeThumbsDbCheck.IsChecked = true;
            Check(session.Settings.ExcludeThumbsDbOnCompress, "checking ExcludeThumbsDbCheck persists immediately");
        }
        finally
        {
            try { sw?.Close(); } catch { }
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }
    }

    private static void Phase1Batch3HistoryExchangeAndCompressDefaultsContract()
    {
        // 1. Recent-file parsing, deduplication, ordering and 20-entry cap.
        var rec = string.Empty;
        rec = SettingsStore.RecordRecentFile(rec, @"C:\A\one.zip");
        rec = SettingsStore.RecordRecentFile(rec, @"C:\A\two.7z");
        rec = SettingsStore.RecordRecentFile(rec, @"c:\a\ONE.ZIP");
        rec = SettingsStore.RecordRecentFile(rec, "bad\npath.zip");
        var parsed = SettingsStore.ParseRecentFiles(rec);
        Equal(2, parsed.Count, "RecordRecentFile deduplicates case-insensitively and rejects control chars");
        Equal(@"c:\a\ONE.ZIP", parsed[0], "Re-opened archive moves to front");
        Equal(@"C:\A\two.7z", parsed[1], "Previous archive stays second");
        for (var i = 0; i < 30; i++)
            rec = SettingsStore.RecordRecentFile(rec, $@"C:\Bulk\item_{i}.zip");
        Equal(20, SettingsStore.ParseRecentFiles(rec).Count, "Recent files list caps at 20 entries");

        // 2. SettingsExchange export/import safety and fail-closed validation.
        var baseline = new HelloZipSettings
        {
            Language = "en",
            ExitOnEsc = true,
            ShowFullPathInTitle = true,
            AutoEnterSingleRootFolder = true,
            OpenFolderAfterExtract = true,
            TestArchiveAfterCompress = true,
            ExcludeThumbsDbOnCompress = true,
            CompressExcludePatterns = "*.bak; *.tmp;",
            OneStepExtractCompoundTar = true,
            OneStepExtractMaxSizeMb = 256,
            RememberRecentFiles = true,
            RecentFiles = @"C:\Secret\private.7z",
            DefaultCompressFolderMode = 2,
            DefaultCompressFolderPath = @"C:\Out",
            DefaultCompressLevel = 5,
            ViewerPath = @"C:\Tools\viewer.exe",
            EditorPath = @"C:\Tools\editor.exe",
            DiffPath = @"C:\Tools\diff.exe",
            MainWindowLeft = 100,
            MainWindowWidth = 900,
            MainWindowHeight = 600,
        };
        var json = SettingsExchange.ExportToJson(baseline);
        Check(!json.Contains("\"viewerPath\"", StringComparison.OrdinalIgnoreCase) &&
              !json.Contains("\"editorPath\"", StringComparison.OrdinalIgnoreCase) &&
              !json.Contains("\"diffPath\"", StringComparison.OrdinalIgnoreCase) &&
              !json.Contains("\"recentFiles\"", StringComparison.OrdinalIgnoreCase) &&
              !json.Contains("private.7z", StringComparison.OrdinalIgnoreCase) &&
              !json.Contains("\"mainWindowLeft\"", StringComparison.OrdinalIgnoreCase) &&
              !json.Contains("\"password", StringComparison.OrdinalIgnoreCase),
            "Exported JSON must exclude external tools, recent history, window placement and passwords");

        var target = new HelloZipSettings
        {
            ViewerPath = @"C:\Keep\v.exe",
            EditorPath = @"C:\Keep\e.exe",
            DiffPath = @"C:\Keep\d.exe",
            RecentFiles = @"C:\Keep\r.zip",
            MainWindowLeft = 42,
            MainWindowWidth = 800,
            MainWindowHeight = 600,
        };
        var okImport = SettingsExchange.ImportFromJson(json, target);
        Check(okImport.Succeeded && okImport.Settings is not null, "Valid exported JSON imports cleanly");
        var imp = okImport.Settings!;
        Equal("en", imp.Language, "Language round-trips");
        Check(imp.ExitOnEsc && imp.ShowFullPathInTitle && imp.AutoEnterSingleRootFolder &&
              imp.OpenFolderAfterExtract && imp.TestArchiveAfterCompress &&
              imp.ExcludeThumbsDbOnCompress && imp.OneStepExtractCompoundTar &&
              imp.RememberRecentFiles && imp.DefaultCompressFolderMode == 2 &&
              imp.DefaultCompressLevel == 5,
            "All exported preferences round-trip cleanly");
        Equal(@"C:\Keep\v.exe", imp.ViewerPath, "Import never overwrites ViewerPath");
        Equal(@"C:\Keep\e.exe", imp.EditorPath, "Import never overwrites EditorPath");
        Equal(@"C:\Keep\d.exe", imp.DiffPath, "Import never overwrites DiffPath");
        Equal(@"C:\Keep\r.zip", imp.RecentFiles, "Import never overwrites RecentFiles");
        Equal(42.0, imp.MainWindowLeft, "Import never overwrites MainWindowLeft");

        Check(!SettingsExchange.ImportFromJson("", target).Succeeded, "Empty JSON rejected");
        Check(!SettingsExchange.ImportFromJson("[]", target).Succeeded, "Non-object JSON rejected");
        Check(!SettingsExchange.ImportFromJson("{\"schemaVersion\":99}", target).Succeeded, "Unknown schemaVersion rejected");
        Check(!SettingsExchange.ImportFromJson("{broken", target).Succeeded, "Malformed JSON rejected");
        Check(!SettingsExchange.ImportFromJson(new string('a', (int)SettingsExchange.MaxImportBytes + 1), target).Succeeded, "Oversized JSON rejected");

        // 3. Default compress folder & level helpers.
        var tempDir = Path.Combine(Path.GetTempPath(), "HelloZip.Tests.CmpDef." + Guid.NewGuid().ToString("N"));
        try
        {
            var srcDir = Path.Combine(tempDir, "src");
            var lastDir = Path.Combine(tempDir, "last");
            var customDir = Path.Combine(tempDir, "custom");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(lastDir);
            Directory.CreateDirectory(customDir);
            var srcFile = Path.Combine(srcDir, "a.txt");
            File.WriteAllText(srcFile, "hi");

            Equal(srcDir, CreateArchiveWindow.ResolveInitialOutputFolder([srcFile], new HelloZipSettings { DefaultCompressFolderMode = 0 }),
                "Mode 0 uses source file directory");
            Equal(lastDir, CreateArchiveWindow.ResolveInitialOutputFolder([srcFile], new HelloZipSettings { DefaultCompressFolderMode = 1, LastCompressFolder = lastDir }),
                "Mode 1 uses existing LastCompressFolder");
            Equal(srcDir, CreateArchiveWindow.ResolveInitialOutputFolder([srcFile], new HelloZipSettings { DefaultCompressFolderMode = 1, LastCompressFolder = Path.Combine(tempDir, "missing") }),
                "Mode 1 falls back to source folder when LastCompressFolder is missing");
            Equal(customDir, CreateArchiveWindow.ResolveInitialOutputFolder([srcFile], new HelloZipSettings { DefaultCompressFolderMode = 2, DefaultCompressFolderPath = customDir }),
                "Mode 2 uses existing DefaultCompressFolderPath");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }

        Equal("9", CreateArchiveWindow.ResolvePreferredLevel("7z", "LZMA2", 6), "7z Max maps to level 9");
        Equal("0", CreateArchiveWindow.ResolvePreferredLevel("7z", "LZMA2", 1), "7z Store maps to level 0");
        Equal("19", CreateArchiveWindow.ResolvePreferredLevel("zstd", "ZSTD", 6), "zstd Max maps to level 19");
        Equal("1", CreateArchiveWindow.ResolvePreferredLevel("zstd", "ZSTD", 2), "zstd missing UltraFast falls back to nearest Fast level 1");
        Equal("1", CreateArchiveWindow.ResolvePreferredLevel("zstd", "ZSTD", 1), "zstd missing Store falls back to nearest Fast level 1");
        Equal("1", CreateArchiveWindow.ResolvePreferredLevel("7z", "LZMA2", 2), "7z missing UltraFast falls back to nearest Fast level 1");
        Equal("0", CreateArchiveWindow.ResolvePreferredLevel("brotli", "BROTLI", 1), "brotli missing Store falls back to nearest UltraFast level 0");
        Equal("0", CreateArchiveWindow.ResolvePreferredLevel("xz", "LZMA2", 1), "xz missing Store falls back to nearest UltraFast level 0");
        Equal("0", CreateArchiveWindow.ResolvePreferredLevel("brotli", "BROTLI", 2), "brotli UltraFast maps directly to level 0");
        Equal("0", CreateArchiveWindow.ResolvePreferredLevel("tar", "pax", 2), "tar without compression levels falls back to format default 0");
        Equal(ArchiveOptionBuilder.GetDefaultLevel("7z", "LZMA2"),
            CreateArchiveWindow.ResolvePreferredLevel("7z", "LZMA2", 0),
            "Tier 0 uses format default");

        // 4. SettingsStore defaults & round-trip.
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var s0 = store.Load();
        Check(!s0.RememberRecentFiles && s0.RecentFiles.Length == 0 &&
              s0.DefaultCompressFolderMode == 0 && s0.DefaultCompressLevel == 0,
            "Batch 3 settings default conservatively");

        var s1 = s0.Clone();
        s1.RememberRecentFiles = true;
        s1.RecentFiles = @"C:\Demo\a.zip";
        s1.DefaultCompressFolderMode = 2;
        s1.DefaultCompressFolderPath = @"C:\Out";
        s1.LastCompressFolder = @"C:\Last";
        s1.DefaultCompressLevel = 4;
        Check(store.Save(s1), "SettingsStore saves Batch 3 settings");

        var reloaded = new SettingsStore(backend).Load();
        Check(reloaded.RememberRecentFiles && reloaded.RecentFiles == @"C:\Demo\a.zip" &&
              reloaded.DefaultCompressFolderMode == 2 && reloaded.DefaultCompressFolderPath == @"C:\Out" &&
              reloaded.LastCompressFolder == @"C:\Last" && reloaded.DefaultCompressLevel == 4,
            "Batch 3 settings round-trip cleanly");

        // 5. SettingsWindow control wiring.
        EnsureWpfApplication();
        var prevCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        SettingsWindow? sw = null;
        try
        {
            using var session = new AppSession(new InMemoryRegistryBackend());
            sw = new SettingsWindow(null, session);
            Check(!sw.DefaultCompressFolderBox.IsEnabled, "DefaultCompressFolderBox disabled unless custom mode is selected");
            sw.CompressFolderCustomRadio.IsChecked = true;
            Check(sw.DefaultCompressFolderBox.IsEnabled && session.Settings.DefaultCompressFolderMode == 2,
                "Selecting custom compress folder enables textbox and persists mode");
            sw.RememberRecentFilesCheck.IsChecked = true;
            Check(session.Settings.RememberRecentFiles, "Checking RememberRecentFilesCheck persists immediately");
        }
        finally
        {
            try { sw?.Close(); } catch { }
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }
    }

    private static void Phase1Batches1To3RealEndToEndStress()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "HelloZip.Tests.P1E2E." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. Real engine round-trip with CompressionExclusionRules + ReadOnly source safety.
            var srcDir = Path.Combine(tempRoot, "project");
            var subDir = Path.Combine(srcDir, "sub");
            Directory.CreateDirectory(subDir);
            var keepPath = Path.Combine(srcDir, "keep.txt");
            var roPath = Path.Combine(srcDir, "readonly.txt");
            var docPath = Path.Combine(subDir, "doc.md");
            File.WriteAllText(keepPath, "hello world from keep");
            File.WriteAllText(roPath, "immutable readonly content");
            File.SetAttributes(roPath, File.GetAttributes(roPath) | FileAttributes.ReadOnly);
            File.WriteAllText(docPath, "nested markdown content");
            File.WriteAllText(Path.Combine(srcDir, "Thumbs.db"), "junk thumb");
            File.WriteAllText(Path.Combine(srcDir, "temp.bak"), "junk bak");
            File.WriteAllText(Path.Combine(subDir, "cache.tmp"), "junk tmp");

            using var engine = ArchiveEngineFactory.CreateDefault();
            string? stagingPath;
            var out7z = Path.Combine(tempRoot, "filtered.7z");
            var outZip = Path.Combine(tempRoot, "filtered.zip");
            using (var plan = CompressionExclusionRules.Prepare([srcDir], true, "*.bak; *.tmp;", tempRoot))
            {
                stagingPath = plan.StagingDirectory;
                Check(plan.UsedStaging, "exclusion plan staged filtered tree");
                Equal(3, plan.ExcludedFileCount, "Thumbs.db, temp.bak and cache.tmp excluded");
                Equal(3, plan.IncludedFileCount, "keep.txt, readonly.txt and doc.md included");
                engine.CreateArchive(plan.EffectiveInputs, out7z, "7z", new CreateArchiveOptions { Options = "x=5" });
                engine.CreateArchive(plan.EffectiveInputs, outZip, "zip", new CreateArchiveOptions { Options = "x=5" });
            }
            Check(stagingPath is not null && !Directory.Exists(stagingPath),
                "exclusion staging directory cleaned up cleanly even with a ReadOnly file");
            Check((File.GetAttributes(roPath) & FileAttributes.ReadOnly) != 0,
                "original ReadOnly source file keeps its ReadOnly attribute");

            foreach (var archivePath in new[] { out7z, outZip })
            {
                using var session = engine.OpenArchive(archivePath);
                var entries = session.GetEntries();
                var leafNames = entries.Where(e => !e.IsDirectory)
                    .Select(e => Path.GetFileName(e.RelativePath))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                Check(leafNames.SequenceEqual(["doc.md", "keep.txt", "readonly.txt"], StringComparer.OrdinalIgnoreCase),
                    $"{Path.GetFileName(archivePath)} contains only non-excluded files");

                // Real EntryInfo metadata feeds ArchiveEntryFormatter cleanly.
                var keepEntry = entries.First(e => Path.GetFileName(e.RelativePath).Equals("keep.txt", StringComparison.OrdinalIgnoreCase));
                Check(keepEntry.Size > 0, "real archive entry has positive uncompressed size");
                _ = ArchiveEntryFormatter.FormatRatio(keepEntry.Size, keepEntry.PackedSize, false);
                _ = ArchiveEntryFormatter.FormatAttributes(keepEntry.Attributes, false);
                if (keepEntry.CrcDefined)
                    Equal(8, ArchiveEntryFormatter.FormatCrc32(keepEntry.Crc32, true).Length, "CRC32 is 8 hex digits");
            }

            // 2. Real compound TAR (.tgz and .tar.zst) detection and two-stage extract.
            var singleRootSrc = Path.Combine(tempRoot, "pkg");
            Directory.CreateDirectory(singleRootSrc);
            File.WriteAllText(Path.Combine(singleRootSrc, "hello.txt"), "one-step tar payload");
            var innerTarPath = Path.Combine(tempRoot, "pkg.tar");
            var tgzPath = Path.Combine(tempRoot, "pkg.tgz");
            var tzstPath = Path.Combine(tempRoot, "pkg.tar.zst");
            engine.CreateArchive([singleRootSrc], innerTarPath, "tar");
            engine.CreateArchive([innerTarPath], tgzPath, "gzip");
            engine.CreateArchive([innerTarPath], tzstPath, "zstd");

            foreach (var compound in new[] { tgzPath, tzstPath })
            {
                using var outer = engine.OpenArchive(compound);
                var outerEntries = outer.GetEntries();
                Check(ArchivePathSplitter.TryGetSingleInnerTarEntry(compound, outerEntries, 1024 * 1024, out var innerTar) && innerTar is not null,
                    $"{Path.GetFileName(compound)} recognized as single-inner-TAR compound archive");

                var stageDir = Path.Combine(tempRoot, "stage_" + Guid.NewGuid().ToString("N")[..8]);
                var destDir = Path.Combine(tempRoot, "dest_" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(stageDir);
                Directory.CreateDirectory(destDir);
                try
                {
                    outer.Extract(stageDir);
                    var staged = Directory.GetFiles(stageDir, "*.tar", SearchOption.TopDirectoryOnly);
                    Equal(1, staged.Length, "outer extract produced one inner .tar");
                    using var innerSession = engine.OpenArchive(staged[0]);
                    innerSession.Extract(destDir, new ExtractOptions { StripSingleTopFolder = true });
                    var extractedFile = Path.Combine(destDir, "hello.txt");
                    Check(File.Exists(extractedFile), $"{Path.GetFileName(compound)} two-stage stripped extract wrote hello.txt");
                    Equal("one-step tar payload", File.ReadAllText(extractedFile), "extracted content matches byte-for-byte");
                }
                finally
                {
                    if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true);
                }
                Check(!Directory.Exists(stageDir), "compound extract staging folder removed");
            }
            // Nested inner tar path (sub/a.tar) must be rejected by TryGetSingleInnerTarEntry.
            Check(!ArchivePathSplitter.TryGetSingleInnerTarEntry(
                    "x.tgz",
                    [new EntryInfo(0, "sub/a.tar", false, false, 0, 0, false, 128, 0, 0)],
                    0,
                    out _),
                "nested sub/a.tar is rejected for top-only one-step extraction");

            // 3. Real SettingsExchange.ImportFromFile (UTF-8 no BOM, UTF-8 BOM, missing, oversized).
            var exportedFile = Path.Combine(tempRoot, "settings.json");
            var exportedFileBom = Path.Combine(tempRoot, "settings_bom.json");
            var bigFile = Path.Combine(tempRoot, "settings_big.json");
            var exportSrc = new HelloZipSettings { Language = "en", ExitOnEsc = true, ShowCrcColumn = true, DefaultCompressLevel = 6 };
            var json = SettingsExchange.ExportToJson(exportSrc);
            File.WriteAllText(exportedFile, json, new System.Text.UTF8Encoding(false));
            File.WriteAllText(exportedFileBom, json, new System.Text.UTF8Encoding(true));
            File.WriteAllText(bigFile, new string('x', (int)SettingsExchange.MaxImportBytes + 10));
            Check(SettingsExchange.ImportFromFile(exportedFile, new HelloZipSettings()).Succeeded, "ImportFromFile handles UTF-8 without BOM");
            var bomImport = SettingsExchange.ImportFromFile(exportedFileBom, new HelloZipSettings());
            Check(bomImport.Succeeded && bomImport.Settings!.ShowCrcColumn && bomImport.Settings.DefaultCompressLevel == 6,
                "ImportFromFile handles UTF-8 with BOM");
            Check(!SettingsExchange.ImportFromFile(Path.Combine(tempRoot, "missing.json"), new HelloZipSettings()).Succeeded,
                "ImportFromFile fails cleanly on missing file");
            Check(!SettingsExchange.ImportFromFile(bigFile, new HelloZipSettings()).Succeeded,
                "ImportFromFile rejects oversized file before reading");

            // 4. Real WPF windows: CreateArchiveWindow defaults + MainWindow single-root/title/history/all-extended-columns matrix.
            var singleZip = Path.Combine(tempRoot, "single_root.zip");
            engine.CreateArchive([singleRootSrc], singleZip, "zip");

            var customOut = Path.Combine(tempRoot, "custom_out");
            var lastOut = Path.Combine(tempRoot, "last_out");
            Directory.CreateDirectory(customOut);
            Directory.CreateDirectory(lastOut);
            var sampleInput = Path.Combine(tempRoot, "sample.txt");
            File.WriteAllText(sampleInput, "sample");

            EnsureWpfApplication();
            var prevCtx = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                using (var createSession = new AppSession(new InMemoryRegistryBackend()))
                {
                    createSession.Settings.DefaultCompressFolderMode = 2;
                    createSession.Settings.DefaultCompressFolderPath = customOut;
                    createSession.Settings.DefaultCompressLevel = 1; // Store
                    var cw = new CreateArchiveWindow(null, createSession, [sampleInput]);
                    try
                    {
                        Equal(customOut, cw.TargetFolderBox.Text, "CreateArchiveWindow pre-fills custom default folder");
                        Equal("0", ((Choice)cw.LevelCombo.SelectedItem!).Value, "CreateArchiveWindow pre-selects Store level");
                    }
                    finally
                    {
                        cw.Close();
                    }

                    createSession.Settings.DefaultCompressFolderMode = 1;
                    createSession.Settings.LastCompressFolder = lastOut;
                    createSession.Settings.DefaultCompressLevel = 6; // Maximum
                    var cw2 = new CreateArchiveWindow(null, createSession, [sampleInput]);
                    try
                    {
                        Equal(lastOut, cw2.TargetFolderBox.Text, "CreateArchiveWindow pre-fills last used folder");
                        Equal("9", ((Choice)cw2.LevelCombo.SelectedItem!).Value, "CreateArchiveWindow pre-selects Maximum level for 7z");
                    }
                    finally
                    {
                        cw2.Close();
                    }
                }

                // MainWindow with ALL 5 extended columns + TypeColumn + AutoEnterSingleRootFolder + ShowFullPathInTitle + RememberRecentFiles.
                using var mainSession = new AppSession(new InMemoryRegistryBackend());
                mainSession.Settings.ShowTypeColumn = true;
                mainSession.Settings.ShowPackedSizeColumn = true;
                mainSession.Settings.ShowRatioColumn = true;
                mainSession.Settings.ShowCrcColumn = true;
                mainSession.Settings.ShowEncryptedColumn = true;
                mainSession.Settings.ShowAttributesColumn = true;
                mainSession.Settings.AutoEnterSingleRootFolder = true;
                mainSession.Settings.ShowFullPathInTitle = true;
                mainSession.Settings.RememberRecentFiles = true;

                var mw = new MainWindow(mainSession, AppOptions.Parse([]), engine) { TestUiMode = true };
                var applyMethod = typeof(MainWindow).GetMethod("ApplySettingsToUi", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var fitMethod = typeof(MainWindow).GetMethod("FitColumnsToViewport", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var controllerField = typeof(MainWindow).GetField("_sessionController", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var navigationField = typeof(MainWindow).GetField("_navigation", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var resources = Application.Current!.Resources;
                try
                {
                    applyMethod.Invoke(mw, null);
                    var controller = (ArchiveSessionController)controllerField.GetValue(mw)!;
                    var navigation = (NavigationService)navigationField.GetValue(mw)!;

                    var openTask = mw.OpenArchiveWithPromptAsync(singleZip, allowAutoEnterSingleRoot: true);
                    PumpUntilCondition(() => openTask.IsCompleted);
                    Check(openTask.GetAwaiter().GetResult(), "MainWindow opens single_root.zip cleanly");
                    Equal("pkg/", controller.ArchivePrefix, "AutoEnterSingleRootFolder enters pkg/ automatically");
                    Equal(singleZip + "/pkg - HelloZip", mw.Title, "ShowFullPathInTitle displays full path plus inner prefix");
                    Check(SettingsStore.ParseRecentFiles(mainSession.Settings.RecentFiles).Contains(singleZip, StringComparer.OrdinalIgnoreCase),
                        "RememberRecentFiles persists opened archive");

                    // Toggle full-path title off -> live update without reload.
                    var toggled = mainSession.Settings.Clone();
                    toggled.ShowFullPathInTitle = false;
                    Check(mainSession.PersistSettings(toggled), "persist title toggle");
                    Equal("single_root.zip/pkg - HelloZip", mw.Title, "toggling ShowFullPathInTitle updates title live");

                    // Navigate up from auto-entered pkg/ -> stays at root "" (no re-entry loop).
                    var upMethod = typeof(MainWindow).GetMethod("NavigateUpCoreAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var upTask = (Task)upMethod.Invoke(mw, null)!;
                    PumpUntilCondition(() => upTask.IsCompleted);
                    upTask.GetAwaiter().GetResult();
                    Equal(string.Empty, controller.ArchivePrefix, "navigating Up returns to root without looping back into pkg/");

                    // FitColumnsToViewport across 6/10/13/32pt x 760/1800 DIP with ALL 9 columns visible.
                    Equal(9, mw.DetailsGridView.Columns.Count, "all 4 base + 5 extended columns are mounted");
                    Equal("0,1,2", mainSession.Settings.ColumnOrder, "extended columns never pollute legacy ColumnOrder");
                    foreach (var tenths in new uint[] { 60, 100, 130, 320 })
                    {
                        FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, tenths);
                        foreach (var width in new double[] { 760, 1800 })
                        {
                            var root = mw.RootLayout;
                            root.Measure(new Size(width, 600));
                            root.Arrange(new Rect(0, 0, width, 600));
                            root.UpdateLayout();
                            fitMethod.Invoke(mw, null);
                            foreach (var col in mw.DetailsGridView.Columns)
                                Check(double.IsFinite(col.Width) && col.Width >= 0, $"col width finite & non-negative at {tenths / 10.0}pt / {width} DIP");
                        }
                    }

                    // Clearing RecentFiles clears in-memory history too (Bug #2 regression guard).
                    Check(navigation.History.Count > 0, "navigation history has entries before clearing");
                    var cleared = mainSession.Settings.Clone();
                    cleared.RecentFiles = string.Empty;
                    Check(mainSession.PersistSettings(cleared), "clearing RecentFiles persists");
                    Equal(0, navigation.History.Count, "clearing RecentFiles clears in-memory navigation history");
                }
                finally
                {
                    FontHelper.ApplyToResources(resources, HelloZipDefaults.DefaultFontFamily, HelloZipDefaults.DefaultFontSizeTenths);
                    mw.Close();
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevCtx);
            }
        }
        finally
        {
            try
            {
                var ro = Path.Combine(tempRoot, "project", "readonly.txt");
                if (File.Exists(ro))
                    File.SetAttributes(ro, FileAttributes.Normal);
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch { }
        }
    }

    private static Dictionary<string, string> ParsePaletteKeyTypes(string xml)
    {
        var stripped = System.Text.RegularExpressions.Regex.Replace(xml, "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var rx = new System.Text.RegularExpressions.Regex(@"<(SolidColorBrush|LinearGradientBrush|Color|DropShadowEffect)\b[^>]*?x:Key=""([^""]+)""");
        foreach (System.Text.RegularExpressions.Match m in rx.Matches(stripped))
        {
            var typeName = m.Groups[1].Value;
            var key = m.Groups[2].Value;
            Check(map.TryAdd(key, typeName), $"Duplicate palette key '{key}'");
        }
        return map;
    }

    private static string StripCSharpComments(string source)
    {
        // Strip block comments and line comments without breaking string literals containing "//".
        var sb = new System.Text.StringBuilder(source.Length);
        var i = 0;
        var inString = false;
        var inVerbatim = false;
        var inChar = false;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (inString)
            {
                sb.Append(c);
                if (inVerbatim)
                {
                    if (c == '"' && next == '"') { sb.Append(next); i += 2; continue; }
                    if (c == '"') { inString = false; inVerbatim = false; }
                }
                else
                {
                    if (c == '\\' && i + 1 < source.Length) { sb.Append(next); i += 2; continue; }
                    if (c == '"') inString = false;
                }
                i++;
                continue;
            }
            if (inChar)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < source.Length) { sb.Append(next); i += 2; continue; }
                if (c == '\'') inChar = false;
                i++;
                continue;
            }
            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') sb.Append('\n');
                    i++;
                }
                i += 2;
                continue;
            }
            if (c == '@' && next == '"')
            {
                inString = true;
                inVerbatim = true;
                sb.Append(c).Append(next);
                i += 2;
                continue;
            }
            if (c == '"') { inString = true; sb.Append(c); i++; continue; }
            if (c == '\'') { inChar = true; sb.Append(c); i++; continue; }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static void ThemePaletteManifestContracts()
    {
        var root = FindRepoRoot();
        var lightPath = Path.Combine(root, "src", "HelloZip", "Themes", "Palette.Light.xaml");
        var themePath = Path.Combine(root, "src", "HelloZip", "Themes", "Theme.xaml");
        var appPath = Path.Combine(root, "src", "HelloZip", "App.xaml");
        Check(File.Exists(lightPath), "Themes/Palette.Light.xaml must exist");

        var light = File.ReadAllText(lightPath);
        var map = ParsePaletteKeyTypes(light);
        Equal(97, map.Count, "Palette.Light.xaml must define exactly 97 keys");
        Equal(92, map.Values.Count(v => v == "SolidColorBrush"), "Palette.Light.xaml SolidColorBrush count");
        Equal(2, map.Values.Count(v => v == "LinearGradientBrush"), "Palette.Light.xaml LinearGradientBrush count");
        Equal(2, map.Values.Count(v => v == "Color"), "Palette.Light.xaml Color count");
        Equal(1, map.Values.Count(v => v == "DropShadowEffect"), "Palette.Light.xaml DropShadowEffect count");

        // All brush/effect definitions stay frozen in Light palette.
        var brushEffectTags = System.Text.RegularExpressions.Regex.Matches(
            System.Text.RegularExpressions.Regex.Replace(light, "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline),
            @"<(SolidColorBrush|LinearGradientBrush|DropShadowEffect)\b[^>]*>");
        Equal(95, brushEffectTags.Count, "Palette.Light.xaml must contain 95 brush/effect definitions");
        foreach (System.Text.RegularExpressions.Match m in brushEffectTags)
            Check(m.Value.Contains("po:Freeze=\"True\"", StringComparison.Ordinal),
                $"Palette.Light.xaml resource must be frozen: {m.Value}");

        // Exact light-value anchors for core and chrome/icon keys.
        void AssertSolid(string key, string color)
        {
            var rx = new System.Text.RegularExpressions.Regex($@"<SolidColorBrush\s+x:Key=""{key}""\s+Color=""{color}""\s+po:Freeze=""True""\s*/>");
            Check(rx.IsMatch(light), $"Palette.Light.xaml must keep {key}={color}");
        }
        AssertSolid("WindowBackgroundBrush", "#F3F3F3");
        AssertSolid("SurfaceBaseBrush", "#FFFFFF");
        AssertSolid("TextPrimaryBrush", "#1A1A1A");
        AssertSolid("TextSecondaryBrush", "#5F5F5F");
        AssertSolid("AccentBrush", "#0067C0");
        AssertSolid("DangerBrush", "#C42B1C");
        AssertSolid("SuccessBrush", "#0F7B0F");
        AssertSolid("ListItemPressedBrush", "#1F000000");
        AssertSolid("IconFolderBrush", "#E3AD3C");
        AssertSolid("IconArchiveBrush", "#0067C0");
        AssertSolid("IconFileBrush", "#6B7280");
        AssertSolid("BannerBackgroundBrush", "#FFF4CE");
        AssertSolid("BannerBorderBrush", "#E5C365");
        AssertSolid("FocusRingOnAccentBrush", "#000000");
        AssertSolid("OnAccentForegroundBrush", "#FFFFFF");
        Check(light.Contains("<Color x:Key=\"WindowChromeCaptionColor\">#F3F3F3</Color>", StringComparison.Ordinal),
            "WindowChromeCaptionColor must match WindowBackgroundBrush (#F3F3F3) in Light palette");
        Check(light.Contains("<Color x:Key=\"WindowChromeTextColor\">#1A1A1A</Color>", StringComparison.Ordinal),
            "WindowChromeTextColor must match TextPrimaryBrush (#1A1A1A) in Light palette");

        var theme = File.ReadAllText(themePath);
        Check(!theme.Contains("<SolidColorBrush", StringComparison.Ordinal) &&
              !theme.Contains("<LinearGradientBrush", StringComparison.Ordinal) &&
              !theme.Contains("<DropShadowEffect", StringComparison.Ordinal),
            "Theme.xaml must not define palette brushes or effects");
        Check(theme.Contains("x:Key=\"AppFontFamily\"", StringComparison.Ordinal) &&
              theme.Contains("x:Key=\"ToolbarLabelButtonStyle\"", StringComparison.Ordinal),
            "Theme.xaml must keep typography and control styles intact");

        var app = File.ReadAllText(appPath);
        var lightIdx = app.IndexOf("Themes/Palette.Light.xaml", StringComparison.Ordinal);
        var themeIdx = app.IndexOf("Themes/Theme.xaml", StringComparison.Ordinal);
        Check(lightIdx >= 0 && themeIdx > lightIdx,
            "App.xaml must merge Themes/Palette.Light.xaml before Themes/Theme.xaml");
    }

    private static void ThemeNoHardcodedHexContracts()
    {
        var root = FindRepoRoot();
        var srcRoot = Path.Combine(root, "src", "HelloZip");
        static bool IsBuildOutput(string path) =>
            path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
            path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

        var hexRx = new System.Text.RegularExpressions.Regex("#[0-9A-Fa-f]{3,8}");
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.xaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            var name = Path.GetFileName(file);
            if (file.Contains($"{Path.DirectorySeparatorChar}Themes{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                name.StartsWith("Palette.", StringComparison.OrdinalIgnoreCase))
                continue;
            var xml = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline);
            foreach (System.Text.RegularExpressions.Match m in hexRx.Matches(xml))
                violations.Add($"{Path.GetRelativePath(root, file)}: {m.Value}");
        }
        Check(violations.Count == 0, $"Hardcoded hex colors found outside Palette.*.xaml: {string.Join(", ", violations)}");

        var csBadRx = new System.Text.RegularExpressions.Regex(@"Color\.FromRgb|Color\.FromArgb|new\s+SolidColorBrush\s*\(|#[0-9A-Fa-f]{6,8}");
        var csViolations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            var code = StripCSharpComments(File.ReadAllText(file));
            foreach (System.Text.RegularExpressions.Match m in csBadRx.Matches(code))
                csViolations.Add($"{Path.GetRelativePath(root, file)}: {m.Value}");
        }
        Check(csViolations.Count == 0, $"Hardcoded colors found in C# outside palette resources: {string.Join(", ", csViolations)}");

        var helper = File.ReadAllText(Path.Combine(srcRoot, "Services", "WindowAppearanceHelper.cs"));
        Check(!helper.Contains("0x00F3F3F3", StringComparison.Ordinal) &&
              !helper.Contains("0x001A1A1A", StringComparison.Ordinal) &&
              !helper.Contains("0x00FFFFFF", StringComparison.Ordinal),
            "WindowAppearanceHelper must not hardcode light/dark chrome COLORREF literals");
    }

    private static void ThemePaletteReferencesDynamicContracts()
    {
        var root = FindRepoRoot();
        var srcRoot = Path.Combine(root, "src", "HelloZip");
        static bool IsBuildOutput(string path) =>
            path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
            path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

        var light = File.ReadAllText(Path.Combine(srcRoot, "Themes", "Palette.Light.xaml"));
        var palKeys = ParsePaletteKeyTypes(light).Keys.ToHashSet(StringComparer.Ordinal);
        var srRx = new System.Text.RegularExpressions.Regex(@"\{StaticResource\s+([A-Za-z0-9_.]+)\}");
        var drRx = new System.Text.RegularExpressions.Regex(@"\{DynamicResource\s+([A-Za-z0-9_.]+)\}");
        var brushAttrHexRx = new System.Text.RegularExpressions.Regex(@"\b(Background|Foreground|BorderBrush|Fill|Stroke|CaretBrush|SelectionBrush)=""#");

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.xaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            var name = Path.GetFileName(file);
            if (file.Contains($"{Path.DirectorySeparatorChar}Themes{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                name.StartsWith("Palette.", StringComparison.OrdinalIgnoreCase))
                continue;
            var xml = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline);
            var rel = Path.GetRelativePath(root, file);
            foreach (System.Text.RegularExpressions.Match m in srRx.Matches(xml))
            {
                var key = m.Groups[1].Value;
                if (palKeys.Contains(key))
                    violations.Add($"{rel}: StaticResource {key}");
            }
            foreach (System.Text.RegularExpressions.Match m in drRx.Matches(xml))
            {
                var key = m.Groups[1].Value;
                if ((key.EndsWith("Brush", StringComparison.Ordinal) ||
                     key.StartsWith("HelloZipInput", StringComparison.Ordinal) ||
                     key == "PopupShadowEffect") &&
                    !palKeys.Contains(key))
                    violations.Add($"{rel}: unknown palette DynamicResource {key}");
            }
            if (brushAttrHexRx.IsMatch(xml))
                violations.Add($"{rel}: brush attribute uses hex literal");
        }
        Check(violations.Count == 0, $"Palette reference contract violations: {string.Join("; ", violations)}");
    }

    private static void ThemeCodeColorSourceContracts()
    {
        var root = FindRepoRoot();
        var srcRoot = Path.Combine(root, "src", "HelloZip");
        var mainCs = File.ReadAllText(Path.Combine(srcRoot, "MainWindow.xaml.cs"));
        Check(mainCs.Contains("\"IconFolderBrush\"", StringComparison.Ordinal) &&
              mainCs.Contains("\"IconArchiveBrush\"", StringComparison.Ordinal) &&
              mainCs.Contains("\"IconFileBrush\"", StringComparison.Ordinal) &&
              mainCs.Contains("FindResource(", StringComparison.Ordinal),
            "MainWindow.xaml.cs must resolve icon brushes from palette resources");
        Check(!mainCs.Contains("FrozenBrush(", StringComparison.Ordinal) &&
              !mainCs.Contains("Color.FromRgb", StringComparison.Ordinal),
            "MainWindow.xaml.cs must not keep hardcoded FrozenBrush/Color.FromRgb helpers");

        var helper = File.ReadAllText(Path.Combine(srcRoot, "Services", "WindowAppearanceHelper.cs"));
        Check(helper.Contains("\"WindowChromeCaptionColor\"", StringComparison.Ordinal) &&
              helper.Contains("\"WindowChromeTextColor\"", StringComparison.Ordinal) &&
              helper.Contains("ReapplyChrome", StringComparison.Ordinal) &&
              helper.Contains("ColorToColorRef", StringComparison.Ordinal) &&
              helper.Contains("ChromeStates", StringComparison.Ordinal),
            "WindowAppearanceHelper must source chrome colors from resources and support ReapplyChrome");
        Check(helper.Contains("DWMWA_USE_IMMUTABLE_DARK_MODE = 20", StringComparison.Ordinal) &&
              helper.Contains("DWMWA_CAPTION_COLOR = 35", StringComparison.Ordinal) &&
              helper.Contains("DWMWA_TEXT_COLOR = 36", StringComparison.Ordinal),
            "WindowAppearanceHelper must preserve DWM attribute constants");

        Equal(0x00F3F3F3u, HelloZip.Services.WindowAppearanceHelper.ColorToColorRef(System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3)), "ColorToColorRef light caption");
        Equal(0x001A1A1Au, HelloZip.Services.WindowAppearanceHelper.ColorToColorRef(System.Windows.Media.Color.FromRgb(0x1A, 0x1A, 0x1A)), "ColorToColorRef light text");
        Equal(0x00C06700u, HelloZip.Services.WindowAppearanceHelper.ColorToColorRef(System.Windows.Media.Color.FromRgb(0x00, 0x67, 0xC0)), "ColorToColorRef RGB->BGR swap");

        static bool IsBuildOutput(string path) =>
            path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
            path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
        var callFiles = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.xaml.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            var code = File.ReadAllText(file);
            Check(!code.Contains("ApplyModernChrome(this,", StringComparison.Ordinal),
                $"{Path.GetRelativePath(root, file)} must not pass hardcoded chrome arguments");
            if (code.Contains("ApplyModernChrome(this)", StringComparison.Ordinal))
                callFiles.Add(Path.GetRelativePath(root, file));
        }
        Equal(17, callFiles.Count, "All 17 windows must invoke WindowAppearanceHelper.ApplyModernChrome(this)");
    }

    private static void ThemePaletteSymmetryContracts()
    {
        var root = FindRepoRoot();
        var themesDir = Path.Combine(root, "src", "HelloZip", "Themes");
        var lightXml = File.ReadAllText(Path.Combine(themesDir, "Palette.Light.xaml"));
        var lightMap = ParsePaletteKeyTypes(lightXml);

        foreach (var file in Directory.EnumerateFiles(themesDir, "Palette.*.xaml"))
        {
            if (Path.GetFileName(file).Equals("Palette.Light.xaml", StringComparison.OrdinalIgnoreCase))
                continue;
            var name = Path.GetFileName(file);
            var xml = File.ReadAllText(file);
            var map = ParsePaletteKeyTypes(xml);
            var missing = lightMap.Keys.Except(map.Keys, StringComparer.Ordinal).ToList();
            var extra = map.Keys.Except(lightMap.Keys, StringComparer.Ordinal).ToList();
            Check(missing.Count == 0 && extra.Count == 0,
                $"{name} key mismatch with Palette.Light.xaml: missing=[{string.Join(", ", missing)}], extra=[{string.Join(", ", extra)}]");
            foreach (var (key, type) in lightMap)
                Equal(type, map[key], $"{name} resource type mismatch for '{key}'");
            var brushEffectTags = System.Text.RegularExpressions.Regex.Matches(
                System.Text.RegularExpressions.Regex.Replace(xml, "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline),
                @"<(SolidColorBrush|LinearGradientBrush|DropShadowEffect)\b[^>]*>");
            foreach (System.Text.RegularExpressions.Match m in brushEffectTags)
                Check(m.Value.Contains("po:Freeze=\"True\"", StringComparison.Ordinal) ||
                      m.Value.Contains("SystemColors.", StringComparison.Ordinal),
                    $"{name} static resource must be frozen: {m.Value}");
        }
    }

    private static void ThemePhase1DarkModeContracts()
    {
        // Pure truth table.
        Check(!HelloZip.Services.ThemeService.ResolveIsDark(HelloZip.Services.ThemeService.ModeFollowSystem, false), "FollowSystem + light => light");
        Check(HelloZip.Services.ThemeService.ResolveIsDark(HelloZip.Services.ThemeService.ModeFollowSystem, true), "FollowSystem + dark => dark");
        Check(!HelloZip.Services.ThemeService.ResolveIsDark(HelloZip.Services.ThemeService.ModeLight, true), "Light overrides dark system");
        Check(HelloZip.Services.ThemeService.ResolveIsDark(HelloZip.Services.ThemeService.ModeDark, false), "Dark overrides light system");
        Check(HelloZip.Services.ThemeService.ResolveIsDark(99u, true), "Unknown mode falls back to system dark");
        Check(!HelloZip.Services.ThemeService.ResolveIsDark(99u, false), "Unknown mode falls back to system light");

        // SettingsStore + SettingsExchange roundtrip & normalization.
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var s = store.Load();
        Equal(0u, s.ThemeMode, "Default ThemeMode is 0 (FollowSystem)");
        s.ThemeMode = 2u;
        Check(store.Save(s), "Save ThemeMode=2");
        Equal(2u, store.Load().ThemeMode, "Reload ThemeMode=2");

        var json = SettingsExchange.ExportToJson(s);
        Check(json.Contains("\"themeMode\": 2", StringComparison.Ordinal), "Export JSON includes themeMode");
        var imported = SettingsExchange.ImportFromJson(json, new HelloZipSettings());
        Check(imported.Succeeded && imported.Settings is not null, "Import JSON succeeds");
        Equal(2u, imported.Settings!.ThemeMode, "Imported ThemeMode preserved");

        var bad = store.Load();
        bad.ThemeMode = 7u;
        Check(store.Save(bad), "Save invalid ThemeMode");
        Equal(0u, store.Load().ThemeMode, "Invalid ThemeMode normalizes to FollowSystem (0)");

        // Live runtime dictionary swap Light -> Dark -> Light (STA, headless).
        EnsureWpfApplication();
        var resources = Application.Current.Resources;
        var prevDark = HelloZip.Services.ThemeService.CurrentIsDark;
        var prevSource = HelloZip.Services.ThemeService.ActivePaletteSource;
        var changeCount = 0;
        void OnChanged(object? sender, EventArgs e) => changeCount++;
        HelloZip.Services.ThemeService.ThemeChanged += OnChanged;
        try
        {
            HelloZip.Services.ThemeService.ApplyTheme(resources, HelloZip.Services.ThemeService.ModeLight);
            var lightBg = (SolidColorBrush)resources["WindowBackgroundBrush"];
            var lightCap = (Color)resources["WindowChromeCaptionColor"];
            Equal(Color.FromRgb(0xF3, 0xF3, 0xF3), lightBg.Color, "Light WindowBackgroundBrush");
            Equal(Color.FromRgb(0xF3, 0xF3, 0xF3), lightCap, "Light WindowChromeCaptionColor");

            changeCount = 0;
            HelloZip.Services.ThemeService.ApplyTheme(resources, HelloZip.Services.ThemeService.ModeDark);
            Check(HelloZip.Services.ThemeService.CurrentIsDark, "Dark mode active");
            Equal(1, changeCount, "Switching Light->Dark raises ThemeChanged once");
            var darkBg = (SolidColorBrush)resources["WindowBackgroundBrush"];
            var darkCap = (Color)resources["WindowChromeCaptionColor"];
            var darkIcon = (SolidColorBrush)resources["IconFolderBrush"];
            Check(darkBg.Color != lightBg.Color, "Dark background differs from Light");
            Equal(Color.FromRgb(0x20, 0x20, 0x20), darkBg.Color, "Dark WindowBackgroundBrush");
            Equal(Color.FromRgb(0x20, 0x20, 0x20), darkCap, "Dark WindowChromeCaptionColor");
            Check(darkIcon.Color.A == 255, "Dark IconFolderBrush resolved");

            // Idempotent re-apply does not fire redundant ThemeChanged.
            HelloZip.Services.ThemeService.ApplyTheme(resources, HelloZip.Services.ThemeService.ModeDark);
            Equal(1, changeCount, "Re-applying Dark is idempotent");

            // Verify every key in Palette.Light.xaml still resolves in Dark mode.
            var lightXml = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "HelloZip", "Themes", "Palette.Light.xaml"));
            foreach (var key in ParsePaletteKeyTypes(lightXml).Keys)
                Check(resources[key] is not null, $"Dark palette key '{key}' must resolve at runtime");

            // Verify SettingsWindow exposes ThemeModeCombo with 3 items and reacts cleanly.
            var sessionBackend = new InMemoryRegistryBackend();
            using var session = new AppSession(sessionBackend);
            var settingsWin = new HelloZip.Windows.SettingsWindow(null, session);
            try
            {
                var themeCombo = settingsWin.FindName("ThemeModeCombo") as ComboBox;
                Check(themeCombo is not null, "SettingsWindow must expose ThemeModeCombo");
                Equal(3, themeCombo!.Items.Count, "ThemeModeCombo has FollowSystem/Light/Dark");
                themeCombo.SelectedIndex = 1;
                settingsWin.UpdateLayout();
            }
            finally
            {
                settingsWin.Close();
            }

            HelloZip.Services.ThemeService.ApplyTheme(resources, HelloZip.Services.ThemeService.ModeLight);
            Check(!HelloZip.Services.ThemeService.CurrentIsDark, "Light mode restored");
            Equal(Color.FromRgb(0xF3, 0xF3, 0xF3), ((SolidColorBrush)resources["WindowBackgroundBrush"]).Color, "Light background restored");
        }
        finally
        {
            HelloZip.Services.ThemeService.ThemeChanged -= OnChanged;
            if (prevDark)
                HelloZip.Services.ThemeService.ApplyTheme(resources, HelloZip.Services.ThemeService.ModeDark);
            else if (prevSource.Contains("Light", StringComparison.OrdinalIgnoreCase))
                HelloZip.Services.ThemeService.ApplyTheme(resources, HelloZip.Services.ThemeService.ModeLight);
        }
    }

    private static void ThemePhase2HighContrastContracts()
    {
        // High Contrast always overrides FollowSystem, Light, and Dark.
        Equal(HelloZip.Services.ThemeVariant.HighContrast,
            HelloZip.Services.ThemeService.ResolveVariant(HelloZip.Services.ThemeService.ModeFollowSystem, false, true), "HC overrides FollowSystem+light");
        Equal(HelloZip.Services.ThemeVariant.HighContrast,
            HelloZip.Services.ThemeService.ResolveVariant(HelloZip.Services.ThemeService.ModeFollowSystem, true, true), "HC overrides FollowSystem+dark");
        Equal(HelloZip.Services.ThemeVariant.HighContrast,
            HelloZip.Services.ThemeService.ResolveVariant(HelloZip.Services.ThemeService.ModeLight, false, true), "HC overrides explicit Light");
        Equal(HelloZip.Services.ThemeVariant.HighContrast,
            HelloZip.Services.ThemeService.ResolveVariant(HelloZip.Services.ThemeService.ModeDark, true, true), "HC overrides explicit Dark");
        Equal(HelloZip.Services.ThemeVariant.Light,
            HelloZip.Services.ThemeService.ResolveVariant(HelloZip.Services.ThemeService.ModeLight, true, false), "Light when HC off");
        Equal(HelloZip.Services.ThemeVariant.Dark,
            HelloZip.Services.ThemeService.ResolveVariant(HelloZip.Services.ThemeService.ModeDark, false, false), "Dark when HC off");

        Check(HelloZip.Services.ThemeService.ShouldApplyDwmChromeColors(HelloZip.Services.ThemeVariant.Light), "DWM colors enabled in Light");
        Check(HelloZip.Services.ThemeService.ShouldApplyDwmChromeColors(HelloZip.Services.ThemeVariant.Dark), "DWM colors enabled in Dark");
        Check(!HelloZip.Services.ThemeService.ShouldApplyDwmChromeColors(HelloZip.Services.ThemeVariant.HighContrast), "DWM colors skipped in HighContrast");

        // Live runtime roundtrip Light -> HighContrast -> Dark -> Light.
        EnsureWpfApplication();
        var resources = Application.Current.Resources;
        var prevVariant = HelloZip.Services.ThemeService.CurrentVariant;
        var changeCount = 0;
        void OnChanged(object? sender, EventArgs e) => changeCount++;
        HelloZip.Services.ThemeService.ThemeChanged += OnChanged;
        try
        {
            HelloZip.Services.ThemeService.ApplyVariant(resources, HelloZip.Services.ThemeVariant.Light);
            changeCount = 0;

            HelloZip.Services.ThemeService.ApplyVariant(resources, HelloZip.Services.ThemeVariant.HighContrast);
            Equal(HelloZip.Services.ThemeVariant.HighContrast, HelloZip.Services.ThemeService.CurrentVariant, "HighContrast active");
            Check(HelloZip.Services.ThemeService.CurrentIsHighContrast, "CurrentIsHighContrast true");
            Check(!HelloZip.Services.ThemeService.CurrentIsDark, "CurrentIsDark false in HighContrast");
            Equal(1, changeCount, "Light->HighContrast raises ThemeChanged once");

            // Every palette key resolves and shadows are disabled in High Contrast.
            var lightXml = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "HelloZip", "Themes", "Palette.Light.xaml"));
            foreach (var key in ParsePaletteKeyTypes(lightXml).Keys)
                Check(resources[key] is not null, $"HighContrast palette key '{key}' must resolve at runtime");
            var shadow = resources["PopupShadowEffect"] as System.Windows.Media.Effects.DropShadowEffect;
            Check(shadow is not null && shadow.Opacity == 0.0, "HighContrast PopupShadowEffect must have Opacity=0");
            Equal(SystemColors.WindowColor, ((SolidColorBrush)resources["WindowBackgroundBrush"]).Color, "HighContrast uses SystemColors.WindowColor");
            Equal(SystemColors.WindowTextColor, ((SolidColorBrush)resources["TextPrimaryBrush"]).Color, "HighContrast uses SystemColors.WindowTextColor");
            Equal(SystemColors.HighlightColor, ((SolidColorBrush)resources["AccentBrush"]).Color, "HighContrast uses SystemColors.HighlightColor");

            // forceReload refreshes HighContrast without error (models HC theme switch Desert -> Aquatic).
            HelloZip.Services.ThemeService.ApplyVariant(resources, HelloZip.Services.ThemeVariant.HighContrast, forceReload: true);
            Equal(2, changeCount, "forceReload HighContrast raises ThemeChanged");

            // SettingsWindow constructs and lays out cleanly under High Contrast.
            using var session = new AppSession(new InMemoryRegistryBackend());
            var settingsWin = new HelloZip.Windows.SettingsWindow(null, session);
            try
            {
                settingsWin.UpdateLayout();
            }
            finally
            {
                settingsWin.Close();
            }

            HelloZip.Services.ThemeService.ApplyVariant(resources, HelloZip.Services.ThemeVariant.Dark);
            Equal(HelloZip.Services.ThemeVariant.Dark, HelloZip.Services.ThemeService.CurrentVariant, "HighContrast->Dark succeeds");
            HelloZip.Services.ThemeService.ApplyVariant(resources, HelloZip.Services.ThemeVariant.Light);
            Equal(HelloZip.Services.ThemeVariant.Light, HelloZip.Services.ThemeService.CurrentVariant, "Dark->Light succeeds");
        }
        finally
        {
            HelloZip.Services.ThemeService.ThemeChanged -= OnChanged;
            HelloZip.Services.ThemeService.ApplyVariant(resources, prevVariant);
        }
    }

    private static void MergedAuditFixesRegressions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "HelloZip.Tests", "merged-audit-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            // F-01 / F-08 / SE-01..04: SettingsExchange strict validation.
            Check(!SettingsExchange.ImportFromJson("""{"schemaVersion":1,"workFolderPath":"\\\\evil.invalid\\share"}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects UNC workFolderPath");
            Check(!SettingsExchange.ImportFromJson("""{"schemaVersion":1,"workFolderPath":"\\/evil.invalid\\share"}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects mixed-slash \\/ workFolderPath");
            Check(!SettingsExchange.ImportFromJson("""{"schemaVersion":1,"defaultCompressFolderPath":"/\\evil.invalid/out"}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects mixed-slash /\\ defaultCompressFolderPath");
            Check(!SettingsExchange.ImportFromJson("""{"schemaVersion":1,"defaultCompressFolderPath":"\\\\evil.invalid\\out"}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects UNC defaultCompressFolderPath");
            var missingSettingsFile = Path.Combine(tempRoot, "missing-settings.json");
            Check(!SettingsExchange.ImportFromFile(missingSettingsFile, new HelloZipSettings()).Succeeded,
                "SettingsExchange.ImportFromFile rejects missing file");
            var oversizedSettingsFile = Path.Combine(tempRoot, "oversized-settings.json");
            File.WriteAllBytes(oversizedSettingsFile, new byte[SettingsExchange.MaxImportBytes + 1]);
            Check(!SettingsExchange.ImportFromFile(oversizedSettingsFile, new HelloZipSettings()).Succeeded,
                "SettingsExchange.ImportFromFile rejects oversized file");
            Check(!SettingsExchange.ImportFromJson("""{"schemaVersion":1,"themeMode":999}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects invalid themeMode");
            Check(!SettingsExchange.ImportFromJson("""{"schemaVersion":1,"fontSizeTenths":99999}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects out-of-range fontSizeTenths");
            Check(!SettingsExchange.ImportFromJson("""{"schemaVersion":999,"schemaVersion":1}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects duplicate schemaVersion key");
            Check(SettingsExchange.ImportFromJson("""{"SchemaVersion":1,"themeMode":2}""", new HelloZipSettings()).Succeeded,
                "SettingsExchange accepts case-insensitive SchemaVersion");
            var skippedRes = SettingsExchange.ImportFromJson("""{"schemaVersion":1,"viewerPath":"C:\\x.exe","unknownKey":1}""", new HelloZipSettings());
            Check(skippedRes.Succeeded && skippedRes.SkippedKeys is { Count: 2 },
                "SettingsExchange reports skipped/excluded keys");
            var badUtf8 = Path.Combine(tempRoot, "bad.json");
            File.WriteAllBytes(badUtf8, new byte[] { (byte)'{', (byte)'"', (byte)'s', (byte)'c', (byte)'h', (byte)'e', (byte)'m', (byte)'a', (byte)'V', (byte)'e', (byte)'r', (byte)'s', (byte)'i', (byte)'o', (byte)'n', (byte)'"', (byte)':', (byte)'1', (byte)',', (byte)'"', (byte)'f', (byte)'o', (byte)'n', (byte)'t', (byte)'F', (byte)'a', (byte)'m', (byte)'i', (byte)'l', (byte)'y', (byte)'"', (byte)':', (byte)'"', 0xFF, 0xFE, (byte)'"', (byte)'}' });
            Check(!SettingsExchange.ImportFromFile(badUtf8, new HelloZipSettings()).Succeeded,
                "SettingsExchange rejects invalid UTF-8 bytes");

            // F-03 / CE-01 / CE-02: CompressionExclusionRules + StagingDirectoryScope.
            var roDir = Path.Combine(tempRoot, "ro_dir");
            Directory.CreateDirectory(roDir);
            var roFile = Path.Combine(roDir, "ro.txt");
            File.WriteAllText(roFile, "keep");
            File.SetAttributes(roFile, FileAttributes.ReadOnly);
            File.WriteAllText(Path.Combine(roDir, "Thumbs.db"), "skip");
            string? stagedDirToVerify;
            using (var plan = CompressionExclusionRules.Prepare([roDir], true, "", tempRoot))
            {
                stagedDirToVerify = plan.StagingDirectory;
                var stagedRo = Path.Combine(plan.EffectiveInputs[0], "ro.txt");
                Check((File.GetAttributes(stagedRo) & FileAttributes.ReadOnly) != 0,
                    "Staged read-only file keeps ReadOnly attribute for archiving");
            }
            Check(stagedDirToVerify is not null && !Directory.Exists(stagedDirToVerify),
                "StagingDirectoryScope cleans up read-only staged files on Dispose");

            var emptyOnly = Path.Combine(tempRoot, "empty_only");
            Directory.CreateDirectory(Path.Combine(emptyOnly, "sub_empty"));
            File.WriteAllText(Path.Combine(emptyOnly, "Thumbs.db"), "skip");
            using (var emptyPlan = CompressionExclusionRules.Prepare([emptyOnly], true, "", tempRoot))
            {
                Check(!emptyPlan.AllExcluded && emptyPlan.IncludedDirectoryCount == 1,
                    "Folder with only Thumbs.db + empty subfolder is not falsely marked AllExcluded");
            }

            var dupA = Path.Combine(tempRoot, "dupA");
            var dupB = Path.Combine(tempRoot, "dupB");
            Directory.CreateDirectory(dupA);
            Directory.CreateDirectory(dupB);
            File.WriteAllText(Path.Combine(dupA, "same.txt"), "A");
            File.WriteAllText(Path.Combine(dupA, "Thumbs.db"), "skip");
            File.WriteAllText(Path.Combine(dupB, "same.txt"), "B");
            var dupThrew = false;
            try
            {
                using var _ = CompressionExclusionRules.Prepare([Path.Combine(dupA, "same.txt"), Path.Combine(dupA, "Thumbs.db"), Path.Combine(dupB, "same.txt")], true, "", tempRoot);
            }
            catch (InvalidOperationException)
            {
                dupThrew = true;
            }
            Check(dupThrew, "Duplicate top-level names under exclusion rules throw instead of silent rename");

            var juncSrc = Path.Combine(tempRoot, "junc_src");
            var juncTarget = Path.Combine(tempRoot, "junc_target");
            Directory.CreateDirectory(juncSrc);
            Directory.CreateDirectory(juncTarget);
            File.WriteAllText(Path.Combine(juncSrc, "keep.txt"), "ok");
            File.WriteAllText(Path.Combine(juncSrc, "Thumbs.db"), "skip");
            File.WriteAllText(Path.Combine(juncTarget, "secret.txt"), "outside");
            var juncPath = Path.Combine(juncSrc, "link");
            if (TryCreateJunction(juncPath, juncTarget))
            {
                try
                {
                    var juncThrew = false;
                    try
                    {
                        using var _ = CompressionExclusionRules.Prepare([juncSrc], true, "", tempRoot);
                    }
                    catch (IOException ex) when (ex.HResult == ErrorSemantics.HResultCantAccessFile &&
                                                 (ex.Message.Contains("reparse point", StringComparison.OrdinalIgnoreCase) ||
                                                  ex.Message.Contains("重解析点", StringComparison.Ordinal)))
                    {
                        juncThrew = true;
                    }
                    Check(juncThrew, "CompressionExclusionRules fails closed on reparse point even when exclusions match");
                }
                finally
                {
                    RemoveJunction(juncPath);
                }
            }

            // AP-01 / AP-02 / AP-04: ArchivePathSplitter & SmartExtractPolicy.
            var dotTar = new EntryInfo(0, "./pkg.tar", false, false, 0, 0, false, 100, 100, 0);
            Check(ArchivePathSplitter.TryGetSingleInnerTarEntry("a.tgz", [dotTar], 1024 * 1024, out _),
                "Leading ./ inner TAR entry accepted");
            var trailingDot = new EntryInfo(0, "pkg.tar.", false, false, 0, 0, false, 100, 100, 0);
            Check(!ArchivePathSplitter.TryGetSingleInnerTarEntry("a.tgz", [trailingDot], 1024 * 1024, out _),
                "Trailing dot inner TAR entry rejected");
            Equal("project", SmartExtractPolicy.GetSafeArchiveStem("project.tar.gz"),
                "SmartExtractPolicy strips compound .tar.gz suffix");

            // F-16: DeleteSourcePolicy empty volume=.
            Check(!DeleteSourcePolicy.OptionsContainVolume("level=5;volume="),
                "Empty volume= option does not trigger volume mode");
            Check(DeleteSourcePolicy.OptionsContainVolume("level=5;volume=10m"),
                "Non-empty volume= option triggers volume mode");

            // F-11 / F-12 / AS-01..03: ArchiveEntryIndex virtual dir, reverse explicit dir, ./ and Deseret astral pairs.
            var t1 = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
            var t2 = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
            var idxEntries = new List<EntryInfo>
            {
                new(0, "./pkg/alpha.txt", false, false, (uint)FileAttributes.ReadOnly, 0, false, 10, 10, t1),
                new(1, "pkg/", true, false, (uint)FileAttributes.Directory, 0, false, 0, 0, t2),
            };
            var projected = ArchiveSessionController.ProjectVisibleEntries(idxEntries, string.Empty);
            Equal(1, projected.Count, "Leading ./ merged cleanly with pkg/");
            Equal(t2, projected[0].ModifiedFileTime, "Explicit directory entry updates placeholder mtime");
            Equal((uint)FileAttributes.Directory, projected[0].Attributes, "Explicit directory entry updates placeholder attributes");
            Equal("pkg/", ArchiveSessionController.DetectSingleRootFolderPrefix(idxEntries), "DetectSingleRootFolderPrefix handles ./pkg/");

            var astralEntries = new List<EntryInfo>
            {
                new(0, "\uD801\uDC00.txt", false, false, 0, 0, false, 10, 10, 0),
                new(1, "\uD801\uDC28.txt", false, false, 0, 0, false, 20, 20, 0),
            };
            Equal(2, ArchiveSessionController.ProjectVisibleEntries(astralEntries, string.Empty).Count,
                "Deseret astral surrogate pair stays distinct in ArchiveEntryIndex");

            // F-13 / UI-03: NavigationService LastIndexOf + canonical archive history dedup.
            var parsed = NavigationService.ParseAddress(@"C:\a :: b.zip :: /sub");
            Equal(@"C:\a :: b.zip", parsed.ArchivePath, "ParseAddress preserves archive path containing ' :: '");
            Equal("sub/", parsed.Prefix, "ParseAddress extracts trailing prefix");
            var nav = new NavigationService();
            nav.PushHistory(@"C:\single.zip :: /pkg");
            nav.PushHistory(@"C:\single.zip");
            Equal(1, nav.History.Count, "NavigationService deduplicates archive root and subfolder history entries");

            // UI-01 / SS-01: Extended column order 0..8 persists.
            var colStore = new SettingsStore(new InMemoryRegistryBackend());
            var colSettings = colStore.Load();
            colSettings.ColumnOrder = "0,6,1,2,3,4,5,7,8";
            Check(colStore.Save(colSettings), "Save 9-column order");
            Equal("0,6,1,2,3,4,5,7,8", colStore.Load().ColumnOrder, "Extended column order 0..8 roundtrips");

            // F-09: PortableStorageResolver seeds TempFallback from readable profile.
            var portApp = Path.Combine(tempRoot, "portable");
            var portData = Path.Combine(portApp, "data");
            var portTmp = Path.Combine(tempRoot, "port_tmp");
            Directory.CreateDirectory(portData);
            Directory.CreateDirectory(portTmp);
            var origProfilePath = Path.Combine(portData, "profile.json");
            var origProfile = new SettingsStore(new FileRegistryBackend(origProfilePath));
            var ps = origProfile.Load();
            ps.ThemeMode = 2;
            Check(origProfile.Save(ps), "Seed original portable profile");
            File.SetAttributes(origProfilePath, File.GetAttributes(origProfilePath) | FileAttributes.ReadOnly);
            try
            {
                var resolvedPort = PortableStorageResolver.Resolve(
                    portApp,
                    portTmp,
                    dir => string.Equals(Path.GetFullPath(dir), Path.GetFullPath(portData), StringComparison.OrdinalIgnoreCase)
                        ? RegistryWriteResult.Fail(RegistryOperationStatus.ReadOnly, "ro")
                        : RegistryWriteResult.Ok);
                Equal(PortableStorageMode.TempFallback, resolvedPort.Mode, "Portable fallback uses TempFallback");
                var fallbackStore = new SettingsStore(resolvedPort.Backend);
                var loadedFallback = fallbackStore.Load();
                Equal(2u, loadedFallback.ThemeMode, "TempFallback keeps readable portable profile settings");
                loadedFallback.ThemeMode = 1;
                Check(fallbackStore.Save(loadedFallback), "TempFallback copy clears ReadOnly so subsequent Save succeeds");
                Check((File.GetAttributes(origProfilePath) & FileAttributes.ReadOnly) != 0,
                    "Original portable profile remains ReadOnly");
            }
            finally
            {
                try { File.SetAttributes(origProfilePath, FileAttributes.Normal); } catch { }
            }

            // UI-04 / A-04: AppSession.HistoryCleared fires even when RecentFiles was empty; RecordRecentFile doesn't fire SettingsChanged.
            using var session = new AppSession(new InMemoryRegistryBackend());
            var settingsChangedHits = 0;
            var historyClearedHits = 0;
            session.SettingsChanged += (_, _) => settingsChangedHits++;
            session.HistoryCleared += (_, _) => historyClearedHits++;
            var rem = session.Settings.Clone();
            rem.RememberRecentFiles = true;
            Check(session.PersistSettings(rem), "Enable RememberRecentFiles");
            settingsChangedHits = 0;
            Check(session.RecordRecentFile(@"C:\test.zip"), "RecordRecentFile succeeds");
            Equal(0, settingsChangedHits, "RecordRecentFile does not trigger full SettingsChanged/ApplyResources");
            Check(session.ClearRecentFiles(), "ClearRecentFiles succeeds");
            Equal(1, historyClearedHits, "ClearRecentFiles fires HistoryCleared");
            Check(session.ClearRecentFiles(), "ClearRecentFiles succeeds when already empty");
            Equal(2, historyClearedHits, "ClearRecentFiles fires HistoryCleared even when persisted history was already empty");

            // F-05: High Contrast foreground keys match HighlightTextColor.
            EnsureWpfApplication();
            var prevVariant = HelloZip.Services.ThemeService.CurrentVariant;
            try
            {
                HelloZip.Services.ThemeService.ApplyVariant(Application.Current.Resources, HelloZip.Services.ThemeVariant.HighContrast);
                Equal(SystemColors.HighlightTextColor,
                    ((SolidColorBrush)Application.Current.Resources["MenuHighlightForegroundBrush"]).Color,
                    "HighContrast MenuHighlightForegroundBrush uses HighlightTextColor");
                Equal(SystemColors.HighlightTextColor,
                    ((SolidColorBrush)Application.Current.Resources["ListItemSelectedForegroundBrush"]).Color,
                    "HighContrast ListItemSelectedForegroundBrush uses HighlightTextColor");
            }
            finally
            {
                HelloZip.Services.ThemeService.ApplyVariant(Application.Current.Resources, prevVariant);
            }

            // P2-5: PreloadStartupDirectory fast path completing with Failed within budget must not double-enumerate.
            var prevCtx = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            using var preloadSession = new AppSession(new InMemoryRegistryBackend());
            var preloadWindow = new MainWindow(preloadSession, AppOptions.Parse([]), new FakeArchiveEngine());
            try
            {
                preloadWindow.TestUiMode = true;
                var preloadErrors = new List<(string Message, string Title)>();
                preloadWindow.ErrorNoticeSink = (m, t) => preloadErrors.Add((m, t));
                var preloadService = new ImmediateStatusFileSystemListService(FileSystemListStatus.Failed, "simulated-denied");
                preloadWindow.FileSystemList = preloadService;
                preloadWindow.PreloadStartupDirectory(waitMilliseconds: 250);
                Equal(1, preloadService.RequestCount, "PreloadStartupDirectory must not re-enumerate after non-Success fast result");
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Equal(1, preloadErrors.Count, "PreloadStartupDirectory queues one error notice for non-Success fast result");
            }
            finally
            {
                preloadWindow.Close();
                SynchronizationContext.SetSynchronizationContext(prevCtx);
            }
        }
        finally
        {
            StagingDirectoryScope.TryDeleteRecursive(tempRoot);
        }
    }

    private sealed class ImmediateStatusFileSystemListService(FileSystemListStatus status, string? errorMessage) : FileSystemListService
    {
        private int _requestCount;
        public int RequestCount => Volatile.Read(ref _requestCount);

        public override Task<FileSystemListResult> EnumerateAsync(
            string path,
            FileSystemListOptions options,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            return Task.FromResult(new FileSystemListResult(status, path, [], errorMessage));
        }
    }
}
