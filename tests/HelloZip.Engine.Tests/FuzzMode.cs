using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hz = HelloZip.Core;

namespace HelloZip.Engine.Tests;

/// <summary>
/// Opt-in, deterministic, time-boxed fuzzing for the native engine paths/options (FZ-01/FZ-02)
/// and mutated archive bytes/metadata through the isolated worker (FZ-03).
/// Invoked only with --fuzz; normal runner execution never touches this class.
/// </summary>
internal static class FuzzMode
{
    public static bool IsRequested(string[] args) => args.Any(a => a == "--fuzz");

    public static int Run(string[] args, string enginePath, string officialPath)
    {
        var replay = GetOption(args, "--replay");
        if (!string.IsNullOrWhiteSpace(replay))
            return RunArchiveReplay(args, enginePath, officialPath, replay);

        var seconds = GetInt(args, "--seconds", 10);
        if (seconds < 1) seconds = 1;
        var seed = GetInt(args, "--seed", 20261228);
        var phase = GetFuzzPhase(args);
        if (phase is "all") phase = null;
        if (phase is not (null or "native-path" or "native-options" or "archive-bytes"))
        {
            Console.Error.WriteLine("Unknown --fuzz phase: " + phase);
            return 2;
        }
        var mode = (GetOption(args, "--mode") ?? "in-process").ToLowerInvariant();
        if (mode is not ("in-process" or "worker"))
        {
            Console.Error.WriteLine("Unknown --mode: " + mode);
            return 2;
        }

        var (workDir, selfCreated, parentDir, parentCreated) = PrepareWorkDirectory(args, seed, "engine");
        var succeeded = false;
        try
        {
            var findings = Path.Combine(workDir, "findings");
            if (phase == "archive-bytes")
            {
                // FZ-03 always runs inside the isolated worker (Job Object backed by WorkerEngine).
                var archiveAnomalies = RunArchiveByteFuzz(workDir, findings, seed ^ 0x0F03, seconds, enginePath, officialPath);
                succeeded = archiveAnomalies == 0;
                return archiveAnomalies == 0 ? 0 : 1;
            }

            var pathSeconds = Math.Max(1, seconds / 2);
            var optionSeconds = Math.Max(1, seconds - pathSeconds);
            var totalAnomalies = 0;
            using var engine = mode == "worker"
                ? new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable(), enginePath, officialPath)
                : Hz.ArchiveEngineFactory.CreateInProcess(enginePath, officialPath);
            if (phase is null)
            {
                totalAnomalies += RunPathFuzz(engine, workDir, findings, seed ^ 0x51A7, pathSeconds);
                totalAnomalies += RunOptionFuzz(engine, workDir, findings, seed ^ 0x0F71, optionSeconds);
            }
            else if (phase == "native-path")
            {
                totalAnomalies += RunPathFuzz(engine, workDir, findings, seed ^ 0x51A7, seconds);
            }
            else
            {
                totalAnomalies += RunOptionFuzz(engine, workDir, findings, seed ^ 0x0F71, seconds);
            }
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

    private static bool TryRemoveDirectory(string path) => TestContext.TryDeleteTree(path);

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

    private sealed record ArchiveFuzzSeed(
        string Name, string Family, string MainFileName, byte[] MainBytes,
        IReadOnlyList<KeyValuePair<string, byte[]>> Companions, string? Password);

    private static int RunArchiveByteFuzz(string workDir, string findings, int seed, int seconds, string enginePath, string officialPath)
    {
        const string phase = "archive-bytes";
        var random = new Random(seed);
        var watch = Stopwatch.StartNew();
        long cases = 0;
        var anomalies = 0;
        var caseDir = Path.Combine(workDir, "case");
        var seedRoot = Path.Combine(workDir, "seed-base");
        var sentinelDir = Path.Combine(workDir, "sentinel");
        var sentinelMarker = Path.Combine(sentinelDir, "marker.txt");
        Directory.CreateDirectory(sentinelDir);
        File.WriteAllText(sentinelMarker, "sentinel-archive-" + seed);
        var sentinelHash = TestContext.Sha256(sentinelMarker);
        var originalSilent = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalInactivity = Hz.Worker.WorkerConnection.RequestInactivityTimeout;
        var workerPath = Program.FindWorkerExecutable();
        var baselineWorkers = GetWorkerProcessIds();
        Hz.Worker.WorkerConnection.SilentRequestTimeout = TimeSpan.FromSeconds(4);
        Hz.Worker.WorkerConnection.RequestInactivityTimeout = TimeSpan.FromSeconds(4);
        Hz.Worker.WorkerEngine? worker = null;
        try
        {
            var seeds = CreateArchiveByteSeeds(seedRoot, enginePath, officialPath);
            Console.WriteLine($"FUZZ_INFO phase={phase} seeds={seeds.Count}");
            if (seeds.Count == 0)
                throw new InvalidOperationException("no archive seeds could be created");
            worker = new Hz.Worker.WorkerEngine(workerPath, enginePath, officialPath);
            _ = worker.GetFormats();
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                var source = seeds[random.Next(seeds.Count)];
                var mutated = MutateArchiveBytes(source, random, out var mutation);
                cases++;
                DeleteDirectory(caseDir);
                Directory.CreateDirectory(caseDir);
                var archivePath = Path.Combine(caseDir, source.MainFileName);
                File.WriteAllBytes(TestContext.Extended(archivePath), mutated);
                foreach (var pair in source.Companions)
                    File.WriteAllBytes(TestContext.Extended(Path.Combine(caseDir, pair.Key)), pair.Value);
                var extractDir = Path.Combine(caseDir, "extract");
                Exception? anomaly = null;
                string? limitReason = null;
                var startCountBefore = worker.WorkerStartCount;
                using var control = new Hz.ArchiveControl();
                var caseOptions = new Hz.ExtractOptions
                {
                    Control = control,
                    Callbacks = source.Password is null
                        ? null
                        : new Hz.ArchiveCallbacks { PasswordProvider = () => source.Password },
                };
                using var watchCts = new CancellationTokenSource();
                var watchdog = Task.Run(() =>
                {
                    while (!watchCts.IsCancellationRequested)
                    {
                        var stats = DirectoryStats(extractDir);
                        if (stats.Files > 2000)
                        {
                            limitReason = "extract-files";
                            control.Cancel();
                            break;
                        }
                        if (stats.Bytes > 32UL * 1024 * 1024)
                        {
                            limitReason = "extract-bytes";
                            control.Cancel();
                            break;
                        }
                        Thread.Sleep(25);
                    }
                });
                var caseWatch = Stopwatch.StartNew();
                try
                {
                    using var session = worker.OpenArchive(
                        archivePath, source.Password is null ? null : () => source.Password);
                    _ = session.FormatName;
                    _ = session.BackendName;
                    _ = session.Count;
                    var entries = session.GetEntries();
                    _ = entries.Count;
                    session.Test(caseOptions);
                    session.Extract(extractDir, caseOptions);
                }
                catch (Exception exception) when (IsExpectedArchiveRejection(exception))
                {
                    // A corrupt/malicious archive is expected to be rejected cleanly.
                }
                catch (Exception exception)
                {
                    anomaly = exception;
                }
                watchCts.Cancel();
                try { watchdog.Wait(TimeSpan.FromSeconds(2)); } catch { }
                if (anomaly is null && limitReason is not null)
                    anomaly = new InvalidOperationException("archive extraction exceeded the watchdog limit: " + limitReason);
                if (anomaly is null && (worker.WorkerProcessId == 0 || worker.WorkerStartCount != startCountBefore))
                    anomaly = new InvalidOperationException("worker crashed or restarted during the archive fuzz case");
                if (anomaly is null && caseWatch.Elapsed > TimeSpan.FromSeconds(12))
                    anomaly = new TimeoutException("archive fuzz case exceeded its wall-clock budget: " + caseWatch.ElapsedMilliseconds + " ms");
                if (anomaly is null && SentinelChanged(sentinelDir, sentinelMarker, sentinelHash))
                    anomaly = new InvalidOperationException("sentinel outside the extraction directory was modified");
                if (anomaly is null)
                {
                    var unexpected = FindUnexpectedFiles(workDir);
                    if (unexpected is not null)
                        anomaly = new InvalidOperationException("unexpected file outside the case directory: " + unexpected);
                }
                if (anomaly is null)
                {
                    var residue = FindStagingResidue(workDir);
                    if (residue is not null)
                        anomaly = new InvalidOperationException("staging residue after archive fuzz case: " + residue);
                }
                if (anomaly is not null)
                {
                    anomalies++;
                    RecordArchiveFinding(findings, phase, seed, cases, source, mutation, mutated, anomaly);
                }
                if (worker.WorkerProcessId == 0 || worker.WorkerStartCount != startCountBefore)
                {
                    // Record the crash/timeout first, then replace the worker before the next case.
                    try { worker.Dispose(); } catch { }
                    worker = new Hz.Worker.WorkerEngine(workerPath, enginePath, officialPath);
                    _ = worker.GetFormats();
                }
                DeleteDirectory(caseDir);
            }
        }
        catch (Exception exception)
        {
            anomalies++;
            Console.WriteLine($"FUZZ_ANOMALY phase={phase} seed={seed} case={Math.Max(1, cases)} type={exception.GetType().Name} message={exception.Message.Replace('\n', ' ')}");
            RecordAnomaly(findings, phase, seed, Math.Max(1, cases), "archive-bytes-setup", exception);
        }
        finally
        {
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalSilent;
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = originalInactivity;
            if (worker is not null)
            {
                var workerPid = worker.WorkerProcessId;
                try { worker.Dispose(); } catch { }
                WaitForWorkerExit(workerPid, TimeSpan.FromSeconds(3));
                worker = null;
            }
            var leftover = GetWorkerProcessIds().Where(pid => !baselineWorkers.Contains(pid)).ToArray();
            if (leftover.Length > 0)
            {
                anomalies++;
                Console.WriteLine($"FUZZ_ANOMALY phase={phase} seed={seed} case={cases} type=ResidualWorker message=worker pids: {string.Join(",", leftover)}");
                foreach (var pid in leftover)
                    TryKillProcessTree(pid);
            }
            DeleteDirectory(caseDir);
            DeleteDirectory(sentinelDir);
            DeleteDirectory(seedRoot);
        }
        PrintResult(phase, seed, cases, anomalies, watch.ElapsedMilliseconds);
        return anomalies;
    }

