using System.Collections.Concurrent;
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

    internal static string ToExtendedPath(string path)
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

    public const int MaxZoneStreamBytes = 64 * 1024;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorInvalidFunction = 1;
    private const int ErrorNotSupported = 50;
    private const int ErrorInvalidName = 123;

    /// <summary>
    /// True when opening "&lt;file&gt;:Zone.Identifier" failed because no such stream exists (or the
    /// volume does not support alternate data streams at all), as opposed to a real read error.
    /// FAT32/exFAT reject the ADS path with ERROR_INVALID_NAME (123); some redirectors use
    /// ERROR_NOT_SUPPORTED (50) or ERROR_INVALID_FUNCTION (1). Everything else stays reportable.
    /// </summary>
    internal static bool IsMissingZoneStreamError(int error)
        => error is ErrorFileNotFound or ErrorPathNotFound or ErrorNotSupported or ErrorInvalidFunction or ErrorInvalidName;

    /// <summary>
    /// Reads the file's Zone.Identifier stream. Returns null when the stream does not exist
    /// (or the volume does not support ADS). Any other open/read failure throws
    /// <see cref="IOException"/> so callers can distinguish "no zone" from "could not read"
    /// instead of silently reporting successful propagation.
    /// </summary>
    public static byte[]? ReadZoneStream(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;
        var extended = ToExtendedPath(filePath);
        var handle = CreateFileW(extended + ":Zone.Identifier", GENERIC_READ, FILE_SHARE_ALL, 0, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle == InvalidHandle || handle == 0)
        {
            var error = Marshal.GetLastWin32Error();
            if (IsMissingZoneStreamError(error))
                return null;
            throw new IOException(CoreText.F(
                "无法读取 Zone.Identifier 流（Win32 错误 {0}）：{1}",
                "Could not read the Zone.Identifier stream (Win32 error {0}): {1}", error, filePath));
        }
        try
        {
            var buffer = new byte[4096];
            using var ms = new MemoryStream();
            while (true)
            {
                if (!ReadFile(handle, buffer, (uint)buffer.Length, out var read, 0))
                {
                    var error = Marshal.GetLastWin32Error();
                    throw new IOException(CoreText.F(
                        "读取 Zone.Identifier 流失败（Win32 错误 {0}）：{1}",
                        "Reading the Zone.Identifier stream failed (Win32 error {0}): {1}", error, filePath));
                }
                if (read == 0)
                    break;
                if (ms.Length + read > MaxZoneStreamBytes)
                    throw new InvalidDataException($"Zone.Identifier stream exceeds the {MaxZoneStreamBytes}-byte safety limit.");
                ms.Write(buffer, 0, (int)read);
            }
            return ms.Length == 0 ? null : ms.ToArray();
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
    /// <remarks>
    /// SECURITY: propagation must happen while the destination is still protected by the native
    /// extraction handles, i.e. synchronously from the <c>FileCommitted</c> callback, and the
    /// archive's zone stream is read once. This method only checks the final component of each
    /// path; a caller that defers it until after extraction (or passes arbitrary paths) lets a
    /// concurrently swapped intermediate junction redirect the ADS write outside the destination.
    /// New code should create one <see cref="ZoneIdPropagator"/> and call
    /// <see cref="ZoneIdPropagator.Propagate"/> inside the callback for every committed file.
    /// </remarks>
    public static int PropagateToFiles(string archivePath, IEnumerable<string> files, uint mode)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (mode == 0)
            return 0;
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);

        var propagator = new ZoneIdPropagator(archivePath, mode);
        var failures = 0;
        foreach (var rawPath in files)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                failures++;
                continue;
            }
            if (propagator.Propagate(rawPath) != 0)
                failures++;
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

    internal static bool TryWriteZoneStreamPreservingAttributes(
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

/// <summary>
/// Stateless-per-instance, thread-safe Zone.Identifier propagator for one archive and mode.
/// The archive's zone stream is read once at construction (never re-read per file), so one
/// instance can be created before extraction and reused for every committed file. Instances do
/// not hold handles or mutate shared state beyond their own per-path dedupe set; concurrent
/// calls to <see cref="Propagate"/> are safe.
/// </summary>
/// <remarks>
/// SECURITY CONTRACT: <see cref="Propagate"/> performs path-based ADS I/O and only verifies the
/// final path component. It MUST be called from inside the native <c>FileCommitted</c> callback
/// (or while the destination's parent directories are otherwise pinned by protected handles),
/// synchronously for each file, never as a deferred post-extraction pass over collected paths.
/// Once extraction has returned and the native handles are released, an intermediate directory
/// can be swapped for a junction and the ADS write would land outside the destination.
/// </remarks>
public sealed class ZoneIdPropagator
{
    private readonly uint _mode;
    private readonly byte[]? _zoneBytes;
    private readonly bool _zoneReadFailed;
    private readonly ConcurrentDictionary<string, byte> _seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the archive's Zone.Identifier stream once. A missing/empty stream (or a non-NTFS
    /// source, mode 0) leaves the propagator as a no-op that reports no failures.
    /// </summary>
    public ZoneIdPropagator(string archivePath, uint mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        _mode = mode;
        if (mode == 0)
            return;
        try
        {
            var bytes = ZoneIdHelper.ReadZoneStream(archivePath);
            if (bytes is { Length: > 0 })
                _zoneBytes = bytes;
        }
        catch
        {
            // A stream that exists but cannot be read (for example one larger than the
            // 64 KiB safety limit) must not be silently treated as "no zone": surface it
            // as a propagation failure so callers can report it.
            _zoneBytes = null;
            _zoneReadFailed = true;
        }
    }

    /// <summary>
    /// True when <see cref="Propagate"/> can actually mark files: an archive zone stream was
    /// found, or reading it failed and every file must report a failure. False means the
    /// propagator is a pure no-op, so callers can skip per-file callbacks entirely.
    /// </summary>
    public bool IsActive => _mode != 0 && (_zoneReadFailed || _zoneBytes is not null);

    /// <summary>
    /// Propagates the cached zone bytes to one committed file. Returns 0 when the file was marked,
    /// skipped (mode 0, no zone stream, filtered extension, directory, or a duplicate path seen
    /// earlier on this instance), and 1 when marking failed (invalid/missing path, reparse point,
    /// or a write/attribute failure). Never throws for filesystem failures.
    /// </summary>
    public int Propagate(string filePath)
    {
        if (_mode == 0)
            return 0;

        string? fullPath = null;
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            try { fullPath = Path.GetFullPath(filePath); }
            catch { fullPath = null; }
        }
        // Mode 2 only marks eligible extensions. Apply that filter before looking at the
        // archive's stream-read state, so a plain .txt is never counted as a failure merely
        // because the archive's volume has no ADS (or the archive stream could not be read).
        if (_mode == 2 && (fullPath is null || !ZoneIdHelper.IsMode2Extension(Path.GetExtension(fullPath))))
            return 0;
        // Pure no-op (no zone stream to propagate and no read failure): nothing is counted and
        // nothing needs to be remembered.
        if (_zoneBytes is null && !_zoneReadFailed)
            return 0;
        // Dedupe before counting a failure: submitting the same path again must not add a
        // second failure when the archive's zone stream could not be read.
        if (fullPath is not null && !_seen.TryAdd(fullPath, 0))
            return 0;
        if (_zoneReadFailed)
            return 1;
        if (_zoneBytes is null)
            return 0; // defensive: unreachable after the no-op check above
        if (fullPath is null)
            return 1;

        try
        {
            var extended = ZoneIdHelper.ToExtendedPath(fullPath);
            var attributes = File.GetAttributes(extended);
            // Only regular files are expected here. Directories are skipped (never recursed)
            // and reparse points are skipped rather than writing through a symlink/junction.
            if ((attributes & FileAttributes.Directory) != 0)
                return 0;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return 1;
            return ZoneIdHelper.TryWriteZoneStreamPreservingAttributes(extended, attributes, _zoneBytes) ? 0 : 1;
        }
        catch
        {
            // Missing file, permission denied, non-NTFS volume, etc.: report as a failure but
            // keep the propagator usable for the remaining committed files.
            return 1;
        }
    }
}
