using System.Globalization;

namespace HelloZip.Core.Utilities;

/// <summary>Splits files into raw .001/.002/... volumes and combines them back.</summary>
public static class FileSplitter
{
    private const int BufferSize = 1 << 20;

    public static bool TryParseSize(string? text, out ulong bytes)
    {
        bytes = 0;
        var s = (text ?? string.Empty).Trim().ToLowerInvariant();
        if (s.Length == 0)
            return false;
        ulong multiplier = 1;
        if (s.EndsWith('b') && s.Length > 1 && char.IsLetter(s[^2]))
            s = s[..^1];
        if (s.EndsWith('k')) { multiplier = 1024UL; s = s[..^1]; }
        else if (s.EndsWith('m')) { multiplier = 1024UL * 1024; s = s[..^1]; }
        else if (s.EndsWith('g')) { multiplier = 1024UL * 1024 * 1024; s = s[..^1]; }
        else if (s.EndsWith('b')) { s = s[..^1]; }
        if (!ulong.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) || num == 0)
            return false;
        try
        {
            checked { bytes = num * multiplier; }
            return bytes >= 1024;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    public static int Split(
        string sourceFile,
        string outputDirectory,
        ulong volumeBytes,
        CancellationToken cancellationToken = default,
        Action<ulong, ulong, string>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (volumeBytes < 1024)
            throw new ArgumentOutOfRangeException(nameof(volumeBytes), "Volume size must be at least 1024 bytes.");

        Directory.CreateDirectory(outputDirectory);
        var info = new FileInfo(sourceFile);
        if (!info.Exists)
            throw new FileNotFoundException("Source file not found.", sourceFile);
        var total = (ulong)Math.Max(0L, info.Length);
        // Avoid the unchecked (total + volumeBytes - 1) overflow for enormous volume sizes.
        var partCount = total == 0 ? 1UL : (total - 1) / volumeBytes + 1;
        if (partCount > 9999)
            throw new InvalidOperationException("Volume size produces too many parts (> 9999).");

        var baseName = Path.Combine(outputDirectory, info.Name);
        // Never leave stale volumes from an earlier, larger split next to the new set. Check all
        // possible volume names (both in-range collisions and leftover higher numbers) before
        // creating anything, so a rejected Split leaves the directory untouched.
        for (var i = 1; i <= 9999; i++)
        {
            var existing = $"{baseName}.{i:000}";
            if (!File.Exists(existing))
                continue;
            throw new IOException(i > (int)partCount
                ? $"分卷输出目录残留更高编号的旧分卷 {existing}；请先移除旧分卷，避免后续合并混入陈旧数据。"
                : $"Volume already exists: {existing}");
        }

        var created = new List<string>();
        var buffer = new byte[BufferSize];
        ulong processed = 0;

        try
        {
            using var input = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            if ((ulong)input.Length != total)
                throw new IOException("源文件在分卷过程中长度发生变化，未能完整生成分卷。");
            for (var i = 1; i <= (int)partCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var partPath = $"{baseName}.{i:000}";
                using var output = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(partPath);
                var remaining = Math.Min(volumeBytes, total - processed);
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var request = (int)Math.Min((ulong)buffer.Length, remaining);
                    var got = input.Read(buffer, 0, request);
                    if (got <= 0)
                        throw new IOException("源文件在分卷过程中长度发生变化，未能完整生成分卷。");
                    output.Write(buffer, 0, got);
                    remaining -= (ulong)got;
                    processed += (ulong)got;
                    progress?.Invoke(processed, total, partPath);
                }
            }
            // A growing source is detected by input.Length (we read exactly the original size).
            if (processed != total || (ulong)input.Length != total)
                throw new IOException("源文件在分卷过程中长度发生变化，未能完整生成分卷。");
            return created.Count;
        }
        catch
        {
            foreach (var part in created)
            {
                try { File.Delete(part); } catch { }
            }
            throw;
        }
    }