    private static List<ArchiveFuzzSeed> CreateArchiveByteSeeds(string seedRoot, string enginePath, string officialPath)
    {
        var seeds = new List<ArchiveFuzzSeed>();
        TestContext.EnsureDirectory(seedRoot);
        var inputDir = Path.Combine(seedRoot, "input");
        TestContext.EnsureDirectory(Path.Combine(inputDir, "sub"));
        var text = new StringBuilder();
        for (var i = 0; i < 120; i++)
            text.Append("HelloZip fuzz seed 0123456789 abcdef line ").Append(i).Append('\n');
        TestContext.WriteText(Path.Combine(inputDir, "hello.txt"), text.ToString());
        var data = new byte[8192];
        new Random(424242).NextBytes(data);
        TestContext.WriteFile(Path.Combine(inputDir, "data.bin"), data);
        TestContext.WriteText(Path.Combine(inputDir, "sub", "中文名.txt"), new string('中', 200));
        TestContext.WriteFile(Path.Combine(inputDir, "empty.bin"), []);
        var big = new byte[48 * 1024];
        new Random(515151).NextBytes(big);
        var bigInput = Path.Combine(seedRoot, "big.bin");
        TestContext.WriteFile(bigInput, big);

        using var engine = Hz.ArchiveEngineFactory.CreateInProcess(enginePath, officialPath);
        const string password = "fuzz-pw";
        void TryCreate(string name, string family, string format, string options, bool inputIsDir, string? pwd, bool headers, bool volume = false)
        {
            var dir = Path.Combine(seedRoot, "out-" + name);
            TestContext.EnsureDirectory(dir);
            var output = Path.Combine(dir, "seed-" + name + "." + format);
            try
            {
                engine.CreateArchive([inputIsDir ? inputDir : bigInput], output, format, new Hz.CreateArchiveOptions
                {
                    Options = options,
                    Password = pwd,
                    EncryptHeaders = headers,
                });
                if (volume)
                {
                    var volumes = Directory.EnumerateFiles(dir, "seed-" + name + "." + format + ".*")
                        .OrderBy(path => path, StringComparer.Ordinal).ToList();
                    if (volumes.Count < 2) return;
                    var main = volumes[0];
                    var companions = volumes.Skip(1)
                        .Select(path => new KeyValuePair<string, byte[]>(Path.GetFileName(path), File.ReadAllBytes(path)))
                        .ToList();
                    seeds.Add(new ArchiveFuzzSeed(name, family, Path.GetFileName(main), File.ReadAllBytes(main), companions, pwd));
                }
                else if (File.Exists(output))
                {
                    using var opened = engine.OpenArchive(output, pwd is null ? null : () => pwd);
                    _ = opened.GetEntries();
                    opened.Test(new Hz.ExtractOptions
                    {
                        Callbacks = pwd is null ? null : new Hz.ArchiveCallbacks { PasswordProvider = () => pwd },
                    });
                    seeds.Add(new ArchiveFuzzSeed(name, family, Path.GetFileName(output), File.ReadAllBytes(output), [], pwd));
                }
            }
            catch (Exception exception)
            {
                Console.WriteLine($"FUZZ_SEED_SKIP name={name} error={exception.GetType().Name}: {exception.Message.Replace('\n', ' ')}");
            }
        }

        TryCreate("zip", "zip", "zip", "level=1;method=Deflate;threads=1", true, null, false);
        TryCreate("7z", "7z", "7z", "level=1;method=LZMA2;threads=1", true, null, false);
        TryCreate("7z-he", "7z", "7z", "level=1;method=LZMA2;threads=1", true, password, true);
        TryCreate("zip-aes", "zip", "zip", "level=1;method=Deflate;em=AES256;threads=1", true, password, false);
        TryCreate("tar", "tar", "tar", "method=pax", true, null, false);
        TryCreate("gzip", "gzip", "gzip", "level=1;threads=1", false, null, false);
        TryCreate("xz", "xz", "xz", "level=1;threads=1", false, null, false);
        TryCreate("brotli", "brotli", "brotli", "level=1", false, null, false);
        TryCreate("lz4", "lz4", "lz4", "level=1;threads=1", false, null, false);
        TryCreate("zstd", "zstd", "zstd", "level=1;threads=1", false, null, false);
        TryCreate("wim", "wim", "wim", "threads=1", true, null, false);
        TryCreate("zip-volume", "zip", "zip", "level=1;method=Deflate;threads=1;volume=16k", false, null, false, volume: true);
        TryCreate("7z-volume", "7z", "7z", "level=1;method=LZMA2;threads=1;volume=16k", false, null, false, volume: true);
        try
        {
            var tarSeed = seeds.FirstOrDefault(seed => seed.Name == "tar");
            if (tarSeed is not null)
            {
                var tarPath = Path.Combine(seedRoot, "out-tar", "seed-tar.tar");
                var zstdDir = Path.Combine(seedRoot, "out-tar-zstd");
                TestContext.EnsureDirectory(zstdDir);
                var zstdOut = Path.Combine(zstdDir, "seed-tar.tar.zst");
                engine.CreateArchive([tarPath], zstdOut, "zstd", new Hz.CreateArchiveOptions { Options = "level=1;threads=1" });
                using var opened = engine.OpenArchive(zstdOut);
                _ = opened.GetEntries();
                opened.Test();
                seeds.Add(new ArchiveFuzzSeed("tar-zstd", "zstd", Path.GetFileName(zstdOut), File.ReadAllBytes(zstdOut), [], null));
            }
        }
        catch (Exception exception)
        {
            Console.WriteLine("FUZZ_SEED_SKIP name=tar-zstd error=" + exception.GetType().Name + ": " + exception.Message.Replace('\n', ' '));
        }
        return seeds;
    }

