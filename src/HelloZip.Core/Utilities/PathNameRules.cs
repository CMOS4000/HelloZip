namespace HelloZip.Core.Utilities;

/// <summary>Name checks that Path.GetInvalidFileNameChars() does not cover (dot segments, trailing dots/spaces, device names).</summary>
public static class PathNameRules
{
    private static readonly string[] ReservedDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "CONIN$", "CONOUT$", "CLOCK$",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    ];

    public static bool IsValidSubfolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        // NTFS limits a single path component to 255 UTF-16 code units.
        if (name.Length > 255)
            return false;
        if (name is "." or "..")
            return false;
        // Windows strips trailing spaces and dots from a path segment, so "folder " / "folder." alias
        // another name. Leading spaces, however, are legal in a Windows directory name.
        if (name.EndsWith('.') || name.EndsWith(' '))
            return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        if (name.Contains('\\') || name.Contains('/') || name.Contains(':'))
            return false;
        var stem = name.Split('.')[0].TrimEnd(' ');
        return !ReservedDeviceNames.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Validates an archive-relative path for use as a virtual file drag-out descriptor name.
    /// Every component must be a legal Windows file name; dot segments, drive/ADS colons,
    /// trailing dots/spaces, reserved device names and control characters are rejected.
    /// Returns the normalized backslash-separated relative path.
    /// </summary>
    public static bool TryNormalizeRelativePath(string? rawPath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(rawPath))
            return false;
        var segments = rawPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        var parts = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (!IsValidSubfolderName(segment))
                return false;
            parts.Add(segment);
        }
        normalized = string.Join('\\', parts);
        return true;
    }
}
