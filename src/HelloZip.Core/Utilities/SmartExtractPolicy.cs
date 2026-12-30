using HelloZip.Core.Settings;

namespace HelloZip.Core.Utilities;

public readonly record struct SmartExtractPlan(bool CreateSubFolder, bool GroupIntoFolder);

/// <summary>Decides whether smart extraction creates subfolders or aggregates multiple archives into one folder.</summary>
public static class SmartExtractPolicy
{
    public const uint SingleDirect = 0;
    public const uint SingleCreateFolder = 1;
    public const uint MultiDirectIfSingleItem = 0;
    public const uint MultiAlwaysCreateFolder = 1;
    public const uint MultiNeverCreateFolder = 2;

    public static string GetGroupSubfolderName(string outputDirectory)
    {
        var baseDir = (outputDirectory ?? string.Empty).TrimEnd('\\', '/');
        var separator = baseDir.LastIndexOfAny(['\\', '/']);
        var leaf = separator >= 0 && separator + 1 < baseDir.Length ? baseDir[(separator + 1)..] : string.Empty;
        if (!PathNameRules.IsValidSubfolderName(leaf))
            leaf = "Extracted";
        return leaf;
    }

    /// <summary>
    /// Returns the archive file name stem as a safe child-folder name. Names such as
    /// "...zip" (stem "..") or "..zip" (stem ".") must never become path segments.
    /// </summary>
    public static string GetSafeArchiveStem(string? archivePath)
    {
        var name = Path.GetFileName(archivePath ?? string.Empty);
        var stem = ArchivePathSplitter.StripKnownArchiveSuffix(name);
        if (string.Equals(stem, name, StringComparison.Ordinal))
            stem = Path.GetFileNameWithoutExtension(name);
        return PathNameRules.IsValidSubfolderName(stem) ? stem : "Extracted";
    }

    /// <summary>
    /// Resolves the Smart Extract destination and guarantees that a created subfolder is a
    /// strict descendant of the chosen output root. File-name-derived values are validated
    /// through <see cref="PathNameRules.IsValidSubfolderName"/> before any filesystem use.
    /// </summary>
    public static string ResolveExtractionDestination(
        string baseOutputDirectory, string? groupRoot, string archivePath, bool createSubfolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseOutputDirectory);
        var root = string.IsNullOrWhiteSpace(groupRoot) ? baseOutputDirectory : groupRoot;
        var fullRoot = Path.GetFullPath(root);
        if (!createSubfolder)
            return fullRoot;

        var candidate = Path.GetFullPath(Path.Combine(fullRoot, GetSafeArchiveStem(archivePath)));
        if (PathSafety.IsSamePath(candidate, fullRoot) || !PathSafety.IsSameOrDescendant(candidate, fullRoot))
            throw new InvalidOperationException("The resolved extraction folder is not contained by the extraction root.");
        return candidate;
    }

    public static SmartExtractPlan Decide(
        bool isMultiArchive, bool hasMultipleTopLevelItems, HelloZipSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (isMultiArchive && settings.SmartExtractGroupIntoFolder)
            return new SmartExtractPlan(CreateSubFolder: true, GroupIntoFolder: true);

        if (isMultiArchive)
        {
            var mode = settings.SmartExtractMultiMode;
            if (mode == MultiAlwaysCreateFolder)
                return new SmartExtractPlan(true, false);
            if (mode == MultiNeverCreateFolder)
                return new SmartExtractPlan(false, false);
        }
        else if (settings.SmartExtractSingleMode == SingleCreateFolder)
        {
            return new SmartExtractPlan(true, false);
        }

        // "Direct if single item": one top-level item extracts directly; multiple
        // loose top-level items are contained in a named folder.
        return new SmartExtractPlan(hasMultipleTopLevelItems, false);
    }
}