    private static byte[] MutateArchiveBytes(ArchiveFuzzSeed seed, Random random, out string mutation)
    {
        if (random.Next(100) < 60 && TryStructuredMutation(seed.MainBytes, seed.Family, random, out var structured, out var structuredKind))
        {
            mutation = structuredKind;
            return structured;
        }
        return MutateRawArchiveBytes(seed.MainBytes, random, out mutation);
    }

    private static byte[] MutateRawArchiveBytes(byte[] source, Random random, out string mutation)
    {
        var buffer = new byte[source.Length];
        Buffer.BlockCopy(source, 0, buffer, 0, source.Length);
        var op = random.Next(8);
        if (op == 0 && buffer.Length > 1)
        {
            mutation = "truncate";
            return buffer[..random.Next(1, buffer.Length)];
        }
        if (op == 1 && buffer.Length > 0)
        {
            for (var i = 0; i < random.Next(1, 5); i++)
                buffer[random.Next(buffer.Length)] ^= (byte)(1 << random.Next(8));
            mutation = "bitflip";
            return buffer;
        }
        if (op == 2 && buffer.Length > 0)
        {
            var start = random.Next(buffer.Length);
            var sizes = new[] { 1, 2, 4, 8, 16, 32, 64, 256 };
            var count = Math.Min(buffer.Length - start, sizes[random.Next(sizes.Length)]);
            for (var i = 0; i < count; i++)
                buffer[start + i] = (byte)random.Next(256);
            mutation = "overwrite";
            return buffer;
        }
        if (op == 3 && buffer.Length > 0)
        {
            var start = random.Next(buffer.Length);
            var sizes = new[] { 4, 16, 64, 256, 1024 };
            var count = Math.Min(buffer.Length - start, sizes[random.Next(sizes.Length)]);
            Array.Clear(buffer, start, count);
            mutation = "zero";
            return buffer;
        }
        if (op == 4)
        {
            var lengths = new[] { 1, 16, 64, 512, 4096 };
            var extra = new byte[lengths[random.Next(lengths.Length)]];
            random.NextBytes(extra);
            var result = new byte[buffer.Length + extra.Length];
            buffer.CopyTo(result, 0);
            extra.CopyTo(result, buffer.Length);
            mutation = "append";
            return result;
        }
        if (op == 5 && buffer.Length > 0)
        {
            var cut = random.Next(buffer.Length);
            var lengths = new[] { 16, 128, 1024 };
            var extra = new byte[lengths[random.Next(lengths.Length)]];
            random.NextBytes(extra);
            var result = new byte[cut + extra.Length];
            Buffer.BlockCopy(buffer, 0, result, 0, cut);
            extra.CopyTo(result, cut);
            mutation = "trunc-app";
            return result;
        }
        if (op == 6 && buffer.Length > 16)
        {
            var start = random.Next(buffer.Length - 16);
            var count = random.Next(1, Math.Min(513, buffer.Length - start));
            var result = new byte[buffer.Length + count];
            Buffer.BlockCopy(buffer, 0, result, 0, start);
            Buffer.BlockCopy(buffer, start, result, start, count);
            Buffer.BlockCopy(buffer, start, result, start + count, buffer.Length - start);
            mutation = "dup-chunk";
            return result;
        }
        var randomBytes = new byte[random.Next(4096)];
        random.NextBytes(randomBytes);
        mutation = "random";
        return randomBytes;
    }

