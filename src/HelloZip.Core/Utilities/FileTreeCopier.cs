using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HelloZip.Core.Utilities;

/// <summary>
/// Safe recursive directory copy used by the UI's copy/drag/paste-to-folder operations.
/// It refuses recursive self-copies, refuses reparse points anywhere in the source tree,
/// and refuses to overwrite an existing destination.
///
/// All directory opens/creations and all source/destination file opens/creations are
/// handle-relative: NtCreateFile receives RootDirectory = an already-verified parent directory
/// handle and a leaf-only name, with OBJ_DONT_REPARSE + FILE_OPEN_REPARSE_POINT. Directory
/// handles are held without FILE_SHARE_DELETE for the whole copy. Converting a held directory
/// in place to a junction with FSCTL_SET_REPARSE_POINT is therefore detected both by the
/// per-use attribute re-check and by the kernel: relative creates/opens below it fail rather
/// than following the junction. Nothing is ever opened, created or deleted by a full path once
/// the guarded chains are pinned.
///
/// Ownership: the destination root is created with an atomic relative FILE_CREATE. Only if
/// that create succeeds is the root owned by this call; if another process creates the same
/// name first, the copy fails immediately and never adopts or deletes that directory. On
/// failure only entries created by this call (tracked file handles and created directory
/// handles) are removed, via handle dispositions; there is no recursive path-based delete.
/// </summary>
public static class FileTreeCopier
{
    // ---- Desired access -------------------------------------------------------------------
    // Specific file rights only: NtCreateFile rejects the GENERIC_* bits when RootDirectory
    // is used (STATUS_INVALID_PARAMETER), so relative opens must spell out each right.
    private const uint FileReadData = 0x0001;
    private const uint FileWriteData = 0x0002;
    private const uint FileAppendData = 0x0004;
    private const uint FileReadEa = 0x0008;
    private const uint FileWriteEa = 0x0010;
    private const uint Delete = 0x00010000;
    private const uint FileReadControl = 0x00020000;
    private const uint Synchronize = 0x00100000;

    private const uint FileListDirectory = 0x0001;
    private const uint FileAddFile = 0x0002;
    private const uint FileAddSubdirectory = 0x0004;
    private const uint FileTraverse = 0x0020;
    private const uint FileReadAttributes = 0x0080;
    private const uint FileWriteAttributes = 0x0100;

    private const uint SourceDirectoryAccess = FileListDirectory | FileTraverse | FileReadAttributes | Synchronize;

    // Created destination directories need enough rights to create children and to remove the
    // directory itself on failure. Existing destination ancestors are opened with just the
    // rights needed to create children; when the caller lacks those (an ancestor such as C:\ or
    // C:\Users that is not writable), they fall back to read/traverse only and any attempt to
    // create below them fails with access denied. (NtCreateFile rejects MAXIMUM_ALLOWED.)
    private const uint ExistingDestinationDirectoryAccess =
        FileListDirectory | FileTraverse | FileAddFile | FileAddSubdirectory | FileReadAttributes | Synchronize;
    private const uint CreatedDirectoryAccess = FileListDirectory | FileTraverse | FileAddFile | FileAddSubdirectory |
                                               FileReadAttributes | FileWriteAttributes | Delete | Synchronize;
    private const uint SourceFileAccess = FileReadData | FileReadEa | FileReadAttributes | Synchronize;
    private const uint CreatedFileAccess = FileReadData | FileWriteData | FileAppendData | FileReadEa | FileWriteEa |
                                          FileReadAttributes | FileWriteAttributes | FileReadControl | Delete | Synchronize;

    // ---- Share / disposition / create options ---------------------------------------------
    private const uint ShareRead = 1;
    private const uint ShareWrite = 2;
    private const uint ShareDelete = 4;

    private const uint FileOpen = 1;
    private const uint FileCreate = 2;

    private const uint FileDirectoryFile = 0x00000001;
    private const uint FileWriteThrough = 0x00000002;
    private const uint FileNonDirectoryFile = 0x00000040;
    private const uint FileSynchronousIoNonAlert = 0x00000020;
    private const uint FileOpenReparsePoint = 0x00200000;
    private const uint FileOpenForBackupIntent = 0x00004000;

    private const uint ObjCaseInsensitive = 0x0040;
    private const uint ObjDontReparse = 0x1000;
    // Absolute root anchors (drive letter, mapped drive, subst drive, UNC share root) are
    // object-manager symlinks/redirector roots that legitimately are or traverse a reparse
    // point. OBJ_DONT_REPARSE on the anchor makes NtCreateFile fail with
    // STATUS_REPARSE_POINT_ENCOUNTERED for every such root (R2-CORE-01), so the anchor is
    // opened without it; FILE_OPEN_REPARSE_POINT is kept and every descendant component still
    // requires OBJ_DONT_REPARSE. AdoptDirectory re-checks the opened root's attribute tag.
    private const uint RootObjectAttributes = ObjCaseInsensitive;

    // ---- Attributes / information classes -------------------------------------------------
    private const uint FileAttributeNormal = 0x80;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeReparsePoint = 0x400;
    private const uint FileAttributeReadOnly = 0x1;

    private const int FileBasicInfo = 0;
    private const int FileAttributeTagInfo = 9;
    private const int FileFullDirectoryInformation = 2;
    private const int FileDispositionInfoClass = 4;
    private const int FileDispositionInfoExClass = 21;

    private const uint FileDispositionFlagDelete = 0x1;
    private const uint FileDispositionFlagPosixSemantics = 0x2;
    private const uint FileDispositionFlagIgnoreReadOnlyAttribute = 0x10;

    // ---- NTSTATUS -------------------------------------------------------------------------
    private const int StatusObjectNameCollision = unchecked((int)0xC0000035);
    private const int StatusObjectNameNotFound = unchecked((int)0xC0000034);
    private const int StatusObjectPathNotFound = unchecked((int)0xC000003A);
    private const int StatusAccessDenied = unchecked((int)0xC0000022);
    private const int StatusNoMoreFiles = unchecked((int)0x80000006);

