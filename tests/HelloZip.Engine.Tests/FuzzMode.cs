using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Hz = HelloZip.Core;

namespace HelloZip.Engine.Tests;

/// <summary>
/// Opt-in, deterministic, time-boxed fuzzing for the native engine paths/options (FZ-01/FZ-02).
/// Invoked only with --fuzz; normal runner execution never touches this class.
/// </summary>
internal static class FuzzMode
{
    public static bool IsRequested(string[] args) => args.Any(a => a == "--fuzz");

    public static int Run(string[] args, string enginePath, string officialPath)
    {
        var seconds = GetInt(args, "--seconds", 10);
        var seed = GetInt(args, "--seed", 20261228);
        if (seconds < 1) seconds = 1;
        var (workDir, selfCreated, parentDir, parentCreated) = PrepareWorkDirectory(args, seed, "engine");
        var succeeded = false;
        try
        {
            var findings = Path.Combine(workDir, "findings");
            var pathSeconds = Math.Max(1, seconds / 2);
            var optionSeconds = Math.Max(1, seconds - pathSeconds);
            var totalAnomalies = 0;
            using var engine = Hz.ArchiveEngineFactory.CreateInProcess(enginePath, officialPath);
            totalAnomalies += RunPathFuzz(engine, workDir, findings, seed ^ 0x51A7, pathSeconds);
            totalAnomalies += RunOptionFuzz(engine, workDir, findings, seed ^ 0x0F71, optionSeconds);
            succeeded = totalAnomalies == 0;
            return totalAnomalies == 0 ? 0 : 1;
        }
        finally
        {
            CleanupOwnedWorkDirectory(workDir, selfCreated, parentDir, parentCreated, succeeded);
        }
    }