    private static bool TryStructuredMutation(byte[] source, string family, Random random, out byte[] mutated, out string kind)
    {
        mutated = (byte[])source.Clone();
        kind = "structured";
        if (mutated.Length == 0)
            return false;
        var ok = family.ToLowerInvariant() switch
        {
            "zip" => TryMutateZip(mutated, random, out kind),
            "7z" => TryMutate7z(mutated, random, out kind),
            "tar" => TryMutateTar(mutated, random, out kind),
            "gzip" => TryMutateGzip(mutated, random, out kind),
            "xz" => TryMutateXz(mutated, random, out kind),
            "zstd" => TryMutateZstd(mutated, random, out kind),
            "lz4" => TryMutateLz4(mutated, random, out kind),
            "wim" => TryMutateWim(mutated, random, out kind),
            _ => TryMutateGenericHeader(mutated, family, random, out kind),
        };
        return ok;
    }

    private static bool TryMutateZip(byte[] buffer, Random random, out string kind)
    {
        kind = "structured-zip";
        var choices = new List<(int Offset, bool IsU32, string Name)>();
        foreach (var position in FindPattern(buffer, [0x50, 0x4B, 0x03, 0x04]))
        {
            AddZipField(choices, buffer, position + 6, false, "flag");
            AddZipField(choices, buffer, position + 8, false, "method");
            AddZipField(choices, buffer, position + 14, true, "crc");
            AddZipField(choices, buffer, position + 18, true, "compressed-size");
            AddZipField(choices, buffer, position + 22, true, "uncompressed-size");
            AddZipField(choices, buffer, position + 26, false, "name-length");
            AddZipField(choices, buffer, position + 28, false, "extra-length");
        }
        foreach (var position in FindPattern(buffer, [0x50, 0x4B, 0x01, 0x02]))
        {
            AddZipField(choices, buffer, position + 8, false, "central-flag");
            AddZipField(choices, buffer, position + 10, false, "central-method");
            AddZipField(choices, buffer, position + 16, true, "central-crc");
            AddZipField(choices, buffer, position + 20, true, "central-compressed-size");
            AddZipField(choices, buffer, position + 24, true, "central-uncompressed-size");
            AddZipField(choices, buffer, position + 28, false, "central-name-length");
            AddZipField(choices, buffer, position + 30, false, "central-extra-length");
            AddZipField(choices, buffer, position + 32, false, "central-comment-length");
            AddZipField(choices, buffer, position + 42, true, "central-local-offset");
        }
        foreach (var position in FindPattern(buffer, [0x50, 0x4B, 0x05, 0x06]))
        {
            AddZipField(choices, buffer, position + 10, false, "eocd-entries");
            AddZipField(choices, buffer, position + 12, true, "eocd-size");
            AddZipField(choices, buffer, position + 16, true, "eocd-offset");
            AddZipField(choices, buffer, position + 20, false, "eocd-comment-length");
        }
        if (choices.Count == 0)
            return false;
        var choice = choices[random.Next(choices.Count)];
        if (choice.IsU32)
            WriteU32LE(buffer, choice.Offset, PickU32(random, ReadU32LE(buffer, choice.Offset)));
        else
            WriteU16LE(buffer, choice.Offset, PickU16(random, ReadU16LE(buffer, choice.Offset)));
        kind = "structured-zip-" + choice.Name;
        if (random.Next(3) == 0)
        {
            var extra = FindPattern(buffer, [0x50, 0x4B, 0x03, 0x04]);
            if (extra.Count > 0)
            {
                var index = extra[random.Next(extra.Count)] + 30 + random.Next(Math.Max(1, Math.Min(32, buffer.Length - 1)));
                if (index < buffer.Length)
                {
                    buffer[index] ^= (byte)(1 << random.Next(8));
                    kind += "+extra-byte";
                }
            }
        }
        return true;
    }

