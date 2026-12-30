using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HelloZip.Core.Settings;
using HelloZip.Core.Diagnostics;
using HelloZip.Core.Storage;
using HelloZip.Core.Utilities;
using HelloZip.Core.Worker;
using Microsoft.Win32.SafeHandles;

namespace HelloZip.Core.Tests;

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = [];
    private static bool _currentTestFailed;
    private static readonly List<string> _currentEvidence = new();
    private static readonly List<string> _cleanupFailures = new();
    private static HashSet<string> _preexistingTempEntries = new(StringComparer.OrdinalIgnoreCase);
    private static bool _helloZipExisted;
    private static bool _helloZipTarExisted;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (FuzzMode.IsRequested(args))
            return FuzzMode.Run(args);
        BeginRun();
        Run(nameof(ZipEncodingCatalogContracts), ZipEncodingCatalogContracts);
        Run(nameof(SettingsDefaultsAndRoundtrip), SettingsDefaultsAndRoundtrip);
        Run(nameof(SettingsPreviousValues), SettingsPreviousValues);
        Run(nameof(FileRegistryBackendPersists), FileRegistryBackendPersists);
        Run(nameof(FileRegistryBackendSurvivesCorruptProfile), FileRegistryBackendSurvivesCorruptProfile);
        Run(nameof(ProfileBomEncodingAndMalformedVariants), ProfileBomEncodingAndMalformedVariants);
        Run(nameof(ProfileEncodingDuplicatesAndPostLoadSaveFailures), ProfileEncodingDuplicatesAndPostLoadSaveFailures);
        Run(nameof(PasswordBookRoundtrip), PasswordBookRoundtrip);
        Run(nameof(PasswordSpecialCharacterMatrix), PasswordSpecialCharacterMatrix);
        Run(nameof(PasswordBookFailClosedAndProtocolZeroing), PasswordBookFailClosedAndProtocolZeroing);
        Run(nameof(SmartExtractPolicyMatrix), SmartExtractPolicyMatrix);
        Run(nameof(ArchiveTypesAndSplitter), ArchiveTypesAndSplitter);
        Run(nameof(FileSizeFormatting), FileSizeFormatting);
        Run(nameof(CompressionEstimateHeuristic), CompressionEstimateHeuristic);
        Run(nameof(HashVectors), HashVectors);
        Run(nameof(ExtendedSettingsRoundtrip), ExtendedSettingsRoundtrip);
        Run(nameof(FileSplitterRoundtrip), FileSplitterRoundtrip);
        Run(nameof(FileSplitterSafety), FileSplitterSafety);
        Run(nameof(Blake3ExtendedOutput), Blake3ExtendedOutput);
        Run(nameof(FileHasherMultiHashSinglePass), FileHasherMultiHashSinglePass);
        Run(nameof(Blake3StreamingBoundaries), Blake3StreamingBoundaries);
        Run(nameof(CrcSlicingMatchesBitwise), CrcSlicingMatchesBitwise);
        Run(nameof(SfxBuilderValidation), SfxBuilderValidation);
        Run(nameof(CommandLineHelperQuoting), CommandLineHelperQuoting);
        Run(nameof(ReswLocalizationFallback), ReswLocalizationFallback);
        Run(nameof(ZoneIdHelperRoundtrip), ZoneIdHelperRoundtrip);
        Run(nameof(ZoneIdReadOnlyPropagation), ZoneIdReadOnlyPropagation);
        Run(nameof(HashCancellation), HashCancellation);
        Run(nameof(HashFinalProgressCancellation), HashFinalProgressCancellation);
        Run(nameof(ZoneIdMissingStreamClassification), ZoneIdMissingStreamClassification);
        Run(nameof(FileTreeCopierTagInfoFallback), FileTreeCopierTagInfoFallback);
        Run(nameof(FileRegistryBackendMergesConcurrentWriters), FileRegistryBackendMergesConcurrentWriters);
        Run(nameof(DiagnosticsRedactionVariants), DiagnosticsRedactionVariants);
        Run(nameof(SettingsColumnOrderRoundtrip), SettingsColumnOrderRoundtrip);
        Run(nameof(SettingsStoreBaselineSelectiveSave), SettingsStoreBaselineSelectiveSave);
        Run(nameof(CredentialPathPhraseExclusion), CredentialPathPhraseExclusion);
        Run(nameof(DiagnosticsUserProfileRedaction), DiagnosticsUserProfileRedaction);
        Run(nameof(FileTreeCopierFatRollbackFallback), FileTreeCopierFatRollbackFallback);
        Run(nameof(SettingsLegacyFallback), SettingsLegacyFallback);
        Run(nameof(ExplorerMenuLegacyMaskMapping), ExplorerMenuLegacyMaskMapping);
        Run(nameof(FileRegistryBackendFailsClosed), FileRegistryBackendFailsClosed);
        Run(nameof(FileRegistryBackendPreservesBadEntries), FileRegistryBackendPreservesBadEntries);
        Run(nameof(FileSplitterVolumeValidation), FileSplitterVolumeValidation);
        Run(nameof(FileSplitterTransactionalSafety), FileSplitterTransactionalSafety);
        Run(nameof(SfxBuilderStrictValidation), SfxBuilderStrictValidation);
        Run(nameof(PathSafetyAndTreeCopy), PathSafetyAndTreeCopy);
        Run(nameof(CoreAbiContracts), CoreAbiContracts);
        Run(nameof(ZoneIdHelperLongPath), ZoneIdHelperLongPath);
        Run(nameof(ArchiveOptionBuilderRejectsSeparators), ArchiveOptionBuilderRejectsSeparators);
        Run(nameof(DeleteSourceToRecycleBinDefaults), DeleteSourceToRecycleBinDefaults);
        Run(nameof(ZoneIdPropagatorPerFileAndThreaded), ZoneIdPropagatorPerFileAndThreaded);
        Run(nameof(ArchiveOptionBuilderValidation), ArchiveOptionBuilderValidation);
        Run(nameof(SmartExtractPolicySafeDestinations), SmartExtractPolicySafeDestinations);
        Run(nameof(FileTreeCopierDestinationOwnership), FileTreeCopierDestinationOwnership);
        Run(nameof(FileTreeCopierJunctionAndRollback), FileTreeCopierJunctionAndRollback);
        Run(nameof(FileTreeCopierSubstAndUncRoots), FileTreeCopierSubstAndUncRoots);
        Run(nameof(SfxBuilderOverwriteExistingSafety), SfxBuilderOverwriteExistingSafety);
        Run(nameof(TarWrapSafeTempParent), TarWrapSafeTempParent);
        Run(nameof(AuditReport1CoreRegressions), AuditReport1CoreRegressions);
        Run(nameof(FollowupCoreRegressions), FollowupCoreRegressions);
        Run(nameof(Round5CoreHardening), Round5CoreHardening);
        Run(nameof(FormatTablesConsistency), FormatTablesConsistency);
        Run(nameof(NativeLimitsConsistency), NativeLimitsConsistency);
        Run(nameof(ExtractPolicyLimitsConsistency), ExtractPolicyLimitsConsistency);
        Run(nameof(ErrorSemanticsAndRegistryResults), ErrorSemanticsAndRegistryResults);
        Run(nameof(DiagnosticsReportRedactsAndPins), DiagnosticsReportRedactsAndPins);
        Run(nameof(CoreTextLanguageSwitch), CoreTextLanguageSwitch);
        Run(nameof(SettingsExchangeCoverageContract), SettingsExchangeCoverageContract);
        Run(nameof(WorkerStderrBufferRollingTail), WorkerStderrBufferRollingTail);
        Run(nameof(SolidBlockSizeDefaultsAndOverride), SolidBlockSizeDefaultsAndOverride);
        CompleteRun();
        Console.WriteLine($"Result: {_passed} passed, {Failures.Count} failed");
        if (Failures.Count == 0)
            return 0;
        foreach (var failure in Failures)
            Console.WriteLine("  " + failure);
        return 1;
    }

    private static void BeginRun()
    {
        var tempRoot = Path.GetTempPath();
        _preexistingTempEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(tempRoot))
            {
                var name = Path.GetFileName(entry);
                if (name.StartsWith("HelloZip", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("hz-", StringComparison.OrdinalIgnoreCase))
                    _preexistingTempEntries.Add(Path.GetFullPath(entry).TrimEnd(Path.DirectorySeparatorChar));
            }
        }
        catch
        {
            // Best-effort pre-existing temp snapshot.
        }
        _helloZipExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip"));
        _helloZipTarExisted = Directory.Exists(Path.Combine(tempRoot, "HelloZip", "Tar"));
    }

    private static void CompleteRun()
    {
        if (_cleanupFailures.Count > 0 || Failures.Count > 0)
        {
            foreach (var path in _cleanupFailures)
                Failures.Add("temp cleanup failed: " + path);
            return;
        }
        var tempRoot = Path.GetTempPath();
        var safeTarRoot = Path.Combine(tempRoot, "HelloZip", "Tar");
        var helloZipRoot = Path.Combine(tempRoot, "HelloZip");
        if (!_helloZipTarExisted && Directory.Exists(safeTarRoot) && !Directory.EnumerateFileSystemEntries(safeTarRoot).Any())
        {
            try { Directory.Delete(safeTarRoot); }
            catch { Failures.Add("temp cleanup failed: " + safeTarRoot); }
        }
        if (!_helloZipExisted && Directory.Exists(helloZipRoot) && !Directory.EnumerateFileSystemEntries(helloZipRoot).Any())
        {
            try { Directory.Delete(helloZipRoot); }
            catch { Failures.Add("temp cleanup failed: " + helloZipRoot); }
        }
        foreach (var path in _cleanupFailures)
            Failures.Add("temp cleanup failed: " + path);
    }

    private static bool MarkFailed()
    {
        _currentTestFailed = true;
        return true;
    }

    private static void Run(string name, Action body)
    {
        _currentTestFailed = false;
        _currentEvidence.Clear();
        try
        {
            body();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception exception) when (MarkFailed())
        {
            Failures.Add($"{name}: {exception.Message}");
            Console.WriteLine($"FAIL  {name}: {exception.Message}");
            foreach (var path in _currentEvidence)
                Console.WriteLine($"EVIDENCE_DIR={path}");
        }
        finally
        {
            _currentEvidence.Clear();
            _currentTestFailed = false;
        }
    }

    private static void RecordCleanupFailure(string path)
    {
        _cleanupFailures.Add(path);
        Console.WriteLine($"TEMP_CLEANUP_FAILED {path}");
    }

    private static string AsExtended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        return @"\\?\" + path;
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

    private static bool TryDeleteTree(string path)
    {
        try
        {
            var extended = AsExtended(Path.GetFullPath(path));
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

    private static void CleanupRoot(string path)
    {
        if (_currentTestFailed)
        {
            _currentEvidence.Add(path);
            return;
        }
        if (!TryDeleteTree(path))
        {
            RecordCleanupFailure(path);
            return;
        }
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent))
            return;
        var normalizedParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        var parentName = Path.GetFileName(normalizedParent);
        var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.Equals(Path.GetDirectoryName(normalizedParent), tempRoot, StringComparison.OrdinalIgnoreCase))
            return;
        if (!parentName.StartsWith("HelloZip.Core.Tests", StringComparison.OrdinalIgnoreCase))
            return;
        if (_preexistingTempEntries.Contains(normalizedParent))
            return;
        try
        {
            if (Directory.Exists(normalizedParent) && !Directory.EnumerateFileSystemEntries(normalizedParent).Any())
                Directory.Delete(normalizedParent);
        }
        catch
        {
            RecordCleanupFailure(normalizedParent);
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
            throw new Exception($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    private static void ZipEncodingCatalogContracts()
    {
        Equal(8, ZipEncodingCatalog.Entries.Count, "eight ZIP encoding entries including auto");
        Equal("auto", ZipEncodingCatalog.CanonicalName(0), "auto canonical name");
        foreach (var (alias, expected) in new (string, uint)[]
                 {
                     ("auto", 0), ("default", 0), ("0", 0), ("utf-8", 65001), ("utf8", 65001), ("65001", 65001),
                     ("gbk", 936), ("GB2312", 936), ("cp936", 936), ("936", 936),
                     ("shift-jis", 932), ("shift_jis", 932), ("sjis", 932), ("cp932", 932), ("932", 932),
                     ("big5", 950), ("cp950", 950), ("950", 950), ("euc-kr", 949), ("euckr", 949), ("cp949", 949), ("949", 949),
                     ("cp437", 437), ("ibm437", 437), ("oem", 437), ("437", 437),
                     ("windows-1252", 1252), ("cp1252", 1252), ("1252", 1252),
                     ("  GBK  ", 936),
                 })
        {
            Check(ZipEncodingCatalog.TryParse(alias, out var parsed), $"alias '{alias}' should parse");
            Equal(expected, parsed, $"alias '{alias}' maps to expected code page");
        }
        foreach (var invalid in new[] { null, "", "   ", "foo", "1250", "65000", "-1", "+936", "936abc", "0x3A8", "99999" })
        {
            Check(!ZipEncodingCatalog.TryParse(invalid, out _), $"invalid encoding '{invalid ?? "<null>"}' must be rejected");
        }
        Check(ZipEncodingCatalog.IsSupported(0) && ZipEncodingCatalog.IsSupported(936) && ZipEncodingCatalog.IsSupported(1252),
            "supported code pages include auto and catalog entries");
        Check(!ZipEncodingCatalog.IsSupported(1250) && !ZipEncodingCatalog.IsSupported(65000) && !ZipEncodingCatalog.IsSupported(12345),
            "out-of-table code pages are unsupported");
        var nativeSource = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "src", "HelloZip.Engine", "src", "engine_open.cpp"));
        foreach (var cp in ZipEncodingCatalog.Entries.Where(e => e.CodePage != 0).Select(e => e.CodePage))
            Check(nativeSource.Contains($"case {cp}:", StringComparison.Ordinal),
                $"native whitelist must contain code page {cp}");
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
        throw new Exception("Repository root not found");
    }

    private static void SettingsDefaultsAndRoundtrip()
    {
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var defaults = store.Load();
        Equal("Segoe UI", defaults.FontFamily, "default font");
        Equal(100u, defaults.FontSizeTenths, "default font size");
        Equal(1u, defaults.FileSizeUnit, "default size unit (KB)");
        Equal(HelloZipDefaults.DefaultContextMenuMask, defaults.ContextMenuMask, "default context mask");
        Equal(0u, defaults.SmartExtractSingleMode, "default single mode");
        Equal(1u, defaults.SmartExtractMultiMode, "default multi mode");
        Check(!defaults.SmartExtractGroupIntoFolder, "group default off");
        Check(!defaults.CompressSingleArchive, "compress single default off");
        Check(defaults.DeleteSourceToRecycleBin, "delete source to recycle bin default on (recoverable historical behavior)");

        var custom = new HelloZipSettings
        {
            FontFamily = "Segoe UI Semibold",
            FontSizeTenths = 145,
            FileSizeUnit = 2,
            ContextMenuMask = 0x15555,
            SmartExtractSingleMode = 1,
            SmartExtractMultiMode = 2,
            SmartExtractLastFolder = @"C:\提取\目标目录",
            SmartExtractGroupIntoFolder = true,
            CompressSingleArchive = true,
            DeleteSourceToRecycleBin = true,
        };
        Check(store.Save(custom), "settings save");
        var loaded = store.Load();
        Equal(custom.FontFamily, loaded.FontFamily, "font family");
        Equal(custom.FontSizeTenths, loaded.FontSizeTenths, "font size");
        Equal(custom.FileSizeUnit, loaded.FileSizeUnit, "size unit");
        Equal(custom.ContextMenuMask, loaded.ContextMenuMask, "mask");
        Equal(custom.SmartExtractSingleMode, loaded.SmartExtractSingleMode, "single mode");
        Equal(custom.SmartExtractMultiMode, loaded.SmartExtractMultiMode, "multi mode");
        Equal(custom.SmartExtractLastFolder, loaded.SmartExtractLastFolder, "last folder");
        Equal(true, loaded.SmartExtractGroupIntoFolder, "group");
        Equal(true, loaded.CompressSingleArchive, "compress single");
        Equal(true, loaded.DeleteSourceToRecycleBin, "delete source to recycle bin");
    }

    private static void SettingsPreviousValues()
    {
        var backend = new InMemoryRegistryBackend();
        backend.SetString("Software\\HelloZip\\FontSettings", "Family", "  Segoe UI Semibold  ");
        backend.SetDWord("Software\\HelloZip\\FontSettings", "SizeTenths", 110);
        backend.SetDWord("Software\\HelloZip\\FM", "FileSizeUnit", 1);
        backend.SetDWord("Software\\HelloZip\\FM", "XamlContextMenuMask", 247678);
        backend.SetDWord("Software\\HelloZip\\Options", "SmartExtractSingleMode", 0);
        backend.SetDWord("Software\\HelloZip\\Options", "SmartExtractMultiMode", 1);
        backend.SetDWord("Software\\HelloZip\\Options", "CompressSingleArchive", 0);
        var store = new SettingsStore(backend);
        var loaded = store.Load();
        Equal("Segoe UI Semibold", loaded.FontFamily, "previous-format font family");
        Equal(110u, loaded.FontSizeTenths, "previous-format font size");
        Equal(1u, loaded.FileSizeUnit, "previous-format size unit");
        Equal(247678u, loaded.ContextMenuMask, "previous-format mask");
        Equal(0u, loaded.SmartExtractSingleMode, "previous-format single mode");
        Equal(1u, loaded.SmartExtractMultiMode, "previous-format multi mode");

        backend.SetString("Software\\HelloZip\\FontSettings", "Family", "@bad,font");
        backend.SetDWord("Software\\HelloZip\\FontSettings", "SizeTenths", 9999);
        backend.SetDWord("Software\\HelloZip\\FM", "FileSizeUnit", 99);
        backend.SetDWord("Software\\HelloZip\\Options", "SmartExtractMultiMode", 99);
        var normalized = store.Load();
        Equal("Segoe UI", normalized.FontFamily, "invalid family normalized");
        Equal(100u, normalized.FontSizeTenths, "invalid size normalized");
        Equal(1u, normalized.FileSizeUnit, "invalid unit normalized");
        Equal(1u, normalized.SmartExtractMultiMode, "invalid multi normalized");
    }

    private static void FileRegistryBackendPersists()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "profile.json");
            var first = new FileRegistryBackend(path);
            var store = new SettingsStore(first);
            Check(store.Save(new HelloZipSettings { FontFamily = "Cascadia Mono", FontSizeTenths = 125, FileSizeUnit = 3 }), "file backend save");
            var second = new FileRegistryBackend(path);
            var loaded = new SettingsStore(second).Load();
            Equal("Cascadia Mono", loaded.FontFamily, "file backend family");
            Equal(125u, loaded.FontSizeTenths, "file backend font size");
            Equal(3u, loaded.FileSizeUnit, "file backend unit");
            Check(File.ReadAllText(path).Contains("Cascadia Mono", StringComparison.Ordinal), "profile json content");
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void FileRegistryBackendSurvivesCorruptProfile()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "corrupt.json");
            File.WriteAllText(path, """
                {
                  "Software\\HelloZip\\FontSettings\\Family": null,
                  "Software\\HelloZip\\FontSettings\\SizeTenths": { "Kind": "DWord", "Value": null },
                  "Software\\HelloZip\\FM\\FileSizeUnit": { "Kind": "Bogus", "Value": "2" },
                  "Software\\HelloZip\\Options\\ExtractOnOpen": { "Kind": "DWord", "Value": "1" },
                  "Software\\HelloZip\\Options\\SmartExtractSingleMode": { "Kind": "DWord", "Value": 2 }
                }
                """, Encoding.UTF8);
            var partialBackend = new FileRegistryBackend(path);
            Check(!partialBackend.LoadFailed, "individually bad entries do not mark the whole profile as failed");
            var loaded = new SettingsStore(partialBackend).Load();
            Equal("Segoe UI", loaded.FontFamily, "null entry falls back to default");
            Equal(100u, loaded.FontSizeTenths, "null DWORD value falls back to default");
            Equal(1u, loaded.FileSizeUnit, "unknown kind ignored");
            Check(loaded.ExtractOnOpen, "valid DWORD survives alongside corrupt entries");
            Equal(0u, loaded.SmartExtractSingleMode, "non-string DWORD value ignored");
            Check(partialBackend.SetString("Software\\HelloZip\\Options", "ViewerPath", @"C:\Tools\view.exe"),
                "valid entries remain writable alongside corrupt entries");
            Check(partialBackend.SetDWord("Software\\HelloZip\\Options", "ExtractOnOpen", 0),
                "SetDWord succeeds alongside corrupt entries");
            Equal(@"C:\Tools\view.exe", partialBackend.GetString("Software\\HelloZip\\Options", "ViewerPath"),
                "partial profile write roundtrip");

            foreach (var content in new[] { "null", "[]", "{ not-json", "\"text\"" })
            {
                var broken = Path.Combine(root, "broken-" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllText(broken, content, Encoding.UTF8);
                var backend = new FileRegistryBackend(broken);
                Check(backend.GetString("Software\\HelloZip\\FontSettings", "Family") is null, "broken profile defaults to empty");
                Check(backend.LoadFailed, "whole-profile damage is reported through LoadFailed");
            }

            // Saving into a path that cannot be replaced (an existing directory) must fail
            // without poisoning the in-memory view.
            var unwritable = Path.Combine(root, "directory-as-profile");
            Directory.CreateDirectory(unwritable);
            var failing = new FileRegistryBackend(unwritable);
            Check(!failing.SetString("Software\\HelloZip\\FontSettings", "Family", "Cascadia Mono"), "persist failure reported");
            Check(failing.GetString("Software\\HelloZip\\FontSettings", "Family") is null, "failed persist leaves memory unchanged");
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void ProfileBomEncodingAndMalformedVariants()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string json =
                """{"Software\\HelloZip\\FontSettings\\Family":{"Kind":"String","Value":"Cascadia Mono"}}""";
            var encodings = new (string Name, byte[] Bytes)[]
            {
                ("utf8-bom", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(json)]),
                ("utf16le-bom", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(json)]),
                ("utf16be-bom", [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(json)]),
                ("utf32le-bom", [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes(json)]),
                ("utf32be-bom",
                    [.. new UTF32Encoding(bigEndian: true, byteOrderMark: true).GetPreamble(),
                     .. new UTF32Encoding(bigEndian: true, byteOrderMark: true).GetBytes(json)]),
            };
            foreach (var (name, bytes) in encodings)
            {
                var path = Path.Combine(root, name + ".json");
                File.WriteAllBytes(path, bytes);
                var backend = new FileRegistryBackend(path);
                Check(!backend.LoadFailed, $"{name}: valid profile with BOM must load");
                Equal("Cascadia Mono", backend.GetString("Software\\HelloZip\\FontSettings", "Family"),
                    $"{name}: BOM profile value");
                Check(backend.SetString("Software\\HelloZip\\FontSettings", "Family", "Segoe UI"),
                    $"{name}: BOM profile remains writable");
                var reread = new FileRegistryBackend(path);
                Check(!reread.LoadFailed, $"{name}: rewritten profile loads");
                Equal("Segoe UI", reread.GetString("Software\\HelloZip\\FontSettings", "Family"),
                    $"{name}: rewritten value roundtrips");
                var rewritten = File.ReadAllBytes(path);
                Check(!(name.StartsWith("utf16", StringComparison.Ordinal) && rewritten is [0xFF, 0xFE, ..]) &&
                      !(name.StartsWith("utf16be", StringComparison.Ordinal) && rewritten is [0xFE, 0xFF, ..]),
                    $"{name}: rewriting converts the profile to UTF-8 without a UTF-16 BOM");
            }

            // PR-07: profile.json has an explicit byte cap. At the limit the file still loads;
            // one byte over fails closed, refuses writes and leaves the original bytes untouched.
            var atLimit = new byte[FileRegistryBackend.MaxProfileBytes];
            var jsonBytes = Encoding.UTF8.GetBytes(json);
            Array.Fill(atLimit, (byte)' ');
            jsonBytes.CopyTo(atLimit, 0);
            var atLimitPath = Path.Combine(root, "at-limit.json");
            File.WriteAllBytes(atLimitPath, atLimit);
            var atLimitBackend = new FileRegistryBackend(atLimitPath);
            Check(!atLimitBackend.LoadFailed, "profile exactly at the 8 MiB limit must load");
            Equal("Cascadia Mono", atLimitBackend.GetString("Software\\HelloZip\\FontSettings", "Family"),
                "profile at the limit keeps its values");

            var oversized = new byte[FileRegistryBackend.MaxProfileBytes + 1];
            Array.Fill(oversized, (byte)' ');
            jsonBytes.CopyTo(oversized, 0);
            var oversizedPath = Path.Combine(root, "oversized.json");
            File.WriteAllBytes(oversizedPath, oversized);
            var oversizedBackend = new FileRegistryBackend(oversizedPath);
            Check(oversizedBackend.LoadFailed, "profile over 8 MiB must fail closed");
            Check(!oversizedBackend.SetString("Software\\HelloZip\\FontSettings", "Family", "ShouldNotWrite"),
                "oversized profile must refuse writes");
            Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(oversized)),
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(oversizedPath))),
                "oversized profile bytes must stay untouched");

            var malformed = new (string Name, byte[] Bytes)[]
            {
                ("invalid-utf8", [0x7B, 0xFF, 0xFE, 0x00, 0x7D]),
                ("whitespace-only", Encoding.UTF8.GetBytes(" \r\n\t ")),
                ("bom-only", [0xEF, 0xBB, 0xBF]),
                ("nul-only", [0x00, 0x00, 0x00]),
                ("deep-nesting", Encoding.UTF8.GetBytes("{\"a\":" + new string('[', 70) + new string(']', 70) + "}")),
                ("trailing-garbage", Encoding.UTF8.GetBytes(json + " trailing")),
                ("trailing-comma", Encoding.UTF8.GetBytes("""{"a":1,}""")),
                ("comment", Encoding.UTF8.GetBytes("""{/* comment */"a":1}""")),
                ("truncated", Encoding.UTF8.GetBytes("""{"Software\\HelloZip\\FontSettings""")),
                ("large-malformed", Encoding.UTF8.GetBytes("{" + new string(' ', 1_000_000) + "not-json")),
            };
            foreach (var (name, bytes) in malformed)
            {
                var path = Path.Combine(root, name + ".json");
                File.WriteAllBytes(path, bytes);
                var backend = new FileRegistryBackend(path);
                Check(backend.LoadFailed, $"{name}: malformed profile must fail closed");
                Check(!backend.SetString("Software\\HelloZip\\FontSettings", "Family", "ShouldNotWrite"),
                    $"{name}: failed-closed profile must refuse writes");
                Equal(Convert.ToHexString(bytes), Convert.ToHexString(File.ReadAllBytes(path)),
                    $"{name}: original bytes must stay untouched");
            }
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void ProfileEncodingDuplicatesAndPostLoadSaveFailures()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.S05", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // ---- Multi-encoding roundtrip: changing one setting through SettingsStore keeps every other value.
            const string multiKeyJson = """
                {
                  "Software\\HelloZip\\FontSettings\\Family": { "Kind": "String", "Value": "Cascadia Mono" },
                  "Software\\HelloZip\\FontSettings\\SizeTenths": { "Kind": "DWord", "Value": "130" },
                  "Software\\HelloZip\\FM\\ShowRealFileIcons": { "Kind": "DWord", "Value": "0" },
                  "Software\\HelloZip\\Options\\ExtractOnOpen": { "Kind": "DWord", "Value": "1" },
                  "Software\\HelloZip\\Options\\ViewerPath": { "Kind": "String", "Value": "C:\\Tools\\view.exe" },
                  "Software\\HelloZip\\Options\\Language": { "Kind": "String", "Value": "en" }
                }
                """;
            var encodings = new (string Name, byte[] Bytes)[]
            {
                ("utf8", Encoding.UTF8.GetBytes(multiKeyJson)),
                ("utf8-bom", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(multiKeyJson)]),
                ("utf16le-bom", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(multiKeyJson)]),
                ("utf16be-bom", [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(multiKeyJson)]),
                ("utf32le-bom", [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes(multiKeyJson)]),
                ("utf32be-bom",
                    [.. new UTF32Encoding(bigEndian: true, byteOrderMark: true).GetPreamble(),
                     .. new UTF32Encoding(bigEndian: true, byteOrderMark: true).GetBytes(multiKeyJson)]),
            };
            foreach (var (name, bytes) in encodings)
            {
                var path = Path.Combine(root, "multi-" + name + ".json");
                File.WriteAllBytes(path, bytes);
                var store = new SettingsStore(new FileRegistryBackend(path));
                var settings = store.Load();
                Equal("Cascadia Mono", settings.FontFamily, $"{name}: initial family");
                Equal(130u, settings.FontSizeTenths, $"{name}: initial size");
                Equal(@"C:\Tools\view.exe", settings.ViewerPath, $"{name}: initial viewer");
                Equal("en", settings.Language, $"{name}: initial language");
                Check(!settings.ShowRealFileIcons && settings.ExtractOnOpen, $"{name}: initial flags");

                settings.FontFamily = "Segoe UI";
                var save = store.SaveDetailed(settings);
                Check(save.Succeeded, $"{name}: saving one changed field succeeds ({save.Status}: {save.ErrorMessage})");
                var rewritten = File.ReadAllBytes(path);
                var hasBom = rewritten.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ||
                             rewritten.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }) ||
                             rewritten.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }) ||
                             rewritten.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF });
                Check(!hasBom, $"{name}: rewritten profile is UTF-8 without BOM");

                var reload = new SettingsStore(new FileRegistryBackend(path)).Load();
                Equal("Segoe UI", reload.FontFamily, $"{name}: changed family roundtrips");
                Equal(130u, reload.FontSizeTenths, $"{name}: other value size preserved");
                Equal(@"C:\Tools\view.exe", reload.ViewerPath, $"{name}: other value viewer preserved");
                Equal("en", reload.Language, $"{name}: other value language preserved");
                Check(!reload.ShowRealFileIcons && reload.ExtractOnOpen, $"{name}: other flags preserved");
            }

            // ---- Duplicate keys: later valid occurrence wins; an earlier valid entry beats a later bad duplicate.
            var duplicatePath = Path.Combine(root, "duplicates.json");
            File.WriteAllText(duplicatePath, """
                {
                  "Software\\HelloZip\\Options\\ExtractOnOpen": { "Kind": "DWord", "Value": "0" },
                  "Software\\HelloZip\\FontSettings\\Family": { "Kind": "String", "Value": "Segoe UI" },
                  "Software\\HelloZip\\Options\\ViewerPath": { "Kind": "String", "Value": "C:\\first.exe" },
                  "Software\\HelloZip\\Options\\ExtractOnOpen": { "Kind": "DWord", "Value": "1" },
                  "Software\\HelloZip\\Options\\ViewerPath": null,
                  "Software\\HelloZip\\Options\\Language": { "Kind": "String", "Value": "en" }
                }
                """, Encoding.UTF8);
            var duplicateBackend = new FileRegistryBackend(duplicatePath);
            Check(!duplicateBackend.LoadFailed, "duplicate-key profile loads");
            var duplicateStore = new SettingsStore(duplicateBackend);
            var duplicateSettings = duplicateStore.Load();
            Check(duplicateSettings.ExtractOnOpen, "later valid duplicate wins");
            Equal(@"C:\first.exe", duplicateSettings.ViewerPath, "earlier valid entry wins over later bad duplicate");
            Equal("Segoe UI", duplicateSettings.FontFamily, "non-duplicate family loads");
            Equal("en", duplicateSettings.Language, "non-duplicate language loads");
            duplicateSettings.FontFamily = "Consolas";
            var duplicateSave = duplicateStore.SaveDetailed(duplicateSettings);
            Check(duplicateSave.Succeeded, "duplicate-key profile actual write succeeds");
            using (var doc = JsonDocument.Parse(File.ReadAllText(duplicatePath)))
            {
                var names = doc.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
                Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    "rewritten duplicate-key profile contains no duplicate property names");
            }
            var duplicateReload = new SettingsStore(new FileRegistryBackend(duplicatePath)).Load();
            Check(duplicateReload.ExtractOnOpen, "later valid duplicate preserved after write");
            Equal(@"C:\first.exe", duplicateReload.ViewerPath, "valid-over-bad duplicate preserved after write");
            Equal("Consolas", duplicateReload.FontFamily, "changed value persisted");
            Equal("en", duplicateReload.Language, "other setting preserved after write");

            // ---- Loaded normally, then the file grows over 8 MiB before save: explicit error, bytes untouched, new instance recovers.
            var oversizedPath = Path.Combine(root, "post-load-oversized.json");
            var initialStore = new SettingsStore(new FileRegistryBackend(oversizedPath));
            var initialSettings = SettingsStore.Normalize(new HelloZipSettings
            {
                FontFamily = "Cascadia Mono",
                FontSizeTenths = 130,
                ViewerPath = @"C:\Tools\view.exe",
                Language = "en",
            });
            Check(initialStore.SaveDetailed(initialSettings).Succeeded, "initial profile save succeeds");
            var originalProfileBytes = File.ReadAllBytes(oversizedPath);
            var oversizedBackend = new FileRegistryBackend(oversizedPath);
            var oversizedStore = new SettingsStore(oversizedBackend);
            var oversizedSettings = oversizedStore.Load();
            Equal("Cascadia Mono", oversizedSettings.FontFamily, "post-load profile loads normally before corruption");
            oversizedSettings.FontFamily = "Consolas";
            var oversizedBytes = new byte[FileRegistryBackend.MaxProfileBytes + 1];
            Array.Fill(oversizedBytes, (byte)' ');
            Encoding.UTF8.GetBytes("{\"Software\\\\HelloZip\\\\Options\\\\ViewerPath\":{\"Kind\":\"String\",\"Value\":\"C:\\\\x\"}}")
                .CopyTo(oversizedBytes, 0);
            File.WriteAllBytes(oversizedPath, oversizedBytes);
            var oversizedSave = oversizedStore.SaveDetailed(oversizedSettings);
            Check(!oversizedSave.Succeeded, "save after the file grew over 8 MiB must fail");
            Equal(RegistryOperationStatus.ReadOnly, oversizedSave.Status, "oversized save reports read-only protection");
            Check(!string.IsNullOrWhiteSpace(oversizedSave.ErrorMessage), "oversized save provides an explicit error");
            Check(oversizedBackend.LoadFailed && !string.IsNullOrWhiteSpace(oversizedBackend.LoadFailureReason),
                "oversized pre-save reload enters explicit load-failed state");
            Check(File.ReadAllBytes(oversizedPath).SequenceEqual(oversizedBytes),
                "oversized profile original bytes are preserved after failed save");
            Check(!Directory.EnumerateFiles(root, Path.GetFileName(oversizedPath) + ".*.tmp").Any(),
                "oversized save leaves no temp file");
            File.WriteAllBytes(oversizedPath, originalProfileBytes);
            var recoveredStore = new SettingsStore(new FileRegistryBackend(oversizedPath));
            var recoveredSettings = recoveredStore.Load();
            Equal("Cascadia Mono", recoveredSettings.FontFamily, "restored profile loads original value");
            Equal("en", recoveredSettings.Language, "restored profile keeps other values");
            recoveredSettings.Language = "zh-Hans";
            Check(recoveredStore.SaveDetailed(recoveredSettings).Succeeded, "new instance writes after profile restoration");
            var recoveredReload = new SettingsStore(new FileRegistryBackend(oversizedPath)).Load();
            Equal("zh-Hans", recoveredReload.Language, "new instance write persists after restoration");
            Equal("Cascadia Mono", recoveredReload.FontFamily, "new instance write keeps other restored values");

            // ---- Loaded normally, then the file is exclusively locked before save: explicit error, bytes untouched, new instance recovers.
            var lockedPath = Path.Combine(root, "post-load-locked.json");
            var lockInitialStore = new SettingsStore(new FileRegistryBackend(lockedPath));
            var lockInitialSettings = SettingsStore.Normalize(new HelloZipSettings
            {
                FontFamily = "Cascadia Mono",
                FontSizeTenths = 130,
                ViewerPath = @"C:\Tools\view.exe",
            });
            Check(lockInitialStore.SaveDetailed(lockInitialSettings).Succeeded, "locked scenario initial profile save succeeds");
            var lockedOriginalBytes = File.ReadAllBytes(lockedPath);
            var lockedBackend = new FileRegistryBackend(lockedPath);
            var lockedStore = new SettingsStore(lockedBackend);
            var lockLoadedSettings = lockedStore.Load();
            Equal("Cascadia Mono", lockLoadedSettings.FontFamily, "post-load locked profile loads normally before lock");
            lockLoadedSettings.Language = "en";
            RegistryWriteResult lockedSave;
            using (var locker = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                lockedSave = lockedStore.SaveDetailed(lockLoadedSettings);
                Check(!lockedSave.Succeeded, "save while the profile is exclusively locked must fail");
                Equal(RegistryOperationStatus.ReadOnly, lockedSave.Status, "locked save reports read-only protection");
                Check(!string.IsNullOrWhiteSpace(lockedSave.ErrorMessage), "locked save provides an explicit error");
                Check(lockedStore.LastSaveResult.Status == lockedSave.Status &&
                      lockedStore.LastSaveResult.ErrorMessage == lockedSave.ErrorMessage,
                    "SettingsStore exposes the locked save error result");
                Check(lockedBackend.LoadFailed && !string.IsNullOrWhiteSpace(lockedBackend.LoadFailureReason),
                    "locked pre-save reload enters explicit load-failed state");
                locker.Position = 0;
                using var snapshot = new MemoryStream();
                locker.CopyTo(snapshot);
                Check(snapshot.ToArray().SequenceEqual(lockedOriginalBytes),
                    "locked profile original bytes are preserved while still locked");
            }
            Check(File.ReadAllBytes(lockedPath).SequenceEqual(lockedOriginalBytes),
                "locked profile original bytes are preserved after lock release");
            Check(!Directory.EnumerateFiles(root, Path.GetFileName(lockedPath) + ".*.tmp").Any(),
                "locked save leaves no temp file");
            var unlockedStore = new SettingsStore(new FileRegistryBackend(lockedPath));
            var unlockedSettings = unlockedStore.Load();
            Equal("Cascadia Mono", unlockedSettings.FontFamily, "new instance reads after lock release");
            Equal(string.Empty, unlockedSettings.Language, "failed locked save did not persist its change");
            unlockedSettings.Language = "zh-Hans";
            Check(unlockedStore.SaveDetailed(unlockedSettings).Succeeded, "new instance writes after lock release");
            var unlockedReload = new SettingsStore(new FileRegistryBackend(lockedPath)).Load();
            Equal("zh-Hans", unlockedReload.Language, "new instance write persists after lock release");
            Equal("Cascadia Mono", unlockedReload.FontFamily, "new instance write keeps other locked-scenario values");
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void PasswordSpecialCharacterMatrix()
    {
        var entries = new[]
        {
            new PasswordEntry("nul", "a\0b"),
            new PasswordEntry("crlf", "line1\r\nline2"),
            new PasswordEntry("tabs", "a\tb\tc"),
            new PasswordEntry("spaces", "   "),
            new PasswordEntry("edges", " leading and trailing "),
            new PasswordEntry("quotes", "q\"u'o\\te;eq=1%PATH%"),
            new PasswordEntry("dash", "-starts-with-dash"),
            new PasswordEntry("option-like", "--lang"),
            new PasswordEntry("unicode", "正确密码-🔐-组合"),
        };
        var backend = new InMemoryRegistryBackend();
        var store = new PasswordBookStore(backend);
        Check(store.Save(entries), "special password book saves through DPAPI");
        var loaded = store.Load();
        Equal(entries.Length, loaded.Count, "special password entries count");
        for (var i = 0; i < entries.Length; i++)
        {
            Equal(entries[i].Name, loaded[i].Name, $"special password name {i}");
            Equal(entries[i].Password, loaded[i].Password, $"special password value {i}");
        }
        var serialized = PasswordBookStore.Serialize(entries);
        var roundtrip = PasswordBookStore.Deserialize(serialized);
        Equal(entries.Length, roundtrip.Count, "special password static serialize/deserialize count");
        for (var i = 0; i < entries.Length; i++)
            Equal(entries[i].Password, roundtrip[i].Password, $"special password static roundtrip {i}");
        foreach (var entry in entries)
        {
            Equal(entry.Password, TextFieldCodec.Unescape(TextFieldCodec.Escape(entry.Password)),
                $"TextFieldCodec roundtrip for {entry.Name}");
        }
    }

    private static void PasswordBookRoundtrip()
    {
        var backend = new InMemoryRegistryBackend();
        var store = new PasswordBookStore(backend);
        var entries = new[]
        {
            new PasswordEntry("工作备份", "p@ss\\word\twith\nnewline\r回车"),
            new PasswordEntry("项目/2026", "中文密码🔐"),
            new PasswordEntry("", "skip-empty-name"),
            new PasswordEntry("skip-empty-password", ""),
        };
        Check(store.Save(entries), "password book save");
        var loaded = store.Load();
        Equal(2, loaded.Count, "entries with empty fields skipped");
        Equal(entries[0], loaded[0], "escaped entry roundtrip");
        Equal(entries[1], loaded[1], "unicode entry roundtrip");
        var protectedText = backend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected");
        Check(!string.IsNullOrEmpty(protectedText), "password book is persisted through DPAPI");
        Check(protectedText!.IndexOf("p@ss", StringComparison.Ordinal) < 0 &&
              protectedText.IndexOf("中文密码", StringComparison.Ordinal) < 0,
            "protected password book does not contain plaintext passwords");
        Equal(string.Empty, backend.GetString("Software\\HelloZip\\PasswordBook", "Entries") ?? string.Empty,
            "legacy plaintext value is cleared after protected save");
        var serialized = PasswordBookStore.Serialize(entries);
        var roundtrip = PasswordBookStore.Deserialize(serialized);
        Equal(2, roundtrip.Count, "static roundtrip");

        var legacyBackend = new InMemoryRegistryBackend();
        legacyBackend.SetString(
            "Software\\HelloZip\\PasswordBook",
            "Entries",
            PasswordBookStore.Serialize([new PasswordEntry("旧版条目", "legacy-password")]));
        var legacyStore = new PasswordBookStore(legacyBackend);
        var legacyLoaded = legacyStore.Load();
        Equal(1, legacyLoaded.Count, "legacy plaintext password book remains readable");
        Equal("legacy-password", legacyLoaded[0].Password, "legacy plaintext password loaded");
        Check(legacyStore.Save(legacyLoaded), "legacy password book migrates on save");
        Equal(string.Empty, legacyBackend.GetString("Software\\HelloZip\\PasswordBook", "Entries") ?? string.Empty,
            "legacy plaintext is removed after migration");
        Equal("legacy-password", legacyStore.Load()[0].Password, "migrated password book decrypts");

        var autoBackend = new InMemoryRegistryBackend();
        autoBackend.SetString(
            "Software\\HelloZip\\PasswordBook",
            "Entries",
            PasswordBookStore.Serialize([new PasswordEntry("自动迁移", "auto-legacy-password")]));
        var autoStore = new PasswordBookStore(autoBackend);
        Check(autoStore.MigrateLegacyPlaintext(), "startup legacy plaintext migration succeeds");
        Check(!string.IsNullOrEmpty(autoBackend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected")),
            "startup migration writes a protected copy");
        Equal(string.Empty, autoBackend.GetString("Software\\HelloZip\\PasswordBook", "Entries") ?? string.Empty,
            "startup migration removes the legacy plaintext copy");
        Equal("auto-legacy-password", autoStore.Load()[0].Password,
            "startup-migrated password decrypts");
        Check(autoStore.MigrateLegacyPlaintext(), "second startup migration is a no-op");
    }

    private static void PasswordBookFailClosedAndProtocolZeroing()
    {
        // CRED-03: a structured ReadString failure (permission/IO/read-only) is fail-closed:
        // Load/Migrate mark the book read-only, Save refuses without any write, and the stored
        // protected ciphertext stays byte-identical.
        foreach (var status in new[]
                 {
                     RegistryOperationStatus.PermissionDenied,
                     RegistryOperationStatus.IoFailure,
                     RegistryOperationStatus.ReadOnly,
                     RegistryOperationStatus.InvalidData,
                     RegistryOperationStatus.Unknown,
                 })
        {
            var inner = new InMemoryRegistryBackend();
            const string cipher = "original-protected-ciphertext";
            inner.SetString("Software\\HelloZip\\PasswordBook", "EntriesProtected", cipher);
            inner.SetString("Software\\HelloZip\\PasswordBook", "Entries",
                PasswordBookStore.Serialize([new PasswordEntry("legacy", "legacy-secret")]));
            var backend = new ReadFailingBackend(inner)
            {
                ReadStatus = status,
                ReadError = "simulated read failure: " + status,
            };
            var store = new PasswordBookStore(backend);
            var loaded = store.Load();
            Check(store.ProtectedLoadFailed, $"read failure {status} must set ProtectedLoadFailed");
            Check(store.ProtectedReadFailed, $"read failure {status} must be flagged as a read failure");
            Check(!string.IsNullOrWhiteSpace(store.ProtectedLoadError) &&
                  store.ProtectedLoadError!.Contains("simulated read failure", StringComparison.Ordinal),
                $"read failure {status} must surface the backend reason: {store.ProtectedLoadError}");
            Equal(0, loaded.Count, $"read failure {status} must not report a misleading non-empty book");
            Check(!store.Save([new PasswordEntry("new", "pw")]),
                $"read failure {status} must refuse Save");
            Equal(0, backend.Writes.Count, $"read failure {status} must not perform any backend write");
            Equal(cipher, inner.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected"),
                $"read failure {status} must leave the original ciphertext intact");
            Check(store.MigrateLegacyPlaintext(), $"read failure {status} migration stays non-fatal at startup");
            Check(store.ProtectedLoadFailed, $"read failure {status} keeps ProtectedLoadFailed after migration");
            Check(store.ProtectedReadFailed, $"read failure {status} stays flagged as a read failure after migration");
            Equal(0, backend.Writes.Count, $"read failure {status} migration must not write");
            Equal(cipher, inner.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected"),
                $"read failure {status} migration must leave the original ciphertext intact");
        }

        // CRED-02: explicit Rebuild replaces the unreadable protected value with a fresh
        // DPAPI-protected book and clears the read-only state; the new value loads normally.
        var rebuildBackend = new InMemoryRegistryBackend();
        rebuildBackend.SetString("Software\\HelloZip\\PasswordBook", "EntriesProtected", "!!!not-base64!!!");
        var rebuildStore = new PasswordBookStore(rebuildBackend);
        Check(rebuildStore.Load().Count == 0 && rebuildStore.ProtectedLoadFailed,
            "damaged protected value sets the read-only state");
        Check(!rebuildStore.ProtectedReadFailed,
            "undecryptable ciphertext is a decryption failure, not a read failure");
        Check(rebuildStore.Rebuild([new PasswordEntry("recovered", "new-secret")]),
            "explicit Rebuild overwrites the unreadable ciphertext with a fresh protected book");
        Check(!rebuildStore.ProtectedLoadFailed && !rebuildStore.ProtectedReadFailed && rebuildStore.ProtectedLoadError is null,
            "Rebuild clears the read-only and read-failure state after success");
        var rebuilt = rebuildStore.Load();
        Check(rebuilt.Count == 1 && rebuilt[0] == new PasswordEntry("recovered", "new-secret"),
            "rebuilt password book decrypts with the new entries");
        Check(!rebuildBackend.GetString("Software\\HelloZip\\PasswordBook", "EntriesProtected")!
                .Contains("!!!not-base64!!!", StringComparison.Ordinal),
            "Rebuild replaces the old ciphertext");

        // CRED-04: serialized protocol frames containing credentials are zeroed after writing.
        var frame = WorkerProtocol.Serialize(new { type = "request", password = "secret-value" });
        Check(frame.Length > 0 && !frame.All(b => b == 0), "serialized frame initially contains data");
        using (var stream = new MemoryStream())
        using (var frames = new JsonFrameStream(stream))
        {
            frames.WriteSerializedAsync(frame).GetAwaiter().GetResult();
        }
        Check(frame.All(b => b == 0), "WriteSerializedAsync must zero the serialized frame buffer");
    }

    /// <summary>Wraps a backend so every ReadString fails with a chosen structured status and writes are counted.</summary>
    private sealed class ReadFailingBackend : IRegistryBackend
    {
        private readonly IRegistryBackend _inner;
        public ReadFailingBackend(IRegistryBackend inner) => _inner = inner;
        public RegistryOperationStatus ReadStatus { get; set; } = RegistryOperationStatus.PermissionDenied;
        public string? ReadError { get; set; }
        public List<string> Writes { get; } = [];

        public string? GetString(string subKey, string valueName) => _inner.GetString(subKey, valueName);
        public uint? GetDWord(string subKey, string valueName) => _inner.GetDWord(subKey, valueName);
        public RegistryStringResult ReadString(string subKey, string valueName)
            => new(null, ReadStatus, ReadError);
        public RegistryWriteResult SetString(string subKey, string valueName, string value)
        {
            Writes.Add(valueName);
            return _inner.SetString(subKey, valueName, value);
        }
        public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
        {
            Writes.Add(valueName);
            return _inner.SetDWord(subKey, valueName, value);
        }
    }

    private static void SmartExtractPolicyMatrix()
    {
        var settings = new HelloZipSettings();
        var multiItems = SmartExtractPolicy.Decide(false, true, settings);
        Equal(true, multiItems.CreateSubFolder, "single direct mode with many top-level items creates folder");
        Equal(false, SmartExtractPolicy.Decide(false, false, settings).CreateSubFolder, "single direct mode with single top-level item is direct");
        settings.SmartExtractSingleMode = 1;
        Equal(true, SmartExtractPolicy.Decide(false, false, settings).CreateSubFolder, "single CreateFolder mode");
        settings.SmartExtractSingleMode = 0;

        settings.SmartExtractMultiMode = 1;
        Equal(true, SmartExtractPolicy.Decide(true, false, settings).CreateSubFolder, "multi Always");
        settings.SmartExtractMultiMode = 2;
        Equal(false, SmartExtractPolicy.Decide(true, true, settings).CreateSubFolder, "multi Never");
        settings.SmartExtractMultiMode = 0;
        Equal(true, SmartExtractPolicy.Decide(true, true, settings).CreateSubFolder, "multi DirectIfSingleItem with many creates folder");
        Equal(false, SmartExtractPolicy.Decide(true, false, settings).CreateSubFolder, "multi DirectIfSingleItem with one is direct");
        settings.SmartExtractGroupIntoFolder = true;
        var grouped = SmartExtractPolicy.Decide(true, true, settings);
        Equal(true, grouped.GroupIntoFolder, "group flag");
        Equal(true, grouped.CreateSubFolder, "group creates folder");
        Equal(false, SmartExtractPolicy.Decide(false, true, settings).GroupIntoFolder, "single archive ignores group");

        Equal("MyFolder", SmartExtractPolicy.GetGroupSubfolderName(@"C:\Extract\MyFolder\"), "group subfolder name");
        Equal("Extracted", SmartExtractPolicy.GetGroupSubfolderName(@"C:\"), "drive root fallback");
        Equal("中文目录", SmartExtractPolicy.GetGroupSubfolderName(@"C:\out\中文目录"), "unicode folder name");
    }

    private static void ArchiveTypesAndSplitter()
    {
        Equal(71, ArchiveTypes.ExtensionCount, "archive extension count with verified archive/package/disk extensions");
        Check(!ArchiveTypes.IsArchiveExtension("asar"), "asar is no longer a supported archive extension");
        Check(!ArchiveTypes.IsArchiveFileName("app.asar"), "app.asar is not recognized");
        Check(!ArchiveTypes.IsArchiveFile(Path.Combine(Path.GetTempPath(), "app.asar")), "asar files are not archive files");
        foreach (var unsupported in new[] { "r00", "swm", "z01", "exe", "dll", "doc", "docx", "chm", "swf", "flv" })
            Check(!ArchiveTypes.IsArchiveExtension(unsupported), $"{unsupported} is not advertised as an archive extension");
        foreach (var added in new[] { "avhdx", "brotli", "jar", "lzma86", "ova", "sfs", "tbr", "tliz", "udf", "war", "xpi" })
            Check(ArchiveTypes.IsArchiveExtension(added), $"{added} should be recognized");
        foreach (var name in new[] { "a.7z", "b.ZIP", "c.tar.gz", "d.rar", "e.001", "f.zst", "g.jar", "h.war", "i.ova" })
            Check(ArchiveTypes.IsArchiveFileName(name), $"{name} should be archive");
        foreach (var name in new[] { "a.txt", "b.7z.txt", ".7z", "noextension" })
            Check(!ArchiveTypes.IsArchiveFileName(name), $"{name} should not be archive");
        Check(ArchiveTypes.IsArchiveExtension(".zipx"), "zipx extension");
        Check(!ArchiveTypes.IsArchiveExtension("png"), "png not archive");

        var compound = ArchivePathSplitter.Split("我的备份.tar.zst");
        Equal("我的备份", compound.Stem, "compound stem");
        Equal(".tar.zst", compound.Suffix, "compound suffix");
        Equal("pkg", ArchivePathSplitter.StripKnownArchiveSuffix("pkg.tar.liz"), ".tar.liz stripped");
        Equal("pkg", ArchivePathSplitter.StripKnownArchiveSuffix("pkg.tar.brotli"), ".tar.brotli stripped");
        var simple = ArchivePathSplitter.Split("sample.7z");
        Equal("sample", simple.Stem, "simple stem");
        Equal(".7z", simple.Suffix, "simple suffix");
        var bare = ArchivePathSplitter.Split("noext", ".zip");
        Equal("noext", bare.Stem, "bare stem");
        Equal(".zip", bare.Suffix, "bare default suffix");
        Equal("my.project.v1", ArchivePathSplitter.StripKnownArchiveSuffix("my.project.v1"), "dotted stem preserved");
        Equal("my.project", ArchivePathSplitter.StripKnownArchiveSuffix("my.project.tar.gz"), "compound stripped");
        Equal("sample", ArchivePathSplitter.StripKnownArchiveSuffix("sample.7z"), "simple archive stripped");
    }

    private static void FileSizeFormatting()
    {
        Equal("0 B", FileSizeFormatter.Format(0UL, 0), "zero bytes");
        Equal("1536 B", FileSizeFormatter.Format(1536UL, 0), "bytes");
        Equal("1.5 KB", FileSizeFormatter.Format(1536UL, 1), "KB");
        Equal("2 MB", FileSizeFormatter.Format(2UL * 1024 * 1024, 2), "MB");
        Equal("1.5 GB", FileSizeFormatter.Format((ulong)(1.5 * 1024 * 1024 * 1024), 3), "GB");
    }

    private static void CoreTextLanguageSwitch()
    {
        var previous = CoreText.IsEnglish;
        try
        {
            CoreText.IsEnglish = false;
            var zhOk = SfxBuilder.IsValidPeStub(null, out var zhReason);
            Check(!zhOk && zhReason is not null && zhReason.Contains('未'),
                $"Chinese mode must return the Chinese SFX message (actual='{zhReason}')");
            Check(CoreText.L("中文", "English") == "中文", "CoreText.L must pick the Chinese variant");
            CoreText.IsEnglish = true;
            var enOk = SfxBuilder.IsValidPeStub(null, out var enReason);
            Check(!enOk && enReason is not null &&
                  !enReason.Any(c => (c >= '\u4e00' && c <= '\u9fff') || (c >= '\u3400' && c <= '\u4dbf')),
                $"English mode must return an English SFX message without CJK characters (actual='{enReason}')");
            Check(CoreText.L("中文", "English") == "English", "CoreText.L must pick English when enabled");
            Equal("value=7", CoreText.F("值={0}", "value={0}", 7), "CoreText.F formats with the active language");
            CoreText.IsEnglish = false;
            Equal("值=7", CoreText.F("值={0}", "value={0}", 7), "CoreText.F switches back to Chinese");
        }
        finally
        {
            CoreText.IsEnglish = previous;
        }
    }

    private static void HashVectors()
    {
        static string Hex(string text, HashKind kind)
            => FileHasher.Compute(new MemoryStream(Encoding.ASCII.GetBytes(text)), kind);

        Equal("cbf43926", Hex("123456789", HashKind.Crc32), "CRC32 check value");
        Equal("995dc9bbdf1939fa", Hex("123456789", HashKind.Crc64), "CRC64 ECMA check value");
        Equal("f7c3bc1d808e04732adf679965ccc34ca7ae3441", Hex("123456789", HashKind.Sha1), "SHA1 check value");
        Equal("15e2b0d3c33891ebb0f1ef609ec419420c20e320ce94c65fbc8c3312448eb225", Hex("123456789", HashKind.Sha256), "SHA256 check value");
        Equal("900150983cd24fb0d6963f7d28e17f72", Hex("abc", HashKind.Md5), "MD5 check value");
        Equal("ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
            Hex("abc", HashKind.Sha512), "SHA512 check value");
        Equal("ef46db3751d8e999", Hex("", HashKind.XxHash64), "xxHash64 empty");
        Equal("d24ec4f1a98c6e5b", Hex("a", HashKind.XxHash64), "xxHash64 a");
        Equal("44bc2cf5ad770999", Hex("abc", HashKind.XxHash64), "xxHash64 abc");
        Equal("af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262", Hex("", HashKind.Blake3), "BLAKE3 empty");
        Equal("6437b3ac38465133ffb63b75273a8db548c558465d79db03fd359c6cd5bd9d85", Hex("abc", HashKind.Blake3), "BLAKE3 abc");
        Equal("2d3adedff11b61f14c886e35afa036736dcd87a74d27b5c1510225d0f592e213",
            FileHasher.Compute(new MemoryStream(new byte[] { 0 }), HashKind.Blake3), "BLAKE3 single zero byte");
        Equal("d2beb49d87e59db174cb3ff1440f1899422968df670d060fd7ce759e8cc160e7",
            FileHasher.Compute(new MemoryStream(new byte[1025]), HashKind.Blake3), "BLAKE3 1025 zero bytes (multi-chunk)");
        Equal("be2a8de3dcf46c94ce85cdc8e07ac308f4d8a95490d956c38d780fd610db0813",
            FileHasher.Compute(new MemoryStream(new byte[2048]), HashKind.Blake3), "BLAKE3 2048 zero bytes (two full chunks)");
        var longInput = Enumerable.Range(0, 1024).Select(i => (byte)((i * 7 + 3) & 255)).ToArray();
        Check(longInput.Length >= 33 && longInput[32] == 227, "xxHash64 multi-block input shape");
        Equal("23c3c17ef790fd97", FileHasher.Compute(new MemoryStream(longInput[..32]), HashKind.XxHash64), "xxHash64 32-byte mergeRound path");
        Equal("50a7cfc7ba588784", FileHasher.Compute(new MemoryStream(longInput[..33]), HashKind.XxHash64), "xxHash64 33-byte path");
        Equal("e6816a6e134b7a33", FileHasher.Compute(new MemoryStream(longInput), HashKind.XxHash64), "xxHash64 1024-byte path");
    }

    private static void CompressionEstimateHeuristic()
    {
        var tar = CompressionEstimator.Estimate("tar", "Copy", "0", "", "2");
        Equal(0d, tar.DictionaryBytes, "tar dictionary");
        Equal(2, tar.CompressMiB, "tar compress estimate");
        var zstd = CompressionEstimator.Estimate("7z", "ZSTD", "5", "", "1");
        var lzma = CompressionEstimator.Estimate("7z", "LZMA2", "5", "", "1");
        Check(zstd.CompressMiB < lzma.CompressMiB, "ZSTD should estimate lower memory than LZMA2");
        var lzma2Threads = CompressionEstimator.Estimate("7z", "LZMA2", "5", "", "2");
        Check(lzma2Threads.CompressMiB >= lzma.CompressMiB * 2, "threads scale compression estimate");
        Equal(2, lzma2Threads.Threads, "explicit threads");
        var dict = CompressionEstimator.Estimate("7z", "LZMA2", "3", "16m", "1");
        Equal(16d * 1048576d, dict.DictionaryBytes, "explicit dictionary bytes");
    }

    private static void ExtendedSettingsRoundtrip()
    {
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var settings = new HelloZipSettings
        {
            ShowRealFileIcons = false,
            ShowTypeColumn = true,
            ColumnOrder = "0,2,1",
            ColumnNameWidth = 480,
            ColumnSizeWidth = 150,
            ColumnModifiedWidth = 210,
            ExplorerMenuMask = (uint)(ExplorerMenuCommands.Open | ExplorerMenuCommands.Compress),
            CascadedExplorerMenu = false,
            HideExplorerMenuIcons = true,
            SuppressCompressCompletePrompt = false,
            SuppressExtractCompletePrompt = false,
            ExtractOnOpen = true,
            PropagateZoneId = 2,
            WorkFolderMode = 2,
            WorkFolderPath = @"C:\Temp\HZ",
            WorkFolderRemovableOnly = true,
            ViewerPath = @"C:\Tools\view.exe",
            EditorPath = @"C:\Tools\edit.exe",
            DiffPath = @"C:\Tools\diff.exe",
        };
        Check(store.Save(settings), "save extended settings");
        var loaded = store.Load();
        Equal(false, loaded.ShowRealFileIcons, "ShowRealFileIcons");
        Equal(true, loaded.ShowTypeColumn, "ShowTypeColumn");
        Equal(false, loaded.CascadedExplorerMenu, "CascadedExplorerMenu");
        Equal(true, loaded.HideExplorerMenuIcons, "HideExplorerMenuIcons");
        Equal(false, loaded.SuppressCompressCompletePrompt, "SuppressCompressCompletePrompt");
        Equal(false, loaded.SuppressExtractCompletePrompt, "SuppressExtractCompletePrompt");
        var defaults = new SettingsStore(new InMemoryRegistryBackend()).Load();
        Equal(true, defaults.SuppressCompressCompletePrompt, "SuppressCompressCompletePrompt defaults to true");
        Equal(true, defaults.SuppressExtractCompletePrompt, "SuppressExtractCompletePrompt defaults to true");
        Equal("0,2,1", loaded.ColumnOrder, "ColumnOrder");
        Equal(480u, loaded.ColumnNameWidth, "ColumnNameWidth");
        Equal(150u, loaded.ColumnSizeWidth, "ColumnSizeWidth");
        Equal(210u, loaded.ColumnModifiedWidth, "ColumnModifiedWidth");
        Equal((uint)(ExplorerMenuCommands.Open | ExplorerMenuCommands.Compress), loaded.ExplorerMenuMask, "ExplorerMenuMask");
        Equal(true, loaded.ExtractOnOpen, "ExtractOnOpen");
        Equal(2u, loaded.PropagateZoneId, "PropagateZoneId");
        Equal(2u, loaded.WorkFolderMode, "WorkFolderMode");
        Equal(@"C:\Temp\HZ", loaded.WorkFolderPath, "WorkFolderPath");
        Equal(true, loaded.WorkFolderRemovableOnly, "WorkFolderRemovableOnly");
        Equal(@"C:\Tools\view.exe", loaded.ViewerPath, "ViewerPath");
        Equal(@"C:\Tools\edit.exe", loaded.EditorPath, "EditorPath");
        Equal(@"C:\Tools\diff.exe", loaded.DiffPath, "DiffPath");
        Check(typeof(HelloZipSettings).GetProperty("LargePages") is null, "LargePages dead setting removed");
        Check(typeof(HelloZipSettings).GetProperty("CascadedMenu") is null, "CascadedMenu dead setting removed");
        Check(backend.GetDWord("Software\\HelloZip\\FM", "LargePages") is null, "LargePages not saved");
        Check(backend.GetDWord("Software\\HelloZip\\Options", "CascadedMenu") is null, "CascadedMenu not saved");
    }

    private static void FileSplitterRoundtrip()
    {
        Check(FileSplitter.TryParseSize("10k", out var k) && k == 10240, "10k size");
        Check(FileSplitter.TryParseSize("2m", out var m) && m == 2UL * 1024 * 1024, "2m size");
        Check(!FileSplitter.TryParseSize("0", out _), "zero rejected");

        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Split", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "data.bin");
            var original = new byte[5000];
            new Random(42).NextBytes(original);
            File.WriteAllBytes(source, original);

            var partsDir = Path.Combine(temp, "parts");
            var count = FileSplitter.Split(source, partsDir, 2048);
            Equal(3, count, "split part count");
            var combined = Path.Combine(temp, "restored.bin");
            FileSplitter.Combine(Path.Combine(partsDir, "data.bin.001"), combined);
            Check(original.SequenceEqual(File.ReadAllBytes(combined)), "combined bytes match");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void FileSplitterSafety()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.SplitSafety", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "data.bin");
            var original = new byte[5000];
            new Random(7).NextBytes(original);
            File.WriteAllBytes(source, original);

            // Very large volume size used to overflow (total + volume - 1) and return 0 parts.
            var singleDir = Path.Combine(temp, "single");
            Equal(1, FileSplitter.Split(source, singleDir, ulong.MaxValue), "huge volume size produces one part");
            Check(original.SequenceEqual(File.ReadAllBytes(Path.Combine(singleDir, "data.bin.001"))), "single huge part content");

            var partsDir = Path.Combine(temp, "parts");
            Equal(3, FileSplitter.Split(source, partsDir, 2048), "three parts");
            File.Delete(Path.Combine(partsDir, "data.bin.002"));
            File.WriteAllBytes(Path.Combine(partsDir, "data.bin.004"), [0xAA]);
            var output = Path.Combine(temp, "should-not-exist.bin");
            var threwGap = false;
            try
            {
                FileSplitter.Combine(Path.Combine(partsDir, "data.bin.001"), output);
            }
            catch (IOException)
            {
                threwGap = true;
            }
            Check(threwGap, "missing middle volume with later volume is rejected");
            Check(!File.Exists(output), "rejected combine leaves no partial output");

            // Existing output must keep its content when Combine refuses it.
            var existing = Path.Combine(temp, "existing.bin");
            File.WriteAllText(existing, "keep-me");
            var threwExisting = false;
            try { FileSplitter.Combine(Path.Combine(partsDir, "data.bin.001"), existing); }
            catch (IOException) { threwExisting = true; }
            Check(threwExisting && File.ReadAllText(existing) == "keep-me", "existing output preserved");
            Check(!FileSplitter.TryParseSize("0k", out _), "zero with suffix rejected");
            Check(!FileSplitter.TryParseSize("18446744073709551615k", out _), "overflowing size rejected");
            Check(FileSplitter.TryParseSize("17179869183g", out var huge) && huge > (ulong)original.Length, "max finite GB size accepted safely");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void HashCancellation()
    {
        var canceled = new CancellationToken(canceled: true);
        foreach (var kind in Enum.GetValues<HashKind>())
        {
            var threw = false;
            try { FileHasher.Compute(new MemoryStream(new byte[64]), kind, canceled); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, $"{kind} honors a pre-canceled token");
        }
    }

    private static void Blake3ExtendedOutput()
    {
        var out32 = Blake3Hasher.Hash(Array.Empty<byte>(), 32);
        var out64 = Blake3Hasher.Hash(Array.Empty<byte>(), 64);
        var out96 = Blake3Hasher.Hash(Array.Empty<byte>(), 96);
        Check(out64.AsSpan(0, 32).SequenceEqual(out32), "XOF first 32 bytes match 32-byte digest");
        Check(out96.AsSpan(0, 64).SequenceEqual(out64), "XOF 64-byte prefix matches 96-byte output");
        Check(!out64.AsSpan(32, 32).SequenceEqual(out64.AsSpan(0, 32)), "second XOF half differs from first");
        // Verified BLAKE3 empty XOF bytes 32..63 and 64..95 (blockCounter 0 upper half + blockCounter 1 lower half)
        Equal("e00f03e7b69af26b7faaf09fcd333050338ddfe085b8cc869ca98b206c08243a",
            Convert.ToHexString(out64.AsSpan(32, 32)).ToLowerInvariant(), "BLAKE3 empty XOF bytes 32..63");
        Equal("26f5487789e8f660afe6c99ef9e0c52b92e7393024a80459cf91f476f9ffdbda",
            Convert.ToHexString(out96.AsSpan(64, 32)).ToLowerInvariant(), "BLAKE3 empty XOF bytes 64..95");
    }

    private static void FileHasherMultiHashSinglePass()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Hash", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var path = Path.Combine(temp, "payload.bin");
            var data = new byte[(3 * 1024 * 1024) + 12345];
            new Random(1234).NextBytes(data);
            File.WriteAllBytes(path, data);
            var allKinds = Enum.GetValues<HashKind>();

            var reports = new List<HashProgress>();
            var singlePass = FileHasher.ComputeFile(path, allKinds, new SynchronousProgress<HashProgress>(reports.Add));
            Equal(allKinds.Length, singlePass.Count, "one result per selected algorithm");
            for (var i = 0; i < allKinds.Length; i++)
            {
                Equal(allKinds[i].ToString(), singlePass[i].Algorithm, $"result {i} preserves algorithm order");
                Equal(FileHasher.ComputeFile(path, allKinds[i]).Hex, singlePass[i].Hex,
                    $"{allKinds[i]} single-pass result matches dedicated pass");
            }
            Equal(FileHasher.Compute(new MemoryStream(data), HashKind.Sha256), singlePass.Single(r => r.Algorithm == "Sha256").Hex,
                "single-pass SHA-256 matches in-memory computation");

            Check(reports.Count >= 2, "progress reports include initial and final snapshot");
            Equal(new HashProgress(0, data.Length), reports[0], "first progress is 0/total");
            Equal(new HashProgress(data.Length, data.Length), reports[^1], "final progress is total/total");
            for (var i = 1; i < reports.Count; i++)
            {
                Equal(data.Length, reports[i].TotalBytes, $"progress report {i} total");
                Check(reports[i].BytesProcessed >= reports[i - 1].BytesProcessed, $"progress is monotonic at report {i}");
                Check(reports[i].BytesProcessed <= data.Length, $"progress stays within file size at report {i}");
            }

            var deduped = FileHasher.ComputeFile(path, new[]
            {
                HashKind.Sha256, HashKind.Crc32, HashKind.Sha256, HashKind.Blake3, HashKind.Crc32,
            });
            Check(deduped.Select(r => r.Algorithm).SequenceEqual(new[] { "Sha256", "Crc32", "Blake3" }),
                "duplicate kinds are removed while preserving first-selection order");
            Equal(singlePass.Single(r => r.Algorithm == "Crc32").Hex, deduped[1].Hex, "deduplicated CRC32 matches");

            var emptyThrew = false;
            try { FileHasher.ComputeFile(path, Array.Empty<HashKind>()); }
            catch (ArgumentException) { emptyThrew = true; }
            Check(emptyThrew, "empty algorithm list is rejected");

            var invalidKindThrew = false;
            try { FileHasher.ComputeFile(path, new[] { (HashKind)99 }); }
            catch (ArgumentOutOfRangeException) { invalidKindThrew = true; }
            Check(invalidKindThrew, "unknown hash kind is rejected");

            var preCanceled = false;
            try { FileHasher.ComputeFile(path, allKinds, progress: null, new CancellationToken(canceled: true)); }
            catch (OperationCanceledException) { preCanceled = true; }
            Check(preCanceled, "multi-algorithm hashing honors a pre-canceled token");

            using var cts = new CancellationTokenSource();
            var callbackCount = 0;
            var canceledDuringHash = false;
            try
            {
                FileHasher.ComputeFile(path, allKinds, new SynchronousProgress<HashProgress>(p =>
                {
                    callbackCount++;
                    if (p.BytesProcessed > 0)
                        cts.Cancel();
                }), cts.Token);
            }
            catch (OperationCanceledException) { canceledDuringHash = true; }
            Check(canceledDuringHash, "cancellation requested from a progress callback stops hashing");
            Check(callbackCount > 0, "progress callback ran before cancellation");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void Blake3StreamingBoundaries()
    {
        var lengths = new[] { 0, 1, 2, 63, 64, 65, 127, 128, 129, 1023, 1024, 1025, 2047, 2048, 2049, 4096, 4097, 10000 };
        var chunkSizes = new[] { 1, 3, 13, 64, 65, 512, 1023, 1024, 1025, 4096 };
        var data = new byte[lengths.Max()];
        new Random(20261227).NextBytes(data);
        foreach (var length in lengths)
        {
            var span = data.AsSpan(0, length);
            var expected = Blake3Hasher.Hash(span, 32);
            var expectedXof = Blake3Hasher.Hash(span, 96);
            foreach (var chunk in chunkSizes)
            {
                var hasher = new Blake3Hasher();
                for (var offset = 0; offset < length; offset += chunk)
                    hasher.Update(span.Slice(offset, Math.Min(chunk, length - offset)));
                var actual = hasher.Finalize(32);
                Check(actual.AsSpan().SequenceEqual(expected), $"BLAKE3 length={length} chunk={chunk} digest mismatch");
            }
            var xofHasher = new Blake3Hasher();
            xofHasher.Update(span[..Math.Min(37, length)]);
            if (length > 37)
                xofHasher.Update(span[37..]);
            var xof = xofHasher.Finalize(96);
            Check(xof.AsSpan().SequenceEqual(expectedXof), $"BLAKE3 length={length} streaming XOF mismatch");
            Check(xof.AsSpan(0, 32).SequenceEqual(expected), $"BLAKE3 length={length} XOF prefix matches digest");

            var repeat = new Blake3Hasher();
            for (var offset = 0; offset < length; offset += 17)
                repeat.Update(span.Slice(offset, Math.Min(17, length - offset)));
            Check(repeat.Finalize(32).AsSpan().SequenceEqual(expected), $"BLAKE3 length={length} Finalize is repeatable (1)");
            Check(repeat.Finalize(32).AsSpan().SequenceEqual(expected), $"BLAKE3 length={length} Finalize is repeatable (2)");
        }
    }

    private static void CrcSlicingMatchesBitwise()
    {
        var source = new byte[4096];
        for (var i = 0; i < source.Length; i++)
            source[i] = (byte)(((i * 131) + 17) ^ (i >> 2));

        var lengths = Enumerable.Range(0, 140).Concat(new[] { 255, 256, 257, 511, 512, 513, 1000, 1023, 1024, 1025, 2048, 4096 });
        foreach (var length in lengths)
        {
            var data = source.AsSpan(0, length);
            var expected32 = BitwiseCrc32(data);
            var expected64 = BitwiseCrc64(data);
            Equal(expected32.ToString("x8", CultureInfo.InvariantCulture),
                FileHasher.Compute(new MemoryStream(data.ToArray()), HashKind.Crc32), $"CRC32 length={length}");
            Equal(expected64.ToString("x16", CultureInfo.InvariantCulture),
                FileHasher.Compute(new MemoryStream(data.ToArray()), HashKind.Crc64), $"CRC64 length={length}");
        }

        // Small reads make Compute feed the engine across many Update calls, exercising
        // carried CRC state between buffers with every non-multiple-of-8 remainder.
        foreach (var maxChunk in new[] { 1, 3, 7, 8, 9, 13, 64, 65 })
        {
            var data = source.AsSpan(0, 4096);
            using var stream = new CappedReadStream(new MemoryStream(source, writable: false), maxChunk);
            Equal(BitwiseCrc32(data).ToString("x8", CultureInfo.InvariantCulture),
                FileHasher.Compute(stream, HashKind.Crc32), $"chunked CRC32 maxChunk={maxChunk}");
            stream.Position = 0;
            Equal(BitwiseCrc64(data).ToString("x16", CultureInfo.InvariantCulture),
                FileHasher.Compute(stream, HashKind.Crc64), $"chunked CRC64 maxChunk={maxChunk}");
        }
    }

    private static uint BitwiseCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    private static ulong BitwiseCrc64(ReadOnlySpan<byte> data)
    {
        var crc = ulong.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xC96C5795D7870F42ul : crc >> 1;
        }
        return crc ^ ulong.MaxValue;
    }

    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public SynchronousProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }

    private sealed class CappedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly int _maxRead;
        public CappedReadStream(Stream inner, int maxRead)
        {
            _inner = inner;
            _maxRead = maxRead;
        }
        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
            => _inner.Read(buffer, offset, Math.Min(count, _maxRead));
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Requests cancellation when the wrapped stream reports end-of-file.</summary>
    private sealed class EofCancelingStream : Stream
    {
        private readonly Stream _inner;
        private readonly CancellationTokenSource _cts;
        public EofCancelingStream(Stream inner, CancellationTokenSource cts)
        {
            _inner = inner;
            _cts = cts;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            if (read == 0) _cts.Cancel();
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void SfxBuilderValidation()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Sfx", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            Check(!SfxBuilder.IsValidPeStub(null, out _), "null stub rejected");
            Check(!SfxBuilder.IsValidPeStub(Path.Combine(temp, "missing.sfx"), out _), "missing stub rejected");
            var tooSmall = Path.Combine(temp, "small.sfx");
            File.WriteAllBytes(tooSmall, new byte[] { (byte)'M', (byte)'Z', 0, 0 });
            Check(!SfxBuilder.IsValidPeStub(tooSmall, out _), "tiny stub rejected");
            var notPe = Path.Combine(temp, "nope.sfx");
            File.WriteAllBytes(notPe, new byte[8192]);
            Check(!SfxBuilder.IsValidPeStub(notPe, out _), "non-MZ stub rejected");

            var fakeStub = Path.Combine(temp, "fake-mz.sfx");
            var fakeBytes = new byte[4096];
            fakeBytes[0] = (byte)'M';
            fakeBytes[1] = (byte)'Z';
            fakeBytes[123] = 0x5A;
            File.WriteAllBytes(fakeStub, fakeBytes);
            Check(!SfxBuilder.IsValidPeStub(fakeStub, out _), "fake MZ-only stub rejected");

            // A real PE (this test process's apphost or dotnet.exe) must pass the full structural
            // validation, unlike the old 4 KiB "MZ + PE signature only" dummy.
            var validPePath = FindValidPeForTests();
            var validBytes = File.ReadAllBytes(validPePath);
            Check(SfxBuilder.IsValidPeStub(validPePath, out var reason) && reason is null,
                "real PE passes full PE validation: " + reason);
            Check(!SfxBuilder.IsValidSfxStub(validPePath, out var sfxReason) && sfxReason is not null,
                "ordinary test-host PE is not accepted as a bare SFX module");
            Check(sfxReason!.Contains("7z.sfx", StringComparison.Ordinal) &&
                  sfxReason.Contains("7zCon.sfx", StringComparison.Ordinal) &&
                  sfxReason.Contains("文件名", StringComparison.Ordinal),
                "SFX filename whitelist rejection explains 7z.sfx/7zCon.sfx requirement");

            var peOffset = (int)BitConverter.ToUInt32(validBytes, 0x3C);
            var optionalOffset = peOffset + 24;

            // OptionalHeader all zero (magic=0) must fail: the old shallow check accepted this.
            var zeroOptional = (byte[])validBytes.Clone();
            Array.Clear(zeroOptional, optionalOffset, 112);
            var zeroOptionalPath = Path.Combine(temp, "zero-optional.sfx");
            File.WriteAllBytes(zeroOptionalPath, zeroOptional);
            Check(!SfxBuilder.IsValidPeStub(zeroOptionalPath, out var zeroOptionalReason) && zeroOptionalReason is not null,
                "PE with all-zero optional header rejected");

            var zeroOptionalSize = (byte[])validBytes.Clone();
            Array.Clear(zeroOptionalSize, peOffset + 20, 2); // SizeOfOptionalHeader = 0
            var zeroOptionalSizePath = Path.Combine(temp, "zero-optional-size.sfx");
            File.WriteAllBytes(zeroOptionalSizePath, zeroOptionalSize);
            Check(!SfxBuilder.IsValidPeStub(zeroOptionalSizePath, out _), "PE with SizeOfOptionalHeader=0 rejected");

            var zeroSections = (byte[])validBytes.Clone();
            Array.Clear(zeroSections, peOffset + 6, 2);
            var zeroSectionsPath = Path.Combine(temp, "zero-sections.sfx");
            File.WriteAllBytes(zeroSectionsPath, zeroSections);
            Check(!SfxBuilder.IsValidPeStub(zeroSectionsPath, out _), "PE with zero sections rejected");

            var badMachine = (byte[])validBytes.Clone();
            BitConverter.GetBytes((ushort)0xAA64).CopyTo(badMachine, peOffset + 4);
            var badMachinePath = Path.Combine(temp, "bad-machine.sfx");
            File.WriteAllBytes(badMachinePath, badMachine);
            Check(!SfxBuilder.IsValidPeStub(badMachinePath, out _), "unsupported PE machine rejected");

            var badOffset = (byte[])validBytes.Clone();
            BitConverter.GetBytes(0x7FFFFFFFu).CopyTo(badOffset, 0x3C);
            var badOffsetPath = Path.Combine(temp, "bad-offset.sfx");
            File.WriteAllBytes(badOffsetPath, badOffset);
            Check(!SfxBuilder.IsValidPeStub(badOffsetPath, out _), "out-of-range PE offset rejected");

            var truncatedPath = Path.Combine(temp, "truncated-pe.sfx");
            File.WriteAllBytes(truncatedPath, validBytes[..4096]);
            Check(!SfxBuilder.IsValidPeStub(truncatedPath, out _), "truncated PE with out-of-file section data rejected");

            // Setup stubs are structurally valid PE modules but must not be accepted as bare SFX
            // stubs (they look for an installer configuration block).
            var setupStub = Path.Combine(temp, "7zSD.sfx");
            File.WriteAllBytes(setupStub, validBytes);
            Check(SfxBuilder.IsValidPeStub(setupStub, out _), "7zSD is still a valid PE module");
            Check(!SfxBuilder.IsValidSfxStub(setupStub, out var setupReason) && setupReason is not null,
                "7zSD setup stub rejected as bare SFX stub");
            Check(setupReason!.Contains("安装器", StringComparison.Ordinal) || setupReason.Contains("配置", StringComparison.Ordinal),
                "setup stub rejection explains installer configuration requirement");
            var setup2Stub = Path.Combine(temp, "7zS2con.sfx");
            File.WriteAllBytes(setup2Stub, validBytes);
            Check(!SfxBuilder.IsValidSfxStub(setup2Stub, out _), "7zS2con setup stub rejected");

            var archive = Path.Combine(temp, "payload.7z");
            var payload = Encoding.UTF8.GetBytes("7z-payload-data");
            File.WriteAllBytes(archive, payload);
            var bareStub = Path.Combine(temp, "7z.sfx");
            File.WriteAllBytes(bareStub, validBytes);
            Check(SfxBuilder.IsValidSfxStub(bareStub, out var bareReason) && bareReason is null,
                "bare 7z.sfx accepted: " + bareReason);

            var threwSetupBuild = false;
            try { SfxBuilder.Build(archive, Path.Combine(temp, "setup-out.exe"), setupStub); }
            catch (InvalidOperationException) { threwSetupBuild = true; }
            Check(threwSetupBuild, "Build rejects setup stub modules");

            var outExe = Path.Combine(temp, "out.exe");
            SfxBuilder.Build(archive, outExe, bareStub, deleteSourceArchive: false);
            var combined = File.ReadAllBytes(outExe);
            Equal(validBytes.Length + payload.Length, combined.Length, "SFX combined length");
            Check(combined.AsSpan(0, validBytes.Length).SequenceEqual(validBytes), "SFX stub prefix");
            Check(combined.AsSpan(validBytes.Length).SequenceEqual(payload), "SFX payload suffix");

            // Path conflicts must be rejected before anything is overwritten or deleted.
            var threwSelf = false;
            try { SfxBuilder.Build(archive, archive, bareStub); }
            catch (InvalidOperationException) { threwSelf = true; }
            Check(threwSelf, "output == archive rejected");
            Check(File.ReadAllBytes(archive).SequenceEqual(payload), "archive untouched after output==archive rejection");

            var threwModuleOverwrite = false;
            try { SfxBuilder.Build(archive, bareStub, bareStub); }
            catch (InvalidOperationException) { threwModuleOverwrite = true; }
            Check(threwModuleOverwrite, "output == module rejected");
            Check(File.ReadAllBytes(bareStub).SequenceEqual(validBytes), "module untouched after output==module rejection");

            var peArchive = Path.Combine(temp, "archive-is-module.7z");
            File.WriteAllBytes(peArchive, validBytes);
            var threwModuleIsArchive = false;
            try { SfxBuilder.Build(peArchive, Path.Combine(temp, "never.exe"), peArchive); }
            catch (InvalidOperationException) { threwModuleIsArchive = true; }
            Check(threwModuleIsArchive, "module == archive rejected");
            Check(File.ReadAllBytes(peArchive).SequenceEqual(validBytes), "archive/module untouched after module==archive rejection");

            var appBase = Path.Combine(temp, "app");
            var engineDir = Path.Combine(appBase, "engine");
            Directory.CreateDirectory(engineDir);
            File.WriteAllBytes(Path.Combine(engineDir, "7zSD.sfx"), validBytes);
            Check(SfxBuilder.FindDefaultModule(appBase) is null, "default lookup ignores setup-only stub 7zSD.sfx");
            File.WriteAllBytes(Path.Combine(engineDir, "7z.sfx"), validBytes);
            Equal(Path.Combine(engineDir, "7z.sfx"), SfxBuilder.FindDefaultModule(appBase), "default lookup finds bare 7z.sfx");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static string FindValidPeForTests()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(Environment.ProcessPath))
            candidates.Add(Environment.ProcessPath);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "HelloZip.Core.Tests.exe"));
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
            candidates.Add(Path.Combine(programFiles, "dotnet", "dotnet.exe"));
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate) && SfxBuilder.IsValidPeStub(candidate, out _))
                return candidate;
        }
        throw new FileNotFoundException("No structurally valid PE module found for SFX tests.");
    }

    private static void CommandLineHelperQuoting()
    {
        Equal("\"\"", CommandLineHelper.QuoteArgument(""), "empty arg");
        Equal("\"C:\\Program Files\\App\"", CommandLineHelper.QuoteArgument(@"C:\Program Files\App"), "spaces");
        Equal("\"C:\\Dir\\\\\"", CommandLineHelper.QuoteArgument(@"C:\Dir\"), "trailing backslash doubled");
        Equal("\"C:\\Dir\\\\\\\\\"", CommandLineHelper.QuoteArgument(@"C:\Dir\\"), "double trailing backslash quadrupled");
        Equal("\"say \\\"hi\\\"\"", CommandLineHelper.QuoteArgument("say \"hi\""), "embedded quotes");
        Equal("\"C:\\a\\\\\" \"b\"", CommandLineHelper.JoinArguments(@"C:\a\", "b"), "joined args");
    }

    private static void ReswLocalizationFallback()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "HelloZip", "Resources", "Strings"));
        Check(Directory.Exists(dir), $"Strings root exists at {dir}");
        var store = new ReswLocalizationStore(dir);
        var discovered = store.DiscoverAvailableLocales();
        Equal(2, discovered.Count, "2 active locales discovered");
        foreach (var loc in new[] { "en", "zh-Hans" })
        {
            Check(discovered.Contains(loc, StringComparer.OrdinalIgnoreCase), $"locale {loc} present");
            store.SetLocale(loc);
            Equal(loc, store.ActiveLocale, $"resolved {loc}");
            Check(!string.IsNullOrWhiteSpace(store.Get("HelloZip/FileList.NameHeader", string.Empty)),
                $"HelloZip resource loads for {loc}");
            Check(!string.IsNullOrWhiteSpace(store.Get("__missing_key__", "fallback-value")) &&
                  store.Get("__missing_key__", "fallback-value") == "fallback-value", "missing key fallback");
        }
        store.SetLocale("en");
        Equal("Name", store.Get("HelloZip/FileList.NameHeader", string.Empty), "English new-format header");
        store.SetLocale("zh-Hans");
        Equal("名称", store.Get("HelloZip/FileList.NameHeader", string.Empty), "Chinese new-format header");
        Equal("zh-Hans", store.ResolveLocaleCode("zh-CN"), "zh-CN maps to zh-Hans");
        Equal("en", store.ResolveLocaleCode("pt"), "unavailable locale falls back to en");
        Equal("en", store.ResolveLocaleCode("zz-ZZ"), "unknown locale falls back to en");
    }

    private static void ZoneIdHelperRoundtrip()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Zone", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var arc = Path.Combine(temp, "dl.zip");
            File.WriteAllBytes(arc, [1, 2, 3]);
            const string zoneText = "[ZoneTransfer]\r\nZoneId=3\r\n";
            File.WriteAllText(arc + ":Zone.Identifier", zoneText);

            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);
            var unrelated = Path.Combine(outDir, "unrelated.txt");
            var unrelated2 = Path.Combine(outDir, "preexisting.lnk");
            File.WriteAllText(unrelated, "keep-me");
            File.WriteAllText(unrelated2, "keep-me-too");
            var txt = Path.Combine(outDir, "a.txt");
            var lnk = Path.Combine(outDir, "shortcut.lnk");
            var dotm = Path.Combine(outDir, "macro.dotm");
            var xlsb = Path.Combine(outDir, "book.xlsb");
            var nestedZip = Path.Combine(outDir, "nested.zip");
            var hta = Path.Combine(outDir, "run.hta");
            foreach (var file in new[] { txt, lnk, dotm, xlsb, nestedZip, hta })
                File.WriteAllText(file, "payload");
            var files = new[] { txt, lnk, dotm, xlsb, nestedZip, hta };

            Equal(0, ZoneIdHelper.PropagateToFiles(arc, files, 0), "mode 0 returns 0");
            foreach (var file in files)
                Check(!File.Exists(file + ":Zone.Identifier"), "mode 0 does not propagate: " + Path.GetFileName(file));

            // Mode 2 must cover the full legacy whitelist (including .lnk, .dotm, .xlsb and
            // nested archives) and must only touch the explicitly listed files.
            Equal(0, ZoneIdHelper.PropagateToFiles(arc, files, 2), "mode 2 reports no failures");
            Check(!File.Exists(txt + ":Zone.Identifier"), "mode 2 skips plain txt");
            foreach (var file in new[] { lnk, dotm, xlsb, nestedZip, hta })
            {
                var ads = file + ":Zone.Identifier";
                Check(File.Exists(ads), $"mode 2 marks {Path.GetFileName(file)}");
                Equal(zoneText, File.ReadAllText(ads), $"mode 2 zone content for {Path.GetFileName(file)}");
            }
            Check(!File.Exists(unrelated + ":Zone.Identifier"), "pre-existing unrelated txt is not marked");
            Check(!File.Exists(unrelated2 + ":Zone.Identifier"), "pre-existing unrelated lnk is not marked");

            // Mode 1 marks every listed file (unknown extensions included) and nobody else.
            var txt2 = Path.Combine(outDir, "b.txt");
            var other = Path.Combine(outDir, "other.bin");
            File.WriteAllText(txt2, "payload");
            File.WriteAllText(other, "payload");
            Equal(0, ZoneIdHelper.PropagateToFiles(arc, [txt2], 1), "mode 1 reports no failures");
            Check(File.Exists(txt2 + ":Zone.Identifier"), "mode 1 marks the listed txt");
            Check(!File.Exists(other + ":Zone.Identifier"), "mode 1 does not enumerate the directory");

            // Normalized duplicates are processed once; missing files are counted as failures.
            var missing = Path.Combine(outDir, "missing.lnk");
            Check(!File.Exists(missing), "missing fixture absent");
            Equal(1, ZoneIdHelper.PropagateToFiles(arc, [missing, missing.ToUpperInvariant(), txt2], 1),
                "missing file counted once after case-insensitive dedupe; existing file still succeeds");
            var missingTxt = Path.Combine(outDir, "missing.txt");
            Equal(0, ZoneIdHelper.PropagateToFiles(arc, [missingTxt], 2),
                "mode 2 ignores missing files with non-eligible extensions");
            Check(File.Exists(txt2 + ":Zone.Identifier"), "mode 1 duplicate still has zone data");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void ZoneIdReadOnlyPropagation()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.ZoneReadOnly", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var arc = Path.Combine(temp, "download.zip");
            File.WriteAllBytes(arc, [1, 2, 3]);
            const string zoneText = "[ZoneTransfer]\r\nZoneId=3\r\n";
            File.WriteAllText(arc + ":Zone.Identifier", zoneText);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            // Engine restores ReadOnly on extracted files. Mode 2 must still mark an Office or
            // executable file, keep its other attributes, and leave ReadOnly set afterwards.
            var readOnlyExe = Path.Combine(outDir, "readonly-tool.exe");
            File.WriteAllText(readOnlyExe, "MZ");
            var exeAttributes = File.GetAttributes(readOnlyExe) |
                                FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive;
            File.SetAttributes(readOnlyExe, exeAttributes);
            Equal(0, ZoneIdHelper.PropagateToFiles(arc, [readOnlyExe], 2),
                "mode 2 read-only .exe propagation reports success");
            Check(File.Exists(readOnlyExe + ":Zone.Identifier"), "read-only .exe has Zone.Identifier");
            Equal(zoneText, File.ReadAllText(readOnlyExe + ":Zone.Identifier"), "read-only .exe zone content");
            var exeAfter = File.GetAttributes(readOnlyExe);
            Check((exeAfter & FileAttributes.ReadOnly) != 0, "read-only .exe remains ReadOnly");
            Check((exeAfter & FileAttributes.Hidden) != 0, "read-only .exe remains Hidden");
            Check((exeAfter & FileAttributes.Archive) != 0, "read-only .exe remains Archive");

            // Mode 1 applies to every listed file, including a read-only nested archive.
            var readOnlyZip = Path.Combine(outDir, "readonly-archive.zip");
            File.WriteAllText(readOnlyZip, "PK");
            // Deliberately only ReadOnly (no Archive/Normal): clearing it must use FILE_ATTRIBUTE_NORMAL.
            File.SetAttributes(readOnlyZip, FileAttributes.ReadOnly);
            Equal(0, ZoneIdHelper.PropagateToFiles(arc, [readOnlyZip], 1),
                "mode 1 read-only .zip propagation reports success");
            Check(File.Exists(readOnlyZip + ":Zone.Identifier"), "read-only .zip has Zone.Identifier");
            Equal(zoneText, File.ReadAllText(readOnlyZip + ":Zone.Identifier"), "read-only .zip zone content");
            Check((File.GetAttributes(readOnlyZip) & FileAttributes.ReadOnly) != 0, "read-only .zip remains ReadOnly");

            // Missing targets still count once each, so callers can surface the failure count.
            Equal(1, ZoneIdHelper.PropagateToFiles(arc, [Path.Combine(outDir, "missing-readonly.exe")], 2),
                "missing read-only target counts as one failure");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void SettingsLegacyFallback()
    {
        const string root = "Software\\HelloZip";
        const string opt = root + "\\Options";
        const string fm = root + "\\FM";
        var backend = new InMemoryRegistryBackend();
        backend.SetDWord(opt, "WorkDirType", 2);
        backend.SetString(opt, "WorkDirPath", @"D:\Temp\HZ");
        backend.SetDWord(opt, "TempRemovableOnly", 1);
        backend.SetString(fm, "Viewer", @"C:\Tools\view.exe");
        backend.SetString(fm, "Editor", @"C:\Tools\edit.exe");
        backend.SetString(fm, "Diff", @"C:\Tools\diff.exe");
        backend.SetDWord(opt, "WriteZoneIdExtract", 2);
        backend.SetDWord(opt, "ContextMenu", 264);
        backend.SetString(root, "Lang", "  zh-Hans ");
        // Dead legacy switches must be ignored rather than resurrected.
        backend.SetDWord(fm, "LargePages", 1);
        backend.SetDWord(opt, "CascadedMenu", 1);
        var store = new SettingsStore(backend);

        var loaded = store.Load();
        Equal(2u, loaded.WorkFolderMode, "legacy WorkDirType -> WorkFolderMode");
        Equal(@"D:\Temp\HZ", loaded.WorkFolderPath, "legacy WorkDirPath -> WorkFolderPath");
        Check(loaded.WorkFolderRemovableOnly, "legacy TempRemovableOnly -> WorkFolderRemovableOnly");
        Equal(@"C:\Tools\view.exe", loaded.ViewerPath, "legacy FM\\Viewer -> ViewerPath");
        Equal(@"C:\Tools\edit.exe", loaded.EditorPath, "legacy FM\\Editor -> EditorPath");
        Equal(@"C:\Tools\diff.exe", loaded.DiffPath, "legacy FM\\Diff -> DiffPath");
        Equal(2u, loaded.PropagateZoneId, "legacy WriteZoneIdExtract -> PropagateZoneId");
        Equal(20u, loaded.ExplorerMenuMask, "legacy ContextMenu=264 -> SmartExtract+Compress (20)");
        Equal((uint)(ExplorerMenuCommands.SmartExtract | ExplorerMenuCommands.Compress), loaded.ExplorerMenuMask,
            "legacy menu mask flags");
        Equal("zh-Hans", loaded.Language, "legacy root Lang -> Language (normalized)");

        // New keys win over legacy keys, including explicit empty/zero values.
        backend.SetDWord(opt, "WorkFolderMode", 1);
        backend.SetString(opt, "WorkFolderPath", string.Empty);
        backend.SetDWord(opt, "WorkFolderRemovableOnly", 0);
        backend.SetString(opt, "ViewerPath", @"C:\New\view.exe");
        backend.SetDWord(opt, "PropagateZoneId", 0);
        backend.SetDWord(opt, "ExplorerContextMenuMask", (uint)ExplorerMenuCommands.Hash);
        backend.SetString(opt, "Language", "en");
        var newer = store.Load();
        Equal(1u, newer.WorkFolderMode, "new WorkFolderMode wins");
        Equal(string.Empty, newer.WorkFolderPath, "new empty WorkFolderPath wins over legacy path");
        Check(!newer.WorkFolderRemovableOnly, "new zero WorkFolderRemovableOnly wins");
        Equal(@"C:\New\view.exe", newer.ViewerPath, "new ViewerPath wins");
        Equal(0u, newer.PropagateZoneId, "new zero PropagateZoneId wins");
        Equal((uint)ExplorerMenuCommands.Hash, newer.ExplorerMenuMask, "new ExplorerContextMenuMask wins");
        Equal("en", newer.Language, "new Language wins");

        // A present-but-invalid new key is normalized to the default, never silently replaced by
        // the old value (the new key proves a newer build already wrote this profile).
        backend.SetDWord(opt, "PropagateZoneId", 99);
        Equal(1u, store.Load().PropagateZoneId, "invalid new PropagateZoneId normalizes to default, not legacy");

        // A fresh profile with no legacy keys keeps all defaults.
        var defaults = new SettingsStore(new InMemoryRegistryBackend()).Load();
        Equal(0u, defaults.WorkFolderMode, "fresh WorkFolderMode default");
        Equal(string.Empty, defaults.WorkFolderPath, "fresh WorkFolderPath default");
        Equal(1u, defaults.PropagateZoneId, "fresh PropagateZoneId default");
        Equal(HelloZipDefaults.DefaultExplorerMenuMask, defaults.ExplorerMenuMask, "fresh ExplorerMenuMask default");
        Equal(string.Empty, defaults.Language, "fresh Language default");
    }

    private static void ExplorerMenuLegacyMaskMapping()
    {
        static uint Map(uint legacy) => SettingsStore.MapLegacyExplorerMenuMask(legacy);
        const uint open = (uint)ExplorerMenuCommands.Open;
        const uint test = (uint)ExplorerMenuCommands.Test;
        const uint smart = (uint)ExplorerMenuCommands.SmartExtract;
        const uint smartFolder = (uint)ExplorerMenuCommands.SmartExtractToFolder;
        const uint compress = (uint)ExplorerMenuCommands.Compress;
        const uint hash = (uint)ExplorerMenuCommands.Hash;
        Equal(0u, Map(0), "legacy zero stays zero");
        Equal(20u, Map(264), "legacy ContextMenu=264 -> SmartExtract+Compress");
        Equal(smart | compress, Map(264), "legacy 264 flags");
        Equal(smart | compress | open | test | smartFolder, Map((1u << 0) | (1u << 1) | (1u << 2) | (1u << 3) | (1u << 4) | (1u << 5) | (1u << 8)),
            "legacy extract + menu bits map to six new bits");
        Equal(smart, Map(1u << 0), "old Extract -> SmartExtract");
        Equal(smart, Map(1u << 1), "old ExtractHere -> SmartExtract");
        Equal(smartFolder, Map(1u << 2), "old ExtractTo -> SmartExtractToFolder");
        Equal(smart, Map(1u << 3), "old SmartExtract -> SmartExtract");
        Equal(test, Map(1u << 4), "old Test -> Test");
        Equal(open, Map(1u << 5), "old Open -> Open");
        Equal(compress, Map(1u << 8), "old Compress -> Compress");
        Equal(hash, Map(1u << 31), "old CRC -> Hash");
        Equal(hash, Map(1u << 30), "old CascadedCRC -> Hash");
        Equal(0u, Map(1u << 9), "unsupported old CompressTo7z bit is ignored");
        Equal(HelloZipDefaults.DefaultExplorerMenuMask, Map(uint.MaxValue), "legacy all-ones maps to the six legacy commands (new verbs stay opt-in)");
        Equal(0x3Fu, HelloZipDefaults.DefaultExplorerMenuMask, "default explorer mask keeps existing six verbs");
        Equal(0x3FFu, (uint)ExplorerMenuCommands.All, "all explorer mask includes four new opt-in verbs");
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var optIn = store.Load();
        optIn.ExplorerMenuMask |= (uint)(ExplorerMenuCommands.ExtractHere | ExplorerMenuCommands.ExtractToFolder |
            ExplorerMenuCommands.QuickCompressZip | ExplorerMenuCommands.QuickCompress7z);
        Check(store.Save(optIn), "save opt-in explorer menu bits");
        Equal(optIn.ExplorerMenuMask, store.Load().ExplorerMenuMask, "new opt-in explorer menu bits round-trip");
        Check(HelloZip.Core.Worker.WorkerProtocol.MaxPendingRequests >= 64, "worker host pending request limit is bounded and positive");
        Check(HelloZip.Core.Worker.WorkerProtocol.MaxOutboundItems >= 256, "worker outbound queue limit is bounded and positive");
        Check(HelloZip.Core.Worker.WorkerProtocol.MaxOutboundProgressItems > 0 &&
              HelloZip.Core.Worker.WorkerProtocol.MaxOutboundProgressItems < HelloZip.Core.Worker.WorkerProtocol.MaxOutboundItems,
              "worker progress queue cap stays strictly below total outbound cap");
    }

    private static void FileRegistryBackendFailsClosed()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Profile", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var content in new[] { "null", "[]", "{ not-json", "\"text\"", string.Empty, "{ \"x\": " })
            {
                var path = Path.Combine(root, "corrupt-" + Guid.NewGuid().ToString("N") + ".json");
                var original = Encoding.UTF8.GetBytes(content);
                File.WriteAllBytes(path, original);
                var backend = new FileRegistryBackend(path);
                Check(backend.LoadFailed, "whole-profile damage flagged: " + content);
                Check(!string.IsNullOrWhiteSpace(backend.LoadFailureReason), "load failure reason present: " + content);
                Check(backend.GetString("Software\\HelloZip\\FontSettings", "Family") is null, "corrupt profile reads empty");
                Check(backend.GetDWord("Software\\HelloZip\\Options", "ExtractOnOpen") is null, "corrupt profile reads no DWORD");
                Check(!backend.SetString("Software\\HelloZip\\FontSettings", "Family", "Cascadia Mono"),
                    "SetString fail-closed for corrupt profile: " + content);
                Check(!backend.SetDWord("Software\\HelloZip\\Options", "ExtractOnOpen", 1),
                    "SetDWord fail-closed for corrupt profile: " + content);
                Check(File.ReadAllBytes(path).SequenceEqual(original),
                    "corrupt profile bytes unchanged after refused writes: " + content);
                Check(backend.GetString("Software\\HelloZip\\FontSettings", "Family") is null,
                    "refused writes do not mutate in-memory view");
            }

            // A valid JSON object with no entries is healthy and writable.
            var emptyObjectPath = Path.Combine(root, "empty-object.json");
            File.WriteAllText(emptyObjectPath, "{}", Encoding.UTF8);
            var emptyObject = new FileRegistryBackend(emptyObjectPath);
            Check(!emptyObject.LoadFailed, "{} is a valid empty profile");
            Check(emptyObject.SetString("Software\\HelloZip\\Options", "ViewerPath", @"C:\v.exe"),
                "valid empty object is writable");

            // Unreadable (locked) profile: startup shows empty config, writes are refused and the
            // original bytes survive.
            var lockedPath = Path.Combine(root, "locked.json");
            var lockedBytes = Encoding.UTF8.GetBytes(
                "{ \"Software\\\\HelloZip\\\\Options\\\\ExtractOnOpen\": { \"Kind\": \"DWord\", \"Value\": \"1\" } }");
            File.WriteAllBytes(lockedPath, lockedBytes);
            using (var locker = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var backend = new FileRegistryBackend(lockedPath);
                Check(backend.LoadFailed, "unreadable profile flagged as load failure");
                Check(backend.GetString("Software\\HelloZip\\Options", "ViewerPath") is null,
                    "unreadable profile displays empty config");
                Check(!backend.SetString("Software\\HelloZip\\Options", "ViewerPath", "x"),
                    "unreadable profile refuses SetString");
                Check(!backend.SetDWord("Software\\HelloZip\\Options", "ExtractOnOpen", 1),
                    "unreadable profile refuses SetDWord");
            }
            Check(File.ReadAllBytes(lockedPath).SequenceEqual(lockedBytes),
                "unreadable profile bytes unchanged after refused writes");
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void FileRegistryBackendPreservesBadEntries()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.BadEntries", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "profile.json");
            File.WriteAllText(path, """
                {
                  "Software\\HelloZip\\FontSettings\\Family": null,
                  "Software\\HelloZip\\FontSettings\\SizeTenths": { "Kind": "DWord", "Value": null },
                  "Software\\HelloZip\\FM\\FileSizeUnit": { "Kind": "Bogus", "Value": "2" },
                  "Software\\HelloZip\\Options\\ExtractOnOpen": { "Kind": "DWord", "Value": "1" },
                  "Software\\HelloZip\\Options\\SmartExtractSingleMode": { "Kind": "DWord", "Value": 2 },
                  "Software\\Custom\\Nested": { "Kind": "Bogus", "Value": "1", "Extra": { "x": [1, 2, 3] } }
                }
                """, Encoding.UTF8);
            var backend = new FileRegistryBackend(path);
            Check(!backend.LoadFailed, "individually bad entries still allow writes");
            Check(backend.SetString("Software\\HelloZip\\Options", "ViewerPath", @"C:\view.exe"),
                "SetString succeeds while preserving bad entries");

            static JsonDocument ReadJson(string file) => JsonDocument.Parse(File.ReadAllText(file));
            using (var doc = ReadJson(path))
            {
                var json = doc.RootElement;
                Check(json.GetProperty("Software\\HelloZip\\FontSettings\\Family").ValueKind == JsonValueKind.Null,
                    "raw null entry survives a later SetString");
                Check(json.GetProperty("Software\\HelloZip\\FontSettings\\SizeTenths").GetProperty("Value").ValueKind ==
                      JsonValueKind.Null, "raw null DWORD value survives a later SetString");
                var bogus = json.GetProperty("Software\\HelloZip\\FM\\FileSizeUnit");
                Check(bogus.GetProperty("Kind").GetString() == "Bogus" &&
                      bogus.GetProperty("Value").GetString() == "2", "unknown-kind raw entry survives a later SetString");
                var numeric = json.GetProperty("Software\\HelloZip\\Options\\SmartExtractSingleMode");
                Check(numeric.GetProperty("Value").ValueKind == JsonValueKind.Number &&
                      numeric.GetProperty("Value").GetInt32() == 2, "raw numeric DWORD value survives a later SetString");
                var nested = json.GetProperty("Software\\Custom\\Nested");
                Check(nested.GetProperty("Extra").GetProperty("x").GetArrayLength() == 3,
                    "unknown nested fields of a bad entry survive a later SetString");
                Check(json.GetProperty("Software\\HelloZip\\Options\\ExtractOnOpen").GetProperty("Value").GetString() == "1",
                    "valid entries survive too");
                Check(json.GetProperty("Software\\HelloZip\\Options\\ViewerPath").GetProperty("Value").GetString() ==
                      @"C:\view.exe", "new valid entry written");
            }

            var second = new FileRegistryBackend(path);
            Check(!second.LoadFailed, "rewritten partial profile remains loadable");
            var loaded = new SettingsStore(second).Load();
            Check(loaded.ExtractOnOpen, "valid entry still loads after raw-preserving write");
            Equal(@"C:\view.exe", loaded.ViewerPath, "new entry loads after raw-preserving write");
            Equal(0u, loaded.SmartExtractSingleMode, "bad numeric entry remains ignored by SettingsStore");

            // Setting a formerly bad key makes it a valid entry and removes its raw preservation.
            Check(second.SetDWord("Software\\HelloZip\\Options", "SmartExtractSingleMode", 1),
                "SetDWord can replace a previously bad entry key");
            using (var doc = ReadJson(path))
            {
                var replaced = doc.RootElement.GetProperty("Software\\HelloZip\\Options\\SmartExtractSingleMode");
                Check(replaced.GetProperty("Kind").GetString() == "DWord" &&
                      replaced.GetProperty("Value").GetString() == "1", "replaced key is serialized as a valid entry");
                Check(doc.RootElement.GetProperty("Software\\HelloZip\\FM\\FileSizeUnit").GetProperty("Kind").GetString() == "Bogus",
                    "other bad entries survive replacing one bad key");
            }
            Equal(1u, new SettingsStore(new FileRegistryBackend(path)).Load().SmartExtractSingleMode,
                "replaced bad key loads as a valid value");

            Check(second.SetString("Software\\HelloZip\\Options", "EditorPath", @"C:\edit.exe"),
                "subsequent SetString still succeeds");
            using (var doc = ReadJson(path))
            {
                Check(doc.RootElement.GetProperty("Software\\HelloZip\\FontSettings\\Family").ValueKind == JsonValueKind.Null,
                    "bad entries remain after multiple writes");
                Check(doc.RootElement.GetProperty("Software\\HelloZip\\Options\\EditorPath").GetProperty("Value").GetString() ==
                      @"C:\edit.exe", "subsequent valid write persisted");
            }
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void FileSplitterVolumeValidation()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.SplitVolumes", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "data.bin");
            var original = new byte[5000];
            new Random(123).NextBytes(original);
            File.WriteAllBytes(source, original);

            var parts = Path.Combine(temp, "parts");
            Equal(3, FileSplitter.Split(source, parts, 2048), "three parts for volume validation");
            static string CopyParts(string sourceDir, string destDir)
            {
                Directory.CreateDirectory(destDir);
                foreach (var file in Directory.GetFiles(sourceDir))
                    File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
                return destDir;
            }

            // Stale higher-numbered volume: Split must refuse before creating the new, smaller set.
            var staleDir = Path.Combine(temp, "stale");
            Directory.CreateDirectory(staleDir);
            File.WriteAllBytes(Path.Combine(staleDir, "data.bin.004"), [0xAA, 0xBB]);
            ExpectIOException(() => FileSplitter.Split(source, staleDir, 2048), "stale higher-numbered volume rejected");
            Check(!File.Exists(Path.Combine(staleDir, "data.bin.001")), "no new .001 left behind on stale rejection");
            Check(!File.Exists(Path.Combine(staleDir, "data.bin.002")), "no new .002 left behind on stale rejection");
            Check(!File.Exists(Path.Combine(staleDir, "data.bin.003")), "no new .003 left behind on stale rejection");
            Check(File.Exists(Path.Combine(staleDir, "data.bin.004")), "stale volume itself is left untouched for inspection");

            // Existing in-range volume also refuses without creating earlier parts.
            var collideDir = Path.Combine(temp, "collide");
            Directory.CreateDirectory(collideDir);
            File.WriteAllBytes(Path.Combine(collideDir, "data.bin.002"), [0xCC]);
            ExpectIOException(() => FileSplitter.Split(source, collideDir, 2048), "existing in-range volume rejected before creating others");
            Check(!File.Exists(Path.Combine(collideDir, "data.bin.001")), "no .001 created when .002 collides");
            Check(File.ReadAllBytes(Path.Combine(collideDir, "data.bin.002")).SequenceEqual(new byte[] { 0xCC }),
                "colliding volume untouched");

            // Non-final volume shorter than the standard length.
            var shortFirst = CopyParts(parts, Path.Combine(temp, "short-first"));
            File.WriteAllBytes(Path.Combine(shortFirst, "data.bin.001"), new byte[2047]);
            var outShortFirst = Path.Combine(temp, "out-short-first.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(shortFirst, "data.bin.001"), outShortFirst),
                "first volume shorter than expected rejected");
            Check(!File.Exists(outShortFirst), "short first volume leaves no output");

            var shortMiddle = CopyParts(parts, Path.Combine(temp, "short-middle"));
            File.WriteAllBytes(Path.Combine(shortMiddle, "data.bin.002"), new byte[100]);
            var outShortMiddle = Path.Combine(temp, "out-short-middle.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(shortMiddle, "data.bin.001"), outShortMiddle),
                "short middle volume rejected");
            Check(!File.Exists(outShortMiddle), "short middle volume leaves no output");

            // Zero-length middle and zero-length last volumes.
            var zeroMiddle = CopyParts(parts, Path.Combine(temp, "zero-middle"));
            File.WriteAllBytes(Path.Combine(zeroMiddle, "data.bin.002"), []);
            var outZeroMiddle = Path.Combine(temp, "out-zero-middle.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(zeroMiddle, "data.bin.001"), outZeroMiddle),
                "zero-byte middle volume rejected");
            Check(!File.Exists(outZeroMiddle), "zero middle volume leaves no output");

            var zeroLast = CopyParts(parts, Path.Combine(temp, "zero-last"));
            File.WriteAllBytes(Path.Combine(zeroLast, "data.bin.003"), []);
            var outZeroLast = Path.Combine(temp, "out-zero-last.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(zeroLast, "data.bin.001"), outZeroLast),
                "zero-byte last volume rejected");
            Check(!File.Exists(outZeroLast), "zero last volume leaves no output");

            // Final volume larger than the standard volume length (stale/extra data).
            var twoParts = Path.Combine(temp, "two");
            Equal(2, FileSplitter.Split(source, twoParts, 3000), "two-part split");
            var bigLast = CopyParts(twoParts, Path.Combine(temp, "big-last"));
            var bigLastPath = Path.Combine(bigLast, "data.bin.002");
            using (var append = new FileStream(bigLastPath, FileMode.Append, FileAccess.Write, FileShare.None))
                append.Write(new byte[1500]);
            Equal(3500L, new FileInfo(bigLastPath).Length, "last volume oversized fixture");
            var outBigLast = Path.Combine(temp, "out-big-last.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(bigLast, "data.bin.001"), outBigLast),
                "final volume larger than standard volume rejected");
            Check(!File.Exists(outBigLast), "oversized last volume leaves no output");

            // Empty source: Split produces one zero-byte .001 and Combine round-trips it to an
            // empty output. An empty .001 followed by .002+ is still rejected.
            var emptySource = Path.Combine(temp, "empty.bin");
            File.WriteAllBytes(emptySource, []);
            var emptyParts = Path.Combine(temp, "empty-parts");
            Equal(1, FileSplitter.Split(emptySource, emptyParts, 2048), "empty source splits to one volume");
            var emptyVolume = Path.Combine(emptyParts, "empty.bin.001");
            Check(File.Exists(emptyVolume) && new FileInfo(emptyVolume).Length == 0, "empty .001 is zero bytes");
            Check(!File.Exists(Path.Combine(emptyParts, "empty.bin.002")), "empty source produces no .002");
            var emptyOut = Path.Combine(temp, "empty-restored.bin");
            FileSplitter.Combine(emptyVolume, emptyOut);
            Check(File.Exists(emptyOut) && new FileInfo(emptyOut).Length == 0, "single empty .001 combines to an empty file");

            var emptyWithStale = Path.Combine(temp, "empty-with-stale");
            Directory.CreateDirectory(emptyWithStale);
            File.WriteAllBytes(Path.Combine(emptyWithStale, "empty.bin.001"), []);
            File.WriteAllBytes(Path.Combine(emptyWithStale, "empty.bin.002"), [1]);
            var outEmptyWithStale = Path.Combine(temp, "out-empty-with-stale.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(emptyWithStale, "empty.bin.001"), outEmptyWithStale),
                "empty .001 with a following .002 is rejected");
            Check(!File.Exists(outEmptyWithStale), "empty .001 with stale .002 leaves no output");

            // Valid multi-volume set still combines, and an existing output is never overwritten.
            var okOut = Path.Combine(temp, "ok.bin");
            FileSplitter.Combine(Path.Combine(parts, "data.bin.001"), okOut);
            Check(original.SequenceEqual(File.ReadAllBytes(okOut)), "valid three-volume set combines correctly after validation");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void FileSplitterTransactionalSafety()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.SplitTransactional", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "data.bin");
            var original = new byte[5000];
            new Random(77).NextBytes(original);
            File.WriteAllBytes(source, original);
            var parts = Path.Combine(temp, "parts");
            Equal(3, FileSplitter.Split(source, parts, 2048), "transactional fixture split");
            var manifest = Path.Combine(parts, "data.bin.hz-parts.json");
            Check(File.Exists(manifest), "Split writes the completion manifest");
            Check(manifest.EndsWith(".hz-parts.json", StringComparison.Ordinal), "manifest has a distinct name");
            Check(!Directory.EnumerateFiles(parts, "*.hz-vol-*").Any() && !Directory.EnumerateFiles(parts, "*.hz-manifest-*.tmp").Any(),
                "successful Split leaves no staging files");

            static string CopySet(string sourceDir, string destDir, bool includeManifest)
            {
                Directory.CreateDirectory(destDir);
                foreach (var file in Directory.GetFiles(sourceDir))
                {
                    var name = Path.GetFileName(file);
                    if (!includeManifest && name.EndsWith(".hz-parts.json", StringComparison.Ordinal))
                        continue;
                    File.Copy(file, Path.Combine(destDir, name));
                }
                return destDir;
            }

            // A truncated final volume changed length: the manifest must catch it before publish.
            var truncated = CopySet(parts, Path.Combine(temp, "truncated"), includeManifest: true);
            File.WriteAllBytes(Path.Combine(truncated, "data.bin.003"), new byte[100]);
            var truncatedOut = Path.Combine(temp, "truncated-out.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(truncated, "data.bin.001"), truncatedOut),
                "truncated final volume is rejected by the manifest length check");
            Check(!File.Exists(truncatedOut), "truncated volume leaves no final output");
            Check(!Directory.EnumerateFiles(temp, "*.hz-merge-*").Any(), "truncated volume leaves no merge staging file");

            // Same-length corruption: the manifest SHA-256 must catch content damage.
            var corrupt = CopySet(parts, Path.Combine(temp, "corrupt"), includeManifest: true);
            var corruptPart = Path.Combine(corrupt, "data.bin.002");
            var corruptBytes = File.ReadAllBytes(corruptPart);
            corruptBytes[0] ^= 0x5A;
            File.WriteAllBytes(corruptPart, corruptBytes);
            var corruptOut = Path.Combine(temp, "corrupt-out.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(corrupt, "data.bin.001"), corruptOut),
                "same-length corruption is rejected by the manifest SHA-256");
            Check(!File.Exists(corruptOut), "corrupt volume leaves no final output");
            Check(!Directory.EnumerateFiles(temp, "*.hz-merge-*").Any(), "corrupt volume leaves no merge staging file");

            // A pre-existing manifest is never silently mixed with a new split.
            var mixed = CopySet(parts, Path.Combine(temp, "mixed"), includeManifest: true);
            foreach (var name in new[] { "data.bin.001", "data.bin.002", "data.bin.003" })
                File.Delete(Path.Combine(mixed, name));
            ExpectIOException(() => FileSplitter.Split(source, mixed, 2048),
                "an orphaned manifest blocks a new split instead of producing mixed metadata");
            Check(File.Exists(Path.Combine(mixed, "data.bin.hz-parts.json")), "orphaned manifest is preserved");
            Check(!File.Exists(Path.Combine(mixed, "data.bin.001")) && !Directory.EnumerateFiles(mixed, "*.hz-vol-*").Any(),
                "manifest-collision rejection leaves no new volumes or staging files");

            // Legacy sets without a manifest remain readable when the last volume is shorter.
            var legacy = CopySet(parts, Path.Combine(temp, "legacy"), includeManifest: false);
            var legacyOut = Path.Combine(temp, "legacy-out.bin");
            FileSplitter.Combine(Path.Combine(legacy, "data.bin.001"), legacyOut);
            Check(original.SequenceEqual(File.ReadAllBytes(legacyOut)), "legacy shorter-last set combines byte-for-byte");

            // A legacy full-sized final volume may be missing trailing volumes; never silently
            // produce a truncated merge for a multi-volume set.
            var ambiguousSource = Path.Combine(temp, "ambiguous.bin");
            var ambiguousBytes = new byte[4096];
            new Random(78).NextBytes(ambiguousBytes);
            File.WriteAllBytes(ambiguousSource, ambiguousBytes);
            var ambiguousParts = Path.Combine(temp, "ambiguous-parts");
            Equal(2, FileSplitter.Split(ambiguousSource, ambiguousParts, 2048), "ambiguous fixture split");
            var ambiguousLegacy = Path.Combine(temp, "ambiguous-legacy");
            Directory.CreateDirectory(ambiguousLegacy);
            File.Copy(Path.Combine(ambiguousParts, "ambiguous.bin.001"), Path.Combine(ambiguousLegacy, "ambiguous.bin.001"));
            File.Copy(Path.Combine(ambiguousParts, "ambiguous.bin.002"), Path.Combine(ambiguousLegacy, "ambiguous.bin.002"));
            var ambiguousOut = Path.Combine(temp, "ambiguous-out.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(ambiguousLegacy, "ambiguous.bin.001"), ambiguousOut),
                "legacy full-sized last volume without manifest fails closed");
            Check(!File.Exists(ambiguousOut), "ambiguous legacy set leaves no truncated output");

            // A missing volume followed by a higher-numbered stale fragment is a broken set even
            // when the manifest's declared count still matches the contiguous prefix. The gap
            // scan used to live only in the legacy branch.
            var gapped = CopySet(parts, Path.Combine(temp, "gapped"), includeManifest: true);
            File.WriteAllBytes(Path.Combine(gapped, "data.bin.005"), new byte[2048]);
            var gappedOut = Path.Combine(temp, "gapped-out.bin");
            ExpectIOException(() => FileSplitter.Combine(Path.Combine(gapped, "data.bin.001"), gappedOut),
                "a manifest set with a gap and a stray higher volume must not combine");
            Check(!File.Exists(gappedOut), "gapped manifest set leaves no output");

            // Legal long leaves (up to 255 characters) must still work: staging names are short
            // random leaves, not the final leaf plus a fixed suffix.
            var longNameSource = Path.Combine(temp, new string('n', 230) + ".bin");
            File.WriteAllBytes(longNameSource, new byte[4096]);
            var longParts = Path.Combine(temp, "long-parts");
            Equal(2, FileSplitter.Split(longNameSource, longParts, 2048), "a 230-character leaf still splits");
            var longOut = Path.Combine(temp, new string('o', 230) + ".out");
            FileSplitter.Combine(Path.Combine(longParts, new string('n', 230) + ".bin.001"), longOut);
            Check(File.ReadAllBytes(longOut).AsSpan().SequenceEqual(new byte[4096]),
                "a 230-character combine output roundtrips");

            // Cancellation and progress failures must clean up staging; an already-requested
            // cancel leaves no final volume at all.
            var cancelDir = Path.Combine(temp, "cancel-parts");
            using (var control = new ArchiveControl())
            {
                control.Cancel();
                var canceled = false;
                try { FileSplitter.Split(source, cancelDir, 2048, control: control); }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled, "pre-canceled Split throws OperationCanceledException");
                Check(!Directory.Exists(cancelDir) || !Directory.EnumerateFileSystemEntries(cancelDir).Any(),
                    "pre-canceled Split leaves no volumes, manifest or staging");
            }

            var throwingDir = Path.Combine(temp, "throwing-parts");
            var splitThrown = false;
            try
            {
                FileSplitter.Split(source, throwingDir, 2048, progress: (done, _, _) =>
                {
                    if (done >= 2048) throw new InvalidOperationException("stop split");
                });
            }
            catch (InvalidOperationException) { splitThrown = true; }
            Check(splitThrown, "Split surfaces a progress callback failure");
            Check(!Directory.Exists(throwingDir) || !Directory.EnumerateFileSystemEntries(throwingDir).Any(),
                "Split failure removes staged volumes and manifest, leaving no final part");

            using (var cancelCombine = new ArchiveControl())
            {
                cancelCombine.Cancel();
                var cancelOut = Path.Combine(temp, "cancel-combine.bin");
                var canceled = false;
                try { FileSplitter.Combine(Path.Combine(parts, "data.bin.001"), cancelOut, control: cancelCombine); }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled, "pre-canceled Combine throws OperationCanceledException");
                Check(!File.Exists(cancelOut) && !Directory.EnumerateFiles(temp, "*.hz-merge-*").Any(),
                    "pre-canceled Combine leaves neither output nor staging");
            }

            var throwingOut = Path.Combine(temp, "throwing-combine.bin");
            var combineThrown = false;
            try
            {
                FileSplitter.Combine(Path.Combine(parts, "data.bin.001"), throwingOut,
                    progress: (_, _, _) => throw new InvalidOperationException("stop combine"));
            }
            catch (InvalidOperationException) { combineThrown = true; }
            Check(combineThrown, "Combine surfaces a progress callback failure");
            Check(!File.Exists(throwingOut) && !Directory.EnumerateFiles(temp, "*.hz-merge-*").Any(),
                "Combine failure removes its staging file and never publishes a partial output");

            // An output created during Combine is preserved; publish is no-replace and staging is removed.
            var racedOut = Path.Combine(temp, "raced-combine.bin");
            var createdRaceSentinel = false;
            var raceThrown = false;
            try
            {
                FileSplitter.Combine(Path.Combine(parts, "data.bin.001"), racedOut, progress: (_, _, _) =>
                {
                    if (!createdRaceSentinel)
                    {
                        File.WriteAllText(racedOut, "foreign sentinel");
                        createdRaceSentinel = true;
                    }
                });
            }
            catch (IOException) { raceThrown = true; }
            Check(createdRaceSentinel && raceThrown, "Combine rejects an output that appeared during reading");
            Check(File.Exists(racedOut) && File.ReadAllText(racedOut) == "foreign sentinel",
                "concurrently created Combine output is preserved");
            Check(!Directory.EnumerateFiles(temp, "*.hz-merge-*").Any(), "raced Combine removes its staging file");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void SfxBuilderStrictValidation()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.SfxStrict", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var validBytes = File.ReadAllBytes(FindValidPeForTests());

            // 7zCon.sfx is the console bare stub and is accepted.
            var conStub = Path.Combine(temp, "7zCon.sfx");
            File.WriteAllBytes(conStub, validBytes);
            Check(SfxBuilder.IsValidSfxStub(conStub, out var conReason) && conReason is null,
                "bare console stub 7zCon.sfx accepted: " + conReason);

            // File-name aliases with the same known bare stems are accepted; a valid PE under any
            // other name (e.g. a renamed setup stub or an ordinary application) is rejected.
            foreach (var name in new[] { "7z.exe", "7zCon.EXE", "7Z.SFX" })
            {
                var alias = Path.Combine(temp, name);
                File.WriteAllBytes(alias, validBytes);
                Check(SfxBuilder.IsValidSfxStub(alias, out var aliasReason) && aliasReason is null,
                    $"known bare SFX filename accepted: {name} ({aliasReason})");
            }
            foreach (var name in new[] { "apphost.exe", "renamed-setup.sfx", "7z.dll", "7zSD-renamed.exe" })
            {
                var wrongName = Path.Combine(temp, name);
                File.WriteAllBytes(wrongName, validBytes);
                Check(SfxBuilder.IsValidPeStub(wrongName, out _), $"{name} is still a valid PE module");
                Check(!SfxBuilder.IsValidSfxStub(wrongName, out var wrongReason) && wrongReason is not null,
                    $"non-whitelist SFX module filename rejected: {name}");
            }

            // All setup/installer stub naming variants are rejected as bare SFX stubs.
            foreach (var name in new[] { "7zS.sfx", "7zSD_All_x64.sfx", "7zS2.sfx", "7zSD_Protect.sfx" })
            {
                var path = Path.Combine(temp, name);
                File.WriteAllBytes(path, validBytes);
                Check(SfxBuilder.IsValidPeStub(path, out _), $"{name} is a valid PE module");
                Check(!SfxBuilder.IsValidSfxStub(path, out var setupReason) && setupReason is not null,
                    $"{name} rejected as bare SFX stub");
            }

            var appBase = Path.Combine(temp, "app");
            var engineDir = Path.Combine(appBase, "engine");
            Directory.CreateDirectory(engineDir);
            File.WriteAllBytes(Path.Combine(engineDir, "7zCon.sfx"), validBytes);
            Equal(Path.Combine(engineDir, "7zCon.sfx"), SfxBuilder.FindDefaultModule(appBase),
                "default lookup falls back to 7zCon.sfx when 7z.sfx is absent");
            File.WriteAllBytes(Path.Combine(engineDir, "7z.sfx"), validBytes);
            Equal(Path.Combine(engineDir, "7z.sfx"), SfxBuilder.FindDefaultModule(appBase),
                "default lookup prefers 7z.sfx");

            // deleteSourceArchive only removes the archive, never the module or the output.
            var archive = Path.Combine(temp, "payload.7z");
            var payload = Encoding.UTF8.GetBytes("payload-for-delete-source");
            File.WriteAllBytes(archive, payload);
            var bareStub = Path.Combine(temp, "7z.sfx");
            File.WriteAllBytes(bareStub, validBytes);
            var outExe = Path.Combine(temp, "delete-source.exe");
            SfxBuilder.Build(archive, outExe, bareStub, deleteSourceArchive: true);
            Check(!File.Exists(archive), "source archive deleted when requested");
            Check(File.Exists(outExe), "output SFX exists");
            Check(File.ReadAllBytes(bareStub).SequenceEqual(validBytes), "module survives deleteSourceArchive");
            var combined = File.ReadAllBytes(outExe);
            Check(combined.AsSpan(0, validBytes.Length).SequenceEqual(validBytes), "combined SFX has module prefix");
            Check(combined.AsSpan(validBytes.Length).SequenceEqual(payload), "combined SFX has payload suffix");

            // Case-insensitive same-path detection for output == archive.
            var archive2 = Path.Combine(temp, "case-payload.7z");
            File.WriteAllBytes(archive2, payload);
            var threwCase = false;
            try { SfxBuilder.Build(archive2, archive2.ToUpperInvariant(), bareStub); }
            catch (InvalidOperationException) { threwCase = true; }
            Check(threwCase, "case-insensitive output == archive rejected");
            Check(File.ReadAllBytes(archive2).SequenceEqual(payload), "case-conflict archive untouched");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void PathSafetyAndTreeCopy()
    {
        Check(PathSafety.IsSamePath(@"C:\Foo\", @"c:\foo"), "same path ignores case and trailing separator");
        Check(PathSafety.IsSamePath(@"C:\Foo\Bar", @"C:/foo/bar"), "same path normalizes forward slashes");
        Check(!PathSafety.IsSamePath(@"C:\foo", @"C:\foobar"), "same path rejects prefix-only match");
        Check(!PathSafety.IsSamePath(null, @"C:\foo"), "same path null is false");
        Check(PathSafety.IsSameOrDescendant(@"C:\foo", @"C:\foo"), "same path is same-or-descendant");

        // NTFS hard links are a second name for the same file; IsSamePath must see through the
        // different spelling so output==input guards hold.
        var hardRoot = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.HardLink", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hardRoot);
        try
        {
            var original = Path.Combine(hardRoot, "real.txt");
            File.WriteAllText(original, "identity");
            var alias = Path.Combine(hardRoot, "alias.txt");
            if (CreateHardLinkW(alias, original, IntPtr.Zero))
            {
                Check(PathSafety.IsSamePath(original, alias), "hard-linked files are the same path identity");
                Check(!PathSafety.IsSamePath(original, Path.Combine(hardRoot, "other.txt")),
                    "a missing or unrelated sibling is not the same path");
            }
        }
        finally
        {
            CleanupRoot(hardRoot);
        }
        Check(PathSafety.IsSameOrDescendant(@"C:\foo\bar", @"C:\foo"), "direct child is descendant");
        Check(PathSafety.IsSameOrDescendant(@"C:\foo\bar\baz.txt", @"C:\foo\"), "deep child with trailing root separator");
        Check(PathSafety.IsSameOrDescendant(@"C:\foo", @"C:\foo\"), "same path with trailing root separator");
        Check(!PathSafety.IsSameOrDescendant(@"C:\foobar", @"C:\foo"), "sibling with shared prefix is not descendant");
        Check(!PathSafety.IsSameOrDescendant(@"C:\foo2\bar", @"C:\foo"), "sibling prefix child is not descendant");
        Check(PathSafety.IsSameOrDescendant(@"C:\", @"C:\"), "drive root is its own descendant");
        Check(PathSafety.IsSameOrDescendant(@"C:\anything", @"C:\"), "child of drive root is descendant");
        Check(!PathSafety.IsSameOrDescendant(null, @"C:\foo"), "descendant null candidate is false");

        // Win32 aliases: extended/device prefixes, UNC forms and per-segment trailing spaces/dots
        // must all compare as the same path without the paths needing to exist.
        Check(PathSafety.IsSamePath(@"\\?\C:\work\src", @"C:\work\src"), "\\\\?\\ drive prefix alias");
        Check(PathSafety.IsSamePath(@"\\.\C:\work\src", @"C:\work\src"), "\\\\.\\ device prefix alias");
        Check(PathSafety.IsSamePath(@"\\?\UNC\server\share\work\src", @"\\server\share\work\src"),
            "\\\\?\\UNC prefix alias");
        Check(PathSafety.IsSamePath(@"\\.\UNC\server\share\work\src", @"\\server\share\work\src"),
            "\\\\.\\UNC prefix alias");
        Check(PathSafety.IsSamePath(@"\\?\C:\work\src\..\other", @"C:\work\other"),
            "dot-dot resolved inside extended prefix");
        Check(PathSafety.IsSamePath(@"C:\work\src ", @"C:\work\src"), "trailing space alias");
        Check(PathSafety.IsSamePath(@"C:\work\src.", @"C:\work\src"), "trailing dot alias");
        Check(PathSafety.IsSamePath(@"C:\work\src . ", @"C:\work\src"), "trailing spaces/dots alias");
        Check(PathSafety.IsSamePath(@"C:\work\src. \file.txt", @"C:\work\src\file.txt"),
            "trailing space/dot on middle segment alias");
        Check(PathSafety.IsSamePath(@"\\?\C:\work\src ", @"C:\work\src"), "extended prefix with trailing space alias");
        Check(PathSafety.IsSameOrDescendant(@"\\?\C:\work\src\file.txt", @"C:\work\src"),
            "extended-prefix descendant");
        Check(PathSafety.IsSameOrDescendant(@"\\?\C:\work\src \file.txt", @"C:\work\src "),
            "descendant under trailing-space root");
        Check(PathSafety.IsSameOrDescendant(@"\\?\UNC\server\share\work\src\file.txt", @"\\server\share\work\src"),
            "extended-UNC descendant");
        Check(!PathSafety.IsSameOrDescendant(@"\\?\C:\work\src2", @"C:\work\src"),
            "extended-prefix sibling with shared prefix is not descendant");
        Check(PathSafety.IsSameOrDescendant(@"\\server\share\work\src", @"\\server\share"),
            "child of UNC share root");
        Check(!PathSafety.IsSameOrDescendant(@"\\server\share2\work\src", @"\\server\share"),
            "sibling UNC share is not descendant");

        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Tree", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "source");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "root.txt"), "root");
            var docs = Path.Combine(source, "docs");
            Directory.CreateDirectory(docs);
            File.WriteAllText(Path.Combine(docs, "readme.md"), "hello 中文");
            var empty = Path.Combine(source, "empty");
            Directory.CreateDirectory(empty);

            // Self and self-subdirectory destinations are rejected before creating anything.
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, source), "copy to self rejected");
            var selfChild = Path.Combine(source, "copy-here");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, selfChild), "copy into own subdirectory rejected");
            Check(!Directory.Exists(selfChild), "rejected self-subdirectory destination not created");
            var selfChild2 = Path.Combine(source, "docs", "nested", "copy");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, selfChild2), "copy into deeper own subdirectory rejected");
            Check(!Directory.Exists(Path.Combine(source, "docs", "nested")), "rejected deep self-subdirectory not created");

            // Win32 alias spellings of self/descendant destinations must be rejected too.
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, @"\\?\" + source),
                "extended-prefix same-path destination rejected");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, @"\\.\" + source),
                "device-prefix same-path destination rejected");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, source + " "),
                "trailing-space same-path destination rejected");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, source + "."),
                "trailing-dot same-path destination rejected");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, @"\\?\" + Path.Combine(source, "child") + " . "),
                "extended-prefix child alias destination rejected");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, Path.Combine(source, "child") + " . "),
                "trailing-space/dot child alias destination rejected");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, @"\\?\" + Path.Combine(source, "child")),
                "extended-prefix child destination rejected");
            Check(!Directory.Exists(Path.Combine(source, "child")), "alias self-copy destinations not created");

            // Existing destination (file or directory) is rejected without touching it.
            var existingDir = Path.Combine(temp, "existing");
            Directory.CreateDirectory(existingDir);
            File.WriteAllText(Path.Combine(existingDir, "keep.txt"), "keep");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, existingDir), "existing destination directory rejected");
            Check(File.ReadAllText(Path.Combine(existingDir, "keep.txt")) == "keep", "existing destination untouched");
            var existingFile = Path.Combine(temp, "existing-file");
            File.WriteAllText(existingFile, "file");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, existingFile), "existing destination file rejected");
            Equal("file", File.ReadAllText(existingFile), "existing file untouched");

            // Normal recursive copy copies files and preserves the directory layout.
            var destination = Path.Combine(temp, "destination");
            FileTreeCopier.CopyDirectory(source, destination);
            Equal("root", File.ReadAllText(Path.Combine(destination, "root.txt")), "root file copied");
            Equal("hello 中文", File.ReadAllText(Path.Combine(destination, "docs", "readme.md")), "nested file copied");
            Check(Directory.Exists(Path.Combine(destination, "empty")), "empty directory copied");

            // Missing source fails clearly.
            var missingThrew = false;
            try { FileTreeCopier.CopyDirectory(Path.Combine(temp, "missing-source"), Path.Combine(temp, "never")); }
            catch (DirectoryNotFoundException) { missingThrew = true; }
            Check(missingThrew, "missing source directory rejected");

            // Reparse points anywhere in the source tree are rejected when a junction can be
            // created in this environment.
            var external = Path.Combine(temp, "external");
            Directory.CreateDirectory(external);
            File.WriteAllText(Path.Combine(external, "secret.txt"), "external");
            var junction = Path.Combine(source, "junction");
            if (TryCreateJunction(junction, external))
            {
                Check((File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0, "junction fixture is a reparse point");
                var withJunctionDestination = Path.Combine(temp, "copy-with-junction");
                ExpectIOException(() => FileTreeCopier.CopyDirectory(source, withJunctionDestination),
                    "source tree containing a junction is rejected");
                Check(!Directory.Exists(withJunctionDestination), "reparse rejection leaves no partial destination");
                Check(!File.Exists(Path.Combine(withJunctionDestination, "junction", "secret.txt")),
                    "junction target content was not copied");
                Check(File.ReadAllText(Path.Combine(external, "secret.txt")) == "external", "junction target untouched");
            }
            else
            {
                Console.WriteLine("  (junction creation unavailable; reparse rejection covered by code inspection only)");
            }

            // A junction alias pointing at the source tree must not bypass self/descendant checks:
            // canonicalizing the final path resolves the alias before comparing.
            var realForAlias = Path.Combine(temp, "real-for-alias");
            Directory.CreateDirectory(realForAlias);
            File.WriteAllText(Path.Combine(realForAlias, "inside.txt"), "inside");
            var aliasForReal = Path.Combine(temp, "alias-for-real");
            if (TryCreateJunction(aliasForReal, realForAlias))
            {
                Check(PathSafety.IsSameOrDescendant(Path.Combine(aliasForReal, "child.txt"), realForAlias),
                    "junction alias is canonicalized as descendant of the real directory");
                Check(PathSafety.IsSamePath(aliasForReal, realForAlias),
                    "junction alias is canonicalized as the same directory");
                ExpectIOException(() => FileTreeCopier.CopyDirectory(realForAlias, Path.Combine(aliasForReal, "copy")),
                    "copy through a junction alias into the source subtree is rejected");
                Check(!Directory.Exists(Path.Combine(realForAlias, "copy")),
                    "junction alias rejection creates no destination");
            }
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void CoreAbiContracts()
    {
        Equal(3u, Engine.SupportedAbiVersion, "managed wrapper supports engine ABI 3");
        Check(typeof(ArchiveCallbacks).GetProperty("FileCommitted") is not null, "ArchiveCallbacks.FileCommitted exposed");

        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var assembly = typeof(Engine).Assembly;
        var nativeMethods = assembly.GetType("HelloZip.Core.Interop.NativeMethods");
        Check(nativeMethods is not null, "NativeMethods interop type exists");
        var extractEx = nativeMethods!.GetMethod("HZ_ExtractArchiveEx", flags);
        Check(extractEx is not null, "HZ_ExtractArchiveEx P/Invoke declared");
        Equal(13, extractEx!.GetParameters().Length, "HZ_ExtractArchiveEx has 13 parameters (matches native header)");
        var bridge = assembly.GetType("HelloZip.Core.Interop.NativeCallbackBridge");
        var createCommitted = bridge?.GetMethod("CreateFileCommitted", flags);
        Check(createCommitted is not null, "NativeCallbackBridge.CreateFileCommitted exists");
        Equal(2, createCommitted!.GetParameters().Length, "CreateFileCommitted takes handler and out callback");

        var control = new ArchiveControl();
        control.Cancel();
        Check(control.IsCancellationRequested, "ArchiveControl cancellation flag");
        control.Pause();
        Check(control.IsPaused, "ArchiveControl pause flag");
        control.Resume();
        Check(!control.IsPaused, "ArchiveControl resume");
        control.Dispose();
        Check(control.IsDisposed, "ArchiveControl reports disposed");
        var threw = false;
        try { _ = control.IsCancellationRequested; }
        catch (ObjectDisposedException) { threw = true; }
        Check(threw, "ArchiveControl property access after Dispose throws ObjectDisposedException");
    }

    private static void ExpectIOException(Action action, string message)
    {
        try
        {
            action();
        }
        catch (IOException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new Exception($"Assertion failed ({message}): expected IOException, got {ex.GetType().Name}: {ex.Message}");
        }
        throw new Exception("Assertion failed: " + message + " (no exception thrown)");
    }

    private static void ZoneIdHelperLongPath()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.ZoneLong", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var archive = Path.Combine(temp, "zone.zip");
            File.WriteAllText(archive, "stub");
            File.WriteAllText(archive + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", Encoding.ASCII);

            var deep = temp;
            for (var i = 0; i < 6; i++)
                deep = Path.Combine(deep, "long_dir_segment_" + new string('z', 24) + "_" + i);
            Directory.CreateDirectory(@"\\?\" + deep);
            var file = Path.Combine(deep, "payload.txt");
            Check(file.Length > 260, $"expected path > 260 chars, got {file.Length}");
            File.WriteAllText(@"\\?\" + file, "content");

            Equal(0, ZoneIdHelper.PropagateToFiles(archive, [file], 1), "Zone.Identifier must propagate on >260 char paths");
            var read = ZoneIdHelper.ReadZoneStream(file);
            Check(read is not null && Encoding.ASCII.GetString(read).Contains("ZoneId=3", StringComparison.Ordinal),
                "ReadZoneStream must read >260 char paths");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void ArchiveOptionBuilderRejectsSeparators()
    {
        foreach (var bad in new[] { "x=1;append=1", "x=1\nappend=1", "x=1\rappend=1" })
        {
            var threw = false;
            try { _ = ArchiveOptionBuilder.Build("7z", "5", "LZMA2", null, null, true, null, null, null, bad); }
            catch (ArgumentException) { threw = true; }
            Check(threw, $"customParameters with separator must throw ArgumentException: {bad}");
        }
    }

    private static void DeleteSourceToRecycleBinDefaults()
    {
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        const string opt = "Software\\HelloZip\\Options";

        // HZ-03: fresh installs, upgrades with a missing value and the POCO default must all
        // keep the historical recoverable Recycle Bin behavior.
        Check(new HelloZipSettings().DeleteSourceToRecycleBin, "HelloZipSettings default recycles source files");
        Check(store.Load().DeleteSourceToRecycleBin, "missing stored value defaults to recycle bin");
        backend.SetDWord(opt, "CompressSingleArchive", 1); // unrelated option present, new value still missing
        Check(store.Load().DeleteSourceToRecycleBin, "existing old profile without the new value defaults to recycle bin");

        // Only an explicit stored 0 opts into permanent deletion, and that opt-out round-trips.
        backend.SetDWord(opt, "DeleteSourceToRecycleBin", 0);
        Check(!store.Load().DeleteSourceToRecycleBin, "explicit stored 0 selects permanent deletion");
        backend.SetDWord(opt, "DeleteSourceToRecycleBin", 1);
        Check(store.Load().DeleteSourceToRecycleBin, "explicit stored 1 selects recycle bin");
        var custom = new HelloZipSettings { DeleteSourceToRecycleBin = false };
        Check(store.Save(custom), "save explicit permanent deletion preference");
        Check(!store.Load().DeleteSourceToRecycleBin, "explicit opt-out persists");
        custom.DeleteSourceToRecycleBin = true;
        Check(store.Save(custom), "save recycle bin preference");
        Check(store.Load().DeleteSourceToRecycleBin, "explicit recycle bin choice persists");
    }

    private static void ZoneIdPropagatorPerFileAndThreaded()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.ZonePropagator", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var archive = Path.Combine(temp, "download.zip");
            File.WriteAllBytes(archive, [1, 2, 3]);
            const string zoneText = "[ZoneTransfer]\r\nZoneId=3\r\nZoneUrl=about:internet\r\n";
            File.WriteAllText(archive + ":Zone.Identifier", zoneText, Encoding.ASCII);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            // The zone bytes are cached at construction: the mode 2 propagator is built before
            // the source stream is changed and must keep writing the original bytes.
            var propagator = new ZoneIdPropagator(archive, 1);
            var propagatorMode2 = new ZoneIdPropagator(archive, 2);
            var noZoneArchive = Path.Combine(temp, "plain.zip");
            File.WriteAllBytes(noZoneArchive, [9]);
            var noZone = new ZoneIdPropagator(noZoneArchive, 1);
            Check(propagator.IsActive, "propagator with a zone stream is active");
            Check(propagatorMode2.IsActive, "mode 2 propagator with a zone stream is active");
            Check(!noZone.IsActive, "propagator without a zone stream is inactive");
            Check(!new ZoneIdPropagator(archive, 0).IsActive, "mode 0 propagator is inactive");
            var missing = Path.Combine(outDir, "missing.bin");
            Equal(0, noZone.Propagate(missing), "archive without a zone stream is a no-op even for a missing target");
            Equal(0, new ZoneIdPropagator(archive, 0).Propagate(missing), "mode 0 propagator never reports failures");

            var first = Path.Combine(outDir, "first.txt");
            File.WriteAllText(first, "one");
            Equal(0, propagator.Propagate(first), "first committed file propagates");
            Equal(zoneText, File.ReadAllText(first + ":Zone.Identifier"), "zone bytes written to first file");

            File.WriteAllText(archive + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=4\r\n", Encoding.ASCII);
            var second = Path.Combine(outDir, "second.txt");
            File.WriteAllText(second, "two");
            Equal(0, propagator.Propagate(second), "second committed file propagates");
            Equal(zoneText, File.ReadAllText(second + ":Zone.Identifier"), "zone bytes are read once and reused");

            // Per-file return value contract: 0 on success/skip/duplicate, 1 on failure.
            Equal(0, propagator.Propagate(first.ToUpperInvariant()), "duplicate normalized path is processed once and skipped");
            Equal(1, propagator.Propagate("   "), "blank path counts as one failure");
            Equal(1, propagator.Propagate(Path.Combine(outDir, "missing.bin")), "missing file counts as one failure");
            Equal(1, propagator.Propagate("bad\0path"), "invalid path counts as one failure");
            var directoryTarget = Path.Combine(outDir, "folder");
            Directory.CreateDirectory(directoryTarget);
            Equal(0, propagator.Propagate(directoryTarget), "directories are skipped, never marked or recursed");

            // Mode 2 filters by extension and uses the bytes cached at construction.
            var mode2Dir = Path.Combine(temp, "out-mode2");
            Directory.CreateDirectory(mode2Dir);
            var txt = Path.Combine(mode2Dir, "note.txt");
            var lnk = Path.Combine(mode2Dir, "shortcut.lnk");
            File.WriteAllText(txt, "x");
            File.WriteAllText(lnk, "x");
            Equal(0, propagatorMode2.Propagate(txt), "mode 2 skips non-eligible extension");
            Check(!File.Exists(txt + ":Zone.Identifier"), "mode 2 did not mark .txt");
            Equal(0, propagatorMode2.Propagate(lnk), "mode 2 marks eligible extension");
            Equal(zoneText, File.ReadAllText(lnk + ":Zone.Identifier"), "mode 2 uses cached original zone bytes");

            // Thread safety: concurrent Propagate calls for distinct committed files all succeed.
            var parallelDir = Path.Combine(temp, "out-parallel");
            Directory.CreateDirectory(parallelDir);
            var files = Enumerable.Range(0, 24).Select(i => Path.Combine(parallelDir, $"file-{i:D2}.txt")).ToArray();
            foreach (var file in files)
                File.WriteAllText(file, "payload");
            var failures = 0;
            Parallel.For(0, files.Length, i => Interlocked.Add(ref failures, propagator.Propagate(files[i])));
            Equal(0, failures, "concurrent per-file propagation reports no failures");
            foreach (var file in files)
                Equal(zoneText, File.ReadAllText(file + ":Zone.Identifier"), "concurrent propagation marked " + Path.GetFileName(file));

            // PropagateToFiles is a thin loop over the same propagator and keeps its contract.
            const string updatedZoneText = "[ZoneTransfer]\r\nZoneId=4\r\n";
            var third = Path.Combine(outDir, "third.txt");
            File.WriteAllText(third, "three");
            Equal(1, ZoneIdHelper.PropagateToFiles(archive, [Path.Combine(outDir, "gone.txt"), third, third], 1),
                "PropagateToFiles counts one failure for a missing path and dedupes the duplicate");
            Equal(updatedZoneText, File.ReadAllText(third + ":Zone.Identifier"), "PropagateToFiles reads the archive's current zone bytes");
            Equal(0, ZoneIdHelper.PropagateToFiles(archive, [Path.Combine(outDir, "gone.txt")], 0),
                "PropagateToFiles mode 0 returns 0 without reading anything");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void ArchiveOptionBuilderValidation()
    {
        // HZ-06: only 7z methods that actually accept the 'd' property advertise a dictionary.
        foreach (var unsupported in new[] { "PPMd", "Deflate", "Deflate64", "Copy", "ppmd", "deflate64" })
        {
            Check(!ArchiveOptionBuilder.SupportsDictionary("7z", unsupported), "7z must not advertise dictionary for " + unsupported);
            Check(!ArchiveOptionBuilder.SupportsDictionary("zip", unsupported), "zip must not advertise dictionary for " + unsupported);
        }
        foreach (var supported in new[] { "LZMA", "LZMA2", "ZSTD", "BZip2", "BROTLI", "LZ4", "LZ5", "LIZARD", "lzma2", "zstd", "bzip2" })
            Check(ArchiveOptionBuilder.SupportsDictionary("7z", supported), "7z supports dictionary for " + supported);
        foreach (var supported in new[] { "BZip2", "LZMA", "XZ", "xz" })
            Check(ArchiveOptionBuilder.SupportsDictionary("zip", supported), "zip supports dictionary for " + supported);
        Check(!ArchiveOptionBuilder.SupportsDictionary("zip", "ZSTD"), "zip does not advertise dictionary for ZSTD (single-kernel Option B)");
        foreach (var stream in new[] { "bzip2", "xz", "zstd", "brotli", "lz4", "lz5", "lizard" })
            Check(ArchiveOptionBuilder.SupportsDictionary(stream, "anything"), "stream format accepts dictionary: " + stream);
        Check(!ArchiveOptionBuilder.SupportsDictionary("tar", "pax"), "tar has no dictionary option");
        Check(!ArchiveOptionBuilder.SupportsDictionary("7z", null), "null method does not advertise dictionary for 7z");

        // HZ-13 validators: only positive size values in the engine's accepted units.
        foreach (var ok in new[] { "16m", "1g", "64k", "1t", "128", "16M", " 16m " })
        {
            Check(ArchiveOptionBuilder.IsValidDictionaryValue(ok), "valid dictionary value: " + ok);
            Check(ArchiveOptionBuilder.IsValidVolumeValue(ok), "valid volume value: " + ok);
        }
        foreach (var okVolume in new[] { "off", "none", "0", "OFF", "None", "448k" })
            Check(ArchiveOptionBuilder.IsValidVolumeValue(okVolume), "valid volume sentinel: " + okVolume);
        foreach (var bad in new[]
                 {
                     null, "", " ", "0", "0m", "off", "none", "16m;overwrite=1", "16m;append=1", "16m\r\n",
                     "16m\noverwrite=1", "16m\r", "-1m", "1.5m", "16mb", "abc", "m", "16m raw=1",
                     "99999999999999999999t", "16;m",
                 })
            Check(!ArchiveOptionBuilder.IsValidDictionaryValue(bad), "invalid dictionary value: " + (bad ?? "<null>"));
        foreach (var bad in new[]
                 {
                     null, "", " ", "10m;raw=1", "10m;overwrite=1", "10m;append=1", "10m\n", "10m\r",
                     "-1m", "1.5m", "10mb", "abc", "0m", "10m off", "99999999999999999999t",
                 })
            Check(!ArchiveOptionBuilder.IsValidVolumeValue(bad), "invalid volume value: " + (bad ?? "<null>"));
        foreach (var bad in new[] { "a;b", "a\nb", "a\rb", "raw=1;append=1" })
        {
            Check(ArchiveOptionBuilder.HasOptionSeparator(bad), "separator detected: " + bad.Replace("\r", "\\r").Replace("\n", "\\n"));
            Check(!ArchiveOptionBuilder.IsValidCustomParameters(bad), "custom parameters reject separator");
        }
        Check(!ArchiveOptionBuilder.HasOptionSeparator("x=1 y=2"), "ordinary value has no separator");
        Check(!ArchiveOptionBuilder.HasOptionSeparator(null), "null has no separator");
        Check(ArchiveOptionBuilder.IsValidCustomParameters("x=1 y=2"), "custom parameters without separators allowed");

        // Build: fixed HZ-06 behavior (no unsupported dict= for 7z) and defensive validation.
        foreach (var method in new[] { "PPMd", "Deflate", "Deflate64", "Copy" })
        {
            var built = ArchiveOptionBuilder.Build("7z", "5", method, "16m", null, true, null, null, null, null);
            Check(!built.Contains("dict=", StringComparison.Ordinal), $"Build must not emit dict= for 7z {method}: {built}");
            Check(built.Contains("method=" + method, StringComparison.Ordinal), "method is still forwarded: " + built);
        }
        foreach (var method in new[] { "LZMA", "LZMA2", "ZSTD", "BZip2", "BROTLI", "LZ4", "LZ5", "LIZARD" })
        {
            var built = ArchiveOptionBuilder.Build("7z", "5", method, "16m", null, true, null, null, null, null);
            Check(built.Contains("dict=16m", StringComparison.Ordinal), $"7z {method} keeps dict=16m: {built}");
        }
        Check(!ArchiveOptionBuilder.Build("zip", "5", "Deflate", "16m", null, false, null, null, null, null)
            .Contains("dict=", StringComparison.Ordinal), "zip Deflate does not emit dict=");
        Check(!ArchiveOptionBuilder.Build("zip", "5", "ZSTD", "16m", null, false, null, null, null, null)
            .Contains("dict=", StringComparison.Ordinal), "zip ZSTD does not emit dict= (single-kernel Option B)");
        Check(ArchiveOptionBuilder.Build("zip", "5", "LZMA", "16m", null, false, null, null, null, null)
            .Contains("dict=16m", StringComparison.Ordinal), "zip LZMA emits dict=16m");
        Check(ArchiveOptionBuilder.Build("7z", "5", "LZMA2", null, null, true, null, null, "off", null)
            .Contains("volume=off", StringComparison.Ordinal), "volume=off is forwarded");
        Check(ArchiveOptionBuilder.Build("7z", "5", "LZMA2", null, null, true, null, null, "10m", null)
            .Contains("volume=10m", StringComparison.Ordinal), "volume=10m is forwarded");

        ExpectArgumentException(
            () => ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "16m;overwrite=1", null, true, null, null, null, null),
            "dictionary containing ;overwrite=1 is rejected");
        ExpectArgumentException(
            () => ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "off", null, true, null, null, null, null),
            "dictionary 'off' is rejected");
        ExpectArgumentException(
            () => ArchiveOptionBuilder.Build("7z", "5", "LZMA2", null, null, true, null, null, "10m;raw=1", null),
            "volume containing ;raw=1 is rejected");
        ExpectArgumentException(
            () => ArchiveOptionBuilder.Build("7z", "5", "LZMA2", null, null, true, null, null, "10mb", null),
            "invalid volume format is rejected");
        ExpectArgumentException(
            () => ArchiveOptionBuilder.Build("7z", "5", "LZMA2;overwrite=1", null, null, true, null, null, null, null),
            "method containing separator is rejected");
        ExpectArgumentException(
            () => ArchiveOptionBuilder.Build("7z", "5\r", "LZMA2", null, null, true, null, null, null, null),
            "level containing CR is rejected");
        ExpectArgumentException(
            () => ArchiveOptionBuilder.Build("7z", "5", "LZMA2", null, null, true, null, null, null, "raw=1;append=1"),
            "custom parameters containing separator are rejected");
    }

    private static void SmartExtractPolicySafeDestinations()
    {
        // HZ-01: archive-derived folder names must never be dot segments, reserved names or
        // trailing dot/space aliases.
        Equal("normal", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\normal.zip"), "normal stem");
        Equal("normal", SmartExtractPolicy.GetSafeArchiveStem("normal.zip"), "bare normal stem");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\...zip"), "...zip stem '..' falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\...7z"), "...7z stem '..' falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\..zip"), "..zip stem '.' falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\.7z"), ".7z empty stem falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\....zip"), "trailing-dot stem falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\CON.zip"), "reserved device stem falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\archive .zip"), "trailing-space stem falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(null), "null archive path falls back");
        Equal("Extracted", SmartExtractPolicy.GetSafeArchiveStem(""), "empty archive path falls back");
        Equal("中文归档", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\中文归档.7z"), "unicode stem preserved");
        Equal("folder.name", SmartExtractPolicy.GetSafeArchiveStem(@"C:\work\folder.name.zip"), "inner dot preserved");
        Equal("Extracted", SmartExtractPolicy.GetGroupSubfolderName(@"C:\out\CON"), "reserved group folder name falls back");
        Equal("Extracted", SmartExtractPolicy.GetGroupSubfolderName(@"C:\out\bad. "), "trailing dot/space group folder name falls back");
        Equal("Group", SmartExtractPolicy.GetGroupSubfolderName(@"C:\out\Group"), "normal group folder name preserved");

        var baseOut = @"C:\Extract\Base";
        var root = Path.GetFullPath(baseOut);
        static void AssertStrictDescendant(string candidate, string expectedRoot, string label)
        {
            Check(PathSafety.IsSameOrDescendant(candidate, expectedRoot) && !PathSafety.IsSamePath(candidate, expectedRoot),
                $"{label} must be a strict descendant of {expectedRoot}: {candidate}");
        }

        // Single top-level folder (direct plan) writes into the base output itself.
        var directPlan = SmartExtractPolicy.Decide(false, false, new HelloZipSettings());
        Check(!directPlan.CreateSubFolder, "single top-level folder extracts directly");
        var directDestination = SmartExtractPolicy.ResolveExtractionDestination(
            baseOut, null, @"C:\work\normal.zip", directPlan.CreateSubFolder);
        Equal(root, Path.GetFullPath(directDestination), "direct extraction stays at the base output");

        foreach (var (archive, expectedLeaf) in new[]
                 {
                     (@"C:\work\normal.zip", "normal"),
                     (@"C:\work\...zip", "Extracted"),
                     (@"C:\work\...7z", "Extracted"),
                     (@"C:\work\..zip", "Extracted"),
                     (@"C:\work\.7z", "Extracted"),
                     (@"C:\work\....zip", "Extracted"),
                     (@"C:\work\中文归档.7z", "中文归档"),
                 })
        {
            var resolved = SmartExtractPolicy.ResolveExtractionDestination(baseOut, null, archive, createSubfolder: true);
            Equal(Path.GetFullPath(Path.Combine(baseOut, expectedLeaf)), resolved, "resolved destination for " + archive);
            AssertStrictDescendant(resolved, root, "destination for " + archive);
        }

        // Single CreateFolder mode and multi "always create folder" use the same safe resolution.
        var singleFolderPlan = SmartExtractPolicy.Decide(false, false,
            new HelloZipSettings { SmartExtractSingleMode = SmartExtractPolicy.SingleCreateFolder });
        Check(singleFolderPlan.CreateSubFolder, "single CreateFolder mode forces a subfolder");
        var evilResolved = SmartExtractPolicy.ResolveExtractionDestination(baseOut, null, @"C:\work\...zip", singleFolderPlan.CreateSubFolder);
        Equal(Path.GetFullPath(Path.Combine(baseOut, "Extracted")), evilResolved, "single CreateFolder + ...zip stays inside base");
        var multiPlan = SmartExtractPolicy.Decide(true, true, new HelloZipSettings { SmartExtractMultiMode = SmartExtractPolicy.MultiAlwaysCreateFolder });
        Check(multiPlan.CreateSubFolder && !multiPlan.GroupIntoFolder, "multi Always mode creates a subfolder");
        Equal(Path.GetFullPath(Path.Combine(baseOut, "Extracted")),
            SmartExtractPolicy.ResolveExtractionDestination(baseOut, null, @"C:\work\...7z", multiPlan.CreateSubFolder),
            "multi Always + ...7z stays inside base");

        // groupRoot: grouped multi-archive extraction must stay inside the chosen group folder.
        var groupedPlan = SmartExtractPolicy.Decide(true, true, new HelloZipSettings { SmartExtractGroupIntoFolder = true });
        Check(groupedPlan.CreateSubFolder && groupedPlan.GroupIntoFolder, "multi archive group plan");
        var groupRoot = @"C:\Extract\Base\Group";
        var groupFull = Path.GetFullPath(groupRoot);
        var groupedEvil = SmartExtractPolicy.ResolveExtractionDestination(baseOut, groupRoot, @"C:\work\...zip", groupedPlan.CreateSubFolder);
        Equal(Path.GetFullPath(Path.Combine(groupFull, "Extracted")), groupedEvil, "grouped ...zip fallback stays in groupRoot");
        AssertStrictDescendant(groupedEvil, groupFull, "grouped ...zip destination");
        var groupedNormal = SmartExtractPolicy.ResolveExtractionDestination(baseOut, groupRoot, @"C:\work\normal.zip", groupedPlan.CreateSubFolder);
        Equal(Path.GetFullPath(Path.Combine(groupFull, "normal")), groupedNormal, "grouped normal folder stays in groupRoot");
        AssertStrictDescendant(groupedNormal, groupFull, "grouped normal destination");
        var groupedDirect = SmartExtractPolicy.ResolveExtractionDestination(baseOut, groupRoot, @"C:\work\...zip", createSubfolder: false);
        Equal(groupFull, Path.GetFullPath(groupedDirect), "groupRoot honored when not creating a subfolder");
        Equal(Path.GetFullPath(Path.Combine(baseOut, "Extracted")),
            SmartExtractPolicy.ResolveExtractionDestination(baseOut + "\\", null, @"C:\work\...zip", createSubfolder: true),
            "base output with trailing separator still resolves safely");
    }

    private static void FileTreeCopierDestinationOwnership()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.CopyOwnership", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "source");
            Directory.CreateDirectory(Path.Combine(source, "docs"));
            File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
            File.WriteAllText(Path.Combine(source, "docs", "b.txt"), "beta");

            // HZ-23: concurrent creation between the existence pre-check and the guarded atomic
            // create. The destination must not be adopted and foreign data must never be deleted.
            var raced = Path.Combine(temp, "raced-dest");
            try
            {
                FileTreeCopier.BeforeDestinationCreateForTesting = dest =>
                {
                    Check(PathSafety.IsSamePath(dest, raced), "hook runs for the requested destination");
                    Directory.CreateDirectory(dest);
                    File.WriteAllText(Path.Combine(dest, "foreign.txt"), "foreign data");
                };
                ExpectIOException(() => FileTreeCopier.CopyDirectory(source, raced), "concurrently created destination directory is rejected");
                Equal("foreign data", File.ReadAllText(Path.Combine(raced, "foreign.txt")), "concurrent creator's file survives failure cleanup");
                Check(!File.Exists(Path.Combine(raced, "a.txt")), "no source file was copied into the foreign directory");
                Check(!Directory.Exists(Path.Combine(raced, "docs")), "no source directory was created in the foreign directory");
            }
            finally
            {
                FileTreeCopier.BeforeDestinationCreateForTesting = null;
            }

            // Same race where the competing creator puts a file at the destination path.
            var racedFile = Path.Combine(temp, "raced-file");
            try
            {
                FileTreeCopier.BeforeDestinationCreateForTesting = dest => File.WriteAllText(dest, "foreign file");
                ExpectIOException(() => FileTreeCopier.CopyDirectory(source, racedFile), "concurrently created destination file is rejected");
                Equal("foreign file", File.ReadAllText(racedFile), "concurrent creator's destination file is untouched");
            }
            finally
            {
                FileTreeCopier.BeforeDestinationCreateForTesting = null;
            }

            // Normal copy into a not-yet-existing nested destination: intermediate parents are
            // created by this call and attributes/timestamps are preserved on copied files.
            var deepDest = Path.Combine(temp, "new-parent", "nested", "dest");
            var srcFile = Path.Combine(source, "a.txt");
            var stamp = new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(srcFile, stamp);
            File.SetCreationTimeUtc(srcFile, stamp.AddDays(-1));
            File.SetAttributes(srcFile, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive);
            try
            {
                FileTreeCopier.CopyDirectory(source, deepDest);
                Equal("alpha", File.ReadAllText(Path.Combine(deepDest, "a.txt")), "nested parent copy content");
                Equal("beta", File.ReadAllText(Path.Combine(deepDest, "docs", "b.txt")), "nested subdirectory copy content");
                var copied = Path.Combine(deepDest, "a.txt");
                var copiedAttributes = File.GetAttributes(copied);
                Check((copiedAttributes & FileAttributes.ReadOnly) != 0, "ReadOnly attribute preserved on copied file");
                Check((copiedAttributes & FileAttributes.Hidden) != 0, "Hidden attribute preserved on copied file");
                Equal(stamp, File.GetLastWriteTimeUtc(copied), "LastWriteTime preserved on copied file");
                Equal(stamp.AddDays(-1), File.GetCreationTimeUtc(copied), "CreationTime preserved on copied file");
            }
            finally
            {
                try { File.SetAttributes(srcFile, FileAttributes.Normal); } catch { }
                ClearReadOnlyAndDelete(Path.Combine(temp, "new-parent"));
            }
        }
        finally
        {
            FileTreeCopier.BeforeDestinationCreateForTesting = null;
            FileTreeCopier.AfterDestinationCreateForTesting = null;
            CleanupRoot(temp);
        }
    }

    private static void FileTreeCopierJunctionAndRollback()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.CopyJunction", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "source");
            Directory.CreateDirectory(Path.Combine(source, "docs"));
            File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
            File.WriteAllText(Path.Combine(source, "docs", "b.txt"), "beta");
            var external = Path.Combine(temp, "external");
            Directory.CreateDirectory(external);
            File.WriteAllText(Path.Combine(external, "keep.txt"), "keep");

            // 1. A junction as a destination ancestor is rejected handle-relatively before any
            //    write; the junction target receives nothing.
            var alias = Path.Combine(temp, "alias");
            if (TryCreateJunction(alias, external))
            {
                var destUnderAlias = Path.Combine(alias, "new-dest");
                ExpectIOException(() => FileTreeCopier.CopyDirectory(source, destUnderAlias), "junction destination ancestor is rejected");
                Check(!Directory.Exists(Path.Combine(external, "new-dest")), "junction target did not receive the destination");
                TestContextLikeSequence(external, ["keep.txt"], "junction target directory unchanged");
            }
            else
            {
                Console.WriteLine("  (junction creation unavailable; destination ancestor junction check skipped)");
            }

            // 2. In-place junction conversion (FSCTL_SET_REPARSE_POINT) of the destination root
            //    right after this call created it. The held handle cannot be redirected: the
            //    relative file create fails, nothing lands in the junction target, and the
            //    created directory entry is rolled back through its own handle.
            var converted = Path.Combine(temp, "converted-dest");
            try
            {
                FileTreeCopier.AfterDestinationCreateForTesting = dest =>
                {
                    var result = TryConvertDirectoryToJunction(dest, external);
                    Check(result.Ok, $"test fixture must convert the fresh destination directory in place (error {result.Error})");
                };
                ExpectIOException(() => FileTreeCopier.CopyDirectory(source, converted), "copy into a destination converted in place to a junction fails");
                Check(!File.Exists(Path.Combine(external, "a.txt")), "no file was written through the in-place junction");
                Check(!Directory.Exists(Path.Combine(external, "docs")), "no directory was created through the in-place junction");
                Equal("keep", File.ReadAllText(Path.Combine(external, "keep.txt")), "junction target untouched after rollback");
                Check(!Directory.Exists(converted), "owned converted directory entry was rolled back");
            }
            finally
            {
                FileTreeCopier.AfterDestinationCreateForTesting = null;
            }

            // 3. Rollback removes only entries created by this call. A foreign file appears in
            //    our destination while copying and a reparse point appears in the source tree
            //    after the pre-check, forcing a failure after some entries were copied.
            var rollbackSource = Path.Combine(temp, "rollback-source");
            Directory.CreateDirectory(Path.Combine(rollbackSource, "zz"));
            var rollbackFile = Path.Combine(rollbackSource, "a.txt");
            File.WriteAllText(rollbackFile, "alpha");
            File.SetAttributes(rollbackFile, FileAttributes.ReadOnly | FileAttributes.Hidden);
            var rollbackDest = Path.Combine(temp, "rollback-dest");
            try
            {
                FileTreeCopier.AfterDestinationCreateForTesting = dest =>
                {
                    File.WriteAllText(Path.Combine(dest, "foreign.txt"), "foreign");
                    var injected = Path.Combine(rollbackSource, "zz", "link");
                    Check(TryCreateJunction(injected, external), "test fixture must inject a source junction mid-copy");
                };
                ExpectIOException(() => FileTreeCopier.CopyDirectory(rollbackSource, rollbackDest),
                    "source reparse point discovered mid-copy fails the copy");
                Check(File.Exists(Path.Combine(rollbackDest, "foreign.txt")), "destination containing foreign data is not recursively deleted");
                Equal("foreign", File.ReadAllText(Path.Combine(rollbackDest, "foreign.txt")), "foreign file content preserved");
                Check(!File.Exists(Path.Combine(rollbackDest, "a.txt")), "the read-only file created by this call was rolled back");
                Check(!Directory.Exists(Path.Combine(rollbackDest, "zz")), "the directory created by this call was rolled back");
                Equal("keep", File.ReadAllText(Path.Combine(external, "keep.txt")), "external junction target intact after rollback");
                Check(Directory.Exists(Path.Combine(rollbackSource, "zz", "link")), "source junction left untouched by rollback");
                Check(!File.Exists(Path.Combine(external, "b.txt")), "source junction target content was not copied");
            }
            finally
            {
                FileTreeCopier.AfterDestinationCreateForTesting = null;
            }
        }
        finally
        {
            FileTreeCopier.BeforeDestinationCreateForTesting = null;
            FileTreeCopier.AfterDestinationCreateForTesting = null;
            CleanupRoot(temp);
        }
    }

    private static void TestContextLikeSequence(string directory, string[] expectedNames, string message)
    {
        var names = Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Check(names.SequenceEqual(expectedNames.OrderBy(n => n, StringComparer.Ordinal)), message + ": " + string.Join(", ", names));
    }

    private static void ClearReadOnlyAndDelete(string path)
    {
        try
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
            }
            foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.TopDirectoryOnly))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    continue;
                ClearReadOnlyAndDelete(dir);
            }
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(file); } catch { }
            }
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
    }

    private static void ExpectArgumentException(Action action, string message)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new Exception($"Assertion failed ({message}): expected ArgumentException, got {ex.GetType().Name}: {ex.Message}");
        }
        throw new Exception("Assertion failed: " + message + " (no exception thrown)");
    }

    private static readonly nint InvalidNativeHandle = new(-1);

    private static (bool Ok, int Error) TryConvertDirectoryToJunction(string victim, string targetDirectory)
    {
        const uint GenericWrite = 0x40000000;
        const uint FileReadAttributes = 0x0080;
        // Our guarded directory handles are opened with DELETE access, so the fixture writer's
        // share mode must include FILE_SHARE_DELETE for its GenericWrite open to be compatible.
        const uint ShareReadWrite = 7;
        const uint OpenExisting = 3;
        const uint BackupSemantics = 0x02000000;
        const uint OpenReparsePoint = 0x00200000;
        const uint FsctlSetReparsePoint = 0x000900A4;
        const uint IoReparseTagMountPoint = 0xA0000003;
        var writer = CreateFileW(@"\\?\" + victim, GenericWrite | FileReadAttributes, ShareReadWrite,
            IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (writer == InvalidNativeHandle || writer == 0)
            return (false, Marshal.GetLastWin32Error());
        try
        {
            var substitute = @"\??\" + targetDirectory;
            var subBytes = Encoding.Unicode.GetBytes(substitute);
            var printBytes = Encoding.Unicode.GetBytes(targetDirectory);
            const int fixedPart = 8;
            var pathBufferLen = subBytes.Length + 2 + printBytes.Length + 2;
            var dataLen = fixedPart + pathBufferLen;
            var buffer = new byte[8 + dataLen];
            BitConverter.GetBytes(IoReparseTagMountPoint).CopyTo(buffer, 0);
            BitConverter.GetBytes((ushort)dataLen).CopyTo(buffer, 4);
            BitConverter.GetBytes((ushort)0).CopyTo(buffer, 6);
            BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8);
            BitConverter.GetBytes((ushort)subBytes.Length).CopyTo(buffer, 10);
            BitConverter.GetBytes((ushort)(subBytes.Length + 2)).CopyTo(buffer, 12);
            BitConverter.GetBytes((ushort)printBytes.Length).CopyTo(buffer, 14);
            subBytes.CopyTo(buffer, 16);
            printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);
            var ok = DeviceIoControl(writer, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
            return (ok, ok ? 0 : Marshal.GetLastWin32Error());
        }
        finally
        {
            CloseHandle(writer);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(nint hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, int nInBufferSize, nint lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, nint lpSecurityAttributes);

    private static void SfxBuilderOverwriteExistingSafety()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.SfxOverwrite", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var validBytes = File.ReadAllBytes(FindValidPeForTests());
            var module = Path.Combine(temp, "7z.sfx");
            File.WriteAllBytes(module, validBytes);
            var payload = Encoding.UTF8.GetBytes("sfx-race-payload");
            byte[] ExpectedCombined()
            {
                var combined = new byte[validBytes.Length + payload.Length];
                validBytes.CopyTo(combined, 0);
                payload.CopyTo(combined, validBytes.Length);
                return combined;
            }

            // R2-03: default Build (overwriteExisting false) must never replace an existing
            // output. The sentinel, source archive and module all stay untouched and no temp
            // .hz-sfx-* file remains.
            var archive = Path.Combine(temp, "payload.7z");
            File.WriteAllBytes(archive, payload);
            var existingOut = Path.Combine(temp, "existing-sfx.exe");
            var sentinel = Encoding.UTF8.GetBytes("foreign sentinel that must survive");
            File.WriteAllBytes(existingOut, sentinel);
            var filesBefore = Directory.GetFiles(temp).Length;
            var rejected = false;
            try { SfxBuilder.Build(archive, existingOut, module, deleteSourceArchive: true); }
            catch (IOException) { rejected = true; }
            Check(rejected, "default Build without overwriteExisting rejects an existing output with IOException");
            Check(File.ReadAllBytes(existingOut).SequenceEqual(sentinel), "existing output sentinel untouched after default Build failure");
            Check(File.ReadAllBytes(archive).SequenceEqual(payload), "source archive kept when publish is rejected");
            Check(File.ReadAllBytes(module).SequenceEqual(validBytes), "SFX module untouched after rejected publish");
            Equal(filesBefore, Directory.GetFiles(temp).Length, "no temp file remains after rejected overwrite");
            Check(!Directory.EnumerateFiles(temp, "*.hz-sfx-*").Any(), "no .hz-sfx-* temp residue after rejected overwrite");

            // Explicit overwriteExisting: true replaces the sentinel, and only a successful
            // authorized overwrite deletes the source archive.
            SfxBuilder.Build(archive, existingOut, module, deleteSourceArchive: true, overwriteExisting: true);
            Check(File.ReadAllBytes(existingOut).SequenceEqual(ExpectedCombined()), "overwriteExisting: true replaces output with module+payload");
            Check(!File.Exists(archive), "deleteSourceArchive removes the source only after a successful authorized overwrite");
            Check(File.ReadAllBytes(module).SequenceEqual(validBytes), "module survives authorized overwrite");
            Check(!Directory.EnumerateFiles(temp, "*.hz-sfx-*").Any(), "no .hz-sfx-* temp residue after authorized overwrite");

            // Race: output does not exist when Build starts, but another process creates it while
            // the temp file is being copied. Default Build must fail (no silent overwrite), keep
            // the concurrently created sentinel and the source archive, and clean its temp file.
            var raceArchive = Path.Combine(temp, "race-payload.7z");
            var racePayload = new byte[48 * 1024 * 1024];
            new Random(20261226).NextBytes(racePayload);
            File.WriteAllBytes(raceArchive, racePayload);
            var raceOut = Path.Combine(temp, "race-out.exe");
            var raceSentinel = Encoding.UTF8.GetBytes("concurrently created output sentinel");
            var raceTask = Task.Run(() =>
            {
                try
                {
                    SfxBuilder.Build(raceArchive, raceOut, module, deleteSourceArchive: true);
                    return (Exception?)null;
                }
                catch (Exception exception)
                {
                    return exception;
                }
            });
            var createdByRace = false;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline && !raceTask.IsCompleted)
            {
                if (Directory.EnumerateFiles(temp, "*.hz-sfx-*").Any())
                {
                    try
                    {
                        using var stream = new FileStream(raceOut, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                        stream.Write(raceSentinel);
                        createdByRace = true;
                    }
                    catch (IOException)
                    {
                        // Output already exists (Build finished first): the fixture did not hit the race window.
                    }
                    break;
                }
                Thread.Sleep(1);
            }
            var raceError = raceTask.GetAwaiter().GetResult();
            Check(createdByRace, "race fixture must create the output while Build is still copying its temp file");
            Check(raceError is IOException, "output appearing during build makes default Build fail with IOException, got: " + (raceError?.GetType().Name ?? "success"));
            Check(File.ReadAllBytes(raceOut).SequenceEqual(raceSentinel), "concurrently created output is preserved, not silently overwritten");
            Check(File.Exists(raceArchive), "source archive kept when the race publish fails");
            Check(!Directory.EnumerateFiles(temp, "*.hz-sfx-*").Any(), "race: temp file cleaned up after failed publish");
            Check(File.ReadAllBytes(module).SequenceEqual(validBytes), "race: module untouched");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void TarWrapSafeTempParent()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.TarWrap", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var work = Path.Combine(temp, "work");
            var inputDir = Path.Combine(work, "src");
            Directory.CreateDirectory(Path.Combine(inputDir, "sub"));
            File.WriteAllText(Path.Combine(inputDir, "alpha.txt"), "alpha");
            File.WriteAllText(Path.Combine(inputDir, "sub", "beta.txt"), "beta");
            var safeTempRoot = Path.Combine(Path.GetTempPath(), "HelloZip", "Tar");

            // R2-09: requested temp parent (output directory) is the input folder itself. The
            // helper must fall back to the shared safe temp root so the engine's input scan
            // cannot see the .hz-tar-* directory, while the final writer still receives the tar.
            var fake = new TarScanFakeEngine();
            var finalInsideInput = Path.Combine(inputDir, "bundle.tar.zst");
            var createFinalCalls = 0;
            var sourceExistedDuringFinal = false;
            ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                fake, [inputDir], finalInsideInput, wrapWithTar: true, tempParentDirectory: inputDir,
                createFinal: actualInputs =>
                {
                    createFinalCalls++;
                    var source = actualInputs.Single();
                    sourceExistedDuringFinal = File.Exists(source);
                    File.WriteAllText(finalInsideInput, "final:" + File.ReadAllText(source));
                });
            Equal(1, createFinalCalls, "createFinal invoked once for wrapped tar");
            Check(sourceExistedDuringFinal, "temporary tar exists while createFinal runs");
            Equal("final:fake tar tar", File.ReadAllText(finalInsideInput), "final writer received the temporary tar content");
            Check(fake.LastTarPath is not null, "fake engine received a temp tar path");
            Check(!PathSafety.IsSameOrDescendant(fake.LastTarPath, inputDir), "tar temp path is outside the input tree");
            Check(PathSafety.IsSameOrDescendant(fake.LastTarPath, safeTempRoot), "unsafe requested temp parent falls back to the shared safe temp root");
            Check(!fake.ScannedRelativeEntries.Any(e => e.Contains(".hz-tar-", StringComparison.OrdinalIgnoreCase)),
                "engine input scan sees no .hz-tar-* member: " + string.Join("|", fake.ScannedRelativeEntries));
            Check(fake.ScannedRelativeEntries.Contains("alpha.txt") && fake.ScannedRelativeEntries.Contains(Path.Combine("sub", "beta.txt")),
                "input scan still sees the real input files");
            Check(!Directory.Exists(Path.GetDirectoryName(fake.LastTarPath)), "private temp tar directory cleaned up after success");

            // Requested parent outside the input tree is honored (existing behavior).
            var fake2 = new TarScanFakeEngine();
            var outsideParent = Path.Combine(temp, "outside-temp");
            Directory.CreateDirectory(outsideParent);
            var finalOutside = Path.Combine(work, "out-from-outside.tar.zst");
            ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                fake2, [inputDir], finalOutside, true, outsideParent,
                actualInputs => File.WriteAllText(finalOutside, File.ReadAllText(actualInputs.Single())));
            Check(fake2.LastTarPath is not null && PathSafety.IsSameOrDescendant(fake2.LastTarPath, outsideParent),
                "requested temp parent outside the input tree is honored");
            Check(fake2.LastTarPath is not null && !PathSafety.IsSameOrDescendant(fake2.LastTarPath, inputDir),
                "honored temp tar path is outside the input tree");
            Check(fake2.LastTarPath is not null && !Directory.Exists(Path.GetDirectoryName(fake2.LastTarPath)),
                "outside temp tar directory cleaned up");

            // Normalized comparison: case/trailing-separator alias of the input folder is still
            // unsafe and falls back to the safe temp root.
            var fake3 = new TarScanFakeEngine();
            var finalAlias = Path.Combine(work, "alias.tar.zst");
            ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                fake3, [inputDir], finalAlias, true, inputDir.ToUpperInvariant() + "\\",
                actualInputs => File.WriteAllText(finalAlias, File.ReadAllText(actualInputs.Single())));
            Check(fake3.LastTarPath is not null && PathSafety.IsSameOrDescendant(fake3.LastTarPath, safeTempRoot),
                "case/trailing-separator alias of the input dir is detected as unsafe");
            Check(!fake3.ScannedRelativeEntries.Any(e => e.Contains(".hz-tar-", StringComparison.OrdinalIgnoreCase)),
                "alias fallback keeps .hz-tar-* out of the input scan");

            // A regular-file input only archives that file; its parent folder is not part of the
            // recursive scan, so the requested temp parent beside the file is safe to use.
            var singleFile = Path.Combine(work, "single.txt");
            File.WriteAllText(singleFile, "single");
            var fake4 = new TarScanFakeEngine();
            var finalSingle = Path.Combine(work, "single.tar.zst");
            ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                fake4, [singleFile], finalSingle, true, work,
                actualInputs => File.WriteAllText(finalSingle, File.ReadAllText(actualInputs.Single())));
            Check(fake4.LastTarPath is not null && PathSafety.IsSameOrDescendant(fake4.LastTarPath, work),
                "requested temp parent beside a regular-file input is honored");
            Check(fake4.ScannedRelativeEntries.Count == 0,
                "a regular-file input does not make the parent folder part of the scan");

            // If even the system temp root is inside an input tree (for example archiving the
            // whole temp directory or a drive root), fail clearly before creating anything.
            var fake5 = new TarScanFakeEngine();
            var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            var finalNever = Path.Combine(temp, "never.tar.zst");
            var finalInvoked = false;
            var threwInvalidOperation = false;
            try
            {
                ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                    fake5, [tempRoot], finalNever, true, inputDir,
                    _ => finalInvoked = true);
            }
            catch (InvalidOperationException exception)
            {
                threwInvalidOperation = exception.Message.Contains("临时目录", StringComparison.Ordinal) &&
                                        exception.Message.Contains("输入树", StringComparison.Ordinal);
            }
            Check(threwInvalidOperation, "tar wrap throws a clear InvalidOperationException when the system temp root is inside an input tree");
            Check(!finalInvoked && fake5.CreateCalls == 0, "no engine/final work started when the temp location is unsafe");
            Check(!File.Exists(finalNever), "no final output produced when the temp location is unsafe");

            // wrapWithTar false never touches temp directories and forwards inputs unchanged.
            var fake6 = new TarScanFakeEngine();
            var forwarded = false;
            ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                fake6, [inputDir], finalInsideInput, false, inputDir,
                actualInputs => forwarded = actualInputs.Count == 1 && actualInputs[0] == inputDir);
            Check(forwarded && fake6.CreateCalls == 0, "wrapWithTar:false forwards inputs without creating temp dirs or calling the engine");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private sealed class TarScanFakeEngine : IArchiveEngine
    {
        public List<string> ScannedRelativeEntries { get; } = [];
        public List<string> CreatedFormats { get; } = [];
        public string? LastTarPath { get; private set; }
        public int CreateCalls { get; private set; }
        public string BackendPath => "fake-zs";
        public string OfficialBackendPath => "fake-official";
        public IReadOnlyList<FormatInfo> GetFormats() => [];
        public IReadOnlyList<MethodInfo> GetMethods() => [];
        public IArchiveSession OpenArchive(
            string archivePath, Func<string?>? passwordProvider = null, uint codePage = 0,
            string? formatName = null) => throw new NotSupportedException();
        public void DeleteArchiveItems(string archivePath, IReadOnlyList<uint> indices, ArchiveControl? control = null,
            Action<ArchiveProgress>? progress = null, string? password = null, int encryptHeaders = -1) => throw new NotSupportedException();
        public void RenameArchiveItem(string archivePath, uint index, string newRelativePath, ArchiveControl? control = null,
            Action<ArchiveProgress>? progress = null, string? password = null, int encryptHeaders = -1) => throw new NotSupportedException();
        public string ComputeFileHash(string filePath, HashKind kind) => throw new NotSupportedException();
        public void Dispose() { }

        public void CreateArchive(IEnumerable<string> inputPaths, string outputArchivePath, string formatName, CreateArchiveOptions? options = null)
        {
            CreateCalls++;
            CreatedFormats.Add(formatName);
            LastTarPath = outputArchivePath;
            foreach (var input in inputPaths)
            {
                if (!Directory.Exists(input))
                    continue;
                foreach (var entry in Directory.EnumerateFileSystemEntries(input, "*", SearchOption.AllDirectories))
                    ScannedRelativeEntries.Add(Path.GetRelativePath(input, entry));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(outputArchivePath)!);
            File.WriteAllText(outputArchivePath, "fake tar " + formatName);
        }
    }

    private static void FileTreeCopierSubstAndUncRoots()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.CopyRoots", Guid.NewGuid().ToString("N"));
        var substDrive = string.Empty;
        try
        {
            Directory.CreateDirectory(temp);
            var sourceRoot = Path.Combine(temp, "root-src");
            Directory.CreateDirectory(Path.Combine(sourceRoot, "nested"));
            File.WriteAllText(Path.Combine(sourceRoot, "alpha.txt"), "alpha");
            File.WriteAllText(Path.Combine(sourceRoot, "nested", "beta.txt"), "beta");

            // R2-CORE-01: a subst drive root is an object-manager symlink. Opening the absolute
            // root anchor must work (no OBJ_DONT_REPARSE on the anchor) while descendants stay
            // guarded, in both copy directions.
            var letter = FindFreeDriveLetter();
            var substOut = string.Empty;
            if (letter is not null && TryRunSubst(letter + ":", temp, out substOut) && Directory.Exists(letter + ":\\"))
            {
                substDrive = letter + ":";
                try
                {
                    var localFromSubst = Path.Combine(temp, "local-from-subst");
                    FileTreeCopier.CopyDirectory(substDrive + "\\root-src", localFromSubst);
                    Equal("alpha", File.ReadAllText(Path.Combine(localFromSubst, "alpha.txt")), "subst source -> local dest root file");
                    Equal("beta", File.ReadAllText(Path.Combine(localFromSubst, "nested", "beta.txt")), "subst source -> local dest nested file");

                    var substDest = substDrive + "\\subst-dest";
                    FileTreeCopier.CopyDirectory(sourceRoot, substDest);
                    Equal("alpha", File.ReadAllText(Path.Combine(temp, "subst-dest", "alpha.txt")), "local source -> subst dest root file");
                    Equal("beta", File.ReadAllText(Path.Combine(temp, "subst-dest", "nested", "beta.txt")), "local source -> subst dest nested file");

                    FileTreeCopier.CopyDirectory(substDrive + "\\root-src", substDrive + "\\subst-dest-2");
                    Equal("beta", File.ReadAllText(Path.Combine(temp, "subst-dest-2", "nested", "beta.txt")), "subst source -> subst dest nested file");

                    var substExisting = Path.Combine(temp, "subst-existing");
                    Directory.CreateDirectory(substExisting);
                    File.WriteAllText(Path.Combine(substExisting, "keep.txt"), "keep");
                    ExpectIOException(() => FileTreeCopier.CopyDirectory(sourceRoot, substDrive + "\\subst-existing"),
                        "existing destination on subst root is rejected");
                    Equal("keep", File.ReadAllText(Path.Combine(substExisting, "keep.txt")), "existing subst destination untouched");
                }
                finally
                {
                    TryRunSubst(substDrive, "/D", out _);
                    substDrive = string.Empty;
                }
            }
            else
            {
                Console.WriteLine("  (subst unavailable in this environment; subst root copy test skipped"
                                  + (string.IsNullOrEmpty(substOut) ? ")" : ": " + substOut + ")"));
            }

            // UNC admin share (only when accessible; the non-admin subst test above is primary).
            var uncBase = TryGetLocalAdminSharePath(temp);
            if (uncBase is not null && Directory.Exists(uncBase))
            {
                var uncSource = uncBase + "\\unc-src";
                Directory.CreateDirectory(uncSource + "\\nested");
                File.WriteAllText(uncSource + "\\alpha.txt", "unc-alpha");
                File.WriteAllText(uncSource + "\\nested\\beta.txt", "unc-beta");
                var localFromUnc = Path.Combine(temp, "local-from-unc");
                FileTreeCopier.CopyDirectory(uncSource, localFromUnc);
                Equal("unc-alpha", File.ReadAllText(Path.Combine(localFromUnc, "alpha.txt")), "UNC source -> local dest root file");
                Equal("unc-beta", File.ReadAllText(Path.Combine(localFromUnc, "nested", "beta.txt")), "UNC source -> local dest nested file");

                var uncDest = uncBase + "\\unc-dest";
                FileTreeCopier.CopyDirectory(sourceRoot, uncDest);
                Equal("alpha", File.ReadAllText(Path.Combine(temp, "unc-dest", "alpha.txt")), "local source -> UNC dest root file");
                Equal("beta", File.ReadAllText(Path.Combine(temp, "unc-dest", "nested", "beta.txt")), "local source -> UNC dest nested file");

                ExpectIOException(() => FileTreeCopier.CopyDirectory(sourceRoot, uncDest), "existing UNC destination is rejected");
                Equal("alpha", File.ReadAllText(Path.Combine(temp, "unc-dest", "alpha.txt")), "existing UNC destination untouched");

                // Mapped network drive (net use) has the same redirector root anchor.
                var mappedLetter = FindFreeDriveLetter();
                var mappedOut = string.Empty;
                if (mappedLetter is not null &&
                    TryRunNetUse(out mappedOut, "use", mappedLetter + ":", @"\\localhost\C$", "/persistent:no") &&
                    Directory.Exists(mappedLetter + ":\\"))
                {
                    var mappedDrive = mappedLetter + ":";
                    try
                    {
                        var sharePrefix = @"\\localhost\C$\";
                        var uncRelative = uncBase.StartsWith(sharePrefix, StringComparison.OrdinalIgnoreCase)
                            ? uncBase[sharePrefix.Length..]
                            : null;
                        if (uncRelative is not null)
                        {
                            var mappedBase = mappedDrive + "\\" + uncRelative;
                            var mappedSource = mappedBase + "\\unc-src";
                            var localFromMapped = Path.Combine(temp, "local-from-mapped");
                            FileTreeCopier.CopyDirectory(mappedSource, localFromMapped);
                            Equal("unc-alpha", File.ReadAllText(Path.Combine(localFromMapped, "alpha.txt")), "mapped drive source -> local dest root file");
                            Equal("unc-beta", File.ReadAllText(Path.Combine(localFromMapped, "nested", "beta.txt")), "mapped drive source -> local dest nested file");

                            var mappedDest = mappedBase + "\\mapped-dest";
                            FileTreeCopier.CopyDirectory(sourceRoot, mappedDest);
                            Equal("alpha", File.ReadAllText(Path.Combine(temp, "mapped-dest", "alpha.txt")), "local source -> mapped drive dest root file");
                            Equal("beta", File.ReadAllText(Path.Combine(temp, "mapped-dest", "nested", "beta.txt")), "local source -> mapped drive dest nested file");
                        }
                    }
                    finally
                    {
                        TryRunNetUse(out _, "use", mappedDrive, "/delete", "/y");
                    }
                }
                else
                {
                    Console.WriteLine("  (net use mapped drive unavailable; mapped-drive root copy test skipped"
                                      + (string.IsNullOrEmpty(mappedOut) ? ")" : ": " + mappedOut + ")"));
                }
            }
            else
            {
                Console.WriteLine("  (\\\\localhost\\C$ admin share unavailable; UNC root copy test skipped; subst covered the redirector-root case)");
            }
        }
        finally
        {
            if (substDrive.Length > 0)
                TryRunSubst(substDrive, "/D", out _);
            CleanupRoot(temp);
        }
    }

    private static string? FindFreeDriveLetter()
    {
        for (var c = 'R'; c <= 'Z'; c++)
        {
            var root = c + ":\\";
            if (!Directory.Exists(root) && !File.Exists(root))
                return c.ToString();
        }
        return null;
    }

    private static bool TryRunSubst(string drive, string secondArgument, out string output)
    {
        output = string.Empty;
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "subst.exe");
            if (!File.Exists(exe))
            {
                output = "subst.exe not found";
                return false;
            }
            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add(drive);
            startInfo.ArgumentList.Add(secondArgument);
            using var process = Process.Start(startInfo);
            if (process is null)
                return false;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            output = (stdout + " " + stderr).Trim();
            return process.ExitCode == 0;
        }
        catch (Exception exception)
        {
            output = exception.Message;
            return false;
        }
    }

    private static bool TryRunNetUse(out string output, params string[] arguments)
    {
        output = string.Empty;
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "net.exe");
            if (!File.Exists(exe))
            {
                output = "net.exe not found";
                return false;
            }
            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            if (process is null)
                return false;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(20000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            output = (stdout + " " + stderr).Trim();
            return process.ExitCode == 0;
        }
        catch (Exception exception)
        {
            output = exception.Message;
            return false;
        }
    }

    private static string? TryGetLocalAdminSharePath(string localPath)
    {
        try
        {
            var full = Path.GetFullPath(localPath);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root.Length < 3 || root[1] != ':' || root[2] != '\\')
                return null;
            var shareRoot = @"\\localhost\" + char.ToUpperInvariant(root[0]) + "$\\";
            if (!Directory.Exists(shareRoot))
                return null;
            var relative = full[root.Length..].TrimStart('\\');
            return shareRoot + relative;
        }
        catch
        {
            return null;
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

    private static void AuditReport1CoreRegressions()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests", "audit1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // 1) ArchivePathSplitter and ArchiveWorkflowHelper agree on all compound aliases (§3.10)
            Equal("lzip", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("single.tlz"), "tlz maps to lzip");
            Equal("lzip", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("single.tar.lz"), "tar.lz maps to lzip");
            Equal("lzma", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("single.tar.lzma"), "tar.lzma maps to lzma");
            Equal("compress", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("single.tz"), "tz maps to compress");
            Equal("compress", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("single.taz"), "taz maps to compress");
            Equal("zstd", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("single.tzst"), "tzst maps to zstd");
            Equal("gzip", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("single.tgz"), "tgz maps to gzip");

            // 2) ZoneIdHelper.ReadZoneStream reads >4096 bytes without truncation (§3.10)
            var zoneFile = Path.Combine(temp, "large-zone.txt");
            File.WriteAllText(zoneFile, "payload");
            var largeZone = "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=" + new string('a', 5200) + "\r\n";
            File.WriteAllBytes(zoneFile + ":Zone.Identifier", System.Text.Encoding.ASCII.GetBytes(largeZone));
            var readZone = ZoneIdHelper.ReadZoneStream(zoneFile);
            Check(readZone is not null, "large Zone.Identifier must be read");
            Equal(largeZone.Length, readZone!.Length, "large Zone.Identifier must not be truncated at 4096 bytes");
            Check(System.Text.Encoding.ASCII.GetString(readZone).EndsWith("aaa\r\n", StringComparison.Ordinal),
                "large Zone.Identifier tail must be intact");

            // 3) FileTreeCopier preserves NTFS alternate data streams including Zone.Identifier (§3.5)
            var srcDir = Path.Combine(temp, "ads-src");
            var dstDir = Path.Combine(temp, "ads-dst");
            Directory.CreateDirectory(srcDir);
            var srcFile = Path.Combine(srcDir, "doc.txt");
            File.WriteAllText(srcFile, "hello ads");
            const string zoneText = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.invalid/\r\n";
            File.WriteAllText(srcFile + ":Zone.Identifier", zoneText);
            File.WriteAllText(srcFile + ":AuditCustom", "custom-stream-value");
            FileTreeCopier.CopyDirectory(srcDir, dstDir);
            var dstFile = Path.Combine(dstDir, "doc.txt");
            Equal("hello ads", File.ReadAllText(dstFile), "default stream copied");
            Equal(zoneText, File.ReadAllText(dstFile + ":Zone.Identifier"), "Zone.Identifier ADS preserved");
            Equal("custom-stream-value", File.ReadAllText(dstFile + ":AuditCustom"), "custom ADS preserved");

            // 4) ArchiveWorkflowHelper.IsOutputInsideInputTree detects output inside directory input (§3.2)
            var inputDir = Path.Combine(temp, "input-dir");
            Directory.CreateDirectory(inputDir);
            var nestedOut = Path.Combine(inputDir, "bundle.tar.gz");
            Check(ArchiveWorkflowHelper.IsOutputInsideInputTree(nestedOut, [inputDir]),
                "output inside directory input must be detected");
            Check(!ArchiveWorkflowHelper.IsOutputInsideInputTree(Path.Combine(temp, "outside.tar.gz"), [inputDir]),
                "output outside directory input must be allowed");

            // An external hard-link name can point at a file inside the input tree while its
            // path is outside it. Overwriting that alias would still read/rewrite the same file.
            var aliasInputFile = Path.Combine(inputDir, "payload.bin");
            File.WriteAllText(aliasInputFile, "payload-data");
            var hardlinkAliasOut = Path.Combine(temp, "outside-hardlink.zip");
            if (CreateHardLinkW(hardlinkAliasOut, aliasInputFile, IntPtr.Zero))
            {
                Check(ArchiveWorkflowHelper.IsOutputInsideInputTree(hardlinkAliasOut, [inputDir]),
                    "output hard-linked to a file inside the input tree must be detected");
                var unrelatedSameSize = Path.Combine(temp, "outside-same-size.zip");
                File.WriteAllText(unrelatedSameSize, "other-values");
                Check(!ArchiveWorkflowHelper.IsOutputInsideInputTree(unrelatedSameSize, [inputDir]),
                    "a same-sized unrelated outside file must still be allowed");
            }
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void FollowupCoreRegressions()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Followup", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // 1) Drag-out descriptor names reject dot segments, drives, ADS colons and device names.
            Check(!PathNameRules.TryNormalizeRelativePath("..\\evil.txt", out _), "parent segment rejected");
            Check(!PathNameRules.TryNormalizeRelativePath("C:\\abs.txt", out _), "drive path rejected");
            Check(!PathNameRules.TryNormalizeRelativePath("a:b.txt", out _), "ADS colon rejected");
            Check(!PathNameRules.TryNormalizeRelativePath("CON", out _), "device name rejected");
            Check(PathNameRules.TryNormalizeRelativePath("folder/sub/file.txt", out var normalized) &&
                  normalized == "folder\\sub\\file.txt", "normal relative path normalized");

            // 2) FileTreeStats skips junction cycles and honours cancellation.
            var cycle = Path.Combine(temp, "cycle");
            Directory.CreateDirectory(cycle);
            File.WriteAllText(Path.Combine(cycle, "file.txt"), "x");
            if (TryCreateJunction(Path.Combine(cycle, "loop"), cycle))
            {
                var stats = FileTreeStats.Count([cycle]);
                Equal(1, stats.Folders, "junction loop is not counted as a directory");
                Equal(1, stats.Files, "regular file counted exactly once");
                using var cancelled = new ArchiveControl();
                cancelled.Cancel();
                var canceled = FileTreeStats.Count([cycle], cancelled);
                Equal(0, canceled.Folders, "cancelled count returns no folders");
                Equal(0, canceled.Files, "cancelled count returns no files");
            }

            // 3) GetUniquePath avoids names already reserved earlier in the same batch.
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Path.Combine(temp, "dup.txt"),
                Path.Combine(temp, "dup (1).txt"),
            };
            Equal(Path.Combine(temp, "dup (2).txt"),
                ArchiveWorkflowHelper.GetUniquePath(Path.Combine(temp, "dup.txt"), reserved: reserved),
                "reserved target names are skipped");

            // 4) Long-leaf split uses the short manifest suffix up to 251 chars, rejects 252 clearly.
            var longDir = Path.Combine(temp, "split-long");
            Directory.CreateDirectory(longDir);
            var name245 = new string('x', 241) + ".bin";
            var source245 = Path.Combine(longDir, name245);
            var payload = Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray();
            File.WriteAllBytes(source245, payload);
            var out245 = Path.Combine(temp, "split-out-245");
            Equal(4, FileSplitter.Split(source245, out245, 1024), "245-char leaf split succeeds");
            Check(File.Exists(Path.Combine(out245, name245 + ".hzm")), "long leaf uses short manifest suffix");
            var combined245 = Path.Combine(temp, "combined-245.bin");
            FileSplitter.Combine(Path.Combine(out245, name245 + ".001"), combined245);
            Check(File.ReadAllBytes(combined245).SequenceEqual(payload), "long-leaf combine matches source");

            var name252 = new string('x', 248) + ".bin";
            var source252 = Path.Combine(longDir, name252);
            File.WriteAllBytes(source252, payload);
            var threwLong = false;
            try { FileSplitter.Split(source252, Path.Combine(temp, "split-out-252"), 1024); }
            catch (IOException ex)
            {
                threwLong = ex.Message.Contains("251", StringComparison.Ordinal);
            }
            Check(threwLong, "252-char leaf split is rejected with a clear 251-char limit message");

            // 5) An oversized Zone.Identifier is surfaced as a propagation failure, not silently ignored.
            var archive = Path.Combine(temp, "zone-archive.bin");
            File.WriteAllText(archive, "payload");
            var bigZone = "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=" + new string('a', 70000) + "\r\n";
            File.WriteAllBytes(archive + ":Zone.Identifier", Encoding.ASCII.GetBytes(bigZone));
            var target = Path.Combine(temp, "zone-target.bin");
            File.WriteAllText(target, "data");
            var propagator = new ZoneIdPropagator(archive, 1);
            Equal(1, propagator.Propagate(target), "oversized zone stream reports failure");
            Check(!File.Exists(target + ":Zone.Identifier"), "oversized zone stream is not written");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void Round5CoreHardening()
    {
        var temp = Path.Combine(Path.GetTempPath(), "hz-core-r5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // 1) FileTreeStats must not follow a junction passed directly as an input root.
            var real = Path.Combine(temp, "real");
            Directory.CreateDirectory(real);
            File.WriteAllText(Path.Combine(real, "a.txt"), "x");
            var link = Path.Combine(temp, "link");
            if (TryCreateJunction(link, real))
            {
                var (folders, files) = FileTreeStats.Count([link]);
                Check(folders == 0 && files == 0, $"reparse-point root is not enumerated (got {folders}/{files})");
            }

            // 2) ReswLocalizationStore must reject traversal-like locale codes.
            var store = new ReswLocalizationStore(Path.Combine(temp, "no-strings-here"));
            store.SetLocale("..\\..\\Windows\\Temp");
            Check(store.ActiveLocale is "zh-Hans" or "en", "unsafe locale code falls back to a safe locale: " + store.ActiveLocale);
            Check(store.Get("X", "fallback") == "fallback", "unsafe locale does not load external resw files");

            // 3) PasswordBookStore: unreadable protected data is never overwritten and legacy data stays readable.
            var backend = new InMemoryRegistryBackend();
            var book = new PasswordBookStore(backend, "Software\\HelloZipTest");
            backend.SetString("Software\\HelloZipTest\\PasswordBook", book.ProtectedValueName, "!!!not-base64!!!");
            backend.SetString("Software\\HelloZipTest\\PasswordBook", book.ValueName,
                PasswordBookStore.Serialize([new PasswordEntry("legacy", "secret")]));
            var loaded = book.Load();
            Check(book.ProtectedLoadFailed, "undecryptable protected value is flagged");
            Check(loaded.Count == 1 && loaded[0].Name == "legacy", "legacy plaintext entries remain visible");
            Check(!book.Save([new PasswordEntry("new", "pw")]), "Save refuses to overwrite unreadable protected data");
            Equal("!!!not-base64!!!", backend.GetString("Software\\HelloZipTest\\PasswordBook", book.ProtectedValueName),
                "protected ciphertext left untouched");
            Check(book.MigrateLegacyPlaintext(), "migration does not fail startup on unreadable protected data");
            Equal("!!!not-base64!!!", backend.GetString("Software\\HelloZipTest\\PasswordBook", book.ProtectedValueName),
                "migration does not overwrite unreadable protected data");

            // 4) A rejected Split must not create the output directory.
            var missingDir = Path.Combine(temp, "never-created");
            var threw = false;
            try { FileSplitter.Split(Path.Combine(temp, "missing.bin"), missingDir, 1024); }
            catch (FileNotFoundException) { threw = true; }
            Check(threw, "split with missing source throws");
            Check(!Directory.Exists(missingDir), "rejected Split does not create the output directory");

            // 5) Shared credential-error classification.
            Check(CredentialErrors.IsPasswordFailure(new HelloZipException("x", unchecked((int)0x80004004))),
                "E_ABORT counts as a password failure");
            Check(CredentialErrors.IsPasswordFailure(new HelloZipException("Archive needs a password", unchecked((int)0x80070005))),
                "E_ACCESSDENIED with password wording counts");
            Check(!CredentialErrors.IsPasswordFailure(new HelloZipException("Access denied for 'wrong password'", unchecked((int)0x80070005))),
                "quoted path containing 'password' is not a credential failure");
            Check(!CredentialErrors.IsPasswordFailure(new HelloZipException("Could not replace destination file", unchecked((int)0x80070005))),
                "destination replace failure is not a credential failure");
            Check(CredentialErrors.IsCredentialFailure(new HelloZipException("data error", unchecked((int)0x80070570)), true),
                "data error on an encrypted archive counts as credential failure");
            Check(!CredentialErrors.IsCredentialFailure(new HelloZipException("data error", unchecked((int)0x80070570)), false),
                "data error on an unencrypted archive is not a credential failure");

            // 6) PathNameRules rejects over-long and Windows-aliasing names.
            Check(!PathNameRules.IsValidSubfolderName(new string('a', 256)), "256-char component rejected");
            Check(PathNameRules.IsValidSubfolderName(new string('a', 255)), "255-char component accepted");
            Check(!PathNameRules.IsValidSubfolderName("trail."), "trailing dot rejected");
            Check(!PathNameRules.IsValidSubfolderName("NUL.txt"), "reserved device name rejected");
            Check(PathNameRules.IsValidSubfolderName("normal name.txt"), "ordinary name accepted");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void FormatTablesConsistency()
    {
        // ArchiveOptionBuilder.WritableFormats is the primary extension table: every writable
        // extension, short display alias and canonical format name infers back to itself.
        foreach (var format in ArchiveOptionBuilder.WritableFormats)
        {
            var extension = format.Extension.TrimStart('.');
            Equal(format.Name, ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample." + extension),
                $"writable extension {format.Extension} infers {format.Name}");
            Equal(format.Name, ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample." + format.DisplayName),
                $"writable alias {format.DisplayName} infers {format.Name}");
            Equal(format.Name, ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample." + format.Name),
                $"writable format name {format.Name} infers {format.Name}");
            Check(ArchiveTypes.IsArchiveExtension(extension),
                $"ArchiveTypes recognizes writable extension {extension}");
        }

        // Every compound TAR suffix resolves to the same format through the shared splitter table,
        // and its final extension segment is a recognized archive extension.
        foreach (var (suffix, format) in ArchivePathSplitter.CompoundFormatEntries)
        {
            Equal(format, ArchivePathSplitter.TryGetCompoundFormat("sample" + suffix),
                $"compound suffix {suffix} resolves to {format}");
            Equal(format, ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample" + suffix),
                $"compound suffix {suffix} infers {format}");
            var lastSegment = suffix.TrimStart('.').Split('.')[^1];
            Check(ArchiveTypes.IsArchiveExtension(lastSegment),
                $"ArchiveTypes recognizes compound suffix segment {lastSegment} from {suffix}");
        }

        // Read-only and alternate extensions keep their historical inference.
        Equal("zip", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample.zipx"), "zipx alias infers zip");
        Equal("lzip", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample.lz"), "lz alias infers lzip");
        Equal("lzma", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample.lzma"), "lzma alias infers lzma");
        Equal("compress", ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample.z"), "z alias infers compress");
        Check(ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("sample.txt") is null,
            "unknown extension infers nothing");
        Check(ArchiveWorkflowHelper.TryGetFormatFromOutputExtension("noextension") is null,
            "extensionless name infers nothing");
    }

    private static string FindRepositoryFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }
        throw new Exception($"Could not locate repository file '{relativePath}' above '{AppContext.BaseDirectory}'");
    }

    private static int ParseNativeConstant(string header, string name)
    {
        var match = Regex.Match(header, @"\b" + Regex.Escape(name) + @"\s*=\s*(\d+)\b");
        if (!match.Success)
            throw new Exception($"Native constant '{name}' was not found in internal.h");
        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static ulong ParseNativeUInt64Constant(string header, string name)
    {
        var match = Regex.Match(header, @"\b" + Regex.Escape(name) + @"\s*=\s*(\d+)(?:ull|ULL)?\s*;");
        if (!match.Success)
            throw new Exception($"Native constant '{name}' was not found in internal.h");
        return ulong.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static void NativeLimitsConsistency()
    {
        var internalHeader = FindRepositoryFile(Path.Combine("src", "HelloZip.Engine", "src", "internal.h"));
        var header = File.ReadAllText(internalHeader);
        Equal(4096, ParseNativeConstant(header, "kMaxPasswordLength"), "native password character limit");
        Equal(4097, ParseNativeConstant(header, "kMaxPasswordChars"), "native password callback buffer");
        Equal(255, ParseNativeConstant(header, "kMaxFileNameChars"), "native NTFS leaf-name limit");
        Equal(500000, ParseNativeConstant(header, "kMaxArchiveItems"), "native archive item limit");
        Equal(500000, ParseNativeConstant(header, "kMaxExtractItems"), "native extraction item budget");
        Equal(1024, ParseNativeConstant(header, "kDirectoryHandleCacheSize"), "native directory handle cache size");
        Equal(1024, ParseNativeConstant(header, "kMaxRenameChars"), "native rename callback buffer");

        // The managed leaf-name rule enforces the same 255-char NTFS component limit.
        Check(PathNameRules.IsValidSubfolderName(new string('a', 255)), "managed leaf limit accepts 255 chars");
        Check(!PathNameRules.IsValidSubfolderName(new string('a', 256)), "managed leaf limit rejects 256 chars");
    }

    private static void ExtractPolicyLimitsConsistency()
    {
        var internalHeader = FindRepositoryFile(Path.Combine("src", "HelloZip.Engine", "src", "internal.h"));
        var header = File.ReadAllText(internalHeader);
        Equal(ExtractPolicyLimits.MaxSingleFileBytes, ParseNativeUInt64Constant(header, "kMaxSingleFileExtractBytes"),
            "native single-file extraction limit");
        Equal(ExtractPolicyLimits.MaxTotalBytes, ParseNativeUInt64Constant(header, "kMaxTotalExtractBytes"),
            "native total extraction limit");
        Equal(ExtractPolicyLimits.RatioThreshold, ParseNativeUInt64Constant(header, "kExtractRatioThreshold"),
            "native ratio threshold");
        Equal(ExtractPolicyLimits.RatioMinOutputBytes, ParseNativeUInt64Constant(header, "kExtractRatioMinOutputBytes"),
            "native ratio minimum output");
        Equal(ExtractPolicyLimits.MaxZeroByteEntries, ParseNativeUInt64Constant(header, "kMaxZeroByteExtractEntries"),
            "native zero-byte entry limit");

        Check(ExtractPolicyLimits.RatioExceeds(101, 1), "101:1 exceeds the default ratio");
        Check(!ExtractPolicyLimits.RatioExceeds(100, 1), "exactly 100:1 is allowed");
        Check(!ExtractPolicyLimits.RatioExceeds(0, 0), "zero output with zero input is allowed");
        Check(ExtractPolicyLimits.RatioExceeds(1, 0), "positive output with zero input is refused");
        Check(!ExtractPolicyLimits.RatioExceeds(ulong.MaxValue, ulong.MaxValue, 100),
            "ratio multiplication overflow is treated as unknown and not falsely refused");
        Check(ExtractPolicyLimits.SaturatingAdd(ulong.MaxValue, 1) == ulong.MaxValue,
            "saturating add clamps at ulong.MaxValue");
        Check(ExtractPolicyLimits.SaturatingAdd(10, 20) == 30, "saturating add keeps normal sums");

        Equal(unchecked((int)0x8004F001), ErrorSemantics.HResultExtractPolicyLimit,
            "A3 policy-limit HRESULT");
        Equal(HelloZipErrorCategory.PolicyLimit,
            ErrorSemantics.Classify(ErrorSemantics.HResultExtractPolicyLimit), "A3 policy-limit category");
        Check(ErrorSemantics.Describe(HelloZipErrorCategory.PolicyLimit).Contains("safety policy", StringComparison.Ordinal),
            "A3 policy-limit description is explicit");
        Check(!new ExtractOptions().AllowLarge, "AllowLarge defaults to false");
        Check(new ExtractOptions { AllowLarge = true }.AllowLarge, "AllowLarge can be set explicitly");
    }

    private static void ErrorSemanticsAndRegistryResults()
    {
        // Native HZ_E_CREDENTIAL_FAILURE (0x8007052E) is classified without phrase matching.
        var credential = new HelloZipException("open failed", unchecked((int)0x8007052E));
        Equal(HelloZipErrorCategory.Credential, credential.Category, "HZ_E_CREDENTIAL_FAILURE category");
        Check(CredentialErrors.IsPasswordFailure(credential), "credential failure recognized");
        Check(CredentialErrors.IsPasswordFailure(unchecked((int)0x8007052E), null), "raw credential HRESULT recognized");

        // E_ABORT stays a cancellation/credential class (CLI exit 3 compatibility).
        var cancelled = new HelloZipException("cancelled", unchecked((int)0x80004004));
        Equal(HelloZipErrorCategory.Cancelled, cancelled.Category, "E_ABORT category");
        Check(CredentialErrors.IsPasswordFailure(cancelled), "cancelled credential prompt is a password failure");

        // E_ACCESSDENIED only falls back to phrase matching for legacy native messages.
        var legacyCredential = new HelloZipException("open failed", unchecked((int)0x80070005), "wrong password");
        Equal(HelloZipErrorCategory.Credential, legacyCredential.Category, "legacy E_ACCESSDENIED + phrase category");
        var aclDenied = new HelloZipException("write failed", unchecked((int)0x80070005), "Access to the path 'x' is denied.");
        Equal(HelloZipErrorCategory.AccessDenied, aclDenied.Category, "ACL E_ACCESSDENIED category");
        Check(!CredentialErrors.IsPasswordFailure(aclDenied), "ACL denial is not a password failure");
        var corrupt = new HelloZipException("open failed", unchecked((int)0x80070570));
        Equal(HelloZipErrorCategory.InvalidData, corrupt.Category, "corrupt data category");
        var outOfMemory = new HelloZipException("alloc", unchecked((int)0x8007000E));
        Equal(HelloZipErrorCategory.OutOfMemory, outOfMemory.Category, "out of memory category");

        // Structured registry write/read results.
        var memory = new InMemoryRegistryBackend();
        var write = memory.SetString("Software\\HelloZip\\Options", "ViewerPath", @"C:\view.exe");
        Check(write.Succeeded && write.Status == RegistryOperationStatus.Success, "in-memory write succeeds");
        Check(write, "implicit bool conversion preserves the bool convenience");
        var read = memory.ReadString("Software\\HelloZip\\Options", "ViewerPath");
        Check(read.Found && read.Value == @"C:\view.exe", "structured read returns the value");
        Equal(RegistryOperationStatus.NotFound, memory.ReadDWord("Software\\HelloZip\\Options", "Missing").Status, "missing value is NotFound");
        Equal(RegistryOperationStatus.PermissionDenied,
            RegistryWriteResult.FromException(new UnauthorizedAccessException("denied")).Status, "unauthorized maps to PermissionDenied");
        Equal(RegistryOperationStatus.IoFailure,
            RegistryWriteResult.FromException(new IOException("disk")).Status, "IO exception maps to IoFailure");

        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.ErrorSemantics", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Corrupt profile -> read-only writes with structured status and password book refuses to overwrite.
            var corruptProfile = Path.Combine(root, "corrupt.json");
            File.WriteAllText(corruptProfile, "{not valid json");
            var corruptBackend = new FileRegistryBackend(corruptProfile);
            Check(corruptBackend.LoadFailed, "corrupt profile marked as failed");
            var corruptWrite = corruptBackend.SetString("Software\\HelloZip\\Options", "ViewerPath", "x");
            Check(!corruptWrite.Succeeded && corruptWrite.Status == RegistryOperationStatus.ReadOnly, "corrupt profile write is ReadOnly");
            Check(!string.IsNullOrWhiteSpace(corruptWrite.ErrorMessage), "read-only write keeps a reason");
            var corruptRead = corruptBackend.ReadString("Software\\HelloZip\\Options", "ViewerPath");
            Equal(RegistryOperationStatus.ReadOnly, corruptRead.Status, "corrupt profile read reports ReadOnly");
            var book = new PasswordBookStore(corruptBackend);
            Check(!book.Save([new PasswordEntry("site", "secret")]), "password book refuses to overwrite corrupt profile");
            Equal(RegistryOperationStatus.ReadOnly, book.LastWriteResult.Status, "password book exposes ReadOnly write result");

            // A file blocking the profile's parent directory makes persistence fail with IoFailure.
            var blocker = Path.Combine(root, "blocker.txt");
            File.WriteAllText(blocker, "x");
            var ioBackend = new FileRegistryBackend(Path.Combine(blocker, "profile.json"));
            var ioWrite = ioBackend.SetDWord("Software\\HelloZip\\Options", "ExtractOnOpen", 1);
            Check(!ioWrite.Succeeded && ioWrite.Status == RegistryOperationStatus.IoFailure, "blocked parent write is IoFailure");

            // SettingsStore exposes the structured failure while Save() still returns bool.
            var settingsStore = new SettingsStore(corruptBackend);
            Check(!settingsStore.Save(new HelloZipSettings()), "settings save fails on corrupt profile");
            Equal(RegistryOperationStatus.ReadOnly, settingsStore.LastSaveResult.Status, "settings store exposes structured result");
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void DiagnosticsReportRedactsAndPins()
    {
        var root = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.Diagnostics", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var backendFile = Path.Combine(root, "7z.dll");
            File.WriteAllBytes(backendFile, Encoding.UTF8.GetBytes("diagnostics-backend-sample"));
            var sha = DiagnosticsReport.ComputeSha256(backendFile);
            Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(backendFile))).ToLowerInvariant(),
                sha, "ComputeSha256 matches SHA-256 of the file");
            Equal(null, DiagnosticsReport.ComputeSha256(Path.Combine(root, "missing.dll")), "missing file yields null hash");
            Equal(null, DiagnosticsReport.ComputeSha256(null), "null path yields null hash");
            Equal(sha, DiagnosticsReport.ComputeSha256Async(backendFile).AsTask().GetAwaiter().GetResult(),
                "ComputeSha256Async matches the synchronous hash");
            Equal(null, DiagnosticsReport.ComputeSha256Async(Path.Combine(root, "missing.dll")).AsTask().GetAwaiter().GetResult(),
                "async missing file yields null hash");
            Equal(null, DiagnosticsReport.ComputeSha256Async(null).AsTask().GetAwaiter().GetResult(),
                "async null path yields null hash");
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                var canceledThrown = false;
                try
                {
                    DiagnosticsReport.ComputeSha256Async(backendFile, canceled.Token).AsTask().GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    canceledThrown = true;
                }
                Check(canceledThrown, "ComputeSha256Async propagates OperationCanceledException for a cancelled token");
            }

            // Redaction removes password/token assignments, command-line switches, and the profile path.
            var profile = @"C:\Users\Alice";
            var secretText = "HZ_PASSWORD=hunter2 HELLOZIP_WORKER_TOKEN=deadbeefcafebabe " +
                             "password: s3cr3t token=abc123 --password topsecret -p mypass " +
                             @"failed at C:\Users\Alice\AppData\Local\Temp\x.log";
            var redacted = DiagnosticsReport.Redact(secretText, profile);
            foreach (var secret in new[] { "hunter2", "deadbeefcafebabe", "s3cr3t", "abc123", "topsecret", "mypass", "Alice" })
                Check(!redacted.Contains(secret, StringComparison.OrdinalIgnoreCase), $"redaction must remove '{secret}': {redacted}");
            Check(redacted.Contains("HZ_PASSWORD=***", StringComparison.Ordinal), "assignment key is kept with masked value");
            Check(redacted.Contains("%USERPROFILE%", StringComparison.Ordinal), "profile path is rewritten");
            Equal(string.Empty, DiagnosticsReport.Redact(null), "null redaction is empty");
            Equal("…tail", DiagnosticsReport.Tail("0123456789tail", 4), "Tail keeps the requested suffix");
            Equal("short", DiagnosticsReport.Tail("  short  ", 20), "Tail trims and keeps short text");

            var snapshot = new DiagnosticsSnapshot
            {
                Version = "9.9.9",
                AbiVersion = 3,
                Runtime = ".NET test runtime",
                OperatingSystem = "TestOS",
                ZsBackendPath = backendFile,
                ZsBackendSha256 = sha ?? string.Empty,
                ZsBackendMatchesPin = false,
                OfficialBackendPath = Path.Combine(root, "7z-official.dll"),
                OfficialBackendSha256 = "(missing)",
                OfficialBackendMatchesPin = null,
                ConfigLocation = @"HKCU\Software\HelloZip",
                LogDirectory = Path.Combine(root, "logs"),
                WorkerRestartCount = 2,
                WorkerProcessId = 4242,
                LastErrorHResult = unchecked((int)0x8007052E),
                LastErrorMessage = "wrong password=hunter2",
                WorkerStderrTail = "HZ_PASSWORD=tailsecret HELLOZIP_WORKER_TOKEN=abcdef0123\n" + new string('x', 3000),
            };
            var report = DiagnosticsReport.Build(snapshot);
            Check(report.Contains("version=9.9.9", StringComparison.Ordinal), "report includes version");
            Check(report.Contains("abi=3", StringComparison.Ordinal), "report includes ABI");
            Check(report.Contains("backend_zs_sha256=" + sha, StringComparison.Ordinal), "report includes computed SHA-256");
            Check(report.Contains("backend_zs_sha256_pinned=" + DiagnosticsReport.PinnedZsBackendSha256, StringComparison.Ordinal), "report includes pinned ZS hash");
            Check(report.Contains("backend_zs_pin_match=no", StringComparison.Ordinal), "report states pin mismatch");
            Check(report.Contains("backend_official_pin_match=unknown", StringComparison.Ordinal), "missing backend has unknown pin state");
            Check(report.Contains("config=HKCU\\Software\\HelloZip", StringComparison.Ordinal), "report includes config location");
            Check(report.Contains("worker_restarts=2", StringComparison.Ordinal), "report includes worker restart count");
            Check(report.Contains("last_error_hresult=0x8007052E", StringComparison.Ordinal), "report includes last error HRESULT");
            Check(report.Contains("worker_stderr_tail=", StringComparison.Ordinal), "report includes worker stderr tail");
            Check(!report.Contains("hunter2", StringComparison.Ordinal), "report must not contain the error-message password");
            Check(!report.Contains("tailsecret", StringComparison.Ordinal), "report must not contain HZ_PASSWORD from stderr");
            Check(!report.Contains("abcdef0123", StringComparison.Ordinal), "report must not contain the worker token from stderr");
            Check(report.Length < 4000, "report trims a huge stderr tail");

            // Pin constants stay aligned with the native loader byte arrays.
            var loaderPath = Path.Combine(FindRepositoryRoot(), "src", "HelloZip.Engine", "src", "engine_loader.cpp");
            Check(File.Exists(loaderPath), "engine_loader.cpp must exist at " + loaderPath);
            var loader = File.ReadAllText(loaderPath);
            static string NativePinHex(string source, string symbol)
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    source, symbol + @"\s*=\s*\{(?<body>.*?)\};",
                    System.Text.RegularExpressions.RegexOptions.Singleline);
                if (!match.Success)
                    throw new Exception("could not parse " + symbol + " from engine_loader.cpp");
                var bytes = System.Text.RegularExpressions.Regex.Matches(match.Groups["body"].Value, @"0x([0-9A-Fa-f]{1,2})")
                    .Select(m => Convert.ToByte(m.Groups[1].Value, 16))
                    .ToArray();
                return Convert.ToHexString(bytes).ToLowerInvariant();
            }
            Equal(DiagnosticsReport.PinnedOfficialBackendSha256, NativePinHex(loader, "kExpectedOfficialSha256"),
                "DiagnosticsReport official pin matches engine_loader.cpp");
            Equal("(self-built)", DiagnosticsReport.PinnedZsBackendSha256,
                "DiagnosticsReport plugin slot is marked self-built");
        }
        finally
        {
            CleanupRoot(root);
        }
    }

    private static void HashFinalProgressCancellation()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.HashTail", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // Cancelling from the final progress callback must win over a digest that could
            // otherwise be produced. Cover zero bytes, 4 KiB, the 1 MiB buffer boundary and
            // one byte past it (the last block is read, then no further Read happens).
            var sizes = new[] { 0, 4096, (1 << 20) - 1, 1 << 20, (1 << 20) + 1 };
            var kinds = new[] { HashKind.Sha256, HashKind.Crc32, HashKind.Blake3 };
            foreach (var size in sizes)
            {
                var path = Path.Combine(temp, $"payload-{size}.bin");
                var data = new byte[size];
                new Random(9876 + size).NextBytes(data);
                File.WriteAllBytes(path, data);
                using var cts = new CancellationTokenSource();
                var finalReports = 0;
                var canceled = false;
                try
                {
                    FileHasher.ComputeFile(path, kinds, new SynchronousProgress<HashProgress>(p =>
                    {
                        if (p.TotalBytes == size && p.BytesProcessed == size)
                        {
                            finalReports++;
                            cts.Cancel();
                        }
                    }), cts.Token);
                }
                catch (OperationCanceledException)
                {
                    canceled = true;
                }
                Check(canceled, $"size {size}: cancellation from the final progress callback must throw OperationCanceledException");
                Check(finalReports >= 1, $"size {size}: the final progress callback ran");
                Equal(FileHasher.Compute(new MemoryStream(data), HashKind.Sha256),
                    FileHasher.ComputeFile(path, HashKind.Sha256).Hex,
                    $"size {size}: digest stays correct without cancellation");
            }

            // Cancellation from the initial (also final) zero-byte snapshot must be observed.
            var empty = Path.Combine(temp, "empty-cancel.bin");
            File.WriteAllBytes(empty, []);
            using (var cts = new CancellationTokenSource())
            {
                var canceled = false;
                try
                {
                    FileHasher.ComputeFile(empty, new[] { HashKind.Sha256 },
                        new SynchronousProgress<HashProgress>(_ => cts.Cancel()), cts.Token);
                }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled, "cancel from the initial zero-byte progress callback is observed");
            }

            // A file modified while hashing must fail the consistency check BEFORE any 100%
            // progress report: the completion snapshot follows the after-check.
            var modifiedPath = Path.Combine(temp, "modified-during-hash.bin");
            File.WriteAllBytes(modifiedPath, new byte[8192]);
            var reports = new List<HashProgress>();
            var threw = false;
            try
            {
                FileHasher.ComputeFile(modifiedPath, new[] { HashKind.Sha256 }, new SynchronousProgress<HashProgress>(p =>
                {
                    reports.Add(p);
                    if (p.BytesProcessed == 0 && p.TotalBytes > 0)
                    {
                        using var writer = new FileStream(modifiedPath, FileMode.Append, FileAccess.Write,
                            FileShare.ReadWrite | FileShare.Delete);
                        writer.Write(new byte[4096]);
                    }
                }));
            }
            catch (IOException) { threw = true; }
            Check(threw, "a file changed during hashing still fails the consistency check");
            Check(reports.Count > 0 && reports.All(p => p.BytesProcessed < p.TotalBytes),
                "no 100% progress report precedes the consistency failure: " + string.Join(", ", reports));

            // Compute(Stream): cancellation raised by the final (EOF) read must be observed
            // before Finish produces a successful digest.
            using (var cts2 = new CancellationTokenSource())
            {
                var cancelingStream = new EofCancelingStream(new MemoryStream(new byte[100]), cts2);
                var canceled = false;
                try { FileHasher.Compute(cancelingStream, HashKind.Sha256, cts2.Token); }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled, "Compute(Stream) observes cancellation after the final read, before Finish");
            }
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void ZoneIdMissingStreamClassification()
    {
        // FAT32/exFAT reject ":Zone.Identifier" with ERROR_INVALID_NAME (123); some redirectors
        // use ERROR_NOT_SUPPORTED (50) / ERROR_INVALID_FUNCTION (1). All mean "no stream here",
        // while real errors must stay reportable.
        foreach (var missing in new[] { 2, 3, 1, 50, 123 })
            Check(ZoneIdHelper.IsMissingZoneStreamError(missing), $"Win32 error {missing} means the zone stream is absent");
        foreach (var real in new[] { 0, 5, 32, 87, 1224 })
            Check(!ZoneIdHelper.IsMissingZoneStreamError(real), $"Win32 error {real} is a real zone-stream read failure");

        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.ZoneMissing", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            // An oversized Zone.Identifier stream is unreadable; the propagator is then "active
            // with a read failure". Mode 2 must apply its extension filter before counting that
            // failure, so ordinary text files are not reported as failed propagation.
            var archive = Path.Combine(temp, "oversized-zone.zip");
            File.WriteAllBytes(archive, [1, 2, 3]);
            File.WriteAllBytes(archive + ":Zone.Identifier", new byte[ZoneIdHelper.MaxZoneStreamBytes + 1]);
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);
            var txt = Path.Combine(outDir, "plain.txt");
            var exe = Path.Combine(outDir, "tool.exe");
            File.WriteAllText(txt, "text");
            File.WriteAllText(exe, "MZ");

            var failedMode2 = new ZoneIdPropagator(archive, 2);
            Check(failedMode2.IsActive, "a genuine zone-stream read failure keeps the propagator active");
            Equal(0, failedMode2.Propagate(txt), "mode 2 does not count a plain txt when the archive zone read failed");
            Equal(0, failedMode2.Propagate(Path.Combine(outDir, "missing.txt")),
                "mode 2 ignores missing targets with non-eligible extensions even after a zone read failure");
            Equal(1, failedMode2.Propagate(exe), "mode 2 still reports eligible extensions when the archive zone read failed");
            Equal(0, failedMode2.Propagate(exe),
                "re-submitting the same eligible path is deduped before the failure count");
            Equal(0, failedMode2.Propagate(exe.ToUpperInvariant()),
                "case-insensitive duplicate path is deduped before the failure count");

            var failedMode1 = new ZoneIdPropagator(archive, 1);
            Equal(1, failedMode1.Propagate(txt), "mode 1 reports every target when the archive zone read failed");
            Equal(0, failedMode1.Propagate(txt), "mode 1 dedupes before counting a repeated failed target");

            // A readable zone stream is unaffected by the reordered checks (mode 2 skips txt and
            // still marks the eligible executable).
            var goodArchive = Path.Combine(temp, "good-zone.zip");
            File.WriteAllBytes(goodArchive, [1, 2, 3]);
            File.WriteAllText(goodArchive + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            Equal(0, ZoneIdHelper.PropagateToFiles(goodArchive, [txt, exe], 2), "mode 2 still succeeds for a valid archive zone");
            Check(!File.Exists(txt + ":Zone.Identifier"), "mode 2 still leaves txt unmarked");
            Check(File.Exists(exe + ":Zone.Identifier"), "mode 2 still marks the eligible exe");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    private static void FileTreeCopierTagInfoFallback()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.CopyTagFallback", Guid.NewGuid().ToString("N"));
        var original = FileTreeCopier.ForceTagInfoErrorForTesting;
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "source");
            Directory.CreateDirectory(Path.Combine(source, "docs"));
            File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
            File.WriteAllText(Path.Combine(source, "docs", "b.txt"), "beta");

            Check(!FileTreeCopier.IsTagInfoUnavailableError(5), "access denied is not an unsupported-info error");
            Check(!FileTreeCopier.IsTagInfoUnavailableError(32), "sharing violation is not an unsupported-info error");
            Check(!FileTreeCopier.IsTagInfoUnavailableError(0), "success is not an unsupported-info error");
            foreach (var forced in new[] { 87, 50, 1 })
            {
                Check(FileTreeCopier.IsTagInfoUnavailableError(forced), $"{forced} triggers the FAT/exFAT fallback");
                // Simulate the FAT32/exFAT FileAttributeTagInfo failure on real NTFS handles:
                // GetFileInformationByHandle must supply the attributes for every copy path
                // (root adoption, source directories/files and the created destination file).
                FileTreeCopier.ForceTagInfoErrorForTesting = forced;
                var destination = Path.Combine(temp, "fallback-dest-" + forced);
                FileTreeCopier.CopyDirectory(source, destination);
                Equal("alpha", File.ReadAllText(Path.Combine(destination, "a.txt")),
                    $"{forced}: top-level file content through GetFileInformationByHandle fallback");
                Equal("beta", File.ReadAllText(Path.Combine(destination, "docs", "b.txt")),
                    $"{forced}: nested file content through fallback");
                TestContextLikeSequence(destination, ["a.txt", "docs"], $"{forced}: destination entries");
            }

            // Any other attribute-read error is a real failure and must not be hidden.
            FileTreeCopier.ForceTagInfoErrorForTesting = 5;
            var failedDest = Path.Combine(temp, "real-error-dest");
            ExpectIOException(() => FileTreeCopier.CopyDirectory(source, failedDest),
                "a real attribute-read error is not swallowed by the FAT fallback");
            Check(!Directory.Exists(failedDest), "failed copy leaves no destination for a real error");

            // The fallback must still reject a genuine junction: GetFileInformationByHandle
            // reports FILE_ATTRIBUTE_REPARSE_POINT in dwFileAttributes, so the shared GetTagInfo
            // caller checks keep their reparse-protection guarantees.
            var external = Path.Combine(temp, "external");
            Directory.CreateDirectory(external);
            File.WriteAllText(Path.Combine(external, "keep.txt"), "keep");
            var junctionSource = Path.Combine(temp, "junction-source");
            Directory.CreateDirectory(junctionSource);
            File.WriteAllText(Path.Combine(junctionSource, "regular.txt"), "regular");
            if (TryCreateJunction(Path.Combine(junctionSource, "link"), external))
            {
                FileTreeCopier.ForceTagInfoErrorForTesting = 87;
                var junctionDest = Path.Combine(temp, "junction-dest");
                ExpectIOException(() => FileTreeCopier.CopyDirectory(junctionSource, junctionDest),
                    "a real junction is still rejected when FileAttributeTagInfo falls back");
                Check(!Directory.Exists(junctionDest), "the rejected fallback copy is rolled back");
                Check(!File.Exists(Path.Combine(external, "regular.txt")),
                    "nothing was written through the junction during the fallback copy");
                TestContextLikeSequence(external, ["keep.txt"], "external junction target unchanged after fallback copy");
            }
            else
            {
                Console.WriteLine("  (junction creation unavailable; fallback reparse rejection skipped)");
            }
        }
        finally
        {
            FileTreeCopier.ForceTagInfoErrorForTesting = original;
            CleanupRoot(temp);
        }
    }

    private static void FileRegistryBackendMergesConcurrentWriters()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.RegistryConcurrent", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var originalTimeout = FileRegistryBackend.ProfileWriteLockTimeout;
        try
        {
            var profile = Path.Combine(temp, "profile.json");
            var options = "Software\\HelloZip\\Options";
            var first = new FileRegistryBackend(profile);
            var second = new FileRegistryBackend(profile);
            // Both instances loaded the same (empty) snapshot. Each write must merge with the
            // latest on-disk profile instead of replacing it with its own stale snapshot.
            Check(first.SetString(options, "ViewerPath", @"C:\Tools\view.exe"), "instance A writes key 1");
            Check(second.SetString(options, "EditorPath", @"C:\Tools\edit.exe"), "instance B writes key 2");
            Check(first.SetDWord(options, "ExtractOnOpen", 1), "instance A writes key 3 after B's write");
            Check(second.SetString(options, "DiffPath", @"C:\Tools\diff.exe"), "stale instance B writes key 4");
            var merged = new FileRegistryBackend(profile);
            Equal(@"C:\Tools\view.exe", merged.GetString(options, "ViewerPath"), "key 1 survives");
            Equal(@"C:\Tools\edit.exe", merged.GetString(options, "EditorPath"), "key 2 survives");
            Equal(1u, merged.GetDWord(options, "ExtractOnOpen"), "key 3 survives");
            Equal(@"C:\Tools\diff.exe", merged.GetString(options, "DiffPath"), "key 4 survives");
            using (var document = JsonDocument.Parse(File.ReadAllText(profile)))
                Equal(4, document.RootElement.EnumerateObject().Count(), "exactly the four merged keys persisted");

            // Concurrent writers on two independent instances (both threads block on the named
            // mutex): every key from both writers must survive.
            var a = new FileRegistryBackend(profile);
            var b = new FileRegistryBackend(profile);
            var writerA = Task.Run(() =>
            {
                for (var i = 0; i < 25; i++)
                    Check(a.SetDWord(options, "ConcurrentA" + i, (uint)(1000 + i)), "concurrent writer A key " + i);
            });
            var writerB = Task.Run(() =>
            {
                for (var i = 0; i < 25; i++)
                    Check(b.SetString(options, "ConcurrentB" + i, "value-" + i), "concurrent writer B key " + i);
            });
            Check(Task.WaitAll([writerA, writerB], TimeSpan.FromSeconds(30)), "both concurrent writers finish under the profile mutex");
            var afterParallel = new FileRegistryBackend(profile);
            for (var i = 0; i < 25; i++)
            {
                Equal((uint)(1000 + i), afterParallel.GetDWord(options, "ConcurrentA" + i), "parallel key A" + i);
                Equal("value-" + i, afterParallel.GetString(options, "ConcurrentB" + i), "parallel key B" + i);
            }
            Equal(@"C:\Tools\view.exe", afterParallel.GetString(options, "ViewerPath"), "earlier key survives parallel writers");

            // A profile corrupted by someone else after this instance loaded turns the next
            // write into a structured ReadOnly failure and leaves the damaged bytes untouched.
            var stale = new FileRegistryBackend(profile);
            const string damaged = "{not valid json";
            File.WriteAllText(profile, damaged);
            var corruptWrite = stale.SetString(options, "ViewerPath", @"D:\x.exe");
            Check(!corruptWrite.Succeeded && corruptWrite.Status == RegistryOperationStatus.ReadOnly,
                "a profile corrupted after loading refuses the next write as ReadOnly");
            Check(stale.LoadFailed, "the instance reflects the corrupt latest snapshot");
            Equal(damaged, File.ReadAllText(profile), "the corrupt profile is never overwritten");
            File.Delete(profile);

            // A held lock (from another thread) times out promptly with IoFailure and no write.
            var mutexName = FileRegistryBackend.GetProfileMutexName(profile);
            using var lockHeld = new ManualResetEventSlim(false);
            using var releaseLock = new ManualResetEventSlim(false);
            var holder = new Thread(() =>
            {
                using var mutex = new Mutex(false, mutexName);
                mutex.WaitOne();
                lockHeld.Set();
                releaseLock.Wait(TimeSpan.FromSeconds(10));
                mutex.ReleaseMutex();
            });
            holder.Start();
            try
            {
                Check(lockHeld.Wait(TimeSpan.FromSeconds(5)), "fixture thread acquired the profile mutex");
                FileRegistryBackend.ProfileWriteLockTimeout = TimeSpan.FromMilliseconds(150);
                var blocked = new FileRegistryBackend(profile);
                var watch = Stopwatch.StartNew();
                var timedOut = blocked.SetString(options, "BlockedKey", "blocked");
                watch.Stop();
                Check(!timedOut.Succeeded && timedOut.Status == RegistryOperationStatus.IoFailure,
                    "a held profile lock times out with IoFailure");
                Check(watch.Elapsed < TimeSpan.FromSeconds(5), $"lock timeout returns promptly ({watch.Elapsed.TotalSeconds:0.0}s)");
                Check(!File.Exists(profile), "the timed-out write persisted nothing");
            }
            finally
            {
                releaseLock.Set();
                holder.Join(TimeSpan.FromSeconds(5));
                FileRegistryBackend.ProfileWriteLockTimeout = originalTimeout;
            }

            // A previous owner that dies without releasing leaves the mutex abandoned; the next
            // writer must take over, re-read the (complete) profile and succeed.
            var abandonedProfile = Path.Combine(temp, "abandoned.json");
            var keepAlive = new Mutex(false, FileRegistryBackend.GetProfileMutexName(abandonedProfile));
            var abandoner = new Thread(() =>
            {
                var held = new Mutex(false, FileRegistryBackend.GetProfileMutexName(abandonedProfile));
                held.WaitOne();
                GC.KeepAlive(held); // exit the thread without ReleaseMutex -> abandoned
            });
            abandoner.Start();
            Check(abandoner.Join(TimeSpan.FromSeconds(5)), "abandoning owner thread finished");
            var afterAbandon = new FileRegistryBackend(abandonedProfile);
            Check(afterAbandon.SetString(options, "AfterAbandon", "ok"), "write succeeds after the previous owner abandoned the mutex");
            Equal("ok", new FileRegistryBackend(abandonedProfile).GetString(options, "AfterAbandon"), "post-abandon write persisted");
            keepAlive.Dispose();
        }
        finally
        {
            FileRegistryBackend.ProfileWriteLockTimeout = originalTimeout;
            CleanupRoot(temp);
        }
    }

    private static void DiagnosticsRedactionVariants()
    {
        // Dynamic values: the test asserts on strings built at run time rather than relying on
        // any particular sample password.
        var tag = Guid.NewGuid().ToString("N")[..12];
        var secret = "pw-" + tag;
        var secret2 = "tok-" + tag;
        var spaced = secret + " trail part";
        var cases = new (string Input, string[] Absent, string[] Present)[]
        {
            ($"{{\"password\":\"{secret}\",\"user\":\"x\"}}", [secret], ["\"user\":\"x\"", "password"]),
            ($"{{ \"Password\" : \"{spaced}\", \"token\" : \"{secret2}\" }}", [tag, "trail part"], ["Password", "token"]),
            ($"{{\"secret\":\"{secret}\\\"quoted tail\",\"ok\":true}}", [tag, "quoted tail"], ["\"ok\":true"]),
            ($"{{\"passwd\":\"{spaced}\"}}", [tag, "trail part"], ["passwd"]),
            ($"--password \"{spaced}\" tail", [tag, "trail part"], ["--password", "tail"]),
            ($"--password=\"{spaced}\" tail", [tag, "trail part"], ["--password=", "tail"]),
            ($"-p \"{spaced}\" tail", [tag, "trail part"], ["-p", "tail"]),
            ($"-p='{spaced}' tail", [tag, "trail part"], ["-p=", "tail"]),
            ($"--password='{spaced}'", [tag, "trail part"], ["--password="]),
            ($"--password={secret} tail", [tag], ["--password=", "tail"]),
            ($"--password {secret} tail", [tag], ["--password", "tail"]),
            ($"-p {secret} tail", [tag], ["-p", "tail"]),
            ($"/p {secret} tail", [tag], ["/p", "tail"]),
            ($"password: {secret} token={secret2} HZ_PASSWORD={secret} --password {secret}", [tag],
                ["password: ***", "token=***", "HZ_PASSWORD=***"]),
            ($"prefix {{\"PASSWD\": \"{spaced}\"}} suffix", [tag, "trail part"], ["prefix", "suffix"]),
            ($"a b --password \"{secret} \\\"inner\\\" tail\" c d", [tag, "inner", "tail"], ["a b", "c d"]),
            ($"env PWD={secret} and -p={secret}", [tag], ["PWD=***", "-p=***"]),
            // PowerShell single-quoted values escape a quote by doubling it: 'it''s secret'.
            ($"--password 'it''s {secret} trail part' tail", [tag, "trail part"], ["--password", "tail"]),
            ($"-p 'it''s {secret} trail part' tail", [tag, "trail part"], ["-p", "tail"]),
            ($"password='it''s {secret} trail part'", [tag, "trail part"], ["password="]),
            // PowerShell double-quoted values escape a quote with a backtick ("a`"b").
            ($"--password \"{secret}`\"tail part\" tail", [tag, "tail part"], ["--password", "tail"]),
            ($"--password=\"{secret}`\"tail part\" tail", [tag, "tail part"], ["--password=", "tail"]),
            ($"--password \"a`\"b {spaced}\" tail", [tag, "trail part"], ["--password", "tail"]),
            // PowerShell doubles a double quote inside a double-quoted string ("a""b").
            ($"--password \"{secret}\"\"trail part\" tail", [tag, "trail part"], ["--password", "tail"]),
            // Trailing backslashes: single-quoted values treat a backslash as an ordinary
            // character (so 'abc\' is a complete value); double-quoted values use backslash as
            // an escape (so "abc\" is unterminated and masked to the end of the line).
            ("--password 'abc\\' tail", ["abc"], ["--password", "tail"]),
            ("--password 'abc\\\\' tail", ["abc"], ["--password", "tail"]),
            ("--password \"abc\\\\\" tail", ["abc"], ["--password", "tail"]),
            ("--password \"abc\\\"", ["abc"], ["--password"]),
            ("--password \"abc\\\" trailing-secret part", ["abc", "trailing-secret"], ["--password"]),
            ("--password \"abc\\\\\\\" trailing-secret part", ["abc", "trailing-secret"], ["--password"]),
            ("--password \"abc\\\nnext line stays", ["abc"], ["next line stays"]),
            ("password='abc\\' tail", ["abc"], ["password=", "tail"]),
        };
        foreach (var (input, absent, present) in cases)
        {
            var redacted = DiagnosticsReport.Redact(input);
            foreach (var value in absent)
                Check(!redacted.Contains(value, StringComparison.Ordinal),
                    $"redaction leaked '{value}' from [{input}] -> [{redacted}]");
            foreach (var value in present)
                Check(redacted.Contains(value, StringComparison.Ordinal),
                    $"redaction removed non-secret '{value}' from [{input}] -> [{redacted}]");
            Equal(redacted, DiagnosticsReport.Redact(redacted), $"redaction is idempotent for [{input}]");
        }

        // Ordinary log text is untouched; plain assignment / switch shapes keep working.
        const string plain = "plain worker log line: exit code 5, path C:\\Temp\\x.log";
        Equal(plain, DiagnosticsReport.Redact(plain), "ordinary text is unchanged");
        Equal("HZ_PASSWORD=***", DiagnosticsReport.Redact("HZ_PASSWORD=secretvalue"), "environment assignment still masked");
        Equal("run: -p *** --flag", DiagnosticsReport.Redact("run: -p mypass --flag"), "-p switch still masked");
        Equal("password: *** token=***", DiagnosticsReport.Redact("password: s3cr3t token=abc123"), "plain assignment still masked");
        Equal("prefix path/suffix", DiagnosticsReport.Redact("prefix path/suffix"), "/p inside a path is not treated as a switch");
        Equal("Unknown option '--password=***'.", DiagnosticsReport.Redact("Unknown option '--password=topsecret'."),
            "quoted --password=value is masked for error text");
        Equal("Unknown option '-p***'.", DiagnosticsReport.Redact("Unknown option '-psecret'."),
            "quoted glued -pvalue is masked for error text");
        Equal("--password=*** -p***", DiagnosticsReport.Redact("--password=abc -pdef"),
            "equals and glued password switches are masked together");
    }

    private static bool SettingsEqual(HelloZipSettings x, HelloZipSettings y)
        => x.FontFamily == y.FontFamily &&
           x.FontSizeTenths == y.FontSizeTenths &&
           x.FileSizeUnit == y.FileSizeUnit &&
           x.ContextMenuMask == y.ContextMenuMask &&
           x.SmartExtractSingleMode == y.SmartExtractSingleMode &&
           x.SmartExtractMultiMode == y.SmartExtractMultiMode &&
           x.SmartExtractLastFolder == y.SmartExtractLastFolder &&
           x.SmartExtractGroupIntoFolder == y.SmartExtractGroupIntoFolder &&
           x.CompressSingleArchive == y.CompressSingleArchive &&
           x.DeleteSourceToRecycleBin == y.DeleteSourceToRecycleBin &&
           x.ShowRealFileIcons == y.ShowRealFileIcons &&
           x.ShowTypeColumn == y.ShowTypeColumn &&
           x.ColumnOrder == y.ColumnOrder &&
           x.ColumnNameWidth == y.ColumnNameWidth &&
           x.ColumnSizeWidth == y.ColumnSizeWidth &&
           x.ColumnModifiedWidth == y.ColumnModifiedWidth &&
           x.ExplorerMenuMask == y.ExplorerMenuMask &&
           x.CascadedExplorerMenu == y.CascadedExplorerMenu &&
           x.HideExplorerMenuIcons == y.HideExplorerMenuIcons &&
           x.SuppressCompressCompletePrompt == y.SuppressCompressCompletePrompt &&
           x.SuppressExtractCompletePrompt == y.SuppressExtractCompletePrompt &&
           x.ExtractOnOpen == y.ExtractOnOpen &&
           x.PropagateZoneId == y.PropagateZoneId &&
           x.WorkFolderMode == y.WorkFolderMode &&
           x.WorkFolderPath == y.WorkFolderPath &&
           x.WorkFolderRemovableOnly == y.WorkFolderRemovableOnly &&
           x.ViewerPath == y.ViewerPath &&
           x.EditorPath == y.EditorPath &&
           x.DiffPath == y.DiffPath &&
           x.Language == y.Language &&
           x.MainWindowLeft == y.MainWindowLeft &&
           x.MainWindowTop == y.MainWindowTop &&
           x.MainWindowWidth == y.MainWindowWidth &&
           x.MainWindowHeight == y.MainWindowHeight &&
           x.MainWindowIsMaximized == y.MainWindowIsMaximized;

    private static void SettingsColumnOrderRoundtrip()
    {
        // WPF persists the Type column as index 3 ("3,0,1,2"); every 4! permutation must survive
        // normalize/save/load unchanged, while the old fallback semantics stay intact.
        var allPermutations = new List<string>();
        void Permute(List<int> prefix, List<int> remaining)
        {
            if (remaining.Count == 0)
            {
                allPermutations.Add(string.Join(",", prefix));
                return;
            }
            for (var i = 0; i < remaining.Count; i++)
            {
                var next = new List<int>(remaining);
                var value = remaining[i];
                next.RemoveAt(i);
                prefix.Add(value);
                Permute(prefix, next);
                prefix.RemoveAt(prefix.Count - 1);
            }
        }
        Permute([], [0, 1, 2, 3]);
        Equal(24, allPermutations.Count, "four columns yield 24 permutations");
        foreach (var order in allPermutations)
            Equal(order, SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = order }).ColumnOrder,
                "full 4-column permutation roundtrips: " + order);

        Equal("3,0,1,2", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "3,0,1,2" }).ColumnOrder, "Type-first order preserved");
        Equal("0,1,2,3", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "0,1,2,3" }).ColumnOrder, "Type column appended is preserved");
        Equal("0,2,1", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "0,2,1" }).ColumnOrder, "classic 3-column order preserved");
        Equal("0,1,2", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "" }).ColumnOrder, "empty order falls back to 0,1,2");
        Equal("0,1,2", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "garbage" }).ColumnOrder, "unparseable order falls back to 0,1,2");
        Equal("0,1,2", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "3,1,2" }).ColumnOrder, "order without column 0 falls back to the base order");
        Equal("0,1,2", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "3" }).ColumnOrder, "type-only order falls back to the base order");
        Equal("3,0,2,1", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "3,3,0,2,1,9,0" }).ColumnOrder,
            "duplicates and invalid parts are dropped while keeping the optional Type column");
        Equal("2,3,0,1", SettingsStore.Normalize(new HelloZipSettings { ColumnOrder = "2,3,0,1" }).ColumnOrder, "middle Type column preserved");

        var backend = new InMemoryRegistryBackend();
        Check(SettingsStore.SaveColumnOrder(backend, "3,0,1,2"), "SaveColumnOrder accepts the Type column");
        Equal("3,0,1,2", new SettingsStore(backend).Load().ColumnOrder, "SaveColumnOrder/Load roundtrip keeps the Type column");
        var store = new SettingsStore(backend);
        var settings = store.Load();
        settings.ColumnOrder = "2,3,0,1";
        Check(store.Save(settings), "saving settings with a 4-column order succeeds");
        Equal("2,3,0,1", new SettingsStore(backend).Load().ColumnOrder, "SettingsStore.Save/Load roundtrip keeps the Type column");
    }

    private static void SettingsStoreBaselineSelectiveSave()
    {
        // ---- InMemory backend: two stores loaded from the same snapshot save different fields.
        var memory = new InMemoryRegistryBackend();
        var first = new SettingsStore(memory);
        var second = new SettingsStore(memory);
        var a = first.Load();
        var b = second.Load();
        a.FontFamily = "Cascadia Mono";
        a.FontSizeTenths = 140;
        b.ViewerPath = @"C:\Tools\view.exe";
        b.ExtractOnOpen = true;
        Check(first.Save(a), "in-memory store A saves its changed fields");
        Check(second.Save(b), "in-memory store B saves its older snapshot of the other fields");
        var merged = new SettingsStore(memory).Load();
        Equal("Cascadia Mono", merged.FontFamily, "A's FontFamily survives B's save");
        Equal(140u, merged.FontSizeTenths, "A's FontSizeTenths survives B's save");
        Equal(@"C:\Tools\view.exe", merged.ViewerPath, "B's ViewerPath is saved");
        Check(merged.ExtractOnOpen, "B's ExtractOnOpen is saved");

        // ---- File profile: two independent backend instances on the same profile.
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.SettingsMerge", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var profile = Path.Combine(temp, "profile.json");
            var fileStoreA = new SettingsStore(new FileRegistryBackend(profile));
            var fileStoreB = new SettingsStore(new FileRegistryBackend(profile));
            var fa = fileStoreA.Load();
            var fb = fileStoreB.Load();
            fa.SmartExtractMultiMode = 2;
            fa.Language = "en";
            fb.DiffPath = @"C:\Tools\diff.exe";
            fb.CascadedExplorerMenu = false;
            Check(fileStoreA.Save(fa), "file store A saves its changed fields");
            Check(fileStoreB.Save(fb), "file store B saves its older snapshot of the other fields");
            var fileMerged = new SettingsStore(new FileRegistryBackend(profile)).Load();
            Equal(2u, fileMerged.SmartExtractMultiMode, "file profile keeps A's mode after B's save");
            Equal("en", fileMerged.Language, "file profile keeps A's language after B's save");
            Equal(@"C:\Tools\diff.exe", fileMerged.DiffPath, "file profile keeps B's diff path");
            Check(!fileMerged.CascadedExplorerMenu, "file profile keeps B's menu flag");

            // ---- Fresh store without Load: the backend's current values become the baseline and
            // only the single changed key is written.
            var selectiveProfile = Path.Combine(temp, "selective.json");
            var freshStore = new SettingsStore(new FileRegistryBackend(selectiveProfile));
            var freshInput = SettingsStore.Normalize(new HelloZipSettings());
            freshInput.FontFamily = "Cascadia Mono";
            Check(freshStore.SaveDetailed(freshInput).Succeeded, "first SaveDetailed on a fresh store succeeds");
            using (var doc = JsonDocument.Parse(File.ReadAllText(selectiveProfile)))
                Equal(1, doc.RootElement.EnumerateObject().Count(), "fresh baseline: only the changed key is persisted");
            Equal("Cascadia Mono", new SettingsStore(new FileRegistryBackend(selectiveProfile)).Load().FontFamily, "selective save roundtrips");

            // ---- Same store multiple saves: each save writes only its newly changed keys.
            var multiProfile = Path.Combine(temp, "multi.json");
            var multiStore = new SettingsStore(new FileRegistryBackend(multiProfile));
            var m1 = multiStore.Load();
            m1.FontFamily = "Consolas";
            Check(multiStore.Save(m1), "multi-save 1");
            using (var doc = JsonDocument.Parse(File.ReadAllText(multiProfile)))
                Equal(1, doc.RootElement.EnumerateObject().Count(), "multi-save 1 wrote only the changed key");
            var m2 = multiStore.Load();
            m2.Language = "zh-Hans";
            m2.ColumnNameWidth = 640;
            Check(multiStore.Save(m2), "multi-save 2");
            using (var doc = JsonDocument.Parse(File.ReadAllText(multiProfile)))
                Equal(3, doc.RootElement.EnumerateObject().Count(), "multi-save 2 added only its two newly changed keys");
            var m3 = multiStore.Load();
            m3.FontFamily = "Segoe UI";
            Check(multiStore.Save(m3), "multi-save 3 resets one field");
            using (var doc = JsonDocument.Parse(File.ReadAllText(multiProfile)))
                Equal(3, doc.RootElement.EnumerateObject().Count(), "multi-save 3 changed an existing key in place");
            var multiLoaded = new SettingsStore(new FileRegistryBackend(multiProfile)).Load();
            Equal("Segoe UI", multiLoaded.FontFamily, "later save changed the field");
            Equal("zh-Hans", multiLoaded.Language, "earlier language survives");
            Equal(640u, multiLoaded.ColumnNameWidth, "earlier width survives");

            // ---- All-persisted-fields modification from the default baseline writes every key.
            var allProfile = Path.Combine(temp, "all-changed.json");
            var allStore = new SettingsStore(new FileRegistryBackend(allProfile));
            var defaults = SettingsStore.Normalize(new HelloZipSettings());
            var modified = SettingsStore.Normalize(new HelloZipSettings());
            modified.FontFamily = "Consolas";
            modified.FontSizeTenths = 160;
            modified.FileSizeUnit = 2;
            modified.ContextMenuMask = 0;
            modified.SmartExtractSingleMode = 1;
            modified.SmartExtractMultiMode = 2;
            modified.SmartExtractLastFolder = @"C:\Last";
            modified.SmartExtractGroupIntoFolder = true;
            modified.CompressSingleArchive = true;
            modified.DeleteSourceToRecycleBin = false;
            modified.ShowRealFileIcons = false;
            modified.ShowTypeColumn = true;
            modified.ColumnOrder = "3,0,1,2";
            modified.ColumnNameWidth = 700;
            modified.ColumnSizeWidth = 200;
            modified.ColumnModifiedWidth = 300;
            modified.ExplorerMenuMask = 0;
            modified.CascadedExplorerMenu = false;
            modified.HideExplorerMenuIcons = true;
            modified.SuppressCompressCompletePrompt = false;
            modified.SuppressExtractCompletePrompt = false;
            modified.ExtractOnOpen = true;
            modified.PropagateZoneId = 2;
            modified.WorkFolderMode = 2;
            modified.WorkFolderPath = @"D:\Work";
            modified.WorkFolderRemovableOnly = true;
            modified.ViewerPath = @"C:\Tools\view.exe";
            modified.EditorPath = @"C:\Tools\edit.exe";
            modified.DiffPath = @"C:\Tools\diff.exe";
            modified.Language = "en";
            modified.MainWindowLeft = 120.5;
            modified.MainWindowTop = 80.25;
            modified.MainWindowWidth = 1000.5;
            modified.MainWindowHeight = 640.25;
            modified.MainWindowIsMaximized = true;
            Check(!SettingsEqual(modified, defaults), "the all-fields fixture differs from the defaults in every field");
            Check(allStore.SaveDetailed(modified).Succeeded, "all-fields save succeeds");
            using (var doc = JsonDocument.Parse(File.ReadAllText(allProfile)))
                Equal(35, doc.RootElement.EnumerateObject().Count(), "all 35 persisted keys were written for an all-fields change");
            var allLoaded = new SettingsStore(new FileRegistryBackend(allProfile)).Load();
            Check(SettingsEqual(modified, allLoaded), "all persisted fields roundtrip");

            // ---- Reset to defaults from that fully non-default state: every differing field is
            // written back and the loaded result equals defaults.
            var resetStore = new SettingsStore(new FileRegistryBackend(allProfile));
            var loadedModified = resetStore.Load();
            Check(SettingsEqual(modified, loadedModified), "loaded baseline equals the saved non-default state");
            Check(resetStore.SaveDetailed(defaults).Succeeded, "reset-to-defaults save succeeds");
            var afterReset = new SettingsStore(new FileRegistryBackend(allProfile)).Load();
            Check(SettingsEqual(defaults, afterReset), "reset-to-defaults roundtrips every persisted field");

            // ---- Partial failure: successful fields advance the baseline, failed fields are
            // retried on the next save, and already-written fields are not rewritten.
            var inner = new InMemoryRegistryBackend();
            var selective = new SelectiveFailureBackend(inner);
            var partialStore = new SettingsStore(selective);
            var partial = partialStore.Load();
            partial.FontFamily = "Consolas";
            partial.DiffPath = @"C:\Tools\diff.exe";
            selective.FailingValueName = "DiffPath";
            var partialResult = partialStore.SaveDetailed(partial);
            Check(!partialResult.Succeeded, "partial write failure is reported");
            Equal("Family,DiffPath", string.Join(",", selective.Attempts),
                "only the two changed fields are attempted");
            Equal("Consolas", inner.GetString("Software\\HelloZip\\FontSettings", "Family"), "the successful field reached the backend");
            Equal(null, inner.GetString("Software\\HelloZip\\Options", "DiffPath"), "the failed field did not reach the backend");
            selective.FailingValueName = null;
            selective.Attempts.Clear();
            Check(partialStore.SaveDetailed(partial).Succeeded, "retry after the failure succeeds");
            Equal("DiffPath", string.Join(",", selective.Attempts),
                "the retry writes only the previously failed field (the successful field was baseline-updated)");
            var partialLoaded = new SettingsStore(inner).Load();
            Equal("Consolas", partialLoaded.FontFamily, "successful field survives the retry");
            Equal(@"C:\Tools\diff.exe", partialLoaded.DiffPath, "failed field is stored by the retry");
        }
        finally
        {
            CleanupRoot(temp);
        }
    }

    /// <summary>Wraps a backend: one selected value name fails to write (simulated I/O failure)
    /// and every successful write is recorded, so baseline/retry behaviour can be asserted.</summary>
    private sealed class SelectiveFailureBackend : IRegistryBackend
    {
        private readonly IRegistryBackend _inner;
        public SelectiveFailureBackend(IRegistryBackend inner) => _inner = inner;
        public string? FailingValueName { get; set; }
        public List<string> Attempts { get; } = [];

        public string? GetString(string subKey, string valueName) => _inner.GetString(subKey, valueName);
        public uint? GetDWord(string subKey, string valueName) => _inner.GetDWord(subKey, valueName);

        public RegistryWriteResult SetString(string subKey, string valueName, string value)
        {
            Attempts.Add(valueName);
            if (string.Equals(valueName, FailingValueName, StringComparison.OrdinalIgnoreCase))
                return RegistryWriteResult.Fail(RegistryOperationStatus.IoFailure, "simulated write failure: " + valueName);
            return _inner.SetString(subKey, valueName, value);
        }

        public RegistryWriteResult SetDWord(string subKey, string valueName, uint value)
        {
            Attempts.Add(valueName);
            if (string.Equals(valueName, FailingValueName, StringComparison.OrdinalIgnoreCase))
                return RegistryWriteResult.Fail(RegistryOperationStatus.IoFailure, "simulated write failure: " + valueName);
            return _inner.SetDWord(subKey, valueName, value);
        }
    }

    private static void CredentialPathPhraseExclusion()
    {
        const int accessDenied = unchecked((int)0x80070005);
        // The file name contains "wrong password" and the user name contains an apostrophe: an
        // unquoted-regex would truncate at O' and misclassify the failure as a credential error.
        var nonCredentialMessages = new[]
        {
            @"Could not open archive file 'C:\Users\O'Brien\wrong password.7z'",
            @"Could not open archive file 'C:\Users\O'Brien\wrong password.7z': Access is denied.",
            @"Could not resolve archive path 'C:\Users\O'Brien\wrong password.7z'",
            @"Archive file was not found: 'C:\Users\O'Brien\wrong password.7z'",
            @"Could not open file for hashing 'C:\Users\O'Brien\wrong password.7z': Access is denied.",
            @"Could not safely create destination directory 'C:\Users\O'Brien\wrong password\out' (Access is denied)",
            @"Could not safely access parent directory 'C:\Users\O'Brien\wrong password'",
            @"Could not replace destination file 'C:\Users\O'Brien\wrong password.7z'",
            @"Access to the path 'C:\Users\O'Brien\wrong password.7z' is denied.",
            @"Access to the path 'C:\Users\Alice\wrong password.7z' is denied.",
        };
        foreach (var message in nonCredentialMessages)
        {
            Check(!CredentialErrors.IsPasswordPhrase(message),
                "a non-credential path/open message is not a password phrase: " + message);
            Check(!CredentialErrors.IsPasswordFailure(accessDenied, message),
                "E_ACCESSDENIED with a path message is not a password failure: " + message);
            Check(!CredentialErrors.IsCredentialFailure(accessDenied, message, archiveHasEncryptedItems: true),
                "E_ACCESSDENIED path message stays non-credential even for encrypted archives: " + message);
        }
        // Typed HRESULT classification still wins; genuine legacy phrase fallbacks still work.
        Check(CredentialErrors.IsPasswordFailure(ErrorSemantics.HResultCredentialFailure, "anything"),
            "typed HZ_E_CREDENTIAL_FAILURE is a password failure");
        Check(CredentialErrors.IsPasswordFailure(ErrorSemantics.HResultCancelled, null),
            "E_ABORT keeps the cancellation/credential classification");
        Check(CredentialErrors.IsPasswordFailure(accessDenied, "Wrong password"),
            "legacy E_ACCESSDENIED + Wrong password phrase is still recognized");
        Check(CredentialErrors.IsPasswordFailure(accessDenied,
                @"The archive 'C:\Users\O'Brien\wrong password.7z' has encrypted items"),
            "a genuine phrase after an apostrophe-containing path is still recognized");
        Check(!CredentialErrors.IsCredentialFailure(accessDenied, "Oops", archiveHasEncryptedItems: false),
            "non-credential E_ACCESSDENIED without a password phrase stays non-credential");
        Check(CredentialErrors.IsCredentialFailure(ErrorSemantics.HResultFileCorrupt, "generic data error", archiveHasEncryptedItems: true),
            "encrypted-data corrupt-data classification is unchanged");
    }

    private static void DiagnosticsUserProfileRedaction()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Check(!string.IsNullOrWhiteSpace(profile) && Path.IsPathFullyQualified(profile),
            "user profile path should be available on this test platform");
        var profileRoot = profile.TrimEnd('\\', '/');
        var snapshot = new DiagnosticsSnapshot
        {
            Version = "9.9.9",
            AbiVersion = 3,
            Runtime = ".NET test runtime",
            OperatingSystem = "TestOS",
            ZsBackendPath = Path.Combine(profileRoot, "Tools", "HelloZip", "7z.dll"),
            ZsBackendSha256 = "deadbeef",
            ZsBackendMatchesPin = null,
            OfficialBackendPath = Path.Combine(profileRoot, "Tools", "HelloZip", "7z-official.dll"),
            OfficialBackendSha256 = "feedface",
            OfficialBackendMatchesPin = null,
            ConfigLocation = Path.Combine(profileRoot, "AppData", "Roaming", "HelloZip"),
            LogDirectory = Path.Combine(profileRoot, "AppData", "Local", "HelloZip", "logs"),
            WorkerRestartCount = 0,
            WorkerProcessId = 4242,
            LastErrorHResult = unchecked((int)0x80070005),
            LastErrorMessage = "open failed: " + Path.Combine(profileRoot, "secret", "wrong password.7z") + " --password=hunter2",
            WorkerStderrTail = "stderr: " + Path.Combine(profileRoot, "temp", "worker.log") + " HZ_PASSWORD=tailsecret",
        };
        var report = DiagnosticsReport.Build(snapshot);
        Check(!report.Contains(profileRoot, StringComparison.OrdinalIgnoreCase),
            "no report line may leak the raw user profile path:\n" + report);
        Check(!report.Contains("hunter2", StringComparison.Ordinal), "the error-message password is still redacted");
        Check(!report.Contains("tailsecret", StringComparison.Ordinal), "the stderr password is still redacted");
        Check(report.Contains("config=%USERPROFILE%\\AppData\\Roaming\\HelloZip", StringComparison.Ordinal),
            "config location is rewritten to the profile placeholder: " + report);
        Check(report.Contains("log_dir=%USERPROFILE%\\AppData\\Local\\HelloZip\\logs", StringComparison.Ordinal),
            "log directory is rewritten to the profile placeholder: " + report);
        Check(report.Contains("backend_zs_path=%USERPROFILE%\\Tools\\HelloZip\\7z.dll", StringComparison.Ordinal),
            "ZS backend path is rewritten: " + report);
        Check(report.Contains("backend_official_path=%USERPROFILE%\\Tools\\HelloZip\\7z-official.dll", StringComparison.Ordinal),
            "official backend path is rewritten: " + report);
        Check(report.Contains("last_error_message=open failed: %USERPROFILE%\\secret\\wrong password.7z --password=***", StringComparison.Ordinal),
            "last error message is redacted with the same profile root: " + report);
        Check(report.Contains("%USERPROFILE%\\temp\\worker.log", StringComparison.Ordinal),
            "worker stderr paths are rewritten: " + report);
    }

    private static void FileTreeCopierFatRollbackFallback()
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.Core.Tests.FatRollback", Guid.NewGuid().ToString("N"));
        var original = FileTreeCopier.ForceDispositionExErrorForTesting;
        try
        {
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "source");
            Directory.CreateDirectory(Path.Combine(source, "docs"));
            File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
            File.SetAttributes(Path.Combine(source, "a.txt"), FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive);
            File.WriteAllText(Path.Combine(source, "docs", "b.txt"), "beta");

            // (1) Failure right after the destination root was created: the created root must be
            // removed even when class-21 FILE_DISPOSITION_INFO_EX is unsupported (FAT/exFAT
            // behaviour simulated by forced errors 87/50/1).
            foreach (var forced in new[] { 87, 50, 1 })
            {
                FileTreeCopier.ForceDispositionExErrorForTesting = forced;
                var failedDest = Path.Combine(temp, "root-only-" + forced);
                try
                {
                    FileTreeCopier.AfterDestinationCreateForTesting = _ => throw new IOException("simulated failure after create");
                    ExpectIOException(() => FileTreeCopier.CopyDirectory(source, failedDest),
                        $"forced class-21 error {forced}: copy fails");
                    Check(!Directory.Exists(failedDest),
                        $"forced class-21 error {forced}: the created root is rolled back through FILE_DISPOSITION_INFO");
                }
                finally
                {
                    FileTreeCopier.AfterDestinationCreateForTesting = null;
                }
            }

            // (2) Mid-copy rollback with a read-only destination file and a nested directory, then
            // a source junction discovered later: every entry this call created (including the
            // read-only file) must be removed through the classic disposition fallback.
            var external = Path.Combine(temp, "external");
            Directory.CreateDirectory(external);
            File.WriteAllText(Path.Combine(external, "keep.txt"), "keep");
            var rollbackSource = Path.Combine(temp, "rollback-source");
            Directory.CreateDirectory(Path.Combine(rollbackSource, "zz"));
            var readOnly = Path.Combine(rollbackSource, "a.txt");
            File.WriteAllText(readOnly, "alpha");
            File.SetAttributes(readOnly, FileAttributes.ReadOnly | FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(rollbackSource, "zz", "c.txt"), "charlie");
            if (TryCreateJunction(Path.Combine(rollbackSource, "zz", "link"), external))
            {
                FileTreeCopier.ForceDispositionExErrorForTesting = 87;
                var rollbackDest = Path.Combine(temp, "rollback-dest");
                ExpectIOException(() => FileTreeCopier.CopyDirectory(rollbackSource, rollbackDest),
                    "forced class-21 rejection: a source junction still fails the copy");
                Check(!Directory.Exists(rollbackDest),
                    "forced class-21 rejection: all created files/directories (including the read-only file) are rolled back");
                Check(!File.Exists(Path.Combine(external, "c.txt")),
                    "forced class-21 rejection: nothing leaked through the junction");
                TestContextLikeSequence(external, ["keep.txt"], "external junction target unchanged");
            }
            else
            {
                Console.WriteLine("  (junction creation unavailable; FAT rollback reparse case skipped)");
            }

            // (3) A real (non-fallback) disposition error must be reported, not silently dropped:
            // forced error 5 (access denied) must not fall back. The created root remains and the
            // thrown exception names the failed rollback entries.
            FileTreeCopier.ForceDispositionExErrorForTesting = 5;
            var stuckDest = Path.Combine(temp, "stuck-dest");
            FileTreeCopier.AfterDestinationCreateForTesting = _ => throw new InvalidOperationException("simulated failure after create");
            try
            {
                IOException? rollbackError = null;
                try { FileTreeCopier.CopyDirectory(source, stuckDest); }
                catch (IOException exception) { rollbackError = exception; }
                Check(rollbackError is not null, "forced error 5: copy fails with IOException");
                Check(Directory.Exists(stuckDest),
                    "forced error 5: a root that could not be marked for deletion honestly remains on disk");
                Check(rollbackError!.Message.Contains("回滚", StringComparison.Ordinal) ||
                      rollbackError.Message.Contains("rolled back", StringComparison.Ordinal),
                    "failed rollback cleanup is surfaced in the thrown exception: " + rollbackError.Message);
                Check(rollbackError.Message.Contains("stuck-dest", StringComparison.OrdinalIgnoreCase),
                    "the failed rollback entry is named in the exception: " + rollbackError.Message);
                Check(rollbackError.InnerException is InvalidOperationException,
                    "the original copy failure stays the inner exception");
            }
            finally
            {
                FileTreeCopier.AfterDestinationCreateForTesting = null;
            }

            // (4) Normal NTFS behaviour (no forced error) still rolls the root back through class 21.
            FileTreeCopier.ForceDispositionExErrorForTesting = null;
            var normalDest = Path.Combine(temp, "normal-dest");
            FileTreeCopier.AfterDestinationCreateForTesting = _ => throw new IOException("simulated failure after create");
            try
            {
                ExpectIOException(() => FileTreeCopier.CopyDirectory(source, normalDest), "unforced: copy fails");
                Check(!Directory.Exists(normalDest), "unforced: class-21 rollback still removes the created root on NTFS");
            }
            finally
            {
                FileTreeCopier.AfterDestinationCreateForTesting = null;
            }
        }
        finally
        {
            FileTreeCopier.ForceDispositionExErrorForTesting = original;
            FileTreeCopier.AfterDestinationCreateForTesting = null;
            CleanupRoot(temp);
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HelloZip.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        return AppContext.BaseDirectory;
    }

    private static void SettingsExchangeCoverageContract()
    {
        // Every public writable property on HelloZipSettings must be explicitly classified as
        // either exported in SettingsExchange JSON or intentionally excluded as local/sensitive.
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            nameof(HelloZipSettings.SmartExtractLastFolder),
            nameof(HelloZipSettings.RecentFiles),
            nameof(HelloZipSettings.LastCompressFolder),
            nameof(HelloZipSettings.ViewerPath),
            nameof(HelloZipSettings.EditorPath),
            nameof(HelloZipSettings.DiffPath),
            nameof(HelloZipSettings.MainWindowLeft),
            nameof(HelloZipSettings.MainWindowTop),
            nameof(HelloZipSettings.MainWindowWidth),
            nameof(HelloZipSettings.MainWindowHeight),
            nameof(HelloZipSettings.MainWindowIsMaximized),
        };

        var json = SettingsExchange.ExportToJson(new HelloZipSettings());
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var exportedKeys = doc.RootElement.EnumerateObject()
            .Select(p => p.Name)
            .Where(n => !string.Equals(n, "schemaVersion", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var allProps = typeof(HelloZipSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite)
            .Select(p => p.Name)
            .ToList();

        var unclassified = allProps.Where(name => !exportedKeys.Contains(name) && !excluded.Contains(name)).ToList();
        Check(unclassified.Count == 0,
            $"Unclassified HelloZipSettings properties missing from SettingsExchange and excluded list: [{string.Join(", ", unclassified)}]");

        var leakedExcluded = excluded.Where(name => exportedKeys.Contains(name)).ToList();
        Check(leakedExcluded.Count == 0,
            $"Excluded sensitive/local HelloZipSettings properties leaked into SettingsExchange export: [{string.Join(", ", leakedExcluded)}]");
    }

    private static void WorkerStderrBufferRollingTail()
    {
        var buffer = new HelloZip.Core.Worker.WorkerStderrBuffer(capacity: 64);
        buffer.Append("0123456789ABCDEF".ToCharArray(), 0, 16);
        Equal("0123456789ABCDEF", buffer.ToString(), "Buffer keeps content under capacity");
        var big = new string('A', 100) + "TAIL1234";
        buffer.Append(big.ToCharArray(), 0, big.Length);
        var result = buffer.ToString();
        Equal(64, result.Length, "Buffer stays capped at capacity");
        Check(result.EndsWith("TAIL1234", StringComparison.Ordinal), "Buffer preserves latest tail characters");
    }

    private static void SolidBlockSizeDefaultsAndOverride()
    {
        Check(ArchiveOptionBuilder.SupportsSolid("7z", "LZMA2"), "7z LZMA2 supports solid");
        Check(ArchiveOptionBuilder.GetDefaultSolid("7z", "LZMA2"), "7z LZMA2 defaults to solid on");
        Equal("4g", ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", "LZMA2"), "LZMA2 default block size");
        Equal("4g", ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", "LZMA2"), "LZMA2 default block size");
        Equal("2g", ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", "LZMA"), "LZMA default block size");
        Equal("512m", ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", "PPMd"), "PPMd default block size");
        Equal("256m", ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", "ZSTD"), "ZSTD default block size");
        Equal("256m", ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", "BROTLI"), "BROTLI default block size");
        foreach (var m in new[] { "BZip2", "Deflate", "Deflate64", "LZ4", "LZ5", "LIZARD" })
            Equal("64m", ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", m), m + " default block size");
        Check(!ArchiveOptionBuilder.SupportsSolid("7z", "Copy"), "7z Copy disables solid");
        Check(!ArchiveOptionBuilder.GetDefaultSolid("7z", "Copy"), "7z Copy defaults to non-solid");
        Equal(string.Empty, ArchiveOptionBuilder.GetDefaultSolidBlockSize("7z", "Copy"), "Copy has no block size");
        Check(!ArchiveOptionBuilder.SupportsSolid("zip", "Deflate"), "zip does not support solid");

        foreach (var good in new[] { "0", "1", "on", "off", "16m", "64m", "256m", "512m", "1g", "2g", "4g", "e256m", "100f", "e100f64m" })
            Check(ArchiveOptionBuilder.IsValidSolidSpec(good), "valid solid spec: " + good);
        foreach (var bad in new[] { "", " ", "0m", "4x", "16m;overwrite=1", "999999999999999999999g", "64m100f", "100f200f" })
            Check(!ArchiveOptionBuilder.IsValidSolidSpec(bad), "invalid solid spec rejected: " + bad);

        Check(ArchiveOptionBuilder.CustomParametersOverrideSolid("s=off"), "raw s= detected");
        Check(ArchiveOptionBuilder.CustomParametersOverrideSolid("mt=on S=4g"), "raw uppercase S= detected");
        Check(ArchiveOptionBuilder.CustomParametersOverrideSolid("solid=0 mt=on"), "raw solid= detected");
        Check(!ArchiveOptionBuilder.CustomParametersOverrideSolid("mt=on qs=on"), "raw qs= is not s=/solid=");
        Check(!ArchiveOptionBuilder.CustomParametersOverrideSolid("es=1"), "raw es= is not s=/solid=");

        Equal("level=3;method=ZSTD;solid=256m",
            ArchiveOptionBuilder.Build("7z", "3", "ZSTD", "", "", true, "", "", "", "", null, null, null, "256m"),
            "Build emits solid block size");
        Equal("level=5;method=LZMA2;raw=s=4g mt=on",
            ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "", "", true, "", "", "", "s=4g mt=on", null, null, null, "256m"),
            "Build omits solid= when raw= overrides s=");
        Equal("level=5;method=LZMA2;raw=solid=off",
            ArchiveOptionBuilder.Build("7z", "5", "LZMA2", "", "", true, "", "", "", "solid=off", null, null, null, "4g"),
            "Build omits solid= when raw= overrides solid=");
        Equal("level=0;method=Copy;solid=0",
            ArchiveOptionBuilder.Build("7z", "0", "Copy", "", "", false, "", "", "", "", null, null, null, "4g"),
            "Build emits solid=0 when solid is off even if block size arg passed");
    }
}
