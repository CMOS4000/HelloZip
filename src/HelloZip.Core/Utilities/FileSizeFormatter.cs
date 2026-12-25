using System.Globalization;

namespace HelloZip.Core.Utilities;

public static class FileSizeFormatter
{
    public static string Format(ulong bytes, uint unit)
    {
        switch (unit)
        {
            case 1:
                return FormatScaled(bytes / 1024.0, "KB");
            case 2:
                return FormatScaled(bytes / 1048576.0, "MB");
            case 3:
                return FormatScaled(bytes / 1073741824.0, "GB");
            default:
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        }
    }

    public static string Format(long bytes, uint unit)
        => Format(bytes <= 0 ? 0UL : (ulong)bytes, unit);

    private static string FormatScaled(double value, string suffix)
    {
        var text = value >= 1000
            ? value.ToString("N0", CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
        return text + " " + suffix;
    }
}
