using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace HelloZip.Core.Utilities;

/// <summary>Completion manifest written by Split and verified by Combine.</summary>
internal sealed record SplitManifest(
    int Version,
    ulong TotalBytes,
    ulong VolumeBytes,
    int Parts,
    string Sha256);

/// <summary>
/// Splits files into raw .001/.002/... volumes and combines them back.
///
/// Split writes every volume under a unique staging name, flushes it, then publishes
/// .002...N, the completion manifest, and finally .001. A terminated process can therefore
/// never leave a partial .001 that looks like a readable first volume. Combine also writes a
/// staging file and uses a non-replacing publish, so an interrupted merge leaves no partial
/// output under the requested final name.
///
/// The manifest records the exact part count, total length, volume length and SHA-256 of the
/// complete stream. Combine requires it for newly-created sets and validates all of these before
/// succeeding. Legacy sets without a manifest remain readable when the last volume is shorter
/// than the standard volume; a full-sized last legacy volume is ambiguous (it may have missing
/// trailing volumes), so Combine fails closed instead of silently producing truncated output.
/// </summary>
public static class FileSplitter
{
    private const int BufferSize = 1 << 20;
    private const int ManifestVersion = 1;
    private const string ManifestSuffix = ".hz-parts.json";
    // Used only when the source leaf is too long for the descriptive suffix: a legal
    // 242-251 character file name still fits "<name>.hzm" and "<name>.001" under 255.
    private const string LongLeafManifestSuffix = ".hzm";
    private const int MaxManifestBytes = 16 * 1024;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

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
        Action<ulong, ulong, string>? progress = null,
        ArchiveControl? control = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFile);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (volumeBytes < 1024)
            throw new ArgumentOutOfRangeException(nameof(volumeBytes), "Volume size must be at least 1024 bytes.");
        WaitForControl(cancellationToken, control);

        var info = new FileInfo(sourceFile);
        if (!info.Exists)
            throw new FileNotFoundException("Source file not found.", sourceFile);
        var total = (ulong)Math.Max(0L, info.Length);
        // Avoid the unchecked (total + volumeBytes - 1) overflow for enormous volume sizes.
        var partCount = total == 0 ? 1UL : (total - 1) / volumeBytes + 1;
        if (partCount > 9999)
            throw new InvalidOperationException("Volume size produces too many parts (> 9999).");

        if (info.Name.Length + 4 > 255)
            throw new IOException(CoreText.F(
                "源文件名过长，无法追加 .001 分卷后缀（最多支持 251 个字符）：{0}",
                "Source file name is too long to append a .001 volume suffix (at most 251 characters): {0}",
                info.Name));
        var baseName = Path.Combine(outputDirectory, info.Name);
        var manifestSuffix = info.Name.Length + ManifestSuffix.Length <= 255
            ? ManifestSuffix
            : LongLeafManifestSuffix;
        var manifestPath = baseName + manifestSuffix;
        // Never leave stale volumes or a stale manifest from an earlier, larger split next to a
        // new set. Check all possible volume names (both in-range collisions and leftover higher
        // numbers) before creating anything, so a rejected Split leaves the directory untouched.
        if (File.Exists(manifestPath) || Directory.Exists(manifestPath))
            throw new IOException(CoreText.F(
                "分卷清单已存在，拒绝混合新旧分卷：{0}",
                "A volume manifest already exists; refusing to mix old and new volumes: {0}",
                manifestPath));
        for (var i = 1; i <= 9999; i++)
        {
            var existing = $"{baseName}.{i:000}";
            if (!File.Exists(existing))
                continue;
            throw new IOException(i > (int)partCount
                ? CoreText.F(
                    "分卷输出目录残留更高编号的旧分卷 {0}；请先移除旧分卷，避免后续合并混入陈旧数据。",
                    "A higher-numbered stale volume remains in the output directory: {0}. Remove old volumes first so later combines cannot mix stale data.",
                    existing)
                : CoreText.L("分卷已存在：" + existing, "Volume already exists: " + existing));
        }
        // Every rejection above happens before this point, so a refused Split leaves the
        // output directory untouched (it is only created once all checks passed).
        Directory.CreateDirectory(outputDirectory);

        // Staging names live in the same directory as the final files (so File.Move stays a
        // same-volume rename) but do NOT reuse the final leaf: a legal 200-255 character leaf
        // plus ".hz-vol-<pid>-<guid>" exceeded the 255-character component limit. A short
        // random name keeps every legal final name usable and is still unique to this call.
        var nonce = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
        var stagingPrefix = Path.Combine(outputDirectory, ".hz-vol-" + nonce);
        var manifestStagingPath = Path.Combine(outputDirectory, ".hz-manifest-" + nonce + ".tmp");
        var stagedVolumes = new List<string>((int)partCount);
        var publishedVolumes = new List<string>((int)partCount);
        var manifestPublished = false;
        var buffer = new byte[BufferSize];
        ulong processed = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        try
        {
            using (var input = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if ((ulong)input.Length != total)
                            throw new IOException(CoreText.L(
                            "源文件在分卷过程中长度发生变化，未能完整生成分卷。",
                            "The source file length changed while splitting; no complete volume set was produced."));
                for (var i = 1; i <= (int)partCount; i++)
                {
                    WaitForControl(cancellationToken, control);
                    var finalPath = $"{baseName}.{i:000}";
                    var stagingPath = $"{stagingPrefix}.{i:000}";
                    using var output = new FileStream(
                        stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        BufferSize, FileOptions.SequentialScan);
                    stagedVolumes.Add(stagingPath);
                    var remaining = Math.Min(volumeBytes, total - processed);
                    while (remaining > 0)
                    {
                        WaitForControl(cancellationToken, control);
                        var request = (int)Math.Min((ulong)buffer.Length, remaining);
                        var got = input.Read(buffer, 0, request);
                        if (got <= 0)
                                    throw new IOException(CoreText.L(
                            "源文件在分卷过程中长度发生变化，未能完整生成分卷。",
                            "The source file length changed while splitting; no complete volume set was produced."));
                        output.Write(buffer, 0, got);
                        hash.AppendData(buffer, 0, got);
                        remaining -= (ulong)got;
                        processed += (ulong)got;
                        // Report the logical final name; the physical staging name is an
                        // implementation detail and must never be presented to the user.
                        progress?.Invoke(processed, total, finalPath);
                    }
                    // Make each completed part durable before it becomes visible under its
                    // final name. The stream is still open here, so this flushes all written data.
                    output.Flush(flushToDisk: true);
                }
                // A growing or shrinking source is detected by the original length and by the
                // exact byte count read. Content read is covered by the manifest hash.
                if (processed != total || (ulong)input.Length != total)
                            throw new IOException(CoreText.L(
                            "源文件在分卷过程中长度发生变化，未能完整生成分卷。",
                            "The source file length changed while splitting; no complete volume set was produced."));
            }

            var manifest = new SplitManifest(
                ManifestVersion, total, volumeBytes, (int)partCount,
                Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
            var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJsonOptions);
            using (var manifestOutput = new FileStream(
                       manifestStagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                manifestOutput.Write(manifestBytes, 0, manifestBytes.Length);
                manifestOutput.Flush(flushToDisk: true);
            }

            // Publish the completion manifest before .001. A visible .001 therefore means the
            // full part set and its integrity metadata were completely written. If any publish
            // fails, remove only what this call published.
            for (var i = 2; i <= (int)partCount; i++)
            {
                WaitForControl(cancellationToken, control);
                var finalPath = $"{baseName}.{i:000}";
                File.Move(stagedVolumes[i - 1], finalPath, overwrite: false);
                publishedVolumes.Add(finalPath);
            }
            WaitForControl(cancellationToken, control);
            File.Move(manifestStagingPath, manifestPath, overwrite: false);
            manifestPublished = true;

            WaitForControl(cancellationToken, control);
            File.Move(stagedVolumes[0], $"{baseName}.001", overwrite: false);
            publishedVolumes.Add($"{baseName}.001");
            return stagedVolumes.Count;
        }
        catch
        {
            foreach (var path in publishedVolumes)
            {
                try { File.Delete(path); } catch { }
            }
            if (manifestPublished)
            {
                try { File.Delete(manifestPath); } catch { }
            }
            throw;
        }
        finally
        {
            foreach (var path in stagedVolumes)
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
            try
            {
                if (File.Exists(manifestStagingPath))
                    File.Delete(manifestStagingPath);
            }
            catch
            {
                // Best-effort cleanup of this call's uniquely named staging files.
            }
        }
    }

    public static string Combine(
        string firstVolumePath,
        string outputFilePath,
        CancellationToken cancellationToken = default,
        Action<ulong, ulong, string>? progress = null,
        ArchiveControl? control = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(firstVolumePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFilePath);
        WaitForControl(cancellationToken, control);
        if (!firstVolumePath.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Please select the .001 volume file.", nameof(firstVolumePath));
        var basePath = firstVolumePath[..^4];
        SplitManifest? manifest = null;
        foreach (var suffix in new[] { ManifestSuffix, LongLeafManifestSuffix })
        {
            var candidate = basePath + suffix;
            if (!File.Exists(candidate))
                continue;
            manifest = TryLoadManifest(candidate);
            break;
        }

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

        // A gap followed by a higher-numbered volume means the set is incomplete or has stale
        // fragments left over, whether or not a manifest is present. Previously this check ran
        // only in the legacy branch, so a manifest set accepted a missing volume followed by
        // stray .005 (the declared count still matched).
        if (missingIndex > 0)
        {
            for (var i = missingIndex + 1; i <= 9999; i++)
            {
                if (File.Exists($"{basePath}.{i:000}"))
                    throw new IOException(CoreText.F(
                        "分卷不完整：缺少 {0:000} 号分卷，但存在 {1:000} 号分卷。请补齐缺失分卷后再合并。",
                        "Incomplete volume set: volume {0:000} is missing but volume {1:000} exists. Restore the missing volume before combining.",
                        missingIndex, i));
            }
        }

        ulong total;
        ulong standardLength;
        int partCount = parts.Count;
        bool verifyHash = manifest is not null;
        if (manifest is not null)
        {
            var expectedStandard = manifest.VolumeBytes;
            var expectedLast = manifest.TotalBytes - (ulong)(manifest.Parts - 1) * expectedStandard;
            if (parts.Count != manifest.Parts)
            {
                throw new IOException(parts.Count < manifest.Parts
                    ? CoreText.F(
                        "分卷不完整：分卷清单声明 {0} 卷，但实际只找到 {1} 卷（缺少 {2:000} 号及之后的分卷）。",
                        "Incomplete volume set: the manifest declares {0} volumes but only {1} were found (volume {2:000} and later are missing).",
                        manifest.Parts, parts.Count, parts.Count + 1)
                    : CoreText.F(
                        "分卷数量与清单不符：清单声明 {0} 卷，但目录中存在额外的分卷（从 {1:000} 开始）。",
                        "Volume count does not match the manifest: the manifest declares {0} volumes but extra volumes exist in the directory (starting at {1:000}).",
                        manifest.Parts, manifest.Parts + 1));
            }
            for (var i = 0; i < parts.Count; i++)
            {
                var expected = i == parts.Count - 1 ? expectedLast : expectedStandard;
                if (lengths[i] != expected)
                {
                    throw new IOException(CoreText.F(
                        "分卷长度与清单不符：{0} 为 {1} 字节，应为 {2} 字节；分卷可能被截断或混入了其他数据。",
                        "Volume length does not match the manifest: {0} is {1} bytes, expected {2} bytes; the volume may be truncated or mixed with other data.",
                        parts[i], lengths[i], expected));
                }
            }
            total = manifest.TotalBytes;
            standardLength = expectedStandard;
            partCount = manifest.Parts;
        }
        else
        {
            // Legacy raw split sets have no manifest. A full-sized final observed volume is
            // indistinguishable from a set missing one or more trailing volumes, so fail closed
            // instead of silently merging a truncated prefix. Shorter legacy last volumes stay readable.
            standardLength = lengths[0];
            var singleEmptyVolume = parts.Count == 1 && standardLength == 0;
            total = 0;
            if (!singleEmptyVolume)
            {
                for (var i = 0; i < parts.Count; i++)
                {
                    var partLength = lengths[i];
                    var isLast = i == parts.Count - 1;
                    if (partLength == 0)
                        throw new IOException(CoreText.F(
                            "分卷为空：{0}。请重新生成完整分卷后再合并。",
                            "Volume is empty: {0}. Regenerate the complete volume set before combining.",
                            parts[i]));
                    if (!isLast && partLength != standardLength)
                        throw new IOException(CoreText.F(
                            "分卷长度不一致：{0} 为 {1} 字节，标准分卷长度应为 {2} 字节。",
                            "Inconsistent volume length: {0} is {1} bytes; the standard volume length should be {2} bytes.",
                            parts[i], partLength, standardLength));
                    if (isLast && partLength > standardLength)
                        throw new IOException(CoreText.F(
                            "最后一个分卷 {0} 超出标准分卷长度（{1} > {2}），可能混入了陈旧数据。",
                            "The last volume {0} exceeds the standard volume length ({1} > {2}) and may contain stale data.",
                            parts[i], partLength, standardLength));
                }
                // A single volume has no observable standard length, so keep accepting legacy
                // one-part sets. With two or more volumes a full-sized last volume is ambiguous:
                // it is indistinguishable from a set whose trailing volumes are missing.
                if (parts.Count > 1 && lengths[^1] == standardLength)
                {
                    throw new IOException(CoreText.L(
                        "旧版分卷缺少校验清单（" + ManifestSuffix + "），且最后一个分卷长度恰好等于标准卷长，" +
                        "无法判断是否还有缺失的后续分卷。为避免静默生成截断文件，已拒绝合并；请补齐后续分卷并带上原分卷清单，" +
                        "或使用 7-Zip 等工具确认分卷完整性。",
                        "A legacy volume set has no completion manifest (" + ManifestSuffix + ") and its last volume is exactly the standard volume length, so missing trailing volumes cannot be ruled out. " +
                        "To avoid silently producing a truncated file, the combine was refused; restore any missing volumes together with the original manifest, or verify the volume set with a tool such as 7-Zip."));
                }
                foreach (var partLength in lengths)
                {
                    checked { total += partLength; }
                }
            }
        }

        if (File.Exists(outputFilePath) || Directory.Exists(outputFilePath))
            throw new IOException($"Target file already exists: {outputFilePath}");

        var outDir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        // Short random staging leaf in the output directory: the old "<output>.hz-merge-<pid>-<guid>.tmp"
        // exceeded the 255-character component limit for legal long output names.
        var mergeDirectory = Path.GetDirectoryName(outputFilePath);
        if (string.IsNullOrEmpty(mergeDirectory))
            mergeDirectory = ".";
        var stagingPath = Path.Combine(mergeDirectory, $".hz-merge-{Environment.ProcessId}-{Guid.NewGuid():N}.tmp");
        var buffer = new byte[BufferSize];
        ulong processed = 0;
        using var hash = verifyHash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        try
        {
            using (var output = new FileStream(
                       stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       BufferSize, FileOptions.SequentialScan))
            {
                for (var index = 0; index < parts.Count; index++)
                {
                    var part = parts[index];
                    var expected = lengths[index];
                    using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if ((ulong)input.Length != expected)
                        throw new IOException(CoreText.F("分卷在合并过程中发生变化：{0}", "A volume changed while combining: {0}", part));
                    ulong readFromPart = 0;
                    int got;
                    while ((got = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        WaitForControl(cancellationToken, control);
                        readFromPart += (ulong)got;
                        if (readFromPart > expected)
                            throw new IOException(CoreText.F("分卷在合并过程中发生变化：{0}", "A volume changed while combining: {0}", part));
                        output.Write(buffer, 0, got);
                        hash?.AppendData(buffer, 0, got);
                        processed += (ulong)got;
                        progress?.Invoke(processed, total, part);
                    }
                    if (readFromPart != expected || (ulong)input.Length != expected)
                        throw new IOException(CoreText.F("分卷在合并过程中发生变化：{0}", "A volume changed while combining: {0}", part));
                }
                if (processed != total)
                    throw new IOException(CoreText.F(
                        "分卷合并未完成：已处理 {0} 字节，应为 {1} 字节。",
                        "Volume combine did not complete: processed {0} bytes, expected {1} bytes.",
                        processed, total));
                output.Flush(flushToDisk: true);
            }

            if (manifest is not null)
            {
                var actualHash = Convert.ToHexString(hash!.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actualHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(CoreText.F(
                        "分卷内容校验失败：合并数据的 SHA-256 与分卷清单不一致，分卷可能已损坏或被替换。（期望 {0}，实际 {1}）",
                        "Volume content verification failed: the SHA-256 of the combined data does not match the manifest; the volumes may be damaged or replaced. (expected {0}, got {1})",
                        manifest.Sha256, actualHash));
                }
            }

            WaitForControl(cancellationToken, control);
            // Non-replacing publish: a concurrently created output is preserved and this call
            // fails with the staging file removed by the catch below.
            File.Move(stagingPath, outputFilePath, overwrite: false);
            return outputFilePath;
        }
        catch
        {
            try
            {
                if (File.Exists(stagingPath))
                    File.Delete(stagingPath);
            }
            catch
            {
                // Best-effort cleanup of this call's uniquely named staging file.
            }
            throw;
        }
    }

    private static SplitManifest? TryLoadManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
            return null;
        string text;
        try
        {
            var info = new FileInfo(manifestPath);
            if (info.Length > MaxManifestBytes)
                throw new IOException(CoreText.L("分卷清单过大，已拒绝读取：", "The volume manifest is too large and was refused: ") + manifestPath);
            text = File.ReadAllText(manifestPath);
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException(CoreText.L("无法读取分卷清单：", "Could not read the volume manifest: ") + manifestPath, ex);
        }

        SplitManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<SplitManifest>(text, ManifestJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new IOException(CoreText.L("分卷清单格式无效：", "Invalid volume manifest format: ") + manifestPath, ex);
        }
        if (manifest is null || manifest.Version != ManifestVersion ||
            manifest.Parts < 1 || manifest.Parts > 9999 ||
            manifest.VolumeBytes < 1024 ||
            string.IsNullOrEmpty(manifest.Sha256) ||
            manifest.Sha256.Length != 64 ||
            manifest.Sha256.Any(c => !Uri.IsHexDigit(c)))
        {
            throw new IOException(CoreText.L("分卷清单字段无效：", "Invalid volume manifest fields: ") + manifestPath);
        }
        var expectedParts = manifest.TotalBytes == 0
            ? 1UL
            : (manifest.TotalBytes - 1) / manifest.VolumeBytes + 1;
        if (expectedParts != (ulong)manifest.Parts)
            throw new IOException(CoreText.L("分卷清单声明的分卷数量与总长度不一致：", "The volume count declared by the manifest is inconsistent with its total length: ") + manifestPath);
        return manifest;
    }

    private static void WaitForControl(CancellationToken cancellationToken, ArchiveControl? control)
    {
        while (true)
        {
            if (cancellationToken.IsCancellationRequested || control?.IsCancellationRequested == true)
                throw new OperationCanceledException(cancellationToken);
            if (control?.IsPaused != true)
                return;
            cancellationToken.WaitHandle.WaitOne(25);
        }
    }
}
