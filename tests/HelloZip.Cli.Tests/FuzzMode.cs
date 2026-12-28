using System.Diagnostics;
using System.Reflection;

namespace HelloZip.Cli.Tests;

/// <summary>
/// Opt-in deterministic CLI argument parser fuzzing (FZ-04). The CLI assembly is loaded via
/// reflection so the black-box test project needs no compile-time internals access and no
/// production code changes.
/// </summary>
internal static class FuzzMode
{
    public static bool IsRequested(string[] args) => args.Any(a => a == "--fuzz");

    public static int Run(string[] args, string hzPath)
    {
        var seconds = Math.Max(1, GetInt(args, "--seconds", 10));
        var seed = GetInt(args, "--seed", 20261228);
        var (workDir, selfCreated, parentDir, parentCreated) = PrepareWorkDirectory(args, seed, "cli");
        var succeeded = false;
        try
        {
            var hzDirectory = Path.GetDirectoryName(hzPath) ?? throw new InvalidOperationException("hz.exe directory is unavailable");
            var cliDll = Path.Combine(hzDirectory, "hz.dll");
            if (!File.Exists(cliDll))
                throw new InvalidOperationException("CLI assembly not found: " + cliDll);
            var assembly = Assembly.LoadFrom(cliDll);
            var cliArgumentsType = assembly.GetType("HelloZip.Cli.CliArguments")
                ?? throw new InvalidOperationException("HelloZip.Cli.CliArguments type not found");
            var cliApplicationType = assembly.GetType("HelloZip.Cli.CliApplication")
                ?? throw new InvalidOperationException("HelloZip.Cli.CliApplication type not found");
            var parse = cliArgumentsType.GetMethod("Parse", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("CliArguments.Parse not found");
            var extractLanguage = cliApplicationType.GetMethod(
                "ExtractLanguageOption", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("CliApplication.ExtractLanguageOption not found");

            var specs = new Dictionary<string, (string Canonical, bool TakesValue)>
            {
                ["-p"] = ("password", true), ["--password"] = ("password", true),
                ["--password-stdin"] = ("passwordStdin", false),
                ["-o"] = ("output", true), ["--output"] = ("output", true),
                ["-f"] = ("format", true), ["--format"] = ("format", true),
                ["-m"] = ("method", true), ["--method"] = ("method", true),
                ["-l"] = ("level", true), ["--level"] = ("level", true),
                ["-d"] = ("dict", true), ["--dict"] = ("dict", true),
                ["-t"] = ("threads", true), ["--threads"] = ("threads", true),
                ["-v"] = ("volume", true), ["--volume"] = ("volume", true),
                ["-a"] = ("algo", true), ["--algo"] = ("algo", true),
                ["--he"] = ("he", false), ["--append"] = ("append", false),
                ["--overwrite"] = ("overwrite", false), ["--skip"] = ("skip", false),
                ["--rename"] = ("rename", false), ["--strip"] = ("strip", false),
                ["--files-from"] = ("filesFrom", true),
                ["--quiet"] = ("quiet", false), ["--progress"] = ("progress", false),
                ["--json"] = ("json", false), ["-h"] = ("help", false), ["--help"] = ("help", false),
                ["--lang"] = ("lang", true),
            };
            var vocabulary = new[]
            {
                "a", "l", "t", "x", "d", "rn", "combine", "h", "formats", "diag", "help", "version", "-v", "--version",
                "-p", "--password", "--password-stdin", "-o", "--output", "-f", "--format", "-m", "--method",
                "-l", "--level", "-d", "--dict", "-t", "--threads", "-v", "--volume", "-a", "--algo",
                "--he", "--append", "--overwrite", "--skip", "--rename", "--strip", "--files-from", "--quiet",
                "--progress", "--json", "--lang", "--lang=en", "--lang=zh", "--lang=", "--", "-", "", " ",
                "FUZZ_SECRET_PASSWORD", "--unknown", "--=x", "a.zip", "in.txt", "-starts", "1", "4096", "4097",
                "中文", "𠀀", "--lang\u202E", "value with space", "\t", "\r\n", new string('x', 300),
            };
            var random = new Random(seed ^ 0x0F04);
            var watch = Stopwatch.StartNew();
            long cases = 0;
            var anomalies = 0;
            var findings = Path.Combine(workDir, "findings");
            try
            {
                while (watch.Elapsed.TotalSeconds < seconds)
                {
                    var count = random.Next(0, 9);
                    var tokens = new string[count];
                    for (var i = 0; i < count; i++)
                        tokens[i] = vocabulary[random.Next(vocabulary.Length)];
                    // Occasionally force a value-taking option to be followed by an option-like token.
                    if (count >= 2 && random.Next(4) == 0)
                    {
                        tokens[0] = new[] { "-p", "-o", "-f", "-v", "--lang", "--files-from" }[random.Next(6)];
                        tokens[1] = vocabulary[random.Next(vocabulary.Length)];
                    }
                    tokens = tokens.Take(count).ToArray();
                    cases++;
                    try
                    {
                        InvokeAllowed(parse, null, [tokens, specs], tokens,
                            tokens.Length >= 2 && tokens[0] is "-p" or "--password" && tokens[1] == "FUZZ_SECRET_PASSWORD");
                        _ = InvokeAllowed(extractLanguage, null, [tokens], tokens, false);
                    }
                    catch (Exception exception)
                    {
                        anomalies++;
                        Console.WriteLine($"FUZZ_ANOMALY phase=cli-args seed={seed} case={cases} type={exception.GetType().Name} message={exception.Message.Replace('\n', ' ')}");
                        try
                        {
                            Directory.CreateDirectory(findings);
                            File.WriteAllText(Path.Combine(findings, $"cli-args-{seed}-{cases}.txt"),
                                $"seed={seed}\ncase={cases}\ntokens={string.Join(" | ", tokens.Select(t => t.Replace("\r", "\\r").Replace("\n", "\\n")))}\ntype={exception.GetType().FullName}\nmessage={exception.Message}\n");
                        }
                        catch { }
                    }
                }
            }
            finally
            {
                // The CLI parser never creates files; the workDir itself is handled below.
            }
            Console.WriteLine($"FUZZ_RESULT phase=cli-args seed={seed} cases={cases} anomalies={anomalies} elapsedMs={watch.ElapsedMilliseconds}");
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

    private static object? InvokeAllowed(MethodInfo method, object? target, object?[] parameters,
        string[] tokens, bool passwordValuePresent)
    {
        try
        {
            return method.Invoke(target, parameters);
        }
        catch (TargetInvocationException wrapper) when (wrapper.InnerException is not null)
        {
            var inner = wrapper.InnerException;
            if (string.Equals(inner.GetType().Name, "UsageException", StringComparison.Ordinal))
            {
                if (passwordValuePresent && inner.Message.Contains("FUZZ_SECRET_PASSWORD", StringComparison.Ordinal))
                    throw new InvalidOperationException("usage error echoed a password value", inner);
                return null;
            }
            throw new InvalidOperationException($"unexpected {inner.GetType().FullName}: {inner.Message}", inner);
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
