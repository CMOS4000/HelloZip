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

    private const int FileBasicInfo = 0;
    private const int FileAttributeTagInfo = 9;
    private const int FileFullDirectoryInformation = 2;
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
            throw new IOException("源目录或目标目录路径无效：" + ex.Message, ex);
        }

        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("源目录不存在：" + source);
        if (PathSafety.IsSamePath(destination, source) || PathSafety.IsSameOrDescendant(destination, source))
            throw new IOException("不能把目录复制到自身或自身的子目录中：" + destination);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("目标已存在，拒绝覆盖：" + destination);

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
        catch
        {
            // Best-effort rollback of only the entries this call created. Handles are closed
            // inside CleanupCreated; a directory that gained foreign entries is left in place.
            guard.CleanupCreated();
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
                throw new IOException("源目录树包含重解析点（junction/symlink），拒绝复制：" + current);
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("源目录树包含重解析点（junction/symlink），拒绝复制：" + entry);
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
                    throw new IOException("源目录树包含重解析点（junction/symlink），拒绝复制：" + sourcePath);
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
                throw new IOException("读取源文件失败：" + sourcePath, new Win32Exception(error));
            }
            if (read == 0)
                break;
            if (!WriteFile(destination, buffer, read, out var written, IntPtr.Zero) || written != read)
                throw new IOException("写入目标文件失败：" + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));
        }
        if (!FlushFileBuffers(destination))
            throw new IOException("刷新目标文件失败：" + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));

        CopyAlternateDataStreamsGuarded(source, destination, buffer);

        var basicSize = (uint)Marshal.SizeOf<FileBasicInfoData>();
        if (!GetBasicInfo(source, FileBasicInfo, out var basic, basicSize))
            throw new IOException("无法读取源文件时间戳：" + sourcePath, new Win32Exception(Marshal.GetLastWin32Error()));
        basic.FileAttributes &= ~(FileAttributeDirectory | FileAttributeReparsePoint);
        if (basic.FileAttributes == 0)
            basic.FileAttributes = FileAttributeNormal;
        if (!SetBasicInfo(destination, FileBasicInfo, ref basic, basicSize))
            throw new IOException("无法恢复目标文件属性/时间戳：" + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));
    }

    private static SafeFileHandle OpenSourceFile(SafeFileHandle sourceDirectoryHandle, string leaf, string sourcePath)
    {
        var status = NtCreateFileRelative(
            sourceDirectoryHandle, leaf, SourceFileAccess, ShareRead | ShareWrite | ShareDelete,
            FileOpen, FileNonDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint,
            ObjCaseInsensitive | ObjDontReparse, 0, out var raw);
        if (status < 0)
            throw new IOException("无法打开源文件：" + sourcePath, new Win32Exception(ToWin32Error(status)));
        var handle = new SafeFileHandle(raw, ownsHandle: true);
        try
        {
            if (!GetTagInfo(handle, out var tag))
                throw new IOException("无法读取源文件属性：" + sourcePath, new Win32Exception(Marshal.GetLastWin32Error()));
            if ((tag.FileAttributes & FileAttributeReparsePoint) != 0)
                throw new IOException("源文件树包含重解析点（junction/symlink），拒绝复制：" + sourcePath);
            if ((tag.FileAttributes & FileAttributeDirectory) != 0)
                throw new IOException("源文件在复制前被替换为目录：" + sourcePath);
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
                    throw new IOException("无法枚举源目录：" + directoryPath, new Win32Exception(ToWin32Error(status)));

                var attributes = unchecked((uint)Marshal.ReadInt32(buffer, (int)Marshal.OffsetOf<FileFullDirInformation>(nameof(FileFullDirInformation.FileAttributes))));
                var nameLength = (uint)Marshal.ReadInt32(buffer, (int)Marshal.OffsetOf<FileFullDirInformation>(nameof(FileFullDirInformation.FileNameLength)));
                if (nameLength == 0 || (nameLength & 1) != 0 || nameLength > bufferSize - FileFullDirFileNameOffset)
                    throw new IOException("目录枚举返回了无效条目：" + directoryPath);
                var name = Marshal.PtrToStringUni(buffer + FileFullDirFileNameOffset, (int)(nameLength / 2)) ?? string.Empty;
                // NtQueryDirectoryFile also yields the "." and ".." pseudo-entries.
                if (name is "." or "..")
                    continue;
                if (name.Length == 0 || name.IndexOfAny(['\\', '/']) >= 0)
                    throw new IOException("目录枚举返回了无效条目：" + directoryPath);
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

    private static bool GetTagInfo(SafeFileHandle handle, out FileAttributeTagInfoData info)
        => GetFileTagInfo(handle, FileAttributeTagInfo, out info, (uint)Marshal.SizeOf<FileAttributeTagInfoData>());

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
        private readonly List<SafeFileHandle> _createdFiles = [];
        private bool _finished;

        // ---- Source side (read-only, never creates or deletes) -----------------------------

        public GuardedDirectory OpenSource(string fullPath)
        {
            if (!TrySplitAbsolute(fullPath, out var root, out var ntRoot, out var parts))
                throw new IOException("不支持的源目录路径：" + fullPath);
            var rootHandle = OpenRootDirectory(root, ntRoot, SourceDirectoryAccess, "源目录");
            var current = AdoptDirectory(rootHandle, root, createdByUs: false, "源目录");
            var currentPath = root;
            foreach (var part in parts)
            {
                currentPath = Combine(currentPath, part);
                var status = NtCreateFileRelative(
                    current.Handle, part, SourceDirectoryAccess, ShareRead | ShareWrite,
                    FileOpen, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                    ObjCaseInsensitive | ObjDontReparse, 0, out var raw);
                if (status < 0)
                    throw new IOException("无法安全访问源目录（重解析点或权限不足）：" + currentPath,
                        new Win32Exception(ToWin32Error(status)));
                // AdoptDirectory takes ownership of the handle (tracks it for Commit/Cleanup and
                // disposes it on validation failure).
#pragma warning disable CA2000
                current = AdoptDirectory(new SafeFileHandle(raw, ownsHandle: true), currentPath, createdByUs: false, "源目录");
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
                throw new IOException("无法安全访问源目录（重解析点或权限不足）：" + childPath,
                    new Win32Exception(ToWin32Error(status)));
            return AdoptDirectory(new SafeFileHandle(raw, ownsHandle: true), childPath, createdByUs: false, "源目录");
        }

        // ---- Destination side (ownership only for FILE_CREATE successes) -------------------

        public GuardedDirectory CreateDestination(string fullPath, Action<string>? beforeCreateLeaf)
        {
            if (!TrySplitAbsolute(fullPath, out var root, out var ntRoot, out var parts))
                throw new IOException("不支持的目标目录路径：" + fullPath);
            if (parts.Count == 0)
                throw new IOException("目标已存在，拒绝覆盖：" + fullPath); // drive/share root always exists

            var current = AdoptDirectory(
                OpenDestinationRoot(root, ntRoot), root, createdByUs: false, "目标父目录");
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
                        throw new IOException("目标已存在，拒绝覆盖：" + fullPath);
                    if (createStatus < 0)
                        throw new IOException("无法创建目标目录：" + childPath, new Win32Exception(ToWin32Error(createStatus)));
                    // Only a successful atomic FILE_CREATE transfers ownership of the root here.
                    return AdoptDirectory(new SafeFileHandle(createdRaw, ownsHandle: true), childPath, createdByUs: true, "目标目录");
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
                    current = AdoptDirectory(new SafeFileHandle(existingRaw, ownsHandle: true), childPath, createdByUs: false, "目标父目录");
                    continue;
                }
                if (!IsNotFound(openStatus))
                    throw new IOException("无法安全访问目标父目录（重解析点或权限不足）：" + childPath,
                        new Win32Exception(ToWin32Error(openStatus)));

                var intermediateStatus = NtCreateFileRelative(
                    current.Handle, part, CreatedDirectoryAccess, ShareRead | ShareWrite,
                    FileCreate, FileDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileOpenForBackupIntent,
                    ObjCaseInsensitive | ObjDontReparse, FileAttributeNormal, out var intermediateRaw);
                if (intermediateStatus == StatusObjectNameCollision)
                {
                    // Someone else created this intermediate directory concurrently: never adopt it.
                    throw new IOException("目标目录在创建时被其他进程占用，拒绝继续：" + childPath);
                }
                if (intermediateStatus < 0)
                    throw new IOException("无法创建目标目录：" + childPath, new Win32Exception(ToWin32Error(intermediateStatus)));
                current = AdoptDirectory(new SafeFileHandle(intermediateRaw, ownsHandle: true), childPath, createdByUs: true, "目标目录");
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
                throw new IOException("目标已存在，拒绝覆盖：" + childPath);
            if (status < 0)
                throw new IOException("无法创建目标目录：" + childPath, new Win32Exception(ToWin32Error(status)));
            return AdoptDirectory(new SafeFileHandle(raw, ownsHandle: true), childPath, createdByUs: true, "目标目录");
        }

        public SafeFileHandle CreateDestinationFile(SafeFileHandle parentHandle, string leaf, string destinationPath)
        {
            var status = NtCreateFileRelative(
                parentHandle, leaf, CreatedFileAccess, ShareRead,
                FileCreate, FileNonDirectoryFile | FileSynchronousIoNonAlert | FileOpenReparsePoint | FileWriteThrough,
                ObjCaseInsensitive | ObjDontReparse, FileAttributeNormal, out var raw);
            if (status == StatusObjectNameCollision)
                throw new IOException("目标文件已存在，拒绝覆盖：" + destinationPath);
            if (status < 0)
                throw new IOException("无法创建目标文件：" + destinationPath, new Win32Exception(ToWin32Error(status)));
            var handle = new SafeFileHandle(raw, ownsHandle: true);
            // Own the newly created file immediately: even if an attribute check below throws,
            // rollback must be able to remove exactly this created entry through its handle.
            _createdFiles.Add(handle);
            if (!GetTagInfo(handle, out var tag))
                throw new IOException("无法读取目标文件属性：" + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));
            if ((tag.FileAttributes & (FileAttributeReparsePoint | FileAttributeDirectory)) != 0)
                throw new IOException("目标文件创建后不是普通文件：" + destinationPath);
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
                throw new IOException($"无法安全访问{label}：" + displayRoot, new Win32Exception(ToWin32Error(status)));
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
                throw new IOException("无法安全访问目标父目录：" + displayRoot, new Win32Exception(ToWin32Error(status)));
            return new SafeFileHandle(raw, ownsHandle: true);
        }

        private GuardedDirectory AdoptDirectory(SafeFileHandle handle, string path, bool createdByUs, string label)
        {
            // Re-read the attribute tag on the opened handle itself: rejects a final reparse
            // point and non-directories regardless of what the caller believed about the path.
            if (!GetTagInfo(handle, out var tag))
            {
                var error = Marshal.GetLastWin32Error();
                RemoveUntrackedDirectoryHandle(handle, createdByUs);
                throw new IOException($"无法读取{label}属性：" + path, new Win32Exception(error));
            }
            if ((tag.FileAttributes & FileAttributeDirectory) == 0 || (tag.FileAttributes & FileAttributeReparsePoint) != 0)
            {
                RemoveUntrackedDirectoryHandle(handle, createdByUs);
                throw new IOException($"{label}是重解析点或不是目录，拒绝访问：" + path);
            }
            var guarded = new GuardedDirectory(handle, path, createdByUs);
            _opened.Add(guarded);
            return guarded;
        }

        private static void RemoveUntrackedDirectoryHandle(SafeFileHandle handle, bool createdByUs)
        {
            if (createdByUs)
                TrySetDeleteDisposition(handle);
            handle.Dispose();
        }

        // ---- Commit / rollback ------------------------------------------------------------

        /// <summary>Success: keep every created entry, only release handles.</summary>
        public void Commit()
        {
            if (_finished) return;
            _finished = true;
            foreach (var file in _createdFiles)
                file.Dispose();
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
                    TrySetDeleteDisposition(file);
                }
                catch
                {
                    // best effort
                }
                try { file.Dispose(); } catch { }
            }
            _createdFiles.Clear();
            for (var i = _opened.Count - 1; i >= 0; i--)
            {
                var directory = _opened[i];
                try
                {
                    if (directory.CreatedByUs)
                        TrySetDeleteDisposition(directory.Handle);
                }
                catch
                {
                    // best effort: a directory holding foreign entries is left in place
                }
                try { directory.Handle.Dispose(); } catch { }
            }
            _opened.Clear();
        }

        private static void TrySetDeleteDisposition(SafeFileHandle handle)
        {
            var info = new FileDispositionInfoExData
            {
                Flags = FileDispositionFlagDelete | FileDispositionFlagPosixSemantics | FileDispositionFlagIgnoreReadOnlyAttribute,
            };
            _ = SetDispositionInfoEx(handle, FileDispositionInfoExClass, ref info, (uint)Marshal.SizeOf<FileDispositionInfoExData>());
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