    private static bool TryMutate7z(byte[] buffer, Random random, out string kind)
    {
        if (buffer.Length < 32)
        {
            kind = "structured-7z-short";
            return false;
        }
        switch (random.Next(6))
        {
            case 0:
                WriteU64LE(buffer, 12, PickU64(random, ReadU64LE(buffer, 12)));
                kind = "structured-7z-next-header-offset";
                break;
            case 1:
                WriteU64LE(buffer, 20, PickU64(random, ReadU64LE(buffer, 20)));
                kind = "structured-7z-next-header-size";
                break;
            case 2:
                WriteU32LE(buffer, 8, PickU32(random, ReadU32LE(buffer, 8)));
                kind = "structured-7z-start-header-crc";
                break;
            case 3:
                WriteU32LE(buffer, 28, PickU32(random, ReadU32LE(buffer, 28)));
                kind = "structured-7z-next-header-crc";
                break;
            case 4:
                buffer[buffer.Length - 1 - random.Next(Math.Min(64, buffer.Length))] ^= (byte)(1 << random.Next(8));
                kind = "structured-7z-tail-byte";
                break;
            default:
                buffer[6 + random.Next(2)] ^= (byte)(1 << random.Next(8));
                kind = "structured-7z-version";
                break;
        }
        return true;
    }

    private static bool TryMutateTar(byte[] buffer, Random random, out string kind)
    {
        if (buffer.Length < 512)
        {
            kind = "structured-tar-short";
            return false;
        }
        var block = random.Next(Math.Min(buffer.Length / 512, 4)) * 512;
        switch (random.Next(7))
        {
            case 0:
                WriteAsciiField(buffer, block + 124, 12, random.Next(2) == 0 ? "77777777777\0" : "00000000001\0");
                kind = "structured-tar-size";
                break;
            case 1:
                buffer[block + 156] = (byte)"0125KLxg"[random.Next(8)];
                kind = "structured-tar-typeflag";
                break;
            case 2:
                WriteAsciiField(buffer, block + 157, 100, random.Next(2) == 0 ? "../../escape.txt" : "/absolute/link");
                kind = "structured-tar-linkname";
                break;
            case 3:
                WriteAsciiField(buffer, block, 100, random.Next(3) switch
                {
                    0 => "../escape.txt",
                    1 => "\\\\server\\share\\x",
                    _ => "CON",
                });
                kind = "structured-tar-name";
                break;
            case 4:
                WriteAsciiField(buffer, block + 148, 8, "0000000\0");
                kind = "structured-tar-checksum";
                break;
            case 5:
                buffer[block + 257] ^= 0x20;
                kind = "structured-tar-magic";
                break;
            default:
                WriteAsciiField(buffer, block + 136, 12, "77777777777\0");
                kind = "structured-tar-mtime";
                break;
        }
        return true;
    }

    private static bool TryMutateGzip(byte[] buffer, Random random, out string kind)
    {
        if (buffer.Length < 18)
        {
            kind = "structured-gzip-short";
            return false;
        }
        switch (random.Next(5))
        {
            case 0:
                buffer[3] ^= (byte)(1 << random.Next(4));
                kind = "structured-gzip-flags";
                break;
            case 1:
                WriteU32LE(buffer, 4, PickU32(random, ReadU32LE(buffer, 4)));
                kind = "structured-gzip-mtime";
                break;
            case 2:
                WriteU32LE(buffer, buffer.Length - 8, PickU32(random, ReadU32LE(buffer, buffer.Length - 8)));
                kind = "structured-gzip-crc";
                break;
            case 3:
                WriteU32LE(buffer, buffer.Length - 4, unchecked(ReadU32LE(buffer, buffer.Length - 4) * 4));
                kind = "structured-gzip-isize";
                break;
            default:
                buffer[random.Next(Math.Min(10, buffer.Length))] ^= 0x80;
                kind = "structured-gzip-header-byte";
                break;
        }
        return true;
    }

