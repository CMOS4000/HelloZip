using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using HelloZip.Core;
using HelloZip.Core.Utilities;
using Microsoft.VisualBasic.FileIO;
using VBFileSystem = Microsoft.VisualBasic.FileIO.FileSystem;

namespace HelloZip.Services;

internal enum NameValidationResult
{
    Valid,
    Unchanged,
    Invalid,
}

internal sealed record FileTransferItem(string Source, string Target, bool IsDirectory);

internal sealed class FileTransferPlan
{
    public List<FileTransferItem> Items { get; } = [];
    public List<string> Errors { get; } = [];
    public HashSet<string> ReservedTargets { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool SkippedOrCancelled { get; set; }
}

internal sealed record FileSystemItemRef(string Name, string FullPath, bool IsDirectory);

internal sealed record FileDeleteOutcome(IReadOnlyList<string> Errors)
{
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>The minimal selection facts needed by the shared command-availability rules.</summary>
internal readonly record struct FileSelectionInfo(bool IsDirectory, bool IsArchive)
{
    public bool IsFile => !IsDirectory;
    public bool IsArchiveFile => IsFile && IsArchive;
}

/// <summary>
/// Single source of truth for commands that operate on exactly one item. Both the menu/toolbar
/// enablement and the handlers call these rules so a multi-selection can never silently fall
/// through to the first item. ("Empty" split/combine selections stay valid because those commands
/// then open a file picker; any non-empty selection must be exactly one applicable file.)
/// </summary>
internal static class FileSelectionRules
{
    public static bool IsExactlyOneFile(IReadOnlyList<FileSelectionInfo> selection)
        => selection.Count == 1 && selection[0].IsFile;

    public static bool IsExactlyOneArchive(IReadOnlyList<FileSelectionInfo> selection)
        => selection.Count == 1 && selection[0].IsArchiveFile;

    public static bool IsFirstVolume(string? name)
        => !string.IsNullOrEmpty(name) && name.EndsWith(".001", StringComparison.OrdinalIgnoreCase);

    /// <summary>Extract/Test: archive browsing always applies; in file-system mode exactly one archive.</summary>
    public static bool CanExtractOrTest(ArchiveViewMode mode, IReadOnlyList<FileSelectionInfo> selection)
        => mode == ArchiveViewMode.Archive || IsExactlyOneArchive(selection);

    /// <summary>Hash: file-system mode with exactly one selected regular file (archives included).</summary>
    public static bool CanHash(ArchiveViewMode mode, IReadOnlyList<FileSelectionInfo> selection)
        => mode == ArchiveViewMode.FileSystem && IsExactlyOneFile(selection);

    /// <summary>Split: no selection (file picker) or exactly one non-directory file that is not a .001 volume.</summary>
    public static bool CanSplit(ArchiveViewMode mode, IReadOnlyList<FileSelectionInfo> selection, string? singleName = null)
    {
        if (mode != ArchiveViewMode.FileSystem)
            return false;
        if (selection.Count == 0)
            return true;
        return IsExactlyOneFile(selection) && !IsFirstVolume(singleName);
    }

    /// <summary>Combine: no selection (file picker) or exactly one .001 first-volume file.</summary>
    public static bool CanCombine(ArchiveViewMode mode, IReadOnlyList<FileSelectionInfo> selection, string? singleName = null)
    {
        if (mode != ArchiveViewMode.FileSystem)
            return false;
        if (selection.Count == 0)
            return true;
        return IsExactlyOneFile(selection) && IsFirstVolume(singleName);
    }

    /// <summary>
    /// Rename: exactly one selected item; in archive mode the entry must be mutable and have a
    /// real archive entry (virtual folders without a directory entry cannot be renamed).
    /// </summary>
    public static bool CanRename(
        ArchiveViewMode mode, bool canMutateArchive, bool archiveEntryLocatable,
        IReadOnlyList<FileSelectionInfo> selection)
        => selection.Count == 1 &&
           (mode == ArchiveViewMode.FileSystem || (canMutateArchive && archiveEntryLocatable));
}

internal enum NewFolderResult
{
    Created,
    Cancelled,
    InvalidName,
    AlreadyExists,
    Failed,
}

/// <summary>
/// File-system operations orchestrated by the main window: rename (including the two-step
/// case-only rename), new folder, paste/drag-in planning and execution, and recycle-bin delete.
/// Dialog confirmation, error reporting and list refresh stay with the caller through callbacks
/// or return values so the service is testable without a WPF window.
/// </summary>
internal sealed class FileOperationService
{
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, nint securityAttributes);

