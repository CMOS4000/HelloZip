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
        if (leaf.Length == 0 || leaf.Contains(':'))
            leaf = "Extracted";
        return leaf;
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
