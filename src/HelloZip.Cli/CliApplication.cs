using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HelloZip.Core;
using HelloZip.Core.Diagnostics;
using HelloZip.Core.Utilities;

namespace HelloZip.Cli;

internal static partial class CliApplication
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
        ("-f", "format", true), ("--format", "format", true),
        ("--json", "json", false), ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> TestSpecs = Specs(
        ("-p", "password", true), ("--password", "password", true),
        ("--password-stdin", "passwordStdin", false),
        ("--encoding", "encoding", true),
        ("-f", "format", true), ("--format", "format", true),
        ("--quiet", "quiet", false), ("--progress", "progress", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> ExtractSpecs = Specs(
        ("-o", "output", true), ("--output", "output", true),
        ("-p", "password", true), ("--password", "password", true),
        ("--password-stdin", "passwordStdin", false),
        ("--encoding", "encoding", true),
        ("-f", "format", true), ("--format", "format", true),
        ("--allow-large", "allowLarge", false),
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

    /// <summary>
    /// Explicit open-handler override for l/t/x. Null keeps automatic safe-archive probing;
    /// a non-null value is validated against the live engine format table before opening.
    /// </summary>
    private static string? ResolveOpenFormat(CliArguments args)
    {
        if (!args.Has("format"))
            return null;
        var value = args.Value("format");
        if (string.IsNullOrWhiteSpace(value))
            throw new UsageException(L("选项 '--format' 的格式名不能为空。", "The format name for option '--format' must not be empty."));
        return value.Trim();
    }

    private static string? ValidateOpenFormat(IArchiveEngine engine, string? formatName)
    {
        if (formatName is null)
            return null;
        if (engine.GetFormats().Any(format =>
                string.Equals(format.Name, formatName, StringComparison.OrdinalIgnoreCase)))
            return formatName;
        throw new UsageException(L(
            $"未知格式 '{formatName}'；请用 'hz formats' 查看可用格式名。",
            $"Unknown format '{formatName}'; use 'hz formats' to list available format names."));
    }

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

}
