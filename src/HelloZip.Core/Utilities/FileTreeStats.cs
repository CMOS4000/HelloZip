namespace HelloZip.Core.Utilities;

/// <summary>
/// Best-effort iterative directory statistics used by progress summaries. Skips directory
/// reparse points (matching the engine's archive scan), so junction cycles cannot hang the UI,
/// and honours the operation's cancel control.
/// </summary>
public static class FileTreeStats
{
    public const int DefaultMaxEntries = 200000;

    public static (int Folders, int Files) Count(
        IEnumerable<string> inputPaths,
        ArchiveControl? control = null,
        int maxEntries = DefaultMaxEntries)
    {
        var folders = 0;
        var files = 0;
        var counted = 0;
        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        foreach (var raw in inputPaths)
        {
            if (control?.IsCancellationRequested == true || counted >= maxEntries)
                break;
            try
            {
                if (Directory.Exists(raw))
                {
                    // A reparse point passed directly as an input is rejected by the engine's
                    // scan (it never follows links), so do not enumerate or count its target.
                    if ((File.GetAttributes(raw) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    folders++;
                    var pending = new Stack<string>();
                    pending.Push(raw);
                    while (pending.Count > 0)
                    {
                        if (control?.IsCancellationRequested == true || counted >= maxEntries)
                            break;
                        var current = pending.Pop();
                        try
                        {
                            foreach (var entry in Directory.EnumerateFileSystemEntries(current, "*", enumOptions))
                            {
                                if (control?.IsCancellationRequested == true || counted >= maxEntries)
                                    break;
                                try
                                {
                                    var attributes = File.GetAttributes(entry);
                                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                                        continue;
                                    counted++;
                                    if ((attributes & FileAttributes.Directory) != 0)
                                    {
                                        folders++;
                                        pending.Push(entry);
                                    }
                                    else
                                    {
                                        files++;
                                    }
                                }
                                catch
                                {
                                    // Inaccessible entry: skip.
                                }
                            }
                        }
                        catch
                        {
                            // Inaccessible directory: skip.
                        }
                    }
                }
                else if (File.Exists(raw))
                {
                    files++;
                    counted++;
                }
            }
            catch
            {
                // Best-effort count only; never fail the archive operation.
            }
        }
        return (folders, files);
    }
}