    public NameValidationResult ValidateRenameName(
        string? rawName,
        string oldName,
        Action<string, string> showError,
        out string newName)
    {
        newName = (rawName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, oldName, StringComparison.Ordinal))
            return NameValidationResult.Unchanged;
        if (!PathNameRules.IsValidSubfolderName(newName))
        {
            showError(
                LocalizationService.T("Common.InvalidName", "名称无效：不能包含非法字符、结尾的点或空格、保留设备名，且长度不能超过 255 个字符。"),
                LocalizationService.T("Common.Rename", "重命名"));
            return NameValidationResult.Invalid;
        }
        return NameValidationResult.Valid;
    }

    /// <summary>Resolves the archive entry index for an inline rename, falling back to the virtual directory path.</summary>
    public static uint? FindArchiveEntryIndexForRename(
        IReadOnlyList<EntryInfo> entries,
        uint? archiveIndex,
        string relativePath)
    {
        if (archiveIndex is not null)
            return archiveIndex;
        var prefix = relativePath.Replace('\\', '/').TrimEnd('/');
        var match = entries.FirstOrDefault(entry =>
            string.Equals(entry.RelativePath.Replace('\\', '/').TrimEnd('/'), prefix, StringComparison.OrdinalIgnoreCase));
        return match?.Index;
    }

    public static string BuildArchiveRenameRelativePath(string contextPrefix, string newName)
        => contextPrefix + newName;

    /// <summary>
    /// Renames a file-system item. Case-only renames go through a temporary sibling name because
    /// Windows treats the two paths as the same object. Conflicts and failures are reported
    /// through <paramref name="showError"/> and leave the source untouched.
    /// </summary>
    public bool RenameFileSystemItem(
        string sourcePath,
        string contextDirectory,
        string newName,
        bool isDirectory,
        Action<string, string> showError)
    {
        // Use the item's own path as the source (not current directory + old name) and the
        // validated context directory as the destination.
        var target = Path.Combine(contextDirectory, newName);
        var samePath = PathSafety.IsSamePath(sourcePath, target);
        if (!samePath && (File.Exists(target) || Directory.Exists(target)))
        {
            showError(
                LocalizationService.T("Cmd.ItemExists", "同名项目已存在。"),
                LocalizationService.T("Common.Rename", "重命名"));
            return false;
        }
        try
        {
            if (samePath)
                RenameCaseOnly(sourcePath, target, isDirectory);
            else if (isDirectory)
                Directory.Move(sourcePath, target);
            else
                File.Move(sourcePath, target);
            return true;
        }
        catch (Exception exception)
        {
            showError(
                LocalizationService.F("Cmd.RenameFailedMsg", "重命名失败：{0}", exception.Message),
                LocalizationService.T("Common.Rename", "重命名"));
            return false;
        }
    }

    /// <summary>
    /// Renames an item whose target differs only in letter case. Windows treats the two paths as
    /// the same object, so a direct Move is a silent no-op for files and is rejected for folders;
    /// a unique temporary sibling name makes the two-step rename work and rolls back on failure.
    /// </summary>
    internal static void RenameCaseOnly(string sourcePath, string targetPath, bool isDirectory)
    {
        var directory = Path.GetDirectoryName(sourcePath)
            ?? throw new IOException(LocalizationService.T("FileOp.RenameFolderUnknown", "无法确定重命名所在的文件夹。"));
        var temp = Path.Combine(directory, $".hz-rename-{Environment.ProcessId}-{Guid.NewGuid():N}");
        if (isDirectory)
        {
            Directory.Move(sourcePath, temp);
            try { Directory.Move(temp, targetPath); }
            catch
            {
                try { Directory.Move(temp, sourcePath); } catch { }
                throw;
            }
        }
        else
        {
            File.Move(sourcePath, temp);
            try { File.Move(temp, targetPath); }
            catch
            {
                try { File.Move(temp, sourcePath); } catch { }
                throw;
            }
        }
    }

