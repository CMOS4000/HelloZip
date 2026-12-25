namespace HelloZip.Core.Utilities;

/// <summary>
/// Format and codec capability metadata plus pure translation from dialog controls
/// to the engine's key=value option string. Every rule matches empirical 7z.dll
/// (7-Zip ZS 26.05 · v1.5.7 R1) verification and is unit-tested without WPF.
/// </summary>
public static class ArchiveOptionBuilder
{
    public sealed record WritableFormatInfo(
        string Name,
        string DisplayName,
        string Extension,
        bool IsStream,
        bool SupportsAppend,
        bool SupportsPassword);

    public static readonly IReadOnlyList<WritableFormatInfo> WritableFormats =
    [
        new("7z", "7z", ".7z", IsStream: false, SupportsAppend: true, SupportsPassword: true),
        new("zip", "zip", ".zip", IsStream: false, SupportsAppend: true, SupportsPassword: true),
        new("tar", "tar", ".tar", IsStream: false, SupportsAppend: true, SupportsPassword: false),
        new("wim", "wim", ".wim", IsStream: false, SupportsAppend: true, SupportsPassword: false),
        new("zstd", "zstd (.zst)", ".zst", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("gzip", "gzip (.gz)", ".gz", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("bzip2", "bzip2 (.bz2)", ".bz2", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("xz", "xz (.xz)", ".xz", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("brotli", "brotli (.br)", ".br", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("lz4", "lz4 (.lz4)", ".lz4", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("lz5", "lz5 (.lz5)", ".lz5", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("lizard", "lizard (.liz)", ".liz", IsStream: true, SupportsAppend: false, SupportsPassword: false),
    ];

    public static WritableFormatInfo? GetFormatInfo(string? format)
    {
        var key = NormalizeFormatKey(format);
        return WritableFormats.FirstOrDefault(f => string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeFormatKey(string? format) => (format ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "gz" => "gzip",
        "bz2" => "bzip2",
        "zst" => "zstd",
        "br" => "brotli",
        "liz" => "lizard",
        var other => other,
    };

    public static bool IsStreamFormat(string? format) => GetFormatInfo(format)?.IsStream == true;

    public static string GetExtension(string? format, bool wrapWithTar = false)
    {
        var info = GetFormatInfo(format);
        if (info is null)
            return ".7z";
        return wrapWithTar && info.IsStream ? ".tar" + info.Extension : info.Extension;
    }

    public static bool SupportsAppend(string? format) => GetFormatInfo(format)?.SupportsAppend == true;

    public static bool SupportsPassword(string? format) => GetFormatInfo(format)?.SupportsPassword == true;

    public static bool SupportsDictionary(string? format, string? method)
    {
        var fmt = NormalizeFormatKey(format);
        var m = (method ?? string.Empty).Trim().ToUpperInvariant();
        if (fmt == "7z")
            return m != "COPY";
        if (fmt == "zip")
            return m is "ZSTD" or "BZIP2" or "LZMA" or "XZ";
        return fmt is "bzip2" or "xz" or "zstd" or "brotli" or "lz4" or "lz5" or "lizard";
    }

    public static bool SupportsWordSize(string? format, string? method)
    {
        var fmt = NormalizeFormatKey(format);
        var m = (method ?? string.Empty).Trim().ToUpperInvariant();
        if (fmt == "7z")
            return m is not ("PPMD" or "BZIP2" or "COPY");
        if (fmt == "zip")
            return m is not ("PPMD" or "BZIP2" or "COPY");
        return fmt is "gzip" or "xz" or "zstd" or "brotli" or "lz4" or "lz5" or "lizard";
    }

    public static bool SupportsMTime(string? format) => NormalizeFormatKey(format) is "7z" or "tar" or "wim" or "gzip";
    public static bool SupportsCTime(string? format) => NormalizeFormatKey(format) is "7z" or "tar" or "wim";
    public static bool SupportsATime(string? format) => NormalizeFormatKey(format) is "7z" or "tar" or "wim";

    public static IReadOnlyList<string> GetSupportedMethods(string? format) => NormalizeFormatKey(format) switch
    {
        "7z" => ["LZMA2", "FLZMA2", "LZMA", "ZSTD", "BROTLI", "LZ4", "LZ5", "LIZARD", "PPMd", "BZip2", "Deflate", "Deflate64", "Copy"],
        "zip" => ["Deflate", "Deflate64", "ZSTD", "BZip2", "LZMA", "PPMd", "XZ", "Copy"],
        "tar" => ["pax", "posix", "gnu"],
        "wim" => ["Copy"],
        "gzip" => ["Deflate"],
        "bzip2" => ["BZip2"],
        "xz" => ["LZMA2"],
        "zstd" => ["ZSTD"],
        "brotli" => ["BROTLI"],
        "lz4" => ["LZ4"],
        "lz5" => ["LZ5"],
        "lizard" => ["LIZARD"],
        _ => ["LZMA2"],
    };

    public static string GetDefaultMethod(string? format) => NormalizeFormatKey(format) switch
    {
        "zip" => "Deflate",
        "tar" => "pax",
        "wim" => "Copy",
        "gzip" => "Deflate",
        "bzip2" => "BZip2",
        "xz" => "LZMA2",
        "zstd" => "ZSTD",
        "brotli" => "BROTLI",
        "lz4" => "LZ4",
        "lz5" => "LZ5",
        "lizard" => "LIZARD",
        _ => "LZMA2",
    };

    public static bool UsesCompressionLevel(string? format, string? method)
    {
        var fmt = NormalizeFormatKey(format);
        var m = (method ?? string.Empty).Trim().ToUpperInvariant();
        return fmt is not ("tar" or "wim") && m != "COPY";
    }

    public static IReadOnlyList<int> GetSupportedLevels(string? format, string? method)
    {
        var fmt = NormalizeFormatKey(format);
        var m = (method ?? string.Empty).Trim().ToUpperInvariant();
        if (!UsesCompressionLevel(fmt, m))
            return [0];
        if (fmt == "zstd" || (fmt is "7z" or "zip" && m == "ZSTD"))
            return fmt == "zstd" ? [1, 3, 5, 7, 9, 12, 15, 19, 22] : [0, 1, 3, 5, 7, 9, 12, 15, 19, 22];
        if (fmt == "brotli" || (fmt == "7z" && m == "BROTLI"))
            return [0, 1, 3, 5, 7, 9, 11];
        if (fmt == "lz4" || (fmt == "7z" && m == "LZ4"))
            return fmt == "lz4" ? [1, 3, 6, 9, 12] : [0, 1, 3, 6, 9, 12];
        if (fmt == "lz5" || (fmt == "7z" && m == "LZ5"))
            return fmt == "lz5" ? [1, 3, 6, 9, 12, 15] : [0, 1, 3, 6, 9, 12, 15];
        if (fmt == "lizard" || (fmt == "7z" && m == "LIZARD"))
            return fmt == "lizard" ? [1, 5, 10, 15, 19, 22] : [0, 1, 5, 10, 15, 19, 22];
        if (fmt is "gzip" or "bzip2")
            return [1, 3, 5, 7, 9];
        return [0, 1, 3, 5, 7, 9];
    }

    public static string GetDefaultLevel(string? format, string? method)
    {
        var fmt = NormalizeFormatKey(format);
        if (!UsesCompressionLevel(fmt, method))
            return "0";
        return fmt == "zstd" || (method ?? string.Empty).Equals("ZSTD", StringComparison.OrdinalIgnoreCase) ? "3" : "5";
    }

    public static string Build(
        string format,
        string? level,
        string? method,
        string? dictionary,
        string? threads,
        bool solid,
        string? wordSize,
        string? encryptionMethod,
        string? volume,
        string? customParameters,
        bool? storeMTime = null,
        bool? storeCTime = null,
        bool? storeATime = null)
    {
        var normalizedFormat = NormalizeFormatKey(format);
        var trimmedMethod = (method ?? string.Empty).Trim();
        var parts = new List<string>();

        if (normalizedFormat == "tar")
        {
            // TAR handler rejects method=Copy; only gnu/posix/pax are valid archive formats.
            var tarMode = trimmedMethod.ToLowerInvariant();
            if (tarMode is "gnu" or "posix" or "pax")
                parts.Add("method=" + tarMode);
        }
        else if (normalizedFormat == "wim")
        {
            // 7-Zip ZS wim handler creates store-only images and rejects XPRESS/LZX/LZMS.
        }
        else if (IsStreamFormat(normalizedFormat))
        {
            parts.Add("level=" + (string.IsNullOrWhiteSpace(level) ? GetDefaultLevel(normalizedFormat, trimmedMethod) : level!.Trim()));
        }
        else
        {
            parts.Add("level=" + (string.IsNullOrWhiteSpace(level) ? "5" : level!.Trim()));
            if (!string.IsNullOrWhiteSpace(trimmedMethod))
                parts.Add("method=" + trimmedMethod);
        }

        if (normalizedFormat == "7z")
            parts.Add(solid ? "solid=1" : "solid=0");

        if (!string.IsNullOrWhiteSpace(dictionary) && SupportsDictionary(normalizedFormat, trimmedMethod))
            parts.Add("dict=" + dictionary!.Trim());

        if (SupportsMTime(normalizedFormat) && storeMTime.HasValue)
            parts.Add(storeMTime.Value ? "tm=1" : "tm=0");
        if (SupportsCTime(normalizedFormat) && storeCTime.HasValue)
            parts.Add(storeCTime.Value ? "tc=1" : "tc=0");
        if (SupportsATime(normalizedFormat) && storeATime.HasValue)
            parts.Add(storeATime.Value ? "ta=1" : "ta=0");

        if (!string.IsNullOrWhiteSpace(wordSize) && SupportsWordSize(normalizedFormat, trimmedMethod))
            parts.Add("fb=" + wordSize!.Trim());
        if (normalizedFormat == "zip" && !string.IsNullOrWhiteSpace(encryptionMethod))
            parts.Add("em=" + encryptionMethod!.Trim());
        if (!string.IsNullOrWhiteSpace(threads))
            parts.Add("threads=" + threads!.Trim());
        if (!string.IsNullOrWhiteSpace(volume))
            parts.Add("volume=" + volume!.Trim());
        if (!string.IsNullOrWhiteSpace(customParameters))
        {
            var raw = customParameters!.Trim();
            if (raw.IndexOfAny([';', '\r', '\n']) >= 0)
                throw new ArgumentException(
                    "Custom parameters cannot contain ';', CR, or LF separators.",
                    nameof(customParameters));
            parts.Add("raw=" + raw);
        }

        return string.Join(";", parts);
    }
}
