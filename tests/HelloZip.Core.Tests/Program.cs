using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HelloZip.Core.Settings;
using HelloZip.Core.Storage;
using HelloZip.Core.Utilities;

namespace HelloZip.Core.Tests;

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = [];

    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Run(nameof(SettingsDefaultsAndRoundtrip), SettingsDefaultsAndRoundtrip);
        Run(nameof(SettingsPreviousValues), SettingsPreviousValues);
        Run(nameof(FileRegistryBackendPersists), FileRegistryBackendPersists);
        Run(nameof(FileRegistryBackendSurvivesCorruptProfile), FileRegistryBackendSurvivesCorruptProfile);
        Run(nameof(PasswordBookRoundtrip), PasswordBookRoundtrip);
        Run(nameof(PresetRoundtripAndSummary), PresetRoundtripAndSummary);
        Run(nameof(SmartExtractPolicyMatrix), SmartExtractPolicyMatrix);
        Run(nameof(ArchiveTypesAndSplitter), ArchiveTypesAndSplitter);
        Run(nameof(FileSizeFormatting), FileSizeFormatting);
        Run(nameof(CompressionEstimateHeuristic), CompressionEstimateHeuristic);
        Run(nameof(HashVectors), HashVectors);
        Run(nameof(ExtendedSettingsRoundtrip), ExtendedSettingsRoundtrip);
        Run(nameof(FileSplitterRoundtrip), FileSplitterRoundtrip);
        Run(nameof(FileSplitterSafety), FileSplitterSafety);
        Run(nameof(Blake3ExtendedOutput), Blake3ExtendedOutput);
        Run(nameof(SfxBuilderValidation), SfxBuilderValidation);
        Run(nameof(CommandLineHelperQuoting), CommandLineHelperQuoting);
        Run(nameof(ReswLocalizationFallback), ReswLocalizationFallback);
        Run(nameof(ZoneIdHelperRoundtrip), ZoneIdHelperRoundtrip);
        Run(nameof(ZoneIdReadOnlyPropagation), ZoneIdReadOnlyPropagation);
        Run(nameof(HashCancellation), HashCancellation);
        Run(nameof(SettingsLegacyFallback), SettingsLegacyFallback);
        Run(nameof(ExplorerMenuLegacyMaskMapping), ExplorerMenuLegacyMaskMapping);
        Run(nameof(FileRegistryBackendFailsClosed), FileRegistryBackendFailsClosed);
        Run(nameof(FileRegistryBackendPreservesBadEntries), FileRegistryBackendPreservesBadEntries);
        Run(nameof(PresetLegacyAndExtendedFormat), PresetLegacyAndExtendedFormat);
        Run(nameof(FileSplitterVolumeValidation), FileSplitterVolumeValidation);
        Run(nameof(SfxBuilderStrictValidation), SfxBuilderStrictValidation);
        Run(nameof(PathSafetyAndTreeCopy), PathSafetyAndTreeCopy);
        Run(nameof(CoreAbiContracts), CoreAbiContracts);
        Run(nameof(ZoneIdHelperLongPath), ZoneIdHelperLongPath);
        Run(nameof(ArchiveOptionBuilderRejectsSeparators), ArchiveOptionBuilderRejectsSeparators);
        Console.WriteLine($"Result: {_passed} passed, {Failures.Count} failed");
        if (Failures.Count == 0)
            return 0;
        foreach (var failure in Failures)
            Console.WriteLine("  " + failure);
        return 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception exception)
        {
            Failures.Add($"{name}: {exception.Message}");
            Console.WriteLine($"FAIL  {name}: {exception.Message}");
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

    private static void SettingsDefaultsAndRoundtrip()
    {
        var backend = new InMemoryRegistryBackend();
        var store = new SettingsStore(backend);
        var defaults = store.Load();
        Equal("Segoe UI", defaults.FontFamily, "default font");
        Equal(100u, defaults.FontSizeTenths, "default font size");
        Equal(0u, defaults.FileSizeUnit, "default size unit");
        Equal(HelloZipDefaults.DefaultContextMenuMask, defaults.ContextMenuMask, "default context mask");
        Equal(0u, defaults.SmartExtractSingleMode, "default single mode");
        Equal(1u, defaults.SmartExtractMultiMode, "default multi mode");
        Check(!defaults.SmartExtractGroupIntoFolder, "group default off");
        Check(!defaults.CompressSingleArchive, "compress single default off");
        Check(defaults.RememberLastCompressParams, "remember last default on");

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
            RememberLastCompressParams = false,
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
        Equal(false, loaded.RememberLastCompressParams, "remember");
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
        Check(loaded.RememberLastCompressParams, "previous-format remember default");

        backend.SetString("Software\\HelloZip\\FontSettings", "Family", "@bad,font");
        backend.SetDWord("Software\\HelloZip\\FontSettings", "SizeTenths", 9999);
        backend.SetDWord("Software\\HelloZip\\FM", "FileSizeUnit", 99);
        backend.SetDWord("Software\\HelloZip\\Options", "SmartExtractMultiMode", 99);
        var normalized = store.Load();
        Equal("Segoe UI", normalized.FontFamily, "invalid family normalized");
        Equal(100u, normalized.FontSizeTenths, "invalid size normalized");
        Equal(0u, normalized.FileSizeUnit, "invalid unit normalized");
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
            Directory.Delete(root, recursive: true);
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
            Equal(0u, loaded.FileSizeUnit, "unknown kind ignored");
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
            Directory.Delete(root, recursive: true);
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

    private static void PresetRoundtripAndSummary()
    {
        var backend = new InMemoryRegistryBackend();
        var store = new CompressPresetStore(backend);
        var preset = new CompressPreset
        {
            Name = "视频归档\t2026",
            FormatName = "7z",
            Volume = "64m",
            Parameters = "method=ZSTD;level=5",
            SfxMode = false,
            OpenShareForWrite = true,
            DeleteAfterCompressing = false,
            EncryptHeaders = true,
            Combos = ["7z", "add", "5 - 标准", "relative", "ZSTD", "16m", "", "off", "4", "", "AES-256", ""],
            StoreMTime = true,
            StoreCTime = false,
            StoreATime = null,
            SfxModulePath = @"C:\Tools\7z.sfx",
        };
        Check(store.Save([preset]), "preset save");
        var loaded = store.Load();
        Equal(1, loaded.Count, "preset count");
        Equal(preset.Name, loaded[0].Name, "preset escaped name");
        Equal(preset.Parameters, loaded[0].Parameters, "preset params");
        Equal(CompressPreset.ComboCount, loaded[0].Combos.Length, "preset combos length");
        Equal("ZSTD", loaded[0].Combos[4], "preset method");
        Equal(true, loaded[0].OpenShareForWrite, "preset bool");
        Equal(true, loaded[0].EncryptHeaders, "preset encrypt headers");
        Equal(true, loaded[0].StoreMTime, "preset StoreMTime");
        Equal(false, loaded[0].StoreCTime, "preset StoreCTime");
        Equal(false, loaded[0].StoreATime.HasValue, "preset StoreATime unspecified");
        Equal(@"C:\Tools\7z.sfx", loaded[0].SfxModulePath, "preset SfxModulePath");
        Check(loaded[0].BuildSummary().Contains("ZSTD", StringComparison.Ordinal), "summary method");
        Check(loaded[0].BuildSummary().Contains("64m", StringComparison.Ordinal), "summary volume");
        Equal(24, CompressPresetStore.Serialize([preset]).Split('\t').Length, "new preset serializes 24 fields");

        var list = new List<CompressPreset> { preset };
        var upserted = new CompressPreset { Name = preset.Name.ToUpperInvariant(), FormatName = "zip" };
        var index = CompressPresetStore.Upsert(list, upserted);
        Equal(0, index, "case-insensitive upsert index");
        Equal(1, list.Count, "upsert length");
        Equal("zip", list[0].FormatName, "upsert replaced");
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

    private static void HashVectors()
    {
        static string Hex(string text, HashKind kind)
            => FileHasher.Compute(new MemoryStream(Encoding.ASCII.GetBytes(text)), kind);

        Equal("cbf43926", Hex("123456789", HashKind.Crc32), "CRC32 check value");
        Equal("995dc9bbdf1939fa", Hex("123456789", HashKind.Crc64), "CRC64 ECMA check value");
        Equal("f7c3bc1d808e04732adf679965ccc34ca7ae3441", Hex("123456789", HashKind.Sha1), "SHA1 check value");
        Equal("15e2b0d3c33891ebb0f1ef609ec419420c20e320ce94c65fbc8c3312448eb225", Hex("123456789", HashKind.Sha256), "SHA256 check value");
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
            LastCompressPreset = "p1",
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
        Equal("p1", loaded.LastCompressPreset, "LastCompressPreset");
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
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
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
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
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
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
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
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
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
            try
            {
                if (Directory.Exists(temp))
                {
                    foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                    }
                    Directory.Delete(temp, recursive: true);
                }
            }
            catch
            {
                // best effort cleanup
            }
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
        Equal((uint)ExplorerMenuCommands.All, Map(uint.MaxValue), "legacy all-ones default maps to all new commands");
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
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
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
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void PresetLegacyAndExtendedFormat()
    {
        // Real legacy shape: 8 headers + 11 old combos carrying the old human-readable labels.
        var legacyFields = new[]
        {
            "旧版预设", "7z", "16m", "level=5;method=LZMA2", "0", "1", "1", "0",
            "7z", "add", "5 - 标准压缩", "relative", "* LZMA2", "16 MB", "0", "on", "4", "", "AES-256",
        };
        Equal(19, legacyFields.Length, "legacy fixture has 19 fields");
        var legacy = CompressPresetStore.Deserialize(string.Join("\t", legacyFields));
        Equal(1, legacy.Count, "legacy 19-field preset is loaded");
        Equal("旧版预设", legacy[0].Name, "legacy name");
        Equal("7z", legacy[0].FormatName, "legacy format");
        Equal("16m", legacy[0].Volume, "legacy volume");
        Equal("level=5;method=LZMA2", legacy[0].Parameters, "legacy parameters preserved verbatim");
        Equal(false, legacy[0].SfxMode, "legacy SfxMode");
        Equal(true, legacy[0].OpenShareForWrite, "legacy OpenShareForWrite");
        Equal(true, legacy[0].DeleteAfterCompressing, "legacy DeleteAfterCompressing");
        Equal(false, legacy[0].EncryptHeaders, "legacy EncryptHeaders");
        Equal(12, legacy[0].Combos.Length, "legacy combos padded to 12 slots");
        Equal("7z", legacy[0].Combos[0], "legacy combo format");
        Equal("5 - 标准压缩", legacy[0].Combos[2], "legacy combo level label preserved");
        Equal("* LZMA2", legacy[0].Combos[4], "legacy combo method label preserved");
        Equal("16 MB", legacy[0].Combos[5], "legacy combo dictionary label preserved");
        Equal("AES-256", legacy[0].Combos[10], "legacy combo encryption label preserved");
        Equal(string.Empty, legacy[0].Combos[11], "legacy missing 12th combo is empty");
        Equal(false, legacy[0].StoreMTime.HasValue, "legacy StoreMTime default unspecified");
        Equal(false, legacy[0].StoreCTime.HasValue, "legacy StoreCTime default unspecified");
        Equal(false, legacy[0].StoreATime.HasValue, "legacy StoreATime default unspecified");
        Equal(string.Empty, legacy[0].SfxModulePath, "legacy SfxModulePath default empty");

        // HelloZip 1.2.0 wrote 20 fields (8 headers + 12 combos), with Parameters sometimes a
        // complete generated options string. Core keeps it verbatim and defaults the extras.
        var v120Fields = new[]
        {
            "1.2.0 预设", "zip", "", "level=5;method=Deflate", "1", "0", "0", "1",
            "zip", "add", "5 - 标准压缩", "relative", "Deflate", "", "", "on", "", "", "AES-256", "twelfth",
        };
        Equal(20, v120Fields.Length, "1.2.0 fixture has 20 fields");
        var v120 = CompressPresetStore.Deserialize(string.Join("\t", v120Fields));
        Equal(1, v120.Count, "20-field 1.2.0 preset is loaded");
        Equal("zip", v120[0].FormatName, "1.2.0 format");
        Equal("level=5;method=Deflate", v120[0].Parameters, "1.2.0 auto-generated Parameters preserved verbatim");
        Equal("twelfth", v120[0].Combos[11], "1.2.0 12th combo is read");
        Equal(true, v120[0].SfxMode, "1.2.0 SfxMode");
        Equal(true, v120[0].EncryptHeaders, "1.2.0 EncryptHeaders");
        Equal(false, v120[0].StoreMTime.HasValue, "1.2.0 StoreMTime default unspecified");
        Equal(string.Empty, v120[0].SfxModulePath, "1.2.0 SfxModulePath default empty");

        var preset = new CompressPreset
        {
            Name = "新\t预设\\2026\r\n下一行",
            FormatName = "7z",
            Volume = "64m",
            Parameters = "raw=-mx9;自定义=值\\路径",
            SfxMode = true,
            OpenShareForWrite = true,
            DeleteAfterCompressing = true,
            EncryptHeaders = true,
            Combos =
            [
                "7z", "add", "5 - 标准压缩", "relative", "ZSTD", "16m", "",
                "on", "4", "", "AES-256", "slot12-中文",
            ],
            StoreMTime = true,
            StoreCTime = false,
            StoreATime = null,
            SfxModulePath = @"C:\工具\7z.sfx",
        };
        var serialized = CompressPresetStore.Serialize([preset]);
        var fields = serialized.Split('\t');
        Equal(24, fields.Length, "new preset serializes 24 fields");
        Equal("1", fields[20], "StoreMTime true encodes as 1");
        Equal("0", fields[21], "StoreCTime false encodes as 0");
        Equal(string.Empty, fields[22], "StoreATime null encodes as empty");
        var roundtripped = CompressPresetStore.Deserialize(serialized);
        Equal(1, roundtripped.Count, "24-field roundtrip count");
        var rt = roundtripped[0];
        Equal(preset.Name, rt.Name, "24-field roundtrip escaped name");
        Equal(preset.FormatName, rt.FormatName, "24-field roundtrip format");
        Equal(preset.Volume, rt.Volume, "24-field roundtrip volume");
        Equal(preset.Parameters, rt.Parameters, "24-field roundtrip raw parameters");
        Equal(true, rt.SfxMode, "24-field roundtrip SfxMode");
        Equal(true, rt.OpenShareForWrite, "24-field roundtrip OpenShareForWrite");
        Equal(true, rt.DeleteAfterCompressing, "24-field roundtrip DeleteAfterCompressing");
        Equal(true, rt.EncryptHeaders, "24-field roundtrip EncryptHeaders");
        Equal("slot12-中文", rt.Combos[11], "24-field roundtrip 12th combo");
        Equal(true, rt.StoreMTime, "24-field roundtrip StoreMTime");
        Equal(false, rt.StoreCTime, "24-field roundtrip StoreCTime");
        Equal(false, rt.StoreATime.HasValue, "24-field roundtrip StoreATime null");
        Equal(@"C:\工具\7z.sfx", rt.SfxModulePath, "24-field roundtrip SfxModulePath");

        // Forward compatibility: the first 20 fields form a valid 1.2.0 record; the first 19
        // fields form a valid legacy record (12th combo empty, extras defaulted).
        var v120Reader = CompressPresetStore.Deserialize(string.Join("\t", fields[..20]));
        Equal(1, v120Reader.Count, "first 20 fields parse as 1.2.0");
        Equal(preset.Name, v120Reader[0].Name, "1.2.0 reader name");
        Equal(preset.Combos[11], v120Reader[0].Combos[11], "1.2.0 reader 12th combo");
        Equal(false, v120Reader[0].StoreMTime.HasValue, "1.2.0 reader ignores extension fields");
        Equal(string.Empty, v120Reader[0].SfxModulePath, "1.2.0 reader SfxModulePath default");

        var legacyReader = CompressPresetStore.Deserialize(string.Join("\t", fields[..19]));
        Equal(1, legacyReader.Count, "first 19 fields parse as legacy");
        Equal(preset.Name, legacyReader[0].Name, "legacy reader name");
        Equal(preset.Combos[10], legacyReader[0].Combos[10], "legacy reader 11th combo");
        Equal(string.Empty, legacyReader[0].Combos[11], "legacy reader 12th combo empty");
        Equal(false, legacyReader[0].StoreMTime.HasValue, "legacy reader extras default");

        var twentyThreeReader = CompressPresetStore.Deserialize(string.Join("\t", fields[..23]));
        Equal(1, twentyThreeReader.Count, "21..23 fields remain readable as 1.2.0-compatible");
        Equal(preset.Combos[11], twentyThreeReader[0].Combos[11], "21..23 reader 12th combo");
        Equal(false, twentyThreeReader[0].StoreMTime.HasValue, "21..23 reader does not read partial extensions");

        // All-empty extras still serialize to exactly 24 fields (trailing tabs included).
        var plainLine = CompressPresetStore.Serialize([new CompressPreset { Name = "plain", Combos = new string[12] }]);
        Equal(24, plainLine.Split('\t').Length, "plain preset still serializes 24 fields");
        var plain = CompressPresetStore.Deserialize(plainLine);
        Equal(1, plain.Count, "plain preset parses");
        Equal(string.Empty, plain[0].SfxModulePath, "plain SfxModulePath empty");
        Equal(false, plain[0].StoreMTime.HasValue, "plain StoreMTime null");
        Equal(string.Empty, plain[0].Combos[11], "plain 12th combo empty");

        Equal(0, CompressPresetStore.Deserialize(string.Join("\t", Enumerable.Range(0, 18).Select(i => $"f{i}"))).Count,
            "lines shorter than 19 fields are ignored");
        Equal(0, CompressPresetStore.Deserialize("\t" + string.Join("\t", legacyFields.Skip(1))).Count,
            "empty legacy name is ignored");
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
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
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
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    private static void PathSafetyAndTreeCopy()
    {
        Check(PathSafety.IsSamePath(@"C:\Foo\", @"c:\foo"), "same path ignores case and trailing separator");
        Check(PathSafety.IsSamePath(@"C:\Foo\Bar", @"C:/foo/bar"), "same path normalizes forward slashes");
        Check(!PathSafety.IsSamePath(@"C:\foo", @"C:\foobar"), "same path rejects prefix-only match");
        Check(!PathSafety.IsSamePath(null, @"C:\foo"), "same path null is false");
        Check(PathSafety.IsSameOrDescendant(@"C:\foo", @"C:\foo"), "same path is same-or-descendant");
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
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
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
            try { if (Directory.Exists(@"\\?\" + temp)) Directory.Delete(@"\\?\" + temp, recursive: true); } catch { }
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
}
