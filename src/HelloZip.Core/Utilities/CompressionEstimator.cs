using System.Globalization;

namespace HelloZip.Core.Utilities;

public sealed record CompressionEstimate(
    int CompressMiB,
    int DecompressMiB,
    int Threads,
    double DictionaryBytes);

/// <summary>Deterministic UI heuristic for quick feedback; not a 7-Zip allocator query.</summary>
public static class CompressionEstimator
{
    public static CompressionEstimate Estimate(
        string format, string method, string level, string dictionary, string threads)
    {
        var fmt = (format ?? string.Empty).Trim().ToLowerInvariant();
        var methodName = (method ?? string.Empty).Trim().ToUpperInvariant();
        var threadCount = int.TryParse(threads, out var parsed)
            ? Math.Clamp(parsed, 1, 256)
            : Math.Min(Environment.ProcessorCount, 8);
        threadCount = Math.Max(1, threadCount);

        if (fmt is "tar" or "wim" || methodName == "COPY")
            return new CompressionEstimate(2, 1, threadCount, 0);

        var effectiveMethod = fmt switch
        {
            "zstd" => "ZSTD",
            "brotli" => "BROTLI",
            "lz4" => "LZ4",
            "lz5" => "LZ5",
            "lizard" => "LIZARD",
            "gzip" => "DEFLATE",
            "bzip2" => "BZIP2",
            "xz" => "LZMA2",
            _ => methodName,
        };

        var dictionaryBytes = ParseDictionary(dictionary, level, effectiveMethod);
        var (compFactor, decompFactor) = effectiveMethod switch
        {
            "ZSTD" => (0.8, 0.4),
            "BROTLI" => (1.6, 0.6),
            "LZ4" or "LZ5" or "LIZARD" => (0.5, 0.3),
            "DEFLATE" or "DEFLATE64" => (0.6, 0.4),
            "BZIP2" => (0.9, 0.5),
            "PPMD" => (1.2, 1.1),
            "FLZMA2" => (1.9, 1.1),
            _ => (2.5, 1.1),
        };
        var compress = Math.Max(
            4,
            (int)Math.Ceiling(dictionaryBytes / 1048576.0 * compFactor * threadCount));
        var decompress = Math.Max(
            2,
            (int)Math.Ceiling(dictionaryBytes / 1048576.0 * decompFactor));
        return new CompressionEstimate(compress, decompress, threadCount, dictionaryBytes);
    }

    private static double ParseDictionary(string dictionary, string level, string method)
    {
        if (!string.IsNullOrEmpty(dictionary) && dictionary.EndsWith('m') &&
            double.TryParse(dictionary[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var megabytes))
            return megabytes * 1048576.0;
        var lv = int.TryParse(level, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 5;
        return method switch
        {
            "ZSTD" => lv switch { >= 19 => 64 * 1048576.0, >= 12 => 32 * 1048576.0, >= 7 => 16 * 1048576.0, _ => 8 * 1048576.0 },
            "BROTLI" => lv switch { >= 10 => 16 * 1048576.0, >= 5 => 4 * 1048576.0, _ => 1048576.0 },
            "LZ4" or "LZ5" or "LIZARD" => lv switch { >= 15 => 16 * 1048576.0, >= 6 => 4 * 1048576.0, _ => 1048576.0 },
            "BZIP2" => lv >= 5 ? 900 * 1024.0 : 500 * 1024.0,
            "DEFLATE" or "DEFLATE64" => 1048576.0,
            _ => lv switch
            {
                >= 9 => 128 * 1048576.0,
                >= 7 => 64 * 1048576.0,
                >= 5 => 32 * 1048576.0,
                >= 3 => 16 * 1048576.0,
                >= 1 => 4 * 1048576.0,
                _ => 1048576.0,
            },
        };
    }
}
