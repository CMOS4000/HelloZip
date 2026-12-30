namespace HelloZip.Core.Utilities;

/// <summary>
/// Managed mirror of the native A3 default extraction policy constants. The values
/// are asserted against internal.h by the Core consistency tests.
/// </summary>
public static class ExtractPolicyLimits
{
    public const ulong MaxSingleFileBytes = 4UL * 1024 * 1024 * 1024;
    public const ulong MaxTotalBytes = 10UL * 1024 * 1024 * 1024;
    public const ulong RatioThreshold = 100;
    public const ulong RatioMinOutputBytes = 64UL * 1024 * 1024;
    public const ulong MaxZeroByteEntries = 20000;

    public static bool RatioExceeds(ulong output, ulong input, ulong threshold = RatioThreshold)
    {
        if (input == 0)
            return output > 0;
        if (threshold == 0)
            return false;
        if (input > ulong.MaxValue / threshold)
            return false;
        return output > input * threshold;
    }

    public static ulong SaturatingAdd(ulong left, ulong right)
        => right > ulong.MaxValue - left ? ulong.MaxValue : left + right;
}
