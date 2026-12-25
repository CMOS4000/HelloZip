using System.Globalization;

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
        new("zstd", "zst", ".zst", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("gzip", "gz", ".gz", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("bzip2", "bz2", ".bz2", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("xz", "xz", ".xz", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("brotli", "br", ".br", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("lz4", "lz4", ".lz4", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("lz5", "lz5", ".lz5", IsStream: true, SupportsAppend: false, SupportsPassword: false),
        new("lizard", "liz", ".liz", IsStream: true, SupportsAppend: false, SupportsPassword: false),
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
        {
            // 7-Zip's PPMd, Deflate and Deflate64 encoders reject the 'd' property outright;
            // only advertise dictionary sizes for methods that actually consume it.
            return m is "LZMA2" or "FLZMA2" or "LZMA" or "ZSTD" or "BROTLI" or "LZ4" or "LZ5" or "LIZARD" or "BZIP2";
        }
        if (fmt == "zip")
            return m is "ZSTD" or "BZIP2" or "LZMA" or "XZ";
        return fmt is "bzip2" or "xz" or "zstd" or "brotli" or "lz4" or "lz5" or "lizard";
    }

    /// <summary>True when a value is safe to embed as one semicolon-delimited engine option token.</summary>
    public static bool HasOptionSeparator(string? value)
        => value is not null && value.IndexOfAny([';', '\r', '\n']) >= 0;

    public static bool IsValidCustomParameters(string? value) => !HasOptionSeparator(value);

    /// <summary>Dictionary sizes accepted by the 7-Zip property interface (for example 16m, 1g).</summary>
    public static bool IsValidDictionaryValue(string? value)
        => TryParseSizeValue(value, allowOff: false, allowBytesSuffix: false, out _);

    /// <summary>Volume sizes accepted by the engine's volume= option (k/m/g/t or off/none/0).</summary>
    public static bool IsValidVolumeValue(string? value)
        => TryParseSizeValue(value, allowOff: true, allowBytesSuffix: false, out _);

    private static bool TryParseSizeValue(string? raw, bool allowOff, bool allowBytesSuffix, out ulong bytes)
    {
        bytes = 0;
        // Reject separator characters in the RAW value (including trailing CR/LF that Trim
        // would otherwise hide); only surrounding spaces are tolerated.
        if (raw is null || HasOptionSeparator(raw))
            return false;
        var text = raw.Trim();
        if (text.Length == 0)
            return false;
        if (allowOff && (text.Equals("off", StringComparison.OrdinalIgnoreCase) ||
                         text.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                         text == "0"))
            return true;

        ulong multiplier = 1;
        var digits = text;
        var suffix = char.ToLowerInvariant(text[^1]);
        if (suffix == 'k' || suffix == 'm' || suffix == 'g' || suffix == 't' || (allowBytesSuffix && suffix == 'b'))
        {
            digits = text[..^1];
            multiplier = suffix switch
            {
                'k' => 1024UL,
                'm' => 1024UL * 1024UL,
                'g' => 1024UL * 1024UL * 1024UL,
                't' => 1024UL * 1024UL * 1024UL * 1024UL,
                _ => 1UL,
            };
        }
        if (digits.Length == 0 || !ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount == 0)
            return false;
        if (amount > ulong.MaxValue / multiplier)
            return false;
        bytes = amount * multiplier;
        return true;
    }

    private static string SafeOptionValue(string name, string value)
    {
        if (HasOptionSeparator(value))
            throw new ArgumentException($"Option '{name}' cannot contain ';', CR, or LF separators.", name);
        return value.Trim();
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

    public enum LevelTierKind
    {
        Store,
        UltraFast,
        Fast,
        Standard,
        High,
        Maximum,
    }

    public sealed record CompressionLevelTier(LevelTierKind Kind, int Level);

    public static IReadOnlyList<CompressionLevelTier> GetLevelTiers(string? format, string? method)
    {
        var fmt = NormalizeFormatKey(format);
        var m = (method ?? string.Empty).Trim().ToUpperInvariant();
        if (!UsesCompressionLevel(fmt, m))
            return [new(LevelTierKind.Store, 0)];

        if (fmt == "zstd")
            return [new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 3), new(LevelTierKind.High, 9), new(LevelTierKind.Maximum, 19)];
        if (fmt is "7z" or "zip" && m == "ZSTD")
            return [new(LevelTierKind.Store, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 3), new(LevelTierKind.High, 9), new(LevelTierKind.Maximum, 19)];

        if (fmt == "brotli")
            return [new(LevelTierKind.UltraFast, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 5), new(LevelTierKind.High, 9), new(LevelTierKind.Maximum, 11)];
        if (fmt == "7z" && m == "BROTLI")
            return [new(LevelTierKind.Store, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 5), new(LevelTierKind.High, 9), new(LevelTierKind.Maximum, 11)];

        if (fmt == "lz4")
            return [new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 3), new(LevelTierKind.High, 9), new(LevelTierKind.Maximum, 12)];
        if (fmt == "7z" && m == "LZ4")
            return [new(LevelTierKind.Store, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 3), new(LevelTierKind.High, 9), new(LevelTierKind.Maximum, 12)];

        if (fmt == "lz5")
            return [new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 6), new(LevelTierKind.High, 12), new(LevelTierKind.Maximum, 15)];
        if (fmt == "7z" && m == "LZ5")
            return [new(LevelTierKind.Store, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 6), new(LevelTierKind.High, 12), new(LevelTierKind.Maximum, 15)];

        if (fmt == "lizard")
            return [new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 5), new(LevelTierKind.High, 15), new(LevelTierKind.Maximum, 22)];
        if (fmt == "7z" && m == "LIZARD")
            return [new(LevelTierKind.Store, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 5), new(LevelTierKind.High, 15), new(LevelTierKind.Maximum, 22)];

        if (fmt == "xz")
            return [new(LevelTierKind.UltraFast, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 5), new(LevelTierKind.High, 7), new(LevelTierKind.Maximum, 9)];
        if (fmt is "gzip" or "bzip2")
            return [new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 5), new(LevelTierKind.High, 7), new(LevelTierKind.Maximum, 9)];

        return [new(LevelTierKind.Store, 0), new(LevelTierKind.Fast, 1), new(LevelTierKind.Standard, 5), new(LevelTierKind.High, 7), new(LevelTierKind.Maximum, 9)];
    }

    public static string GetDefaultLevel(string? format, string? method)
    {
        var fmt = NormalizeFormatKey(format);
        var m = (method ?? string.Empty).Trim().ToUpperInvariant();
        if (!UsesCompressionLevel(fmt, m))
            return "0";
        if (fmt == "zstd" || m == "ZSTD")
            return "3";
        if (fmt == "lz4" || m == "LZ4")
            return "3";
        if (fmt == "lz5" || m == "LZ5")
            return "6";
        return "5";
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
        if (HasOptionSeparator(method))
            throw new ArgumentException("Option 'method' cannot contain ';', CR, or LF separators.", nameof(method));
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
            parts.Add("level=" + SafeOptionValue("level", string.IsNullOrWhiteSpace(level) ? GetDefaultLevel(normalizedFormat, trimmedMethod) : level!));
        }
        else
        {
            parts.Add("level=" + SafeOptionValue("level", string.IsNullOrWhiteSpace(level) ? "5" : level!));
            if (!string.IsNullOrWhiteSpace(trimmedMethod))
                parts.Add("method=" + SafeOptionValue("method", trimmedMethod));
        }

        if (normalizedFormat == "7z")
            parts.Add(solid ? "solid=1" : "solid=0");

        if (!string.IsNullOrWhiteSpace(dictionary))
        {
            if (!IsValidDictionaryValue(dictionary))
                throw new ArgumentException("Dictionary size must be a positive number optionally followed by k, m, g, or t.", nameof(dictionary));
            if (SupportsDictionary(normalizedFormat, trimmedMethod))
                parts.Add("dict=" + dictionary!.Trim());
        }

        if (SupportsMTime(normalizedFormat) && storeMTime.HasValue)
            parts.Add(storeMTime.Value ? "tm=1" : "tm=0");
        if (SupportsCTime(normalizedFormat) && storeCTime.HasValue)
            parts.Add(storeCTime.Value ? "tc=1" : "tc=0");
        if (SupportsATime(normalizedFormat) && storeATime.HasValue)
            parts.Add(storeATime.Value ? "ta=1" : "ta=0");

        if (!string.IsNullOrWhiteSpace(wordSize) && SupportsWordSize(normalizedFormat, trimmedMethod))
            parts.Add("fb=" + SafeOptionValue("wordSize", wordSize!));
        if (normalizedFormat == "zip" && !string.IsNullOrWhiteSpace(encryptionMethod))
            parts.Add("em=" + SafeOptionValue("encryptionMethod", encryptionMethod!));
        if (!string.IsNullOrWhiteSpace(threads))
            parts.Add("threads=" + SafeOptionValue("threads", threads!));
        if (!string.IsNullOrWhiteSpace(volume))
        {
            if (!IsValidVolumeValue(volume))
                throw new ArgumentException("Volume size must be a positive number optionally followed by k, m, g, or t (or off/none/0).", nameof(volume));
            parts.Add("volume=" + volume!.Trim());
        }
        if (!string.IsNullOrWhiteSpace(customParameters))
        {
            if (!IsValidCustomParameters(customParameters))
                throw new ArgumentException(
                    "Custom parameters cannot contain ';', CR, or LF separators.",
                    nameof(customParameters));
            var raw = customParameters!.Trim();
            parts.Add("raw=" + raw);
        }

        return string.Join(";", parts);
    }
}