    /// <summary>
    /// Creates a new folder atomically with CreateDirectoryW. Unlike Directory.CreateDirectory it
    /// reports ERROR_ALREADY_EXISTS for an existing directory <b>or file</b> (including a reparse
    /// point or a name that differs only in case on a case-insensitive volume) instead of silently
    /// reusing it. The caller keeps the user's input and can prompt again with it after a conflict.
    /// </summary>
    public NewFolderResult CreateNewFolder(string currentDirectory, string? name, Action<string, string> showError)
    {
        if (string.IsNullOrWhiteSpace(name))
            return NewFolderResult.Cancelled;
        if (!PathNameRules.IsValidSubfolderName(name))
        {
            showError(
                LocalizationService.T("Common.InvalidName", "名称无效：不能包含非法字符、结尾的点或空格、保留设备名，且长度不能超过 255 个字符。"),
                LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));
            return NewFolderResult.InvalidName;
        }
        string fullTarget;
        try
        {
            fullTarget = Path.GetFullPath(Path.Combine(currentDirectory, name));
        }
        catch (Exception exception)
        {
            showError(
                LocalizationService.F("Cmd.NewFolderFailed", "无法创建文件夹：{0}", exception.Message),
                LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));
            return NewFolderResult.Failed;
        }
        try
        {
            if (CreateDirectoryW(ToWin32DirectoryPath(fullTarget), 0))
                return NewFolderResult.Created;
        }
        catch (Exception exception)
        {
            showError(
                LocalizationService.F("Cmd.NewFolderFailed", "无法创建文件夹：{0}", exception.Message),
                LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));
            return NewFolderResult.Failed;
        }
        var errorCode = Marshal.GetLastWin32Error();
        if (errorCode == ErrorAlreadyExists || errorCode == ErrorFileExists ||
            File.Exists(fullTarget) || Directory.Exists(fullTarget))
        {
            showError(
                LocalizationService.T("Cmd.NewFolderExists", "同名文件或文件夹已存在，请换一个名称。"),
                LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));
            return NewFolderResult.AlreadyExists;
        }
        showError(
            LocalizationService.F("Cmd.NewFolderFailed", "无法创建文件夹：{0}", new Win32Exception(errorCode).Message),
            LocalizationService.T("Cmd.NewFolderTitle", "新建文件夹"));
        return NewFolderResult.Failed;
    }

    /// <summary>
    /// Extends an absolute path with the Win32 "\\?\" prefix so CreateDirectoryW is not subject to
    /// MAX_PATH and performs no alias normalization (trailing dots/spaces are rejected earlier by
    /// the name validation). UNC paths use the "\\?\UNC\" form.
    /// </summary>
    internal static string ToWin32DirectoryPath(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
            return fullPath;
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + fullPath[2..];
        return @"\\?\" + fullPath;
    }

    public FileTransferPlan PlanPaste(
        string currentDirectory,
        IEnumerable<string?> sources,
        Func<string, bool> confirmOverwrite)
    {
        var plan = new FileTransferPlan();
        foreach (string? source in sources)
        {
            if (string.IsNullOrEmpty(source) || (!File.Exists(source) && !Directory.Exists(source)))
                continue;
            var baseTarget = Path.Combine(currentDirectory, Path.GetFileName(source.TrimEnd('\\', '/')));
            if (PathSafety.IsSamePath(source, baseTarget))
                continue;
            try
            {
                var target = plan.ReservedTargets.Contains(baseTarget)
                    ? ArchiveWorkflowHelper.GetUniquePath(baseTarget, reserved: plan.ReservedTargets)!
                    : baseTarget;
                if (Directory.Exists(source))
                {
                    if (PathSafety.IsSameOrDescendant(target, source))
                        throw new IOException(LocalizationService.T("Cmd.MoveOrCopyIntoSelf", "不能将文件夹移动或复制到自身或自身的子目录中"));
                    if (Directory.Exists(target) || File.Exists(target))
                        throw new IOException(LocalizationService.T("Cmd.TargetFolderExists", "目标文件夹已存在"));
                    plan.Items.Add(new FileTransferItem(source, target, IsDirectory: true));
                    plan.ReservedTargets.Add(target);
                }
                else
                {
                    if (File.Exists(target) && !confirmOverwrite(target))
                    {
                        plan.SkippedOrCancelled = true;
                        // Reserve the declined target so a later same-named item gets a unique
                        // name instead of asking the same overwrite question again.
                        plan.ReservedTargets.Add(target);
                        continue;
                    }
                    plan.Items.Add(new FileTransferItem(source, target, IsDirectory: false));
                    plan.ReservedTargets.Add(target);
                }
            }
            catch (Exception exception)
            {
                plan.Errors.Add(Path.GetFileName(source) + ": " + exception.Message);
            }
        }
        return plan;
    }

    public FileTransferPlan PlanDrop(
        string currentDirectory,
        IReadOnlyList<string> paths,
        Func<string, bool> confirmOverwrite)
    {
        var plan = new FileTransferPlan();
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    var baseTarget = Path.Combine(currentDirectory, Path.GetFileName(path.TrimEnd('\\', '/')));
                    if (PathSafety.IsSamePath(path, baseTarget))
                        continue;
                    var target = plan.ReservedTargets.Contains(baseTarget)
                        ? ArchiveWorkflowHelper.GetUniquePath(baseTarget, reserved: plan.ReservedTargets)!
                        : baseTarget;
                    if (PathSafety.IsSameOrDescendant(target, path))
                        throw new IOException(LocalizationService.T("Msg.DragCopyIntoSelf", "不能将文件夹复制到自身或自身的子目录中。"));
                    if (Directory.Exists(target) || File.Exists(target))
                        throw new IOException(LocalizationService.F("Msg.DragFolderExists", "目标文件夹已存在：{0}", target));
                    plan.Items.Add(new FileTransferItem(path, target, IsDirectory: true));
                    plan.ReservedTargets.Add(target);
                }
                else if (File.Exists(path))
                {
                    var baseTarget = Path.Combine(currentDirectory, Path.GetFileName(path));
                    if (PathSafety.IsSamePath(path, baseTarget))
                        continue;
                    var target = plan.ReservedTargets.Contains(baseTarget)
                        ? ArchiveWorkflowHelper.GetUniquePath(baseTarget, reserved: plan.ReservedTargets)!
                        : baseTarget;
                    if (File.Exists(target) && !confirmOverwrite(target))
                    {
                        // Reserve the declined target so a later same-named item gets a unique
                        // name instead of asking the same overwrite question again.
                        plan.ReservedTargets.Add(target);
                        continue;
                    }
                    plan.Items.Add(new FileTransferItem(path, target, IsDirectory: false));
                    plan.ReservedTargets.Add(target);
                }
            }
            catch (Exception exception)
            {
                plan.Errors.Add(Path.GetFileName(path) + ": " + exception.Message);
            }
        }
        return plan;
    }

    public static void ExecuteTransferItem(FileTransferItem item, bool cut)
    {
        if (item.IsDirectory)
        {
            if (cut)
                Directory.Move(item.Source, item.Target);
            else
                FileTreeCopier.CopyDirectory(item.Source, item.Target);
        }
        else
        {
            if (cut)
                File.Move(item.Source, item.Target, overwrite: true);
            else
                File.Copy(item.Source, item.Target, overwrite: true);
        }
    }

    /// <summary>
    /// A cut clipboard is cleared only after every planned item moved with no errors, no skipped
    /// overwrite and no cancellation; any other outcome keeps the clipboard for a retry.
    /// </summary>
    public static bool ShouldClearClipboard(bool cut, int errorCount, bool skippedOrCancelled, bool completedAll)
        => cut && errorCount == 0 && !skippedOrCancelled && completedAll;

    public FileDeleteOutcome DeleteFileSystemItemsToRecycleBin(IReadOnlyList<FileSystemItemRef> items)
        => DeleteFileSystemItemsToRecycleBinCore(items, deleteOne: null);

    internal FileDeleteOutcome DeleteFileSystemItemsToRecycleBinCore(
        IReadOnlyList<FileSystemItemRef> items,
        Action<FileSystemItemRef>? deleteOne)
    {
        deleteOne ??= item =>
        {
            if (item.IsDirectory)
                VBFileSystem.DeleteDirectory(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            else
                VBFileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        };
        var errors = new List<string>();
        foreach (var item in items)
        {
            try
            {
                deleteOne(item);
            }
            catch (Exception exception)
            {
                errors.Add(item.Name + ": " + exception.Message);
            }
        }
        return new FileDeleteOutcome(errors);
    }
}