    private const int ErrorHandleEof = 38;

    // FileName offset inside FILE_FULL_DIR_INFORMATION (x64: 0x44; derived from EaSize offset + 4).
    private static readonly int FileFullDirFileNameOffset =
        (int)Marshal.OffsetOf<FileFullDirInformation>(nameof(FileFullDirInformation.EaSize)) + sizeof(uint);

    /// <summary>
    /// Test seam: invoked with the destination path immediately before the atomic destination-root
    /// create. Core.Tests uses it to simulate another process creating the destination directory
    /// between the existence pre-check and the guarded create.
    /// </summary>
    internal static Action<string>? BeforeDestinationCreateForTesting;

    /// <summary>
    /// Test seam: invoked with the freshly created destination root immediately after the owned
    /// atomic create, before any source entry is copied. Core.Tests uses it to inject a failure
    /// and to convert the still-empty directory in place to a junction.
    /// </summary>
    internal static Action<string>? AfterDestinationCreateForTesting;

    /// <summary>Test seam: forces FILE_DISPOSITION_INFO_EX (class 21) to fail with this Win32
    /// error so the classic FILE_DISPOSITION_INFO fallback can be exercised on NTFS.</summary>
    internal static int? ForceDispositionExErrorForTesting;

    public static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        string source;
        string destination;
        try
        {
            source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory));
            destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new IOException(CoreText.L("源目录或目标目录路径无效：", "Invalid source or destination directory path: ") + ex.Message, ex);
        }

        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException(CoreText.L("源目录不存在：", "Source directory does not exist: ") + source);
        if (PathSafety.IsSamePath(destination, source) || PathSafety.IsSameOrDescendant(destination, source))
            throw new IOException(CoreText.L("不能把目录复制到自身或自身的子目录中：", "Cannot copy a directory into itself or its descendants: ") + destination);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException(CoreText.L("目标已存在，拒绝覆盖：", "The destination already exists; refusing to overwrite: ") + destination);

        // Fast precheck for a clear error before creating anything; the guarded handles below
        // are the authoritative TOCTOU-resistant checks.
        EnsureNoReparsePoints(source);

        var guard = new DirectoryGuard();
        try
        {
            var sourceRoot = guard.OpenSource(source);
            var destinationRoot = guard.CreateDestination(destination, BeforeDestinationCreateForTesting);
            AfterDestinationCreateForTesting?.Invoke(destinationRoot.Path);
            CopyCore(sourceRoot, destinationRoot, guard);
            guard.Commit();
        }
        catch (Exception exception)
        {
            // Best-effort rollback of only the entries this call created. Handles are closed
            // inside CleanupCreated; a directory that gained foreign entries is left in place.
            guard.CleanupCreated();
            if (guard.CleanupFailures.Count > 0)
            {
                // Never silently drop a failed rollback: the original failure stays the inner
                // exception, but the caller is told which created entries remain on disk.
                throw new IOException(
                    CoreText.L("复制失败且部分新建条目未能回滚：", "The copy failed and some created entries could not be rolled back: ") +
                    string.Join("; ", guard.CleanupFailures), exception);
            }
            throw;
        }
    }

    private static void EnsureNoReparsePoints(string directory)
    {
        // Iterative walk: deep trees can exceed the call stack when long paths are enabled.
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(CoreText.L("源目录树包含重解析点（junction/symlink），拒绝复制：", "The source tree contains a reparse point (junction/symlink); refusing to copy: ") + current);
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(CoreText.L("源目录树包含重解析点（junction/symlink），拒绝复制：", "The source tree contains a reparse point (junction/symlink); refusing to copy: ") + entry);
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
            }
        }
    }

    private static void CopyCore(GuardedDirectory sourceDirectory, GuardedDirectory destinationDirectory, DirectoryGuard guard)
    {
        var pending = new Stack<(GuardedDirectory Source, GuardedDirectory Destination)>();
        pending.Push((sourceDirectory, destinationDirectory));
        while (pending.Count > 0)
        {
            var (currentSource, currentDestination) = pending.Pop();
            foreach (var entry in EnumerateDirectory(currentSource.Handle, currentSource.Path))
            {
                var name = entry.Name;
                var sourcePath = Combine(currentSource.Path, name);
                var targetPath = Combine(currentDestination.Path, name);
                if ((entry.Attributes & FileAttributeReparsePoint) != 0)
                    throw new IOException(CoreText.L("源目录树包含重解析点（junction/symlink），拒绝复制：", "The source tree contains a reparse point (junction/symlink); refusing to copy: ") + sourcePath);
                if ((entry.Attributes & FileAttributeDirectory) != 0)
                {
                    // Source directory and destination directory are both opened/created relative to
                    // the already-pinned parent handles; the authoritative checks happen in there.
                    var sourceChild = guard.OpenSourceChild(currentSource.Handle, name, sourcePath);
                    var destinationChild = guard.CreateDestinationChild(currentDestination.Handle, name, targetPath);
                    pending.Push((sourceChild, destinationChild));
                }
                else
                {
                    CopyFileGuarded(currentSource.Handle, name, sourcePath, currentDestination.Handle, targetPath, guard);
                }
            }
        }
    }

    private static void CopyFileGuarded(
        SafeFileHandle sourceDirectoryHandle, string leaf, string sourcePath,
        SafeFileHandle destinationDirectoryHandle, string destinationPath, DirectoryGuard guard)
    {
        // Source: handle-relative open with OBJ_DONT_REPARSE | FILE_OPEN_REPARSE_POINT, then the
        // actual opened handle's attribute tag is checked (never trust the enumeration alone).
        using var source = OpenSourceFile(sourceDirectoryHandle, leaf, sourcePath);

        // Destination: handle-relative atomic FILE_CREATE. The guard owns the returned handle
        // (kept open until Commit/CleanupCreated) so failure cleanup can remove exactly this file.
        var destination = guard.CreateDestinationFile(destinationDirectoryHandle, leaf, destinationPath);

        var buffer = new byte[81920];
        while (true)
        {
            if (!ReadFile(source, buffer, (uint)buffer.Length, out var read, IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == ErrorHandleEof)
                    break;
                throw new IOException(CoreText.L("读取源文件失败：", "Reading the source file failed: ") + sourcePath, new Win32Exception(error));
            }
            if (read == 0)
                break;
            if (!WriteFile(destination, buffer, read, out var written, IntPtr.Zero) || written != read)
                throw new IOException(CoreText.L("写入目标文件失败：", "Writing the destination file failed: ") + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));
        }
        if (!FlushFileBuffers(destination))
            throw new IOException(CoreText.L("刷新目标文件失败：", "Flushing the destination file failed: ") + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));

        CopyAlternateDataStreamsGuarded(source, destination, buffer);

        var basicSize = (uint)Marshal.SizeOf<FileBasicInfoData>();
        if (!GetBasicInfo(source, FileBasicInfo, out var basic, basicSize))
            throw new IOException(CoreText.L("无法读取源文件时间戳：", "Could not read the source file timestamps: ") + sourcePath, new Win32Exception(Marshal.GetLastWin32Error()));
        basic.FileAttributes &= ~(FileAttributeDirectory | FileAttributeReparsePoint);
        if (basic.FileAttributes == 0)
            basic.FileAttributes = FileAttributeNormal;
        if (!SetBasicInfo(destination, FileBasicInfo, ref basic, basicSize))
            throw new IOException(CoreText.L("无法恢复目标文件属性/时间戳：", "Could not restore the destination file attributes/timestamps: ") + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));
    }

    private static SafeFileHandle OpenSourceFile(SafeFileHandle sourceDirectoryHandle, string leaf, string sourcePath)
    {
        var status = NtCreateFileRelative(
            sourceDirectoryHandle, leaf, SourceFileAccess, ShareRead | ShareWrite | ShareDelete,
            FileOpen, FileNonDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint,
            ObjCaseInsensitive | ObjDontReparse, 0, out var raw);
        if (status < 0)
            throw new IOException(CoreText.L("无法打开源文件：", "Could not open the source file: ") + sourcePath, new Win32Exception(ToWin32Error(status)));
        var handle = new SafeFileHandle(raw, ownsHandle: true);
        try
        {
            if (!GetTagInfo(handle, out var tag))
                throw new IOException(CoreText.L("无法读取源文件属性：", "Could not read the source file attributes: ") + sourcePath, new Win32Exception(Marshal.GetLastWin32Error()));
            if ((tag.FileAttributes & FileAttributeReparsePoint) != 0)
                throw new IOException(CoreText.L("源文件树包含重解析点（junction/symlink），拒绝复制：", "The source file tree contains a reparse point (junction/symlink); refusing to copy: ") + sourcePath);
            if ((tag.FileAttributes & FileAttributeDirectory) != 0)
                throw new IOException(CoreText.L("源文件在复制前被替换为目录：", "The source file was replaced by a directory before copying: ") + sourcePath);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static List<DirectoryEntry> EnumerateDirectory(SafeFileHandle directoryHandle, string directoryPath)
    {
        var entries = new List<DirectoryEntry>();
        const int bufferSize = 2048;
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            var restartScan = true;
            while (true)
            {
                var status = NtQueryDirectoryFile(
                    directoryHandle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _,
                    buffer, bufferSize, FileFullDirectoryInformation, true,
                    IntPtr.Zero, restartScan);
                restartScan = false;
                if (status == StatusNoMoreFiles)
                    break;
                if (status < 0)
                    throw new IOException(CoreText.L("无法枚举源目录：", "Could not enumerate the source directory: ") + directoryPath, new Win32Exception(ToWin32Error(status)));

                var attributes = unchecked((uint)Marshal.ReadInt32(buffer, (int)Marshal.OffsetOf<FileFullDirInformation>(nameof(FileFullDirInformation.FileAttributes))));
                var nameLength = (uint)Marshal.ReadInt32(buffer, (int)Marshal.OffsetOf<FileFullDirInformation>(nameof(FileFullDirInformation.FileNameLength)));
                if (nameLength == 0 || (nameLength & 1) != 0 || nameLength > bufferSize - FileFullDirFileNameOffset)
                    throw new IOException(CoreText.L("目录枚举返回了无效条目：", "Directory enumeration returned an invalid entry: ") + directoryPath);
                var name = Marshal.PtrToStringUni(buffer + FileFullDirFileNameOffset, (int)(nameLength / 2)) ?? string.Empty;
                // NtQueryDirectoryFile also yields the "." and ".." pseudo-entries.
                if (name is "." or "..")
                    continue;
                if (name.Length == 0 || name.IndexOfAny(['\\', '/']) >= 0)
                    throw new IOException(CoreText.L("目录枚举返回了无效条目：", "Directory enumeration returned an invalid entry: ") + directoryPath);
                entries.Add(new DirectoryEntry(name, attributes));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return entries;
    }

    private static string Combine(string directory, string leaf)
        => directory.EndsWith('\\') ? directory + leaf : directory + '\\' + leaf;

    private static bool TrySplitAbsolute(string fullPath, out string root, out string ntRoot, out List<string> parts)
    {
        root = string.Empty;
        ntRoot = string.Empty;
        parts = [];
        var path = fullPath;
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
            path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path[4..];
        else if (path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return false;

        string rest;
        if (path.Length >= 3 && path[1] == ':' && path[2] == '\\')
        {
            root = path[..3];
            ntRoot = @"\??\" + root;
            rest = path[3..];
        }
        else if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var serverEnd = path.IndexOf('\\', 2);
            if (serverEnd < 0)
                return false;
            var shareEnd = path.IndexOf('\\', serverEnd + 1);
            if (shareEnd < 0)
            {
                root = path + "\\";
                ntRoot = @"\??\UNC\" + path[2..] + "\\";
                rest = string.Empty;
            }
            else
            {
                root = path[..(shareEnd + 1)];
                ntRoot = @"\??\UNC\" + path[2..(shareEnd + 1)];
                rest = path[(shareEnd + 1)..];
            }
        }
        else
        {
            return false;
        }

        foreach (var part in rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "." || part == "..")
                return false;
            parts.Add(part);
        }
        return true;
    }

    private static int ToWin32Error(int status) => unchecked((int)RtlNtStatusToDosError(unchecked((uint)status)));

    private static bool IsNotFound(int status) => status == StatusObjectNameNotFound || status == StatusObjectPathNotFound;

    /// <summary>Test seam: forces FileAttributeTagInfo to fail with this Win32 error so the
    /// FAT32/exFAT fallback can be exercised against real NTFS handles.</summary>
    internal static int? ForceTagInfoErrorForTesting;

    /// <summary>
    /// True when a FileAttributeTagInfo failure only means that the information class is not
    /// implemented here (FAT32/exFAT and some redirectors return ERROR_INVALID_PARAMETER 87,
    /// ERROR_NOT_SUPPORTED 50 or ERROR_INVALID_FUNCTION 1 for valid handles). Any other error is
    /// a real failure and must be reported as one.
    /// </summary>
    internal static bool IsTagInfoUnavailableError(int error)
        => error is ErrorInvalidParameter or ErrorInvalidFunction or ErrorNotSupported;

    /// <summary>
    /// Reads the attribute bits and reparse tag of an already-opened handle. FAT32/exFAT reject
    /// FileAttributeTagInfo (87), so fall back to GetFileInformationByHandle, which works on
    /// those volumes, and use its dwFileAttributes with a zero reparse tag. A real junction or
    /// symlink still carries FILE_ATTRIBUTE_REPARSE_POINT in those attributes, so every caller's
    /// reparse/directory checks remain in force; the fallback never bypasses them. Real failures
    /// are returned as failures with the Win32 error preserved for the caller's exception.
    /// </summary>
    private static bool GetTagInfo(SafeFileHandle handle, out FileAttributeTagInfoData info)
    {
        info = default;
        int error;
        if (ForceTagInfoErrorForTesting is { } forced)
        {
            error = forced;
        }
        else if (GetFileTagInfo(handle, FileAttributeTagInfo, out info, (uint)Marshal.SizeOf<FileAttributeTagInfoData>()))
        {
            return true;
        }
        else
        {
            error = Marshal.GetLastWin32Error();
        }

        if (!IsTagInfoUnavailableError(error))
        {
            Marshal.SetLastPInvokeError(error);
            return false;
        }

        if (!GetFileInformationByHandle(handle, out var byHandle))
            return false; // the caller sees GetFileInformationByHandle's own Win32 error

        info = new FileAttributeTagInfoData { FileAttributes = byHandle.FileAttributes, ReparseTag = 0 };
        return true;
    }

    private sealed record DirectoryEntry(string Name, uint Attributes);

    private sealed class GuardedDirectory
    {
        public GuardedDirectory(SafeFileHandle handle, string path, bool createdByUs)
        {
            Handle = handle;
            Path = path;
            CreatedByUs = createdByUs;
        }

        public SafeFileHandle Handle { get; }
        public string Path { get; }
        public bool CreatedByUs { get; }
    }

    private sealed class DirectoryGuard
    {
        private readonly List<GuardedDirectory> _opened = [];
        private readonly List<(SafeFileHandle Handle, string Path)> _createdFiles = [];
        private readonly List<string> _cleanupFailures = [];
        private bool _finished;

        /// <summary>Created entries whose delete disposition could not be set during rollback.</summary>
        public IReadOnlyList<string> CleanupFailures => _cleanupFailures;

        private void RecordCleanupFailure(string path) => _cleanupFailures.Add(path);

        // ---- Source side (read-only, never creates or deletes) -----------------------------

        public GuardedDirectory OpenSource(string fullPath)
        {
            if (!TrySplitAbsolute(fullPath, out var root, out var ntRoot, out var parts))
                throw new IOException(CoreText.L("不支持的源目录路径：", "Unsupported source directory path: ") + fullPath);
            var sourceLabel = CoreText.L("源目录", "source directory");
            var rootHandle = OpenRootDirectory(root, ntRoot, SourceDirectoryAccess, sourceLabel);
            var current = AdoptDirectory(rootHandle, root, createdByUs: false, sourceLabel);
            var currentPath = root;
            foreach (var part in parts)
            {
                currentPath = Combine(currentPath, part);
                var status = NtCreateFileRelative(
                    current.Handle, part, SourceDirectoryAccess, ShareRead | ShareWrite,
                    FileOpen, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                    ObjCaseInsensitive | ObjDontReparse, 0, out var raw);
                if (status < 0)
                    throw new IOException(CoreText.L("无法安全访问源目录（重解析点或权限不足）：", "Could not safely access the source directory (reparse point or access denied): ") + currentPath,
                        new Win32Exception(ToWin32Error(status)));
                // AdoptDirectory takes ownership of the handle (tracks it for Commit/Cleanup and
                // disposes it on validation failure).
#pragma warning disable CA2000
                current = AdoptDirectory(new SafeFileHandle(raw, ownsHandle: true), currentPath, createdByUs: false, sourceLabel);
#pragma warning restore CA2000
            }
            return current;
        }

        public GuardedDirectory OpenSourceChild(SafeFileHandle parentHandle, string leaf, string childPath)
        {
            var status = NtCreateFileRelative(
                parentHandle, leaf, SourceDirectoryAccess, ShareRead | ShareWrite,
                FileOpen, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                ObjCaseInsensitive | ObjDontReparse, 0, out var raw);
            if (status < 0)
                throw new IOException(CoreText.L("无法安全访问源目录（重解析点或权限不足）：", "Could not safely access the source directory (reparse point or access denied): ") + childPath,
                    new Win32Exception(ToWin32Error(status)));
            return AdoptDirectory(new SafeFileHandle(raw, ownsHandle: true), childPath, createdByUs: false, CoreText.L("源目录", "source directory"));
        }

        // ---- Destination side (ownership only for FILE_CREATE successes) -------------------

        public GuardedDirectory CreateDestination(string fullPath, Action<string>? beforeCreateLeaf)
        {
            if (!TrySplitAbsolute(fullPath, out var root, out var ntRoot, out var parts))
                throw new IOException(CoreText.L("不支持的目标目录路径：", "Unsupported destination directory path: ") + fullPath);
            if (parts.Count == 0)
                throw new IOException(CoreText.L("目标已存在，拒绝覆盖：", "The destination already exists; refusing to overwrite: ") + fullPath); // drive/share root always exists
            var destinationLabel = CoreText.L("目标目录", "destination directory");
            var parentLabel = CoreText.L("目标父目录", "destination parent directory");

            var current = AdoptDirectory(
                OpenDestinationRoot(root, ntRoot), root, createdByUs: false, parentLabel);
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                var childPath = Combine(current.Path, part);
                var isLeaf = i == parts.Count - 1;
                if (isLeaf)
                {
                    beforeCreateLeaf?.Invoke(fullPath);
                    var createStatus = NtCreateFileRelative(
                        current.Handle, part, CreatedDirectoryAccess, ShareRead | ShareWrite,
                        FileCreate, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                        ObjCaseInsensitive | ObjDontReparse, FileAttributeNormal, out var createdRaw);
                    if (createStatus == StatusObjectNameCollision)
                        throw new IOException(CoreText.L("目标已存在，拒绝覆盖：", "The destination already exists; refusing to overwrite: ") + fullPath);
                    if (createStatus < 0)
                        throw new IOException(CoreText.L("无法创建目标目录：", "Could not create the destination directory: ") + childPath, new Win32Exception(ToWin32Error(createStatus)));
                    // Only a successful atomic FILE_CREATE transfers ownership of the root here.
                    return AdoptDirectory(new SafeFileHandle(createdRaw, ownsHandle: true), childPath, createdByUs: true, destinationLabel);
                }

                // Intermediate component: must already exist, or be created by us and owned.
                var openStatus = NtCreateFileRelative(
                    current.Handle, part, ExistingDestinationDirectoryAccess, ShareRead | ShareWrite,
                    FileOpen, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                    ObjCaseInsensitive | ObjDontReparse, 0, out var existingRaw);
                if (openStatus == StatusAccessDenied)
                {
                    // Non-writable ancestor (for example C:\Users when creating under the user's
                    // own profile): traverse it read-only. Creating a child through this handle
                    // will fail with access denied, which is the correct outcome.
                    openStatus = NtCreateFileRelative(
                        current.Handle, part, SourceDirectoryAccess, ShareRead | ShareWrite,
                        FileOpen, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                        ObjCaseInsensitive | ObjDontReparse, 0, out existingRaw);
                }
                if (openStatus >= 0)
                {
                    current = AdoptDirectory(new SafeFileHandle(existingRaw, ownsHandle: true), childPath, createdByUs: false, parentLabel);
                    continue;
                }
                if (!IsNotFound(openStatus))
                    throw new IOException(CoreText.L("无法安全访问目标父目录（重解析点或权限不足）：", "Could not safely access the destination parent directory (reparse point or access denied): ") + childPath,
                        new Win32Exception(ToWin32Error(openStatus)));

                var intermediateStatus = NtCreateFileRelative(
                    current.Handle, part, CreatedDirectoryAccess, ShareRead | ShareWrite,
                    FileCreate, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                    ObjCaseInsensitive | ObjDontReparse, FileAttributeNormal, out var intermediateRaw);
                if (intermediateStatus == StatusObjectNameCollision)
                {
                    // Someone else created this intermediate directory concurrently: never adopt it.
                    throw new IOException(CoreText.L("目标目录在创建时被其他进程占用，拒绝继续：", "The destination directory was claimed by another process while being created; refusing to continue: ") + childPath);
                }
                if (intermediateStatus < 0)
                    throw new IOException(CoreText.L("无法创建目标目录：", "Could not create the destination directory: ") + childPath, new Win32Exception(ToWin32Error(intermediateStatus)));
                current = AdoptDirectory(new SafeFileHandle(intermediateRaw, ownsHandle: true), childPath, createdByUs: true, destinationLabel);
            }
            throw new InvalidOperationException("unreachable");
        }

        public GuardedDirectory CreateDestinationChild(SafeFileHandle parentHandle, string leaf, string childPath)
        {
            var status = NtCreateFileRelative(
                parentHandle, leaf, CreatedDirectoryAccess, ShareRead | ShareWrite,
                FileCreate, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                ObjCaseInsensitive | ObjDontReparse, FileAttributeNormal, out var raw);
            if (status == StatusObjectNameCollision)
                throw new IOException(CoreText.L("目标已存在，拒绝覆盖：", "The destination already exists; refusing to overwrite: ") + childPath);
            if (status < 0)
                throw new IOException(CoreText.L("无法创建目标目录：", "Could not create the destination directory: ") + childPath, new Win32Exception(ToWin32Error(status)));
            return AdoptDirectory(new SafeFileHandle(raw, ownsHandle: true), childPath, createdByUs: true, CoreText.L("目标目录", "destination directory"));
        }

        public SafeFileHandle CreateDestinationFile(SafeFileHandle parentHandle, string leaf, string destinationPath)
        {
            var status = NtCreateFileRelative(
                parentHandle, leaf, CreatedFileAccess, ShareRead,
                FileCreate, FileNonDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileWriteThrough,
                ObjCaseInsensitive | ObjDontReparse, FileAttributeNormal, out var raw);
            if (status == StatusObjectNameCollision)
                throw new IOException(CoreText.L("目标文件已存在，拒绝覆盖：", "The destination file already exists; refusing to overwrite: ") + destinationPath);
            if (status < 0)
                throw new IOException(CoreText.L("无法创建目标文件：", "Could not create the destination file: ") + destinationPath, new Win32Exception(ToWin32Error(status)));
            var handle = new SafeFileHandle(raw, ownsHandle: true);
            // Own the newly created file immediately: even if an attribute check below throws,
            // rollback must be able to remove exactly this created entry through its handle.
            _createdFiles.Add((handle, destinationPath));
            if (!GetTagInfo(handle, out var tag))
                throw new IOException(CoreText.L("无法读取目标文件属性：", "Could not read the destination file attributes: ") + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));
            if ((tag.FileAttributes & (FileAttributeReparsePoint | FileAttributeDirectory)) != 0)
                throw new IOException(CoreText.L("目标文件创建后不是普通文件：", "The created destination entry is not a regular file: ") + destinationPath);
            return handle;
        }

        // ---- Handle validation / ownership helpers ----------------------------------------

        private SafeFileHandle OpenRootDirectory(string displayRoot, string ntRoot, uint access, string label)
        {
            var status = NtCreateFileAbsolute(
                ntRoot, access, ShareRead | ShareWrite, FileOpen,
                FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                RootObjectAttributes, 0, out var raw);
            if (status < 0)
                throw new IOException(CoreText.F("无法安全访问{0}：", "Could not safely access the {0}: ", label) + displayRoot, new Win32Exception(ToWin32Error(status)));
            return new SafeFileHandle(raw, ownsHandle: true);
        }

        private SafeFileHandle OpenDestinationRoot(string displayRoot, string ntRoot)
        {
            var status = NtCreateFileAbsolute(
                ntRoot, ExistingDestinationDirectoryAccess, ShareRead | ShareWrite, FileOpen,
                FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                RootObjectAttributes, 0, out var raw);
            if (status == StatusAccessDenied)
            {
                status = NtCreateFileAbsolute(
                    ntRoot, SourceDirectoryAccess, ShareRead | ShareWrite, FileOpen,
                    FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                    RootObjectAttributes, 0, out raw);
            }
            if (status < 0)
                throw new IOException(CoreText.L("无法安全访问目标父目录：", "Could not safely access the destination parent directory: ") + displayRoot, new Win32Exception(ToWin32Error(status)));
            return new SafeFileHandle(raw, ownsHandle: true);
        }

        private GuardedDirectory AdoptDirectory(SafeFileHandle handle, string path, bool createdByUs, string label)
        {
            // Re-read the attribute tag on the opened handle itself: rejects a final reparse
            // point and non-directories regardless of what the caller believed about the path.
            if (!GetTagInfo(handle, out var tag))
            {
                var error = Marshal.GetLastWin32Error();
                RemoveUntrackedDirectoryHandle(handle, path, createdByUs);
                throw new IOException(CoreText.F("无法读取{0}属性：", "Could not read attributes of the {0}: ", label) + path, new Win32Exception(error));
            }
            if ((tag.FileAttributes & FileAttributeDirectory) == 0 || (tag.FileAttributes & FileAttributeReparsePoint) != 0)
            {
                RemoveUntrackedDirectoryHandle(handle, path, createdByUs);
                throw new IOException(CoreText.F("{0}是重解析点或不是目录，拒绝访问：", "The {0} is a reparse point or not a directory; access refused: ", label) + path);
            }
            var guarded = new GuardedDirectory(handle, path, createdByUs);
            _opened.Add(guarded);
            return guarded;
        }

        private void RemoveUntrackedDirectoryHandle(SafeFileHandle handle, string path, bool createdByUs)
        {
            if (createdByUs && !TrySetDeleteDisposition(handle))
                RecordCleanupFailure(path);
            handle.Dispose();
        }

        // ---- Commit / rollback ------------------------------------------------------------

        /// <summary>Success: keep every created entry, only release handles.</summary>
        public void Commit()
        {
            if (_finished) return;
            _finished = true;
            foreach (var file in _createdFiles)
                file.Handle.Dispose();
            _createdFiles.Clear();
            for (var i = _opened.Count - 1; i >= 0; i--)
                _opened[i].Handle.Dispose();
            _opened.Clear();
        }

        /// <summary>
        /// Failure: remove only entries this call created. Created files are unlinked through
        /// their own handles; created directories are marked for deletion through their own
        /// handles (deepest first) and are only removed if empty. Non-owned handles are merely
        /// closed. Never follows a reparse point and never recursively deletes anything.
        /// </summary>
        public void CleanupCreated()
        {
            if (_finished) return;
            _finished = true;
            for (var i = _createdFiles.Count - 1; i >= 0; i--)
            {
                var file = _createdFiles[i];
                try
                {
                    if (!TrySetDeleteDisposition(file.Handle))
                        RecordCleanupFailure(file.Path);
                }
                catch
                {
                    RecordCleanupFailure(file.Path);
                }
                try { file.Handle.Dispose(); } catch { }
            }
            _createdFiles.Clear();
            for (var i = _opened.Count - 1; i >= 0; i--)
            {
                var directory = _opened[i];
                try
                {
                    if (directory.CreatedByUs && !TrySetDeleteDisposition(directory.Handle))
                        RecordCleanupFailure(directory.Path);
                }
                catch
                {
                    // A directory holding foreign entries legitimately stays in place; record
                    // only entries we created whose disposition could not be set.
                    if (directory.CreatedByUs)
                        RecordCleanupFailure(directory.Path);
                }
                try { directory.Handle.Dispose(); } catch { }
            }
            _opened.Clear();
        }

        /// <summary>
        /// Marks an entry created by this call for deletion through its own handle. NTFS and
        /// POSIX-aware filesystems accept FILE_DISPOSITION_INFO_EX (class 21) with the
        /// ignore-read-only / POSIX flags. FAT32/exFAT and some redirectors reject that
        /// information class with ERROR_INVALID_PARAMETER (87), ERROR_NOT_SUPPORTED (50) or
        /// ERROR_INVALID_FUNCTION (1); fall back to the classic FILE_DISPOSITION_INFO (class 4),
        /// clearing the ReadOnly bit through the same handle first and restoring it if the
        /// classic disposition cannot be set. Returns false when the entry could not be marked
        /// (it would remain after the handle closes) so rollback callers can report it instead
        /// of silently leaving entries behind.
        /// </summary>
        private static bool TrySetDeleteDisposition(SafeFileHandle handle)
        {
            var info = new FileDispositionInfoExData
            {
                Flags = FileDispositionFlagDelete | FileDispositionFlagPosixSemantics | FileDispositionFlagIgnoreReadOnlyAttribute,
            };
            int error;
            if (ForceDispositionExErrorForTesting is { } forced)
            {
                error = forced;
            }
            else if (SetDispositionInfoEx(handle, FileDispositionInfoExClass, ref info, (uint)Marshal.SizeOf<FileDispositionInfoExData>()))
            {
                return true;
            }
            else
            {
                error = Marshal.GetLastWin32Error();
            }
            if (error is not (ErrorInvalidParameter or ErrorInvalidFunction or ErrorNotSupported))
            {
                Marshal.SetLastPInvokeError(error);
                return false;
            }

            // Classic FILE_DISPOSITION_INFO. It needs the DELETE access already held by the
            // handles of entries this call created, and it does not know about ReadOnly: clear
            // that bit through the same handle first, restoring it if the disposition fails so
            // a failed rollback does not leave the attributes damaged.
            var basicSize = (uint)Marshal.SizeOf<FileBasicInfoData>();
            FileBasicInfoData originalBasic = default;
            var readOnlyCleared = false;
            if (GetBasicInfo(handle, FileBasicInfo, out var basic, basicSize) &&
                (basic.FileAttributes & FileAttributeReadOnly) != 0)
            {
                originalBasic = basic;
                basic.FileAttributes &= ~FileAttributeReadOnly;
                if (basic.FileAttributes == 0)
                    basic.FileAttributes = FileAttributeNormal;
                if (!SetBasicInfo(handle, FileBasicInfo, ref basic, basicSize))
                    return false;
                readOnlyCleared = true;
            }

            var legacy = new FileDispositionInfoData { DeleteFile = true };
            var marked = SetDispositionInfo(handle, FileDispositionInfoClass, ref legacy, (uint)Marshal.SizeOf<FileDispositionInfoData>());
            if (!marked && readOnlyCleared)
            {
                try { _ = SetBasicInfo(handle, FileBasicInfo, ref originalBasic, basicSize); } catch { }
            }
            return marked;
        }
    }

    // ---- Handle-relative NT create / query helpers -----------------------------------------

    private static int NtCreateFileAbsolute(
        string ntPath, uint desiredAccess, uint shareAccess, uint createDisposition, uint createOptions,
        uint objectAttributes, uint fileAttributes, out IntPtr rawHandle)
        => NtCreateFileCore(IntPtr.Zero, ntPath, desiredAccess, shareAccess, createDisposition, createOptions,
            objectAttributes, fileAttributes, out rawHandle);

    private static int NtCreateFileRelative(
        SafeFileHandle parentDirectory, string leaf, uint desiredAccess, uint shareAccess, uint createDisposition,
        uint createOptions, uint objectAttributes, uint fileAttributes, out IntPtr rawHandle)
    {
        if (string.IsNullOrEmpty(leaf) || leaf.IndexOfAny(['\\', '/', ':']) >= 0)
        {
            rawHandle = IntPtr.Zero;
            return unchecked((int)0xC000000D); // STATUS_INVALID_PARAMETER: only leaf names may be relative
        }
        return NtCreateFileCore(parentDirectory.DangerousGetHandle(), leaf, desiredAccess, shareAccess,
            createDisposition, createOptions, objectAttributes, fileAttributes, out rawHandle);
    }

    private static int NtCreateFileStreamRelative(
        SafeFileHandle fileHandle, string streamName, uint desiredAccess, uint shareAccess, uint createDisposition,
        uint createOptions, uint objectAttributes, uint fileAttributes, out IntPtr rawHandle)
    {
        if (string.IsNullOrEmpty(streamName) ||
            !streamName.StartsWith(':') ||
            !streamName.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(streamName, "::$DATA", StringComparison.OrdinalIgnoreCase) ||
            streamName.IndexOfAny(['\\', '/']) >= 0)
        {
            rawHandle = IntPtr.Zero;
            return unchecked((int)0xC000000D);
        }
        return NtCreateFileCore(fileHandle.DangerousGetHandle(), streamName, desiredAccess, shareAccess,
            createDisposition, createOptions, objectAttributes, fileAttributes, out rawHandle);
    }

    private static int NtCreateFileCore(
        IntPtr rootDirectory, string name, uint desiredAccess, uint shareAccess, uint createDisposition,
        uint createOptions, uint objectAttributes, uint fileAttributes, out IntPtr rawHandle)
    {
        rawHandle = IntPtr.Zero;
        var nameBytes = Encoding.Unicode.GetBytes(name);
        if (nameBytes.Length == 0 || nameBytes.Length > ushort.MaxValue - 2)
            return unchecked((int)0xC000000D);
        var nameBuffer = Marshal.AllocHGlobal(nameBytes.Length + 2);
        var unicodeStringBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeStringData>());
        try
        {
            Marshal.Copy(nameBytes, 0, nameBuffer, nameBytes.Length);
            Marshal.WriteInt16(nameBuffer, nameBytes.Length, 0);
            var unicodeString = new UnicodeStringData
            {
                Length = (ushort)nameBytes.Length,
                MaximumLength = (ushort)(nameBytes.Length + 2),
                Buffer = nameBuffer,
            };
            Marshal.StructureToPtr(unicodeString, unicodeStringBuffer, false);
            var attributes = new ObjectAttributesData
            {
                Length = (uint)Marshal.SizeOf<ObjectAttributesData>(),
                RootDirectory = rootDirectory,
                ObjectName = unicodeStringBuffer,
                Attributes = objectAttributes,
            };
            return NtCreateFile(
                out rawHandle, desiredAccess, ref attributes, out _, IntPtr.Zero, fileAttributes,
                shareAccess, createDisposition, createOptions, IntPtr.Zero, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(unicodeStringBuffer);
            Marshal.FreeHGlobal(nameBuffer);
        }
    }

    // ---- Native interop --------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeStringData
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributesData
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlockData
    {
        public IntPtr Status;
        public IntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfoData
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformationData
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfoData
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoExData
    {
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoData
    {
        [MarshalAs(UnmanagedType.U1)]
        public bool DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileFullDirInformation
    {
        public uint NextEntryOffset;
        public uint FileIndex;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public long EndOfFile;
        public long AllocationSize;
        public uint FileAttributes;
        public uint FileNameLength;
        public uint EaSize;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtCreateFile(
        out IntPtr FileHandle, uint DesiredAccess, ref ObjectAttributesData ObjectAttributes,
        out IoStatusBlockData IoStatusBlock, IntPtr AllocationSize, uint FileAttributes, uint ShareAccess,
        uint CreateDisposition, uint CreateOptions, IntPtr EaBuffer, uint EaLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryDirectoryFile(
        SafeFileHandle FileHandle, IntPtr Event, IntPtr ApcRoutine, IntPtr ApcContext,
        out IoStatusBlockData IoStatusBlock, IntPtr FileInformation, uint Length,
        int FileInformationClass, [MarshalAs(UnmanagedType.U1)] bool ReturnSingleEntry,
        IntPtr FileName, [MarshalAs(UnmanagedType.U1)] bool RestartScan);

    [DllImport("ntdll.dll")]
    private static extern uint RtlNtStatusToDosError(uint status);

    private const int FileStreamInfoClass = 7;
    private const int ErrorMoreData = 234;
    private const int ErrorInvalidParameter = 87;
    private const int ErrorInvalidFunction = 1;
    private const int ErrorNotSupported = 50;

    private static readonly int FileStreamInfoNameOffset =
        (int)Marshal.OffsetOf<FileStreamInfoHeader>(nameof(FileStreamInfoHeader.StreamAllocationSize)) + sizeof(long);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStreamInfoHeader
    {
        public uint NextEntryOffset;
        public uint StreamNameLength;
        public long StreamSize;
        public long StreamAllocationSize;
    }

    private static void CopyAlternateDataStreamsGuarded(
        SafeFileHandle sourceFile, SafeFileHandle destinationFile, byte[] buffer)
    {
        var streamNames = EnumerateAlternateDataStreams(sourceFile);
        if (streamNames.Count == 0)
            return;
        foreach (var streamName in streamNames)
        {
            // Alternate data streams are best-effort metadata: FAT32/exFAT and some network
            // shares do not support named streams, and an unreadable stream must not abort
            // copying the regular file data. Skip that stream and keep copying the rest.
            var srcStatus = NtCreateFileStreamRelative(
                sourceFile, streamName, SourceFileAccess, ShareRead | ShareWrite | ShareDelete,
                FileOpen, FileNonDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint,
                ObjCaseInsensitive | ObjDontReparse, 0, out var srcRaw);
            if (srcStatus < 0)
                continue;
            using var srcStream = new SafeFileHandle(srcRaw, ownsHandle: true);

            var dstStatus = NtCreateFileStreamRelative(
                destinationFile, streamName,
                FileWriteData | FileAppendData | FileWriteAttributes | Synchronize,
                ShareRead | ShareWrite | ShareDelete,
                FileCreate, FileNonDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileWriteThrough,
                ObjCaseInsensitive | ObjDontReparse, FileAttributeNormal, out var dstRaw);
            if (dstStatus < 0)
                continue;
            using var dstStream = new SafeFileHandle(dstRaw, ownsHandle: true);

            var copyFailed = false;
            while (true)
            {
                if (!ReadFile(srcStream, buffer, (uint)buffer.Length, out var read, IntPtr.Zero))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == ErrorHandleEof)
                        break;
                    copyFailed = true;
                    break;
                }
                if (read == 0)
                    break;
                if (!WriteFile(dstStream, buffer, read, out var written, IntPtr.Zero) || written != read)
                {
                    copyFailed = true;
                    break;
                }
            }
            if (!copyFailed)
                _ = FlushFileBuffers(dstStream);
        }
    }

    private static List<string> EnumerateAlternateDataStreams(SafeFileHandle fileHandle)
    {
        var result = new List<string>();
        var bufferSize = 16384;
        const int maxBufferSize = 4 * 1024 * 1024;
        while (bufferSize <= maxBufferSize)
        {
            var buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                if (!GetFileStreamInfo(fileHandle, FileStreamInfoClass, buffer, (uint)bufferSize))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == ErrorMoreData)
                    {
                        bufferSize *= 2;
                        continue;
                    }
                    if (error is ErrorInvalidParameter or ErrorInvalidFunction or ErrorNotSupported or ErrorHandleEof)
                        return result; // filesystem without named streams
                    return result;
                }
                var offset = 0;
                while (true)
                {
                    var current = IntPtr.Add(buffer, offset);
                    var info = Marshal.PtrToStructure<FileStreamInfoHeader>(current);
                    if (info.StreamNameLength > 0 && (info.StreamNameLength % 2) == 0)
                    {
                        var chars = (int)(info.StreamNameLength / 2);
                        var name = Marshal.PtrToStringUni(IntPtr.Add(current, FileStreamInfoNameOffset), chars);
                        if (!string.IsNullOrEmpty(name) &&
                            name.StartsWith(':') &&
                            name.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(name, "::$DATA", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add(name);
                        }
                    }
                    if (info.NextEntryOffset == 0)
                        break;
                    offset += checked((int)info.NextEntryOffset);
                }
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return result;
    }

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileStreamInfo(
        SafeFileHandle hFile, int fileInformationClass, IntPtr lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileTagInfo(
        SafeFileHandle hFile, int fileInformationClass, out FileAttributeTagInfoData lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile, out ByHandleFileInformationData lpFileInformation);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetBasicInfo(
        SafeFileHandle hFile, int fileInformationClass, out FileBasicInfoData lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetBasicInfo(
        SafeFileHandle hFile, int fileInformationClass, ref FileBasicInfoData lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDispositionInfoEx(
        SafeFileHandle hFile, int fileInformationClass, ref FileDispositionInfoExData lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDispositionInfo(
        SafeFileHandle hFile, int fileInformationClass, ref FileDispositionInfoData lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(
        SafeFileHandle hFile, [Out] byte[] lpBuffer, uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(
        SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle hFile);
}
