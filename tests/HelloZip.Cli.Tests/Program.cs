using System.Diagnostics;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelloZip.Core.Utilities;

namespace HelloZip.Cli.Tests;

internal static class Program
{
    private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError, string CommandLine)
    {
        public string Both => StandardOutput + "\n" + StandardError;
    }

    private static string _hzPath = string.Empty;
    private static string _root = string.Empty;
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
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
        _root = Path.Combine(Path.GetTempPath(), "HelloZip.Cli.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        var tests = new (string Name, Action Body)[]
        {
            ("help, version and usage errors", HelpAndUsageErrors),
            ("formats exposes merged dual-engine capabilities", FormatsCapabilities),
            ("create/list/test/extract with Unicode and spaces", UnicodeLifecycle),
            ("stream formats wrap directories and multiple inputs as tar.*", StreamTarWrapping),
            ("dash-leading paths use the -- terminator", DashPaths),
            ("hash algorithms match Core", HashAlgorithms),
            ("encrypted archives map password failures to exit 3", PasswordFailures),
            ("existing files require an explicit overwrite policy", OverwritePolicy),
            ("--strip removes a single top-level folder", StripSingleFolder),
            ("operation failures map to exit 1", OperationFailures),
            ("append and overwrite create/update modes", AppendAndOverwrite),
            ("compression options and split volumes", CompressionOptionsAndVolumes),
            ("dictionary/volume values reject option injection", OptionValueInjectionRejected),
            ("single-file .tar.* names wrap a real tar (ustar)", SingleFileTarCompoundWraps),
            ("ACL access denied is not misreported as a password failure", FileAccessDeniedIsOperationFailure),
            ("hz.deps.json has no WPF dependencies", NoWpfDependencies),
        };

        try
        {
            foreach (var (name, body) in tests)
            {
                var timer = Stopwatch.StartNew();
                try
                {
                    body();
                    timer.Stop();
                    _passed++;
                    Console.WriteLine($"PASS  {name} ({timer.ElapsedMilliseconds} ms)");
                }
                catch (Exception exception)
                {
                    timer.Stop();
                    _failed++;
                    Console.WriteLine($"FAIL  {name} ({timer.ElapsedMilliseconds} ms)");
                    Console.WriteLine("      " + exception.Message.Replace("\n", "\n      "));
                }
            }
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("HZ_KEEP_TEST_OUTPUT") != "1")
            {
                try { Directory.Delete(_root, recursive: true); } catch { }
            }
            else
            {
                Console.WriteLine("kept test output: " + _root);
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

    private static void WriteText(string path, string content)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string ReadText(string path) => File.ReadAllText(path, Encoding.UTF8);

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static CliResult RunCli(params string[] args) => RunCliIn(null, null, args);

    private static CliResult RunCliIn(string? workingDirectory, IDictionary<string, string>? environment, params string[] args)
    {
        var info = new ProcessStartInfo(_hzPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? _root,
        };
        if (environment is not null)
        {
            foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new Exception("Could not start hz.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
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
        Expect(2, "unknown hash algorithm", "h", PathOf("missing.txt"), "--algo", "md5");
        Expect(2, "missing option value", "l", PathOf("missing.7z"), "-p");
        Expect(2, "empty password", "l", PathOf("missing.7z"), "-p", "");
        Expect(2, "whitespace output dir", "x", PathOf("missing.zip"), "-o", "   ");
        Expect(2, "whitespace dict", "a", PathOf("out.7z"), PathOf("input.txt"), "-d", "   ");
        Expect(2, "whitespace volume", "a", PathOf("out.7z"), PathOf("input.txt"), "-v", "   ");
        Expect(2, "formats rejects positionals", "formats", "extra");
    }

    private static void FormatsCapabilities()
    {
        var text = Expect(0, "formats", "formats");
        Check(text.StandardOutput.Contains("65 种格式 / 36 种编解码器", StringComparison.Ordinal), "merged capability totals");
        Check(text.StandardOutput.Contains("ZSTD", StringComparison.Ordinal), "ZS codec exposed");
        Check(text.StandardOutput.Contains("Cab", StringComparison.Ordinal), "official CAB handler exposed");
        using var json = Json(Expect(0, "formats --json", "formats", "--json"));
        var root = json.RootElement;
        Equal(65, root.GetProperty("formatCount").GetInt32(), "formatCount");
        Equal(36, root.GetProperty("methodCount").GetInt32(), "methodCount");
        Equal(65, root.GetProperty("formats").GetArrayLength(), "formats array length");
        Equal(36, root.GetProperty("methods").GetArrayLength(), "methods array length");
        Check(root.GetProperty("formats").EnumerateArray().Any(e =>
            e.GetProperty("name").GetString() == "zstd" && e.GetProperty("canUpdate").GetBoolean()),
            "zstd must remain writable in the merged table");
        Check(root.GetProperty("methods").EnumerateArray().Any(e =>
            e.GetProperty("name").GetString() == "LIZARD" && e.GetProperty("hasEncoder").GetBoolean()),
            "LIZARD encoder exposed");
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
            Equal("zs", listing.RootElement.GetProperty("backend").GetString(), "zstd stream must use ZS backend");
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
                     ("sha256", HashKind.Sha256), ("blake3", HashKind.Blake3), ("xxhash64", HashKind.XxHash64),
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
    }

    private static void CompressionOptionsAndVolumes()
    {
        var input = PathOf("options-input.txt");
        WriteText(input, string.Concat(Enumerable.Repeat("HelloZip CLI options 0123456789\n", 200)));
        var archive = PathOf("options.7z");
        Expect(0, "create 7z+ZSTD with options", "a", archive, input, "-f", "7z", "-m", "ZSTD", "-l", "5", "-d", "1m", "-t", "2");
        using (var listing = Json(Expect(0, "list zstd 7z", "l", archive, "--json")))
            Equal("zs", listing.RootElement.GetProperty("backend").GetString(), "7z+ZSTD should route to ZS");
        Expect(0, "test zstd 7z", "t", archive);
        var outDir = PathOf("options-out");
        Expect(0, "extract zstd 7z", "x", archive, "-o", outDir);
        Check(File.Exists(Path.Combine(outDir, "options-input.txt")), "zstd 7z output file exists");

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
}
