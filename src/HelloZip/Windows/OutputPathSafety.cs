using System.IO;
using HelloZip.Services;
using HelloZip.Core.Utilities;

namespace HelloZip.Windows;

/// <summary>
/// Pure path-safety helpers used by the create dialog before it hands a request to the main window.
/// The main window performs its own authoritative checks; these are a conservative first line of defense.
/// </summary>
public static class OutputPathSafety
{
    /// <summary>Same target naming rule as the individual-compression loop in MainWindow.</summary>
    public static string GetIndividualOutputPath(string inputPath, string outputDirectory, string extension, bool keepFileExtension = false)
    {
        var trimmed = inputPath.TrimEnd('\\', '/');
        var stem = Directory.Exists(trimmed)
            ? Path.GetFileName(trimmed)
            : keepFileExtension
                ? Path.GetFileName(trimmed)
                : Path.GetFileNameWithoutExtension(trimmed);
        if (string.IsNullOrWhiteSpace(stem))
            stem = "Archive";
        return Path.Combine(outputDirectory, stem + extension);
    }

    /// <summary>
    /// Returns a user-facing error when an output would overwrite an input file, or when
    /// "delete source after compression" would remove a directory that contains an output.
    /// </summary>
    public static string? Validate(IReadOnlyList<string> inputPaths, IReadOnlyList<string> outputPaths, bool deleteAfter)
    {
        var inputs = inputPaths.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        var outputs = outputPaths.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();

        foreach (var output in outputs)
        {
            foreach (var input in inputs)
            {
                // Core PathSafety owns Windows alias canonicalization (\\?\, trailing dots/spaces,
                // case and directory boundaries); do not duplicate lexical StartsWith checks here.
                if (PathSafety.IsSamePath(output, input))
                {
                    return LocalizationService.F(
                        "Create.ErrOutputSameAsInput",
                        "输出路径不能与源文件相同：\n{0}\n请更改输出名称或保存位置。",
                        output);
                }
                if (deleteAfter && PathSafety.IsSameOrDescendant(output, input))
                {
                    return LocalizationService.F(
                        "Create.ErrOutputInsideDeleted",
                        "已勾选“压缩后删除原文件”，但输出文件位于将被删除的源文件夹内：\n{0}\n请更改输出位置，或取消勾选“压缩后删除原文件”。",
                        output);
                }
            }
        }
        return null;
    }

    public static bool IsInsideDirectory(string candidatePath, string directoryPath)
        => PathSafety.IsSameOrDescendant(candidatePath, directoryPath);

    /// <summary>
    /// Returns desiredPath when it does not exist yet; otherwise "name.merged.ext",
    /// then "name (1).ext", "name (2).ext", ... Never returns an existing file path.
    /// </summary>
    public static string MakeUniqueFilePath(string desiredPath)
    {
        var full = Path.GetFullPath(desiredPath);
        if (IsAvailable(full))
            return full;
        var directory = Path.GetDirectoryName(full) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(full);
        var extension = Path.GetExtension(full);

        var merged = Path.Combine(directory, stem + ".merged" + extension);
        if (IsAvailable(merged))
            return merged;
        for (var index = 1; index < 10000; index++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (IsAvailable(candidate))
                return candidate;
        }
        return Path.Combine(directory, stem + "." + Guid.NewGuid().ToString("N") + extension);
    }

    private static bool IsAvailable(string path) => !File.Exists(path) && !Directory.Exists(path);
}

/// <summary>Name checks that Path.GetInvalidFileNameChars() does not cover (dot segments, trailing dots/spaces, device names).</summary>
public static class PathNameRules
{
    private static readonly string[] ReservedDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "CONIN$", "CONOUT$", "CLOCK$",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    ];

    public static bool IsValidSubfolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (name is "." or "..")
            return false;
        // Windows strips trailing spaces and dots from a path segment, so "folder " / "folder." alias
        // another name. Leading spaces, however, are legal in a Windows directory name.
        if (name.EndsWith('.') || name.EndsWith(' '))
            return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        if (name.Contains('\\') || name.Contains('/') || name.Contains(':'))
            return false;
        var stem = name.Split('.')[0].TrimEnd(' ');
        return !ReservedDeviceNames.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }
}
