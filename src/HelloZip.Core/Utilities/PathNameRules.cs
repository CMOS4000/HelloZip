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
}