    private static bool TryMutateXz(byte[] buffer, Random random, out string kind)
    {
        if (buffer.Length < 24)
        {
            kind = "structured-xz-short";
            return false;
        }
        switch (random.Next(4))
        {
            case 0:
                buffer[6] ^= 0xFF;
                kind = "structured-xz-flags";
                break;
            case 1:
                WriteU32LE(buffer, 8, PickU32(random, ReadU32LE(buffer, 8)));
                kind = "structured-xz-header-crc";
                break;
            case 2:
                WriteU32LE(buffer, buffer.Length - 8, PickU32(random, ReadU32LE(buffer, buffer.Length - 8)));
                kind = "structured-xz-footer-backward-size";
                break;
            default:
                buffer[buffer.Length - 12 + random.Next(4)] ^= (byte)(1 << random.Next(8));
                kind = "structured-xz-footer";
                break;
        }
        return true;
    }

    private static bool TryMutateZstd(byte[] buffer, Random random, out string kind)
    {
        if (buffer.Length < 8)
        {
            kind = "structured-zstd-short";
            return false;
        }
        switch (random.Next(4))
        {
            case 0:
                buffer[4] ^= (byte)(1 << random.Next(3));
                kind = "structured-zstd-frame-header";
                break;
            case 1:
                WriteU32LE(buffer, buffer.Length - 4, PickU32(random, ReadU32LE(buffer, buffer.Length - 4)));
                kind = "structured-zstd-trailer";
                break;
            case 2:
                buffer[0] ^= 0x01;
                kind = "structured-zstd-magic";
                break;
            default:
                buffer[Math.Min(buffer.Length - 1, 5 + random.Next(10))] ^= 0x40;
                kind = "structured-zstd-header-byte";
                break;
        }
        return true;
    }

    private static bool TryMutateLz4(byte[] buffer, Random random, out string kind)
    {
        if (buffer.Length < 8)
        {
            kind = "structured-lz4-short";
            return false;
        }
        switch (random.Next(3))
        {
            case 0:
                buffer[4] ^= (byte)(1 << random.Next(3));
                kind = "structured-lz4-flags";
                break;
            case 1:
                WriteU32LE(buffer, Math.Min(6, buffer.Length - 4), PickU32(random, ReadU32LE(buffer, Math.Min(6, buffer.Length - 4))));
                kind = "structured-lz4-size";
                break;
            default:
                buffer[buffer.Length - 1] ^= 0x01;
                kind = "structured-lz4-tail";
                break;
        }
        return true;
    }

    private static bool TryMutateWim(byte[] buffer, Random random, out string kind)
    {
        if (buffer.Length < 32)
        {
            kind = "structured-wim-short";
            return false;
        }
        var field = random.Next(5);
        var offset = 8 + field * 4;
        WriteU32LE(buffer, offset, PickU32(random, ReadU32LE(buffer, offset)));
        kind = "structured-wim-header-field-" + field;
        return true;
    }

    private static bool TryMutateGenericHeader(byte[] buffer, string family, Random random, out string kind)
    {
        var index = random.Next(2) == 0
            ? random.Next(Math.Min(8, buffer.Length))
            : buffer.Length - 1 - random.Next(Math.Min(16, buffer.Length));
        buffer[index] ^= (byte)(1 << random.Next(8));
        kind = "structured-" + family + "-header-byte";
        return true;
    }

    private static void AddZipField(List<(int Offset, bool IsU32, string Name)> choices, byte[] buffer, int offset, bool isU32, string name)
    {
        if (offset >= 0 && offset + (isU32 ? 4 : 2) <= buffer.Length)
            choices.Add((offset, isU32, name));
    }

