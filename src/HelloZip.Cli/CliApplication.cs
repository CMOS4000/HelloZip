using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using HelloZip.Core;
using HelloZip.Core.Utilities;

namespace HelloZip.Cli;

internal static class CliApplication
{
    private const int ExitOk = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;
    private const int ExitPassword = 3;
    private const int MaxPasswordLength = 4096;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> ListSpecs = Specs(
        ("-p", "password", true), ("--password", "password", true),
        ("--json", "json", false), ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> TestSpecs = Specs(
        ("-p", "password", true), ("--password", "password", true),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> ExtractSpecs = Specs(
        ("-o", "output", true), ("--output", "output", true),
        ("-p", "password", true), ("--password", "password", true),
        ("--strip", "strip", false), ("--overwrite", "overwrite", false),
        ("--skip", "skip", false), ("--rename", "rename", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> AddSpecs = Specs(
        ("-f", "format", true), ("--format", "format", true),
        ("-m", "method", true), ("--method", "method", true),
        ("-l", "level", true), ("--level", "level", true),
        ("-d", "dict", true), ("--dict", "dict", true),
        ("-t", "threads", true), ("--threads", "threads", true),
        ("-v", "volume", true), ("--volume", "volume", true),
        ("-p", "password", true), ("--password", "password", true),
        ("--he", "he", false), ("--append", "append", false),
        ("--overwrite", "overwrite", false),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> HashSpecs = Specs(
        ("--algo", "algo", true), ("-a", "algo", true),
        ("-h", "help", false), ("--help", "help", false));

    private static readonly Dictionary<string, (string Canonical, bool TakesValue)> FormatsSpecs = Specs(
        ("--json", "json", false), ("-h", "help", false), ("--help", "help", false));

    /// <summary>Compound output suffixes that promise a TAR layer inside a single-stream codec.</summary>
    private static readonly string[] TarWrappedOutputSuffixes =
    [
        ".tar.zst", ".tar.zstd", ".tar.gz", ".tar.gzip", ".tar.bz2", ".tar.bzip2",
        ".tar.xz", ".tar.br", ".tar.brotli", ".tar.lz4", ".tar.lz5", ".tar.liz",
    ];

    /// <summary>
    /// True when the output name explicitly asks for TAR wrapping (for example "bundle.tar.zst").
    /// Such a name must contain a real TAR layer even for a single regular input file (HZ-15).
    /// </summary>
    internal static bool OutputNameRequestsTar(string? outputPath)
    {
        var name = Path.GetFileName(outputPath ?? string.Empty);
        return TarWrappedOutputSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    public static int Run(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                PrintHelp();
                return ExitUsage;
            }
            var command = args[0].ToLowerInvariant();
            if (command is "-h" or "--help" or "help")
            {
                PrintHelp();
                return ExitOk;
            }
            if (command is "-v" or "--version" or "version")
            {
                Console.WriteLine("hz " + VersionText());
                return ExitOk;
            }
            var rest = args.Skip(1).ToArray();
            return command switch
            {
                "l" => ListArchive(rest),
                "t" => TestArchive(rest),
                "x" => ExtractArchive(rest),
                "a" => AddArchive(rest),
                "h" => HashFile(rest),
                "formats" => ShowFormats(rest),
                _ => throw new UsageException($"未知子命令 '{args[0]}'。"),
            };
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine("hz: " + ex.Message);
            Console.Error.WriteLine("使用 'hz --help' 查看用法。");
            return ExitUsage;
        }
        catch (CliFailureException ex)
        {
            Console.Error.WriteLine("hz: " + ex.Message);
            return ExitFailure;
        }
        catch (CliCredentialException ex)
        {
            Console.Error.WriteLine("hz: " + ex.Message);
            return ExitPassword;
        }
        catch (HelloZipException ex)
        {
            Console.Error.WriteLine("hz: " + ex.Message);
            return IsPasswordFailure(ex) ? ExitPassword : ExitFailure;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("hz: " + ex.Message);
            return ExitFailure;
        }
    }

    private static int ListArchive(string[] tokens)
    {
        var args = CliArguments.Parse(tokens, ListSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "l <archive>");
        var password = ReadPassword(args);
        using var engine = OpenEngine();
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password));
        var entries = archive.GetEntries();
        if (args.Has("json"))
        {
            var model = new
            {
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
                }).ToArray(),
            };
            Console.WriteLine(JsonSerializer.Serialize(model, JsonOptions));
            return ExitOk;
        }

        Console.WriteLine($"格式: {archive.FormatName} | 后端: {archive.BackendName} | 条目: {archive.Count}");
        Console.WriteLine($"{"类型",-4} {"大小",16} {"修改时间",16}  路径");
        foreach (var entry in entries)
        {
            var flags = entry.IsDirectory ? "d" : "-";
            if (entry.IsEncrypted) flags += "e";
            Console.WriteLine($"{flags,-4} {entry.Size,16} {FormatTimestamp(entry.MTimeUtcFileTime),16}  {entry.RelativePath}");
        }
        return ExitOk;
    }

