using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using HelloZip.Core;
using HelloZip.Core.Diagnostics;
using HelloZip.Core.Utilities;

namespace HelloZip.Cli;

internal static partial class CliApplication
{
    private static int ListArchive(string[] tokens, RunCancellation cancellation)
    {
        var args = CliArguments.Parse(tokens, ListSpecs);
        if (args.Has("help")) { PrintHelp(); return ExitOk; }
        RequirePositionals(args, 1, "l <archive>");
        RequireNonBlankPositional(args.Positionals[0], "归档路径不能为空。", "The archive path must not be empty.");
        var codePage = ResolveEncoding(args);
        var formatName = ResolveOpenFormat(args);
        cancellation.ThrowIfCancellationRequested();
        var password = ReadPassword(args, cancellation);
        using var engine = OpenEngine();
        formatName = ValidateOpenFormat(engine, formatName);
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password), codePage, formatName);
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
        var formatName = ResolveOpenFormat(args);
        var showProgress = ValidateOutputOptions(args);
        var quiet = args.Has("quiet");
        var reporter = new ProgressPrinter(showProgress);
        var password = ReadPassword(args, cancellation);
        using var engine = OpenEngine();
        formatName = ValidateOpenFormat(engine, formatName);
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password), codePage, formatName);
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
        var formatName = ResolveOpenFormat(args);
        var allowLarge = args.Has("allowLarge");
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
        formatName = ValidateOpenFormat(engine, formatName);
        using var archive = engine.OpenArchive(args.Positionals[0], PasswordProvider(password), codePage, formatName);
        try
        {
            archive.Extract(destination, new ExtractOptions
            {
                Control = cancellation.Control,
                StripSingleTopFolder = args.Has("strip"),
                AllowLarge = allowLarge,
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
        catch (HelloZipException ex) when (ex.HResultCode == ErrorSemantics.HResultExtractPolicyLimit && !allowLarge)
        {
            throw new CliFailureException(L(
                $"解压内容超过默认安全限制：{ex.Message}\n如需继续，请显式添加 --allow-large。",
                $"Extraction exceeds the default safety limits: {ex.Message}\nPass --allow-large to override."));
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
            format, levelText, method, dictionary, threads,
            solid: ArchiveOptionBuilder.GetDefaultSolid(format, method),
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
            "md5" => HashKind.Md5,
            "sha512" or "sha-512" => HashKind.Sha512,
            "blake3" => HashKind.Blake3,
            "xxhash64" or "xxh64" => HashKind.XxHash64,
            _ => throw new UsageException(L(
                $"未知哈希算法 '{algorithm}'（可选：crc32、crc64、sha1、sha256、md5、sha512、blake3、xxhash64）。",
                $"Unknown hash algorithm '{algorithm}' (available: crc32, crc64, sha1, sha256, md5, sha512, blake3, xxhash64).")),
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
        var zsPath = Path.Combine(engineDirectory, "HelloZip.Codecs.dll");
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
            ZsBackendMatchesPin = null,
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

}