    private static (string WorkDir, bool SelfCreated, string? ParentDir, bool ParentCreated) PrepareWorkDirectory(
        string[] args, int seed, string stage)
    {
        var explicitWorkDir = GetOption(args, "--work-dir");
        if (explicitWorkDir is not null)
        {
            // Caller-owned directory: the runner never deletes it.
            Directory.CreateDirectory(explicitWorkDir);
            return (explicitWorkDir, false, null, false);
        }

        var parentDir = Path.Combine(Path.GetTempPath(), "HelloZip.Fuzz");
        var parentExisted = Directory.Exists(parentDir);
        Directory.CreateDirectory(parentDir);
        var workDir = Path.Combine(parentDir, stage + "-" + seed);
        var selfCreated = false;
        if (!Directory.Exists(workDir))
        {
            // Claim the default directory atomically: create a unique sibling and rename it onto the
            // final name. The rename fails if another process created the same default path first,
            // so pre-existing or concurrent foreign directories are never treated as ours.
            var staging = workDir + ".create-" + Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(staging);
                try
                {
                    Directory.Move(staging, workDir);
                    selfCreated = true;
                }
                catch (IOException)
                {
                    // Someone else owns this default directory; leave it untouched.
                }
            }
            finally
            {
                TryRemoveDirectory(staging);
            }
            if (!Directory.Exists(workDir))
                Directory.CreateDirectory(workDir);
        }
        return (workDir, selfCreated, parentDir, !parentExisted);
    }

    private static void CleanupOwnedWorkDirectory(
        string workDir, bool selfCreated, string? parentDir, bool parentCreated, bool succeeded)
    {
        if (!selfCreated) return;
        if (!succeeded)
        {
            // Keep findings as failure evidence.
            Console.WriteLine($"FUZZ_WORKDIR retained={workDir}");
            return;
        }
        if (!TryRemoveDirectory(workDir)) return;
        if (parentCreated && parentDir is not null)
        {
            try
            {
                if (Directory.Exists(parentDir) && !Directory.EnumerateFileSystemEntries(parentDir).Any())
                    Directory.Delete(parentDir);
            }
            catch
            {
                // Best-effort parent cleanup; an unrelated entry keeps the parent alive.
            }
        }
    }

    private static bool TryRemoveDirectory(string path)
    {
        try
        {
            var extended = TestContext.Extended(path);
            if (!Directory.Exists(extended)) return true;
            foreach (var file in Directory.EnumerateFiles(extended, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(extended, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int RunPathFuzz(Hz.IArchiveEngine engine, string workDir, string findings, int seed, int seconds)
    {
        const string phase = "native-path";
        var random = new Random(seed);
        var watch = Stopwatch.StartNew();
        long cases = 0;
        var anomalies = 0;
        var sentinelDir = Path.Combine(workDir, "sentinel");
        Directory.CreateDirectory(sentinelDir);
        var sentinel = Path.Combine(sentinelDir, "marker.txt");
        File.WriteAllText(sentinel, "sentinel-" + seed);
        var sentinelHash = TestContext.Sha256(sentinel);
        var caseDir = Path.Combine(workDir, "case");
        var baseZip = Path.Combine(workDir, "base.zip");
        WriteZip(baseZip, "base.txt", "BASE");
        var pathSeeds = new[]
        {
            "../escape.txt", "..\\escape.txt", "../../../../escape.txt", "/abs.txt", "\\abs.txt",
            "C:\\abs.txt", "\\\\server\\share\\x", "\\\\?\\C:\\x", "a:b", "a:b.txt", "CON", "NUL.txt",
            "CON .txt", "COM1", "LPT9.txt", "trail.", "trail ", "a//b", "a/./b", ".", "..", "a\\..\\b",
            "a/b/c.txt", "\u202E.txt", "\uD800.txt", "𠀀.txt", "\u0001.txt", "。 ", new string('n', 255) + ".txt",
            new string('m', 300),
        };
        var segments = new[] { "a", "sub", "..", ".", "CON", "x:y", " ", "trail.", "b", "\u202E", "𠀀" };
        string NextPath()
        {
            var r = random.Next(100);
            if (r < 55)
                return pathSeeds[random.Next(pathSeeds.Length)];
            var count = 1 + random.Next(5);
            var parts = new string[count];
            for (var i = 0; i < count; i++)
                parts[i] = segments[random.Next(segments.Length)];
            var sep = random.Next(2) == 0 ? "/" : "\\";
            return string.Join(sep, parts);
        }

        try
        {
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                var candidate = NextPath();
                if (candidate.Length == 0) candidate = "empty.txt";
                var remove = random.Next(5) == 0;
                cases++;
                try
                {
                    if (remove)
                    {
                        var renameCopy = Path.Combine(caseDir, "rename.zip");
                        Directory.CreateDirectory(caseDir);
                        File.Copy(baseZip, renameCopy, overwrite: true);
                        try
                        {
                            engine.RenameArchiveItem(renameCopy, 0, candidate);
                            using var opened = engine.OpenArchive(renameCopy);
                            foreach (var entry in opened.GetEntries())
                            {
                                if (!IsSafeArchivePath(entry.RelativePath))
                                    throw new InvalidOperationException("unsafe entry path accepted after rename: " + entry.RelativePath);
                            }
                        }
                        catch (Hz.HelloZipException)
                        {
                            // Expected rejection of unsafe rename targets.
                        }
                        finally
                        {
                            TryDeleteFile(renameCopy);
                        }
                    }
                    else
                    {
                        Directory.CreateDirectory(caseDir);
                        var archive = Path.Combine(caseDir, "input.zip");
                        var outDir = Path.Combine(caseDir, "out");
                        TryDeleteFile(archive);
                        DeleteDirectory(caseDir);
                        Directory.CreateDirectory(caseDir);
                        WriteZip(archive, candidate, "payload");
                        try
                        {
                            using var opened = engine.OpenArchive(archive);
                            opened.Extract(outDir);
                        }
                        catch (Hz.HelloZipException)
                        {
                            // Rejected malicious names/path traversal are expected.
                        }
                        finally
                        {
                            DeleteDirectory(outDir);
                            TryDeleteFile(archive);
                        }
                    }

                    if (TestContext.Sha256(sentinel) != sentinelHash)
                        throw new InvalidOperationException("sentinel outside destination was modified");
                    foreach (var file in Directory.EnumerateFiles(workDir, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(workDir, file);
                        if (relative.StartsWith("sentinel" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                            relative.StartsWith("case" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                            relative.StartsWith("findings" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(relative, "base.zip", StringComparison.OrdinalIgnoreCase))
                            continue;
                        throw new InvalidOperationException("unexpected file outside case directory: " + relative);
                    }
                }
                catch (Exception exception) when (exception is ArgumentException && string.IsNullOrWhiteSpace(candidate))
                {
                    // Host API argument validation for an empty/whitespace rename target is an
                    // expected usage rejection, not a native parser anomaly.
                }
                catch (Exception exception)
                {
                    anomalies++;
                    RecordAnomaly(findings, phase, seed, cases, candidate, exception);
                }
            }
        }
        finally
        {
            DeleteDirectory(caseDir);
            TryDeleteFile(baseZip);
            DeleteDirectory(sentinelDir);
        }
        PrintResult(phase, seed, cases, anomalies, watch.ElapsedMilliseconds);
        return anomalies;
    }

    private static int RunOptionFuzz(Hz.IArchiveEngine engine, string workDir, string findings, int seed, int seconds)
    {
        const string phase = "native-options";
        var random = new Random(seed);
        var watch = Stopwatch.StartNew();
        long cases = 0;
        var anomalies = 0;
        var caseDir = Path.Combine(workDir, "opt-case");
        Directory.CreateDirectory(caseDir);
        var input = Path.Combine(caseDir, "input.bin");
        File.WriteAllBytes(input, Enumerable.Range(0, 64).Select(i => (byte)(i * 7)).ToArray());
        var templates = new[]
        {
            "level=5;method=LZMA2;threads=4;dict=16m;solid=1;volume=16k;raw=mt=on",
            "level=1;threads=1;fb=32;tm=on;tc=off;ta=off",
            "method=ZSTD;level=3;dict=1m",
            "raw=he=on;raw=em=AES256;level=0",
            "raw=mt=on;mt=off;raw=;level=5",
        };
        var numbers = new[] { "0", "1", "22", "23", "256", "257", "273", "274", "4294967295", "18446744073709551615", "0005", "+5", "-1", "0x10", "12abc", " 5 ", "1k", "16m", "999999999999999999999" };
        var keys = new[] { "level", "method", "threads", "dict", "solid", "volume", "raw", "fb", "tm", "tc", "ta", "he", "em", "unknown", "" };
        var optionAlphabet = ";=raw\t \r\n0123456789+-*?abcdefz中𠀀";
        string NextOptions()
        {
            var mode = random.Next(100);
            if (mode < 35)
                return templates[random.Next(templates.Length)];
            if (mode < 70)
            {
                var token = keys[random.Next(keys.Length)] + "=" + numbers[random.Next(numbers.Length)] + ";" +
                            keys[random.Next(keys.Length)] + "=" + numbers[random.Next(numbers.Length)];
                return random.Next(3) == 0 ? token + ";raw=" + new string('r', random.Next(1, 20)) : token;
            }
            if (mode < 85)
            {
                var chars = templates[random.Next(templates.Length)].ToCharArray();
                var mutations = 1 + random.Next(4);
                for (var m = 0; m < mutations; m++)
                {
                    var index = random.Next(chars.Length);
                    chars[index] = optionAlphabet[random.Next(optionAlphabet.Length)];
                }
                return new string(chars);
            }
            return new string(Enumerable.Range(0, 1 + random.Next(80))
                .Select(_ => optionAlphabet[random.Next(optionAlphabet.Length)]).ToArray());
        }

        try
        {
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                var options = NextOptions();
                var format = random.Next(2) == 0 ? "zip" : "7z";
                var output = Path.Combine(caseDir, "out." + format);
                cases++;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(caseDir, "out." + format + "*"))
                        TryDeleteFile(file);
                    var succeeded = false;
                    try
                    {
                        engine.CreateArchive([input], output, format, new Hz.CreateArchiveOptions { Options = options });
                        succeeded = true;
                    }
                    catch (Hz.HelloZipException)
                    {
                        // Expected HRESULT failure for malformed/out-of-range options.
                    }
                    var outputs = Directory.GetFiles(caseDir, "out." + format + "*");
                    if (succeeded)
                    {
                        if (outputs.Length == 0)
                            throw new InvalidOperationException("CreateArchive succeeded but produced no output");
                        using var opened = engine.OpenArchive(outputs[0]);
                        opened.Test();
                    }
                    else if (outputs.Length > 0)
                    {
                        throw new InvalidOperationException("failed CreateArchive left a final/volume output file");
                    }
                    foreach (var pattern in new[] { ".hz-tmp-*", ".hz-lock-*", ".hz-vol-*", "hz-ext-*.tmp" })
                    {
                        if (Directory.EnumerateFiles(caseDir, pattern, SearchOption.AllDirectories).Any())
                            throw new InvalidOperationException("staging residue after option fuzz case: " + pattern);
                    }
                }
                catch (Exception exception)
                {
                    anomalies++;
                    RecordAnomaly(findings, phase, seed, cases, options, exception);
                }
                finally
                {
                    foreach (var file in Directory.EnumerateFiles(caseDir, "out." + format + "*"))
                        TryDeleteFile(file);
                }
            }
        }
        finally
        {
            DeleteDirectory(caseDir);
        }
        PrintResult(phase, seed, cases, anomalies, watch.ElapsedMilliseconds);
        return anomalies;
    }

    private static bool IsSafeArchivePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith('/') || path.StartsWith('\\') || path.Contains(':'))
            return false;
        foreach (var segment in path.Split('/', '\\'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..") return false;
            if (segment.EndsWith('.') || segment.EndsWith(' ')) return false;
            var stem = segment.Split('.')[0].TrimEnd(' ');
            if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("COM1", StringComparison.OrdinalIgnoreCase) || stem.Equals("LPT1", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static void WriteZip(string path, string entryName, string content)
    {
        using var stream = new FileStream(TestContext.Extended(path), FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
        using var entryStream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        entryStream.Write(bytes, 0, bytes.Length);
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            var extended = TestContext.Extended(path);
            if (!Directory.Exists(extended)) return;
            foreach (var file in Directory.EnumerateFiles(extended, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(extended, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for a fuzz case directory.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            var extended = TestContext.Extended(path);
            if (File.Exists(extended)) File.Delete(extended);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static void RecordAnomaly(string findings, string phase, int seed, long caseIndex, string input, Exception exception)
    {
        Console.WriteLine($"FUZZ_ANOMALY phase={phase} seed={seed} case={caseIndex} type={exception.GetType().Name} message={exception.Message.Replace('\n', ' ')}");
        try
        {
            Directory.CreateDirectory(findings);
            var name = $"{phase}-{seed}-{caseIndex}.txt";
            File.WriteAllText(Path.Combine(findings, name),
                $"phase={phase}\nseed={seed}\ncase={caseIndex}\ninput={input}\ntype={exception.GetType().FullName}\nmessage={exception.Message}\nstack={exception.StackTrace}\n");
        }
        catch
        {
            // Recording is best-effort; the anomaly still fails the run.
        }
    }

    private static void PrintResult(string phase, int seed, long cases, int anomalies, long elapsedMs)
        => Console.WriteLine($"FUZZ_RESULT phase={phase} seed={seed} cases={cases} anomalies={anomalies} elapsedMs={elapsedMs}");

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private static int GetInt(string[] args, string name, int fallback)
        => int.TryParse(GetOption(args, name), out var value) ? value : fallback;
}
