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
    /// <summary>
    /// Computes the output file name for a single-stream format. A regular file normally stays a
    /// bare stream (so "report.txt" becomes "report.txt.zst" with the original extension kept),
    /// but an explicit TAR name - either a trailing ".tar" or the full compound ".tar.&lt;ext&gt;" -
    /// always produces a real TAR layer (HZ-15) without ever doubling the ".tar" suffix.
    /// <paramref name="tarRequired"/> forces the layer for inputs that need an archive container
    /// (directories or multiple items).
    /// </summary>
    public static (string FileName, bool WrapWithTar) ResolveStreamOutputName(
        string? name, string format, bool tarRequired = false)
    {
        var stem = (name ?? string.Empty).Trim();
        if (stem.Length == 0)
            return (string.Empty, false);
        if (!ArchiveOptionBuilder.IsStreamFormat(format))
            return (stem, false);
        var streamExtension = ArchiveOptionBuilder.GetExtension(format, wrapWithTar: false);
        var tarExtension = ArchiveOptionBuilder.GetExtension(format, wrapWithTar: true);
        var formatKey = ArchiveOptionBuilder.NormalizeFormatKey(format);
        // Traditional aliases (.tgz/.tzst/.tbz2/.txz/...) imply a TAR layer for their own
        // codec; reuse the single shared suffix table so the GUI and CLI never disagree.
        var compoundFormat = ArchivePathSplitter.TryGetCompoundFormat(stem);
        var aliasMatchesFormat = compoundFormat is not null &&
            string.Equals(compoundFormat, formatKey, StringComparison.OrdinalIgnoreCase);
        var wrap = tarRequired || aliasMatchesFormat ||
                   stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ||
                   stem.EndsWith(tarExtension, StringComparison.OrdinalIgnoreCase);
        if (!wrap)
        {
            return stem.EndsWith(streamExtension, StringComparison.OrdinalIgnoreCase)
                ? (stem, false)
                : (stem + streamExtension, false);
        }
        if (aliasMatchesFormat ||
            stem.EndsWith(tarExtension, StringComparison.OrdinalIgnoreCase))
            return (stem, true);
        if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            return (stem + streamExtension, true);
        return (stem + tarExtension, true);
    }

    /// <summary>
    /// Computes the target path and TAR-wrap decision for one item in "compress each item
    /// separately". Mirrors the actual creation loop in <see cref="MainWindow"/> so the dialog
    /// validation and the created files always agree.
    /// </summary>
    public static (string OutputPath, bool WrapWithTar) GetIndividualOutputTarget(
        string inputPath, string outputDirectory, string format, bool createSfx = false)
    {
        var trimmed = inputPath.TrimEnd('\\', '/');
        var isDirectory = Directory.Exists(trimmed);
        var leaf = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(leaf))
            leaf = "Archive";
        if (ArchiveOptionBuilder.IsStreamFormat(format))
        {
            var (fileName, wrap) = ResolveStreamOutputName(leaf, format, tarRequired: isDirectory);
            if (string.Equals(fileName, leaf, StringComparison.OrdinalIgnoreCase))
            {
                // Per-item outputs are generated without asking for a name. If the input already
                // ends in the stream or compound-tar suffix, keeping it verbatim would target the
                // input file itself when output and source are in the same folder. Compress the
                // raw file into a new ".zst.zst"/".tar.zst.zst" stream like the previous behavior.
                fileName += ArchiveOptionBuilder.GetExtension(format, wrapWithTar: false);
                wrap = false;
            }
            return (Path.Combine(outputDirectory, fileName), wrap);
        }
        var stem = isDirectory ? leaf : Path.GetFileNameWithoutExtension(leaf);
        if (string.IsNullOrWhiteSpace(stem))
            stem = "Archive";
        var extension = createSfx && string.Equals(ArchiveOptionBuilder.NormalizeFormatKey(format), "7z", StringComparison.Ordinal)
            ? ".exe"
            : ArchiveOptionBuilder.GetExtension(format, wrapWithTar: false);
        return (Path.Combine(outputDirectory, stem + extension), false);
    }

    /// <summary>
    /// Default destination pre-filled by the combine-volumes dialog: the first volume's name
    /// without ".001", made unique inside the volume's own directory. Names such as "...001"
    /// (".." once ".001" is removed) fall back to a safe stem instead of resolving to a parent
    /// directory (HZ-29).
    /// </summary>
    public static string GetCombineDefaultOutput(string sourcePath)
    {
        var directory = Path.GetDirectoryName(sourcePath) ?? Environment.CurrentDirectory;
        var name = Path.GetFileName(sourcePath);
        var stem = name.EndsWith(".001", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : Path.GetFileNameWithoutExtension(name) + ".combined";
        if (!PathNameRules.IsValidSubfolderName(stem))
            stem = "Archive";
        return MakeUniqueFilePath(Path.Combine(directory, stem));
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
                        "已勾选“压缩后删除源文件”，但输出文件位于将被删除的源文件夹内：\n{0}\n请更改输出位置，或取消勾选“压缩后删除源文件”。",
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
