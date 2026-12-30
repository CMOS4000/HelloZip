using System.IO;
using HelloZip.Core.Utilities;

namespace HelloZip.Services;

/// <summary>
/// Pure safety policy for the "delete/recycle source after compression" option.
/// The main window uses this as its authoritative guard before recycling any input; the
/// create-archive dialog has its own conservative pre-check so the bad combination is
/// normally rejected before a request reaches the main window.
/// </summary>
public static class DeleteSourcePolicy
{
    /// <summary>
    /// True when recycling <paramref name="inputPath"/> could delete the produced archive:
    /// the output equals the input file, or the output file lies inside the input directory
    /// tree. Returns true (do not recycle) when either path is invalid or the relationship
    /// cannot be determined, so the caller fails closed.
    /// </summary>
    public static bool IsOutputInsideInput(string? inputPath, string? outputPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outputPath))
                return true;
            var input = Path.GetFullPath(inputPath);
            var output = Path.GetFullPath(outputPath);
            return PathSafety.IsSamePath(output, input) || PathSafety.IsSameOrDescendant(output, input);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>True when the native options string contains a volume= entry (';' delimited).</summary>
    public static bool OptionsContainVolume(string? options)
    {
        if (string.IsNullOrEmpty(options))
            return false;
        foreach (var part in options.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = part.IndexOf('=');
            if (equals < 0)
                continue;
            var key = part[..equals].Trim();
            var value = part[(equals + 1)..].Trim();
            if (string.Equals(key, "volume", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// True when the archive output produced by a successful creation exists on disk.
    /// Volume creation writes only "&lt;output&gt;.001/.002/…" and never the base path, so
    /// when volume= is active and no SFX is being created the first volume is checked instead.
    /// SFX output is always the base .exe path. Missing/empty output returns false.
    /// </summary>
    public static bool ArchiveOutputExists(string? outputPath, bool createSfx, string? options)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            return false;
        var path = !createSfx && OptionsContainVolume(options)
            ? outputPath + ".001"
            : outputPath;
        return File.Exists(path);
    }

    /// <summary>
    /// Decides whether a source may be recycled after a successful per-item compression:
    /// the output must exist and must neither equal the source nor live inside its directory tree.
    /// </summary>
    public static bool CanRecycle(string? inputPath, string? outputPath)
        => !string.IsNullOrWhiteSpace(outputPath)
           && File.Exists(outputPath)
           && !IsOutputInsideInput(inputPath, outputPath);

    /// <summary>
    /// Volume/SFX-aware variant of <see cref="CanRecycle(string?, string?)"/>: the produced
    /// archive output (first volume for volume= creation, the base path for SFX or non-volume
    /// creation) must exist and must neither equal the source nor live inside its directory tree.
    /// </summary>
    public static bool CanRecycle(string? inputPath, string? outputPath, bool createSfx, string? options)
        => ArchiveOutputExists(outputPath, createSfx, options)
           && !IsOutputInsideInput(inputPath, outputPath);
}
