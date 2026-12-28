using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HelloZip.Core.Settings;
using HelloZip.Core.Storage;
using HelloZip.Core.Worker;

namespace HelloZip.Core.Tests;

/// <summary>
/// Opt-in deterministic protocol-frame (FZ-05) and JSON/config (FZ-06) fuzzing. Only runs when
/// the test executable receives --fuzz; the default suite never enters this code path.
/// </summary>
internal static class FuzzMode
{
    public static bool IsRequested(string[] args) => args.Any(a => a == "--fuzz");

    public static int Run(string[] args)
    {
        var seconds = Math.Max(1, GetInt(args, "--seconds", 10));
        var seed = GetInt(args, "--seed", 20261228);
        var (workDir, selfCreated, parentDir, parentCreated) = PrepareWorkDirectory(args, seed, "core");
        var succeeded = false;
        try
        {
            var protocolSeconds = Math.Max(1, seconds / 2);
            var docsSeconds = Math.Max(1, seconds - protocolSeconds);
            var anomalies = RunProtocolFuzz(workDir, seed ^ 0x0F05, protocolSeconds);
            anomalies += RunCoreDocsFuzz(workDir, seed ^ 0x0F06, docsSeconds);
            succeeded = anomalies == 0;
            return anomalies == 0 ? 0 : 1;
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
            if (!Directory.Exists(path)) return true;
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int RunProtocolFuzz(string workDir, int seed, int seconds)
    {
        const string phase = "protocol";
        var random = new Random(seed);
        var watch = Stopwatch.StartNew();
        long cases = 0;
        var anomalies = 0;
        var findings = Path.Combine(workDir, "findings");

        // Explicit framing boundary prefixes are exercised once up front.
        foreach (var prefix in new[] { 0, -1, int.MinValue, WorkerProtocol.MaxFrameBytes + 1, WorkerProtocol.MaxFrameBytes })
        {
            var boundary = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(boundary, prefix);
            cases++;
            try
            {
                using var stream = new MemoryStream(boundary, writable: false);
                using var frames = new JsonFrameStream(stream);
                _ = frames.ReadAsync().GetAwaiter().GetResult();
            }
            catch (Exception exception) when (IsAllowedProtocolException(exception))
            {
            }
            catch (Exception exception)
            {
                anomalies++;
                RecordAnomaly(findings, phase, seed, cases, $"prefix={prefix}", exception);
            }
        }

        var jsonSeeds = new[]
        {
            "{}", "{\"type\":\"request\",\"id\":1,\"method\":\"getFormats\",\"params\":null}",
            "{\"type\":\"response\",\"id\":1,\"result\":{}}", "[]", "\"text\"", "null", "{\"a\":[1,2,3]}",
            "{\"type\":\"callback\",\"id\":-1,\"method\":\"\",\"params\":{}}",
        };
        var alphabet = "{}[]\":,0123456789-+eE.truefalsnl \\/\"\t\r\n\u00e9中𠀀";

        byte[] NextBuffer()
        {
            var mode = random.Next(100);
            if (mode < 30)
            {
                var data = new byte[random.Next(0, 64)];
                random.NextBytes(data);
                return data;
            }
            if (mode < 60)
            {
                var length = random.Next(0, 20);
                var payload = new byte[length];
                random.NextBytes(payload);
                var buffer = new byte[4 + length];
                BinaryPrimitives.WriteInt32LittleEndian(buffer, length);
                payload.CopyTo(buffer, 4);
                return buffer;
            }
            if (mode < 90)
            {
                var json = jsonSeeds[random.Next(jsonSeeds.Length)];
                var chars = json.ToCharArray().ToList();
                var mutations = 1 + random.Next(5);
                for (var i = 0; i < mutations; i++)
                {
                    var action = random.Next(3);
                    if (action == 0 && chars.Count > 0)
                        chars.RemoveAt(random.Next(chars.Count));
                    else if (action == 1)
                        chars.Insert(random.Next(chars.Count + 1), alphabet[random.Next(alphabet.Length)]);
                    else if (chars.Count > 0)
                        chars[random.Next(chars.Count)] = alphabet[random.Next(alphabet.Length)];
                }
                var payload = Encoding.UTF8.GetBytes(new string(chars.ToArray()));
                var buffer = new byte[4 + payload.Length];
                BinaryPrimitives.WriteInt32LittleEndian(buffer, payload.Length);
                payload.CopyTo(buffer, 4);
                return buffer;
            }
            var depth = random.Next(1, 80);
            var nested = new string('[', depth) + new string(']', depth);
            var nbytes = Encoding.UTF8.GetBytes(nested);
            var framed = new byte[4 + nbytes.Length];
            BinaryPrimitives.WriteInt32LittleEndian(framed, nbytes.Length);
            nbytes.CopyTo(framed, 4);
            return framed;
        }

        while (watch.Elapsed.TotalSeconds < seconds)
        {
            var buffer = NextBuffer();
            cases++;
            try
            {
                using var stream = new MemoryStream(buffer, writable: false);
                using var frames = new JsonFrameStream(stream);
                for (var read = 0; read < 3; read++)
                {
                    var frame = frames.ReadAsync().GetAwaiter().GetResult();
                    if (frame is null) break;
                }
            }
            catch (Exception exception) when (IsAllowedProtocolException(exception))
            {
            }
            catch (Exception exception)
            {
                anomalies++;
                RecordAnomaly(findings, phase, seed, cases,
                    "hex=" + Convert.ToHexString(buffer.AsSpan(0, Math.Min(buffer.Length, 64))), exception);
            }
        }
        Console.WriteLine($"FUZZ_RESULT phase=protocol seed={seed} cases={cases} anomalies={anomalies} elapsedMs={watch.ElapsedMilliseconds}");
        return anomalies;
    }

    private static bool IsAllowedProtocolException(Exception exception)
        => exception is InvalidDataException or EndOfStreamException or JsonException or OperationCanceledException;

    private static int RunCoreDocsFuzz(string workDir, int seed, int seconds)
    {
        const string phase = "core-docs";
        var random = new Random(seed);
        var watch = Stopwatch.StartNew();
        long cases = 0;
        var anomalies = 0;
        var findings = Path.Combine(workDir, "findings");
        var profilePath = Path.Combine(workDir, "profile.json");
        var baseJson =
            "{\"Software\\\\HelloZip\\\\FontSettings\\\\Family\":{\"Kind\":\"String\",\"Value\":\"Cascadia Mono\"}," +
            "\"Software\\\\HelloZip\\\\Options\\\\ExtractOnOpen\":{\"Kind\":\"DWord\",\"Value\":\"1\"}}";
        var baseBytes = Encoding.UTF8.GetBytes(baseJson);
        var documentAlphabet = "{}\":,[]\\0123456789abcdef \r\n\t𠀀";
        var bomPrefixes = new byte[][]
        {
            [0xEF, 0xBB, 0xBF], [0xFF, 0xFE], [0xFE, 0xFF], [0xFF, 0xFE, 0x00, 0x00], [0x00, 0x00, 0xFE, 0xFF],
        };

        byte[] NextDocument()
        {
            var mode = random.Next(100);
            if (mode < 25)
            {
                var data = new byte[random.Next(0, 300)];
                random.NextBytes(data);
                return data;
            }
            if (mode < 55)
            {
                var prefix = bomPrefixes[random.Next(bomPrefixes.Length)];
                var mutated = baseBytes.ToList();
                var mutations = random.Next(0, 5);
                for (var i = 0; i < mutations; i++)
                {
                    var action = random.Next(3);
                    if (action == 0 && mutated.Count > 0) mutated.RemoveAt(random.Next(mutated.Count));
                    else if (action == 1) mutated.Insert(random.Next(mutated.Count + 1), (byte)random.Next(32, 127));
                    else if (mutated.Count > 0) mutated[random.Next(mutated.Count)] = (byte)random.Next(0, 256);
                }
                var result = new byte[prefix.Length + mutated.Count];
                prefix.CopyTo(result, 0);
                mutated.CopyTo(result, prefix.Length);
                return result;
            }
            if (mode < 75)
            {
                var variants = new[]
                {
                    "null", "[]", "\"text\"", "{ not-json", "{\"a\":1,}", "{/*c*/\"a\":1}", baseJson + " trailing",
                    "{\"a\":" + new string('[', 65 + random.Next(10)) + new string(']', 65 + random.Next(10)) + "}",
                    new string(' ', random.Next(0, 8192)) + "{",
                    "{\"" + new string('k', random.Next(0, 200)) + "\":" + random.Next(0, 3) + "}",
                    "{\"a\":1,\"a\":{\"Kind\":\"DWord\",\"Value\":\"1\"}}",
                };
                return Encoding.UTF8.GetBytes(variants[random.Next(variants.Length)]);
            }
            var chars = baseJson.ToCharArray().ToList();
            for (var i = 0; i < 1 + random.Next(6); i++)
            {
                if (chars.Count > 0 && random.Next(2) == 0) chars.RemoveAt(random.Next(chars.Count));
                else chars.Insert(random.Next(chars.Count + 1), documentAlphabet[random.Next(documentAlphabet.Length)]);
            }
            return Encoding.UTF8.GetBytes(new string(chars.ToArray()));
        }

        try
        {
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                var bytes = NextDocument();
                cases++;
                try
                {
                    File.WriteAllBytes(profilePath, bytes);
                    var backend = new FileRegistryBackend(profilePath);
                    var store = new SettingsStore(backend);
                    _ = store.Load();
                    if (backend.LoadFailed)
                    {
                        if (backend.SetString("Software\\HelloZip\\FontSettings", "Family", "ShouldNotWrite"))
                            throw new InvalidOperationException("fail-closed profile accepted a write");
                        if (!File.ReadAllBytes(profilePath).AsSpan().SequenceEqual(bytes))
                            throw new InvalidOperationException("fail-closed profile bytes were modified");
                    }
                    else if (random.Next(4) == 0)
                    {
                        if (!backend.SetString("Software\\HelloZip\\FontSettings", "Family", "FuzzFamily"))
                            throw new InvalidOperationException("valid profile refused a write");
                        var reread = new FileRegistryBackend(profilePath);
                        if (reread.LoadFailed || reread.GetString("Software\\HelloZip\\FontSettings", "Family") != "FuzzFamily")
                            throw new InvalidOperationException("profile write roundtrip failed");
                    }
                }
                catch (Exception exception)
                {
                    anomalies++;
                    RecordAnomaly(findings, phase, seed, cases, "len=" + bytes.Length, exception);
                }
            }
        }
        finally
        {
            try { if (File.Exists(profilePath)) File.Delete(profilePath); } catch { }
        }
        Console.WriteLine($"FUZZ_RESULT phase=core-docs seed={seed} cases={cases} anomalies={anomalies} elapsedMs={watch.ElapsedMilliseconds}");
        return anomalies;
    }

    private static void RecordAnomaly(string findings, string phase, int seed, long caseIndex, string input, Exception exception)
    {
        Console.WriteLine($"FUZZ_ANOMALY phase={phase} seed={seed} case={caseIndex} type={exception.GetType().Name} message={exception.Message.Replace('\n', ' ')}");
        try
        {
            Directory.CreateDirectory(findings);
            File.WriteAllText(Path.Combine(findings, $"{phase}-{seed}-{caseIndex}.txt"),
                $"phase={phase}\nseed={seed}\ncase={caseIndex}\ninput={input}\ntype={exception.GetType().FullName}\nmessage={exception.Message}\nstack={exception.StackTrace}\n");
        }
        catch
        {
            // Recording is best effort.
        }
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private static int GetInt(string[] args, string name, int fallback)
        => int.TryParse(GetOption(args, name), out var value) ? value : fallback;
}
