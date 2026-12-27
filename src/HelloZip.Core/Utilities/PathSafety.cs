using System.Runtime.InteropServices;

namespace HelloZip.Core.Utilities;

/// <summary>Case-insensitive Windows path comparisons that respect directory boundaries.</summary>
public static class PathSafety
{
    /// <summary>Returns true when both paths resolve to the same file system path (case-insensitive).</summary>
    public static bool IsSamePath(string? first, string? second)
    {
        var a = Normalize(first);
        var b = Normalize(second);
        if (a is null || b is null)
            return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        // Two different names can still denote the same NTFS file (hard link): the final-path
        // comparison above only sees the name the handle was opened with. Compare the file
        // identity for existing paths so output==input style guards cover hard links too.
        return SameFileIdentity(a, b);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(IntPtr fileHandle, out ByHandleFileInformation info);

    /// <summary>Volume serial plus NTFS file index, used to recognize hard-link aliases.</summary>
    internal readonly record struct FileIdentity(uint VolumeSerialNumber, uint FileIndexHigh, uint FileIndexLow);

    /// <summary>
    /// Reads the identity of an existing file/directory without following a final name swap
    /// between two separate opens. Returns false for missing/inaccessible paths.
    /// </summary>
    internal static bool TryGetFileIdentity(string? path, out FileIdentity identity)
    {
        identity = default;
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            var handle = CreateFileW(path, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting,
                FileFlagBackupSemantics, IntPtr.Zero);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                return false;
            try
            {
                if (!GetFileInformationByHandle(handle, out var info))
                    return false;
                identity = new FileIdentity(info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
                return true;
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool SameFileIdentity(string first, string second)
        => TryGetFileIdentity(first, out var one) &&
           TryGetFileIdentity(second, out var two) &&
           one == two;

    /// <summary>
    /// Returns true when <paramref name="candidate"/> is <paramref name="root"/> itself or lies below it.
    /// A sibling whose name merely shares a prefix (C:\foo2 vs C:\foo) is not a descendant.
    /// </summary>
    public static bool IsSameOrDescendant(string? candidate, string? root)
    {
        var c = Normalize(candidate);
        var r = Normalize(root);
        if (c is null || r is null)
            return false;
        if (string.Equals(c, r, StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = r.EndsWith(Path.DirectorySeparatorChar) || r.EndsWith(Path.AltDirectorySeparatorChar)
            ? r
            : r + Path.DirectorySeparatorChar;
        return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds a comparison key from a path: strips Win32 extended/device prefixes
    /// (\\?\ , \\?\UNC\ , \\.\ ), resolves . and .. through Path.GetFullPath, and removes trailing
    /// spaces and dots from every segment (Windows treats those aliases as the same file). These
    /// aliases are applied only to the comparison key; callers must keep using their original
    /// paths for file-system I/O.
    /// </summary>
    internal static string? Normalize(string? path)
    {
        var lexical = NormalizeLexical(path);
        if (lexical is null)
            return null;
        return TryResolveFinalPath(lexical) ?? lexical;
    }

    private static string? NormalizeLexical(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var candidate = path;
            // \\?\UNC\server\share and \\.\UNC\server\share are aliases for \\server\share.
            if (StartsWith(candidate, @"\\?\UNC\"))
                candidate = @"\\" + candidate[8..];
            else if (StartsWith(candidate, @"\\.\UNC\"))
                candidate = @"\\" + candidate[8..];
            else if (StartsWith(candidate, @"\\?\"))
            {
                var rest = candidate[4..];
                if (IsDriveRooted(rest))
                    candidate = rest;
            }
            else if (StartsWith(candidate, @"\\.\"))
            {
                var rest = candidate[4..];
                if (IsDriveRooted(rest))
                    candidate = rest;
            }

            // Normalize after stripping the prefixes: Path.GetFullPath treats \\?\ paths as
            // verbatim and would otherwise skip . / .. / trailing-dot canonicalization.
            var full = Path.GetFullPath(candidate);

            // Defensive second pass in case an implementation preserves a prefix.
            if (StartsWith(full, @"\\?\UNC\"))
                full = @"\\" + full[8..];
            else if (StartsWith(full, @"\\?\"))
            {
                var rest = full[4..];
                if (IsDriveRooted(rest))
                    full = rest;
            }
            else if (StartsWith(full, @"\\.\UNC\"))
                full = @"\\" + full[8..];
            else if (StartsWith(full, @"\\.\"))
            {
                var rest = full[4..];
                if (IsDriveRooted(rest))
                    full = rest;
            }

            var root = Path.GetPathRoot(full) ?? string.Empty;
            var keyRoot = NormalizeRoot(root);
            var remainder = full.Length > root.Length ? full[root.Length..] : string.Empty;
            var segments = remainder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            var kept = new List<string>(segments.Length);
            foreach (var segment in segments)
            {
                var trimmed = TrimTrailingDotsAndSpaces(segment);
                if (trimmed.Length > 0)
                    kept.Add(trimmed);
            }
            if (kept.Count == 0)
                return keyRoot;
            var prefix = keyRoot.EndsWith('\\') || keyRoot.EndsWith('/') ? keyRoot : keyRoot + "\\";
            return prefix + string.Join("\\", kept);
        }
        catch
        {
            return null;
        }
    }

    private const uint FileReadAttributes = 0x0080;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int MaxFinalPathChars = 32768;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        IntPtr fileHandle,
        char[] filePath,
        uint filePathChars,
        uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Resolves junctions, symlinks and 8.3 short names to the real on-disk spelling. For a path
    /// that does not exist yet, the nearest existing ancestor is resolved and the remaining
    /// normalized segments are appended. Failure simply falls back to the lexical key; callers
    /// that must fail closed (such as source-recycle guards) handle a null result separately.
    /// </summary>
    private static string? TryResolveFinalPath(string lexicalPath)
    {
        try
        {
            var full = Path.GetFullPath(lexicalPath);
            var suffix = new Stack<string>();
            var current = full;
            while (!File.Exists(current) && !Directory.Exists(current))
            {
                var parent = Path.GetDirectoryName(current);
                var leaf = Path.GetFileName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    return null;
                if (!string.IsNullOrEmpty(leaf))
                    suffix.Push(leaf);
                current = parent;
            }

            var handle = CreateFileW(
                current,
                FileReadAttributes,
                FileShareAll,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics,
                IntPtr.Zero);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                return null;
            try
            {
                var buffer = new char[MaxFinalPathChars];
                var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
                if (length == 0 || length >= buffer.Length)
                    return null;
                var resolved = new string(buffer, 0, (int)length);
                while (suffix.Count > 0)
                    resolved = Path.Combine(resolved, suffix.Pop());
                return NormalizeLexical(resolved);
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeRoot(string root)
    {
        if (root.Length == 0)
            return root;
        var parts = root.Split('\\');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
                parts[i] = TrimTrailingDotsAndSpaces(parts[i]);
        }
        return string.Join("\\", parts);
    }

    private static string TrimTrailingDotsAndSpaces(string segment)
    {
        var end = segment.Length;
        while (end > 0 && (segment[end - 1] == ' ' || segment[end - 1] == '.'))
            end--;
        return end == segment.Length ? segment : segment[..end];
    }

    private static bool StartsWith(string value, string prefix)
        => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsDriveRooted(string value)
        => value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' &&
           (value.Length == 2 || value[2] == '\\' || value[2] == '/');
}
