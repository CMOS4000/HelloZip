using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HelloZip.Core;
using HelloZip.Core.Diagnostics;
using HelloZip.Core.Utilities;

namespace HelloZip.Cli;

internal static class CliApplication
{
    private const int ExitOk = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;
    private const int ExitPassword = 3; // wrong password (documented contract also maps cancellation to 3)
    private const int ExitCancelled = 3;
    private const int MaxPasswordLength = 4096;
    private const long MaxFilesFromBytes = 32L * 1024 * 1024;
    private const int MaxFilesFromEntries = 100_000;
    private const int MaxFilesFromPathLength = 32767;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string L(string zh, string en) => CliText.L(zh, en);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> ListSpecs = Specs(
        ("-p", "password", true), ("--password", "password", true),
        ("--password-stdin", "passwordStdin", false),
        ("--encoding", "encoding", true),
        ("--json", "json", false), ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> TestSpecs = Specs(
        ("-p", "password", true), ("--password", "password", true),
        ("--password-stdin", "passwordStdin", false),
        ("--encoding", "encoding", true),
        ("--quiet", "quiet", false), ("--progress", "progress", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> ExtractSpecs = Specs(
        ("-o", "output", true), ("--output", "output", true),
        ("-p", "password", true), ("--password", "password", true),
        ("--password-stdin", "passwordStdin", false),
        ("--encoding", "encoding", true),
        ("--strip", "strip", false), ("--overwrite", "overwrite", false),
        ("--skip", "skip", false), ("--rename", "rename", false),
        ("--quiet", "quiet", false), ("--progress", "progress", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> AddSpecs = Specs(
        ("-f", "format", true), ("--format", "format", true),
        ("-m", "method", true), ("--method", "method", true),
        ("-l", "level", true), ("--level", "level", true),
        ("-d", "dict", true), ("--dict", "dict", true),
        ("-t", "threads", true), ("--threads", "threads", true),
        ("-v", "volume", true), ("--volume", "volume", true),
        ("-p", "password", true), ("--password", "password", true),
        ("--password-stdin", "passwordStdin", false),
        ("--he", "he", false), ("--append", "append", false),
        ("--overwrite", "overwrite", false),
        ("--files-from", "filesFrom", true),
        ("--quiet", "quiet", false), ("--progress", "progress", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> MutationSpecs = Specs(
        ("-p", "password", true), ("--password", "password", true),
        ("--password-stdin", "passwordStdin", false),
        ("--he", "he", false),
        ("--quiet", "quiet", false), ("--progress", "progress", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> CombineSpecs = Specs(
        ("-o", "output", true), ("--output", "output", true),
        ("--quiet", "quiet", false), ("--progress", "progress", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> HashSpecs = Specs(
        ("--algo", "algo", true), ("-a", "algo", true),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> FormatsSpecs = Specs(
        ("--json", "json", false), ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> DiagSpecs = Specs(
        ("-h", "help", false), ("--help", "help", false));

    /// <summary>Options that consume the following token as their value.</summary>
    private static readonly HashSet<string> ValueTakingOptions = new(StringComparer.Ordinal)
    {
        "-p", "--password", "-o", "--output", "-f", "--format", "-m", "--method",
        "-l", "--level", "-d", "--dict", "-t", "--threads", "--volume",
        "-a", "--algo", "--encoding", "--files-from",
    };

    /// <summary>
    /// True when the output name explicitly asks for TAR wrapping (for example "bundle.tar.zst"
    /// or "bundle.tzst"). Such a name must contain a real TAR layer even for a single regular
    /// input file (HZ-15). The rule is shared with the splitter's suffix table so every alias
    /// the engine recognizes (tzst/txz/tbz2/tgz/tbr/...) gets the same treatment.
    /// </summary>
    internal static bool OutputNameRequestsTar(string? outputPath)
        => ArchivePathSplitter.RequestsTarLayer(outputPath);

    public static int Run(string[] args)
    {
        using var cancellation = new RunCancellation();
        try
        {
            args = ExtractLanguageOption(args);
            if (args.Length == 0)
            {
                PrintHelp();
                return ExitUsage;
            }
            var command = args[0].ToLowerInvariant();
            if (command is "-h" or "--help" or "help")
            {
                return ShowTopLevelHelp(args);
            }
            if (command is "-v" or "--version" or "version")
            {
                return ShowTopLevelVersion(args);
            }
            var rest = args.Skip(1).ToArray();
            return command switch
            {
                "l" => ListArchive(rest, cancellation),
                "t" => TestArchive(rest, cancellation),
                "x" => ExtractArchive(rest, cancellation),
                "a" => AddArchive(rest, cancellation),
                "d" => DeleteArchiveItems(rest, cancellation),
                "rn" => RenameArchiveItem(rest, cancellation),
                "combine" => CombineVolumes(rest, cancellation),
                "h" => HashFile(rest, cancellation),
                "formats" => ShowFormats(rest, cancellation),
                "diag" => ShowDiagnostics(rest, cancellation),
                _ => throw new UsageException(L($"未知子命令 '{args[0]}'。", $"Unknown subcommand '{args[0]}'.")),
            };
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine("hz: " + SafeErrorText(ex.Message));
            Console.Error.WriteLine(L("使用 'hz --help' 查看用法。", "Run 'hz --help' for usage."));
            return ExitUsage;
        }
        catch (CliFailureException ex)
        {
            Console.Error.WriteLine("hz: " + SafeErrorText(ex.Message));
            return ExitFailure;
        }
        catch (CliCredentialException ex)
        {
            Console.Error.WriteLine("hz: " + SafeErrorText(ex.Message));
            return ExitPassword;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("hz: " + SafeErrorText(L("操作已取消。", "Operation cancelled.")));
            return ExitCancelled;
        }
        catch (HelloZipException ex)
        {
            if (ex.Category == HelloZipErrorCategory.Cancelled)
            {
                Console.Error.WriteLine("hz: " + SafeErrorText(L("操作已取消。", "Operation cancelled.")));
                return ExitCancelled;
            }
            Console.Error.WriteLine("hz: " + SafeErrorText(ex.Message));
            return IsPasswordFailure(ex) ? ExitPassword : ExitFailure;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("hz: " + SafeErrorText(ex.Message));
            return ExitFailure;
        }
    }

    /// <summary>
    /// Process-wide graceful cancellation: the first Ctrl+C (or Ctrl+Break) cancels the shared
    /// <see cref="ArchiveControl"/> and token passed to long-running commands so the engine and
    /// Worker can clean up staging files before the process exits with code 3. A second Ctrl+C
    /// falls back to the default hard termination.
    /// </summary>
    private sealed class RunCancellation : IDisposable
    {
        private readonly ConsoleCancelEventHandler _handler;
        private readonly Thread? _testCancelThread;
        private int _cancelRequested;
        private int _disposed;

        public RunCancellation()
        {
            Control = new ArchiveControl();
            TokenSource = new CancellationTokenSource();
            _handler = OnCancelKeyPress;
            Console.CancelKeyPress += _handler;
            var triggerFile = TestCancelTriggerFile();
            if (triggerFile is not null)
            {
                if (File.Exists(triggerFile))
                {
                    RequestCancel();
                }
                else
                {
                    _testCancelThread = new Thread(() =>
                    {
                        try
                        {
                            while (Volatile.Read(ref _disposed) == 0 && !File.Exists(triggerFile))
                                Thread.Sleep(10);
                            if (Volatile.Read(ref _disposed) == 0)
                                RequestCancel();
                        }
                        catch
                        {
                            // Test-only trigger thread; never affect the CLI result.
                        }
                    })
                    { IsBackground = true, Name = "HelloZip CLI test cancel trigger" };
                    _testCancelThread.Start();
                }
            }
        }

        public ArchiveControl Control { get; }
        public CancellationTokenSource TokenSource { get; }
        public CancellationToken Token => TokenSource.Token;

        public void ThrowIfCancellationRequested()
        {
            var canceled = TokenSource.IsCancellationRequested;
            if (!canceled)
            {
                try { canceled = Control.IsCancellationRequested; }
                catch (ObjectDisposedException) { }
            }
            if (canceled)
                throw new OperationCanceledException(TokenSource.Token);
        }

        private static string? TestCancelTriggerFile()
        {
            if (!string.Equals(
                    Environment.GetEnvironmentVariable("HELLOZIP_CLI_TEST_HOOKS"), "1", StringComparison.Ordinal))
                return null;
            var value = Environment.GetEnvironmentVariable("HELLOZIP_CLI_TEST_CANCEL_TRIGGER_FILE");
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
        {
            if (Interlocked.CompareExchange(ref _cancelRequested, 1, 0) == 0)
            {
                e.Cancel = true;
                CancelCore();
            }
            else
            {
                e.Cancel = false;
            }
        }

        private void RequestCancel()
        {
            Interlocked.Exchange(ref _cancelRequested, 1);
            CancelCore();
        }

        private void CancelCore()
        {
            try { Control.Cancel(); } catch (ObjectDisposedException) { }
            try { TokenSource.Cancel(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            Console.CancelKeyPress -= _handler;
            TokenSource.Dispose();
            Control.Dispose();
        }
    }

    /// <summary>
    /// Top-level help takes no extra arguments. This must validate the tail explicitly:
    /// otherwise "--help --help" or "--help &lt;anything&gt;" would be silently accepted
    /// instead of following the single-occurrence / usage-error contract.
    /// </summary>
    private static string SafeErrorText(string message)
        => EscapeUntrustedText(DiagnosticsReport.Redact(message));

    private static int ShowTopLevelHelp(string[] args)
    {
        foreach (var rawToken in args.Skip(1))
        {
            var token = DiagnosticsReport.Redact(rawToken);
            if (rawToken is "-h" or "--help" or "help")
            {
                throw new UsageException(L(
                    $"选项 '{token}' 重复给出；help 最多只能指定一次。",
                    $"Option '{token}' was specified more than once; help may be given at most once."));
            }
            throw new UsageException(L(
                $"help 不接受额外参数 '{token}'。",
                $"The help command does not accept the extra argument '{token}'."));
        }
        PrintHelp();
        return ExitOk;
    }

    /// <summary>
    /// Top-level version accepts at most one --verbose (and nothing else). "--version
    /// --verbose" remains valid; repeated --verbose or unexpected trailing tokens are usage
    /// errors rather than being silently ignored.
    /// </summary>
    private static int ShowTopLevelVersion(string[] args)
    {
        var verbose = false;
        for (var i = 1; i < args.Length; i++)
        {
            var token = args[i];
            if (string.Equals(token, "--verbose", StringComparison.OrdinalIgnoreCase))
            {
                if (verbose)
                {
                    throw new UsageException(L(
                        "选项 '--verbose' 重复给出；--version 最多只能指定一次 --verbose。",
                        "Option '--verbose' was specified more than once; --version accepts --verbose at most once."));
                }
                verbose = true;
                continue;
            }
            if (token is "-h" or "--help" or "help")
            {
                throw new UsageException(L(
                    "--version 不能与 help 同时使用。",
                    "--version cannot be combined with help."));
            }
            throw new UsageException(L(
                $"--version 不支持参数 '{DiagnosticsReport.Redact(token)}'（仅支持一次 --verbose）。",
                $"Option '{DiagnosticsReport.Redact(token)}' is not supported after --version (only one --verbose is accepted)."));
        }
        Console.WriteLine("hz " + VersionText());
        if (verbose)
            PrintDiagnostics();
        return ExitOk;
    }

    /// <summary>
    /// Removes a global <c>--lang zh|en</c> (or <c>--lang=en</c>) option from the argument list
    /// before subcommand parsing, honouring <c>--</c> and options that take a value so a password
    /// or path that happens to spell "--lang" is never mistaken for the option.
    /// </summary>
    private static string[] ExtractLanguageOption(string[] args)
    {
        CliText.IsEnglish = false;
        var result = new List<string>(args.Length);
        var endOfOptions = false;
        var languageSeen = false;
        var seenSubcommand = false;
        var inAddSubcommand = false;
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (endOfOptions)
            {
                result.Add(token);
                continue;
            }
            if (token == "--")
            {
                endOfOptions = true;
                result.Add(token);
                continue;
            }
            string? language = null;
            if (token == "--lang")
            {
                if (i + 1 >= args.Length)
                    throw new UsageException(L("选项 '--lang' 缺少参数（可选：zh、en）。", "Option '--lang' is missing its value (allowed: zh, en)."));
                language = args[++i];
            }
            else if (token.StartsWith("--lang=", StringComparison.Ordinal))
            {
                language = token["--lang=".Length..];
            }
            if (language is not null)
            {
                if (languageSeen)
                    throw new UsageException(L(
                        "选项 '--lang' 重复给出；--lang 最多只能指定一次（--lang=en 与 --lang en 视为同一选项）。",
                        "Option '--lang' was specified more than once; --lang may be given at most once (--lang=en and --lang en are the same option)."));
                languageSeen = true;
                switch (language.Trim().ToLowerInvariant())
                {
                    case "en":
                        CliText.IsEnglish = true;
                        break;
                    case "zh":
                    case "zh-cn":
                    case "zh-hans":
                        CliText.IsEnglish = false;
                        break;
                    default:
                        var safeLanguage = DiagnosticsReport.Redact(language);
                        throw new UsageException(L($"不支持的语言 '{safeLanguage}'（可选：zh、en）。", $"Unsupported language '{safeLanguage}' (allowed: zh, en)."));
                }
                continue;
            }
            result.Add(token);
            if (!seenSubcommand && token.Length > 0 && token != "-" && token[0] != '-')
            {
                seenSubcommand = true;
                inAddSubcommand = string.Equals(token, "a", StringComparison.OrdinalIgnoreCase);
            }
            // -v is the top-level version flag; only the a subcommand uses -v as a
            // value-taking alias for --volume, so "hz -v --lang en" keeps its --lang.
            var takesValue = ValueTakingOptions.Contains(token) ||
                (inAddSubcommand && string.Equals(token, "-v", StringComparison.Ordinal));
            if (takesValue && i + 1 < args.Length)
                result.Add(args[++i]);
        }
        return result.ToArray();
    }

    private static int ListArchive(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, ListSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "l <archive>");
        RequireNonBlankPositional(args.Positionals[0], "归档路径不能为空。", "The archive path must not be empty.");
        var codePage = ResolveEncoding(args);
        cancellation.ThrowIfCancellationRequested();
        var password = ReadPassword(args, cancellation);
        using var engine = OpenEngine();
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password), codePage);
        cancellation.ThrowIfCancellationRequested();
        var entries = archive.GetEntries();
        cancellation.ThrowIfCancellationRequested();
        if (args.Has("json"))
        {
            var model = new
            {
                schemaVersion = 1,
                path = Path.GetFullPath(args.Positionals[0]),
                format = archive.FormatName,
                backend = archive.BackendName,
                headersEncrypted = archive.HeadersEncrypted,
                count = archive.Count,
                entries = entries.Select(entry => new
                {
                    index = entry.Index,
                    path = entry.RelativePath,
                    isDirectory = entry.IsDirectory,
                    isEncrypted = entry.IsEncrypted,
                    size = entry.Size,
                    packedSize = entry.PackedSize,
                    attributes = entry.Attributes,
                    crc32 = entry.Crc32,
                    crcDefined = entry.CrcDefined,
                    mtimeUtcFileTime = entry.MTimeUtcFileTime,
                    mtimeUtc = FormatIsoUtc(entry.MTimeUtcFileTime),
                }).ToArray(),
            };
            Console.WriteLine(JsonSerializer.Serialize(model, JsonOptions));
            return ExitOk;
        }

        Console.WriteLine(L(
            $"格式: {archive.FormatName} | 后端: {archive.BackendName} | 条目: {archive.Count}",
            $"Format: {archive.FormatName} | Backend: {archive.BackendName} | Entries: {archive.Count}"));
        Console.WriteLine(L(
            $"{"类型",-4} {"大小",16} {"修改时间",16}  路径",
            $"{"Type",-4} {"Size",16} {"Modified",16}  Path"));
        foreach (var entry in entries)
        {
            var flags = entry.IsDirectory ? "d" : "-";
            if (entry.IsEncrypted) flags += "e";
            Console.WriteLine($"{flags,-4} {entry.Size,16} {FormatTimestamp(entry.MTimeUtcFileTime),16}  {EscapeUntrustedText(entry.RelativePath)}");
        }
        return ExitOk;
    }

    private static int TestArchive(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, TestSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "t <archive>");
        RequireNonBlankPositional(args.Positionals[0], "归档路径不能为空。", "The archive path must not be empty.");
        var codePage = ResolveEncoding(args);
        var showProgress = ValidateOutputOptions(args);
        var quiet = args.Has("quiet");
        var reporter = new ProgressPrinter(showProgress);
        var password = ReadPassword(args, cancellation);
        using var engine = OpenEngine();
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password), codePage);
        try
        {
            archive.Test(new ExtractOptions
            {
                Control = cancellation.Control,
                Callbacks = new ArchiveCallbacks
                {
                    PasswordProvider = PasswordProvider(password),
                    Progress = progress => reporter.Report(progress),
                },
            });
        }
        catch (HelloZipException ex) when (ex.Category == HelloZipErrorCategory.Cancelled)
        {
            throw;
        }
        catch (HelloZipException ex) when (IsCredentialFailureForArchive(ex, archive))
        {
            throw new CliCredentialException(ex.Message);
        }
        finally
        {
            reporter.Complete();
        }
        if (!quiet)
            Console.WriteLine(L("校验通过: ", "Test passed: ") + EscapeUntrustedText(args.Positionals[0]));
        return ExitOk;
    }

    private static int ExtractArchive(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, ExtractSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "x <archive> [-o <dir>]");
        RequireNonBlankPositional(args.Positionals[0], "归档路径不能为空。", "The archive path must not be empty.");
        var output = args.Value("output");
        if (output is not null && string.IsNullOrWhiteSpace(output))
            throw new UsageException(L("选项 '-o' 的目录不能为空。", "The directory for option '-o' must not be empty."));
        var codePage = ResolveEncoding(args);
        var policies = (args.Has("overwrite") ? 1 : 0) + (args.Has("skip") ? 1 : 0) + (args.Has("rename") ? 1 : 0);
        if (policies > 1)
            throw new UsageException(L("--overwrite、--skip、--rename 只能选择其中一个。", "Only one of --overwrite, --skip, or --rename may be specified."));

        var conflict = false;
        var renameFailed = false;
        var zoneFailures = 0;
        var showProgress = ValidateOutputOptions(args);
        var quiet = args.Has("quiet");
        var reporter = new ProgressPrinter(showProgress);
        var password = ReadPassword(args, cancellation);
        var destination = output ?? ".";
        var overwrite = args.Has("overwrite");
        var skip = args.Has("skip");
        var rename = args.Has("rename");
        var zonePropagator = new ZoneIdPropagator(args.Positionals[0], 1);
        var callbacks = new ArchiveCallbacks
        {
            PasswordProvider = PasswordProvider(password),
            // Requesting progress keeps the worker's liveness deadline active for long
            // extractions without adding any visible output unless --progress is given.
            Progress = progress => reporter.Report(progress),
            // Only pay the per-file worker->host round trip when the archive actually carries a
            // zone marker (or reading it failed and must be reported); otherwise it is a no-op.
            FileCommitted = zonePropagator.IsActive
                ? path =>
                {
                    if (zonePropagator.Propagate(path) != 0)
                        Interlocked.Increment(ref zoneFailures);
                }
                : null,
            Overwrite = context =>
            {
                if (overwrite)
                    return new OverwriteDecision(OverwriteAction.Overwrite);
                if (skip)
                    return new OverwriteDecision(OverwriteAction.Skip);
                if (rename)
                {
                    var alternative = NextAvailablePath(context.DestinationPath);
                    if (alternative is null)
                    {
                        renameFailed = true;
                        return new OverwriteDecision(OverwriteAction.Cancel);
                    }
                    return new OverwriteDecision(OverwriteAction.Rename, alternative);
                }
                conflict = true;
                return new OverwriteDecision(OverwriteAction.Cancel);
            },
        };

        using var engine = OpenEngine();
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password), codePage);
        try
        {
            archive.Extract(destination, new ExtractOptions
            {
                Control = cancellation.Control,
                StripSingleTopFolder = args.Has("strip"),
                Callbacks = callbacks,
            });
        }
        catch (HelloZipException) when (conflict || renameFailed)
        {
            throw new CliFailureException(ConflictMessage(renameFailed));
        }
        catch (HelloZipException ex) when (ex.Category == HelloZipErrorCategory.Cancelled)
        {
            throw;
        }
        catch (HelloZipException ex) when (IsCredentialFailureForArchive(ex, archive))
        {
            throw new CliCredentialException(ex.Message);
        }
        finally
        {
            reporter.Complete();
        }
        if (conflict || renameFailed)
            throw new CliFailureException(ConflictMessage(renameFailed));
        if (zoneFailures > 0)
            Console.Error.WriteLine(L(
                $"警告：{zoneFailures} 个文件的 Zone.Identifier 传播失败。",
                $"Warning: Zone.Identifier propagation failed for {zoneFailures} file(s)."));
        if (!quiet)
            Console.WriteLine(L("解压完成: ", "Extracted: ") + EscapeUntrustedText(destination));
        return ExitOk;
    }

    private static string ConflictMessage(bool renameFailed) => renameFailed
        ? L("已存在目标文件，且无法生成可用的重命名路径；请改用其他覆盖策略或手动清理目标目录。",
            "The destination file already exists and no available renamed path could be generated; use another overwrite policy or clean the destination directory.")
        : L("目标文件已存在；请使用 --overwrite、--skip 或 --rename 明确选择处理方式。",
            "The destination file already exists; specify --overwrite, --skip, or --rename to choose how to handle it.");

    private static int AddArchive(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, AddSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        if (args.Positionals.Count < 1)
            throw new UsageException(L(
                "a 需要输出路径和至少一个输入路径：hz a <output> [inputs...] [--files-from <file>]。",
                "a requires an output path and at least one input path: hz a <output> [inputs...] [--files-from <file>]."));
        var showProgress = ValidateOutputOptions(args);
        var quiet = args.Has("quiet");
        var reporter = new ProgressPrinter(showProgress);

        var output = args.Positionals[0];
        if (string.IsNullOrWhiteSpace(output))
            throw new UsageException(L("输出路径不能为空。", "The output path must not be empty."));
        var inputList = args.Positionals.Skip(1).ToList();
        foreach (var input in inputList)
            RequireNonBlankPositional(input, "输入路径不能为空。", "Input paths must not be empty.");
        var filesFrom = args.Value("filesFrom");
        if (filesFrom is not null)
            inputList.AddRange(ReadFilesFromList(filesFrom));
        if (inputList.Count == 0)
            throw new UsageException(L(
                "a 需要输出路径和至少一个输入路径：hz a <output> [inputs...] [--files-from <file>]。",
                "a requires an output path and at least one input path: hz a <output> [inputs...] [--files-from <file>]."));
        if (inputList.Count > MaxFilesFromEntries)
            throw new UsageException(L(
                $"输入路径总数过多（最多 {MaxFilesFromEntries} 个）。",
                $"Too many input paths (at most {MaxFilesFromEntries})."));
        var inputs = inputList.ToArray();
        // Replacing the only source with its archive is never a useful in-place update:
        // container formats would embed the old archive inside itself, while stream
        // formats would discard the original file after compressing it. Reject the
        // alias (junction/8.3/case) too rather than relying on the caller's spelling.
        foreach (var input in inputs)
        {
            if (PathSafety.IsSamePath(output, input))
                throw new UsageException(L(
                    $"输出路径不能与输入路径相同：'{output}'。请指定另一个输出名称或位置。",
                    $"The output path must differ from every input path: '{output}'. Choose another output name or location."));
        }
        var rawFormat = args.Value("format");
        var format = rawFormat is null
            ? ArchiveWorkflowHelper.InferFormat(output)
            : ArchiveOptionBuilder.NormalizeFormatKey(rawFormat);
        var formatInfo = ArchiveOptionBuilder.GetFormatInfo(format)
            ?? throw new UsageException(L(
                $"不支持的输出格式 '{rawFormat ?? format}'。可写格式：{string.Join(", ", ArchiveOptionBuilder.WritableFormats.Select(f => f.Name))}。",
                $"Unsupported output format '{rawFormat ?? format}'. Writable formats: {string.Join(", ", ArchiveOptionBuilder.WritableFormats.Select(f => f.Name))}."));
        // When the format is forced explicitly, an output name that promises a different
        // archive format (mismatch.tar.gz -f zstd) would produce a file whose extension lies
        // about its contents (and a .tar.gz name would additionally force a TAR layer that the
        // chosen zstd format never asked for). Reject before anything is written.
        if (rawFormat is not null && ArchiveWorkflowHelper.TryGetFormatFromOutputExtension(output) is { } impliedFormat &&
            !string.Equals(impliedFormat, format, StringComparison.Ordinal))
        {
            throw new UsageException(L(
                $"输出文件名 '{Path.GetFileName(output)}' 表示的格式是 '{impliedFormat}'，与显式指定的 -f '{format}' 不一致。请修改输出扩展名或省略 -f。",
                $"Output file name '{Path.GetFileName(output)}' implies format '{impliedFormat}', which conflicts with the explicit -f '{format}'. Change the output extension or omit -f."));
        }

        var rawMethod = args.Value("method");
        string method;
        if (rawMethod is null)
        {
            method = ArchiveOptionBuilder.GetDefaultMethod(format);
        }
        else
        {
            var matched = ArchiveOptionBuilder.GetSupportedMethods(format)
                .FirstOrDefault(candidate => string.Equals(candidate, rawMethod, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
                throw new UsageException(L(
                    $"格式 '{format}' 不支持方法 '{rawMethod}'。",
                    $"Format '{format}' does not support method '{rawMethod}'."));
            method = matched;
        }

        string levelText;
        var rawLevel = args.Value("level");
        if (rawLevel is null)
        {
            levelText = ArchiveOptionBuilder.GetDefaultLevel(format, method);
        }
        else if (int.TryParse(rawLevel, NumberStyles.None, CultureInfo.InvariantCulture, out var level) && level is >= 0 and <= 22)
        {
            if (!ArchiveOptionBuilder.UsesCompressionLevel(format, method))
                throw new UsageException(L(
                    $"格式 '{format}'（算法 '{method}'）不支持压缩等级，不能使用 -l。",
                    $"Format '{format}' (method '{method}') does not support compression levels; -l cannot be used."));
            levelText = level.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            throw new UsageException(L(
                $"无效的压缩等级 '{rawLevel}'（应为 0..22 的整数）。",
                $"Invalid compression level '{rawLevel}' (expected an integer 0..22)."));
        }

        var dictionary = args.Value("dict");
        if (dictionary is not null && string.IsNullOrWhiteSpace(dictionary))
            throw new UsageException(L("选项 '-d' 的值不能为空。", "Option '-d' must not be empty."));
        // The value is embedded into the ';'-delimited engine option string: reject separator /
        // newline injection (for example "16m;append=1") before any file is opened (HZ-13).
        if (dictionary is not null && !ArchiveOptionBuilder.IsValidDictionaryValue(dictionary))
            throw new UsageException(L(
                $"无效的字典大小 '{dictionary}'：应为正整数，可带 k/m/g/t 后缀（如 16m），且不能包含分号或换行。",
                $"Invalid dictionary size '{dictionary}': expected a positive integer with optional k/m/g/t suffix (for example 16m) and no semicolon or newline."));
        if (dictionary is not null && !ArchiveOptionBuilder.SupportsDictionary(format, method))
            throw new UsageException(L(
                $"格式 '{format}'（算法 '{method}'）不支持字典大小，不能使用 -d。",
                $"Format '{format}' (method '{method}') does not support dictionary sizes; -d cannot be used."));
        var volume = args.Value("volume");
        if (volume is not null && string.IsNullOrWhiteSpace(volume))
            throw new UsageException(L("选项 '-v' 的值不能为空。", "Option '-v' must not be empty."));
        if (volume is not null && !ArchiveOptionBuilder.IsValidVolumeValue(volume))
            throw new UsageException(L(
                $"无效的分卷大小 '{volume}'：应为正整数，可带 k/m/g/t 后缀（如 16m）或 off/none/0，且不能包含分号或换行。",
                $"Invalid volume size '{volume}': expected a positive integer with optional k/m/g/t suffix (for example 16m), or off/none/0, with no semicolon or newline."));

        string? threads = null;
        var rawThreads = args.Value("threads");
        if (rawThreads is not null)
        {
            if (!int.TryParse(rawThreads, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedThreads) ||
                parsedThreads is < 1 or > 256)
                throw new UsageException(L(
                    $"无效的线程数 '{rawThreads}'（应为 1..256 的整数）。",
                    $"Invalid thread count '{rawThreads}' (expected an integer 1..256)."));
            threads = parsedThreads.ToString(CultureInfo.InvariantCulture);
        }

        var encryptHeaders = args.Has("he");
        if (encryptHeaders && format != "7z")
            throw new UsageException(L("--he 仅支持 7z 归档。", "--he is only supported for 7z archives."));
        var append = args.Has("append");
        var overwrite = args.Has("overwrite");
        if (append && overwrite)
            throw new UsageException(L("--append 与 --overwrite 不能同时使用。", "--append and --overwrite cannot be used together."));
        if (append && !formatInfo.SupportsAppend)
            throw new UsageException(L(
                $"格式 '{format}' 不支持追加，不能使用 --append。",
                $"Format '{format}' does not support appending; --append cannot be used."));
        if (volume is not null && (append || overwrite))
            throw new UsageException(L(
                "-v 分卷不能与 --append 或 --overwrite 同时使用。",
                "-v volumes cannot be combined with --append or --overwrite."));

        var password = ReadPassword(args, cancellation);
        if (password is not null && !formatInfo.SupportsPassword)
            throw new UsageException(L(
                $"格式 '{format}' 不支持密码加密。",
                $"Format '{format}' does not support password encryption."));
        if (encryptHeaders && password is null)
            throw new UsageException(L(
                "--he 需要同时提供密码（-p、--password-stdin 或 HZ_PASSWORD）。",
                "--he requires a password via -p, --password-stdin, or HZ_PASSWORD."));

        var options = ArchiveOptionBuilder.Build(
            format, levelText, method, dictionary, threads, solid: format == "7z",
            wordSize: null, encryptionMethod: null, volume: volume, customParameters: null);
        if (append)
            options = AppendOption(options, "append=1");
        if (overwrite)
            options = AppendOption(options, "overwrite=1");

        using var engine = OpenEngine();
        var needsTar = formatInfo.IsStream &&
            (inputs.Length > 1 || inputs.Any(path => Directory.Exists(path)) || OutputNameRequestsTar(output));
        // Applies to every format, not only TAR-wrapped streams: overwriting or appending
        // an existing archive located inside one of its own directory inputs would otherwise
        // read the old archive back into the new one (7z/zip/tar all self-embed).
        if ((File.Exists(output) || Directory.Exists(output)) &&
            ArchiveWorkflowHelper.IsOutputInsideInputTree(output, inputs))
            throw new UsageException(L(
                $"输出路径 '{output}' 已存在且位于待压缩的输入目录内，覆盖或追加会把旧归档嵌入新归档。请将输出位置移到输入目录之外，或先移除旧文件。",
                $"Output path '{output}' already exists inside an input directory; overwriting or appending would embed the old archive into the new one. Move the output outside the input tree or remove the old file first."));
        if (needsTar && !overwrite && !append && (File.Exists(output) || Directory.Exists(output)))
            throw new CliFailureException(L(
                $"输出文件 '{output}' 已存在；如需替换请指定 --overwrite。",
                $"Output file '{output}' already exists; specify --overwrite to replace it."));
        var tempTarParent = Path.Combine(Path.GetTempPath(), "HelloZip", "Cli");
        try
        {
            ArchiveWorkflowHelper.RunWithOptionalTarWrap(
                engine,
                inputs,
                output,
                needsTar,
                tempTarParent,
                actualInputs => engine.CreateArchive(actualInputs, output, format, new CreateArchiveOptions
                {
                    Options = options,
                    Password = password,
                    EncryptHeaders = encryptHeaders,
                    Control = cancellation.Control,
                    Progress = progress => reporter.Report(progress),
                }),
                new CreateArchiveOptions
                {
                    Control = cancellation.Control,
                    Progress = progress => reporter.Report(progress),
                });
        }
        finally
        {
            reporter.Complete();
        }
        if (!quiet)
            Console.WriteLine((append ? L("追加完成: ", "Appended: ") : L("已创建: ", "Created: ")) + EscapeUntrustedText(output));
        return ExitOk;
    }

    private static int DeleteArchiveItems(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, MutationSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        if (args.Positionals.Count < 2)
            throw new UsageException(L(
                "d 需要归档路径和至少一个条目索引：hz d <archive> <index>...。",
                "d requires an archive path and at least one entry index: hz d <archive> <index>..."));
        var archivePath = args.Positionals[0];
        RequireNonBlankPositional(archivePath, "归档路径不能为空。", "The archive path must not be empty.");
        var indices = new List<uint>(args.Positionals.Count - 1);
        foreach (var token in args.Positionals.Skip(1))
        {
            if (!uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                throw new UsageException(L(
                    $"无效的条目索引 '{token}'（应为非负整数）。",
                    $"Invalid entry index '{token}' (expected a non-negative integer)."));
            indices.Add(index);
        }
        var showProgress = ValidateOutputOptions(args);
        var quiet = args.Has("quiet");
        var password = ReadPassword(args, cancellation);
        var reporter = new ProgressPrinter(showProgress);
        using var engine = OpenEngine();
        try
        {
            engine.DeleteArchiveItems(
                archivePath,
                indices,
                control: cancellation.Control,
                progress: progress => reporter.Report(progress),
                password: password,
                encryptHeaders: args.Has("he") ? 1 : -1);
        }
        catch (HelloZipException ex) when (ex.Category == HelloZipErrorCategory.Cancelled)
        {
            throw;
        }
        catch (HelloZipException ex) when (IsPasswordFailure(ex))
        {
            throw new CliCredentialException(ex.Message);
        }
        finally
        {
            reporter.Complete();
        }
        if (!quiet)
            Console.WriteLine(L("已删除条目: ", "Deleted entries: ") + EscapeUntrustedText(archivePath));
        return ExitOk;
    }

    private static int RenameArchiveItem(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, MutationSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 3, "rn <archive> <index> <newRelativePath>");
        var archivePath = args.Positionals[0];
        RequireNonBlankPositional(archivePath, "归档路径不能为空。", "The archive path must not be empty.");
        if (!uint.TryParse(args.Positionals[1], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            throw new UsageException(L(
                $"无效的条目索引 '{args.Positionals[1]}'（应为非负整数）。",
                $"Invalid entry index '{args.Positionals[1]}' (expected a non-negative integer)."));
        var newRelativePath = args.Positionals[2];
        RequireNonBlankPositional(newRelativePath, "新的归档内路径不能为空。", "The new archive-relative path must not be empty.");
        ValidateArchiveRelativePathSyntax(newRelativePath);
        var showProgress = ValidateOutputOptions(args);
        var quiet = args.Has("quiet");
        var password = ReadPassword(args, cancellation);
        var reporter = new ProgressPrinter(showProgress);
        using var engine = OpenEngine();
        try
        {
            engine.RenameArchiveItem(
                archivePath,
                index,
                newRelativePath,
                control: cancellation.Control,
                progress: progress => reporter.Report(progress),
                password: password,
                encryptHeaders: args.Has("he") ? 1 : -1);
        }
        catch (HelloZipException ex) when (ex.Category == HelloZipErrorCategory.Cancelled)
        {
            throw;
        }
        catch (HelloZipException ex) when (IsPasswordFailure(ex))
        {
            throw new CliCredentialException(ex.Message);
        }
        finally
        {
            reporter.Complete();
        }
        if (!quiet)
            Console.WriteLine(L("已重命名条目: ", "Renamed entry: ") + EscapeUntrustedText(archivePath));
        return ExitOk;
    }

    private static int CombineVolumes(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, CombineSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "combine <first.001> [-o <output>]");
        var first = args.Positionals[0];
        if (string.IsNullOrWhiteSpace(first) || !first.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
            throw new UsageException(L(
                "请选择 .001 分卷文件：hz combine <volumes.001> [-o <output>]。",
                "Please select the .001 volume file: hz combine <volumes.001> [-o <output>]."));
        var output = args.Value("output");
        if (output is not null && string.IsNullOrWhiteSpace(output))
            throw new UsageException(L("选项 '-o' 的路径不能为空。", "The path for option '-o' must not be empty."));
        output ??= first[..^4];
        if (string.IsNullOrWhiteSpace(output) || output.EndsWith('\\') || output.EndsWith('/'))
            throw new UsageException(L("合并输出路径无效。", "The combine output path is invalid."));
        var showProgress = ValidateOutputOptions(args);
        var quiet = args.Has("quiet");
        var reporter = new ProgressPrinter(showProgress);
        try
        {
            FileSplitter.Combine(
                first,
                output,
                cancellation.Token,
                (processed, total, _) => reporter.Report(processed, total),
                control: cancellation.Control);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            throw new CliFailureException(ex.Message);
        }
        finally
        {
            reporter.Complete();
        }
        if (!quiet)
            Console.WriteLine(L("合并完成: ", "Combined: ") + EscapeUntrustedText(output));
        return ExitOk;
    }

    private static int HashFile(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, HashSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "h <file> [--algo ...]");
        RequireNonBlankPositional(args.Positionals[0], "文件路径不能为空。", "The file path must not be empty.");
        var algorithm = (args.Value("algo") ?? "sha256").Trim().ToLowerInvariant();
        var kind = algorithm switch
        {
            "crc32" => HashKind.Crc32,
            "crc64" => HashKind.Crc64,
            "sha1" => HashKind.Sha1,
            "sha256" => HashKind.Sha256,
            "blake3" => HashKind.Blake3,
            "xxhash64" or "xxh64" => HashKind.XxHash64,
            _ => throw new UsageException(L(
                $"未知哈希算法 '{algorithm}'（可选：crc32、crc64、sha1、sha256、blake3、xxhash64）。",
                $"Unknown hash algorithm '{algorithm}' (available: crc32, crc64, sha1, sha256, blake3, xxhash64).")),
        };
        var result = FileHasher.ComputeFile(args.Positionals[0], kind, cancellation.Token);
        Console.WriteLine($"{result.Hex}  {EscapeUntrustedText(args.Positionals[0])}");
        return ExitOk;
    }

    /// <summary>
    /// Splits the engine's space-delimited extension string for the JSON extensionList field.
    /// Keeps token order, drops empty entries, and maps an empty/whitespace string to an empty array.
    /// </summary>
    internal static string[] SplitExtensionList(string? extensions)
        => string.IsNullOrWhiteSpace(extensions)
            ? []
            : extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int ShowFormats(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, FormatsSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 0, "formats [--json]");
        cancellation.ThrowIfCancellationRequested();
        using var engine = OpenEngine();
        var formats = engine.GetFormats();
        var methods = engine.GetMethods();
        cancellation.ThrowIfCancellationRequested();
        if (args.Has("json"))
        {
            var model = new
            {
                schemaVersion = 1,
                abi = Engine.SupportedAbiVersion,
                formatCount = formats.Count,
                methodCount = methods.Count,
                formats = formats.Select(f => new
                {
                    index = f.Index,
                    name = f.Name,
                    extensions = f.Extension,
                    extensionList = SplitExtensionList(f.Extension),
                    canUpdate = f.CanUpdate,
                    flags = f.Flags,
                }).ToArray(),
                methods = methods.Select(m => new
                {
                    index = m.Index,
                    name = m.Name,
                    hasEncoder = m.HasEncoder,
                }).ToArray(),
            };
            Console.WriteLine(JsonSerializer.Serialize(model, JsonOptions));
            return ExitOk;
        }

        Console.WriteLine(L(
            $"双引擎能力: {formats.Count} 种格式 / {methods.Count} 种编解码器",
            $"Dual-engine capabilities: {formats.Count} formats / {methods.Count} codecs"));
        Console.WriteLine(L($"格式 ({formats.Count}):", $"Formats ({formats.Count}):"));
        foreach (var format in formats)
        {
            var writable = format.CanUpdate ? L("  [可写]", "  [writable]") : string.Empty;
            Console.WriteLine($"  {format.Name,-12}{writable}  ({format.Extension})");
        }
        Console.WriteLine(L($"编解码器 ({methods.Count}):", $"Codecs ({methods.Count}):"));
        foreach (var method in methods)
        {
            var encoder = method.HasEncoder ? L("  [可编码]", "  [encodable]") : string.Empty;
            Console.WriteLine($"  {method.Name,-12}{encoder}");
        }
        return ExitOk;
    }

    private static int ShowDiagnostics(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, DiagSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 0, "diag");
        cancellation.ThrowIfCancellationRequested();
        PrintDiagnostics();
        return ExitOk;
    }

    private static void PrintDiagnostics()
    {
        var engineDirectory = Path.Combine(AppContext.BaseDirectory, "engine");
        var zsPath = Path.Combine(engineDirectory, "7z.dll");
        var officialPath = Path.Combine(engineDirectory, "7z-official.dll");
        var zsSha = DiagnosticsReport.ComputeSha256(zsPath);
        var officialSha = DiagnosticsReport.ComputeSha256(officialPath);
        var snapshot = new DiagnosticsSnapshot
        {
            Version = VersionText(),
            AbiVersion = (int)Engine.SupportedAbiVersion,
            Runtime = RuntimeInformation.FrameworkDescription,
            OperatingSystem = RuntimeInformation.OSDescription,
            ZsBackendPath = zsPath,
            ZsBackendSha256 = zsSha ?? "(missing)",
            ZsBackendMatchesPin = zsSha is null
                ? null
                : string.Equals(zsSha, DiagnosticsReport.PinnedZsBackendSha256, StringComparison.OrdinalIgnoreCase),
            OfficialBackendPath = officialPath,
            OfficialBackendSha256 = officialSha ?? "(missing)",
            OfficialBackendMatchesPin = officialSha is null
                ? null
                : string.Equals(officialSha, DiagnosticsReport.PinnedOfficialBackendSha256, StringComparison.OrdinalIgnoreCase),
            ConfigLocation = "(CLI does not read a settings profile)",
            LogDirectory = "(CLI writes no log files)",
        };
        // Diagnostics embed local install paths and recent error text. Keep the report's
        // line structure, but escape control/bidi characters per line so terminal output
        // cannot be visually spoofed. (--json output is the only raw-text exception.)
        Console.Write(EscapeUntrustedMultilineText(DiagnosticsReport.Build(snapshot)));
    }

    private static IArchiveEngine OpenEngine()
    {
        return ArchiveEngineFactory.CreateDefault();
    }

    private static Func<string?>? PasswordProvider(string? password)
    {
        if (password is null) return null;
        var captured = password;
        return () => captured;
    }

    /// <summary>
    /// Resolves the password for a command. Priority: explicit <c>-p/--password</c>, then
    /// <c>--password-stdin</c> (one line from standard input), then the <c>HZ_PASSWORD</c>
    /// environment variable. The value is never echoed to stdout/stderr.
    /// </summary>
    private static uint ResolveEncoding(CliArguments args)
    {
        var raw = args.Value("encoding");
        if (raw is null)
            return ZipEncodingCatalog.Auto;
        if (!ZipEncodingCatalog.TryParse(raw, out var codePage))
        {
            var safe = DiagnosticsReport.Redact(raw);
            throw new UsageException(L(
                $"不支持的编码 '{safe}'。可用值：auto、utf-8、gbk、shift-jis、big5、euc-kr、cp437、windows-1252，或代码页 0/437/932/936/949/950/1252/65001。",
                $"Unsupported encoding '{safe}'. Allowed: auto, utf-8, gbk, shift-jis, big5, euc-kr, cp437, windows-1252, or code page 0/437/932/936/949/950/1252/65001."));
        }
        return codePage;
    }

    private static string? ReadPassword(CliArguments args, RunCancellation cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // Read and immediately remove HZ_PASSWORD from this process environment so a crash dump
        // or environment snapshot cannot retain the credential (CRED-04).
        var envPassword = Environment.GetEnvironmentVariable("HZ_PASSWORD");
        if (envPassword is not null)
            Environment.SetEnvironmentVariable("HZ_PASSWORD", null);
        string? password;
        if (args.Has("password"))
        {
            password = args.Value("password");
            if (string.IsNullOrEmpty(password))
                throw new UsageException(L("密码不能为空；无需密码时请省略 -p。", "Password must not be empty; omit -p when no password is needed."));
        }
        else if (args.Has("passwordStdin"))
        {
            cancellation.ThrowIfCancellationRequested();
            // Console.In.ReadLine can block indefinitely on an interactive terminal or an open
            // stdin pipe. Race it against the run cancellation token so the first Ctrl+C exits
            // gracefully with code 3; the abandoned background read ends with the process.
            var readTask = Task.Run(Console.In.ReadLine);
            try
            {
                password = readTask.WaitAsync(cancellation.Token).GetAwaiter().GetResult();
            }
            catch (Exception) when (cancellation.Token.IsCancellationRequested)
            {
                cancellation.ThrowIfCancellationRequested();
                throw;
            }
            cancellation.ThrowIfCancellationRequested();
            // A UTF-8 BOM (Windows PowerShell 5.1 Set-Content -Encoding UTF8, some editors)
            // decodes to U+FEFF at the start of the first line; it is not part of the password.
            if (!string.IsNullOrEmpty(password) && password[0] == '\uFEFF')
                password = password[1..];
            if (string.IsNullOrEmpty(password))
                throw new UsageException(L(
                    "未从标准输入读取到密码（--password-stdin 需要一行密码）。",
                    "No password was read from standard input (--password-stdin expects one line)."));
        }
        else
        {
            password = envPassword;
            if (string.IsNullOrEmpty(password))
            {
                cancellation.ThrowIfCancellationRequested();
                return null;
            }
        }
        if (password.Contains('\0'))
            throw new UsageException(L(
                "密码不能包含空字符（NUL）。",
                "Password must not contain a null character (NUL)."));
        if (password.Length > MaxPasswordLength)
            throw new UsageException(L(
                $"密码过长（最多 {MaxPasswordLength} 个字符）。",
                $"Password is too long (at most {MaxPasswordLength} characters)."));
        cancellation.ThrowIfCancellationRequested();
        return password;
    }

    private static string? NextAvailablePath(string path)
        => ArchiveWorkflowHelper.GetUniquePath(path, maxAttempts: 9999, fallbackToGuid: false);

    private static bool ValidateOutputOptions(CliArguments args)
    {
        var progress = args.Has("progress");
        if (progress && args.Has("quiet"))
            throw new UsageException(L(
                "--quiet 与 --progress 不能同时使用。",
                "--quiet and --progress cannot be used together."));
        return progress;
    }

    /// <summary>
    /// Writes an optional single-line progress indicator to stderr (stdout stays clean for
    /// machine-readable output). Disabled unless --progress is supplied.
    /// </summary>
    private sealed class ProgressPrinter
    {
        private readonly bool _enabled;
        private long _lastTick = long.MinValue / 2;
        private bool _active;

        public ProgressPrinter(bool enabled) => _enabled = enabled;

        public void Report(ArchiveProgress progress) => Report(progress.Completed, progress.Total);

        public void Report(ulong completed, ulong total)
        {
            if (!_enabled)
                return;
            var now = Environment.TickCount64;
            if (_active && now - _lastTick < 100 && (total == 0 || completed < total))
                return;
            _lastTick = now;
            var percent = total > 0 ? Math.Clamp(completed * 100.0 / total, 0, 100) : 0;
            Console.Error.Write("\r" + L("进度", "Progress") + $": {completed}/{total} ({percent:0}%)");
            _active = true;
        }

        public void Complete()
        {
            if (!_active)
                return;
            Console.Error.WriteLine();
            _active = false;
        }
    }

    private static string AppendOption(string options, string extra) =>
        string.IsNullOrEmpty(options) ? extra : options + ";" + extra;

    /// <summary>
    /// Escapes untrusted text for human-readable terminal output: C0/C1 control characters,
    /// Unicode format characters (including all bidi embeddings, overrides, isolates and
    /// marks: U+061C, U+200E/F, U+202A-E, U+2066-69, ...), and U+2028/U+2029 line/paragraph
    /// separators become \xNN / \uNNNN. This one helper is used for file paths and names in
    /// success, error, warning and diagnostic text. JSON output deliberately keeps raw
    /// strings so machine consumers receive the original values.
    /// </summary>
    private static string EscapeUntrustedText(string value)
        => EscapeUntrusted(value, preserveLineBreaks: false);

    /// <summary>Same escaping as <see cref="EscapeUntrustedText"/>, but keeps CR/LF so a
    /// multi-line report (for example diagnostics) retains its layout.</summary>
    private static string EscapeUntrustedMultilineText(string value)
        => EscapeUntrusted(value, preserveLineBreaks: true);

    private static string EscapeUntrusted(string value, bool preserveLineBreaks)
    {
        if (string.IsNullOrEmpty(value))
            return value;
        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (preserveLineBreaks && (c == '\r' || c == '\n'))
            {
                builder?.Append(c);
                continue;
            }
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            var escape = char.IsControl(c) ||
                         category == UnicodeCategory.Format ||
                         c == '\u2028' || c == '\u2029';
            if (!escape)
            {
                builder?.Append(c);
                continue;
            }
            builder ??= new StringBuilder(value.Length + 8).Append(value, 0, i);
            builder.Append(c <= 0xFF ? $"\\x{(int)c:X2}" : $"\\u{(int)c:X4}");
        }
        return builder?.ToString() ?? value;
    }

    private static string FormatTimestamp(long fileTime)
    {
        if (fileTime <= 0) return "-";
        try
        {
            return DateTime.FromFileTimeUtc(fileTime).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return "-";
        }
    }

    private static string? FormatIsoUtc(long fileTime)
    {
        if (fileTime <= 0) return null;
        try
        {
            return DateTime.FromFileTimeUtc(fileTime)
                .ToString("O", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string[] ReadFilesFromList(string listPath)
    {
        RequireNonBlankPositional(
            listPath,
            "--files-from 的路径不能为空。",
            "The path for --files-from must not be empty.");
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(listPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new UsageException(L(
                $"--files-from 路径无效：'{listPath}'。",
                $"The --files-from path is invalid: '{listPath}'."));
        }
        string text;
        try
        {
            var attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.Directory) != 0)
                throw new UsageException(L(
                    $"--files-from 路径指向目录：'{listPath}'。",
                    $"--files-from points to a directory: '{listPath}'."));
            UsageException SizeOutOfRange() => new(L(
                $"--files-from 路径清单大小超出允许范围（{listPath}）。",
                $"The --files-from path list size is out of range ({listPath})."));
            // Single handle, bounded read: the size limit and the decode share one stream, and
            // FileShare.Read blocks writers while it is held. Strict UTF-8 decoding runs without
            // BOM autodetection, so only an optional UTF-8 BOM is accepted (stripped below);
            // UTF-16/32 BOMs and invalid byte sequences fail as usage errors.
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFilesFromBytes)
                throw SizeOutOfRange();
            var expectedLength = checked((int)stream.Length);
            var bytes = new byte[expectedLength];
            var readTotal = 0;
            while (readTotal < expectedLength)
            {
                var read = stream.Read(bytes, readTotal, expectedLength - readTotal);
                if (read == 0)
                    break;
                readTotal += read;
            }
            if (readTotal == expectedLength)
            {
                var probe = new byte[1];
                if (stream.Read(probe, 0, 1) > 0)
                    throw SizeOutOfRange();
            }
            text = StrictUtf8.GetString(bytes, 0, readTotal);
        }
        catch (UsageException)
        {
            throw;
        }
        catch (DecoderFallbackException)
        {
            throw new UsageException(L(
                $"--files-from 路径清单不是有效的 UTF-8 文本：'{listPath}'。",
                $"The --files-from path list is not valid UTF-8 text: '{listPath}'."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new UsageException(L(
                $"无法读取 --files-from 路径清单（{ex.Message}）。",
                $"Could not read the --files-from path list ({ex.Message})."));
        }
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];
        var entries = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            if (line.Length == 0)
                continue;
            if (line[0] == '#')
                continue;
            if (line.Length > MaxFilesFromPathLength || line.Contains('\0') || string.IsNullOrWhiteSpace(line))
                throw new UsageException(L(
                    $"--files-from 路径清单包含无效路径条目：'{listPath}'。",
                    $"The --files-from path list contains an invalid path entry: '{listPath}'."));
            entries.Add(line);
            if (entries.Count > MaxFilesFromEntries)
                throw new UsageException(L(
                    $"--files-from 路径清单条目过多（最多 {MaxFilesFromEntries} 条）。",
                    $"--files-from path list contains too many entries (at most {MaxFilesFromEntries})."));
        }
        if (entries.Count == 0)
            throw new UsageException(L(
                $"--files-from 路径清单为空：'{listPath}'。",
                $"The --files-from path list is empty: '{listPath}'."));
        return entries.ToArray();
    }

    private static bool IsPasswordFailure(HelloZipException exception)
        => exception.Category is HelloZipErrorCategory.Credential or HelloZipErrorCategory.Cancelled
           || CredentialErrors.IsPasswordFailure(exception);

    private static bool IsCredentialFailureForArchive(HelloZipException exception, IArchiveSession archive)
    {
        if (IsPasswordFailure(exception))
            return true;
        if (exception.HResultCode != ErrorSemantics.HResultFileCorrupt)
            return false;
        try
        {
            var hasEncrypted = archive.HeadersEncrypted || archive.GetEntries().Any(entry => entry.IsEncrypted);
            return CredentialErrors.IsCredentialFailure(exception, hasEncrypted);
        }
        catch
        {
            return false;
        }
    }

    private static void RequirePositionals(CliArguments args, int count, string usage)
    {
        if (args.Positionals.Count != count)
            throw new UsageException(L(
                $"参数数量不正确。用法：hz {usage}",
                $"Incorrect number of arguments. Usage: hz {usage}"));
    }

    private static void RequireNonBlankPositional(string value, string zhError, string enError)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new UsageException(L(zhError, enError));
    }

    /// <summary>
    /// Pure syntax validation of an archive-relative target path using the shared Core
    /// PathNameRules table. Conflicts that depend on archive contents (duplicate paths,
    /// file/directory tree conflicts, directory into its own descendant) stay engine errors.
    /// </summary>
    private static void ValidateArchiveRelativePathSyntax(string path)
    {
        var invalid = path[0] is '/' or '\\';
        if (!invalid)
        {
            foreach (var segment in path.Split('/', '\\'))
            {
                if (!PathNameRules.IsValidSubfolderName(segment))
                {
                    invalid = true;
                    break;
                }
            }
        }
        if (invalid)
            throw new UsageException(L(
                $"新的归档内路径不合法：'{path}'。",
                $"The new archive-relative path is invalid: '{path}'."));
    }

    private static string VersionText()
    {
        var version = typeof(CliApplication).Assembly.GetName().Version;
        return version is null ? "unknown" : version.ToString(3);
    }

    private static Dictionary<string, (string Canonical, bool TakesValue)> Specs(
        params (string Name, string Canonical, bool TakesValue)[] entries)
    {
        var specs = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        foreach (var entry in entries)
            specs[entry.Name] = (entry.Canonical, entry.TakesValue);
        return specs;
    }

    private static void PrintHelp()
    {
        if (CliText.IsEnglish)
        {
            Console.WriteLine(
                """
                HelloZip standalone command-line tool hz

                Usage:
                  hz l <archive> [-p <pwd>] [--encoding <cp|name>] [--json]
                      List archive entries; --json prints machine-readable JSON.
                  hz t <archive> [-p <pwd>] [--encoding <cp|name>] [--quiet|--progress]
                      Test archive integrity.
                  hz x <archive> [-o <dir>] [-p <pwd>] [--encoding <cp|name>] [--strip]
                       [--overwrite|--skip|--rename] [--quiet|--progress]
                      Extract (default output: current directory). If targets exist, choose one of --overwrite, --skip, or --rename.
                  hz a <output> <inputs...> [-f <fmt>] [-m <method>] [-l <level>]
                       [-d <dict>] [-t <threads>] [-v <vol>] [-p <pwd>]
                       [--he] [--append] [--overwrite] [--files-from <file>] [--quiet|--progress]
                      Create or append an archive; without -f the format is inferred from the output extension (7z when unknown).
                      Stream formats wrap directories or multiple inputs in .tar first, then compress to .tar.<ext>.
                  hz d <archive> <index>... [-p <pwd>] [--he] [--quiet|--progress]
                      Delete entries by index from a 7z/zip archive (atomic rewrite).
                  hz rn <archive> <index> <newRelativePath> [-p <pwd>] [--he] [--quiet|--progress]
                      Rename one entry (or a directory prefix) in a 7z/zip archive.
                  hz combine <first.001> [-o <output>] [--quiet|--progress]
                      Combine split volumes; validates the .hz-parts.json manifest and SHA-256 when present.
                  hz h <file> [--algo crc32|crc64|sha1|sha256|blake3|xxhash64]
                      Compute a file hash (default sha256) and print "<hex>  <path>".
                  hz formats [--json]
                      List merged capabilities of the dual 7-Zip engines (official + ZS).
                  hz diag
                      Print version, ABI, backend paths/SHA-256 pins, runtime and OS (same as --version --verbose).
                  hz --version [--verbose]
                      Show version (with --verbose also print diagnostics).

                Conventions:
                  --            End option parsing; all following tokens are paths.
                  -p <pwd>      Password; prefer --password-stdin or HZ_PASSWORD to keep it out of command history.
                  --password-stdin  Read one password line from standard input.
                  HZ_PASSWORD   Password from the environment (used when neither -p nor --password-stdin is given).
                  --lang zh|en  Select output language (default: zh).
                  --quiet       Suppress success status messages and progress (exit codes still report results).
                  --progress    Print a compact progress indicator to stderr (cannot be combined with --quiet).
                  --encoding <cp|name>  Decode legacy ZIP entry names with the given code page (l/t/x only): auto, utf-8, gbk, shift-jis, big5, euc-kr, cp437, windows-1252, or 0/437/932/936/949/950/1252/65001.
                  --files-from <file>  Only for a: read additional input paths from a UTF-8 text file (one path per line).
                  Repeated options  Each option may be given at most once; short/long aliases (for example -o and --output)
                                are the same option. Repeating one is a usage error (exit 2); values are never silently overwritten.
                  Top-level help/version  help accepts no extra arguments; --version accepts at most one --verbose
                                (hz --version --verbose works; --help --help and --version --verbose --verbose exit 2).
                                Extra trailing arguments after help/version are usage errors, never silently ignored.
                  Text output   Human-readable stdout/stderr (success, errors, warnings, diagnostics) escapes control and
                                bidirectional format characters in untrusted text such as file names as \xNN or \uNNNN.
                                --json deliberately keeps raw string values; JSON consumers must handle them as untrusted data.
                  -h, --help    Show this help.
                  Exit codes: 0 success; 1 operation/test failure; 2 usage error; 3 missing or wrong password, or cancelled.

                Examples:
                  hz a backup.7z "Project folder" -m LZMA2 -l 5
                  hz a bundle.tar.zst .\folder -f zstd -l 5
                  hz x backup.7z -o restored --strip
                  hz d backup.7z 3 5
                  hz rn backup.7z 1 "docs/readme.md"
                  hz combine backup.7z.001 -o backup-restored.7z
                  hz a -- -dash.zip "-dash input.txt"
                """);
            return;
        }
        Console.WriteLine(
            """
            HelloZip 独立命令行工具 hz

            用法:
              hz l <archive> [-p <pwd>] [--encoding <编码>] [--json]
                  列出归档条目；--json 输出机器可读 JSON。
              hz t <archive> [-p <pwd>] [--encoding <编码>] [--quiet|--progress]
                  校验归档完整性。
              hz x <archive> [-o <dir>] [-p <pwd>] [--encoding <编码>] [--strip]
                   [--overwrite|--skip|--rename] [--quiet|--progress]
                  解压（默认输出到当前目录）。目标已存在时必须三选一：覆盖、跳过或自动重命名。
              hz a <output> <inputs...> [-f <fmt>] [-m <method>] [-l <level>]
                   [-d <dict>] [-t <threads>] [-v <vol>] [-p <pwd>]
                   [--he] [--append] [--overwrite] [--files-from <file>] [--quiet|--progress]
                  创建或追加归档；未指定 -f 时按输出扩展名推断（未知则用 7z）。
                  流格式遇到目录或多文件输入时，自动先打包为 .tar 再压缩为 .tar.<ext>。
              hz d <archive> <index>... [-p <pwd>] [--he] [--quiet|--progress]
                  按索引删除 7z/zip 归档中的条目（原子重写）。
              hz rn <archive> <index> <newRelativePath> [-p <pwd>] [--he] [--quiet|--progress]
                  重命名 7z/zip 归档中的单个条目（或目录前缀）。
              hz combine <first.001> [-o <output>] [--quiet|--progress]
                  合并分卷；存在 .hz-parts.json 清单时校验卷数、逐卷长度与 SHA-256。
              hz h <file> [--algo crc32|crc64|sha1|sha256|blake3|xxhash64]
                  计算文件哈希（默认 sha256），输出 "<hex>  <path>"。
              hz formats [--json]
                  列出当前双 7-Zip 引擎（官方 + ZS）的合并格式/编解码器能力。
              hz diag
                  输出版本、ABI、后端路径/SHA-256 固定值与运行时/系统信息（等同 --version --verbose）。
              hz --version [--verbose]
                  显示版本；加 --verbose 同时输出诊断信息。

            约定:
              --            终止选项解析；之后的 - 开头参数一律视为路径。
              -p <pwd>      密码；推荐改用 --password-stdin 或 HZ_PASSWORD，避免在命令行历史中暴露。
              --password-stdin  从标准输入读取一行密码（去除行尾换行）。
              HZ_PASSWORD   环境变量密码（未指定 -p 与 --password-stdin 时使用）。
              --lang zh|en  选择输出语言（默认 zh）。
              --quiet       静默模式：不输出成功状态与进度（退出码仍表示结果）。
              --progress    向 stderr 输出紧凑进度（不能与 --quiet 同时使用）。
              --encoding <编码>  l/t/x 专用：按指定代码页解码传统 ZIP 条目名（auto、utf-8、gbk、shift-jis、big5、euc-kr、cp437、windows-1252，或 0/437/932/936/949/950/1252/65001）。
              --files-from <file>  仅 a 子命令：从 UTF-8 文本文件读取额外输入路径（每行一个路径）。
              重复选项      每个选项最多指定一次；短/长别名（如 -o 与 --output）视为同一选项，重复给出按用法错误退出 2，
                            不会静默覆盖先前的值。
              顶层 help/version  help 不接受额外参数；--version 最多可跟一次 --verbose（--version --verbose 仍有效；
                            --help --help 与 --version --verbose --verbose 均按用法错误退出 2）；尾部多余参数一律报错而非忽略。
              文本输出      人类可读的 stdout/stderr（成功、错误、警告、诊断）会把文件名等不可信文本中的控制字符与
                            双向格式字符转义为 \xNN 或 \uNNNN；--json 有意保留原始字符串，JSON 消费方须按不可信数据处理。
              -h, --help    显示本帮助。
              退出码: 0 成功；1 操作/校验失败；2 参数错误；3 缺少密码、密码错误或取消。

            示例:
              hz a backup.7z "项目 目录" -m LZMA2 -l 5
              hz a bundle.tar.zst .\folder -f zstd -l 5
              hz x backup.7z -o restored --strip
              hz d backup.7z 3 5
              hz rn backup.7z 1 "docs/readme.md"
              hz combine backup.7z.001 -o backup-restored.7z
              hz a -- -dash.zip "-dash input.txt"
            """);
    }
}
