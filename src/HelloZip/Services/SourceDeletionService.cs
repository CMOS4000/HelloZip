using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace HelloZip.Services;

/// <summary>One source item that could not be deleted, with the reason shown to the user.</summary>
public sealed record SourceDeletionFailure(string Path, string Message);

/// <summary>
/// Outcome of deleting a set of source items. Items that no longer exist are counted separately:
/// the user's goal ("the source is gone") is already satisfied for them, so a retry after a
/// partial failure must not keep reporting items that an earlier attempt already deleted.
/// </summary>
public sealed record SourceDeletionResult(
    int DeletedCount,
    int MissingCount,
    IReadOnlyList<SourceDeletionFailure> Failures)
{
    public int FailedCount => Failures.Count;

    /// <summary>True when every existing source item was deleted or recycled.</summary>
    public bool Succeeded => Failures.Count == 0;

    public bool DeletedAny => DeletedCount > 0;
}

/// <summary>
/// Single place that deletes source files: either to the Recycle Bin or permanently.
/// Every caller (create / extract / smart extract completion dialogs and the automatic
/// "delete sources after compressing" step) gets a detailed per-item result instead of a
/// swallowed exception, and the UI decides how to warn the user (HZ-03 / HZ-07).
/// </summary>
public static class SourceDeletionService
{
    /// <summary>
    /// Deletes or recycles every existing path. Per-item failures are returned, never thrown.
    /// </summary>
    public static SourceDeletionResult Delete(IEnumerable<string> paths, bool toRecycleBin)
        => DeleteCore(paths, toRecycleBin, deleteOne: null);

    /// <summary>Test seam: <paramref name="deleteOne"/> replaces the real file-system operation.</summary>
    internal static SourceDeletionResult DeleteCore(IEnumerable<string> paths, bool toRecycleBin, Action<string>? deleteOne)
    {
        ArgumentNullException.ThrowIfNull(paths);
        deleteOne ??= toRecycleBin ? RecycleExisting : DeletePermanently;

        var deleted = 0;
        var missing = 0;
        var failures = new List<SourceDeletionFailure>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                failures.Add(new SourceDeletionFailure(
                    rawPath ?? string.Empty, LocalizationService.T("Cmd.DeleteSourceEmptyPath", "路径为空。")));
                continue;
            }
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                failures.Add(new SourceDeletionFailure(rawPath, exception.Message));
                continue;
            }
            if (!seen.Add(fullPath))
                continue;

            // Existence is checked immediately before deleting: a path that is already gone
            // (deleted by a previous attempt or moved by the user) is not a failure.
            if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
            {
                missing++;
                continue;
            }
            try
            {
                deleteOne(fullPath);
                if (Directory.Exists(fullPath) || File.Exists(fullPath))
                {
                    // Some shell delete paths report failure without throwing; verify the outcome.
                    failures.Add(new SourceDeletionFailure(
                        rawPath, LocalizationService.T("Cmd.DeleteSourceStillExists", "项目仍然存在（可能被占用或权限不足）。")));
                }
                else
                {
                    deleted++;
                }
            }
            catch (Exception exception)
            {
                failures.Add(new SourceDeletionFailure(rawPath, exception.Message));
            }
        }
        return new SourceDeletionResult(deleted, missing, failures);
    }

    private static void DeletePermanently(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
    }

    private static void RecycleExisting(string path)
    {
        if (Directory.Exists(path))
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }
}
