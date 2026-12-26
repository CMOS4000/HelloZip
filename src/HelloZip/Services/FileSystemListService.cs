using System.Globalization;
using System.IO;
using HelloZip.Core.Utilities;

namespace HelloZip.Services;

internal enum FileSystemListStatus
{
    Success,
    InvalidPath,
    NotFound,
    Failed,
}

/// <summary>One directory entry read on a background thread, with its display metadata.</summary>
internal sealed record FileSystemListEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsArchive,
    ulong? Size,
    string SizeText,
    string TypeText,
    string ModifiedText,
    long ModifiedSortTicks);

internal sealed record FileSystemListOptions(
    uint FileSizeUnit,
    string FolderTypeText,
    string ArchiveTypeText,
    string ArchiveTypeExtFormat,
    string FileTypeText,
    string FileTypeExtFormat);

internal sealed record FileSystemListResult(
    FileSystemListStatus Status,
    string FullPath,
    IReadOnlyList<FileSystemListEntry> Entries,
    string? ErrorMessage);

/// <summary>
/// Enumerates a single directory on a background thread and reads each entry's metadata
/// (name, path, directory/archive flags, size, timestamps and localized type/size text) so the
/// UI thread never blocks on large folders or slow shares. Icon loading stays lazy in the view
/// models and is only performed for realized list items on the UI thread.
/// </summary>
internal class FileSystemListService
{
    public virtual Task<FileSystemListResult> EnumerateAsync(
        string path,
        FileSystemListOptions options,
        CancellationToken cancellationToken)
        => Task.Run(() => Enumerate(path, options, cancellationToken), cancellationToken);

    public FileSystemListResult Enumerate(
        string path,
        FileSystemListOptions options,
        CancellationToken cancellationToken)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return new FileSystemListResult(FileSystemListStatus.InvalidPath, string.Empty, [], null);
        }
        if (!Directory.Exists(fullPath))
            return new FileSystemListResult(FileSystemListStatus.NotFound, fullPath, [], null);
        try
        {
            var items = new List<FileSystemListEntry>();
            var directory = new DirectoryInfo(fullPath);
            var enumerationOptions = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = false,
                AttributesToSkip = 0,
                ReturnSpecialDirectories = false,
            };
            foreach (var entry in directory.EnumerateFileSystemInfos("*", enumerationOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo dir)
                {
                    var modified = dir.LastWriteTime;
                    items.Add(new FileSystemListEntry(
                        dir.Name,
                        dir.FullName,
                        IsDirectory: true,
                        IsArchive: false,
                        Size: null,
                        SizeText: string.Empty,
                        TypeText: options.FolderTypeText,
                        ModifiedText: modified.ToString("yyyy-MM-dd HH:mm:ss"),
                        ModifiedSortTicks: modified.Ticks));
                }
                else if (entry is FileInfo file)
                {
                    var size = file.Length < 0 ? 0UL : (ulong)file.Length;
                    var isArchive = ArchiveTypes.IsArchiveFileName(file.Name);
                    var extension = file.Extension.TrimStart('.');
                    var typeText = isArchive
                        ? (extension.Length > 0
                            ? string.Format(CultureInfo.CurrentCulture, options.ArchiveTypeExtFormat, extension.ToUpperInvariant())
                            : options.ArchiveTypeText)
                        : (extension.Length > 0
                            ? string.Format(CultureInfo.CurrentCulture, options.FileTypeExtFormat, extension.ToUpperInvariant())
                            : options.FileTypeText);
                    var modified = file.LastWriteTime;
                    items.Add(new FileSystemListEntry(
                        file.Name,
                        file.FullName,
                        IsDirectory: false,
                        IsArchive: isArchive,
                        Size: size,
                        SizeText: FileSizeFormatter.Format(size, options.FileSizeUnit),
                        TypeText: typeText,
                        ModifiedText: modified.ToString("yyyy-MM-dd HH:mm:ss"),
                        ModifiedSortTicks: modified.Ticks));
                }
                OnEntryEnumerated(items.Count);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new FileSystemListResult(FileSystemListStatus.Success, fullPath, items, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new FileSystemListResult(FileSystemListStatus.Failed, fullPath, [], exception.Message);
        }
    }

    /// <summary>Test seam: called after each entry so cancellation can be observed deterministically.</summary>
    protected virtual void OnEntryEnumerated(int count)
    {
    }
}
