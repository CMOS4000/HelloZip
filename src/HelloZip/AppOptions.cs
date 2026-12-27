using System.IO;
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
}

public sealed record AppOptions(
    bool SelfTest,
    string SelfTestReportPath,
    string? ScreenshotPath,
    string? DataDirectory,
    CliCommand Command,
    IReadOnlyList<string> CommandPaths,
    string? Error)
{
    public static AppOptions Default { get; } = new(
        SelfTest: false,
        SelfTestReportPath: Path.Combine(Path.GetTempPath(), "HelloZip.self-test.txt"),
        ScreenshotPath: null,
        DataDirectory: null,
        Command: CliCommand.None,
        CommandPaths: [],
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
        CliCommand.SmartExtractToFolder;

    public static AppOptions Parse(string[] args)
    {
        var selfTest = false;
        var reportPath = Default.SelfTestReportPath;
        string? screenshotPath = null;
        string? dataDir = null;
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

        if (error is null && command != CliCommand.None && paths.Count == 0)
            error = LocalizationService.StartupText(
                $"选项 --{command.ToString().ToLowerInvariant()} 缺少路径参数。",
                $"Option --{command.ToString().ToLowerInvariant()} is missing a path argument.");
        return new AppOptions(selfTest, reportPath, screenshotPath, dataDir, command, paths, error);
    }
}