    public static string Combine(
        string firstVolumePath,
        string outputFilePath,
        CancellationToken cancellationToken = default,
        Action<ulong, ulong, string>? progress = null)
    {
        if (!firstVolumePath.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Please select the .001 volume file.", nameof(firstVolumePath));
        var basePath = firstVolumePath[..^4];
        var parts = new List<string>();
        var lengths = new List<ulong>();
        var missingIndex = -1;
        for (var i = 1; i <= 9999; i++)
        {
            var part = $"{basePath}.{i:000}";
            if (!File.Exists(part))
            {
                missingIndex = i;
                break;
            }
            parts.Add(part);
            lengths.Add((ulong)Math.Max(0L, new FileInfo(part).Length));
        }
        if (parts.Count == 0)
            throw new FileNotFoundException("No matching volumes found.", firstVolumePath);
        if (missingIndex > 0)
        {
            for (var i = missingIndex + 1; i <= 9999; i++)
            {
                var later = $"{basePath}.{i:000}";
                if (File.Exists(later))
                    throw new IOException($"分卷不完整：缺少 {missingIndex:000} 号分卷，但存在 {i:000} 号分卷。请补齐缺失分卷后再合并。");
            }
        }

        // Validate every volume's size before creating the output. All non-final volumes must be
        // non-empty and have the standard (first volume) length; the final volume must be
        // non-empty and no larger than one standard volume. The one exception is a single
        // zero-byte .001, which is the valid round-trip of splitting an empty source file.
        var standardLength = lengths[0];
        var singleEmptyVolume = parts.Count == 1 && standardLength == 0;
        ulong total = 0;
        if (!singleEmptyVolume)
        {
            for (var i = 0; i < parts.Count; i++)
            {
                var partLength = lengths[i];
                var isLast = i == parts.Count - 1;
                if (partLength == 0)
                    throw new IOException($"分卷为空：{parts[i]}。请重新生成完整分卷后再合并。");
                if (!isLast && partLength != standardLength)
                    throw new IOException($"分卷长度不一致：{parts[i]} 为 {partLength} 字节，标准分卷长度应为 {standardLength} 字节。");
                if (isLast && partLength > standardLength)
                    throw new IOException($"最后一个分卷 {parts[i]} 超出标准分卷长度（{partLength} > {standardLength}），可能混入了陈旧数据。");
            }
            foreach (var partLength in lengths)
            {
                checked { total += partLength; }
            }
        }

        if (File.Exists(outputFilePath))
            throw new IOException($"Target file already exists: {outputFilePath}");

        var outDir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var buffer = new byte[BufferSize];
        ulong processed = 0;
        var createdOutput = false;
        try
        {
            using var output = new FileStream(outputFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            createdOutput = true;
            for (var index = 0; index < parts.Count; index++)
            {
                var part = parts[index];
                var expected = lengths[index];
                using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read);
                if ((ulong)input.Length != expected)
                    throw new IOException($"分卷在合并过程中发生变化：{part}");
                ulong readFromPart = 0;
                int got;
                while ((got = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    readFromPart += (ulong)got;
                    if (readFromPart > expected)
                        throw new IOException($"分卷在合并过程中发生变化：{part}");
                    output.Write(buffer, 0, got);
                    processed += (ulong)got;
                    progress?.Invoke(processed, total, part);
                }
                if (readFromPart != expected || (ulong)input.Length != expected)
                    throw new IOException($"分卷在合并过程中发生变化：{part}");
            }
            if (processed != total)
                throw new IOException($"分卷合并未完成：已处理 {processed} 字节，应为 {total} 字节。");
            output.Flush(flushToDisk: true);
            return outputFilePath;
        }
        catch
        {
            // Only delete the output when this call actually created it; a concurrent
            // creator must never lose its file to our cleanup path.
            if (createdOutput)
            {
                try { File.Delete(outputFilePath); } catch { }
            }
            throw;
        }
    }
}
