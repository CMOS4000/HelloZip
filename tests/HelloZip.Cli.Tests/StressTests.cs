using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HelloZip.Cli.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class TraitAttribute : Attribute
{
    public string Name { get; }
    public string Value { get; }

    public TraitAttribute(string name, string value)
    {
        Name = name;
        Value = value;
    }
}

internal static partial class Program
{
    private static string StressDir(string name)
    {
        var dir = PathOf("stress", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string ExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        // Path.GetFullPath trims trailing spaces/dots, which would destroy the very leaf names
        // this helper exists to address. All callers already pass absolute paths.
        var full = Path.IsPathFullyQualified(path) ? path : Path.Combine(_root, path);
        return @"\\?\" + full;
    }

    private static void DeleteStressDir(string path)
    {
        if (_currentTestFailed)
            return;
        if (!TryDeleteTree(path))
            Console.WriteLine($"TEMP_CLEANUP_FAILED {path}");
    }

    private static void AssertNoRawBidi(CliResult result, string context)
    {
        var forbidden = new[]
        {
            '\u202A', '\u202B', '\u202C', '\u202D', '\u202E',
            '\u2066', '\u2067', '\u2068', '\u2069', '\u200E', '\u200F', '\u061C', '\u2028', '\u2029',
        };
        Check(result.StandardOutput.IndexOfAny(forbidden) < 0 && result.StandardError.IndexOfAny(forbidden) < 0,
            context + ": raw bidi/control characters must not reach stdout/stderr\n" + result.Both);
    }

    private static void ExpectCode(CliResult result, int expected, string description)
    {
        if (result.ExitCode != expected)
        {
            throw new Exception(
                $"Expected exit {expected} for {description}, got {result.ExitCode}.\nCMD: {result.CommandLine}\nSTDOUT:\n{result.StandardOutput}\nSTDERR:\n{result.StandardError}");
        }
    }

    private static byte[] StressBytes(int seed, int length)
    {
        var data = new byte[length];
        var x = unchecked((uint)seed * 2654435761u + 1013904223u);
        for (var i = 0; i < length; i++)
        {
            x = unchecked(x * 1664525u + 1013904223u);
            data[i] = (byte)(x >> 24);
        }
        return data;
    }

    private static byte[] TruncateTail(string sourcePath, string destinationPath, int cutBytes)
    {
        var bytes = File.ReadAllBytes(sourcePath);
        if (bytes.Length <= cutBytes)
            throw new Exception("archive too small to truncate");
        File.WriteAllBytes(destinationPath, bytes[..^cutBytes]);
        return bytes;
    }

    private static void MidCorrupt(string sourcePath, string destinationPath, int seed)
    {
        var bytes = File.ReadAllBytes(sourcePath);
        var random = new Random(seed);
        var start = bytes.Length / 4;
        var span = Math.Max(1, bytes.Length / 2);
        var chosen = new HashSet<int>();
        while (chosen.Count < 10)
            chosen.Add(start + random.Next(span));
        foreach (var index in chosen)
            bytes[index] ^= 0xA5;
        File.WriteAllBytes(destinationPath, bytes);
    }

    private static HashSet<int> WorkerPids()
        => Process.GetProcessesByName("HelloZip.Worker").Select(p => p.Id).ToHashSet();

    private static string[] WorkerPipeNames()
        => Directory.GetFiles(@"\\.\pipe\")
            .Select(Path.GetFileName)
            .Where(name => name is not null && name.StartsWith("HelloZip.Worker.", StringComparison.OrdinalIgnoreCase))
            .Select(name => name!)
            .ToArray();

    private static void AssertNoNewWorkers(HashSet<int> baseline, string context, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        int[] remaining = [];
        while (DateTime.UtcNow < deadline)
        {
            remaining = WorkerPids().Where(id => !baseline.Contains(id)).ToArray();
            if (remaining.Length == 0)
                return;
            Thread.Sleep(50);
        }
        throw new Exception($"{context}: zombie HelloZip.Worker.exe process(es) still alive: {string.Join(",", remaining)}");
    }

    private sealed class StressCliRun
    {
        public required Process Process { get; init; }
        public required Task<string> StdOut { get; init; }
        public required Task<string> StdErr { get; init; }
        public required string Display { get; init; }
    }

    private static StressCliRun StartStressCli(params string[] args)
    {
        var info = new ProcessStartInfo(_hzPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = _root,
        };
        info.Environment.Remove("HZ_PASSWORD");
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.StandardInput.Close();
        return new StressCliRun
        {
            Process = process,
            StdOut = stdout,
            StdErr = stderr,
            Display = "hz " + string.Join(" ", args.Select(QuoteForDisplay)),
        };
    }

    private static CliResult WaitStressCli(StressCliRun run, int timeoutMs = 180_000)
    {
        if (!run.Process.WaitForExit(timeoutMs))
        {
            try { run.Process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("timeout: " + run.Display);
        }
        var result = new CliResult(
            run.Process.ExitCode,
            run.StdOut.GetAwaiter().GetResult(),
            run.StdErr.GetAwaiter().GetResult(),
            run.Display);
        run.Process.Dispose();
        return result;
    }

    private static List<JsonElement> EntryArray(CliResult listJson)
    {
        using var doc = Json(listJson);
        return doc.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    [Trait("Category", "Stress")]
    private static void StressLongPathArchive()
    {
        var dir = StressDir("long-path");
        try
        {
            var zip = Path.Combine(dir, "longpath.zip");
            var longRelative = string.Join("/", Enumerable.Range(1, 6)
                .Select(i => $"lvl{i:D2}_{new string((char)('a' + i), 44)}")) + "/payload_long.txt";
            Check(longRelative.Length > 300, "fixture relative path should exceed 300 characters");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                var longEntry = archive.CreateEntry(longRelative, CompressionLevel.Optimal);
                using (var stream = longEntry.Open())
                {
                    var data = Encoding.UTF8.GetBytes("long path payload content");
                    stream.Write(data, 0, data.Length);
                }
                var shortEntry = archive.CreateEntry("short.txt", CompressionLevel.Optimal);
                using (var stream = shortEntry.Open())
                {
                    var data = Encoding.UTF8.GetBytes("short");
                    stream.Write(data, 0, data.Length);
                }
            }

            var baselineWorkers = WorkerPids();
            var list = Expect(0, "list long path archive", "l", zip, "--json");
            var entries = EntryArray(list);
            Check(entries.Any(e => (e.GetProperty("path").GetString() ?? "").Replace('\\', '/') == longRelative),
                "long entry path should be listed intact");
            Expect(0, "test long path archive", "t", zip);
            var outDir = Path.Combine(dir, "out");
            Expect(0, "extract long path archive", "x", zip, "-o", outDir);
            var extracted = ExtendedPath(Path.Combine(outDir, longRelative.Replace('/', '\\')));
            Check(extracted.Length > 260, "extracted full path should exceed MAX_PATH");
            Check(File.Exists(extracted), "long path output file should exist");
            Equal("long path payload content", File.ReadAllText(extracted), "long path content");
            Check(File.Exists(Path.Combine(outDir, "short.txt")), "short sibling should exist");
            AssertNoNewWorkers(baselineWorkers, "long path");
            Console.WriteLine($"      [stress] long-path relative={longRelative.Length} extractedFull={extracted.Length - 4}");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }

    [Trait("Category", "Stress")]
    private static void StressTenThousandSmallFiles()
    {
        var dir = StressDir("small-10k");
        try
        {
            var src = Path.Combine(dir, "src");
            const int dirs = 100;
            const int filesPerDir = 100;
            for (var d = 0; d < dirs; d++)
            {
                var sub = Path.Combine(src, $"d{d:D3}");
                Directory.CreateDirectory(sub);
                for (var f = 0; f < filesPerDir; f++)
                    File.WriteAllBytes(Path.Combine(sub, $"f{f:D3}.bin"), StressBytes(d * filesPerDir + f, 1024));
            }

            var archive = Path.Combine(dir, "small10k.7z");
            var baselineWorkers = WorkerPids();
            var createTimer = Stopwatch.StartNew();
            Expect(0, "create 10k small-file archive", "a", archive, src, "-f", "7z");
            createTimer.Stop();
            Expect(0, "test 10k small-file archive", "t", archive);
            var list = Expect(0, "list 10k small-file archive", "l", archive, "--json");
            using (var doc = Json(list))
                Check(doc.RootElement.GetProperty("count").GetInt32() >= 10_000, "archive should list all 10,000 files");
            var outDir = Path.Combine(dir, "out");
            Expect(0, "extract 10k small-file archive", "x", archive, "-o", outDir);

            var mismatches = 0;
            var missing = 0;
            for (var d = 0; d < dirs; d++)
            {
                for (var f = 0; f < filesPerDir; f++)
                {
                    var extracted = Path.Combine(outDir, "src", $"d{d:D3}", $"f{f:D3}.bin");
                    if (!File.Exists(extracted))
                    {
                        missing++;
                        continue;
                    }
                    var expected = StressBytes(d * filesPerDir + f, 1024);
                    if (!File.ReadAllBytes(extracted).AsSpan().SequenceEqual(expected))
                        mismatches++;
                }
            }
            Equal(0, missing, "missing extracted small files");
            Equal(0, mismatches, "small-file content mismatches");
            Equal(dirs * filesPerDir, Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).Count(), "extracted file count");
            AssertNoNewWorkers(baselineWorkers, "10k small files");
            Console.WriteLine($"      [stress] 10k createMs={createTimer.ElapsedMilliseconds} archiveBytes={new FileInfo(archive).Length} files={dirs * filesPerDir}");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }

    [Trait("Category", "Stress")]
    private static void StressCorruptAndTruncatedArchives()
    {
        var dir = StressDir("corrupt");
        try
        {
            var src = Path.Combine(dir, "src");
            Directory.CreateDirectory(Path.Combine(src, "sub"));
            File.WriteAllBytes(Path.Combine(src, "a.txt"), StressBytes(1, 82_000));
            File.WriteAllBytes(Path.Combine(src, "blob.bin"), StressBytes(2, 1_500_000));
            File.WriteAllBytes(Path.Combine(src, "sub", "data.txt"), StressBytes(3, 132_000));
            var sourceHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["a.txt"] = Sha256File(Path.Combine(src, "a.txt")),
                ["blob.bin"] = Sha256File(Path.Combine(src, "blob.bin")),
                ["sub/data.txt"] = Sha256File(Path.Combine(src, "sub", "data.txt")),
            };

            var base7z = Path.Combine(dir, "base.7z");
            var baseZip = Path.Combine(dir, "base.zip");
            var baseZstd = Path.Combine(dir, "base.tar.zst");
            Expect(0, "create corrupt-test 7z", "a", base7z, src, "-f", "7z");
            Expect(0, "create corrupt-test zip", "a", baseZip, src, "-f", "zip");
            Expect(0, "create corrupt-test tar.zst", "a", baseZstd, src);

            var baselineWorkers = WorkerPids();
            var variants = new (string Name, string Base, bool IsZip, bool Truncate, int ExpectedT, int ExpectedX)[]
            {
                ("7z-trunc100", base7z, false, true, 1, 1),
                ("7z-midcorrupt10", base7z, false, false, 1, 1),
                ("zip-trunc100", baseZip, true, true, 0, 0),
                ("zip-midcorrupt10", baseZip, true, false, 1, 1),
                ("zstd-trunc100", baseZstd, false, true, 1, 1),
                ("zstd-midcorrupt10", baseZstd, false, false, 1, 1),
            };
            foreach (var variant in variants)
            {
                var path = Path.Combine(dir, variant.Name + Path.GetExtension(variant.Base));
                if (variant.Truncate)
                    TruncateTail(variant.Base, path, 100);
                else
                    MidCorrupt(variant.Base, path, 0x5A17);
                var outDir = Path.Combine(dir, "out-" + variant.Name);
                if (variant.Name.StartsWith("7z-trunc", StringComparison.Ordinal))
                {
                    Equal(1, RunCli("l", path).ExitCode, "truncated 7z list should fail");
                    Equal(1, RunCli("t", path).ExitCode, "truncated 7z test should fail");
                    Equal(1, RunCli("x", path, "-o", outDir).ExitCode, "truncated 7z extract should fail");
                }
                else
                {
                    var list = RunCli("l", path, "--json");
                    Equal(0, list.ExitCode, $"{variant.Name} list should stay readable");
                    var test = RunCli("t", path);
                    Equal(variant.ExpectedT, test.ExitCode, $"{variant.Name} test exit code");
                    var extract = RunCli("x", path, "-o", outDir);
                    Equal(variant.ExpectedX, extract.ExitCode, $"{variant.Name} extract exit code");
                    if (variant.IsZip && variant.Truncate)
                    {
                        foreach (var (relative, expectedHash) in sourceHashes)
                        {
                            var extracted = Path.Combine(outDir, "src", relative.Replace('/', Path.DirectorySeparatorChar));
                            Check(File.Exists(extracted), $"recoverable zip-trunc100 should extract {relative}");
                            Equal(expectedHash, Sha256File(extracted), $"recoverable zip-trunc100 content {relative}");
                        }
                    }
                    else
                    {
                        Check(!File.Exists(Path.Combine(outDir, "src", "blob.bin")),
                            $"{variant.Name} failed blob must not remain in output");
                    }
                }
            }
            AssertNoNewWorkers(baselineWorkers, "corrupt/truncated");
            Console.WriteLine($"      [stress] corrupt variants={variants.Length}");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }

    [Trait("Category", "Stress")]
    private static void StressPathTraversalArchives()
    {
        var dir = StressDir("path-traversal");
        try
        {
            var evilName = "stress_evil_" + Guid.NewGuid().ToString("N") + ".txt";
            const string evilPayload = "stress-traversal-marker";
            var sandboxRoot = Path.Combine(dir, "sandbox");
            Directory.CreateDirectory(sandboxRoot);
            var zipForward = Path.Combine(dir, "traversal-forward.zip");
            var zipBackslash = Path.Combine(dir, "traversal-backslash.zip");
            var tarPath = Path.Combine(dir, "traversal.tar");

            void AddZip(string path, string evilEntry)
            {
                using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var (name, content) in new[]
                         {
                             ("good_before.txt", "before"),
                             (evilEntry, evilPayload),
                             ("good_after.txt", "after"),
                         })
                {
                    var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                    using var stream = entry.Open();
                    var bytes = Encoding.UTF8.GetBytes(content);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            AddZip(zipForward, "../../" + evilName);
            AddZip(zipBackslash, "..\\..\\" + evilName);
            using (var fs = File.Create(tarPath))
            using (var writer = new TarWriter(fs, leaveOpen: false))
            {
                foreach (var (name, content) in new[]
                         {
                             ("good_before.txt", "before"),
                             ("../../" + evilName, evilPayload),
                             ("good_after.txt", "after"),
                         })
                {
                    var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
                    {
                        DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
                    };
                    writer.WriteEntry(entry);
                }
            }

            var baselineWorkers = WorkerPids();
            foreach (var (label, archivePath) in new[]
                     {
                         ("zip-forward", zipForward),
                         ("zip-backslash", zipBackslash),
                         ("tar", tarPath),
                     })
            {
                var list = RunCli("l", archivePath, "--json");
                Equal(0, list.ExitCode, $"{label} list should be read-only and exit 0\n" + list.Both);
                Equal(1, RunCli("t", archivePath).ExitCode, $"{label} test must reject traversal");
                var outDir = Path.Combine(sandboxRoot, label, "out");
                Equal(1, RunCli("x", archivePath, "-o", outDir).ExitCode, $"{label} extract must reject traversal");
                Check(!File.Exists(Path.Combine(outDir, "good_after.txt")), $"{label} extraction must abort after rejecting traversal");
                Check(!Directory.EnumerateFiles(_root, evilName, SearchOption.AllDirectories).Any(),
                    $"{label} must not write evil file anywhere in the test root");
                Check(!File.Exists(Path.Combine(Path.GetTempPath(), evilName)),
                    $"{label} must not write evil file at temp root");
            }
            AssertNoNewWorkers(baselineWorkers, "path traversal");
            Console.WriteLine($"      [stress] traversal variants=3 evil={evilName}");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }

    [Trait("Category", "Stress")]
    private static void StressHighCompressionZeroArchive()
    {
        var dir = StressDir("high-ratio-zero");
        try
        {
            const long zeroBytes = 500L * 1024 * 1024;
            var zeroFile = Path.Combine(dir, "zeros_500m.bin");
            using (var stream = new FileStream(zeroFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.SetLength(zeroBytes);
            Equal(zeroBytes, new FileInfo(zeroFile).Length, "zero fixture length");

            var archive = Path.Combine(dir, "zeros_500m.7z");
            var baselineWorkers = WorkerPids();
            var sw = Stopwatch.StartNew();
            var created = Expect(0, "create high-ratio zero archive", "a", archive, zeroFile, "-f", "7z", "-m", "LZMA2");
            Expect(0, "test high-ratio zero archive", "t", archive);
            var outDir = Path.Combine(dir, "out");
            var rejectedDir = Path.Combine(dir, "rejected");
            var refused = RunCli("x", archive, "-o", rejectedDir, "--lang", "en");
            Equal(1, refused.ExitCode, "high-ratio extraction must be refused by the default A3 policy");
            Check(refused.StandardError.Contains("--allow-large", StringComparison.Ordinal),
                "A3 refusal must point at --allow-large: " + refused.Both);
            Check(!Directory.Exists(rejectedDir) || !Directory.EnumerateFileSystemEntries(rejectedDir).Any(),
                "A3 policy refusal must leave no extracted files");
            Expect(0, "extract high-ratio zero archive with --allow-large",
                "x", archive, "-o", outDir, "--allow-large");
            sw.Stop();
            var archiveBytes = new FileInfo(archive).Length;
            Check(archiveBytes < 1_000_000, "500MB zeros archive should compress far below 1MB");
            var ratio = (double)zeroBytes / archiveBytes;
            Check(ratio > 1000, $"compression ratio should exceed 1000x, got {ratio:F1}");
            var extracted = Path.Combine(outDir, "zeros_500m.bin");
            Check(File.Exists(extracted), "extracted zero file should exist");
            Equal(zeroBytes, new FileInfo(extracted).Length, "extracted zero file length");
            Equal(Sha256File(zeroFile), Sha256File(extracted), "extracted zero file hash");
            AssertNoNewWorkers(baselineWorkers, "high-ratio zero");
            Console.WriteLine($"      [stress] zeros500m archiveBytes={archiveBytes} ratio={ratio:F1} elapsedMs={sw.ElapsedMilliseconds}");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }

    [Trait("Category", "Stress")]
    private static void StressEncryptedHeaderRepeatedWrongPasswords()
    {
        var dir = StressDir("encrypted-wrong-password");
        try
        {
            var src = Path.Combine(dir, "src");
            Directory.CreateDirectory(Path.Combine(src, "sub"));
            WriteText(Path.Combine(src, "secret.txt"), new string('s', 61_440));
            File.WriteAllBytes(Path.Combine(src, "data.bin"), StressBytes(42, 400_000));
            WriteText(Path.Combine(src, "sub", "note.txt"), new string('n', 6_144));
            var archive = Path.Combine(dir, "secret-he.7z");
            const string right = "stress-correct-password-2026";
            const string wrongPrefix = "stress-wrong-password-";
            var create = RunCliWithInput(right + "\r\n", null, null,
                "a", archive, src, "-f", "7z", "-m", "LZMA2", "--he", "--password-stdin");
            ExpectCode(create, 0, "create encrypted-header archive");
            Check(!create.Both.Contains(right, StringComparison.Ordinal), "correct password must not be echoed");
            var archiveHash = Sha256File(archive);
            var baselineWorkers = WorkerPids();

            for (var i = 0; i < 30; i++)
            {
                var wrong = wrongPrefix + i.ToString("D2");
                var mode = i % 3;
                CliResult result;
                if (mode == 0)
                {
                    result = RunCliWithInput(wrong + "\r\n", null, null, "l", archive, "--password-stdin");
                }
                else if (mode == 1)
                {
                    result = RunCliWithInput(wrong + "\r\n", null, null, "t", archive, "--password-stdin");
                }
                else
                {
                    var outDir = Path.Combine(dir, $"wrong-out-{i:D2}");
                    result = RunCliWithInput(wrong + "\r\n", null, null, "x", archive, "-o", outDir, "--password-stdin");
                    Check(!Directory.Exists(outDir) || !Directory.EnumerateFileSystemEntries(outDir).Any(),
                        $"wrong-password extraction #{i} must not write files");
                }
                Equal(3, result.ExitCode, $"wrong-password attempt #{i} (mode {mode}) must exit 3\n" + result.Both);
                Check(!result.Both.Contains(wrong, StringComparison.Ordinal) &&
                      !result.Both.Contains(right, StringComparison.Ordinal),
                    $"wrong-password attempt #{i} must never echo passwords");
                AssertNoNewWorkers(baselineWorkers, $"wrong-password attempt #{i}");
            }

            Equal(archiveHash, Sha256File(archive), "wrong-password loop must not modify archive");
            var afterTest = RunCliWithInput(right + "\r\n", null, null, "t", archive, "--password-stdin");
            ExpectCode(afterTest, 0, "encrypted archive still tests with correct password after wrong-password loop");
            Check(!afterTest.Both.Contains(right, StringComparison.Ordinal), "correct password must not be echoed after loop");
            AssertNoNewWorkers(baselineWorkers, "encrypted wrong-password final");
            Console.WriteLine($"      [stress] wrong-password attempts=30 archiveBytes={new FileInfo(archive).Length}");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }

    [Trait("Category", "Stress")]
    private static void StressSpecialUnicodeFilenames()
    {
        var dir = StressDir("special-filenames");
        try
        {
            var src = Path.Combine(dir, "src");
            Directory.CreateDirectory(src);
            var files = new (string Name, string Content)[]
            {
                ("emoji 🚀😀.txt", "emoji content 🚀😀"),
                ("生僻字-𠀀-𪚥-龘.txt", "rare CJK content"),
                ("RTL-\u202Egnp.exe.txt", "RTL content"),
                ("  leading and  middle spaces.txt", "space content"),
                ("组合字符-e\u0301.txt", "combining content"),
            };
            foreach (var (name, content) in files)
                WriteText(Path.Combine(src, name), content);

            var baselineWorkers = WorkerPids();
            foreach (var format in new[] { "7z", "zip" })
            {
                var archive = Path.Combine(dir, "special." + format);
                Expect(0, $"create special filename {format} archive", "a", archive, src, "-f", format);
                var listJson = Expect(0, $"list special filename {format} archive", "l", archive, "--json");
                var entries = EntryArray(listJson);
                foreach (var (name, _) in files)
                {
                    var expected = "src/" + name;
                    Check(entries.Any(e => string.Equals(
                              (e.GetProperty("path").GetString() ?? "").Replace('\\', '/'),
                              expected, StringComparison.Ordinal)),
                        $"{format} JSON list should contain exact name '{expected}'");
                }
                var humanList = Expect(0, $"list special filename {format} archive human", "l", archive);
                AssertNoRawBidi(humanList, $"{format} human list");
                Check(humanList.StandardOutput.Contains("\\u202E", StringComparison.Ordinal),
                    $"{format} human list must show RLO as visible escape \\u202E");
                var test = Expect(0, $"test special filename {format} archive", "t", archive);
                AssertNoRawBidi(test, $"{format} test output");
                var outDir = Path.Combine(dir, "out-" + format);
                var extract = Expect(0, $"extract special filename {format} archive", "x", archive, "-o", outDir);
                AssertNoRawBidi(extract, $"{format} extract output");
                foreach (var (name, content) in files)
                {
                    var extracted = Path.Combine(outDir, "src", name);
                    Check(File.Exists(extracted), $"{format} extraction should preserve exact name '{name}'");
                    Equal(content, File.ReadAllText(extracted), $"{format} content for '{name}'");
                }
                Equal(files.Length, Directory.EnumerateFiles(Path.Combine(outDir, "src"), "*", SearchOption.AllDirectories).Count(),
                    $"{format} extracted file count");
            }

            // Trailing-space entry: Windows cannot safely materialize a trailing-space leaf; extraction
            // must reject it instead of aliasing to "trail.txt" or overwriting a sibling.
            var trailingZip = Path.Combine(dir, "trailing-space.zip");
            using (var archive = ZipFile.Open(trailingZip, ZipArchiveMode.Create))
            {
                foreach (var (name, content) in new[]
                         {
                             ("good_before.txt", "before"),
                             ("trail.txt ", "trailing-space payload"),
                             ("good_after.txt", "after"),
                         })
                {
                    var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                    using var stream = entry.Open();
                    var bytes = Encoding.UTF8.GetBytes(content);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            var trailingList = RunCli("l", trailingZip, "--json");
            Equal(0, trailingList.ExitCode, "trailing-space archive should stay listable\n" + trailingList.Both);
            Equal(1, RunCli("t", trailingZip).ExitCode, "trailing-space entry must be rejected by test");
            var trailingOut = Path.Combine(dir, "trailing-out");
            Equal(1, RunCli("x", trailingZip, "-o", trailingOut).ExitCode, "trailing-space entry must be rejected by extract");
            Check(!File.Exists(ExtendedPath(Path.Combine(trailingOut, "trail.txt "))),
                "trailing-space output file must not be created");
            Check(!File.Exists(Path.Combine(trailingOut, "trail.txt")),
                "trailing-space entry must not alias to trail.txt");
            Check(!Directory.Exists(trailingOut) ||
                  !Directory.EnumerateFiles(trailingOut, "*", SearchOption.AllDirectories)
                      .Any(f => Path.GetFileName(f).EndsWith(' ')),
                "no trailing-space leaf may be materialized in output");

            // Compressing a trailing-space source leaf via extended path without an alias must fail closed.
            var trailingSourceDir = Path.Combine(dir, "trailing-src");
            Directory.CreateDirectory(trailingSourceDir);
            var trailingSource = ExtendedPath(Path.Combine(trailingSourceDir, "leaf.txt "));
            File.WriteAllText(trailingSource, "trailing source payload");
            var trailingSourceArchive = Path.Combine(dir, "trailing-source.zip");
            var trailingCreate = RunCli("a", trailingSourceArchive, trailingSource, "-f", "zip", "--lang", "en");
            Equal(1, trailingCreate.ExitCode, "trailing-space source without alias must fail closed");
            Check(!File.Exists(trailingSourceArchive), "failed trailing-space source create must not produce an archive");

            AssertNoNewWorkers(baselineWorkers, "special filenames");
            Console.WriteLine($"      [stress] special names formats=2 trailing-space=safe-reject");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }

    [Trait("Category", "Stress")]
    private static void StressConcurrentMultiInstance()
    {
        var dir = StressDir("concurrent-3-hz");
        try
        {
            const int sources = 3;
            const int filesPerSource = 32;
            const int fileSize = 256 * 1024;
            var expected = new List<Dictionary<string, string>>();
            for (var i = 0; i < sources; i++)
            {
                var src = Path.Combine(dir, $"src{i}");
                Directory.CreateDirectory(src);
                var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var f = 0; f < filesPerSource; f++)
                {
                    var file = Path.Combine(src, $"data-{f:D2}.bin");
                    File.WriteAllBytes(file, StressBytes(1000 + i * 100 + f, fileSize));
                    hashes[Path.Combine("src" + i, $"data-{f:D2}.bin")] = Sha256File(file);
                }
                expected.Add(hashes);
            }

            var baselineWorkers = WorkerPids();
            var baselinePipes = WorkerPipeNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var observedPipes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var observedWorkers = new HashSet<int>();
            var pollLock = new object();
            using var pollStop = new CancellationTokenSource();
            var poller = Task.Run(() =>
            {
                while (!pollStop.IsCancellationRequested)
                {
                    try
                    {
                        var pipes = WorkerPipeNames();
                        var workers = WorkerPids();
                        lock (pollLock)
                        {
                            foreach (var pipe in pipes)
                                if (!baselinePipes.Contains(pipe))
                                    observedPipes.Add(pipe);
                            foreach (var pid in workers)
                                if (!baselineWorkers.Contains(pid))
                                    observedWorkers.Add(pid);
                        }
                    }
                    catch
                    {
                        // transient pipe/process enumeration failures are retried on the next tick
                    }
                    Thread.Sleep(10);
                }
            });
            try
            {
                // Three concurrent compress operations on independent archives.
                var compressRuns = new List<StressCliRun>();
                var archives = new List<string>();
                for (var i = 0; i < sources; i++)
                {
                    var archive = Path.Combine(dir, $"archive{i}.7z");
                    archives.Add(archive);
                    compressRuns.Add(StartStressCli("a", archive, Path.Combine(dir, $"src{i}"), "-f", "7z", "--lang", "en"));
                }
                var compressResults = compressRuns.Select(run => WaitStressCli(run)).ToList();
                for (var i = 0; i < sources; i++)
                {
                    ExpectCode(compressResults[i], 0, $"concurrent compress #{i}");
                    Check(File.Exists(archives[i]), $"concurrent compress #{i} output archive should exist");
                }
                Check(archives.Select(Sha256File).Distinct(StringComparer.OrdinalIgnoreCase).Count() == sources,
                    "three concurrent archives must contain distinct content");

                // Three concurrent extract operations; independent output directories must stay isolated.
                var extractRuns = new List<StressCliRun>();
                var outDirs = new List<string>();
                for (var i = 0; i < sources; i++)
                {
                    var outDir = Path.Combine(dir, $"out{i}");
                    outDirs.Add(outDir);
                    extractRuns.Add(StartStressCli("x", archives[i], "-o", outDir, "--lang", "en"));
                }
                var extractResults = extractRuns.Select(run => WaitStressCli(run)).ToList();
                for (var i = 0; i < sources; i++)
                {
                    ExpectCode(extractResults[i], 0, $"concurrent extract #{i}");
                    foreach (var (relativePath, expectedHash) in expected[i])
                    {
                        var extracted = Path.Combine(outDirs[i], relativePath.Replace('/', Path.DirectorySeparatorChar));
                        Check(File.Exists(extracted), $"concurrent extract #{i} missing {relativePath}");
                        Equal(expectedHash, Sha256File(extracted), $"concurrent extract #{i} content {relativePath}");
                    }
                    Equal(filesPerSource, Directory.EnumerateFiles(outDirs[i], "*", SearchOption.AllDirectories).Count(),
                        $"concurrent extract #{i} file count");
                }

            }
            finally
            {
                pollStop.Cancel();
                try { poller.Wait(5000); } catch { }
            }

            var capturedPipes = observedPipes.ToList();
            var capturedWorkers = observedWorkers.ToList();
            Check(capturedPipes.Count >= sources,
                $"expected at least {sources} distinct worker pipe names during concurrent runs, captured {capturedPipes.Count}: {string.Join(",", capturedPipes)}");
            Check(capturedWorkers.Count >= sources,
                $"expected at least {sources} distinct worker PIDs during concurrent runs, captured {capturedWorkers.Count}: {string.Join(",", capturedWorkers)}");
            foreach (var pipe in capturedPipes)
                Check(Regex.IsMatch(pipe, @"^HelloZip\.Worker\.[0-9a-fA-F]{32}$"),
                    $"worker pipe name should include a unique GUID token, got '{pipe}'");
            AssertNoNewWorkers(baselineWorkers, "concurrent 3x hz");
            Console.WriteLine($"      [stress] concurrent sources={sources} pipes={capturedPipes.Count} workers={capturedWorkers.Count}");
        }
        finally
        {
            DeleteStressDir(dir);
        }
    }
}
