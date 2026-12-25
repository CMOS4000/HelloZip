using HelloZip.Core.Utilities;

namespace HelloZip.Services;

/// <summary>
/// Destination planning for Smart Extract. Every archive-name-derived folder goes through
/// <see cref="SmartExtractPolicy"/> (safe stem + normalized containment) so hostile names such as
/// "...zip" (raw stem "..") can never resolve outside the chosen output root (HZ-01).
/// </summary>
public static class SmartExtractPlanner
{
    /// <summary>
    /// Safe aggregate folder for "group archives into one folder": the leaf name of
    /// <paramref name="baseOutputDirectory"/> under that same directory.
    /// </summary>
    public static string ResolveGroupRoot(string baseOutputDirectory)
    {
        var groupName = SmartExtractPolicy.GetGroupSubfolderName(baseOutputDirectory);
        // Feed the group leaf through the same safe-stem + containment check as archive folders.
        // The synthetic ".zip" suffix makes GetSafeArchiveStem validate the leaf while keeping a
        // real dotted leaf name (for example "My.Downloads") intact instead of stripping it.
        return SmartExtractPolicy.ResolveExtractionDestination(
            baseOutputDirectory, groupRoot: null, archivePath: groupName + ".zip", createSubfolder: true);
    }

    /// <summary>Resolves the extraction destination for one archive, optionally inside a group root.</summary>
    public static string ResolveDestination(
        string baseOutputDirectory, string? groupRoot, string archivePath, bool createSubfolder)
        => SmartExtractPolicy.ResolveExtractionDestination(baseOutputDirectory, groupRoot, archivePath, createSubfolder);
}
