using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelloZip.Core.Utilities;

namespace HelloZip.Cli.Tests;

internal static partial class Program
{
    private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError, string CommandLine)
    {
        public string Both => StandardOutput + "\n" + StandardError;
    }

    private static string _hzPath = string.Empty;
    private static string _root = string.Empty;
    private static int _passed;
    private static int _failed;
    private static bool _currentTestFailed;

    private static bool MarkFailed()
    {
        _currentTestFailed = true;
        return true;
    }

    private static bool TryDeleteTree(string path)
    {
        try
        {
            var extended = @"\\?\" + Path.GetFullPath(path);
            if (!Directory.Exists(extended))
                return true;
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(extended, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                    }
                    foreach (var dir in Directory.EnumerateDirectories(extended, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(dir, FileAttributes.Normal); } catch { }
                    }
                    Directory.Delete(extended, recursive: true);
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

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var config = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent?.Name ?? "Release";
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        _hzPath = Path.Combine(repoRoot, "src", "HelloZip.Cli", "bin", config, "net10.0-windows", "hz.exe");
        if (!File.Exists(_hzPath))
        {
            Console.Error.WriteLine($"hz.exe not found at '{_hzPath}'.");
            return 2;
        }
        if (FuzzMode.IsRequested(args))
            return FuzzMode.Run(args, _hzPath);

        _root = Path.Combine(Path.GetTempPath(), "HelloZip.Cli.Tests", Guid.NewGuid().ToString("N"));
        var cliRootParent = Path.GetDirectoryName(_root)!;
        var cliRootParentExisted = Directory.Exists(cliRootParent);
        var helloZipTemp = Path.Combine(Path.GetTempPath(), "HelloZip");
        var helloZipTempExisted = Directory.Exists(helloZipTemp);
        var helloZipCliTemp = Path.Combine(helloZipTemp, "Cli");
        var helloZipCliTempExisted = Directory.Exists(helloZipCliTemp);
        Directory.CreateDirectory(_root);

        var normalTests = new (string Name, Action Body)[]
        {
            ("help, version and usage errors", HelpAndUsageErrors),
            ("formats exposes merged dual-engine capabilities", FormatsCapabilities),
            ("explicit --format opt-in and errors (A2)", ExplicitFormatOptInAndErrors),
            ("A3 extraction policy limit and --allow-large", ExtractPolicyLimitAndAllowLarge),
            ("create/list/test/extract with Unicode and spaces", UnicodeLifecycle),
            ("stream formats wrap directories and multiple inputs as tar.*", StreamTarWrapping),
            ("dash-leading paths use the -- terminator", DashPaths),
            ("hash algorithms match Core", HashAlgorithms),
            ("encrypted archives map password failures to exit 3", PasswordFailures),
            ("existing files require an explicit overwrite policy", OverwritePolicy),
            ("extract --overwrite failure/cancel preserves existing target and retry succeeds (S03)", ExtractOverwriteFailureCancelAndRetry),
            ("--strip removes a single top-level folder", StripSingleFolder),
            ("operation failures map to exit 1", OperationFailures),
            ("append and overwrite create/update modes", AppendAndOverwrite),
            ("compression options and split volumes", CompressionOptionsAndVolumes),
            ("real 7z/ZIP split volumes: .001 test/extract and damaged sets (S04)", RealSplitVolumeMatrix),
            ("dictionary/volume values reject option injection", OptionValueInjectionRejected),
            ("single-file .tar.* names wrap a real tar (ustar)", SingleFileTarCompoundWraps),
            ("ACL access denied is not misreported as a password failure", FileAccessDeniedIsOperationFailure),
            ("hz.deps.json has no WPF dependencies", NoWpfDependencies),
            ("tar-wrap rejects output inside input dir and unsupported alias", TarWrapSelfEmbedAndAliasRejected),
            ("follow-up hardening: strip paths, control chars, zone, self-embed, many dirs", FollowupHardening),
            ("password sources: --password-stdin, HZ_PASSWORD, priority and no echo", PasswordInputSources),
            ("--password-stdin decodes UTF-8 (Chinese/Emoji) and strips a leading BOM", StdinPasswordUtf8AndBom),
            ("Ctrl+C cancellation exits 3 and cleans up staging files", CancellationExitsWithCleanup),
            ("output language selection --lang zh|en", LanguageSelection),
            ("diagnostics: --version --verbose and diag", DiagnosticsOutput),
            ("delete/rename entries, combine volumes, quiet and progress", MaintenanceAndOutputOptions),
            ("mutation password sources and exit codes for d/rn", MutationPasswordSourcesAndExitCodes),
            ("SFX containers: list/test/extract and read-only mutation exit codes", SfxCliReadbackAndReadOnlyBoundaries),
            ("trailing-space extended source path never archives a sibling (S1)", TrailingSpaceSourcePathExactMatch),
            ("Ctrl+C cancels --password-stdin wait and read-only commands with exit 3", CancellationReadOnlyAndStdinWait),
            ("positional and rename path syntax errors exit 2; engine conflicts exit 1", PositionalAndRenamePathExitCodes),
            ("top-level -v --lang and pre-password validation ordering", LanguageAndPrePasswordValidation),
            ("l --json schemaVersion/mtimeUtc and a --files-from path lists", JsonSchemaAndFilesFrom),
            ("Worker killed mid-CLI creation reports error and leaves zero staging or zombie", WorkerKilledDuringCliCreateReportsErrorAndCleansUp),
            ("special-character passwords and embedded NUL stdin regression", PasswordSpecialCharactersAndNulRegression),
            ("legacy ZIP --encoding option matrix, errors and help", LegacyZipEncodingOptionAndErrors),
        };

        // Stress tests are marked [Trait("Category", "Stress")] and are opt-in through
        // --category Stress / HZ_TEST_CATEGORY=Stress so the default suite stays fast.
        var category = Environment.GetEnvironmentVariable("HZ_TEST_CATEGORY");
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--category" && i + 1 < args.Length)
                category = args[++i];
            else if (args[i].StartsWith("--category=", StringComparison.Ordinal))
                category = args[i]["--category=".Length..];
        }
        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "Stress", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Unknown test category '{category}'. Supported category: Stress.");
            return 2;
        }
        var stressOnly = string.Equals(category, "Stress", StringComparison.OrdinalIgnoreCase);
        (string Name, Action Body)[] tests;
        if (stressOnly)
        {
            var discovered = new List<(string Name, Action Body)>();
            foreach (var method in typeof(Program).GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                         .OrderBy(m => m.MetadataToken))
            {
                var trait = method.GetCustomAttribute<TraitAttribute>();
                if (trait is null ||
                    !string.Equals(trait.Name, "Category", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(trait.Value, "Stress", StringComparison.OrdinalIgnoreCase))
                    continue;
                var captured = method;
                Action body = () =>
                {
                    try
                    {
                        captured.Invoke(null, null);
                    }
                    catch (TargetInvocationException exception) when (exception.InnerException is not null)
                    {
                        throw exception.InnerException;
                    }
                };
                discovered.Add((captured.Name, body));
            }
            tests = discovered.ToArray();
            if (tests.Length == 0)
            {
                Console.Error.WriteLine("No tests marked Trait(\"Category\", \"Stress\") were found.");
                return 2;
            }
        }
        else
        {
            tests = normalTests;
        }

        try
        {
            foreach (var (name, body) in tests)
            {
                _currentTestFailed = false;
                var timer = Stopwatch.StartNew();
                try
                {
                    body();
                    timer.Stop();
                    _passed++;
                    Console.WriteLine($"PASS  {name} ({timer.ElapsedMilliseconds} ms)");
                }
                catch (Exception exception) when (MarkFailed())
                {
                    timer.Stop();
                    _failed++;
                    Console.WriteLine($"FAIL  {name} ({timer.ElapsedMilliseconds} ms)");
                    Console.WriteLine("      " + exception.Message.Replace("\n", "\n      "));
                    Console.WriteLine($"EVIDENCE_DIR={_root}");
                }
            }
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("HZ_KEEP_TEST_OUTPUT") == "1")
            {
                Console.WriteLine("kept test output: " + _root);
            }
            else if (_failed > 0)
            {
                Console.WriteLine($"EVIDENCE_DIR={_root}");
            }
            else
            {
                var cleanupFailed = false;
                if (!TryDeleteTree(_root))
                {
                    cleanupFailed = true;
                    Console.WriteLine($"TEMP_CLEANUP_FAILED {_root}");
                }
                if (!cliRootParentExisted && Directory.Exists(cliRootParent) &&
                    !Directory.EnumerateFileSystemEntries(cliRootParent).Any())
                {
                    try { Directory.Delete(cliRootParent); }
                    catch
                    {
                        cleanupFailed = true;
                        Console.WriteLine($"TEMP_CLEANUP_FAILED {cliRootParent}");
                    }
                }
                if (!helloZipCliTempExisted && Directory.Exists(helloZipCliTemp) &&
                    !Directory.EnumerateFileSystemEntries(helloZipCliTemp).Any())
                {
                    try { Directory.Delete(helloZipCliTemp); }
                    catch
                    {
                        cleanupFailed = true;
                        Console.WriteLine($"TEMP_CLEANUP_FAILED {helloZipCliTemp}");
                    }
                }
                if (!helloZipTempExisted && Directory.Exists(helloZipTemp) &&
                    !Directory.EnumerateFileSystemEntries(helloZipTemp).Any())
                {
                    try { Directory.Delete(helloZipTemp); }
                    catch
                    {
                        cleanupFailed = true;
                        Console.WriteLine($"TEMP_CLEANUP_FAILED {helloZipTemp}");
                    }
                }
                if (cleanupFailed)
                {
                    _failed++;
                    Console.WriteLine("FAIL  CLI test temp cleanup failed");
                }
            }
        }
        Console.WriteLine($"Result: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message}: expected '{expected}', got '{actual}'.");
    }

    private static string PathOf(params string[] parts)
    {
        var all = new string[parts.Length + 1];
        all[0] = _root;
        Array.Copy(parts, 0, all, 1, parts.Length);
        return Path.Combine(all);
    }

    private static void MaintenanceAndOutputOptions()
    {
        var dir = PathOf("maintenance");
        Directory.CreateDirectory(dir);
        var fileA = Path.Combine(dir, "alpha.txt");
        var fileB = Path.Combine(dir, "beta.txt");
        WriteText(fileA, "alpha-content");
        WriteText(fileB, "beta-content");

        // Create, delete by index and rename by index.
        var archive = Path.Combine(dir, "demo.7z");
        Expect(0, "create demo archive", "a", archive, fileA, fileB);
        uint IndexOf(string name)
        {
            using var doc = Json(Expect(0, "list demo", "l", archive, "--json"));
            foreach (var entry in doc.RootElement.GetProperty("entries").EnumerateArray())
            {
                var path = entry.GetProperty("path").GetString() ?? string.Empty;
                if (string.Equals(path.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase))
                    return entry.GetProperty("index").GetUInt32();
            }
            throw new Exception($"entry '{name}' was not found in {archive}");
        }
        var betaIndex = IndexOf("beta.txt");
        var deleteResult = Expect(0, "delete beta by index", "d", archive, betaIndex.ToString());
        Check(deleteResult.StandardOutput.Contains("已删除条目", StringComparison.Ordinal), "delete status message");
        using (var doc = Json(Expect(0, "list after delete", "l", archive, "--json")))
        {
            var paths = doc.RootElement.GetProperty("entries").EnumerateArray()
                .Select(e => e.GetProperty("path").GetString() ?? string.Empty).ToList();
            Check(!paths.Any(p => p.Equals("beta.txt", StringComparison.OrdinalIgnoreCase)), "deleted entry must be gone");
            Check(paths.Any(p => p.Equals("alpha.txt", StringComparison.OrdinalIgnoreCase)), "remaining entry must stay");
        }
        var alphaIndex = IndexOf("alpha.txt");
        var renameResult = Expect(0, "rename alpha", "rn", archive, alphaIndex.ToString(), "renamed-alpha.txt");
        Check(renameResult.StandardOutput.Contains("已重命名条目", StringComparison.Ordinal), "rename status message");
        IndexOf("renamed-alpha.txt");
        var renamedOut = Path.Combine(dir, "renamed-out");
        Expect(0, "extract renamed archive", "x", archive, "-o", renamedOut);
        Equal("alpha-content", ReadText(Path.Combine(renamedOut, "renamed-alpha.txt")), "renamed content preserved");

        // Usage errors for d/rn/combine.
        Equal(2, RunCli("d", archive).ExitCode, "d without indices must exit 2");
        Equal(2, RunCli("d", archive, "not-a-number").ExitCode, "d with invalid index must exit 2");
        Equal(2, RunCli("rn", archive, "0").ExitCode, "rn with missing target must exit 2");
        Equal(2, RunCli("rn", archive, "bad", "x.txt").ExitCode, "rn with invalid index must exit 2");
        Equal(2, RunCli("combine", Path.Combine(dir, "not-a-volume.bin")).ExitCode, "combine requires .001");
        Equal(2, RunCli("combine").ExitCode, "combine requires a path");
        var help = Expect(0, "help lists new commands", "--help");
        foreach (var needle in new[] { "hz d ", "hz rn ", "hz combine", "--quiet", "--progress" })
            Check(help.StandardOutput.Contains(needle, StringComparison.Ordinal), $"help must document {needle}");
        var enHelp = Expect(0, "english help lists new commands", "--help", "--lang", "en");
        Check(enHelp.StandardOutput.Contains("hz combine", StringComparison.Ordinal) &&
              enHelp.StandardOutput.Contains("--progress", StringComparison.Ordinal), "English help documents new commands");

        // Encrypted archive mutations verify the password and exit 3 on failure without modifying the file.
        var secure = Path.Combine(dir, "secure.7z");
        const string right = "mutation-right-pw";
        const string wrong = "mutation-wrong-pw";
        Expect(0, "create encrypted archive", "a", secure, fileA, "-p", right, "--he");
        var secureHash = Sha256File(secure);
        Equal(3, RunCli("d", secure, "0", "-p", wrong).ExitCode, "wrong password delete exits 3");
        Equal(3, RunCli("rn", secure, "0", "x.txt", "-p", wrong).ExitCode, "wrong password rename exits 3");
        Equal(secureHash, Sha256File(secure), "failed mutations must leave the archive unchanged");
        Expect(0, "rename encrypted archive", "rn", secure, "0", "secret-renamed.txt", "-p", right);
        Expect(0, "test encrypted archive after rename", "t", secure, "-p", right);
        Expect(0, "delete encrypted archive entry", "d", secure, "0", "-p", right);
        Expect(0, "test encrypted archive after delete", "t", secure, "-p", right);

        // --quiet suppresses success status output; --progress writes to stderr and keeps stdout status.
        var quietArchive = Path.Combine(dir, "quiet.7z");
        var quietCreate = Expect(0, "quiet create", "a", quietArchive, fileA, "--quiet");
        Check(string.IsNullOrWhiteSpace(quietCreate.StandardOutput), "quiet create must not print a status line");
        Check(string.IsNullOrWhiteSpace(quietCreate.StandardError), "quiet create without --progress must keep stderr clean");
        Check(File.Exists(quietArchive), "quiet create still produces the archive");
        var quietTest = Expect(0, "quiet test", "t", quietArchive, "--quiet");
        Check(string.IsNullOrWhiteSpace(quietTest.StandardOutput), "quiet test must not print a status line");
        var quietOut = Path.Combine(dir, "quiet-out");
        var quietExtract = Expect(0, "quiet extract", "x", quietArchive, "-o", quietOut, "--quiet");
        Check(string.IsNullOrWhiteSpace(quietExtract.StandardOutput), "quiet extract must not print a status line");
        Equal("alpha-content", ReadText(Path.Combine(quietOut, "alpha.txt")), "quiet extraction content");
        Equal(2, RunCli("t", quietArchive, "--quiet", "--progress").ExitCode, "--quiet and --progress conflict must exit 2");

        var progressArchive = Path.Combine(dir, "progress.7z");
        var progressCreate = Expect(0, "progress create", "a", progressArchive, fileA, "--progress");
        Check(progressCreate.StandardOutput.Contains("已创建", StringComparison.Ordinal), "progress mode keeps the success status");
        Check(progressCreate.StandardError.Contains("进度", StringComparison.Ordinal), "progress create writes progress to stderr");
        var progressOut = Path.Combine(dir, "progress-out");
        var progressExtract = Expect(0, "progress extract", "x", progressArchive, "-o", progressOut, "--progress");
        Check(progressExtract.StandardError.Contains("进度", StringComparison.Ordinal), "progress extract writes progress to stderr");
        var progressTest = Expect(0, "progress test", "t", progressArchive, "--progress");
        Check(progressTest.StandardError.Contains("进度", StringComparison.Ordinal), "progress test writes progress to stderr");

        // Combine volumes (with manifest validation) and its English/quiet/progress behavior.
        var volumeSource = Path.Combine(dir, "volume-source.bin");
        var payloadBytes = new byte[350 * 1024];
        new Random(20261226).NextBytes(payloadBytes);
        File.WriteAllBytes(volumeSource, payloadBytes);
        var volumeDir = Path.Combine(dir, "volumes");
        Directory.CreateDirectory(volumeDir);
        var volumes = FileSplitter.Split(volumeSource, volumeDir, 100 * 1024);
        Equal(4, volumes, "split should produce four volumes");
        var firstVolume = Path.Combine(volumeDir, "volume-source.bin.001");
        // FileSplitter.Split writes next to the source file name inside the output directory.
        var combined = Path.Combine(dir, "combined.bin");
        var combineResult = Expect(0, "combine volumes", "combine", firstVolume, "-o", combined);
        Check(combineResult.StandardOutput.Contains("合并完成", StringComparison.Ordinal), "combine status message");
        Equal(Sha256File(volumeSource), Sha256File(combined), "combined content matches source");
        var combinedProgress = Path.Combine(dir, "combined-progress.bin");
        var combineProgress = Expect(0, "combine with progress", "combine", firstVolume, "-o", combinedProgress, "--progress");
        Check(combineProgress.StandardError.Contains("进度", StringComparison.Ordinal), "combine progress writes to stderr");
        var combinedEnglish = Path.Combine(dir, "combined-en.bin");
        var combineEnglish = Expect(0, "combine english progress", "combine", firstVolume, "-o", combinedEnglish, "--progress", "--lang", "en");
        Check(combineEnglish.StandardError.Contains("Progress", StringComparison.Ordinal), "English progress label");
        var combinedQuiet = Path.Combine(dir, "combined-quiet.bin");
        var combineQuiet = Expect(0, "combine quiet", "combine", firstVolume, "-o", combinedQuiet, "--quiet");
        Check(string.IsNullOrWhiteSpace(combineQuiet.StandardOutput), "quiet combine must not print a status line");

        // Damaged/incomplete volume set fails with exit 1 and an English Core message under --lang en.
        var brokenFirst = Path.Combine(dir, "broken.bin.001");
        File.Copy(firstVolume, brokenFirst);
        File.Copy(Path.Combine(volumeDir, "volume-source.bin.002"), Path.Combine(dir, "broken.bin.002"));
        File.Copy(Path.Combine(volumeDir, "volume-source.bin.hz-parts.json"), Path.Combine(dir, "broken.bin.hz-parts.json"));
        var missing = RunCli("combine", brokenFirst, "-o", Path.Combine(dir, "broken-out.bin"), "--lang", "en");
        Equal(1, missing.ExitCode, "combine of an incomplete volume set must exit 1");
        Check(!missing.StandardError.Any(c => c >= '\u4e00' && c <= '\u9fff'), "English combine error must not contain Chinese: " + missing.StandardError);
        Check(missing.StandardError.Contains("missing", StringComparison.OrdinalIgnoreCase), "English combine error explains missing volumes: " + missing.StandardError);
        Check(!File.Exists(Path.Combine(dir, "broken-out.bin")), "failed combine must not leave an output file");
    }

    private static void MutationPasswordSourcesAndExitCodes()
    {
        var dir = PathOf("mutation-password-sources");
        Directory.CreateDirectory(dir);
        var fileA = Path.Combine(dir, "alpha.txt");
        var fileB = Path.Combine(dir, "beta.txt");
        var fileC = Path.Combine(dir, "gamma.txt");
        WriteText(fileA, "mutation alpha");
        WriteText(fileB, "mutation beta");
        WriteText(fileC, "mutation gamma");
        var archive = Path.Combine(dir, "mutation-he.7z");
        const string right = "mutation-stdin-env-right-pw";
        const string wrong = "mutation-stdin-env-wrong-pw";
        Expect(0, "create header-encrypted archive for mutation tests", "a", archive, fileA, fileB, fileC, "-p", right, "--he");

        uint IndexOf(string name)
        {
            using var doc = Json(Expect(0, "list encrypted mutation archive", "l", archive, "--json", "-p", right));
            foreach (var entry in doc.RootElement.GetProperty("entries").EnumerateArray())
            {
                if (string.Equals(entry.GetProperty("path").GetString(), name, StringComparison.OrdinalIgnoreCase))
                    return entry.GetProperty("index").GetUInt32();
            }
            throw new Exception($"entry '{name}' not found in encrypted archive");
        }

        List<string> Names()
        {
            using var doc = Json(Expect(0, "list encrypted mutation archive after change", "l", archive, "--json", "-p", right));
            return doc.RootElement.GetProperty("entries").EnumerateArray()
                .Where(e => !e.GetProperty("isDirectory").GetBoolean())
                .Select(e => e.GetProperty("path").GetString() ?? string.Empty)
                .ToList();
        }

        // Normal path: delete multiple entries with --password-stdin (and never echo the password).
        var betaIndex = IndexOf("beta.txt");
        var gammaIndex = IndexOf("gamma.txt");
        var deleteStdin = RunCliWithInput(right + "\r\n", null, null,
            "d", archive, betaIndex.ToString(), gammaIndex.ToString(), "--password-stdin");
        Equal(0, deleteStdin.ExitCode, "multi-index delete with --password-stdin must exit 0\n" + deleteStdin.Both);
        Check(deleteStdin.StandardOutput.Contains("已删除条目", StringComparison.Ordinal), "stdin delete should print its status line");
        Check(!deleteStdin.Both.Contains(right, StringComparison.Ordinal), "stdin delete must never echo the password");
        var afterDelete = Names();
        Equal(1, afterDelete.Count, "multi-index delete should leave one file entry");
        Check(afterDelete.Contains("alpha.txt"), "remaining alpha entry after multi-delete");

        // Normal path: rename with --password-stdin (stdin wins over a wrong HZ_PASSWORD), then with HZ_PASSWORD.
        var alphaIndex = IndexOf("alpha.txt");
        var wrongEnv = new Dictionary<string, string> { ["HZ_PASSWORD"] = wrong };
        var renameStdin = RunCliWithInput(right + "\n", null, wrongEnv,
            "rn", archive, alphaIndex.ToString(), "renamed-by-stdin.txt", "--password-stdin");
        Equal(0, renameStdin.ExitCode, "rename with --password-stdin must exit 0\n" + renameStdin.Both);
        Check(renameStdin.StandardOutput.Contains("已重命名条目", StringComparison.Ordinal), "stdin rename should print its status line");
        Check(!renameStdin.Both.Contains(right, StringComparison.Ordinal) && !renameStdin.Both.Contains(wrong, StringComparison.Ordinal),
            "stdin rename must never echo either password");
        var renamedIndex = IndexOf("renamed-by-stdin.txt");

        var env = new Dictionary<string, string> { ["HZ_PASSWORD"] = right };
        var renameEnv = RunCliIn(null, env, "rn", archive, renamedIndex.ToString(), "renamed-by-env.txt");
        Equal(0, renameEnv.ExitCode, "rename with HZ_PASSWORD must exit 0\n" + renameEnv.Both);
        Check(renameEnv.StandardOutput.Contains("已重命名条目", StringComparison.Ordinal), "env rename should print its status line");
        Check(!renameEnv.Both.Contains(right, StringComparison.Ordinal), "env rename must never echo the password");
        var envRenamedIndex = IndexOf("renamed-by-env.txt");

        // Mutation option priority: -p > --password-stdin > HZ_PASSWORD.
        var priorityRename = RunCliWithInput(wrong + "\r\n", null, wrongEnv,
            "rn", archive, envRenamedIndex.ToString(), "renamed-by-priority.txt", "--password-stdin", "-p", right);
        Equal(0, priorityRename.ExitCode, "-p must win over stdin/env for mutations\n" + priorityRename.Both);
        Check(!priorityRename.Both.Contains(right, StringComparison.Ordinal) && !priorityRename.Both.Contains(wrong, StringComparison.Ordinal),
            "priority rename must never echo passwords");
        var finalIndex = IndexOf("renamed-by-priority.txt");

        // --quiet / --progress are accepted by d/rn and behave consistently.
        var quietRename = RunCliIn(null, env, "rn", archive, finalIndex.ToString(), "renamed-quiet.txt", "--quiet");
        Equal(0, quietRename.ExitCode, "quiet rename with HZ_PASSWORD must exit 0\n" + quietRename.Both);
        Check(string.IsNullOrWhiteSpace(quietRename.StandardOutput) && string.IsNullOrWhiteSpace(quietRename.StandardError),
            "quiet rename must not print status/progress");
        var quietIndex = IndexOf("renamed-quiet.txt");
        Equal(2, RunCliIn(null, env, "rn", archive, quietIndex.ToString(), "never.txt", "--quiet", "--progress").ExitCode,
            "quiet+progress conflict on rename must exit 2");
        var quietDeleteIndex = IndexOf("renamed-quiet.txt");
        var progressDelete = RunCliIn(null, env, "d", archive, quietDeleteIndex.ToString(), "--progress");
        Equal(0, progressDelete.ExitCode, "progress delete with HZ_PASSWORD must exit 0\n" + progressDelete.Both);
        Check(progressDelete.StandardOutput.Contains("已删除条目", StringComparison.Ordinal),
            "progress delete keeps the stdout status line");
        Check(progressDelete.StandardError.Contains("进度", StringComparison.Ordinal), "progress delete writes progress to stderr");
        Check(!progressDelete.Both.Contains(right, StringComparison.Ordinal), "progress delete must never echo the password");
        Check(Names().Count == 0, "delete should remove the last file entry");

        // Usage errors (exit 2), including empty stdin / empty target and missing indices.
        var usageCases = new (string Description, CliResult Result)[]
        {
            ("d empty index token", RunCli("d", archive, "", "-p", right)),
            ("d missing index", RunCli("d", archive, "-p", right)),
            ("rn empty target", RunCli("rn", archive, "0", "", "-p", right)),
            ("rn traversal target (syntax)", RunCli("rn", archive, "0", "../escape.txt", "-p", right)),
            ("d empty stdin line", RunCliWithInput("\n", null, null, "d", archive, "0", "--password-stdin")),
            ("d closed stdin", RunCliWithInput("", null, null, "d", archive, "0", "--password-stdin")),
            ("rn empty stdin line", RunCliWithInput("\n", null, null, "rn", archive, "0", "x.txt", "--password-stdin")),
            ("rn closed stdin", RunCliWithInput("", null, null, "rn", archive, "0", "x.txt", "--password-stdin")),
        };
        foreach (var (description, result) in usageCases)
            Equal(2, result.ExitCode, $"{description} must exit 2\n" + result.Both);

        // Credential failures (exit 3): missing, empty env, wrong stdin/env; archive stays unchanged.
        Expect(0, "recreate encrypted archive entries for failure checks", "a", archive, fileA, fileB, "-p", right, "--he", "--overwrite");
        var guardedHash = Sha256File(archive);
        var badIndex = IndexOf("alpha.txt");
        var credentialCases = new (string Description, CliResult Result, string? Secret)[]
        {
            ("d without password", RunCli("d", archive, badIndex.ToString()), null),
            ("rn without password", RunCli("rn", archive, badIndex.ToString(), "x.txt"), null),
            ("d empty HZ_PASSWORD", RunCliIn(null, new Dictionary<string, string> { ["HZ_PASSWORD"] = "" }, "d", archive, badIndex.ToString()), null),
            ("rn empty HZ_PASSWORD", RunCliIn(null, new Dictionary<string, string> { ["HZ_PASSWORD"] = "" }, "rn", archive, badIndex.ToString(), "x.txt"), null),
            ("d wrong stdin password", RunCliWithInput(wrong + "\r\n", null, null, "d", archive, badIndex.ToString(), "--password-stdin"), wrong),
            ("rn wrong stdin password", RunCliWithInput(wrong + "\r\n", null, null, "rn", archive, badIndex.ToString(), "x.txt", "--password-stdin"), wrong),
            ("d wrong HZ_PASSWORD", RunCliIn(null, new Dictionary<string, string> { ["HZ_PASSWORD"] = wrong }, "d", archive, badIndex.ToString()), wrong),
            ("rn wrong HZ_PASSWORD", RunCliIn(null, new Dictionary<string, string> { ["HZ_PASSWORD"] = wrong }, "rn", archive, badIndex.ToString(), "x.txt"), wrong),
        };
        foreach (var (description, result, secret) in credentialCases)
        {
            Equal(3, result.ExitCode, $"{description} must exit 3\n" + result.Both);
            Check(secret is null || !result.Both.Contains(secret, StringComparison.Ordinal), $"{description} must not echo the password");
        }
        Equal(guardedHash, Sha256File(archive), "credential failures must leave the archive unchanged");

        // Operation failures (exit 1): out-of-range index, missing archive.
        var operationCases = new (string Description, CliResult Result)[]
        {
            ("d out-of-range index", RunCli("d", archive, "9999", "-p", right)),
            ("rn out-of-range index", RunCli("rn", archive, "9999", "x.txt", "-p", right)),
            ("d missing archive", RunCli("d", Path.Combine(dir, "missing-delete.7z"), "0")),
            ("rn missing archive", RunCli("rn", Path.Combine(dir, "missing-rename.7z"), "0", "x.txt")),
        };
        foreach (var (description, result) in operationCases)
            Equal(1, result.ExitCode, $"{description} must exit 1\n" + result.Both);
        Equal(guardedHash, Sha256File(archive), "operation failures must leave the archive unchanged");
        Check(!File.Exists(Path.Combine(dir, "..", "escape.txt")), "rejected traversal rename must not create a file outside the archive");
        Expect(0, "encrypted archive still tests cleanly after all failures", "t", archive, "-p", right);
    }

    private static void TrailingSpaceSourcePathExactMatch()
    {
        var dir = PathOf("trailing-space-s1");
        Directory.CreateDirectory(dir);
        var plain = Path.Combine(dir, "trail.txt");
        var trailing = ExtendedPath(Path.Combine(dir, "trail.txt "));
        WriteText(plain, "plain sibling must never be archived by mistake");
        WriteText(trailing, "trailing-space payload");
        Check(File.Exists(plain), "plain sibling fixture exists");
        Check(File.Exists(trailing), "extended trailing-space fixture exists");

        var archive = Path.Combine(dir, "out.zip");
        var result = RunCli("a", archive, trailing, "-f", "zip", "--lang", "en");
        Equal(1, result.ExitCode,
            "trailing-space extended source path must fail closed instead of archiving the sibling\n" + result.Both);
        Check(!File.Exists(archive), "rejected trailing-space source must not produce an archive");
        Check(result.StandardError.Contains("trail.txt", StringComparison.Ordinal),
            "error should identify the rejected source path: " + result.StandardError);
        Check(!File.Exists(Path.Combine(dir, "out.zip")),
            "no alternate archive may be written for a rejected trailing-space source");

        // Also verify the exact same request without a sibling still fails closed cleanly.
        var soloDir = Path.Combine(dir, "solo");
        Directory.CreateDirectory(soloDir);
        var soloTrailing = ExtendedPath(Path.Combine(soloDir, "only.txt "));
        WriteText(soloTrailing, "solo trailing payload");
        var soloArchive = Path.Combine(soloDir, "out.7z");
        var solo = RunCli("a", soloArchive, soloTrailing, "-f", "7z", "--lang", "en");
        Equal(1, solo.ExitCode, "solo trailing-space source must fail closed\n" + solo.Both);
        Check(!File.Exists(soloArchive), "solo trailing-space source must not produce an archive");
    }

    private static void SfxCliReadbackAndReadOnlyBoundaries()
    {
        var dir = PathOf("sfx-cli");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "inside.txt");
        WriteText(input, "cli sfx payload content");
        var payload = Path.Combine(dir, "payload.7z");
        Expect(0, "create payload archive for CLI SFX", "a", payload, input);

        var stub = Path.Combine(dir, "7z.sfx");
        File.Copy(_hzPath, stub);
        Check(SfxBuilder.IsValidSfxStub(stub, out var stubReason), "hz.exe copied to 7z.sfx must be a valid PE stub: " + stubReason);
        var sfx = Path.Combine(dir, "cli-self-extract.exe");
        SfxBuilder.Build(payload, sfx, stub);
        var sha = Sha256File(sfx);

        // Read-only lifecycle: list, test and extract must work on a PE+7z .exe.
        var list = Expect(0, "list SFX via CLI", "l", sfx, "--json");
        using (var doc = Json(list))
        {
            var paths = doc.RootElement.GetProperty("entries").EnumerateArray()
                .Select(e => e.GetProperty("path").GetString() ?? string.Empty).ToList();
            Check(paths.Any(p => p.Equals("inside.txt", StringComparison.OrdinalIgnoreCase)), "CLI list must enumerate the SFX payload");
        }
        Expect(0, "test SFX via CLI", "t", sfx);
        var outDir = Path.Combine(dir, "sfx-out");
        Expect(0, "extract SFX via CLI", "x", sfx, "-o", outDir);
        Equal("cli sfx payload content", ReadText(Path.Combine(outDir, "inside.txt")), "CLI SFX extraction content");

        // Read-only mutations must fail with exit 1 and leave the executable byte-identical.
        var deleteResult = RunCli("d", sfx, "0");
        Equal(1, deleteResult.ExitCode, "CLI delete on SFX must exit 1\n" + deleteResult.Both);
        Check(!string.IsNullOrWhiteSpace(deleteResult.StandardError), "CLI delete on SFX must explain the failure");
        Equal(sha, Sha256File(sfx), "failed CLI delete must leave SFX unchanged");
        var renameResult = RunCli("rn", sfx, "0", "renamed.txt");
        Equal(1, renameResult.ExitCode, "CLI rename on SFX must exit 1\n" + renameResult.Both);
        Check(!string.IsNullOrWhiteSpace(renameResult.StandardError), "CLI rename on SFX must explain the failure");
        Equal(sha, Sha256File(sfx), "failed CLI rename must leave SFX unchanged");

        // A renamed SFX copy still reads/tests and stays read-only through CLI.
        var disguised = Path.Combine(dir, "cli-self-extract.7z");
        File.Copy(sfx, disguised);
        Expect(0, "test renamed SFX via CLI", "t", disguised);
        Equal(1, RunCli("d", disguised, "0").ExitCode, "CLI delete on renamed SFX must exit 1");
        Equal(sha, Sha256File(disguised), "failed CLI delete must leave renamed SFX unchanged");

        // Encrypted SFX through CLI password sources: correct 0, wrong 3, read-only mutation 1.
        const string password = "sfx-cli-password-2026";
        var encPayload = Path.Combine(dir, "enc-payload.7z");
        Expect(0, "create encrypted payload for CLI SFX", "a", encPayload, input, "-p", password, "--he");
        var encSfx = Path.Combine(dir, "cli-encrypted-sfx.exe");
        SfxBuilder.Build(encPayload, encSfx, stub);
        var encSha = Sha256File(encSfx);
        var encOk = RunCliWithInput(password + "\r\n", null, null, "t", encSfx, "--password-stdin");
        Equal(0, encOk.ExitCode, "CLI test of encrypted SFX with --password-stdin must exit 0\n" + encOk.Both);
        Check(!encOk.Both.Contains(password, StringComparison.Ordinal), "stdin password must not echo for encrypted SFX");
        var encEnv = RunCliIn(null, new Dictionary<string, string> { ["HZ_PASSWORD"] = password }, "l", encSfx, "--json");
        Equal(0, encEnv.ExitCode, "CLI list of encrypted SFX with HZ_PASSWORD must exit 0\n" + encEnv.Both);
        var encWrong = RunCliWithInput("wrong-sfx-pw\r\n", null, null, "t", encSfx, "--password-stdin");
        Equal(3, encWrong.ExitCode, "CLI test of encrypted SFX with wrong stdin password must exit 3\n" + encWrong.Both);
        var encDelete = RunCli("d", encSfx, "0", "-p", password);
        Equal(1, encDelete.ExitCode, "CLI delete on encrypted SFX must exit 1\n" + encDelete.Both);
        Equal(encSha, Sha256File(encSfx), "failed encrypted SFX mutation must leave bytes unchanged");
    }

    private static void WriteText(string path, string content)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string ReadText(string path) => File.ReadAllText(path, Encoding.UTF8);

    // Writes a valid --files-from list of exactly totalBytes: one '#' comment line padded with
    // 'a' bytes (comment lines bypass per-entry limits) followed by trailingLine.
    private static void WritePaddedList(string path, long totalBytes, byte[] trailingLine)
    {
        var commentBytes = totalBytes - trailingLine.Length;
        if (commentBytes < 2) throw new InvalidOperationException("padded list has no room for a comment line");
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.WriteByte((byte)'#');
        var remaining = commentBytes - 2;
        var filler = new byte[(int)Math.Min(1024 * 1024, Math.Max(1, remaining))];
        Array.Fill(filler, (byte)'a');
        while (remaining > 0)
        {
            var toWrite = (int)Math.Min(remaining, filler.Length);
            stream.Write(filler, 0, toWrite);
            remaining -= toWrite;
        }
        stream.WriteByte((byte)'\n');
        stream.Write(trailingLine, 0, trailingLine.Length);
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void WorkerKilledDuringCliCreateReportsErrorAndCleansUp()
    {
        var dir = PathOf("worker-kill-cli");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "big-input.bin");
        var bytes = new byte[32 * 1024 * 1024];
        new Random(20261228).NextBytes(bytes);
        File.WriteAllBytes(input, bytes);
        var archive = Path.Combine(dir, "big.7z");

        var baselineWorkers = Process.GetProcessesByName("HelloZip.Worker").Select(p => { var id = p.Id; p.Dispose(); return id; }).ToHashSet();
        var info = new ProcessStartInfo(_hzPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = dir,
        };
        info.Environment.Remove("HZ_PASSWORD");
        foreach (var arg in new[] { "a", archive, input, "-f", "7z", "-l", "9", "-t", "1", "--lang", "en" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            try { process.StandardInput.Close(); } catch { }
            var deadline = DateTime.UtcNow.AddSeconds(30);
            string? staged = null;
            var workerPid = 0;
            while (DateTime.UtcNow < deadline && !process.HasExited)
            {
                staged = Directory.EnumerateFiles(dir, ".hz-tmp-*", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (workerPid == 0)
                {
                    foreach (var candidate in Process.GetProcessesByName("HelloZip.Worker"))
                    {
                        try
                        {
                            if (!baselineWorkers.Contains(candidate.Id))
                            {
                                workerPid = candidate.Id;
                                break;
                            }
                        }
                        finally
                        {
                            candidate.Dispose();
                        }
                    }
                }
                if (staged is not null && workerPid != 0)
                {
                    Thread.Sleep(80);
                    break;
                }
                Thread.Sleep(5);
            }
            Check(staged is not null && workerPid != 0 && !process.HasExited,
                "hz a should have a live worker and a .hz-tmp-* staging file before the kill");
            using (var worker = Process.GetProcessById(workerPid))
            {
                worker.Kill();
                Check(worker.WaitForExit(5000), "test should be able to kill the CLI worker process");
            }
            if (!process.WaitForExit(20000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("hz.exe did not exit promptly after its worker was killed");
            }
            var outText = stdoutTask.GetAwaiter().GetResult();
            var errText = stderrTask.GetAwaiter().GetResult();
            Equal(1, process.ExitCode, $"hz a must exit 1 after a worker kill\nSTDOUT:\n{outText}\nSTDERR:\n{errText}");
            Check(errText.Contains("worker", StringComparison.OrdinalIgnoreCase) ||
                  errText.Contains("工作进程", StringComparison.Ordinal) ||
                  errText.Contains("异常退出", StringComparison.Ordinal),
                "CLI error must explicitly identify the worker failure: " + errText);
            Check(!File.Exists(archive), "final archive name must not exist after the worker was killed");
            foreach (var pattern in new[] { ".hz-tmp-*", ".hz-lock-*", ".hz-vol-*", "hz-ext-*.tmp" })
            {
                Check(!Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Any(),
                    $"worker kill must leave no staging residue '{pattern}'");
            }

            var zombieDeadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < zombieDeadline)
            {
                var alive = Process.GetProcessesByName("HelloZip.Worker")
                    .Where(p => { var isNew = !baselineWorkers.Contains(p.Id); p.Dispose(); return isNew; })
                    .Any();
                if (!alive) break;
                Thread.Sleep(50);
            }
            var residual = Process.GetProcessesByName("HelloZip.Worker")
                .Count(p => { var isNew = !baselineWorkers.Contains(p.Id); p.Dispose(); return isNew; });
            Equal(0, residual, "no new HelloZip.Worker process may remain after the CLI exits");

            var retryArchive = Path.Combine(dir, "retry.7z");
            var small = Path.Combine(dir, "small.txt");
            WriteText(small, "retry after worker crash");
            var retry = RunCli("a", retryArchive, small, "--lang", "en");
            Equal(0, retry.ExitCode, "creation after the crashed CLI worker must succeed\n" + retry.Both);
            Equal(0, RunCli("t", retryArchive, "--lang", "en").ExitCode, "retried archive must test cleanly");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        }
    }

    private static void PasswordSpecialCharactersAndNulRegression()
    {
        var dir = PathOf("special-passwords");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "payload.txt");
        WriteText(input, "special password payload");

        var passwords = new[]
        {
            "   ",
            " leading",
            "trailing ",
            "a\tb",
            "line1\r\nline2",
            "q\"u'o\\te;eq=1%PATH%",
            "-starts-with-dash",
            "--lang",
            "--",
            "-p",
        };
        for (var i = 0; i < passwords.Length; i++)
        {
            var password = passwords[i];
            var archive = Path.Combine(dir, $"special-{i}.7z");
            var create = RunCli("a", archive, input, "-p", password, "--lang", "en");
            Equal(0, create.ExitCode, $"special password #{i} ({password.ReplaceLineEndings("\\n")}) create failed\n" + create.Both);
            var test = RunCli("t", archive, "-p", password, "--lang", "en");
            Equal(0, test.ExitCode, $"special password #{i} test failed\n" + test.Both);
            var output = Path.Combine(dir, $"special-{i}-out");
            var extract = RunCli("x", archive, "-p", password, "-o", output, "--lang", "en");
            Equal(0, extract.ExitCode, $"special password #{i} extract failed\n" + extract.Both);
            Equal("special password payload", ReadText(Path.Combine(output, "payload.txt")),
                $"special password #{i} extracted payload");
        }

        var sentinelArchive = Path.Combine(dir, "special-5.7z");
        var wrong = RunCli("t", sentinelArchive, "-p", "q\"u'o\\te;eq=1%PATH%-wrong", "--lang", "en");
        Equal(3, wrong.ExitCode, "wrong special-character password must map to exit 3");
        Check(!wrong.StandardError.Contains("q\"u'o\\te;eq=1%PATH%", StringComparison.Ordinal),
            "wrong-password stderr must not echo the supplied password");

        // Embedded NUL over --password-stdin (PW-01): must be rejected explicitly as a usage
        // error instead of silently truncating at NUL (exit 2, no archive, no password echo).
        var nulArchive = Path.Combine(dir, "nul-stdin.7z");
        var nulCreate = RunCliWithRawInput(
            Encoding.UTF8.GetBytes("abc\0def\n"), null, null,
            "a", nulArchive, input, "--password-stdin", "--lang", "en");
        Equal(2, nulCreate.ExitCode, "embedded NUL password must be a localized usage error (exit 2)\n" + nulCreate.Both);
        Check(!File.Exists(nulArchive), "rejected NUL password must not create an archive");
        Check(nulCreate.StandardError.Contains("NUL", StringComparison.OrdinalIgnoreCase),
            "NUL rejection must explicitly mention NUL: " + nulCreate.StandardError);
        Check(!nulCreate.StandardError.Contains("abc", StringComparison.Ordinal) &&
              !nulCreate.StandardError.Contains("def", StringComparison.Ordinal),
            "NUL rejection must not echo password content: " + nulCreate.StandardError);
    }

    private static void ExplicitFormatOptInAndErrors()
    {
        var dir = PathOf("explicit-format");
        Directory.CreateDirectory(dir);
        var hostExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "HelloZip.Cli.Tests.exe");
        Check(File.Exists(hostExe), "test host PE should exist");
        var peBin = Path.Combine(dir, "foo.bin");
        File.Copy(hostExe, peBin);
        var renamedPe = Path.Combine(dir, "mz-renamed.zip");
        File.Copy(hostExe, renamedPe);

        var auto = RunCli("l", peBin, "--lang", "en");
        Equal(1, auto.ExitCode, "PE content must be rejected by automatic probing");
        Check(auto.StandardError.Contains("not a supported archive", StringComparison.OrdinalIgnoreCase),
            "auto rejection should stay clear: " + auto.Both);

        var renamed = RunCli("l", renamedPe, "--lang", "en");
        Equal(1, renamed.ExitCode, "MZ content renamed to .zip must not open through PE");
        Check(!renamed.StandardOutput.Contains("Format: PE", StringComparison.OrdinalIgnoreCase) &&
              !renamed.StandardError.Contains("Format: PE", StringComparison.OrdinalIgnoreCase),
            "renamed MZ must not be classified as PE: " + renamed.Both);

        var explicitPe = Expect(0, "explicit PE list", "l", peBin, "--format", "PE", "--lang", "en");
        Check(explicitPe.StandardOutput.Contains("Format: PE", StringComparison.Ordinal) &&
              explicitPe.StandardOutput.Contains("Backend: official", StringComparison.Ordinal),
            "explicit --format PE must use the PE handler on the official kernel: " + explicitPe.Both);
        using (var peJson = Json(Expect(0, "explicit PE JSON", "l", peBin, "-f", "PE", "--json")))
            Equal("PE", peJson.RootElement.GetProperty("format").GetString(), "explicit PE JSON format");

        // t/x also accept the explicit override. A real 7z archive proves the option
        // is passed through the read-only lifecycle without changing normal behavior.
        var input = Path.Combine(dir, "input.txt");
        WriteText(input, "explicit format lifecycle");
        var archive = Path.Combine(dir, "sample.7z");
        Expect(0, "create sample archive", "a", archive, input, "--lang", "en");
        Expect(0, "explicit 7z test", "t", archive, "--format", "7z", "--lang", "en");
        var output = Path.Combine(dir, "out");
        Expect(0, "explicit 7z extract", "x", archive, "-o", output, "-f", "7z", "--lang", "en");
        Check(File.Exists(Path.Combine(output, "input.txt")), "explicit 7z extract must produce the file");

        var brotliArchive = Path.Combine(dir, "plugin.br");
        Expect(0, "create brotli stream", "a", brotliArchive, input, "-f", "brotli", "--lang", "en");
        var disguisedBrotli = Path.Combine(dir, "plugin-disguised.msi");
        File.Copy(brotliArchive, disguisedBrotli);
        Equal(1, RunCli("l", disguisedBrotli, "--lang", "en").ExitCode,
            "a Brotli stream renamed to .msi must not auto-open");
        using (var brotliJson = Json(Expect(0, "explicit brotli JSON", "l", disguisedBrotli, "--format", "brotli", "--json")))
            Check(brotliJson.RootElement.GetProperty("format").GetString()!.Contains("brotli", StringComparison.OrdinalIgnoreCase),
                "explicit brotli JSON must report the plugin handler");

        var wrong = RunCli("l", peBin, "--format", "7z", "--lang", "en");
        Equal(1, wrong.ExitCode, "wrong explicit format must fail, never fall back to PE");
        Check(wrong.StandardError.Contains("could not be opened as format '7z'", StringComparison.OrdinalIgnoreCase),
            "wrong explicit format should identify the requested handler: " + wrong.Both);

        var unknown = RunCli("l", peBin, "--format", "NotAFormat", "--lang", "en");
        Equal(2, unknown.ExitCode, "unknown explicit format is a usage error");
        Check(unknown.StandardError.Contains("Unknown format 'NotAFormat'", StringComparison.Ordinal) &&
              unknown.StandardError.Contains("hz formats", StringComparison.Ordinal),
            "unknown format error should be localized and point at hz formats: " + unknown.Both);

        Equal(2, RunCli("l", peBin, "--format", "", "--lang", "en").ExitCode, "empty format value exits 2");
        Equal(2, RunCli("l", peBin, "--format").ExitCode, "missing format value exits 2");
        Equal(2, RunCli("l", peBin, "--format", "PE", "-f", "PE").ExitCode, "duplicate format option exits 2");
        Equal(2, RunCli("formats", "--format", "PE", "--lang", "en").ExitCode, "formats rejects --format");

        var helpEn = Expect(0, "help en documents format", "--lang", "en", "--help");
        var helpZh = Expect(0, "help zh documents format", "--help");
        Check(helpEn.StandardOutput.Contains("--format <fmt>", StringComparison.Ordinal) &&
              helpEn.StandardOutput.Contains("PE", StringComparison.Ordinal),
            "English help should document explicit format opt-in");
        Check(helpZh.StandardOutput.Contains("--format <格式>", StringComparison.Ordinal) &&
              helpZh.StandardOutput.Contains("PE", StringComparison.Ordinal),
            "Chinese help should document explicit format opt-in");
    }

    private static void ExtractPolicyLimitAndAllowLarge()
    {
        var dir = PathOf("a3-extract-policy");
        Directory.CreateDirectory(dir);
        var payload = Enumerable.Repeat((byte)'A', 256 * 1024).ToArray();
        var gzipPath = Path.Combine(dir, "ratio.gz");
        using (var file = File.Create(gzipPath))
        using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
            gzip.Write(payload);

        var ratioEnv = new Dictionary<string, string>
        {
            ["HELLOZIP_ENGINE_TEST_HOOKS"] = "1",
            ["HELLOZIP_ENGINE_TEST_RATIO_MIN_OUTPUT_BYTES"] = "65536",
        };
        var rejected = Path.Combine(dir, "ratio-rejected");
        var rejectedResult = RunCliIn(null, ratioEnv, "x", gzipPath, "-o", rejected, "--lang", "en");
        Equal(1, rejectedResult.ExitCode, "ratio policy refusal exits 1");
        Check(rejectedResult.StandardError.Contains("safety limits", StringComparison.OrdinalIgnoreCase) &&
              rejectedResult.StandardError.Contains("--allow-large", StringComparison.Ordinal),
            "ratio refusal should explain the policy and --allow-large: " + rejectedResult.Both);
        Check(!Directory.Exists(rejected) || !Directory.EnumerateFileSystemEntries(rejected).Any(),
            "ratio refusal must leave no extracted files");

        var allowed = Path.Combine(dir, "ratio-allowed");
        var allowedResult = RunCliIn(null, ratioEnv, "x", gzipPath, "-o", allowed, "--allow-large", "--lang", "en");
        Equal(0, allowedResult.ExitCode, "ratio extraction with --allow-large exits 0: " + allowedResult.Both);
        var extracted = Directory.EnumerateFiles(allowed, "*", SearchOption.AllDirectories).Single();
        Check(File.ReadAllBytes(extracted).SequenceEqual(payload), "--allow-large must extract the exact payload");

        var zeroZip = Path.Combine(dir, "zero.zip");
        using (var file = File.Create(zeroZip))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            for (var i = 0; i < 3; ++i)
            {
                var entry = zip.CreateEntry($"empty-{i}.txt");
                using var stream = entry.Open();
            }
        }
        var zeroEnv = new Dictionary<string, string>
        {
            ["HELLOZIP_ENGINE_TEST_HOOKS"] = "1",
            ["HELLOZIP_ENGINE_TEST_MAX_ZERO_ENTRIES"] = "2",
        };
        var zeroRejected = Path.Combine(dir, "zero-rejected");
        var zeroRejectedResult = RunCliIn(null, zeroEnv, "x", zeroZip, "-o", zeroRejected, "--lang", "en");
        Equal(1, zeroRejectedResult.ExitCode, "zero-byte flood refusal exits 1");
        Check(zeroRejectedResult.StandardError.Contains("zero-byte", StringComparison.OrdinalIgnoreCase),
            "zero-byte refusal should name the rule: " + zeroRejectedResult.Both);
        var zeroAllowed = Path.Combine(dir, "zero-allowed");
        Equal(0, RunCliIn(null, zeroEnv, "x", zeroZip, "-o", zeroAllowed, "--allow-large", "--lang", "en").ExitCode,
            "zero-byte flood with --allow-large exits 0");
        Equal(3, Directory.EnumerateFiles(zeroAllowed, "empty-*.txt", SearchOption.AllDirectories).Count(),
            "--allow-large extracts every empty file");

        Equal(2, RunCli("l", gzipPath, "--allow-large").ExitCode, "--allow-large is x-only (l rejects)");
        Equal(2, RunCli("t", gzipPath, "--allow-large").ExitCode, "--allow-large is x-only (t rejects)");
        Equal(2, RunCli("x", gzipPath, "--allow-large", "--allow-large").ExitCode, "duplicate --allow-large exits 2");

        var helpEn = Expect(0, "help en documents --allow-large", "--lang", "en", "--help");
        var helpZh = Expect(0, "help zh documents --allow-large", "--help");
        Check(helpEn.StandardOutput.Contains("--allow-large", StringComparison.Ordinal) &&
              helpEn.StandardOutput.Contains("10 GiB", StringComparison.Ordinal),
            "English help should document --allow-large limits");
        Check(helpZh.StandardOutput.Contains("--allow-large", StringComparison.Ordinal) &&
              helpZh.StandardOutput.Contains("10 GiB", StringComparison.Ordinal),
            "Chinese help should document --allow-large limits");
    }

    private static void LegacyZipEncodingOptionAndErrors()
    {
        var dir = PathOf("legacy-encoding");
        Directory.CreateDirectory(dir);
        var content = LegacyZipFixture.LegacyContent;
        string Fixture(string name, byte[] nameBytes)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllBytes(path, LegacyZipFixture.BuildSingleEntry(nameBytes, content));
            return path;
        }
        var gbk = Fixture("gbk.zip", LegacyZipFixture.GbkChinese);
        var sjis = Fixture("sjis.zip", LegacyZipFixture.ShiftJisJapanese);
        var big5 = Fixture("big5.zip", LegacyZipFixture.Big5Chinese);
        var euckr = Fixture("euckr.zip", LegacyZipFixture.EucKrKorean);
        var cp437 = Fixture("cp437.zip", LegacyZipFixture.Cp437Cafe);
        var cp1252 = Fixture("cp1252.zip", LegacyZipFixture.Cp1252Cafe);
        var utf8NoFlag = Fixture("utf8-noflag.zip", LegacyZipFixture.Utf8Chinese);
        var utf8Flag = Path.Combine(dir, "utf8-flag.zip");
        File.WriteAllBytes(utf8Flag,
            LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.Utf8Chinese, content, flags: 0x0800));
        var unicodePathExtra = LegacyZipFixture.BuildUnicodePathExtra(
            LegacyZipFixture.GbkChinese, LegacyZipFixture.Utf8Chinese);
        var unicodePath = Path.Combine(dir, "unicode-path.zip");
        File.WriteAllBytes(unicodePath,
            LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.GbkChinese, content,
                localExtra: unicodePathExtra, centralExtra: unicodePathExtra));
        var corruptUnicodePathExtra = LegacyZipFixture.BuildUnicodePathExtra(
            LegacyZipFixture.GbkChinese, LegacyZipFixture.Utf8Chinese, corruptCrc: true);
        var corruptUnicodePath = Path.Combine(dir, "unicode-path-bad-crc.zip");
        File.WriteAllBytes(corruptUnicodePath,
            LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.GbkChinese, content,
                localExtra: corruptUnicodePathExtra, centralExtra: corruptUnicodePathExtra));

        string EntryPath(string archive, params string[] extraArgs)
        {
            var args = new List<string> { "l", archive, "--json" };
            args.AddRange(extraArgs);
            using var doc = Json(Expect(0, "legacy list " + string.Join(" ", extraArgs), args.ToArray()));
            return doc.RootElement.GetProperty("entries")[0].GetProperty("path").GetString() ?? string.Empty;
        }

        Equal("中文.txt", EntryPath(gbk, "--encoding", "gbk"), "L1 gbk alias");
        Equal("中文.txt", EntryPath(gbk, "--encoding", "936"), "L1 numeric 936");
        Equal("中文.txt", EntryPath(gbk, "--encoding", "  GBK  "), "L1 alias trims and ignores case");
        Equal("日本語.txt", EntryPath(sjis, "--encoding", "shift-jis"), "L2 shift-jis alias");
        Equal("日本語.txt", EntryPath(sjis, "--encoding", "sjis"), "L2 sjis alias");
        Equal("日本語.txt", EntryPath(sjis, "--encoding", "932"), "L2 932 numeric");
        Equal("中文.txt", EntryPath(big5, "--encoding", "big5"), "L2 big5 alias");
        Equal("한글.txt", EntryPath(euckr, "--encoding", "euc-kr"), "L2 euc-kr alias");
        Equal("café.txt", EntryPath(cp437, "--encoding", "cp437"), "L2 cp437 alias");
        Equal("café.txt", EntryPath(cp1252, "--encoding", "windows-1252"), "L2 windows-1252 alias");
        Equal("中文.txt", EntryPath(utf8NoFlag, "--encoding", "utf8"), "L2 utf8 alias");
        Equal("中文.txt", EntryPath(utf8Flag, "--encoding", "shift-jis"), "L2 UTF-8 flag wins over explicit code page");
        Equal("中文.txt", EntryPath(unicodePath, "--encoding", "shift-jis"), "L2 valid Unicode Path wins over explicit code page");
        Equal("中文.txt", EntryPath(unicodePath, "--encoding", "gbk"), "L2 valid Unicode Path matches GBK alias");
        Equal("中文.txt", EntryPath(corruptUnicodePath, "--encoding", "gbk"), "L2 corrupt Unicode Path CRC falls back to selected code page");
        Check(EntryPath(corruptUnicodePath, "--encoding", "shift-jis") != "中文.txt",
            "L2 corrupt Unicode Path CRC does not override a mis-matching code page");
        Check(Expect(0, "L2 human list sjis", "l", sjis, "--encoding", "shift-jis").StandardOutput.Contains("日本語.txt", StringComparison.Ordinal),
            "human-readable list contains decoded Shift-JIS name");

        Expect(0, "L3 test GBK zip with encoding", "t", gbk, "--encoding", "gbk", "--lang", "en");
        string OnlyExtractedFile(string output, string label)
        {
            var files = Directory.GetFiles(output);
            Equal(1, files.Length, label + ": exactly one extracted file");
            return Path.GetFileName(files[0]);
        }
        var extractOut = Path.Combine(dir, "extract-out");
        Expect(0, "L4 extract GBK zip with encoding", "x", gbk, "-o", extractOut, "--encoding", "gbk", "--lang", "en");
        Equal("中文.txt", OnlyExtractedFile(extractOut, "L4 gbk"), "L4 GBK on-disk name");
        Equal("legacy-content", ReadText(Path.Combine(extractOut, "中文.txt")), "L4 extracted decoded name and content");
        var sjisOut = Path.Combine(dir, "sjis-extract-out");
        Expect(0, "L4 extract Shift-JIS zip with encoding", "x", sjis, "-o", sjisOut, "--encoding", "shift-jis", "--lang", "en");
        Equal("日本語.txt", OnlyExtractedFile(sjisOut, "L4 sjis"), "L4 Shift-JIS on-disk name");
        Equal("legacy-content", ReadText(Path.Combine(sjisOut, "日本語.txt")), "L4 Shift-JIS content");
        var big5Out = Path.Combine(dir, "big5-extract-out");
        Expect(0, "L4 extract Big5 zip with encoding", "x", big5, "-o", big5Out, "--encoding", "big5", "--lang", "en");
        Equal("中文.txt", OnlyExtractedFile(big5Out, "L4 big5"), "L4 Big5 on-disk name");
        Equal("legacy-content", ReadText(Path.Combine(big5Out, "中文.txt")), "L4 Big5 content");
        var utf8FlagOut = Path.Combine(dir, "utf8-flag-extract-out");
        Expect(0, "L4 extract UTF-8-flag zip with different code page", "x", utf8Flag, "-o", utf8FlagOut, "--encoding", "shift-jis", "--lang", "en");
        Equal("中文.txt", OnlyExtractedFile(utf8FlagOut, "L4 utf8-flag"), "L4 UTF-8 flag on-disk name ignores code page");
        Equal("legacy-content", ReadText(Path.Combine(utf8FlagOut, "中文.txt")), "L4 UTF-8 flag content");
        var unicodePathOut = Path.Combine(dir, "unicode-path-extract-out");
        Expect(0, "L4 extract Unicode-Path zip with different code page", "x", unicodePath, "-o", unicodePathOut, "--encoding", "shift-jis", "--lang", "en");
        Equal("中文.txt", OnlyExtractedFile(unicodePathOut, "L4 unicode-path"), "L4 valid Unicode Path on-disk name ignores code page");
        Equal("legacy-content", ReadText(Path.Combine(unicodePathOut, "中文.txt")), "L4 valid Unicode Path content");

        var defaultList = Expect(0, "L5 default list", "l", gbk);
        var autoList = Expect(0, "L5 auto list", "l", gbk, "--encoding", "auto");
        var zeroList = Expect(0, "L5 zero list", "l", gbk, "--encoding", "0");
        Equal(defaultList.StandardOutput, autoList.StandardOutput, "L5 auto matches default output");
        Equal(defaultList.StandardOutput, zeroList.StandardOutput, "L5 0 matches default output");

        foreach (var bad in new[] { "foo", "1250", "65000", "-1" })
        {
            var result = RunCli("l", gbk, "--encoding", bad, "--lang", "en");
            Equal(2, result.ExitCode, $"L6 invalid encoding '{bad}' exits 2\n" + result.Both);
            Check(result.StandardError.Contains("Unsupported encoding", StringComparison.OrdinalIgnoreCase),
                $"L6 invalid encoding should be localized: {result.StandardError}");
        }
        Equal(2, RunCli("l", gbk, "--encoding", "--lang", "en").ExitCode, "L6 option-like encoding value is literal and rejected");
        Equal(2, RunCli("l", gbk, "--encoding").ExitCode, "L6 missing encoding value exits 2");
        Equal(2, RunCli("l", gbk, "--encoding", "gbk", "--encoding", "936").ExitCode, "L6 duplicate encoding exits 2");
        var stdinBad = RunCliWithOpenStdin(TimeSpan.FromSeconds(10), null,
            "l", gbk, "--encoding", "foo", "--password-stdin", "--lang", "en");
        Equal(2, stdinBad.ExitCode, "L6 invalid encoding fails before --password-stdin reads stdin\n" + stdinBad.Both);

        var input = Path.Combine(dir, "plain-input.txt");
        WriteText(input, "plain 7z input");
        var sevenZip = Path.Combine(dir, "plain.7z");
        Expect(0, "L7 create non-zip", "a", sevenZip, input, "--lang", "en");
        var sevenHash = Sha256File(sevenZip);
        foreach (var command in new[] { "l", "t" })
        {
            var result = RunCli(command, sevenZip, "--encoding", "gbk", "--lang", "en");
            Equal(1, result.ExitCode, $"L7 {command} non-ZIP with encoding exits 1\n" + result.Both);
            Check(result.StandardError.Contains("ZIP", StringComparison.OrdinalIgnoreCase),
                $"L7 {command} error explains ZIP-only support: {result.StandardError}");
        }
        var nonZipOut = Path.Combine(dir, "nonzip-out");
        var nonZipExtract = RunCli("x", sevenZip, "-o", nonZipOut, "--encoding", "gbk", "--lang", "en");
        Equal(1, nonZipExtract.ExitCode, "L7 x non-ZIP with encoding exits 1");
        Equal(sevenHash, Sha256File(sevenZip), "L7 non-ZIP archive bytes stay unchanged");
        Check(!Directory.Exists(nonZipOut) || !Directory.EnumerateFiles(nonZipOut, "*", SearchOption.AllDirectories).Any(),
            "L7 non-ZIP encoding failure leaves zero output files");

        var existingZip = Path.Combine(dir, "existing.zip");
        Expect(0, "L8 create zip for mutation option rejection", "a", existingZip, input, "--lang", "en");
        Equal(2, RunCli("a", Path.Combine(dir, "out.zip"), input, "--encoding", "gbk").ExitCode, "L8 a rejects --encoding");
        Equal(2, RunCli("d", existingZip, "0", "--encoding", "gbk").ExitCode, "L8 d rejects --encoding");
        Equal(2, RunCli("rn", existingZip, "0", "x.txt", "--encoding", "gbk").ExitCode, "L8 rn rejects --encoding");
        Equal(2, RunCli("h", input, "--encoding", "gbk").ExitCode, "L8 h rejects --encoding");
        Equal(2, RunCli("formats", "--encoding", "gbk").ExitCode, "L8 formats rejects --encoding");

        var encryptedZip = Path.Combine(dir, "encrypted.zip");
        Expect(0, "L9 create encrypted zip", "a", encryptedZip, input, "-p", "secret-pass", "--lang", "en");
        Equal(3, RunCli("t", encryptedZip, "--encoding", "gbk", "--lang", "en").ExitCode,
            "L9 missing password with encoding still exits 3");
        Equal(3, RunCli("t", encryptedZip, "-p", "wrong-pass", "--encoding", "gbk", "--lang", "en").ExitCode,
            "L9 wrong password with encoding still exits 3");

        var helpZh = Expect(0, "L10 Chinese help", "--help");
        Check(helpZh.StandardOutput.Contains("--encoding", StringComparison.Ordinal) &&
              helpZh.StandardOutput.Contains("l/t/x", StringComparison.Ordinal),
            "L10 Chinese help documents --encoding for l/t/x");
        var helpEn = Expect(0, "L10 English help", "--lang", "en", "--help");
        Check(helpEn.StandardOutput.Contains("--encoding", StringComparison.Ordinal) &&
              helpEn.StandardOutput.Contains("l/t/x only", StringComparison.Ordinal),
            "L10 English help documents --encoding for l/t/x only");
    }

    private static CliResult RunCli(params string[] args) => RunCliIn(null, null, args);

    private static CliResult RunCliIn(string? workingDirectory, IDictionary<string, string>? environment, params string[] args)
        => RunCliWithInput(null, workingDirectory, environment, args);

    private static CliResult RunCliWithInput(string? standardInput, string? workingDirectory, IDictionary<string, string>? environment, params string[] args)
        => RunCliWithRawInput(standardInput is null ? null : Encoding.UTF8.GetBytes(standardInput), workingDirectory, environment, args);

    private static CliResult RunCliWithOpenStdin(TimeSpan timeout, IDictionary<string, string>? environment, params string[] args)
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
        if (environment is not null)
        {
            foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("hz.exe waited for stdin instead of failing fast: " + string.Join(" ", args));
        }
        try { process.StandardInput.Close(); } catch { }
        return new CliResult(
            process.ExitCode,
            stdout.GetAwaiter().GetResult(),
            stderr.GetAwaiter().GetResult(),
            "hz " + string.Join(" ", args.Select(QuoteForDisplay)));
    }

    private static CliResult RunCliWithRawInput(byte[]? standardInput, string? workingDirectory, IDictionary<string, string>? environment, params string[] args)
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
            WorkingDirectory = workingDirectory ?? _root,
        };
        // Never let a password from the developer machine leak into the test process.
        info.Environment.Remove("HZ_PASSWORD");
        if (environment is not null)
        {
            foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (standardInput is not null)
            process.StandardInput.BaseStream.Write(standardInput, 0, standardInput.Length);
        process.StandardInput.Close();
        if (!process.WaitForExit(180_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("hz.exe timed out: " + string.Join(" ", args));
        }
        var result = new CliResult(
            process.ExitCode,
            stdout.GetAwaiter().GetResult(),
            stderr.GetAwaiter().GetResult(),
            "hz " + string.Join(" ", args.Select(QuoteForDisplay)));
        return result;
    }

    private static string QuoteForDisplay(string value) =>
        value.Length > 0 && value.All(c => char.IsLetterOrDigit(c) || "_./\\:-".Contains(c)) ? value : "\"" + value + "\"";

    private static CliResult Expect(int exitCode, string description, params string[] args)
    {
        var result = RunCli(args);
        if (result.ExitCode != exitCode)
        {
            throw new Exception(
                $"Expected exit {exitCode} for {description}, got {result.ExitCode}.\nCMD: {result.CommandLine}\nSTDOUT:\n{result.StandardOutput}\nSTDERR:\n{result.StandardError}");
        }
        return result;
    }

    private static JsonDocument Json(CliResult result)
    {
        Equal(0, result.ExitCode, "JSON command exit code\n" + result.Both);
        try
        {
            return JsonDocument.Parse(result.StandardOutput);
        }
        catch (Exception exception)
        {
            throw new Exception("Output was not valid JSON: " + exception.Message + "\n" + result.StandardOutput);
        }
    }

    private static void ExpectJsonError(int expectedExitCode, string description, params string[] args)
    {
        var result = RunCli(args);
        Equal(expectedExitCode, result.ExitCode, description + "\n" + result.Both);
        Equal(string.Empty, result.StandardOutput, "errors must not emit partial JSON on stdout");
        Check(result.StandardError.Length > 0, "an error message should be written to stderr");
    }

    private static void HelpAndUsageErrors()
    {
        var help = Expect(0, "--help", "--help");
        Check(help.StandardOutput.Contains("hz l", StringComparison.Ordinal), "help should document the l command");
        Check(help.StandardOutput.Contains("退出码", StringComparison.Ordinal), "help should document exit codes");
        var version = Expect(0, "--version", "--version");
        var expectedVersion = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.8.1";
        Check(version.StandardOutput.StartsWith("hz " + expectedVersion, StringComparison.Ordinal), $"version should report {expectedVersion}");
        Equal(2, RunCli().ExitCode, "no arguments should be a usage error");
        Expect(2, "unknown subcommand", "nope");
        Expect(2, "missing archive", "l");
        Expect(2, "unknown option", "l", PathOf("missing.7z"), "--bogus");
        Expect(2, "invalid level", "a", PathOf("out.zip"), PathOf("input.txt"), "-l", "99");
        Expect(2, "invalid thread count", "a", PathOf("out.zip"), PathOf("input.txt"), "-t", "0");
        Expect(2, "invalid format", "a", PathOf("out.zip"), PathOf("input.txt"), "-f", "nope");
        Expect(2, "invalid method", "a", PathOf("out.zip"), PathOf("input.txt"), "-f", "zip", "-m", "NOPE");
        Expect(2, "--he without password", "a", PathOf("out.7z"), PathOf("input.txt"), "--he");
        Expect(2, "--he on zip", "a", PathOf("out.zip"), PathOf("input.txt"), "--he", "-p", "pw");
        Expect(2, "conflicting extract policies", "x", PathOf("missing.zip"), "--skip", "--overwrite");
        Expect(2, "--append and --overwrite conflict", "a", PathOf("out.zip"), PathOf("input.txt"), "--append", "--overwrite");
        Expect(2, "unknown hash algorithm", "h", PathOf("missing.txt"), "--algo", "sha3-256");
        Expect(2, "missing option value", "l", PathOf("missing.7z"), "-p");
        Expect(2, "empty password", "l", PathOf("missing.7z"), "-p", "");
        Expect(2, "whitespace output dir", "x", PathOf("missing.zip"), "-o", "   ");
        Expect(2, "whitespace dict", "a", PathOf("out.7z"), PathOf("input.txt"), "-d", "   ");
        Expect(2, "whitespace volume", "a", PathOf("out.7z"), PathOf("input.txt"), "-v", "   ");
        Expect(2, "formats rejects positionals", "formats", "extra");

        // CLI-02: a repeated option is a usage error (exit 2), including short/long aliases
        // and repeated flags. Values must never be silently overwritten and no file is touched.
        var duplicateCases = new[]
        {
            new[] { "x", PathOf("missing.zip"), "-o", "first-out", "-o", "second-out" },
            new[] { "x", PathOf("missing.zip"), "-o", "first-out", "--output", "second-out" },
            new[] { "x", PathOf("missing.zip"), "-p", "first-pw", "--password", "second-pw" },
            new[] { "x", PathOf("missing.zip"), "-p", "first-pw", "-p", "second-pw" },
            new[] { "a", PathOf("dup-out.zip"), PathOf("input.txt"), "-f", "zip", "--format", "zip" },
            new[] { "a", PathOf("dup-out.zip"), PathOf("input.txt"), "-f", "zip", "-f", "zip" },
            new[] { "h", PathOf("missing.txt"), "-a", "sha1", "--algo", "sha256" },
            new[] { "x", PathOf("missing.zip"), "--overwrite", "--overwrite" },
            new[] { "l", PathOf("missing.7z"), "--lang", "zh", "--lang", "en" },
        };
        foreach (var duplicateArgs in duplicateCases)
        {
            var duplicate = RunCli(duplicateArgs);
            Equal(2, duplicate.ExitCode, "repeated option must be a usage error: " + string.Join(" ", duplicateArgs) + "\n" + duplicate.Both);
            Check(duplicate.StandardError.Contains("重复", StringComparison.Ordinal) ||
                  duplicate.StandardError.Contains("more than once", StringComparison.Ordinal),
                "repeated option error should explain the repetition: " + duplicate.Both);
            Check(!File.Exists(PathOf("dup-out.zip")), "a rejected duplicate option must not create an output file");
        }

        // The same spellings after a standalone "--" are literal file names, not options.
        WriteText(PathOf("-a"), "literal dash-a content");
        var literalDashA = Expect(0, "hash literal -a path after --", "h", "--", "-a");
        Check(literalDashA.StandardOutput.Contains("  -a", StringComparison.Ordinal), "the literal path after -- is hashed as a positional");

        // Top-level help/version tails are validated explicitly; they must not silently ignore
        // repeated switches or unexpected trailing arguments. The documented forms keep working.
        Expect(2, "duplicate top-level --help", "--help", "--help");
        Expect(2, "duplicate top-level help alias", "-h", "help");
        Expect(2, "top-level help with an extra argument", "--help", "extra");
        Expect(2, "duplicate --verbose after --version", "--version", "--verbose", "--verbose");
        Expect(2, "unknown option after --version", "--version", "--verbose", "--bogus");
        Expect(2, "help combined with version", "--version", "--help");
        Expect(0, "top-level help command", "help");
        Expect(0, "top-level -h alias", "-h");
        Expect(0, "top-level version command", "version");
        var verboseVersion = Expect(0, "--version --verbose", "--version", "--verbose");
        Check(verboseVersion.StandardOutput.Contains("HelloZip diagnostics", StringComparison.Ordinal),
            "--version --verbose must still print diagnostics");
        Check(verboseVersion.StandardOutput.StartsWith("hz " + expectedVersion, StringComparison.Ordinal),
            "--version --verbose must still start with the version line");
        Expect(0, "version command with --verbose", "version", "--verbose");
        var helpWithTrailingLanguage = Expect(0, "--help --lang en", "--help", "--lang", "en");
        Check(helpWithTrailingLanguage.StandardOutput.Contains("Top-level help/version", StringComparison.Ordinal),
            "--help --lang en still works and prints the English tail-validation contract");

        // CRED-01: unknown option and extra argument errors must mask password spellings
        // instead of echoing --password=secret / -psecret in stdout/stderr.
        const string echoedSecret = "topsecret-cred01";
        var credentialEchoCases = new[]
        {
            new[] { "l", PathOf("missing.7z"), "--password=" + echoedSecret },
            new[] { "l", PathOf("missing.7z"), "-p" + echoedSecret },
            new[] { "--version", "--password=" + echoedSecret },
            new[] { "--help", "--password=" + echoedSecret },
            new[] { "--lang=--password=" + echoedSecret, "formats" },
            new[] { "--password=" + echoedSecret },
        };
        foreach (var credentialArgs in credentialEchoCases)
        {
            var echo = RunCli(credentialArgs);
            Equal(2, echo.ExitCode, "credential echo case must be a usage error: " + string.Join(" ", credentialArgs) + "\n" + echo.Both);
            Check(!echo.StandardOutput.Contains(echoedSecret, StringComparison.Ordinal) &&
                  !echo.StandardError.Contains(echoedSecret, StringComparison.Ordinal),
                "password spelling must be masked in stdout/stderr: " + string.Join(" ", credentialArgs) + "\n" + echo.Both);
            Check(echo.StandardError.Contains("***", StringComparison.Ordinal),
                "masked credential should be shown as ***: " + string.Join(" ", credentialArgs) + "\n" + echo.Both);
        }

        // The help documents both new contracts.
        Check(help.StandardOutput.Contains("重复选项", StringComparison.Ordinal) &&
              help.StandardOutput.Contains("顶层 help/version", StringComparison.Ordinal) &&
              help.StandardOutput.Contains("--json 有意保留原始字符串", StringComparison.Ordinal),
            "Chinese help must document duplicate-option rejection and raw-JSON/escaped-text behavior");
        var englishHelp = Expect(0, "--lang en --help", "--lang", "en", "--help");
        Check(englishHelp.StandardOutput.Contains("Top-level help/version", StringComparison.Ordinal) &&
              englishHelp.StandardOutput.Contains("at most once", StringComparison.Ordinal) &&
              englishHelp.StandardOutput.Contains("bidirectional format characters", StringComparison.Ordinal) &&
              englishHelp.StandardOutput.Contains("--json deliberately keeps raw string values", StringComparison.Ordinal),
            "English help must document duplicate-option rejection and raw-JSON/escaped-text behavior");
    }

    private static void FormatsCapabilities()
    {
        var text = Expect(0, "formats", "formats");
        Check(text.StandardOutput.Contains("65 种格式 / 30 种编解码器", StringComparison.Ordinal), "merged capability totals");
        Check(text.StandardOutput.Contains("ZSTD", StringComparison.Ordinal), "ZS codec exposed");
        Check(text.StandardOutput.Contains("Cab", StringComparison.Ordinal), "official CAB handler exposed");
        Check(text.StandardOutput.Contains("(zip z01 zipx jar xpi odt ods docx xlsx epub ipa apk appx)", StringComparison.Ordinal),
            "human formats output keeps the original space-delimited extension string");
        Check(!text.StandardOutput.Contains("extensionList", StringComparison.Ordinal),
            "human formats output must stay free of the JSON-only extensionList field");
        using var json = Json(Expect(0, "formats --json", "formats", "--json"));
        var root = json.RootElement;
        Equal(1, root.GetProperty("schemaVersion").GetInt32(), "formats --json must expose schemaVersion=1");
        Equal(3, root.GetProperty("abi").GetInt32(), "formats --json must keep the abi field");
        Equal(65, root.GetProperty("formatCount").GetInt32(), "formatCount");
        Equal(30, root.GetProperty("methodCount").GetInt32(), "methodCount");
        Equal(65, root.GetProperty("formats").GetArrayLength(), "formats array length");
        Equal(30, root.GetProperty("methods").GetArrayLength(), "methods array length");
        var formatItem = root.GetProperty("formats")[0];
        Equal(JsonValueKind.Number, formatItem.GetProperty("index").ValueKind, "formats[].index must stay a number");
        Equal(JsonValueKind.String, formatItem.GetProperty("name").ValueKind, "formats[].name must stay a string");
        Equal(JsonValueKind.String, formatItem.GetProperty("extensions").ValueKind, "formats[].extensions must stay a string");
        Equal(JsonValueKind.Array, formatItem.GetProperty("extensionList").ValueKind, "formats[].extensionList must be a JSON array");
        Equal(JsonValueKind.Number, formatItem.GetProperty("flags").ValueKind, "formats[].flags must stay a number");
        Check(formatItem.GetProperty("canUpdate").ValueKind is JsonValueKind.True or JsonValueKind.False,
            "formats[].canUpdate must stay a boolean");
        var methodItem = root.GetProperty("methods")[0];
        Equal(JsonValueKind.Number, methodItem.GetProperty("index").ValueKind, "methods[].index must stay a number");
        Equal(JsonValueKind.String, methodItem.GetProperty("name").ValueKind, "methods[].name must stay a string");
        Check(methodItem.GetProperty("hasEncoder").ValueKind is JsonValueKind.True or JsonValueKind.False,
            "methods[].hasEncoder must stay a boolean");
        Check(root.GetProperty("formats").EnumerateArray().Any(e =>
            e.GetProperty("name").GetString() == "zstd" && e.GetProperty("canUpdate").GetBoolean()),
            "zstd must remain writable in the merged table");
        Check(root.GetProperty("methods").EnumerateArray().Any(e =>
            e.GetProperty("name").GetString() == "LIZARD" && e.GetProperty("hasEncoder").GetBoolean()),
            "LIZARD encoder exposed");

        // Every format must carry extensionList as the ordered space-split of the original string.
        var knownExtensionLists = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["7z"] = ["7z"],
            ["zip"] = ["zip", "z01", "zipx", "jar", "xpi", "odt", "ods", "docx", "xlsx", "epub", "ipa", "apk", "appx"],
            ["zstd"] = ["zst", "zstd", "tzst", "tzstd"],
            ["gzip"] = ["gz", "gzip", "tgz", "tpz", "apk"],
            ["wim"] = ["wim", "swm", "esd", "ppkg"],
            ["tar"] = ["tar", "ova"],
            ["brotli"] = ["br", "brotli", "tbr"],
            ["Split"] = ["001"],
        };
        var seenKnown = new HashSet<string>(StringComparer.Ordinal);
        var mappedFormatCount = 0;
        foreach (var entry in root.GetProperty("formats").EnumerateArray())
        {
            mappedFormatCount++;
            var name = entry.GetProperty("name").GetString() ?? string.Empty;
            var extensions = entry.GetProperty("extensions").GetString() ?? string.Empty;
            Equal(JsonValueKind.String, entry.GetProperty("extensions").ValueKind,
                name + ": extensions must remain the original string");
            var listElement = entry.GetProperty("extensionList");
            Equal(JsonValueKind.Array, listElement.ValueKind, name + ": extensionList must be an array");
            Check(listElement.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String),
                name + ": every extensionList item must be a string");
            var actual = listElement.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
            var expected = string.IsNullOrWhiteSpace(extensions)
                ? []
                : extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Check(actual.SequenceEqual(expected, StringComparer.Ordinal),
                name + ": extensionList must split extensions on spaces in order; extensions='" + extensions +
                "', got=[" + string.Join(", ", actual) + "]");
            if (knownExtensionLists.TryGetValue(name, out var known))
            {
                seenKnown.Add(name);
                Check(actual.SequenceEqual(known, StringComparer.Ordinal),
                    name + ": extensionList mapping must match the documented engine extensions");
            }
        }
        Equal(65, mappedFormatCount, "every merged format must expose an extensionList entry");
        Check(knownExtensionLists.Keys.All(seenKnown.Contains),
            "representative formats for the extensionList mapping must all be present: missing " +
            string.Join(", ", knownExtensionLists.Keys.Where(key => !seenKnown.Contains(key))));

        // The CLI-level splitter must map empty/whitespace/null to [] and keep token order.
        var hzAssembly = Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(_hzPath)!, "hz.dll"));
        var splitExtensionList = hzAssembly.GetType("HelloZip.Cli.CliApplication", throwOnError: true)!
            .GetMethod("SplitExtensionList", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("CliApplication.SplitExtensionList was not found");
        string[] SplitExtensionList(string? value)
            => (string[])splitExtensionList.Invoke(null, new object?[] { value })!;
        Equal(0, SplitExtensionList(null).Length, "null extensions must map to an empty extensionList");
        Equal(0, SplitExtensionList(string.Empty).Length, "empty extensions must map to an empty extensionList");
        Equal(0, SplitExtensionList("   ").Length, "whitespace-only extensions must map to an empty extensionList");
        Check(SplitExtensionList("zip  z01 zipx ").SequenceEqual(["zip", "z01", "zipx"], StringComparer.Ordinal),
            "extensionList splitter must drop empty entries and preserve token order");
        var formatsHelp = Expect(0, "formats --json --help", "formats", "--json", "--help");
        Check(formatsHelp.StandardOutput.Contains("hz formats", StringComparison.Ordinal) &&
              !formatsHelp.StandardOutput.TrimStart().StartsWith('{'),
            "formats --json --help must print help instead of JSON");
        ExpectJsonError(2, "formats --json with a positional must not emit partial JSON", "formats", "--json", "extra");
    }

    private static void UnicodeLifecycle()
    {
        var input = PathOf("输入 文件夹");
        Directory.CreateDirectory(Path.Combine(input, "子目录"));
        WriteText(Path.Combine(input, "说明 文件.txt"), "HelloZip CLI 中文内容\r\n");
        WriteText(Path.Combine(input, "子目录", "data.bin"), "binary-ish-data-0123456789");
        var archive = PathOf("归档 测试.zip");

        Expect(0, "create zip", "a", archive, input);
        Check(File.Exists(archive), "archive should exist");
        var listing = Expect(0, "list archive", "l", archive);
        Check(listing.StandardOutput.Contains("格式: zip", StringComparison.Ordinal), "human listing shows format");
        Check(listing.StandardOutput.Contains("说明 文件.txt", StringComparison.Ordinal), "human listing shows Unicode path");

        using (var json = Json(Expect(0, "list --json", "l", archive, "--json")))
        {
            var root = json.RootElement;
            Equal("zip", root.GetProperty("format").GetString(), "archive format");
            Equal("official", root.GetProperty("backend").GetString(), "standard zip backend");
            Check(root.GetProperty("count").GetInt32() >= 4, "directory and file entries should be listed");
            Check(root.GetProperty("entries").EnumerateArray().Any(e =>
                e.GetProperty("path").GetString()!.Replace('\\', '/').EndsWith("说明 文件.txt", StringComparison.Ordinal)),
                "JSON listing should preserve Unicode entry paths");
        }

        Expect(0, "test archive", "t", archive);
        var output = PathOf("解压 输出");
        Expect(0, "extract archive", "x", archive, "-o", output);
        Equal("HelloZip CLI 中文内容\r\n", ReadText(Path.Combine(output, "输入 文件夹", "说明 文件.txt")), "extracted Unicode content");
        Equal("binary-ish-data-0123456789", ReadText(Path.Combine(output, "输入 文件夹", "子目录", "data.bin")), "extracted nested content");
        Expect(0, "extract existing files with --skip", "x", archive, "-o", output, "--skip");
    }

    private static void StreamTarWrapping()
    {
        var inputDir = PathOf("wrap-dir");
        WriteText(Path.Combine(inputDir, "内部.txt"), "inside wrapped folder");
        var zst = PathOf("bundle.tar.zst");
        Expect(0, "create zstd tar wrap", "a", zst, inputDir, "-f", "zstd", "-l", "3");
        Check(File.Exists(zst), "bundle.tar.zst should exist");
        using (var listing = Json(Expect(0, "list zstd wrap", "l", zst, "--json")))
        {
            Equal("zstd", listing.RootElement.GetProperty("format").GetString(), "stream format");
            Equal("official", listing.RootElement.GetProperty("backend").GetString(), "zstd stream opens on official 26.06");
            var entries = listing.RootElement.GetProperty("entries");
            Equal(1, entries.GetArrayLength(), "stream archive has one inner tar entry");
            Equal("bundle.tar", entries[0].GetProperty("path").GetString(), "inner tar name derived from output stem");
        }
        var streamOut = PathOf("stream-out");
        Expect(0, "extract zstd stream", "x", zst, "-o", streamOut);
        var innerTar = Path.Combine(streamOut, "bundle.tar");
        Check(File.Exists(innerTar), "extracting .tar.zst should yield bundle.tar");
        Expect(0, "test inner tar", "t", innerTar);
        var tarOut = PathOf("stream-tar-out");
        Expect(0, "extract inner tar", "x", innerTar, "-o", tarOut);
        Equal("inside wrapped folder", ReadText(Path.Combine(tarOut, "wrap-dir", "内部.txt")), "tar wrapped content");

        var first = PathOf("first.txt");
        var second = PathOf("second.txt");
        WriteText(first, "first file");
        WriteText(second, "second file");
        var gz = PathOf("multi.tar.gz");
        Expect(0, "create gzip multi-input wrap", "a", gz, first, second, "-f", "gzip", "-l", "3");
        using (var listing = Json(Expect(0, "list gzip wrap", "l", gz, "--json")))
        {
            Equal("gzip", listing.RootElement.GetProperty("format").GetString(), "gzip stream format");
            Equal("multi.tar", listing.RootElement.GetProperty("entries")[0].GetProperty("path").GetString(), "multi-input inner tar name");
        }
        var gzipOut = PathOf("gzip-out");
        Expect(0, "extract gzip", "x", gz, "-o", gzipOut);
        var multiTar = Path.Combine(gzipOut, "multi.tar");
        var multiOut = PathOf("multi-out");
        Expect(0, "extract multi tar", "x", multiTar, "-o", multiOut);
        Equal("first file", ReadText(Path.Combine(multiOut, "first.txt")), "first wrapped file");
        Equal("second file", ReadText(Path.Combine(multiOut, "second.txt")), "second wrapped file");

        // An explicit -f must agree with an output extension that promises a format. The old
        // behavior silently produced zstd bytes in a file named mismatch.tar.gz.
        var mismatch = PathOf("mismatch.tar.gz");
        var mismatchResult = RunCli("a", mismatch, first, "-f", "zstd");
        Equal(2, mismatchResult.ExitCode, "an explicit format that contradicts the output extension is a usage error\n" + mismatchResult.Both);
        Check(!File.Exists(mismatch), "a rejected format mismatch must not create an output file");
        var containerMismatch = PathOf("containerMismatch.7z");
        Equal(2, RunCli("a", containerMismatch, first, "-f", "zip").ExitCode,
            "an explicit zip format with a .7z output name must be rejected");
        Check(!File.Exists(containerMismatch), "a container format mismatch must not create an output file");
        // A name without a recognised archive extension carries no promise and stays allowed.
        var unknownExtension = PathOf("payload.bin");
        Expect(0, "explicit format with an opaque extension", "a", unknownExtension, first, "-f", "zstd");
        using (var opaque = Json(Expect(0, "list opaque-extension zstd output", "l", unknownExtension, "--json")))
            Equal("zstd", opaque.RootElement.GetProperty("format").GetString(), "explicit format applies to an opaque extension");

        // Single-file stream output whose name uses a TAR alias must still contain a real TAR
        // layer: .tar.tzst / .tar.txz / .tar.tbz2 / .tzst (previously only .tar.<canonical>).
        foreach (var (aliasName, formatKey) in new[]
                 {
                     ("alias-tar.tzst", "zstd"), ("alias-tar.txz", "xz"),
                     ("alias-tar.tbz2", "bzip2"),
                 })
        {
            var aliasPath = PathOf(aliasName);
            Expect(0, $"single-file stream alias {aliasName}", "a", aliasPath, first, "-f", formatKey);
            using var aliasList = Json(Expect(0, $"list {aliasName}", "l", aliasPath, "--json"));
            Check(!aliasList.RootElement.GetProperty("entries")[0].GetProperty("path").GetString()!
                    .EndsWith(".txt", StringComparison.OrdinalIgnoreCase),
                $"{aliasName} must wrap the input into a TAR entry");
            var aliasOut = PathOf("out-" + aliasName);
            Expect(0, $"extract {aliasName}", "x", aliasPath, "-o", aliasOut);
            var inner = Directory.GetFiles(aliasOut).Single();
            using var innerStream = File.OpenRead(inner);
            var magic = new byte[262];
            var read = innerStream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false);
            Check(read == 262 && magic[257] == (byte)'u' && magic[258] == (byte)'s' &&
                  magic[259] == (byte)'t' && magic[260] == (byte)'a' && magic[261] == (byte)'r',
                $"{aliasName} must contain a real ustar TAR layer");
        }

        var privateTemp = PathOf("private-temp");
        Directory.CreateDirectory(privateTemp);
        var env = new Dictionary<string, string> { ["TEMP"] = privateTemp, ["TMP"] = privateTemp };
        var single = PathOf("single.txt");
        WriteText(single, "single stream input");
        Expect(0, "single-file stream does not wrap", "a", PathOf("single.txt.zst"), single, "-f", "zstd");
        using (var listing = Json(Expect(0, "list single stream", "l", PathOf("single.txt.zst"), "--json")))
        {
            Equal("single.txt", listing.RootElement.GetProperty("entries")[0].GetProperty("path").GetString(),
                "single-file stream keeps the original file name");
        }
        var wrappedTemp = RunCliIn(_root, env, "a", PathOf("tempwrap.tar.zst"), inputDir, "-f", "zstd");
        Equal(0, wrappedTemp.ExitCode, "temporary tar wrap with isolated TEMP\n" + wrappedTemp.Both);
        var leftover = Path.Combine(privateTemp, "HelloZip", "Cli");
        Check(!Directory.Exists(leftover) || !Directory.EnumerateFileSystemEntries(leftover).Any(),
            "temporary tar working directory should be cleaned up");
    }

    private static void DashPaths()
    {
        WriteText(PathOf("-dash input.txt"), "dash leading content");
        Expect(0, "create dash-leading output and input via --", "a", "-f", "zip", "--", "-dash.zip", "-dash input.txt");
        Check(File.Exists(PathOf("-dash.zip")), "-dash.zip should be created");
        Expect(0, "list dash-leading archive via --", "l", "--json", "--", "-dash.zip");
        Expect(0, "test dash-leading archive via --", "t", "--", "-dash.zip");
        var output = PathOf("dash-out");
        Expect(0, "extract dash-leading archive via --", "x", "-o", output, "--", "-dash.zip");
        Equal("dash leading content", ReadText(Path.Combine(output, "-dash input.txt")), "dash-leading extracted file content");
        var hash = Expect(0, "hash dash-leading file via --", "h", "--algo", "sha256", "--", "-dash input.txt");
        Check(hash.StandardOutput.StartsWith(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("dash leading content"))).ToLowerInvariant(),
            StringComparison.Ordinal), "hash of dash-leading file should match");
    }

    private static void HashAlgorithms()
    {
        var file = PathOf("hash-sample.bin");
        var bytes = Encoding.UTF8.GetBytes("abc\r\n中文与emoji 🚀\n" + new string('x', 4096));
        File.WriteAllBytes(file, bytes);
        foreach (var (name, kind) in new[]
                 {
                     ("crc32", HashKind.Crc32), ("crc64", HashKind.Crc64), ("sha1", HashKind.Sha1),
                     ("sha256", HashKind.Sha256), ("md5", HashKind.Md5), ("sha512", HashKind.Sha512),
                     ("blake3", HashKind.Blake3), ("xxhash64", HashKind.XxHash64),
                 })
        {
            var expected = FileHasher.ComputeFile(file, kind);
            var result = Expect(0, $"hash {name}", "h", file, "--algo", name);
            var first = result.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
            Check(first.StartsWith(expected.Hex + "  ", StringComparison.Ordinal), $"{name} hash should match Core ({expected.Hex}); got '{first}'");
            Check(first.EndsWith(file, StringComparison.Ordinal), "hash output should include the input path");
        }
        var defaultHash = Expect(0, "default hash", "h", file);
        Equal(FileHasher.ComputeFile(file, HashKind.Sha256).Hex, defaultHash.StandardOutput.Split(' ')[0], "default algorithm should be sha256");
        var sha512Alias = Expect(0, "sha-512 alias", "h", file, "--algo", "sha-512");
        Check(sha512Alias.StandardOutput.StartsWith(FileHasher.ComputeFile(file, HashKind.Sha512).Hex + "  ", StringComparison.Ordinal),
            "sha-512 alias should match SHA-512");
    }

    private static void PasswordFailures()
    {
        var input = PathOf("secret-input.txt");
        WriteText(input, "sensitive content");
        var sevenZip = PathOf("secret.7z");
        const string right = "right-password-123";
        const string wrong = "wrong-secret-password";
        Expect(0, "create encrypted 7z", "a", sevenZip, input, "-p", right, "--he");
        using (var listing = Json(Expect(0, "list encrypted 7z with right password", "l", sevenZip, "-p", right, "--json")))
            Check(listing.RootElement.GetProperty("headersEncrypted").GetBoolean(), "7z headers should be encrypted");

        foreach (var args in new[]
                 {
                     new[] { "t", sevenZip },
                     new[] { "t", sevenZip, "-p", wrong },
                     new[] { "l", sevenZip },
                     new[] { "l", sevenZip, "-p", wrong, "--json" },
                     new[] { "x", sevenZip, "-o", PathOf("wrong-out"), "-p", wrong },
                     new[] { "x", sevenZip, "-o", PathOf("wrong-out2") },
                 })
        {
            var result = RunCli(args);
            Equal(3, result.ExitCode, "missing/wrong password must exit 3\n" + result.Both);
            Check(!result.StandardError.Contains(wrong, StringComparison.Ordinal), "password must never be echoed in errors");
        }
        Check(!File.Exists(Path.Combine(PathOf("wrong-out"), "secret-input.txt")), "wrong password must not extract files");
        ExpectJsonError(3, "wrong password JSON listing must not emit partial JSON", "l", sevenZip, "-p", wrong, "--json");
        Expect(0, "test with correct password", "t", sevenZip, "-p", right);
        var outDir = PathOf("secret-out");
        Expect(0, "extract with correct password", "x", sevenZip, "-o", outDir, "-p", right);
        Equal("sensitive content", ReadText(Path.Combine(outDir, "secret-input.txt")), "decrypted content");

        var before = Sha256File(sevenZip);
        var extra = PathOf("extra-secret.txt");
        WriteText(extra, "extra");
        var badAppend = RunCli("a", sevenZip, extra, "--append", "-p", wrong);
        Equal(3, badAppend.ExitCode, "append with wrong password must exit 3\n" + badAppend.Both);
        Equal(before, Sha256File(sevenZip), "wrong-password append must leave archive unchanged");
        Expect(0, "append with correct password", "a", sevenZip, extra, "--append", "-p", right);
        using (var listing = Json(Expect(0, "list appended encrypted archive", "l", sevenZip, "-p", right, "--json")))
            Equal(2, listing.RootElement.GetProperty("entries").GetArrayLength(), "appended encrypted archive count");

        var zip = PathOf("secret.zip");
        Expect(0, "create encrypted zip", "a", zip, input, "-p", right);
        foreach (var args in new[]
                 {
                     new[] { "t", zip },
                     new[] { "t", zip, "-p", wrong },
                     new[] { "x", zip, "-o", PathOf("wrong-zip-out"), "-p", wrong },
                 })
        {
            var result = RunCli(args);
            Equal(3, result.ExitCode, "zip password failure must exit 3\n" + result.Both);
            Check(!result.StandardError.Contains(wrong, StringComparison.Ordinal), "password must never be echoed in errors");
        }
        Expect(0, "test zip with correct password", "t", zip, "-p", right);

        // Data-only encrypted 7z reports a wrong password as a generic data error (0x80070570).
        // The CLI must still classify it as a credential failure when the archive has encrypted items.
        var dataOnly7z = PathOf("data-only-secret.7z");
        Expect(0, "create data-only encrypted 7z", "a", dataOnly7z, input, "-p", right);
        var wrongDataOnly = RunCli("t", dataOnly7z, "-p", wrong);
        Equal(3, wrongDataOnly.ExitCode, "wrong password on data-only encrypted 7z must exit 3\n" + wrongDataOnly.Both);
        Equal(3, RunCli("t", dataOnly7z).ExitCode, "missing password on data-only encrypted 7z must exit 3");
        Expect(0, "test data-only encrypted 7z with correct password", "t", dataOnly7z, "-p", right);

        var dashPasswordZip = PathOf("dash-password.zip");
        const string dashPassword = "-leading-dash-password";
        Expect(0, "password beginning with dash", "a", dashPasswordZip, input, "-p", dashPassword);
        Expect(0, "test password beginning with dash", "t", dashPasswordZip, "-p", dashPassword);
        Equal(3, RunCli("t", dashPasswordZip).ExitCode, "missing password exits 3");
    }

    private static void OverwritePolicy()
    {
        var input = PathOf("policy-doc.txt");
        WriteText(input, "new archive content");
        var archive = PathOf("policy.zip");
        Expect(0, "create policy archive", "a", archive, input);
        var output = PathOf("policy-out");
        Expect(0, "initial extraction", "x", archive, "-o", output);
        var target = Path.Combine(output, "policy-doc.txt");
        Equal("new archive content", ReadText(target), "initial content");

        WriteText(target, "old local content");
        var conflict = RunCli("x", archive, "-o", output);
        Equal(1, conflict.ExitCode, "existing target without policy must fail\n" + conflict.Both);
        Equal("old local content", ReadText(target), "failed default extraction preserves existing file");

        Expect(0, "extract with --skip", "x", archive, "-o", output, "--skip");
        Equal("old local content", ReadText(target), "--skip preserves existing file");
        Expect(0, "extract with --rename", "x", archive, "-o", output, "--rename");
        Equal("old local content", ReadText(target), "--rename leaves original untouched");
        var renamed = Path.Combine(output, "policy-doc (1).txt");
        Check(File.Exists(renamed), "renamed file should be policy-doc (1).txt");
        Equal("new archive content", ReadText(renamed), "--rename writes new content to alternate path");
        Expect(0, "second --rename", "x", archive, "-o", output, "--rename");
        Check(File.Exists(Path.Combine(output, "policy-doc (2).txt")), "second rename should choose the next free name");

        Expect(0, "extract with --overwrite", "x", archive, "-o", output, "--overwrite");
        Equal("new archive content", ReadText(target), "--overwrite replaces target");
    }

    private static void StripSingleFolder()
    {
        var input = PathOf("strip-root");
        WriteText(Path.Combine(input, "nested", "file.txt"), "strip me");
        var archive = PathOf("strip.7z");
        Expect(0, "create strip archive", "a", archive, input);
        var output = PathOf("strip-out");
        Expect(0, "extract --strip", "x", archive, "-o", output, "--strip");
        Check(File.Exists(Path.Combine(output, "nested", "file.txt")), "single top folder should be stripped");
        Check(!Directory.Exists(Path.Combine(output, "strip-root")), "stripped top folder should not be created");
    }

    private static void OperationFailures()
    {
        Equal(1, RunCli("l", PathOf("does-not-exist.zip")).ExitCode, "missing archive list exit 1");
        Equal(1, RunCli("t", PathOf("does-not-exist.zip")).ExitCode, "missing archive test exit 1");
        Equal(1, RunCli("h", PathOf("missing-hash.txt")).ExitCode, "missing hash input exit 1");
        var garbage = PathOf("garbage.7z");
        WriteText(garbage, "this is not an archive at all");
        Equal(1, RunCli("l", garbage).ExitCode, "invalid archive list exit 1");
        Equal(1, RunCli("t", garbage).ExitCode, "invalid archive test exit 1");

        var input = PathOf("existing-input.txt");
        WriteText(input, "first version");
        var archive = PathOf("existing.zip");
        Expect(0, "create existing output baseline", "a", archive, input);
        var before = Sha256File(archive);
        var again = RunCli("a", archive, input);
        Equal(1, again.ExitCode, "creating over existing archive without --overwrite must fail\n" + again.Both);
        Equal(before, Sha256File(archive), "failed create must preserve existing archive");
        Expect(0, "overwrite existing archive", "a", archive, input, "--overwrite");
    }

    private static void AppendAndOverwrite()
    {
        var first = PathOf("append-first.txt");
        var second = PathOf("append-second.txt");
        WriteText(first, "first");
        WriteText(second, "second");
        var appended = PathOf("append.7z");
        Expect(0, "create append baseline", "a", appended, first);
        Expect(0, "append second file", "a", appended, second, "--append");
        using (var listing = Json(Expect(0, "list appended archive", "l", appended, "--json")))
        {
            var paths = listing.RootElement.GetProperty("entries").EnumerateArray()
                .Select(e => e.GetProperty("path").GetString()).ToArray();
            Check(paths.Contains("append-first.txt") && paths.Contains("append-second.txt"), "append should keep old and add new entry");
        }
        Expect(0, "test appended archive", "t", appended);
        var appendedOut = PathOf("append-out");
        Expect(0, "extract appended archive", "x", appended, "-o", appendedOut);
        Equal("first", ReadText(Path.Combine(appendedOut, "append-first.txt")), "append kept first file");
        Equal("second", ReadText(Path.Combine(appendedOut, "append-second.txt")), "append added second file");

        var replacement = PathOf("replace.7z");
        Expect(0, "create replacement baseline", "a", replacement, first);
        Expect(0, "overwrite archive contents", "a", replacement, second, "--overwrite");
        using (var listing = Json(Expect(0, "list overwritten archive", "l", replacement, "--json")))
        {
            var paths = listing.RootElement.GetProperty("entries").EnumerateArray()
                .Select(e => e.GetProperty("path").GetString()).ToArray();
            Check(paths.Length == 1 && paths[0] == "append-second.txt", "overwrite should replace archive contents");
        }

        // Output == input must be rejected before any file is touched, for both container
        // and stream formats. Container update would embed the old archive in itself; stream
        // compression would discard the original after reading it.
        var selfInput = PathOf("self-overwrite-source.txt");
        WriteText(selfInput, "source content that must survive a rejected self-overwrite");
        var selfHash = Sha256File(selfInput);
        foreach (var format in new[] { "7z", "zstd" })
        {
            var selfResult = Expect(2, $"self-overwrite rejected for {format}",
                "a", selfInput, selfInput, "-f", format, "--overwrite");
            Equal(selfHash, Sha256File(selfInput), $"self-overwrite {format} must leave the source unchanged");
            Check(selfResult.StandardError.Contains("不能与输入路径相同", StringComparison.Ordinal),
                $"self-overwrite {format} should explain the same-path rejection: {selfResult.StandardError}");
        }
    }

    private static void CompressionOptionsAndVolumes()
    {
        var input = PathOf("options-input.txt");
        WriteText(input, string.Concat(Enumerable.Repeat("HelloZip CLI options 0123456789\n", 200)));
        var archive = PathOf("options.7z");
        Expect(0, "create 7z+ZSTD with options", "a", archive, input, "-f", "7z", "-m", "ZSTD", "-l", "5", "-d", "1m", "-t", "2");
        using (var listing = Json(Expect(0, "list zstd 7z", "l", archive, "--json")))
            Equal("official", listing.RootElement.GetProperty("backend").GetString(), "7z+ZSTD runs on official 26.06 via SetCodecs");
        Expect(0, "test zstd 7z", "t", archive);
        var outDir = PathOf("options-out");
        Expect(0, "extract zstd 7z", "x", archive, "-o", outDir);
        Check(File.Exists(Path.Combine(outDir, "options-input.txt")), "zstd 7z output file exists");

        var copyArchive = PathOf("options-copy.7z");
        Expect(0, "create 7z Copy with default non-solid", "a", copyArchive, input, "-f", "7z", "-m", "Copy");
        Expect(0, "test 7z Copy", "t", copyArchive);

        var volInput = PathOf("volume-input.bin");
        var volumeBytes = new byte[40_000];
        new Random(42).NextBytes(volumeBytes);
        File.WriteAllBytes(volInput, volumeBytes);
        var volumeBase = PathOf("split.zip");
        Expect(0, "create split volumes", "a", volumeBase, volInput, "-f", "zip", "-v", "16k");
        Check(!File.Exists(volumeBase), "volume base archive should not exist");
        var part1 = volumeBase + ".001";
        var part2 = volumeBase + ".002";
        Check(File.Exists(part1) && File.Exists(part2), "split volumes .001/.002 should exist");
        Expect(0, "list split volume set", "l", part1, "--json");
        Expect(0, "test split volume set", "t", part1);
        var volumeOut = PathOf("volume-out");
        Expect(0, "extract split volume set", "x", part1, "-o", volumeOut);
        Equal(40_000L, new FileInfo(Path.Combine(volumeOut, "volume-input.bin")).Length, "extracted volume payload size");
        Expect(2, "volume with overwrite is rejected as usage", "a", volumeBase, volInput, "-f", "zip", "-v", "16k", "--overwrite");
    }

    private static void OptionValueInjectionRejected()
    {
        var input = PathOf("inject-input.txt");
        WriteText(input, "injection " + new string('x', 256));
        var archive = PathOf("inject-existing.7z");
        Expect(0, "create injection baseline", "a", archive, input, "-f", "7z", "-m", "LZMA2", "-d", "1m");
        var before = Sha256File(archive);

        foreach (var (option, value) in new[]
                 {
                     ("-d", "16m;overwrite=1"),
                     ("-d", "16m;append=1"),
                     ("-d", "16m;raw=s=off"),
                     ("-d", "16m\nappend=1"),
                     ("-v", "16k;overwrite=1"),
                     ("-v", "16k;append=1"),
                 })
        {
            var result = RunCli("a", archive, input, option, value);
            Equal(2, result.ExitCode, $"{option} \"{value}\" must be rejected as a usage error\n" + result.Both);
            Check(result.StandardError.Contains("hz:", StringComparison.Ordinal), "usage error must explain itself on stderr");
            Equal(before, Sha256File(archive), $"{option} \"{value}\" must leave the existing archive unchanged");
        }

        // The same rejection applies to a brand-new output: no archive may appear.
        var newOutput = PathOf("inject-new.7z");
        var newResult = RunCli("a", newOutput, input, "-d", "16m;overwrite=1");
        Equal(2, newResult.ExitCode, "injected overwrite on a new output is a usage error\n" + newResult.Both);
        Check(!File.Exists(newOutput), "a rejected dictionary value must not create an archive");
        var newAppendOutput = PathOf("inject-new-append.7z");
        var newAppendResult = RunCli("a", newAppendOutput, input, "-d", "16m;append=1");
        Equal(2, newAppendResult.ExitCode, "injected append on a new output is a usage error\n" + newAppendResult.Both);
        Check(!File.Exists(newAppendOutput), "an injected append must not create an archive");
        var newVolumeOutput = PathOf("inject-volume.zip");
        var newVolumeResult = RunCli("a", newVolumeOutput, input, "-f", "zip", "-v", "16k;overwrite=1");
        Equal(2, newVolumeResult.ExitCode, "injected volume value is a usage error\n" + newVolumeResult.Both);
        Check(!File.Exists(newVolumeOutput + ".001"), "an injected volume value must not create a volume");

        // Valid values still work.
        var valid = PathOf("inject-valid.7z");
        Expect(0, "valid dictionary value still works", "a", valid, input, "-f", "7z", "-m", "LZMA2", "-d", "4m");
        Check(File.Exists(valid), "a valid dictionary value creates the archive");
        using (var listing = Json(Expect(0, "list valid dictionary archive", "l", valid, "--json")))
            Equal("7z", listing.RootElement.GetProperty("format").GetString(), "valid dictionary output format");
        var validVolumeBase = PathOf("inject-valid-volume.zip");
        Expect(0, "valid volume value still works", "a", validVolumeBase, input, "-f", "zip", "-v", "16k");
        Check(File.Exists(validVolumeBase + ".001"), "a valid volume value still creates .001");
    }

    private static bool HasUstarMagic(string path)
    {
        using var stream = File.OpenRead(path);
        var header = new byte[512];
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (read < 262)
            return false;
        return header[257] == (byte)'u' && header[258] == (byte)'s' && header[259] == (byte)'t' &&
               header[260] == (byte)'a' && header[261] == (byte)'r';
    }

    private static void SingleFileTarCompoundWraps()
    {
        var single = PathOf("single-compound.txt");
        const string content = "one regular file that must become a real tar layer";
        WriteText(single, content);

        // Explicit -f zstd with a single regular input: ".tar.zst" promises a tar, so wrap it.
        var zst = PathOf("single-compound.tar.zst");
        Expect(0, "create single-file .tar.zst", "a", zst, single, "-f", "zstd", "-l", "3");
        var zstOut = PathOf("single-compound-zst-out");
        Expect(0, "extract single-file .tar.zst", "x", zst, "-o", zstOut);
        var innerZstTar = Path.Combine(zstOut, "single-compound.tar");
        Check(File.Exists(innerZstTar), "extracting single-compound.tar.zst must yield single-compound.tar (no doubled suffix)");
        Check(HasUstarMagic(innerZstTar), "the inner .tar must carry ustar magic (a real tar, not raw file bytes)");
        var tarOut = PathOf("single-compound-tar-out");
        Expect(0, "extract the inner tar", "x", innerZstTar, "-o", tarOut);
        Equal(content, ReadText(Path.Combine(tarOut, "single-compound.txt")), "tar layer preserves the original file");

        // The format can also be inferred from the compound extension; gzip behaves the same.
        var gz = PathOf("single-gzip.tar.gz");
        Expect(0, "create single-file .tar.gz with inferred format", "a", gz, single, "-l", "3");
        var gzOut = PathOf("single-compound-gz-out");
        Expect(0, "extract single-file .tar.gz", "x", gz, "-o", gzOut);
        var innerGzTar = Path.Combine(gzOut, "single-gzip.tar");
        Check(File.Exists(innerGzTar), "extracting single-gzip.tar.gz must yield single-gzip.tar (no doubled suffix)");
        Check(HasUstarMagic(innerGzTar), "the inner gzip tar must be a real tar");
        var gzTarOut = PathOf("single-compound-gz-tar-out");
        Expect(0, "extract the inner gzip tar", "x", innerGzTar, "-o", gzTarOut);
        Equal(content, ReadText(Path.Combine(gzTarOut, "single-compound.txt")), "gzip tar layer preserves the original file");

        // Control: an ordinary stream name for the same single file stays a bare stream (no tar layer).
        var plain = PathOf("plain-single.zst");
        Expect(0, "create plain single-file .zst", "a", plain, single, "-f", "zstd", "-l", "3");
        using (var listing = Json(Expect(0, "list plain single-file zst", "l", plain, "--json")))
        {
            var entries = listing.RootElement.GetProperty("entries");
            Equal(1, entries.GetArrayLength(), "bare stream contains exactly one entry");
            Check(!entries[0].GetProperty("path").GetString()!.EndsWith(".tar", StringComparison.OrdinalIgnoreCase),
                "a plain .zst name must not produce a tar entry");
        }
        var plainOut = PathOf("plain-single-out");
        Expect(0, "extract plain single-file .zst", "x", plain, "-o", plainOut);
        var extracted = Directory.GetFiles(plainOut);
        Equal(1, extracted.Length, "bare stream extracts exactly one file");
        Equal(content, ReadText(extracted[0]), "bare stream payload is the original file bytes");
        Check(!HasUstarMagic(extracted[0]), "bare stream output must not be a tar");
    }

    private static void NoWpfDependencies()
    {
        var depsPath = Path.Combine(Path.GetDirectoryName(_hzPath)!, "hz.deps.json");
        Check(File.Exists(depsPath), "hz.deps.json should exist next to hz.exe");
        var text = File.ReadAllText(depsPath);
        foreach (var forbidden in new[] { "PresentationFramework", "PresentationCore", "WindowsBase", "HelloZip.Tests" })
            Check(!text.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"hz.deps.json must not reference {forbidden}");
        using var document = JsonDocument.Parse(text);
        Check(document.RootElement.GetProperty("runtimeTarget").ToString().Length > 0, "hz.deps.json should have a runtime target");
    }

    private static void FileAccessDeniedIsOperationFailure()
    {
        var input = PathOf("acl-input.txt");
        WriteText(input, "acl permission test content");
        var archive = PathOf("acl-access.zip");
        Expect(0, "create acl baseline archive", "a", archive, input);
        var denied = PathOf("acl-denied-destination");
        Directory.CreateDirectory(denied);
        var who = WindowsIdentity.GetCurrent().Name;
        var icacls = Path.Combine(Environment.SystemDirectory, "icacls.exe");
        if (!File.Exists(icacls))
        {
            Console.WriteLine("      skipped ACL assertion: icacls.exe was not found");
            return;
        }
        try
        {
            var deny = RunTool(icacls, denied, "/deny", $"{who}:(OI)(CI)(W)");
            Equal(0, deny.ExitCode, "icacls /deny should succeed: " + deny.Both);
            var result = RunCli("x", archive, "-o", denied);
            Equal(1, result.ExitCode,
                "a filesystem access denial during extraction must be an operation failure (exit 1), not a password failure\n" + result.Both);
            Check(!result.StandardError.Contains("not ready", StringComparison.OrdinalIgnoreCase), "unexpected engine error");
            Check(!result.StandardError.Contains("password", StringComparison.OrdinalIgnoreCase) &&
                  !result.StandardError.Contains("encrypted", StringComparison.OrdinalIgnoreCase),
                "filesystem access error must not be described as a password problem: " + result.StandardError);
            Check(!File.Exists(Path.Combine(denied, "acl-input.txt")), "denied destination must not receive the file");
        }
        finally
        {
            _ = RunTool(icacls, denied, "/remove:d", who, "/T", "/C");
        }

        // Destination directory literally named "wrong password" must still report exit 1 on ACL denial.
        var tricky = PathOf("wrong password");
        Directory.CreateDirectory(tricky);
        try
        {
            var deny = RunTool(icacls, tricky, "/deny", $"{who}:(OI)(CI)(W)");
            Equal(0, deny.ExitCode, "icacls /deny on tricky dir should succeed: " + deny.Both);
            var result = RunCli("x", archive, "-o", tricky);
            Equal(1, result.ExitCode,
                "ACL denial on a directory named 'wrong password' must exit 1, not 3\n" + result.Both);
        }
        finally
        {
            _ = RunTool(icacls, tricky, "/remove:d", who, "/T", "/C");
        }
    }

    private static CliResult RunTool(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new Exception("Could not start " + executable);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000))
        {
            try { process.Kill(true); } catch { }
            throw new TimeoutException(executable + " timed out");
        }
        return new CliResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult(), executable);
    }

    private static void TarWrapSelfEmbedAndAliasRejected()
    {
        var dir = Path.Combine(_root, "tar-self");
        Directory.CreateDirectory(dir);
        var payload = Path.Combine(dir, "payload.txt");
        File.WriteAllText(payload, "hello");
        var selfOut = Path.Combine(dir, "bundle.tar.gz");
        File.WriteAllText(selfOut, "old-archive");

        var selfRes = RunCli("a", selfOut, dir, "--overwrite");
        Equal(2, selfRes.ExitCode, "tar-wrap overwrite inside directory input must exit 2\n" + selfRes.Both);

        var tzOut = Path.Combine(_root, "single.tz");
        var tzRes = RunCli("a", tzOut, payload);
        Equal(2, tzRes.ExitCode, "unsupported .tz alias must exit 2 instead of falling back to 7z\n" + tzRes.Both);
        Check(!File.Exists(tzOut), "unsupported .tz alias must not write a disguised 7z file");
    }

    private static void FollowupHardening()
    {
        var dir = PathOf("followup");
        Directory.CreateDirectory(dir);

        // 1) --strip must not turn absolute/dot-dot paths into accepted relative paths.
        foreach (var (label, badName) in new[] { ("drive", "C:\\evil\\x.txt"), ("dotdot", "..\\evil\\x.txt") })
        {
            var badZip = Path.Combine(dir, "bad-" + label + ".zip");
            using (var zip = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(badName);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write("x");
            }
            var outDir = Path.Combine(dir, "bad-out-" + label);
            var res = RunCli("x", badZip, "-o", outDir, "--strip");
            Equal(1, res.ExitCode, $"--strip must reject {badName}\n" + res.Both);
            Check(!Directory.Exists(outDir) || !Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).Any(),
                $"no file may be extracted for rejected path {badName}");
        }

        // 2) Control characters in archive entry names are escaped in text output.
        var ctrlZip = Path.Combine(dir, "ctrl.zip");
        using (var zip = ZipFile.Open(ctrlZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("evil\u001b]52;c;x\u0007name.txt").Open())) w.Write("a");
            using (var w = new StreamWriter(zip.CreateEntry("line\nbreak.txt").Open())) w.Write("b");
        }
        var ctrl = Expect(0, "list control-char archive", "l", ctrlZip);
        Check(!ctrl.StandardOutput.Contains('\u001b'), "raw ESC must not reach stdout");
        Check(ctrl.StandardOutput.Contains("\\x1B", StringComparison.Ordinal), "ESC is escaped visibly");
        Check(ctrl.StandardOutput.Contains("\\x0A", StringComparison.Ordinal), "newline is escaped visibly");

        // 2b) CLI-01: bidi format characters (RLO and friends) in untrusted paths/names are
        // escaped in every human-readable output: hash, create, list, test, extract, delete,
        // rename, combine, and error/usage messages. JSON keeps the raw strings on purpose.
        void CheckEscapedBidi(CliResult result, string context)
        {
            var forbidden = new[]
            {
                '\u202A', '\u202B', '\u202C', '\u202D', '\u202E',
                '\u2066', '\u2067', '\u2068', '\u2069', '\u200E', '\u200F', '\u061C', '\u2028', '\u2029',
            };
            Check(result.StandardOutput.IndexOfAny(forbidden) < 0 && result.StandardError.IndexOfAny(forbidden) < 0,
                context + ": raw control/bidi characters must not reach stdout/stderr\n" + result.Both);
            Check(result.StandardOutput.Contains("\\u202E", StringComparison.Ordinal) ||
                  result.StandardError.Contains("\\u202E", StringComparison.Ordinal),
                context + ": RLO must be shown as the visible escape \\u202E\n" + result.Both);
        }

        var bidiDir = Path.Combine(dir, "bidi");
        var bidiRoot = Path.Combine(bidiDir, "rlo\u202Eroot");
        Directory.CreateDirectory(bidiRoot);
        var bidiFirst = Path.Combine(bidiRoot, "in\u202Eput.txt");
        var bidiSecond = Path.Combine(bidiRoot, "second.txt");
        WriteText(bidiFirst, "bidi one");
        WriteText(bidiSecond, "bidi two");
        var bidiArchive = Path.Combine(bidiRoot, "bid\u202Earchive.zip");

        var bidiHash = Expect(0, "hash RLO file", "h", bidiFirst);
        CheckEscapedBidi(bidiHash, "hash output");

        var bidiCreate = Expect(0, "create archive in RLO path", "a", bidiArchive, bidiFirst, bidiSecond);
        CheckEscapedBidi(bidiCreate, "create status");
        Check(File.Exists(bidiArchive), "archive with RLO characters in its path still works");

        var bidiList = Expect(0, "list RLO archive", "l", bidiArchive);
        CheckEscapedBidi(bidiList, "human list output");
        var bidiJson = Expect(0, "list RLO archive as JSON", "l", bidiArchive, "--json");
        using (var doc = Json(bidiJson))
        {
            Check(doc.RootElement.GetProperty("entries").EnumerateArray().Any(e =>
                    e.GetProperty("path").GetString()!.Contains('\u202E', StringComparison.Ordinal)),
                "--json must preserve raw path strings (documented exception to terminal escaping)");
        }

        var bidiTest = Expect(0, "test RLO archive", "t", bidiArchive);
        CheckEscapedBidi(bidiTest, "test status");
        var bidiOut = Path.Combine(bidiRoot, "out\u202Edir");
        var bidiExtract = Expect(0, "extract RLO archive", "x", bidiArchive, "-o", bidiOut);
        CheckEscapedBidi(bidiExtract, "extract status");
        Check(File.Exists(Path.Combine(bidiOut, "in\u202Eput.txt")), "extraction keeps the literal RLO file name");
        var bidiRename = Expect(0, "rename RLO archive entry", "rn", bidiArchive, "1", "renamed\u202Eentry.txt");
        CheckEscapedBidi(bidiRename, "rename status");
        var bidiDelete = Expect(0, "delete RLO archive entry", "d", bidiArchive, "1");
        CheckEscapedBidi(bidiDelete, "delete status");

        // Usage errors quote the offending untrusted path; they must be escaped as well.
        var bidiSelfEmbed = RunCli("a", bidiFirst, bidiFirst);
        Equal(2, bidiSelfEmbed.ExitCode, "output equal to input must be a usage error\n" + bidiSelfEmbed.Both);
        CheckEscapedBidi(bidiSelfEmbed, "usage error text");
        var bidiFailure = RunCli("l", Path.Combine(bidiRoot, "missing\u202Earchive.zip"));
        Equal(1, bidiFailure.ExitCode, "missing archive must be an operation failure\n" + bidiFailure.Both);
        Check(!bidiFailure.StandardError.Contains('\u202E'), "failure error text must not contain a raw RLO");

        // Diagnostics embed the application directory: run a private copy of the CLI from an RLO path.
        var bidiBin = Path.Combine(dir, "bin\u202Edir");
        var cliBin = Path.GetDirectoryName(_hzPath)!;
        foreach (var sourceFile in Directory.EnumerateFiles(cliBin, "*", SearchOption.AllDirectories))
        {
            var destinationFile = Path.Combine(bidiBin, Path.GetRelativePath(cliBin, sourceFile));
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);
            File.Copy(sourceFile, destinationFile, overwrite: true);
        }
        var bidiDiag = RunTool(Path.Combine(bidiBin, "hz.exe"), "diag");
        Equal(0, bidiDiag.ExitCode, "diag from an RLO install path must succeed\n" + bidiDiag.Both);
        CheckEscapedBidi(bidiDiag, "diagnostics output");
        Check(bidiDiag.StandardOutput.Contains("HelloZip diagnostics", StringComparison.Ordinal) &&
              bidiDiag.StandardOutput.Contains("abi=3", StringComparison.Ordinal),
            "diagnostics keeps its report content while escaping paths");

        // Combine status prints the output path.
        var bidiVolumeDir = Path.Combine(bidiRoot, "volumes\u202Ehere");
        var bidiVolumeSource = Path.Combine(bidiDir, "volume-source.bin");
        var bidiVolumeBytes = new byte[40_000];
        new Random(7).NextBytes(bidiVolumeBytes);
        File.WriteAllBytes(bidiVolumeSource, bidiVolumeBytes);
        var bidiVolumeCount = FileSplitter.Split(bidiVolumeSource, bidiVolumeDir, 16 * 1024);
        Check(bidiVolumeCount >= 2, "RLO combine fixture should produce multiple volumes");
        var bidiFirstVolume = Path.Combine(bidiVolumeDir, "volume-source.bin.001");
        var bidiCombined = Path.Combine(bidiRoot, "comb\u202Eined.bin");
        var bidiCombine = Expect(0, "combine volumes under RLO path", "combine", bidiFirstVolume, "-o", bidiCombined);
        CheckEscapedBidi(bidiCombine, "combine status");
        Equal(Sha256File(bidiVolumeSource), Sha256File(bidiCombined), "RLO-path combine content matches source");

        // 3) CLI extraction propagates Zone.Identifier to extracted files.
        var zoneSrc = Path.Combine(dir, "zone-payload.txt");
        WriteText(zoneSrc, "zone-data");
        var zoneZip = Path.Combine(dir, "zone.zip");
        Expect(0, "create zone archive", "a", zoneZip, zoneSrc);
        const string zoneText = "[ZoneTransfer]\r\nZoneId=3\r\n";
        File.WriteAllText(zoneZip + ":Zone.Identifier", zoneText, Encoding.ASCII);
        var zoneOut = Path.Combine(dir, "zone-out");
        Expect(0, "extract zone archive", "x", zoneZip, "-o", zoneOut);
        Equal(zoneText, File.ReadAllText(Path.Combine(zoneOut, "zone-payload.txt") + ":Zone.Identifier"),
            "CLI extraction must propagate Zone.Identifier");

        // 4) Overwriting an existing archive inside its own directory input is rejected for all formats.
        foreach (var ext in new[] { "7z", "zip", "tar" })
        {
            var input = Path.Combine(dir, "self-" + ext);
            Directory.CreateDirectory(input);
            WriteText(Path.Combine(input, "p.txt"), "payload");
            var output = Path.Combine(input, "bundle." + ext);
            Expect(0, $"create {ext} inside input", "a", output, input);
            var before = File.ReadAllBytes(output);
            var res = RunCli("a", output, input, "--overwrite");
            Equal(2, res.ExitCode, $"{ext} overwrite inside input dir must exit 2\n" + res.Both);
            Check(File.ReadAllBytes(output).SequenceEqual(before), $"{ext} archive must be unchanged after rejection");
        }

        // 5) Directory handle cache supports more than 1024 directories in one archive.
        var manyZip = Path.Combine(dir, "many-dirs.zip");
        using (var zip = ZipFile.Open(manyZip, ZipArchiveMode.Create))
        {
            for (var i = 0; i < 1300; i++)
                zip.CreateEntry($"d{i:0000}/");
        }
        var manyOut = Path.Combine(dir, "many-out");
        Expect(0, "extract 1300-directory archive", "x", manyZip, "-o", manyOut);
        Equal(1300, Directory.GetDirectories(manyOut).Length, "all 1300 directories extracted");
    }

    private static void PasswordInputSources()
    {
        var dir = PathOf("password-sources");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "secret.txt");
        WriteText(input, "password source payload");
        var archive = Path.Combine(dir, "secret-he.7z");
        const string right = "stdin-env-right-pw";
        const string wrong = "stdin-env-wrong-pw";
        Expect(0, "create encrypted 7z baseline", "a", archive, input, "-p", right, "--he");

        // --password-stdin reads exactly one line and strips the trailing CRLF/LF.
        foreach (var lineEnding in new[] { "\r\n", "\n", "" })
        {
            var stdin = RunCliWithInput(right + lineEnding, null, null, "t", archive, "--password-stdin");
            Equal(0, stdin.ExitCode, $"--password-stdin with line ending '{lineEnding.Replace("\r", "\\r").Replace("\n", "\\n")}' must succeed\n" + stdin.Both);
            Check(!stdin.Both.Contains(right, StringComparison.Ordinal), "password must never be echoed");
        }
        var stdinList = RunCliWithInput(right + "\r\n", null, null, "l", archive, "--password-stdin", "--json");
        using (var doc = Json(stdinList))
            Check(doc.RootElement.GetProperty("headersEncrypted").GetBoolean(), "stdin password should open encrypted headers");
        Check(!stdinList.Both.Contains(right, StringComparison.Ordinal), "password must never be echoed in JSON listing");
        var stdinExtract = Path.Combine(dir, "stdin-out");
        var extracted = RunCliWithInput(right + "\r\n", null, null, "x", archive, "-o", stdinExtract, "--password-stdin");
        Equal(0, extracted.ExitCode, "extract with --password-stdin\n" + extracted.Both);
        Equal("password source payload", ReadText(Path.Combine(stdinExtract, "secret.txt")), "stdin password extraction content");

        // HZ_PASSWORD environment variable works when no explicit option is given.
        var env = new Dictionary<string, string> { ["HZ_PASSWORD"] = right };
        var envTest = RunCliIn(null, env, "t", archive);
        Equal(0, envTest.ExitCode, "HZ_PASSWORD must authenticate\n" + envTest.Both);
        Check(!envTest.Both.Contains(right, StringComparison.Ordinal), "env password must never be echoed");
        var envExtract = Path.Combine(dir, "env-out");
        var envResult = RunCliIn(null, env, "x", archive, "-o", envExtract);
        Equal(0, envResult.ExitCode, "extract with HZ_PASSWORD\n" + envResult.Both);
        Equal("password source payload", ReadText(Path.Combine(envExtract, "secret.txt")), "env password extraction content");
        var envCreate = Path.Combine(dir, "env-created.zip");
        var envCreateResult = RunCliIn(null, env, "a", envCreate, input);
        Equal(0, envCreateResult.ExitCode, "create encrypted zip with HZ_PASSWORD\n" + envCreateResult.Both);
        Expect(0, "test env-created archive with -p", "t", envCreate, "-p", right);

        // Empty stdin / no stdin data is a usage error; an empty environment variable is ignored
        // and behaves like a missing password (exit 3 for an encrypted archive).
        Equal(2, RunCliWithInput("\n", null, null, "t", archive, "--password-stdin").ExitCode, "empty stdin line is a usage error");
        Equal(2, RunCliWithInput("", null, null, "t", archive, "--password-stdin").ExitCode, "closed stdin is a usage error");
        Equal(3, RunCliIn(null, new Dictionary<string, string> { ["HZ_PASSWORD"] = "" }, "t", archive).ExitCode,
            "empty HZ_PASSWORD must be treated as absent");

        // Wrong passwords via stdin / env exit 3 and are never echoed.
        var wrongStdin = RunCliWithInput(wrong + "\r\n", null, null, "t", archive, "--password-stdin");
        Equal(3, wrongStdin.ExitCode, "wrong stdin password must exit 3\n" + wrongStdin.Both);
        Check(!wrongStdin.Both.Contains(wrong, StringComparison.Ordinal), "wrong stdin password must never be echoed");
        var wrongEnv = RunCliIn(null, new Dictionary<string, string> { ["HZ_PASSWORD"] = wrong }, "t", archive);
        Equal(3, wrongEnv.ExitCode, "wrong env password must exit 3\n" + wrongEnv.Both);
        Check(!wrongEnv.Both.Contains(wrong, StringComparison.Ordinal), "wrong env password must never be echoed");

        // Priority: -p > --password-stdin > HZ_PASSWORD.
        var wrongEnvMap = new Dictionary<string, string> { ["HZ_PASSWORD"] = wrong };
        var pWins = RunCliWithInput(wrong + "\r\n", null, wrongEnvMap, "t", archive, "--password-stdin", "-p", right);
        Equal(0, pWins.ExitCode, "-p must take priority over --password-stdin and HZ_PASSWORD\n" + pWins.Both);
        Check(!pWins.Both.Contains(right, StringComparison.Ordinal) && !pWins.Both.Contains(wrong, StringComparison.Ordinal),
            "passwords must never be echoed");
        var stdinWins = RunCliWithInput(right + "\r\n", null, wrongEnvMap, "t", archive, "--password-stdin");
        Equal(0, stdinWins.ExitCode, "--password-stdin must take priority over HZ_PASSWORD\n" + stdinWins.Both);
        // Creating an archive with --password-stdin (all input options share the same password source).
        var created = Path.Combine(dir, "stdin-created.zip");
        var createdResult = RunCliWithInput(right + "\r\n", null, wrongEnvMap, "a", created, input, "--password-stdin");
        Equal(0, createdResult.ExitCode, "create encrypted archive with --password-stdin\n" + createdResult.Both);
        Check(!createdResult.Both.Contains(right, StringComparison.Ordinal), "creation password must never be echoed");
        Expect(0, "test archive created with stdin password", "t", created, "-p", right);

        // --help documents both new password sources.
        var help = Expect(0, "help", "--help");
        Check(help.StandardOutput.Contains("--password-stdin", StringComparison.Ordinal), "help must document --password-stdin");
        Check(help.StandardOutput.Contains("HZ_PASSWORD", StringComparison.Ordinal), "help must document HZ_PASSWORD");
    }

    private static void StdinPasswordUtf8AndBom()
    {
        var dir = PathOf("stdin-utf8");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "secret.txt");
        WriteText(input, "utf8 password payload");
        const string unicodePassword = "密码-🔐-Pässwörd-测试";
        const string wrongUnicode = "错误-🔐-密码";
        var archive = Path.Combine(dir, "unicode-he.7z");
        Expect(0, "create encrypted archive with a Unicode password", "a", archive, input, "-p", unicodePassword, "--he");

        var utf8Bytes = Encoding.UTF8.GetBytes(unicodePassword + "\r\n");
        var bomBytes = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes(unicodePassword + "\n"))
            .ToArray();
        foreach (var (label, payload) in new[]
                 {
                     ("UTF-8 stdin password", utf8Bytes),
                     ("UTF-8 BOM stdin password", bomBytes),
                 })
        {
            var tested = RunCliWithRawInput(payload, null, null, "t", archive, "--password-stdin");
            Equal(0, tested.ExitCode, $"{label} must authenticate\n" + tested.Both);
            Check(!tested.Both.Contains(unicodePassword, StringComparison.Ordinal), "Unicode password must never be echoed");
            var listed = RunCliWithRawInput(payload, null, null, "l", archive, "--password-stdin", "--json");
            using var doc = Json(listed);
            Check(doc.RootElement.GetProperty("headersEncrypted").GetBoolean(), $"{label} must open encrypted headers");
        }
        var extractedDir = Path.Combine(dir, "out");
        var extracted = RunCliWithRawInput(bomBytes, null, null, "x", archive, "-o", extractedDir, "--password-stdin");
        Equal(0, extracted.ExitCode, "extract with UTF-8 BOM stdin password\n" + extracted.Both);
        Equal("utf8 password payload", ReadText(Path.Combine(extractedDir, "secret.txt")), "extracted content with Unicode password");

        var created = Path.Combine(dir, "stdin-unicode.7z");
        var createdResult = RunCliWithRawInput(utf8Bytes, null, null, "a", created, input, "--password-stdin");
        Equal(0, createdResult.ExitCode, "create encrypted archive with UTF-8 stdin password\n" + createdResult.Both);
        Expect(0, "test archive created with UTF-8 stdin password", "t", created, "-p", unicodePassword);

        var wrong = RunCliWithRawInput(Encoding.UTF8.GetBytes(wrongUnicode + "\r\n"), null, null, "t", archive, "--password-stdin");
        Equal(3, wrong.ExitCode, "wrong Unicode stdin password must exit 3\n" + wrong.Both);
        Check(!wrong.Both.Contains(wrongUnicode, StringComparison.Ordinal), "wrong Unicode password must never be echoed");
    }

    private static void CancellationExitsWithCleanup()
    {
        var dir = PathOf("cancel");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "small.txt");
        WriteText(input, "cancel payload");
        var smallArchive = Path.Combine(dir, "small.7z");
        Expect(0, "create small archive for cancellation checks", "a", smallArchive, input, "-p", "cancel-pw");

        // Pre-existing trigger file: the deterministic test hook cancels through the same path
        // as Ctrl+C before the command starts, proving each long-running command receives the
        // shared token/control instead of CancellationToken.None / null.
        var preTrigger = Path.Combine(dir, "pre-cancel.trigger");
        File.WriteAllText(preTrigger, "cancel");
        var hookEnv = new Dictionary<string, string>
        {
            ["HELLOZIP_CLI_TEST_HOOKS"] = "1",
            ["HELLOZIP_CLI_TEST_CANCEL_TRIGGER_FILE"] = preTrigger,
        };
        var hashCancel = RunCliIn(null, hookEnv, "h", input);
        Equal(3, hashCancel.ExitCode, "cancelled hash must exit 3\n" + hashCancel.Both);
        Check(string.IsNullOrWhiteSpace(hashCancel.StandardOutput), "cancelled hash must not print a digest");
        Check(IsCancellationMessage(hashCancel.StandardError), "hash cancellation should print a cancellation message: " + hashCancel.StandardError);

        var testCancel = RunCliIn(null, hookEnv, "t", smallArchive, "-p", "cancel-pw");
        Equal(3, testCancel.ExitCode, "cancelled test must exit 3\n" + testCancel.Both);
        Check(IsCancellationMessage(testCancel.StandardError), "test cancellation should print a cancellation message: " + testCancel.StandardError);

        var extractOut = Path.Combine(dir, "pre-cancel-out");
        var extractCancel = RunCliIn(null, hookEnv, "x", smallArchive, "-p", "cancel-pw", "-o", extractOut);
        Equal(3, extractCancel.ExitCode, "cancelled extract must exit 3\n" + extractCancel.Both);
        if (Directory.Exists(extractOut))
            Check(!Directory.EnumerateFiles(extractOut, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(),
                "cancelled extract must not leave temporary output files");
        File.Delete(preTrigger);

        // Mid-operation cancellation: create the trigger file only after the compression engine
        // has created its .hz-tmp-* staging file, then verify a graceful exit 3 leaves neither a
        // published archive, staging temp files, nor an orphaned Worker process.
        var bigInput = Path.Combine(dir, "big.bin");
        var data = new byte[16 * 1024 * 1024];
        new Random(20261228).NextBytes(data);
        File.WriteAllBytes(bigInput, data);
        var outDir = Path.Combine(dir, "cancel-out");
        Directory.CreateDirectory(outDir);
        var output = Path.Combine(outDir, "cancel.7z");
        var trigger = Path.Combine(dir, "mid-cancel.trigger");
        var baselineWorkers = WorkerPids();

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
        info.Environment["HELLOZIP_CLI_TEST_HOOKS"] = "1";
        info.Environment["HELLOZIP_CLI_TEST_CANCEL_TRIGGER_FILE"] = trigger;
        foreach (var arg in new[] { "a", output, bigInput, "-m", "LZMA2", "-l", "9", "-t", "1" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.StandardInput.Close();

        var sawStaging = false;
        var deadline = Environment.TickCount64 + 60_000;
        while (Environment.TickCount64 < deadline && !process.HasExited)
        {
            if (Directory.EnumerateFiles(outDir, ".hz-tmp-*").Any())
            {
                sawStaging = true;
                break;
            }
            Thread.Sleep(10);
        }
        try
        {
            if (!process.HasExited && sawStaging)
                File.WriteAllText(trigger, "cancel");
            if (!process.WaitForExit(60_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("hz.exe did not exit after cancellation");
            }
            var outText = stdout.GetAwaiter().GetResult();
            var errText = stderr.GetAwaiter().GetResult();
            Check(sawStaging,
                $"expected to observe the .hz-tmp-* staging file before cancelling (exit {process.ExitCode})\nSTDERR:\n{errText}");
            Equal(3, process.ExitCode, $"cancelled compression must exit 3\nSTDOUT:\n{outText}\nSTDERR:\n{errText}");
            Check(IsCancellationMessage(errText), "cancelled compression should print a cancellation message: " + errText);
            Check(!File.Exists(output), "cancelled compression must not publish the target archive");
            Check(!Directory.EnumerateFiles(outDir, ".hz-tmp-*", SearchOption.AllDirectories).Any(),
                "cancelled compression must remove its staging temp file");
            Check(File.Exists(bigInput), "the source file must remain after a cancelled compression");
            AssertNoNewWorkers(baselineWorkers, "cancelled compression");
        }
        finally
        {
            try { if (File.Exists(trigger)) File.Delete(trigger); } catch { }
        }
    }

    private static void ExtractOverwriteFailureCancelAndRetry()
    {
        var dir = PathOf("extract-retry");
        Directory.CreateDirectory(dir);

        // Single-file, stored ZIP fixture created through the CLI itself.
        const string archiveText = "replacement payload from healthy ZIP";
        var payload = Path.Combine(dir, "payload.txt");
        WriteText(payload, archiveText);
        var healthyZip = Path.Combine(dir, "single.zip");
        Expect(0, "create single-file ZIP fixture", "a", healthyZip, payload, "-f", "zip", "-l", "0", "--lang", "en");
        Expect(0, "test healthy single-file ZIP fixture", "t", healthyZip, "--lang", "en");

        // Corrupt the stored data byte while keeping the central directory listable.
        var zipBytes = File.ReadAllBytes(healthyZip);
        Check(zipBytes.Length > 38 && zipBytes[0] == 0x50 && zipBytes[1] == 0x4B,
            "single-file ZIP fixture must have a local file header");
        var nameLength = BitConverter.ToUInt16(zipBytes, 26);
        var extraLength = BitConverter.ToUInt16(zipBytes, 28);
        var dataOffset = 30 + nameLength + extraLength;
        Check(dataOffset < zipBytes.Length, "single-file ZIP fixture must contain stored entry data");
        var corruptBytes = (byte[])zipBytes.Clone();
        corruptBytes[dataOffset] ^= 0x5A;
        var corruptZip = Path.Combine(dir, "single-corrupt.zip");
        File.WriteAllBytes(corruptZip, corruptBytes);
        using (var doc = Json(Expect(0, "corrupt single-file ZIP must still list", "l", corruptZip, "--json", "--lang", "en")))
        {
            Equal(1, doc.RootElement.GetProperty("count").GetInt32(), "corrupt single-file ZIP must list exactly one entry");
        }
        Equal(1, RunCli("t", corruptZip, "--lang", "en").ExitCode, "corrupt single-file ZIP must fail its verification test");

        // Existing target with different local content: every failing path must preserve its bytes.
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(outDir);
        var target = Path.Combine(outDir, "payload.txt");
        WriteText(target, "existing local content must survive");
        var originalHash = Sha256File(target);

        var corruptExtract = RunCli("x", corruptZip, "-o", outDir, "--overwrite", "--lang", "en");
        Equal(1, corruptExtract.ExitCode, "corrupt ZIP with --overwrite must exit 1\n" + corruptExtract.Both);
        Equal(originalHash, Sha256File(target), "corrupt ZIP with --overwrite must preserve the existing target hash");
        CheckExtractDirectoryClean(outDir, "payload.txt");

        // Pre-cancel: trigger exists before the command starts.
        var preTrigger = Path.Combine(dir, "pre-cancel-extract.trigger");
        File.WriteAllText(preTrigger, "cancel");
        var preCancelEnv = new Dictionary<string, string>
        {
            ["HELLOZIP_CLI_TEST_HOOKS"] = "1",
            ["HELLOZIP_CLI_TEST_CANCEL_TRIGGER_FILE"] = preTrigger,
        };
        try
        {
            var preCancel = RunCliIn(null, preCancelEnv, "x", healthyZip, "-o", outDir, "--overwrite", "--lang", "en");
            Equal(3, preCancel.ExitCode, "pre-cancelled extraction with --overwrite must exit 3\n" + preCancel.Both);
            Check(IsCancellationMessage(preCancel.StandardError), "pre-cancelled extraction must print a cancellation message: " + preCancel.StandardError);
            Equal(originalHash, Sha256File(target), "pre-cancelled extraction must preserve the existing target hash");
            CheckExtractDirectoryClean(outDir, "payload.txt");
        }
        finally
        {
            try { if (File.Exists(preTrigger)) File.Delete(preTrigger); } catch { }
        }

        // Mid-cancel: a larger single-file ZIP gives us a window to cancel while hz-ext-*.tmp exists.
        var bigInput = Path.Combine(dir, "big.bin");
        using (var bigStream = File.Create(bigInput))
            bigStream.SetLength(64L * 1024 * 1024);
        var bigZip = Path.Combine(dir, "big-single.zip");
        Expect(0, "create large single-file ZIP fixture", "a", bigZip, bigInput, "-f", "zip", "--lang", "en");
        var bigOutDir = Path.Combine(dir, "big-out");
        Directory.CreateDirectory(bigOutDir);
        var bigTarget = Path.Combine(bigOutDir, "big.bin");
        WriteText(bigTarget, "old local big target");
        var bigOriginalHash = Sha256File(bigTarget);
        var midTrigger = Path.Combine(dir, "mid-cancel-extract.trigger");
        var baselineWorkers = WorkerPids();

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
        info.Environment["HELLOZIP_CLI_TEST_HOOKS"] = "1";
        info.Environment["HELLOZIP_CLI_TEST_CANCEL_TRIGGER_FILE"] = midTrigger;
        foreach (var arg in new[] { "x", bigZip, "-o", bigOutDir, "--overwrite", "--allow-large", "--lang", "en" })
            info.ArgumentList.Add(arg);
        using (var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe."))
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.StandardInput.Close();
            var sawTemp = false;
            var deadline = Environment.TickCount64 + 60_000;
            while (Environment.TickCount64 < deadline && !process.HasExited)
            {
                if (Directory.EnumerateFiles(bigOutDir, "hz-ext-*.tmp", SearchOption.AllDirectories).Any())
                {
                    sawTemp = true;
                    break;
                }
                Thread.Sleep(2);
            }
            try
            {
                if (sawTemp)
                    File.WriteAllText(midTrigger, "cancel");
                if (!process.WaitForExit(60_000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("hz.exe did not exit after mid-extract cancellation");
                }
                var outText = stdout.GetAwaiter().GetResult();
                var errText = stderr.GetAwaiter().GetResult();
                Check(sawTemp, $"expected to observe hz-ext-*.tmp before cancelling mid-extract (exit {process.ExitCode})\nSTDERR:\n{errText}");
                Equal(3, process.ExitCode, $"mid-cancelled extraction with --overwrite must exit 3\nSTDOUT:\n{outText}\nSTDERR:\n{errText}");
                Check(IsCancellationMessage(errText), "mid-cancelled extraction must print a cancellation message: " + errText);
                Equal(bigOriginalHash, Sha256File(bigTarget), "mid-cancelled extraction must preserve the existing target hash");
                CheckExtractDirectoryClean(bigOutDir, "big.bin");
                AssertNoNewWorkers(baselineWorkers, "mid-cancelled overwrite extraction");
            }
            finally
            {
                try { if (File.Exists(midTrigger)) File.Delete(midTrigger); } catch { }
            }
        }

        // Healthy retry in the same output directories must succeed and overwrite the target.
        var retrySmall = RunCli("x", healthyZip, "-o", outDir, "--overwrite", "--lang", "en");
        Equal(0, retrySmall.ExitCode, "healthy retry in the same directory must exit 0\n" + retrySmall.Both);
        Equal(archiveText, ReadText(target), "healthy retry must replace the target with the archive content");
        CheckExtractDirectoryClean(outDir, "payload.txt");

        var retryBig = RunCli("x", bigZip, "-o", bigOutDir, "--overwrite", "--allow-large", "--lang", "en");
        Equal(0, retryBig.ExitCode, "healthy big retry in the same directory must exit 0\n" + retryBig.Both);
        Equal(Sha256File(bigInput), Sha256File(bigTarget), "healthy big retry must restore the archive payload bytes");
        CheckExtractDirectoryClean(bigOutDir, "big.bin");
    }

    private static void RealSplitVolumeMatrix()
    {
        var dir = PathOf("real-split-volumes");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "split-input.bin");
        var payload = new byte[192 * 1024];
        new Random(20261229).NextBytes(payload);
        File.WriteAllBytes(input, payload);
        var inputHash = Sha256File(input);

        foreach (var format in new[] { "7z", "zip" })
        {
            var volDir = Path.Combine(dir, "vol-" + format);
            Directory.CreateDirectory(volDir);
            var basePath = Path.Combine(volDir, "real-split." + format);
            Expect(0, $"create real {format} split volumes", "a", basePath, input, "-f", format, "-l", "0", "-v", "32k", "--lang", "en");
            Check(!File.Exists(basePath), $"{format}: split base archive must not exist");
            var volumes = Directory.EnumerateFiles(volDir, "real-split." + format + ".*")
                .Where(path => System.Text.RegularExpressions.Regex.IsMatch(path, @"real-split\." + format + @"\.\d{3}$"))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Check(volumes.Length >= 4, $"{format}: expected at least four split volumes, got {volumes.Length}");
            var firstVolume = volumes[0];

            // Complete set reopened from .001: test and extract must restore identical bytes.
            Expect(0, $"test complete {format} split set from .001", "t", firstVolume, "--lang", "en");
            var fullOut = Path.Combine(volDir, "full-out");
            Expect(0, $"extract complete {format} split set from .001", "x", firstVolume, "-o", fullOut, "--lang", "en");
            Equal(inputHash, Sha256File(Path.Combine(fullOut, "split-input.bin")), $"{format}: complete split set must restore identical bytes");
            CheckExtractDirectoryClean(fullOut, "split-input.bin");

            var cases = new (string Kind, Action<string> Prepare)[]
            {
                ("missing-middle", caseDir => File.Delete(Path.Combine(caseDir, Path.GetFileName(volumes[1])))),
                ("missing-tail", caseDir => File.Delete(Path.Combine(caseDir, Path.GetFileName(volumes[^1])))),
                ("empty-middle", caseDir => File.WriteAllBytes(Path.Combine(caseDir, Path.GetFileName(volumes[1])), Array.Empty<byte>())),
                ("same-length-corrupt", caseDir =>
                {
                    var target = Path.Combine(caseDir, Path.GetFileName(volumes[1]));
                    var bytes = File.ReadAllBytes(target);
                    bytes[bytes.Length / 2] ^= 0xFF;
                    File.WriteAllBytes(target, bytes);
                }),
            };
            foreach (var (kind, prepare) in cases)
            {
                var caseDir = Path.Combine(volDir, kind);
                Directory.CreateDirectory(caseDir);
                foreach (var volume in volumes)
                    File.Copy(volume, Path.Combine(caseDir, Path.GetFileName(volume)));
                prepare(caseDir);
                var caseFirst = Path.Combine(caseDir, Path.GetFileName(volumes[0]));

                var testResult = RunCli("t", caseFirst, "--lang", "en");
                Equal(1, testResult.ExitCode, $"{format} {kind}: t from .001 must exit 1\n" + testResult.Both);
                Check(!LooksLikePasswordFailure(testResult.Both), $"{format} {kind}: t must not report a password failure\n" + testResult.Both);

                var outDir = Path.Combine(caseDir, "fresh-out");
                var extractResult = RunCli("x", caseFirst, "-o", outDir, "--lang", "en");
                Equal(1, extractResult.ExitCode, $"{format} {kind}: x from .001 must exit 1\n" + extractResult.Both);
                Check(!LooksLikePasswordFailure(extractResult.Both), $"{format} {kind}: x must not report a password failure\n" + extractResult.Both);
                Check(!Directory.Exists(outDir) || !Directory.EnumerateFileSystemEntries(outDir).Any(),
                    $"{format} {kind}: failed extraction must leave zero files in the fresh target");
                foreach (var pattern in new[] { ".hz-tmp-*", ".hz-lock-*", ".hz-vol-*", "hz-ext-*.tmp" })
                {
                    Check(!Directory.EnumerateFiles(caseDir, pattern, SearchOption.AllDirectories).Any(),
                        $"{format} {kind}: staging residue '{pattern}' must be absent");
                }
            }
        }
    }

    private static bool LooksLikePasswordFailure(string text)
        => text.Contains("password", StringComparison.OrdinalIgnoreCase) ||
           text.Contains("密码", StringComparison.Ordinal);

    private static void CheckExtractDirectoryClean(string directory, params string[] expectedFiles)
    {
        var actual = Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var expected = expectedFiles.OrderBy(path => path, StringComparer.Ordinal).ToArray();
        Equal(string.Join("|", expected), string.Join("|", actual),
            "extraction directory must contain only expected files and no temp residue: " + directory);
        Check(!Directory.EnumerateFiles(directory, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(),
            "extraction directory must not retain hz-ext-*.tmp staging files: " + directory);
    }

    private static bool IsCancellationMessage(string text)
        => text.Contains("取消", StringComparison.Ordinal) ||
           text.Contains("cancelled", StringComparison.OrdinalIgnoreCase);

    private static void LanguageSelection()
    {
        var defaultHelp = Expect(0, "default help", "--help");
        Check(defaultHelp.StandardOutput.Contains("用法:", StringComparison.Ordinal), "default CLI language must stay Chinese");
        Check(!defaultHelp.StandardOutput.Contains("Usage:", StringComparison.Ordinal), "default help must not switch to English");
        Check(defaultHelp.StandardOutput.Contains("缺少密码、密码错误或取消", StringComparison.Ordinal),
            "Chinese help exit code 3 must mention missing password, wrong password or cancellation");

        var englishHelp = Expect(0, "english help", "--help", "--lang", "en");
        Check(englishHelp.StandardOutput.Contains("Usage:", StringComparison.Ordinal), "--lang en help must be English");
        Check(englishHelp.StandardOutput.Contains("Exit codes:", StringComparison.Ordinal), "--lang en help must document exit codes");
        Check(englishHelp.StandardOutput.Contains("missing or wrong password, or cancelled", StringComparison.Ordinal),
            "English help exit code 3 must mention missing password, wrong password or cancellation");
        var englishSubHelp = Expect(0, "english subcommand help", "l", "--help", "--lang", "en");
        Check(englishSubHelp.StandardOutput.Contains("Usage:", StringComparison.Ordinal), "subcommand help must honour --lang en");
        var equalsForm = Expect(0, "english help via --lang=en", "--lang=en", "--help");
        Check(equalsForm.StandardOutput.Contains("Usage:", StringComparison.Ordinal), "--lang=en must be accepted");

        var englishFormats = Expect(0, "english formats", "--lang", "en", "formats");
        Check(englishFormats.StandardOutput.Contains("Dual-engine capabilities: 65 formats / 30 codecs", StringComparison.Ordinal),
            "--lang en formats must localize capability summary: " + englishFormats.StandardOutput);
        Check(!englishFormats.StandardOutput.Contains("双引擎能力", StringComparison.Ordinal), "English output must not contain Chinese summary");
        var chineseFormats = Expect(0, "chinese formats", "formats");
        Check(chineseFormats.StandardOutput.Contains("双引擎能力: 65 种格式 / 30 种编解码器", StringComparison.Ordinal),
            "default formats output must remain Chinese");
        Expect(0, "english formats json", "--lang", "en", "formats", "--json");

        var englishUsage = RunCli("--lang", "en", "l");
        Equal(2, englishUsage.ExitCode, "missing positional with --lang en exits 2");
        Check(englishUsage.StandardError.Contains("Incorrect number of arguments", StringComparison.Ordinal),
            "usage error must be English: " + englishUsage.StandardError);
        Check(englishUsage.StandardError.Contains("Run 'hz --help' for usage.", StringComparison.Ordinal),
            "usage hint must be English: " + englishUsage.StandardError);
        var chineseUsage = RunCli("l");
        Equal(2, chineseUsage.ExitCode, "missing positional without --lang exits 2");
        Check(chineseUsage.StandardError.Contains("参数数量不正确", StringComparison.Ordinal), "default usage error must stay Chinese");
        Check(chineseUsage.StandardError.Contains("使用 'hz --help' 查看用法。", StringComparison.Ordinal), "default usage hint must stay Chinese");

        var englishUnknown = RunCli("--lang", "en", "nope");
        Equal(2, englishUnknown.ExitCode, "unknown subcommand exits 2");
        Check(englishUnknown.StandardError.Contains("Unknown subcommand 'nope'.", StringComparison.Ordinal),
            "unknown subcommand must be English: " + englishUnknown.StandardError);
        var englishUnknownOption = RunCli("--lang", "en", "l", PathOf("missing.7z"), "--bogus");
        Equal(2, englishUnknownOption.ExitCode, "unknown option exits 2");
        Check(englishUnknownOption.StandardError.Contains("Unknown option '--bogus'.", StringComparison.Ordinal),
            "unknown option must be English: " + englishUnknownOption.StandardError);
        var englishExtractConflict = RunCli("--lang", "en", "x", PathOf("missing.zip"), "--skip", "--overwrite");
        Equal(2, englishExtractConflict.ExitCode, "conflicting extract policies exit 2");
        Check(englishExtractConflict.StandardError.Contains("Only one of --overwrite, --skip, or --rename", StringComparison.Ordinal),
            "extract policy error must be English: " + englishExtractConflict.StandardError);
        var englishAddUsage = RunCli("--lang", "en", "a");
        Equal(2, englishAddUsage.ExitCode, "a without inputs exits 2");
        Check(englishAddUsage.StandardError.Contains("a requires an output path and at least one input path", StringComparison.Ordinal),
            "add usage error must be English: " + englishAddUsage.StandardError);

        // Exit codes stay identical across languages for the same failure.
        var zhMissing = RunCli("l", PathOf("does-not-exist.zip"));
        var enMissing = RunCli("--lang", "en", "l", PathOf("does-not-exist.zip"));
        Equal(zhMissing.ExitCode, enMissing.ExitCode, "exit code must not depend on --lang");
        Equal(1, enMissing.ExitCode, "missing archive still exits 1");
        Check(enMissing.StandardError.StartsWith("hz: ", StringComparison.Ordinal), "errors keep the hz: prefix");

        // JSON listing is language-independent and --lang works after the subcommand too.
        var input = PathOf("lang-sample.txt");
        WriteText(input, "lang sample");
        var archive = PathOf("lang-sample.zip");
        Expect(0, "create lang sample", "a", archive, input);
        using (var json = Json(Expect(0, "json listing with --lang en", "l", archive, "--json", "--lang", "en")))
            Equal("zip", json.RootElement.GetProperty("format").GetString(), "JSON listing unaffected by --lang");

        // A password value that literally spells --lang must not be eaten as a language option.
        var dashed = PathOf("dash-lang.zip");
        const string dashedPassword = "--lang";
        Expect(0, "create archive with password named --lang", "a", dashed, input, "-p", dashedPassword);
        Expect(0, "test archive with password named --lang", "t", dashed, "-p", dashedPassword);

        var invalid = RunCli("--lang", "fr", "formats");
        Equal(2, invalid.ExitCode, "unsupported language must be a usage error");
        Check(invalid.StandardError.Contains("不支持的语言", StringComparison.Ordinal), "invalid language error uses default language: " + invalid.StandardError);
        Equal(2, RunCli("--lang").ExitCode, "--lang without a value is a usage error");
    }

    private static void DiagnosticsOutput()
    {
        var expectedVersion = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.8.1";
        var verbose = Expect(0, "--version --verbose", "--version", "--verbose");
        Check(verbose.StandardOutput.StartsWith("hz " + expectedVersion, StringComparison.Ordinal),
            "verbose version output starts with the version line");
        Check(verbose.StandardOutput.Contains("HelloZip diagnostics", StringComparison.Ordinal), "verbose output includes diagnostics header");
        Check(verbose.StandardOutput.Contains("abi=3", StringComparison.Ordinal), "verbose output includes ABI");
        Check(verbose.StandardOutput.Contains("backend_zs_sha256_pinned=(self-built)", StringComparison.Ordinal),
            "staged codecs plugin is reported as self-built: " + verbose.StandardOutput);
        Check(verbose.StandardOutput.Contains("backend_official_pin_match=yes", StringComparison.Ordinal),
            "staged official backend matches its pin");
        Check(verbose.StandardOutput.Contains("HelloZip.Codecs.dll", StringComparison.Ordinal),
            "diagnostics includes the HelloZip.Codecs.dll path");
        Check(verbose.StandardOutput.Contains("500db9eb17f3c21b729ba41dd02ecfe1823da05028c7e4ba129084cc74cc364e", StringComparison.Ordinal),
            "diagnostics includes the official SHA-256");
        Check(!verbose.StandardError.Contains("Unhandled", StringComparison.OrdinalIgnoreCase), "diagnostics must not fail");

        var diag = Expect(0, "diag", "diag");
        Check(diag.StandardOutput.Contains("HelloZip diagnostics", StringComparison.Ordinal), "diag command prints diagnostics");
        Check(diag.StandardOutput.Contains("version=" + expectedVersion, StringComparison.Ordinal), "diag includes version");
        var diagEnglish = Expect(0, "diag with --lang en", "diag", "--lang", "en");
        Check(diagEnglish.StandardOutput.Contains("HelloZip diagnostics", StringComparison.Ordinal), "diag works with --lang en");
        Expect(2, "diag rejects positionals", "diag", "extra");

        var help = Expect(0, "help mentions diag", "--help");
        Check(help.StandardOutput.Contains("hz diag", StringComparison.Ordinal), "help documents the diag command");
    }

    private static void CancellationReadOnlyAndStdinWait()
    {
        var dir = PathOf("cancel-readonly");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "payload.txt");
        WriteText(input, "cancel read-only payload");
        var archive = Path.Combine(dir, "cancel-readonly.zip");
        Expect(0, "create archive for read-only cancellation", "a", archive, input);

        var preTrigger = Path.Combine(dir, "pre-cancel-readonly.trigger");
        File.WriteAllText(preTrigger, "cancel");
        var hookEnv = new Dictionary<string, string>
        {
            ["HELLOZIP_CLI_TEST_HOOKS"] = "1",
            ["HELLOZIP_CLI_TEST_CANCEL_TRIGGER_FILE"] = preTrigger,
        };
        foreach (var (label, args) in new (string Label, string[] Args)[]
                 {
                     ("l", new[] { "l", archive }),
                     ("formats", new[] { "formats" }),
                     ("diag", new[] { "diag" }),
                 })
        {
            var result = RunCliIn(null, hookEnv, args);
            Equal(3, result.ExitCode, $"cancelled read-only {label} must exit 3\n" + result.Both);
            Check(IsCancellationMessage(result.StandardError),
                $"cancelled {label} should print a cancellation message: " + result.StandardError);
        }
        File.Delete(preTrigger);

        // Mid-wait cancellation: keep stdin open (no password line) and trigger the same
        // cancellation path once the process is blocked in --password-stdin.
        var trigger = Path.Combine(dir, "stdin-wait.trigger");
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
        info.Environment["HELLOZIP_CLI_TEST_HOOKS"] = "1";
        info.Environment["HELLOZIP_CLI_TEST_CANCEL_TRIGGER_FILE"] = trigger;
        foreach (var arg in new[] { "l", archive, "--password-stdin" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            Thread.Sleep(300);
            Check(!process.HasExited, "hz l --password-stdin should be waiting for stdin before cancellation");
            File.WriteAllText(trigger, "cancel");
            if (!process.WaitForExit(15_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("hz l --password-stdin did not exit after cancellation while waiting for input");
            }
            var outText = stdout.GetAwaiter().GetResult();
            var errText = stderr.GetAwaiter().GetResult();
            Equal(3, process.ExitCode, $"cancelled password stdin wait must exit 3\nSTDOUT:\n{outText}\nSTDERR:\n{errText}");
            Check(IsCancellationMessage(errText),
                "stdin-wait cancellation should print a cancellation message: " + errText);
            Check(string.IsNullOrWhiteSpace(outText), "cancelled password stdin wait must not print archive entries");
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            try { if (File.Exists(trigger)) File.Delete(trigger); } catch { }
        }
    }

    private static void PositionalAndRenamePathExitCodes()
    {
        var dir = PathOf("path-exit-codes");
        Directory.CreateDirectory(dir);
        var alpha = Path.Combine(dir, "alpha.txt");
        var beta = Path.Combine(dir, "beta.txt");
        WriteText(alpha, "alpha");
        WriteText(beta, "beta");
        var archive = Path.Combine(dir, "paths.zip");
        Expect(0, "create archive for path exit-code checks", "a", archive, alpha, beta);

        uint IndexOf(string name)
        {
            using var doc = Json(Expect(0, "list archive for index lookup", "l", archive, "--json"));
            foreach (var entry in doc.RootElement.GetProperty("entries").EnumerateArray())
            {
                if (string.Equals(entry.GetProperty("path").GetString(), name, StringComparison.OrdinalIgnoreCase))
                    return entry.GetProperty("index").GetUInt32();
            }
            throw new Exception($"entry '{name}' was not found in {archive}");
        }

        var usageCases = new (string Description, CliResult Result)[]
        {
            ("l empty archive path", RunCli("l", "")),
            ("t whitespace archive path", RunCli("t", "   ")),
            ("x empty archive path", RunCli("x", "")),
            ("h empty file path", RunCli("h", "")),
            ("a empty input path", RunCli("a", Path.Combine(dir, "out-empty-input.zip"), "")),
            ("a whitespace output path", RunCli("a", "   ", alpha)),
            ("rn whitespace archive path", RunCli("rn", "   ", "0", "x.txt")),
        };
        foreach (var (description, result) in usageCases)
        {
            Equal(2, result.ExitCode, $"{description} must be a usage error (exit 2)\n" + result.Both);
            Check(!result.StandardError.Contains("Value cannot be", StringComparison.OrdinalIgnoreCase),
                $"{description} must not leak a raw .NET argument exception: " + result.StandardError);
        }
        var zhEmpty = RunCli("l", "");
        Check(zhEmpty.StandardError.Contains("不能为空", StringComparison.Ordinal),
            "Chinese blank positional error should be localized: " + zhEmpty.StandardError);
        var enEmpty = RunCli("--lang", "en", "h", "");
        Equal(2, enEmpty.ExitCode, "English blank hash path must exit 2");
        Check(enEmpty.StandardError.Contains("must not be empty", StringComparison.OrdinalIgnoreCase),
            "English blank positional error should be localized: " + enEmpty.StandardError);

        var alphaIndex = IndexOf("alpha.txt");
        var archiveHash = Sha256File(archive);
        foreach (var invalidPath in new[]
                 {
                     "../escape.txt", "/absolute.txt", "a:b.txt", "CON", "trail.", "wild*card", "a//b", "sub\\..\\x", ".", "..",
                 })
        {
            var result = RunCli("rn", archive, alphaIndex.ToString(), invalidPath);
            Equal(2, result.ExitCode,
                $"rn invalid target syntax '{invalidPath}' must be a usage error (exit 2)\n" + result.Both);
            Check(result.StandardError.Contains("不合法", StringComparison.Ordinal) ||
                  result.StandardError.Contains("invalid", StringComparison.OrdinalIgnoreCase),
                $"rn syntax error should be localized and specific: {result.StandardError}");
        }
        Equal(archiveHash, Sha256File(archive), "syntax-rejected renames must leave the archive unchanged");

        var conflict = RunCli("rn", archive, alphaIndex.ToString(), "beta.txt");
        Equal(1, conflict.ExitCode, "renaming onto an existing entry is an engine conflict (exit 1)\n" + conflict.Both);
        Equal(archiveHash, Sha256File(archive), "engine-conflict rename must leave the archive unchanged");
    }

    private static void LanguageAndPrePasswordValidation()
    {
        var dir = PathOf("lang-v-prevalidation");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "input.txt");
        WriteText(input, "pre-password validation payload");

        var versionEnglish = Expect(0, "-v --lang en", "-v", "--lang", "en");
        Check(versionEnglish.StandardOutput.StartsWith("hz ", StringComparison.Ordinal),
            "-v --lang en must print the version: " + versionEnglish.StandardOutput);
        Expect(0, "-v --lang=zh", "-v", "--lang=zh");
        Expect(0, "--version --lang en", "--version", "--lang", "en");
        Expect(0, "--lang en -v", "--lang", "en", "-v");

        // In the a subcommand -v still consumes its volume value.
        var volumeOut = Path.Combine(dir, "volume.zip");
        var volumeCreate = RunCli("a", volumeOut, input, "-v", "16k", "--lang", "en");
        Equal(0, volumeCreate.ExitCode, "-v <volume> in the a subcommand must still consume its value\n" + volumeCreate.Both);
        Check(Directory.EnumerateFiles(dir, "volume.zip*").Any(), "volume split output should exist");

        // Every pure-argument validation must run before --password-stdin reads stdin:
        // the child keeps stdin open, so any validation that still waited for a password
        // line would hit the timeout instead of exiting 2 immediately.
        var missingArchive = Path.Combine(dir, "missing.zip");
        var prePasswordCases = new (string Description, string[] Args)[]
        {
            ("x empty output dir", new[] { "x", missingArchive, "-o", "", "--password-stdin" }),
            ("x whitespace output dir", new[] { "x", missingArchive, "-o", "   ", "--password-stdin" }),
            ("x conflicting overwrite policies", new[] { "x", missingArchive, "--overwrite", "--skip", "--password-stdin" }),
            ("x quiet+progress", new[] { "x", missingArchive, "--quiet", "--progress", "--password-stdin" }),
            ("x blank archive path", new[] { "x", "", "--password-stdin" }),
            ("a append+overwrite", new[] { "a", Path.Combine(dir, "out.zip"), input, "--append", "--overwrite", "--password-stdin" }),
            ("a --he on non-7z", new[] { "a", Path.Combine(dir, "out.tar"), input, "--he", "--password-stdin" }),
            ("a stream append", new[] { "a", Path.Combine(dir, "out.zst"), input, "--append", "--password-stdin" }),
            ("a volume with append", new[] { "a", Path.Combine(dir, "out2.zip"), input, "-v", "16k", "--append", "--password-stdin" }),
            ("a blank input path", new[] { "a", Path.Combine(dir, "out3.zip"), "", "--password-stdin" }),
            ("a files-from directory", new[] { "a", Path.Combine(dir, "out4.zip"), "--files-from", dir, "--password-stdin" }),
        };
        foreach (var (description, args) in prePasswordCases)
        {
            var result = RunCliWithOpenStdin(TimeSpan.FromSeconds(15), null, args);
            Equal(2, result.ExitCode,
                $"{description} with --password-stdin must exit 2 without waiting for stdin\n" + result.Both);
        }
    }

    private static void JsonSchemaAndFilesFrom()
    {
        var dir = PathOf("json-files-from");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "sample.txt");
        WriteText(input, "schema payload");
        var archive = Path.Combine(dir, "schema.zip");
        Expect(0, "create archive for json schema check", "a", archive, input);
        var listJson = Expect(0, "list json schema", "l", archive, "--json");
        Check(!listJson.StandardOutput.Contains("extensionList", StringComparison.Ordinal),
            "l --json must not gain the formats-only extensionList field");
        using (var doc = Json(listJson))
        {
            var root = doc.RootElement;
            Equal(1, root.GetProperty("schemaVersion").GetInt32(), "l --json must expose schemaVersion=1");
            Check(root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(
                    new[] { "schemaVersion", "path", "format", "backend", "headersEncrypted", "count", "entries" }
                        .OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal),
                "l --json top-level field set must stay unchanged");
            Equal("zip", root.GetProperty("format").GetString(), "l --json keeps existing fields");
            Equal(JsonValueKind.String, root.GetProperty("path").ValueKind, "l --json keeps path as a string");
            Equal(JsonValueKind.String, root.GetProperty("format").ValueKind, "l --json keeps format as a string");
            Equal(JsonValueKind.String, root.GetProperty("backend").ValueKind, "l --json keeps backend as a string");
            Equal(JsonValueKind.False, root.GetProperty("headersEncrypted").ValueKind, "l --json keeps headersEncrypted as a boolean");
            Equal(JsonValueKind.Number, root.GetProperty("count").ValueKind, "l --json keeps count as a number");
            var entry = root.GetProperty("entries").EnumerateArray().First(e => !e.GetProperty("isDirectory").GetBoolean());
            Check(entry.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(
                    new[]
                    {
                        "index", "path", "isDirectory", "isEncrypted", "size", "packedSize", "attributes",
                        "crc32", "crcDefined", "mtimeUtcFileTime", "mtimeUtc",
                    }.OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal),
                "l --json entry field set must stay unchanged");
            Equal(JsonValueKind.Number, entry.GetProperty("index").ValueKind, "entries[].index stays a number");
            Equal(JsonValueKind.String, entry.GetProperty("path").ValueKind, "entries[].path stays a string");
            Equal(JsonValueKind.False, entry.GetProperty("isDirectory").ValueKind, "entries[].isDirectory stays a boolean");
            Check(entry.GetProperty("isEncrypted").ValueKind is JsonValueKind.True or JsonValueKind.False,
                "entries[].isEncrypted stays a boolean");
            Equal(JsonValueKind.Number, entry.GetProperty("size").ValueKind, "entries[].size stays a number");
            Equal(JsonValueKind.Number, entry.GetProperty("packedSize").ValueKind, "entries[].packedSize stays a number");
            Equal(JsonValueKind.Number, entry.GetProperty("attributes").ValueKind, "entries[].attributes stays a number");
            Equal(JsonValueKind.Number, entry.GetProperty("crc32").ValueKind, "entries[].crc32 stays a number");
            Check(entry.GetProperty("crcDefined").ValueKind is JsonValueKind.True or JsonValueKind.False,
                "entries[].crcDefined stays a boolean");
            Equal(JsonValueKind.Number, entry.GetProperty("mtimeUtcFileTime").ValueKind, "entries[].mtimeUtcFileTime stays a number");
            var fileTime = entry.GetProperty("mtimeUtcFileTime").GetInt64();
            var iso = entry.GetProperty("mtimeUtc").GetString() ?? string.Empty;
            Check(iso.EndsWith('Z'), "mtimeUtc must be an ISO-8601 UTC string: " + iso);
            var parsed = DateTimeOffset.Parse(
                iso,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind);
            Equal(TimeSpan.Zero, parsed.Offset, "mtimeUtc offset must be UTC");
            Equal(DateTime.FromFileTimeUtc(fileTime), parsed.UtcDateTime, "mtimeUtc matches mtimeUtcFileTime");
        }

        var fromDir = Path.Combine(dir, "list-inputs");
        Directory.CreateDirectory(fromDir);
        var p1 = Path.Combine(fromDir, "first.txt");
        var p2 = Path.Combine(fromDir, "第二 个.txt");
        var p3 = Path.Combine(fromDir, "第三.txt");
        WriteText(p1, "one");
        WriteText(p2, "two");
        WriteText(p3, "three");
        var list = Path.Combine(dir, "inputs list.txt");
        var listText = "# comment line\r\n\r\n" + p1 + "\r\n" + p2 + "\n# another comment\r\n" + p3 + "\n";
        File.WriteAllBytes(list, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(listText)).ToArray());
        var listArchive = Path.Combine(dir, "from-list.zip");
        var listCreate = RunCli("a", listArchive, "--files-from", list);
        Equal(0, listCreate.ExitCode, "a --files-from with only the output positional must succeed\n" + listCreate.Both);
        Check(File.Exists(list), "CLI user --files-from list is retained after successful compression");
        using (var doc = Json(Expect(0, "list files-from archive", "l", listArchive, "--json")))
        {
            Equal(3, doc.RootElement.GetProperty("count").GetInt32(), "all three listed inputs are archived");
            var paths = doc.RootElement.GetProperty("entries").EnumerateArray()
                .Select(e => e.GetProperty("path").GetString() ?? string.Empty).ToList();
            Check(paths.Any(p => p.EndsWith("first.txt", StringComparison.Ordinal)), "first listed input is in the archive");
            Check(paths.Any(p => p.EndsWith("第二 个.txt", StringComparison.Ordinal)), "Unicode listed input is in the archive");
            Check(paths.Any(p => p.EndsWith("第三.txt", StringComparison.Ordinal)), "third listed input is in the archive");
        }

        // Positional inputs and --files-from entries are combined.
        var oneEntryList = Path.Combine(dir, "one-entry.lst");
        File.WriteAllText(oneEntryList, p2 + "\n", new UTF8Encoding(false));
        var mixedArchive = Path.Combine(dir, "mixed.zip");
        Expect(0, "a mixes positional inputs and --files-from", "a", mixedArchive, p1, "--files-from", oneEntryList);
        using (var doc = Json(Expect(0, "list mixed archive", "l", mixedArchive, "--json")))
        {
            Equal(2, doc.RootElement.GetProperty("count").GetInt32(), "positional and listed inputs are combined");
            var mixedPaths = doc.RootElement.GetProperty("entries").EnumerateArray()
                .Select(e => e.GetProperty("path").GetString() ?? string.Empty).ToList();
            Check(mixedPaths[0].EndsWith("first.txt", StringComparison.Ordinal),
                "positional input comes before --files-from entries: " + mixedPaths[0]);
            Check(mixedPaths[1].EndsWith("第二 个.txt", StringComparison.Ordinal),
                "--files-from entry follows positional input in order: " + mixedPaths[1]);
        }
        Check(File.Exists(oneEntryList), "CLI --files-from list is retained after mixed input compression");

        // A list whose command-line equivalent would exceed 32K characters still works.
        var largeInputDir = Path.Combine(dir, "large");
        Directory.CreateDirectory(largeInputDir);
        var largeList = new List<string>(300);
        var pad = new string('n', 80);
        for (var i = 0; i < 300; i++)
        {
            var path = Path.Combine(largeInputDir, pad + i.ToString("D3") + ".txt");
            WriteText(path, "x");
            largeList.Add(path);
        }
        var largeListFile = Path.Combine(dir, "large.lst");
        File.WriteAllLines(largeListFile, largeList, new UTF8Encoding(false));
        var commandLineEquivalent = largeList.Sum(p => p.Length + 3);
        Check(commandLineEquivalent > 32767,
            $"large --files-from list should exceed the Windows command-line limit (sum={commandLineEquivalent})");
        var largeArchive = Path.Combine(dir, "large.zip");
        var largeResult = RunCli("a", largeArchive, "--files-from", largeListFile);
        Equal(0, largeResult.ExitCode, "files-from list exceeding the command-line limit must succeed\n" + largeResult.Both);
        using (var doc = Json(Expect(0, "list large files-from archive", "l", largeArchive, "--json")))
            Equal(300, doc.RootElement.GetProperty("count").GetInt32(), "large files-from archive contains all 300 files");

        var outputNever = Path.Combine(dir, "never.zip");
        var emptyList = Path.Combine(dir, "empty.lst");
        File.WriteAllText(emptyList, "# only comments\r\n\r\n", new UTF8Encoding(false));
        var emptyResult = RunCli("a", outputNever, "--files-from", emptyList);
        Equal(2, emptyResult.ExitCode, "comment/blank-only list is an empty-list usage error\n" + emptyResult.Both);

        var invalidUtf8 = Path.Combine(dir, "bad-utf8.lst");
        File.WriteAllBytes(invalidUtf8, new byte[] { 0x41, 0xFF, 0x42, 0x0A });
        Equal(2, RunCli("a", outputNever, "--files-from", invalidUtf8).ExitCode, "invalid UTF-8 list exits 2");
        Check(File.Exists(invalidUtf8), "CLI user --files-from list is retained after invalid UTF-8 error");
        Equal(2, RunCli("a", outputNever, "--files-from", Path.Combine(dir, "missing.lst")).ExitCode,
            "missing --files-from file exits 2");
        Equal(2, RunCli("a", outputNever, "--files-from", dir).ExitCode, "directory as --files-from exits 2");

        // Strict UTF-8 only: UTF-16/32 files must not be auto-detected through their BOM.
        var bomCases = new (string Label, byte[] Bytes)[]
        {
            ("utf16le", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(p1 + "\n")).ToArray()),
            ("utf16be", Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(p1 + "\n")).ToArray()),
            ("utf32le", new UTF32Encoding(false, true).GetPreamble().Concat(new UTF32Encoding(false, false).GetBytes(p1 + "\n")).ToArray()),
            ("utf32be", new UTF32Encoding(true, true).GetPreamble().Concat(new UTF32Encoding(true, false).GetBytes(p1 + "\n")).ToArray()),
        };
        foreach (var (label, bytes) in bomCases)
        {
            var bomList = Path.Combine(dir, "bom-" + label + ".lst");
            var bomArchive = Path.Combine(dir, "bom-" + label + ".zip");
            File.WriteAllBytes(bomList, bytes);
            var bomResult = RunCli("a", bomArchive, "--files-from", bomList);
            Equal(2, bomResult.ExitCode, $"{label} BOM list must be rejected as non-UTF-8 (exit 2)\n" + bomResult.Both);
            Check(bomResult.StandardError.Contains("UTF-8", StringComparison.Ordinal),
                $"{label} BOM rejection should mention UTF-8: " + bomResult.StandardError);
            Check(!File.Exists(bomArchive), $"{label} BOM list must not create an archive");
        }

        // BOM-less list whose path contains spaces is kept verbatim.
        var spaceInput = Path.Combine(fromDir, "space name 文件.txt");
        WriteText(spaceInput, "spaces payload");
        var spaceList = Path.Combine(dir, "space-no-bom.lst");
        File.WriteAllText(spaceList, spaceInput + "\r\n", new UTF8Encoding(false));
        var spaceArchive = Path.Combine(dir, "space-list.zip");
        var spaceCreate = RunCli("a", spaceArchive, "--files-from", spaceList);
        Equal(0, spaceCreate.ExitCode, "BOM-less list with a spaced path must succeed\n" + spaceCreate.Both);
        using (var doc = Json(Expect(0, "list spaced path archive", "l", spaceArchive, "--json")))
        {
            Equal(1, doc.RootElement.GetProperty("count").GetInt32(), "spaced path list archives its single input");
            var listedPath = doc.RootElement.GetProperty("entries")[0].GetProperty("path").GetString() ?? string.Empty;
            Check(listedPath.EndsWith("space name 文件.txt", StringComparison.Ordinal),
                "spaced path from a BOM-less list must be preserved verbatim: " + listedPath);
        }

        // 32 MiB boundary: exact size accepted, one extra byte rejected. A single comment line
        // isolates the size check from the per-entry length and entry-count limits.
        const long maxListBytes = 32L * 1024 * 1024;
        var limitDir = Path.Combine(dir, "size-limit");
        Directory.CreateDirectory(limitDir);
        var limitInput = Path.Combine(limitDir, "size input.txt");
        WriteText(limitInput, "size limit payload");
        var limitTrailing = Encoding.UTF8.GetBytes(limitInput + "\n");
        var exactList = Path.Combine(limitDir, "exact-32mib.lst");
        WritePaddedList(exactList, maxListBytes, limitTrailing);
        var exactArchive = Path.Combine(limitDir, "exact.zip");
        var exactResult = RunCli("a", exactArchive, "--files-from", exactList);
        Equal(0, exactResult.ExitCode, "a --files-from list of exactly 32 MiB must succeed\n" + exactResult.Both);
        Check(File.Exists(exactArchive), "exact 32 MiB list must create the archive");
        Check(File.Exists(exactList), "CLI user --files-from list is retained after exact 32 MiB success");
        using (var doc = Json(Expect(0, "list exact 32 MiB list archive", "l", exactArchive, "--json")))
            Equal(1, doc.RootElement.GetProperty("count").GetInt32(), "exact 32 MiB list archives its single input");
        var overList = Path.Combine(limitDir, "over-32mib.lst");
        WritePaddedList(overList, maxListBytes + 1, limitTrailing);
        var overArchive = Path.Combine(limitDir, "over.zip");
        var overResult = RunCli("a", overArchive, "--files-from", overList);
        Equal(2, overResult.ExitCode, "32 MiB + 1 byte list must be rejected (exit 2)\n" + overResult.Both);
        Check(!File.Exists(overArchive), "oversized list must not create an archive");
        Check(File.Exists(overList), "CLI user --files-from list is retained after oversized error");

        // Combined entry limit: 100000 listed entries plus one positional input exceeds 100000.
        var combinedLimitList = Path.Combine(dir, "combined-limit.lst");
        File.WriteAllLines(combinedLimitList, Enumerable.Repeat("listed-entry", 100_000), new UTF8Encoding(false));
        var combinedLimitArchive = Path.Combine(dir, "combined-limit.zip");
        var combinedLimitResult = RunCli("a", combinedLimitArchive, input, "--files-from", combinedLimitList);
        Equal(2, combinedLimitResult.ExitCode,
            "100000 listed entries plus a positional input exceed the combined limit (exit 2)\n" + combinedLimitResult.Both);
        Check(!File.Exists(combinedLimitArchive), "combined-limit rejection must not create an archive");
        Check(File.Exists(combinedLimitList), "CLI user --files-from list is retained after combined-limit error");

        // Pure --files-from validation must run before --password-stdin waits for input.
        var stdinBadList = Path.Combine(dir, "stdin-bad.lst");
        File.WriteAllBytes(stdinBadList, new byte[] { 0xFF, 0xFE, 0x41, 0x00 });
        var stdinBadArchive = Path.Combine(dir, "stdin-bad.zip");
        var stdinResult = RunCliWithOpenStdin(TimeSpan.FromSeconds(15), null,
            "a", stdinBadArchive, "--files-from", stdinBadList, "--password-stdin");
        Equal(2, stdinResult.ExitCode,
            "invalid --files-from with --password-stdin must exit 2 without waiting for stdin\n" + stdinResult.Both);
        Check(!File.Exists(stdinBadArchive), "stdin pre-password --files-from failure must not create an archive");
        Check(File.Exists(stdinBadList), "CLI user --files-from list is retained after pre-password usage error");

        // Usage errors must never echo a supplied password.
        const string filesFromSecret = "FilesFromSecretValue42";
        var secretError = RunCli("a", outputNever, "--files-from", invalidUtf8, "-p", filesFromSecret);
        Equal(2, secretError.ExitCode, "invalid list with -p still exits 2\n" + secretError.Both);
        Check(!secretError.Both.Contains(filesFromSecret, StringComparison.Ordinal),
            "--files-from usage errors must not echo the password");

        var overlongList = Path.Combine(dir, "long-line.lst");
        File.WriteAllText(overlongList, new string('a', 33000) + "\n", new UTF8Encoding(false));
        Equal(2, RunCli("a", outputNever, "--files-from", overlongList).ExitCode,
            "overlong --files-from entry exits 2");

        var tooManyList = Path.Combine(dir, "too-many.lst");
        File.WriteAllLines(tooManyList, Enumerable.Repeat("x", 100_001), new UTF8Encoding(false));
        var tooManyResult = RunCli("a", outputNever, "--files-from", tooManyList);
        Equal(2, tooManyResult.ExitCode, "too many --files-from entries exits 2\n" + tooManyResult.Both);
        Check(!File.Exists(outputNever), "rejected --files-from lists must not create an archive");
        Check(File.Exists(tooManyList), "CLI user --files-from list is retained after entry-count error");

        // Output/input alias protection also covers paths coming from the list file.
        var selfOutput = Path.Combine(dir, "self-list.zip");
        WriteText(selfOutput, "target");
        var selfList = Path.Combine(dir, "self.lst");
        File.WriteAllText(selfList, selfOutput + "\n", new UTF8Encoding(false));
        Equal(2, RunCli("a", selfOutput, "--files-from", selfList).ExitCode,
            "output path must differ from inputs listed in --files-from");
        Equal("target", ReadText(selfOutput), "rejected self-input list must not modify the output");

        var help = Expect(0, "help mentions --files-from", "--help");
        Check(help.StandardOutput.Contains("--files-from", StringComparison.Ordinal),
            "help must document --files-from");

        // P2-1: --files-from is a value-taking option, so --lang preprocessing must consume its
        // next token literally even when the list file is named "--lang" or "--".
        var dashDir = Path.Combine(dir, "files-from-dashes");
        Directory.CreateDirectory(dashDir);
        File.WriteAllText(Path.Combine(dashDir, "--lang"), p1 + "\n", new UTF8Encoding(false));
        var dashLangResult = RunCliIn(dashDir, null, "a", "dash-lang.zip", "--files-from", "--lang");
        Equal(0, dashLangResult.ExitCode,
            "a --files-from --lang must consume --lang literally as the list path\n" + dashLangResult.Both);
        using (var doc = Json(Expect(0, "list dash-lang archive", "l", Path.Combine(dashDir, "dash-lang.zip"), "--json")))
            Equal(1, doc.RootElement.GetProperty("count").GetInt32(), "--files-from --lang archives the listed input");
        File.WriteAllText(Path.Combine(dashDir, "--"), p1 + "\n", new UTF8Encoding(false));
        var dashDashResult = RunCliIn(dashDir, null, "a", "dash-dash.zip", "--files-from", "--");
        Equal(0, dashDashResult.ExitCode,
            "a --files-from -- must consume -- literally as the list path\n" + dashDashResult.Both);
        File.WriteAllText(Path.Combine(dashDir, "--lang=en"), p1 + "\n", new UTF8Encoding(false));
        var dashLangEqResult = RunCliIn(dashDir, null, "a", "dash-lang-eq.zip", "--files-from", "--lang=en");
        Equal(0, dashLangEqResult.ExitCode,
            "a --files-from --lang=en must consume the token literally as the list path\n" + dashLangEqResult.Both);
    }
}
