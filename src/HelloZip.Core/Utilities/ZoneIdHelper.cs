using System.Runtime.InteropServices;

namespace HelloZip.Core.Utilities;

/// <summary>Reads and propagates NTFS Zone.Identifier ADS streams according to HelloZip's security options.</summary>
public static class ZoneIdHelper
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint OPEN_EXISTING = 3;
    private const uint CREATE_ALWAYS = 2;
    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint FILE_SHARE_DELETE = 4;
    private const uint FILE_SHARE_ALL = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    private static string ToExtendedPath(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
            return full;
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + full[2..];
        if (full.Length >= 3 && full[1] == ':' && full[2] == '\\')
            return @"\\?\" + full;
        return full;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(nint hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(nint hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileAttributesW(string lpFileName, uint dwFileAttributes);

    private static readonly nint InvalidHandle = new(-1);

    /// <summary>
    /// Extensions eligible for zone propagation in mode 2 ("only documents / executables").
    /// This is the complete legacy Office/script/executable/nested-archive set from the old
    /// HelloZip/NanaZip ArchiveExtractCallback (kOfficeExtensions), kept as a superset of the
    /// previous narrower HelloZip list (rtf/pdf are retained).
    /// </summary>
    public static IReadOnlySet<string> Mode2Extensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // Office documents, templates, macros and add-ins.
        ".doc", ".dot", ".wbk", ".docx", ".docm", ".dotx", ".dotm", ".docb", ".wll", ".wwl",
        ".xls", ".xlt", ".xlm", ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlsb", ".xla", ".xlam",
        ".ppt", ".pot", ".pps", ".ppa", ".ppam", ".pptx", ".pptm", ".potx", ".potm", ".ppsx",
        ".ppsm", ".sldx", ".sldm",
        ".rtf", ".pdf",
        // Executables, scripts and shortcuts.
        ".bat", ".cmd", ".com", ".exe", ".hta", ".js", ".jse", ".lnk", ".msi", ".pif",
        ".ps1", ".scr", ".vbe", ".vbs", ".wsf",
        // Nested archives (a subset of what the engine can open; matches the legacy list).
        ".7z", ".iso", ".rar", ".tar", ".vhd", ".vhdx", ".zip",
    };

    public static bool IsMode2Extension(string? extension)
        => !string.IsNullOrEmpty(extension) && Mode2Extensions.Contains(extension);

    public static byte[]? ReadZoneStream(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;
        var extended = ToExtendedPath(filePath);
        var handle = CreateFileW(extended + ":Zone.Identifier", GENERIC_READ, FILE_SHARE_ALL, 0, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle == InvalidHandle || handle == 0)
            return null;
        try
        {
            var buffer = new byte[4096];
            if (!ReadFile(handle, buffer, (uint)buffer.Length, out var read, 0) || read == 0)
                return null;
            return buffer[..(int)read];
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// Propagates the archive's Zone.Identifier stream to exactly the supplied files (typically the
    /// files reported by the engine's file-committed callback). Directories are never enumerated,
    /// reparse points are never followed, and duplicate paths (case-insensitive after normalization)
    /// are processed once. A target's ReadOnly attribute is temporarily cleared (other attributes
    /// are preserved) and always restored after the ADS write attempt. Returns the number of files
    /// that could not be marked; mode 0 or an archive without a zone stream returns 0.
    /// </summary>
    public static int PropagateToFiles(string archivePath, IEnumerable<string> files, uint mode)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (mode == 0)
            return 0;
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);

        byte[]? zoneBytes;
        try
        {
            zoneBytes = ReadZoneStream(archivePath);
        }
        catch
        {
            return 0;
        }
        if (zoneBytes is null || zoneBytes.Length == 0)
            return 0;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = 0;
        foreach (var rawPath in files)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                failures++;
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch
            {
                failures++;
                continue;
            }
            if (!seen.Add(fullPath))
                continue;

            if (mode == 2 && !IsMode2Extension(Path.GetExtension(fullPath)))
                continue;

            try
            {
                var extended = ToExtendedPath(fullPath);
                var attributes = File.GetAttributes(extended);
                // Only regular files are expected here. Directories are skipped (never recursed)
                // and reparse points are skipped rather than writing through a symlink/junction.
                if ((attributes & FileAttributes.Directory) != 0)
                    continue;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    failures++;
                    continue;
                }
                if (!TryWriteZoneStreamPreservingAttributes(extended, attributes, zoneBytes))
                    failures++;
            }
            catch
            {
                // Missing file, permission denied, non-NTFS volume, etc.: report as a failure but
                // keep processing the remaining committed files.
                failures++;
            }
        }
        return failures;
    }

    /// <summary>
    /// Legacy directory-wide helper retained only for source compatibility. It enumerates the
    /// directory's own files (non-recursive) and does not follow reparse points. New callers must
    /// use <see cref="PropagateToFiles"/> with the exact list of committed files, otherwise
    /// pre-existing unrelated files in the destination directory get marked as well.
    /// </summary>
    [Obsolete("Use PropagateToFiles with the exact list of files committed by extraction. Directory-wide propagation can mark unrelated files.")]
    public static void PropagateToDirectory(string archivePath, string destinationDir, uint mode)
    {
        if (mode == 0 || string.IsNullOrWhiteSpace(destinationDir) || !Directory.Exists(destinationDir))
            return;
        try
        {
            var files = new List<string>();
            foreach (var file in Directory.EnumerateFiles(destinationDir, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    files.Add(file);
                }
                catch
                {
                    // Best effort for the compatibility helper.
                }
            }
            _ = PropagateToFiles(archivePath, files, mode);
        }
        catch
        {
            // Non-NTFS or permission denied: best-effort security propagation for legacy callers.
        }
    }

    private static bool TryWriteZoneStream(string filePath, byte[] zoneBytes)
    {
        var extended = ToExtendedPath(filePath);
        var handle = CreateFileW(extended + ":Zone.Identifier", GENERIC_WRITE, FILE_SHARE_ALL, 0, CREATE_ALWAYS, FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle == InvalidHandle || handle == 0)
            return false;
        try
        {
            return WriteFile(handle, zoneBytes, (uint)zoneBytes.Length, out var written, 0) &&
                   written == (uint)zoneBytes.Length;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool TryWriteZoneStreamPreservingAttributes(
        string filePath, FileAttributes originalAttributes, byte[] zoneBytes)
    {
        var readOnly = (originalAttributes & FileAttributes.ReadOnly) != 0;
        if (readOnly)
        {
            // A ReadOnly file cannot be opened for GENERIC_WRITE (including its ADS). Temporarily
            // clear only the ReadOnly bit; Hidden/System/Archive/etc. stay untouched.
            var writableAttributes = originalAttributes & ~FileAttributes.ReadOnly;
            if (writableAttributes == 0)
                writableAttributes = FileAttributes.Normal;
            if (!SetFileAttributesW(filePath, (uint)writableAttributes))
                return false;
        }

        var writeSucceeded = false;
        try
        {
            writeSucceeded = TryWriteZoneStream(filePath, zoneBytes);
        }
        finally
        {
            if (readOnly && !SetFileAttributesW(filePath, (uint)originalAttributes))
            {
                // Restoring the original attributes is part of the operation's success contract.
                writeSucceeded = false;
            }
        }
        return writeSucceeded;
    }
}