    private static int TestArchive(string[] tokens)
    {
        var args = CliArguments.Parse(tokens, TestSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "t <archive>");
        var password = ReadPassword(args);
        using var engine = OpenEngine();
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password));
        try
        {
            archive.Test(new ExtractOptions
            {
                Callbacks = new ArchiveCallbacks { PasswordProvider = PasswordProvider(password) },
            });
        }
        catch (HelloZipException ex) when (IsCredentialFailureForArchive(ex, archive))
        {
            throw new CliCredentialException(ex.Message);
        }
        Console.WriteLine("校验通过: " + args.Positionals[0]);
        return ExitOk;
    }

    private static int ExtractArchive(string[] tokens)
    {
        var args = CliArguments.Parse(tokens, ExtractSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "x <archive> [-o <dir>]");
        var password = ReadPassword(args);
        var output = args.Value("output");
        if (output is not null && string.IsNullOrWhiteSpace(output)) throw new UsageException("选项 '-o' 的目录不能为空。");
        var policies = (args.Has("overwrite") ? 1 : 0) + (args.Has("skip") ? 1 : 0) + (args.Has("rename") ? 1 : 0);
        if (policies > 1)
            throw new UsageException("--overwrite、--skip、--rename 只能选择其中一个。");

        var conflict = false;
        var renameFailed = false;
        var destination = output ?? ".";
        var overwrite = args.Has("overwrite");
        var skip = args.Has("skip");
        var rename = args.Has("rename");
        var callbacks = new ArchiveCallbacks
        {
            PasswordProvider = PasswordProvider(password),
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
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password));
        try
        {
            archive.Extract(destination, new ExtractOptions
            {
                StripSingleTopFolder = args.Has("strip"),
                Callbacks = callbacks,
            });
        }
        catch (HelloZipException) when (conflict || renameFailed)
        {
            throw new CliFailureException(ConflictMessage(renameFailed));
        }
        catch (HelloZipException ex) when (IsCredentialFailureForArchive(ex, archive))
        {
            throw new CliCredentialException(ex.Message);
        }
        if (conflict || renameFailed)
            throw new CliFailureException(ConflictMessage(renameFailed));
        Console.WriteLine("解压完成: " + destination);
        return ExitOk;
    }

    private static string ConflictMessage(bool renameFailed) => renameFailed
        ? "已存在目标文件，且无法生成可用的重命名路径；请改用其他覆盖策略或手动清理目标目录。"
        : "目标文件已存在；请使用 --overwrite、--skip 或 --rename 明确选择处理方式。";

    private static int AddArchive(string[] tokens)
    {
        var args = CliArguments.Parse(tokens, AddSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        if (args.Positionals.Count < 2)
            throw new UsageException("a 需要输出路径和至少一个输入路径：hz a <output> <inputs...>。");

        var output = args.Positionals[0];
        var inputs = args.Positionals.Skip(1).ToArray();
        if (string.IsNullOrWhiteSpace(output))
            throw new UsageException("输出路径不能为空。");
        var rawFormat = args.Value("format");
        var format = rawFormat is null
            ? ArchiveWorkflowHelper.InferFormat(output)
            : ArchiveOptionBuilder.NormalizeFormatKey(rawFormat);
        var formatInfo = ArchiveOptionBuilder.GetFormatInfo(format)
            ?? throw new UsageException(
                $"不支持的输出格式 '{rawFormat}'。可写格式：{string.Join(", ", ArchiveOptionBuilder.WritableFormats.Select(f => f.Name))}。");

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
                throw new UsageException($"格式 '{format}' 不支持方法 '{rawMethod}'。");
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
            levelText = level.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            throw new UsageException($"无效的压缩等级 '{rawLevel}'（应为 0..22 的整数）。");
        }

        var dictionary = args.Value("dict");
        if (dictionary is not null && string.IsNullOrWhiteSpace(dictionary)) throw new UsageException("选项 '-d' 的值不能为空。");
        // The value is embedded into the ';'-delimited engine option string: reject separator /
        // newline injection (for example "16m;append=1") before any file is opened (HZ-13).
        if (dictionary is not null && !ArchiveOptionBuilder.IsValidDictionaryValue(dictionary))
            throw new UsageException($"无效的字典大小 '{dictionary}'：应为正整数，可带 k/m/g/t 后缀（如 16m），且不能包含分号或换行。");
        var volume = args.Value("volume");
        if (volume is not null && string.IsNullOrWhiteSpace(volume)) throw new UsageException("选项 '-v' 的值不能为空。");
        if (volume is not null && !ArchiveOptionBuilder.IsValidVolumeValue(volume))
            throw new UsageException($"无效的分卷大小 '{volume}'：应为正整数，可带 k/m/g/t 后缀（如 16m）或 off/none/0，且不能包含分号或换行。");

        string? threads = null;
        var rawThreads = args.Value("threads");
        if (rawThreads is not null)
        {
            if (!int.TryParse(rawThreads, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedThreads) ||
                parsedThreads is < 1 or > 256)
                throw new UsageException($"无效的线程数 '{rawThreads}'（应为 1..256 的整数）。");
            threads = parsedThreads.ToString(CultureInfo.InvariantCulture);
        }

        var password = ReadPassword(args);
        if (password is not null && !formatInfo.SupportsPassword)
            throw new UsageException($"格式 '{format}' 不支持密码加密。");
        var encryptHeaders = args.Has("he");
        if (encryptHeaders)
        {
            if (format != "7z") throw new UsageException("--he 仅支持 7z 归档。");
            if (password is null) throw new UsageException("--he 需要同时用 -p 提供密码。");
        }
        var append = args.Has("append");
        var overwrite = args.Has("overwrite");
        if (append && overwrite)
            throw new UsageException("--append 与 --overwrite 不能同时使用。");
        if (append && !formatInfo.SupportsAppend)
            throw new UsageException($"格式 '{format}' 不支持追加，不能使用 --append。");
        if (volume is not null && (append || overwrite))
            throw new UsageException("-v 分卷不能与 --append 或 --overwrite 同时使用。");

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
        if (needsTar && !overwrite && !append && (File.Exists(output) || Directory.Exists(output)))
            throw new CliFailureException($"输出文件 '{output}' 已存在；如需替换请指定 --overwrite。");
        var tempTarParent = Path.Combine(Path.GetTempPath(), "HelloZip", "Cli");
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
            }));
        Console.WriteLine((append ? "追加完成: " : "已创建: ") + output);
        return ExitOk;
    }

    private static int HashFile(string[] tokens)
    {
        var args = CliArguments.Parse(tokens, HashSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "h <file> [--algo ...]");
        var algorithm = (args.Value("algo") ?? "sha256").Trim().ToLowerInvariant();
        var kind = algorithm switch
        {
            "crc32" => HashKind.Crc32,
            "crc64" => HashKind.Crc64,
            "sha1" => HashKind.Sha1,
            "sha256" => HashKind.Sha256,
            "blake3" => HashKind.Blake3,
            "xxhash64" or "xxh64" => HashKind.XxHash64,
            _ => throw new UsageException(
                $"未知哈希算法 '{algorithm}'（可选：crc32、crc64、sha1、sha256、blake3、xxhash64）。"),
        };
        var result = FileHasher.ComputeFile(args.Positionals[0], kind);
        Console.WriteLine($"{result.Hex}  {args.Positionals[0]}");
        return ExitOk;
    }

    private static int ShowFormats(string[] tokens)
    {
        var args = CliArguments.Parse(tokens, FormatsSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 0, "formats [--json]");
        using var engine = OpenEngine();
        var formats = engine.GetFormats();
        var methods = engine.GetMethods();
        if (args.Has("json"))
        {
            var model = new
            {
                abi = Engine.SupportedAbiVersion,
                formatCount = formats.Count,
                methodCount = methods.Count,
                formats = formats.Select(f => new
                {
                    index = f.Index,
                    name = f.Name,
                    extensions = f.Extension,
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

        Console.WriteLine($"双引擎能力: {formats.Count} 种格式 / {methods.Count} 种编解码器");
        Console.WriteLine($"格式 ({formats.Count}):");
        foreach (var format in formats)
        {
            var writable = format.CanUpdate ? "  [可写]" : string.Empty;
            Console.WriteLine($"  {format.Name,-12}{writable}  ({format.Extension})");
        }
        Console.WriteLine($"编解码器 ({methods.Count}):");
        foreach (var method in methods)
        {
            var encoder = method.HasEncoder ? "  [可编码]" : string.Empty;
            Console.WriteLine($"  {method.Name,-12}{encoder}");
        }
        return ExitOk;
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

    private static string? ReadPassword(CliArguments args)
    {
        var password = args.Value("password");
        if (password is null) return null;
        if (password.Length == 0) throw new UsageException("密码不能为空；无需密码时请省略 -p。");
        if (password.Length > MaxPasswordLength)
            throw new UsageException($"密码过长（最多 {MaxPasswordLength} 个字符）。");
        return password;
    }

    private static string? NextAvailablePath(string path)
        => ArchiveWorkflowHelper.GetUniquePath(path, maxAttempts: 9999, fallbackToGuid: false);

    private static string AppendOption(string options, string extra) =>
        string.IsNullOrEmpty(options) ? extra : options + ";" + extra;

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

    private static bool IsPasswordFailure(HelloZipException exception)
    {
        // E_ABORT is used by the native engine when a required password callback is missing
        // or cancelled; the CLI has no interactive cancel path, so this is a credential failure.
        if (exception.HResultCode == unchecked((int)0x80004004))
            return true;
        if (exception.HResultCode != unchecked((int)0x80070005))
            return false;
        // E_ACCESSDENIED is also a normal filesystem error (ACL-denied destination, read-only
        // target, etc.). Only errors that actually mention a password/encryption are mapped to
        // exit code 3; ordinary file access failures stay operation failures (exit code 1).
        return HasNativePasswordPhrase(exception.Message);
    }

    private static bool IsCredentialFailureForArchive(HelloZipException exception, IArchiveSession archive)
    {
        if (IsPasswordFailure(exception))
            return true;
        // 7-Zip reports a wrong password on data-only encrypted 7z archives as a generic
        // data error (0x80070570) instead of E_ACCESSDENIED. Only apply this interpretation
        // when the opened archive actually has encrypted items or headers.
        if (exception.HResultCode != unchecked((int)0x80070570))
            return false;
        try
        {
            return archive.HeadersEncrypted || archive.GetEntries().Any(entry => entry.IsEncrypted);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasNativePasswordPhrase(string message)
    {
        // Strip single-quoted paths so directory/file names such as "wrong password"
        // never masquerade as authentication failures.
        var sanitized = System.Text.RegularExpressions.Regex.Replace(message, @"'[^']*'", "''");
        if (sanitized.Contains("Could not safely create destination directory", StringComparison.OrdinalIgnoreCase) ||
            sanitized.Contains("Could not safely access parent directory", StringComparison.OrdinalIgnoreCase) ||
            sanitized.Contains("Could not replace destination file", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var phrase in new[]
                 {
                     "wrong password",
                     "needs a password",
                     "password was rejected",
                     "has encrypted items",
                     "a password is required",
                     "supplied password",
                     "verifying the archive password",
                 })
        {
            if (sanitized.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void RequirePositionals(CliArguments args, int count, string usage)
    {
        if (args.Positionals.Count != count)
            throw new UsageException($"参数数量不正确。用法：hz {usage}");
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
        Console.WriteLine(
            """
            HelloZip 独立命令行工具 hz

            用法:
              hz l <archive> [-p <pwd>] [--json]
                  列出归档条目；--json 输出机器可读 JSON。
              hz t <archive> [-p <pwd>]
                  校验归档完整性。
              hz x <archive> [-o <dir>] [-p <pwd>] [--strip]
                   [--overwrite|--skip|--rename]
                  解压（默认输出到当前目录）。目标已存在时必须三选一：覆盖、跳过或自动重命名。
              hz a <output> <inputs...> [-f <fmt>] [-m <method>] [-l <level>]
                   [-d <dict>] [-t <threads>] [-v <vol>] [-p <pwd>]
                   [--he] [--append] [--overwrite]
                  创建或追加归档；未指定 -f 时按输出扩展名推断（未知则用 7z）。
                  流格式遇到目录或多文件输入时，自动先打包为 .tar 再压缩为 .tar.<ext>。
              hz h <file> [--algo crc32|crc64|sha1|sha256|blake3|xxhash64]
                  计算文件哈希（默认 sha256），输出 "<hex>  <path>"。
              hz formats [--json]
                  列出当前双 7-Zip 引擎（官方 + ZS）的合并格式/编解码器能力。
              hz --version
                  显示版本。

            约定:
              --            终止选项解析；之后的 - 开头参数一律视为路径。
              -p <pwd>      密码；推荐从受保护脚本或环境提供，避免在命令行历史中暴露。
              -h, --help    显示本帮助。
              退出码: 0 成功；1 操作/校验失败；2 参数错误；3 密码错误或取消。

            示例:
              hz a backup.7z "项目 目录" -m LZMA2 -l 5
              hz a bundle.tar.zst .\folder -f zstd -l 5
              hz x backup.7z -o restored --strip
              hz a -- -dash.zip "-dash input.txt"
            """);
    }
}
