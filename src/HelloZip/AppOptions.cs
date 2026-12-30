using System.IO;
using System.Text;
using HelloZip.Core.Diagnostics;
using HelloZip.Services;

namespace HelloZip;

public enum CliCommand
{
    None,
    Open,
    Compress,
    Extract,
    Test,
    Hash,
    SmartExtract,
    SmartExtractToFolder,
    ExtractHere,
    ExtractToFolder,
    CompressZip,
    Compress7z,
}

public sealed record AppOptions(
    bool SelfTest,
    string SelfTestReportPath,
    string? ScreenshotPath,
    string? DataDirectory,
    CliCommand Command,
    IReadOnlyList<string> CommandPaths,
    string? PathsFile,
    string? Error)
{
    private const long MaxPathsFileBytes = 32L * 1024 * 1024;
    private const int MaxPathListLines = 100_000;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static AppOptions Default { get; } = new(
        SelfTest: false,
        SelfTestReportPath: Path.Combine(Path.GetTempPath(), "HelloZip.self-test.txt"),
        ScreenshotPath: null,
        DataDirectory: null,
        Command: CliCommand.None,
        CommandPaths: [],
        PathsFile: null,
        Error: null);

    /// <summary>
    /// Context-menu / CLI action commands run directly with their own dialog or progress window
    /// without showing or activating the main file-manager window.
    /// </summary>
    public bool IsHeadlessCommand => !SelfTest && Error is null && Command is
        CliCommand.Compress or
        CliCommand.Extract or
        CliCommand.Test or
        CliCommand.Hash or
        CliCommand.SmartExtract or
        CliCommand.SmartExtractToFolder or
        CliCommand.ExtractHere or
        CliCommand.ExtractToFolder or
        CliCommand.CompressZip or
        CliCommand.Compress7z;

    public static AppOptions Parse(string[] args)
    {
        var selfTest = false;
        var reportPath = Default.SelfTestReportPath;
        string? screenshotPath = null;
        string? dataDir = null;
        string? pathsFile = null;
        var command = CliCommand.None;
        var paths = new List<string>();
        string? error = null;

        bool TryTakeValue(string option, ref int index, out string? value)
        {
            value = null;
            var current = args[index];
            var equals = current.IndexOf('=');
            if (equals > 0)
            {
                value = current[(equals + 1)..];
            }
            else if (index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[++index];
            }
            if (string.IsNullOrWhiteSpace(value))
            {
                error ??= LocalizationService.StartupText(
                    $"选项 {option} 缺少参数值。",
                    $"Option {option} is missing a value.");
                return false;
            }
            return true;
        }

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--", StringComparison.Ordinal))
            {
                // Everything after "--" is a command path, even when it starts with "--".
                // A bare "-- <path>" (no explicit command) behaves like "--open <path>".
                for (var j = i + 1; j < args.Length; j++)
                {
                    if (command == CliCommand.None)
                        command = CliCommand.Open;
                    paths.Add(args[j]);
                }
                break;
            }
            if (arg.Equals("--self-test", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--self-test=", StringComparison.OrdinalIgnoreCase))
            {
                selfTest = true;
                if (arg.Contains('='))
                {
                    var value = arg[(arg.IndexOf('=') + 1)..];
                    if (string.IsNullOrWhiteSpace(value))
                        error ??= LocalizationService.StartupText(
                            "选项 --self-test 缺少报告路径。",
                            "Option --self-test is missing a report path.");
                    else
                        reportPath = value;
                }
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    var value = args[++i];
                    if (string.IsNullOrWhiteSpace(value))
                        error ??= LocalizationService.StartupText(
                            "选项 --self-test 缺少报告路径。",
                            "Option --self-test is missing a report path.");
                    else
                        reportPath = value;
                }
                continue;
            }
            if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                if (TryTakeValue("--data-dir", ref i, out var value))
                    dataDir = value;
                continue;
            }
            if (arg.Equals("--screenshot", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--screenshot=", StringComparison.OrdinalIgnoreCase))
            {
                if (TryTakeValue("--screenshot", ref i, out var value))
                    screenshotPath = value;
                continue;
            }
            if (arg.Equals("--paths-file", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--paths-file=", StringComparison.OrdinalIgnoreCase))
            {
                if (TryTakeValue("--paths-file", ref i, out var value))
                    pathsFile = value;
                continue;
            }
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var recognized = arg.ToLowerInvariant() switch
                {
                    "--open" => CliCommand.Open,
                    "--compress" => CliCommand.Compress,
                    "--extract" => CliCommand.Extract,
                    "--test" => CliCommand.Test,
                    "--hash" => CliCommand.Hash,
                    "--smart-extract" => CliCommand.SmartExtract,
                    "--smart-extract-to-folder" => CliCommand.SmartExtractToFolder,
                    "--extract-here" => CliCommand.ExtractHere,
                    "--extract-to-folder" => CliCommand.ExtractToFolder,
                    "--compress-zip" => CliCommand.CompressZip,
                    "--compress-7z" => CliCommand.Compress7z,
                    _ => (CliCommand)(-1),
                };
                if ((int)recognized >= 0)
                {
                    command = recognized;
                    paths.Clear();
                    continue;
                }
                var safeArg = DiagnosticsReport.Redact(arg);
                error ??= LocalizationService.StartupText(
                    $"未知选项：{safeArg}",
                    $"Unknown option: {safeArg}");
                continue;
            }
            if (command != CliCommand.None)
                paths.Add(arg);
            else if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                command = CliCommand.Open;
                paths.Add(arg);
            }
        }

        if (error is null && command != CliCommand.None && paths.Count == 0 && pathsFile is null)
            error = LocalizationService.StartupText(
                $"选项 --{command.ToString().ToLowerInvariant()} 缺少路径参数。",
                $"Option --{command.ToString().ToLowerInvariant()} is missing a path argument.");
        return new AppOptions(selfTest, reportPath, screenshotPath, dataDir, command, paths, pathsFile, error);
    }

    /// <summary>
    /// Consumes the shell-extension path-list handoff file (SHELL-01). The file is read as strict
    /// UTF-8, deleted immediately, and merged into <see cref="CommandPaths"/>. To avoid deleting
    /// an arbitrary user file, only a regular non-reparse file directly in the current user's
    /// temp directory whose name matches the shell extension's hz-paths-*.lst convention is
    /// accepted. Parsing never touches the file so a secondary single-instance launch can
    /// forward the arguments to the primary, which performs the single read/delete.
    /// </summary>
    public AppOptions ResolvePathsFile()
    {
        if (PathsFile is null)
            return this;
        if (Error is not null)
            return this with { PathsFile = null };
        var listPath = PathsFile;
        string fullPath;
        bool ownedTempFile;
        try
        {
            fullPath = Path.GetFullPath(listPath);
            var tempRoot = Path.GetFullPath(Path.GetTempPath())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = (Path.GetDirectoryName(fullPath) ?? string.Empty)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(fullPath);
            ownedTempFile =
                string.Equals(parent, tempRoot, StringComparison.OrdinalIgnoreCase) &&
                name.StartsWith("hz-paths-", StringComparison.Ordinal) &&
                name.EndsWith(".lst", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return FailPathsFile("--paths-file 路径无效。", "The --paths-file path is invalid.");
        }
        if (!ownedTempFile)
        {
            return FailPathsFile(
                "--paths-file 必须是当前用户临时目录中的 hz-paths-*.lst 路径清单。",
                "--paths-file must point to an hz-paths-*.lst path list directly in the current user's temp directory.");
        }
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(fullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            TryDeleteOwnedPathsFile(fullPath);
            return FailPathsFile(
                $"无法读取 --paths-file 路径清单（{exception.Message}）。",
                $"Could not read the --paths-file path list ({exception.Message}).");
        }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            // Never delete a reparse point/directory target; only a plain temp file is ours.
            return FailPathsFile(
                "--paths-file 必须是指向普通临时文件的路径清单。",
                "--paths-file must be a plain temporary path-list file.");
        }
        string text = string.Empty;
        try
        {
            // Single-handle bounded read: File.ReadAllText(..., StrictUtf8) auto-detects
            // UTF-16/32 BOMs despite the strict encoding and checks size separately from the
            // read. Decode bytes explicitly without BOM autodetection so only an optional
            // UTF-8 BOM is accepted (stripped below); UTF-16/32 BOMs and invalid bytes fail.
            var sizeOutOfRange = false;
            using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var length = stream.Length;
                if (length <= 0 || length > MaxPathsFileBytes)
                {
                    sizeOutOfRange = true;
                }
                else
                {
                    var expectedLength = checked((int)length);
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
                            sizeOutOfRange = true;
                    }
                    if (!sizeOutOfRange)
                        text = StrictUtf8.GetString(bytes, 0, readTotal);
                }
            }
            if (sizeOutOfRange)
            {
                return FailPathsFile(
                    "--paths-file 路径清单大小超出允许范围。",
                    "The --paths-file path list size is out of range.",
                    deleteOwnedFile: true);
            }
        }
        catch (DecoderFallbackException)
        {
            return FailPathsFile(
                "--paths-file 路径清单不是有效的 UTF-8 文本。",
                "The --paths-file path list is not valid UTF-8 text.",
                deleteOwnedFile: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return FailPathsFile(
                $"无法读取 --paths-file 路径清单（{exception.Message}）。",
                $"Could not read the --paths-file path list ({exception.Message}).",
                deleteOwnedFile: true);
        }
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];
        // The shell extension hands ownership to this process: delete immediately after reading.
        TryDeleteOwnedPathsFile(fullPath);
        var listed = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            if (line.Length == 0)
                continue;
            if (line.Length > 32767 || line.Contains('\0'))
            {
                return FailPathsFile(
                    "--paths-file 路径清单包含无效路径条目。",
                    "The --paths-file path list contains an invalid path entry.");
            }
            listed.Add(line);
            if (listed.Count > MaxPathListLines)
            {
                return FailPathsFile(
                    "--paths-file 路径清单条目过多。",
                    "The --paths-file path list contains too many entries.");
            }
        }
        if (listed.Count == 0)
        {
            return FailPathsFile(
                "--paths-file 路径清单为空。",
                "The --paths-file path list is empty.");
        }
        var combined = new List<string>(CommandPaths.Count + listed.Count);
        combined.AddRange(CommandPaths);
        combined.AddRange(listed);
        return this with { CommandPaths = combined, PathsFile = null };
    }

    private AppOptions FailPathsFile(string zhMessage, string enMessage, bool deleteOwnedFile = false)
    {
        if (deleteOwnedFile && PathsFile is not null)
        {
            try
            {
                var fullPath = Path.GetFullPath(PathsFile);
                var tempRoot = Path.GetFullPath(Path.GetTempPath())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var parent = (Path.GetDirectoryName(fullPath) ?? string.Empty)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var name = Path.GetFileName(fullPath);
                if (string.Equals(parent, tempRoot, StringComparison.OrdinalIgnoreCase) &&
                    name.StartsWith("hz-paths-", StringComparison.Ordinal) &&
                    name.EndsWith(".lst", StringComparison.OrdinalIgnoreCase) &&
                    (File.GetAttributes(fullPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                    File.Delete(fullPath);
            }
            catch
            {
                // Best-effort cleanup of our temp handoff file.
            }
        }
        return this with
        {
            CommandPaths = [],
            PathsFile = null,
            Error = LocalizationService.StartupText(zhMessage, enMessage),
        };
    }

    private static void TryDeleteOwnedPathsFile(string fullPath)
    {
        try
        {
            File.Delete(fullPath);
        }
        catch
        {
            // Best-effort cleanup of the shell handoff file.
        }
    }
}
