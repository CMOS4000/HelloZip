using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HelloZip.Core.Utilities;

/// <summary>
/// Safe recursive directory copy used by the UI's copy/drag/paste-to-folder operations.
/// It refuses recursive self-copies, refuses reparse points anywhere in the source tree,
/// and refuses to overwrite an existing destination. Directory handles are held without
/// FILE_SHARE_DELETE for the whole copy, and files are read/written through handles opened
/// with FILE_FLAG_OPEN_REPARSE_POINT, so a concurrent directory swap cannot redirect the copy.
/// </summary>
public static class FileTreeCopier
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint FileShareDelete = 4;
    private const uint CreateNew = 1;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileListDirectory = 1;
    private const uint FileTraverse = 0x20;
    private const uint FileReadAttributes = 0x80;
    private const uint Synchronize = 0x100000;
    private const uint FileAttributeNormal = 0x80;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeReparsePoint = 0x400;
    private const int FileBasicInfo = 0;
    private const int FileAttributeTagInfo = 9;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorHandleEof = 38;
    private const int ErrorAlreadyExists = 183;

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

        // Fast precheck for a clear error before creating anything; the guarded
        // handles below are the authoritative TOCTOU-resistant checks.
        EnsureNoReparsePoints(source);

        using var guard = new DirectoryGuard();
        try
        {
            guard.EnsureDirectory(source, createMissing: false);
            guard.EnsureDirectory(destination, createMissing: true);
            CopyCore(source, destination, guard);
        }
        catch
        {
            // Release the non-deletable directory handles before best-effort cleanup.
            guard.Dispose();
            try
            {
                if (Directory.Exists(destination))
                    Directory.Delete(destination, recursive: true);
            }
            catch
            {
                // best effort cleanup
            }
            throw;
        }
    }

    private static void EnsureNoReparsePoints(string directory)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("源目录树包含重解析点（junction/symlink），拒绝复制：" + directory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("源目录树包含重解析点（junction/symlink），拒绝复制：" + entry);
            if ((attributes & FileAttributes.Directory) != 0)
                EnsureNoReparsePoints(entry);
        }
    }

    private static void CopyCore(string sourceDirectory, string destinationDirectory, DirectoryGuard guard)
    {
        guard.EnsureDirectory(sourceDirectory, createMissing: false);
        guard.EnsureDirectory(destinationDirectory, createMissing: false);
        foreach (var entry in Directory.EnumerateFileSystemEntries(sourceDirectory))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("源目录树包含重解析点（junction/symlink），拒绝复制：" + entry);
            var target = Path.Combine(destinationDirectory, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0)
            {
                guard.EnsureDirectory(entry, createMissing: false);
                guard.EnsureDirectory(target, createMissing: true);
                CopyCore(entry, target, guard);
            }
            else
            {
                CopyFileGuarded(entry, target);
            }
        }
    }

    private static void CopyFileGuarded(string sourcePath, string destinationPath)
    {
        using var source = CreateFileW(
            ToExtendedPath(sourcePath), GenericRead,
            FileShareRead | FileShareWrite | FileShareDelete, IntPtr.Zero,
            OpenExisting, FileFlagOpenReparsePoint, IntPtr.Zero);
        if (source.IsInvalid)
            throw new IOException("无法打开源文件：" + sourcePath, new Win32Exception(Marshal.GetLastWin32Error()));
        if (!GetTagInfo(source, out var sourceTag))
            throw new IOException("无法读取源文件属性：" + sourcePath, new Win32Exception(Marshal.GetLastWin32Error()));
        if ((sourceTag.FileAttributes & FileAttributeReparsePoint) != 0)
            throw new IOException("源文件树包含重解析点（junction/symlink），拒绝复制：" + sourcePath);
        if ((sourceTag.FileAttributes & FileAttributeDirectory) != 0)
            throw new IOException("源文件在复制前被替换为目录：" + sourcePath);

        using var destination = CreateFileW(
            ToExtendedPath(destinationPath), GenericWrite | GenericRead,
            FileShareRead, IntPtr.Zero, CreateNew,
            FileFlagOpenReparsePoint, IntPtr.Zero);
        if (destination.IsInvalid)
            throw new IOException("无法创建目标文件：" + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));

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

        var basicSize = (uint)Marshal.SizeOf<FileBasicInfoData>();
        if (!GetBasicInfo(source, FileBasicInfo, out var basic, basicSize))
            throw new IOException("无法读取源文件时间戳：" + sourcePath, new Win32Exception(Marshal.GetLastWin32Error()));
        basic.FileAttributes &= ~(FileAttributeDirectory | FileAttributeReparsePoint);
        if (basic.FileAttributes == 0)
            basic.FileAttributes = FileAttributeNormal;
        if (!SetBasicInfo(destination, FileBasicInfo, ref basic, basicSize))
            throw new IOException("无法恢复目标文件属性/时间戳：" + destinationPath, new Win32Exception(Marshal.GetLastWin32Error()));
    }

    private static bool GetTagInfo(SafeFileHandle handle, out FileAttributeTagInfoData info)
        => GetFileTagInfo(handle, FileAttributeTagInfo, out info, (uint)Marshal.SizeOf<FileAttributeTagInfoData>());

    private static string ToExtendedPath(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
            return fullPath;
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + fullPath[2..];
        return @"\\?\" + fullPath;
    }

    private sealed class DirectoryGuard : IDisposable
    {
        private readonly Dictionary<string, SafeFileHandle> _handles = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<SafeFileHandle> _owned = [];

        public void EnsureDirectory(string directory, bool createMissing)
        {
            string full;
            try { full = Path.GetFullPath(directory); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new IOException("目录路径无效：" + directory, ex);
            }
            if (!TrySplitAbsolute(full, out var root, out var parts))
                throw new IOException("不支持的目录路径：" + directory);

            EnsureOne(root, createMissing);
            var current = root;
            foreach (var part in parts)
            {
                if (!current.EndsWith('\\'))
                    current += '\\';
                current += part;
                EnsureOne(current, createMissing);
            }
        }

        private void EnsureOne(string path, bool createMissing)
        {
            if (_handles.ContainsKey(path))
                return;
            var handle = OpenGuardedDirectory(path, out var error);
            if (handle is null && createMissing && (error == ErrorFileNotFound || error == ErrorPathNotFound))
            {
                if (!CreateDirectoryW(ToExtendedPath(path), IntPtr.Zero))
                {
                    var createError = Marshal.GetLastWin32Error();
                    if (createError != ErrorAlreadyExists)
                        throw new IOException("无法创建目标目录：" + path, new Win32Exception(createError));
                }
                handle = OpenGuardedDirectory(path, out error);
            }
            if (handle is null)
                throw new IOException("无法安全访问目录（重解析点或权限不足）：" + path, new Win32Exception(error));
            _handles.Add(path, handle);
            _owned.Add(handle);
        }

        private static SafeFileHandle? OpenGuardedDirectory(string path, out int error)
        {
            var handle = CreateFileW(
                ToExtendedPath(path),
                FileListDirectory | FileTraverse | FileReadAttributes | Synchronize,
                FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                error = Marshal.GetLastWin32Error();
                handle.Dispose();
                return null;
            }
            if (!GetTagInfo(handle, out var tag))
            {
                error = Marshal.GetLastWin32Error();
                handle.Dispose();
                return null;
            }
            if ((tag.FileAttributes & FileAttributeReparsePoint) != 0)
            {
                handle.Dispose();
                error = 1921; // ERROR_CANT_ACCESS_FILE
                return null;
            }
            if ((tag.FileAttributes & FileAttributeDirectory) == 0)
            {
                handle.Dispose();
                error = 267; // ERROR_DIRECTORY
                return null;
            }
            error = 0;
            return handle;
        }

        public void Dispose()
        {
            foreach (var handle in _owned)
                handle.Dispose();
            _owned.Clear();
            _handles.Clear();
        }
    }

    private static bool TrySplitAbsolute(string fullPath, out string root, out List<string> parts)
    {
        root = string.Empty;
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
                rest = string.Empty;
            }
            else
            {
                root = path[..(shareEnd + 1)];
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string lpPathName, IntPtr lpSecurityAttributes);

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