    private static List<int> FindPattern(byte[] data, byte[] pattern)
    {
        var found = new List<int>();
        if (pattern.Length == 0 || data.Length < pattern.Length)
            return found;
        for (var i = 0; i <= data.Length - pattern.Length; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length; j++)
            {
                if (data[i + j] != pattern[j])
                {
                    match = false;
                    break;
                }
            }
            if (match)
                found.Add(i);
        }
        return found;
    }

    private static readonly uint[] BoundaryU32 = [0, 1, 0xFF, 0xFFFF, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF];

    private static readonly ulong[] BoundaryU64 =
        [0, 1, 0xFF, 0xFFFF, 0xFFFFFFFF, 0x7FFFFFFFFFFFFFFF, 0x8000000000000000, 0xFFFFFFFFFFFFFFFF];

    private static uint PickU32(Random random, uint original)
        => random.Next(4) switch
        {
            0 => BoundaryU32[random.Next(BoundaryU32.Length)],
            1 => unchecked(original + (uint)random.Next(1, 1024)),
            2 => unchecked(original * 2),
            _ => (uint)random.Next(),
        };

    private static ushort PickU16(Random random, ushort original)
        => random.Next(3) switch
        {
            0 => random.Next(2) == 0 ? (ushort)0 : (ushort)0xFFFF,
            1 => unchecked((ushort)(original * 2 + 1)),
            _ => (ushort)random.Next(65536),
        };

    private static ulong PickU64(Random random, ulong original)
        => random.Next(4) switch
        {
            0 => BoundaryU64[random.Next(BoundaryU64.Length)],
            1 => unchecked(original + (ulong)random.Next(1, 4096)),
            2 => unchecked(original * 2),
            _ => ((ulong)(uint)random.Next() << 32) | (uint)random.Next(),
        };

    private static ushort ReadU16LE(byte[] buffer, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset, 2));

    private static uint ReadU32LE(byte[] buffer, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset, 4));

    private static ulong ReadU64LE(byte[] buffer, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(offset, 8));

    private static void WriteU16LE(byte[] buffer, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(offset, 2), value);

    private static void WriteU32LE(byte[] buffer, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset, 4), value);

    private static void WriteU64LE(byte[] buffer, int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(offset, 8), value);

    private static void WriteAsciiField(byte[] buffer, int offset, int length, string text)
    {
        if (offset < 0 || length <= 0 || offset + length > buffer.Length)
            return;
        Array.Clear(buffer, offset, length);
        var bytes = Encoding.ASCII.GetBytes(text);
        Buffer.BlockCopy(bytes, 0, buffer, offset, Math.Min(bytes.Length, length));
    }

    private static (long Files, ulong Bytes) DirectoryStats(string directory)
    {
        long files = 0;
        ulong bytes = 0;
        try
        {
            if (!Directory.Exists(directory))
                return (0, 0);
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                files++;
                try { bytes += (ulong)new FileInfo(file).Length; } catch { }
            }
        }
        catch
        {
            // A transient enumeration failure while the worker is extracting is not a limit hit.
        }
        return (files, bytes);
    }

    private static bool SentinelChanged(string sentinelDir, string sentinelMarker, string sentinelHash)
    {
        try
        {
            if (!File.Exists(sentinelMarker) || TestContext.Sha256(sentinelMarker) != sentinelHash)
                return true;
            var files = Directory.EnumerateFiles(sentinelDir, "*", SearchOption.AllDirectories).ToList();
            var directories = Directory.EnumerateDirectories(sentinelDir, "*", SearchOption.AllDirectories).ToList();
            return files.Count != 1 || directories.Count != 0 ||
                   !string.Equals(Path.GetFullPath(files[0]), Path.GetFullPath(sentinelMarker), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private static string? FindUnexpectedFiles(string workDir)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(workDir, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(workDir, file);
                if (relative.StartsWith("case" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith("sentinel" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith("findings" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith("seed-base" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                return relative;
            }
        }
        catch
        {
            return "enumeration-failed";
        }
        return null;
    }

    private static string? FindStagingResidue(string workDir)
    {
        foreach (var pattern in new[] { ".hz-tmp-*", ".hz-lock-*", ".hz-vol-*", "hz-ext-*.tmp" })
        {
            try
            {
                var hit = Directory.EnumerateFiles(workDir, pattern, SearchOption.AllDirectories).FirstOrDefault();
                if (hit is not null)
                    return Path.GetRelativePath(workDir, hit);
            }
            catch
            {
                // Best-effort residue scan; a failed scan does not hide a real anomaly.
            }
        }
        return null;
    }

    private static int[] GetWorkerProcessIds()
    {
        try
        {
            return Process.GetProcessesByName("HelloZip.Worker").Select(process =>
            {
                try { return process.Id; }
                finally { process.Dispose(); }
            }).ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static void WaitForWorkerExit(int processId, TimeSpan timeout)
    {
        if (processId <= 0)
            return;
        try
        {
            using var process = Process.GetProcessById(processId);
            if (string.Equals(process.ProcessName, "HelloZip.Worker", StringComparison.OrdinalIgnoreCase))
                process.WaitForExit((int)Math.Max(0, timeout.TotalMilliseconds));
        }
        catch
        {
            // Already exited.
        }
    }

    private static void TryKillProcessTree(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited && string.Equals(process.ProcessName, "HelloZip.Worker", StringComparison.OrdinalIgnoreCase))
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best-effort cleanup of a worker left behind by an anomalous case.
        }
    }

    private static bool IsExpectedArchiveRejection(Exception exception)
        => exception is Hz.HelloZipException && !IsWorkerProcessFault(exception);

    private static bool IsWorkerProcessFault(Exception exception)
    {
        var message = exception.Message;
        return message.Contains("工作进程异常退出", StringComparison.Ordinal) ||
               message.Contains("连接异常中断", StringComparison.Ordinal) ||
               message.Contains("长时间无响应", StringComparison.Ordinal) ||
               message.Contains("启动或握手失败", StringComparison.Ordinal) ||
               message.Contains("Worker process exited before connecting", StringComparison.Ordinal) ||
               message.Contains("exited unexpectedly", StringComparison.Ordinal) ||
               message.Contains("stopped responding", StringComparison.Ordinal) ||
               message.Contains("worker connection", StringComparison.OrdinalIgnoreCase);
    }

    private static int RunArchiveReplay(string[] args, string enginePath, string officialPath, string replayFile)
    {
        var full = Path.GetFullPath(replayFile);
        if (!File.Exists(full))
        {
            Console.Error.WriteLine("Replay archive not found: " + full);
            return 2;
        }
        var seed = GetInt(args, "--seed", 0);
        string? password = null;
        try
        {
            var metadataPath = full + ".json";
            if (File.Exists(metadataPath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(metadataPath));
                if (document.RootElement.TryGetProperty("password", out var passwordProperty) &&
                    passwordProperty.ValueKind == JsonValueKind.String)
                    password = passwordProperty.GetString();
            }
        }
        catch
        {
            // Replay without metadata falls back to an unencrypted archive.
        }

        var workDir = Path.Combine(Path.GetTempPath(), "HelloZip.Fuzz", "engine-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var watch = Stopwatch.StartNew();
        var anomalies = 0;
        var originalSilent = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalInactivity = Hz.Worker.WorkerConnection.RequestInactivityTimeout;
        var baseline = GetWorkerProcessIds();
        Hz.Worker.WorkerConnection.SilentRequestTimeout = TimeSpan.FromSeconds(4);
        Hz.Worker.WorkerConnection.RequestInactivityTimeout = TimeSpan.FromSeconds(4);
        Hz.Worker.WorkerEngine? worker = null;
        try
        {
            worker = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable(), enginePath, officialPath);
            _ = worker.GetFormats();
            var extractDir = Path.Combine(workDir, "extract");
            using var control = new Hz.ArchiveControl();
            var replayOptions = new Hz.ExtractOptions
            {
                Control = control,
                Callbacks = password is null ? null : new Hz.ArchiveCallbacks { PasswordProvider = () => password },
            };
            try
            {
                using var session = worker.OpenArchive(full, password is null ? null : () => password);
                _ = session.GetEntries();
                session.Test(replayOptions);
                session.Extract(extractDir, replayOptions);
            }
            catch (Exception exception) when (IsExpectedArchiveRejection(exception))
            {
                // A rejected replay is not an anomaly; it means the saved input does not reproduce.
            }
            catch (Exception exception)
            {
                anomalies++;
                Console.WriteLine($"FUZZ_ANOMALY phase=archive-bytes-replay seed={seed} case=1 type={exception.GetType().Name} message={exception.Message.Replace('\n', ' ')}");
            }
        }
        catch (Exception exception)
        {
            anomalies++;
            Console.WriteLine($"FUZZ_ANOMALY phase=archive-bytes-replay seed={seed} case=1 type={exception.GetType().Name} message={exception.Message.Replace('\n', ' ')}");
        }
        finally
        {
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalSilent;
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = originalInactivity;
            if (worker is not null)
            {
                var pid = worker.WorkerProcessId;
                try { worker.Dispose(); } catch { }
                WaitForWorkerExit(pid, TimeSpan.FromSeconds(3));
            }
            foreach (var pid in GetWorkerProcessIds().Where(pid => !baseline.Contains(pid)))
                TryKillProcessTree(pid);
            DeleteDirectory(workDir);
            var parent = Path.GetDirectoryName(workDir);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
            {
                try { Directory.Delete(parent); } catch { }
            }
        }
        PrintResult("archive-bytes-replay", seed, 1, anomalies, watch.ElapsedMilliseconds);
        return anomalies == 0 ? 0 : 1;
    }

    private static void RecordArchiveFinding(
        string findings, string phase, int seed, long caseIndex, ArchiveFuzzSeed source,
        string mutation, byte[] mutated, Exception exception)
    {
        Console.WriteLine($"FUZZ_ANOMALY phase={phase} seed={seed} case={caseIndex} type={exception.GetType().Name} message={exception.Message.Replace('\n', ' ')}");
        try
        {
            Directory.CreateDirectory(findings);
            var extension = Path.GetExtension(source.MainFileName);
            var mainName = $"{phase}-{seed}-{caseIndex}{extension}";
            var mainPath = Path.Combine(findings, mainName);
            File.WriteAllBytes(TestContext.Extended(mainPath), mutated);
            foreach (var pair in source.Companions)
            {
                var companionExtension = Path.GetExtension(pair.Key);
                File.WriteAllBytes(TestContext.Extended(Path.Combine(findings, $"{phase}-{seed}-{caseIndex}{companionExtension}")), pair.Value);
            }
            var hash = Convert.ToHexString(SHA256.HashData(mutated));
            var replayCommand = $"\"{Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe")}\" --mode worker --fuzz archive-bytes --replay \"{mainPath}\"";
            var metadata = new
            {
                phase,
                seed,
                caseIndex,
                source = source.Name,
                family = source.Family,
                mutation,
                sha256 = hash,
                password = source.Password,
                exceptionType = exception.GetType().FullName,
                exceptionMessage = exception.Message,
                replayCommand,
            };
            File.WriteAllText(TestContext.Extended(mainPath + ".json"), JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(TestContext.Extended(Path.Combine(findings, $"{phase}-{seed}-{caseIndex}.txt")),
                $"phase={phase}\nseed={seed}\ncase={caseIndex}\nsource={source.Name}\nmutation={mutation}\nsha256={hash}\nfile={mainPath}\ntype={exception.GetType().FullName}\nmessage={exception.Message}\nstack={exception.StackTrace}\nreplay={replayCommand}\n");
            Console.WriteLine($"FUZZ_FINDING phase={phase} seed={seed} case={caseIndex} file={mainPath} mutation={mutation} sha256={hash}");
            Console.WriteLine($"FUZZ_REPLAY {replayCommand}");
        }
        catch (Exception recordException)
        {
            Console.WriteLine("FUZZ_RECORD_FAILED " + recordException.GetType().Name + ": " + recordException.Message.Replace('\n', ' '));
        }
    }

    private static string? GetFuzzPhase(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] != "--fuzz")
                continue;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return args[i + 1].ToLowerInvariant();
            return null;
        }
        return null;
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
