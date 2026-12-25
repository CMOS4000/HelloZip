using HelloZip.Core.Utilities;

namespace HelloZip.Services;

/// <summary>
/// Guards the status-bar size summary policy: only already-known concrete file
/// sizes are aggregated. If any selected item is a folder, no recursive size
/// enumeration or archive-entry aggregation is started and a dash is displayed.
/// </summary>
public static class SelectionSizeSummary
{
    public const string NotCalculatedText = "总计：—";

    public static bool CanAggregate(bool containsSelectedFolder) => !containsSelectedFolder;

    public static string Format(bool containsSelectedFolder, ulong knownFileBytes, uint fileSizeUnit)
        => Format(containsSelectedFolder, knownFileBytes, fileSizeUnit, "总计：");

    public static string Format(bool containsSelectedFolder, ulong knownFileBytes, uint fileSizeUnit, string prefix)
        => containsSelectedFolder
            ? prefix + "—"
            : prefix + FileSizeFormatter.Format(knownFileBytes, fileSizeUnit);
}
