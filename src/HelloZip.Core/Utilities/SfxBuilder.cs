namespace HelloZip.Core.Utilities;

/// <summary>
/// Builds a self-extracting archive by prepending a genuine bare PE SFX stub (7z.sfx / 7zCon.sfx)
/// to an existing archive file. Never fabricates a stub when none is present.
/// </summary>
public static class SfxBuilder
{
    public const int MinimumStubBytes = 4096;

    // Only bare SFX stubs can be used by simple concatenation. Installer/setup stubs
    // (7zSD.sfx, 7zS2.sfx, 7zS.sfx, ...) require an embedded installer configuration block
    // and are rejected by IsValidSfxStub/Build.
    private static readonly string[] DefaultCandidateNames =
    [
        "7z.sfx",
        "7zCon.sfx",
    ];

    private const ushort MachineI386 = 0x014C;
    private const ushort MachineAmd64 = 0x8664;
    private const ushort Pe32Magic = 0x010B;
    private const ushort Pe32PlusMagic = 0x020B;
    private const ushort MinimumPe32OptionalHeader = 96;
    private const ushort MinimumPe32PlusOptionalHeader = 112;
    private const uint ImageFileDll = 0x2000;

    public static string? FindDefaultModule(string appBaseDirectory)
    {
        if (string.IsNullOrWhiteSpace(appBaseDirectory))
            return null;
        var engineDir = Path.Combine(appBaseDirectory, "engine");
        foreach (var name in DefaultCandidateNames)
        {
            var candidate = Path.Combine(engineDir, name);
            if (IsValidSfxStub(candidate, out _))
                return candidate;
        }
        return null;
    }

    /// <summary>
    /// Validates that the file is a structurally complete x86/x64 Windows PE image (MZ, PE
    /// signature, COFF header, optional header, section table and raw section bounds).
    /// This says nothing about whether the image can be used as a concatenated SFX stub;
    /// use <see cref="IsValidSfxStub"/> for that.
    /// </summary>
    public static bool IsValidPeStub(string? modulePath, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(modulePath))
        {
            reason = "未指定 SFX 模块路径。7-Zip-zstd 的 7z.dll 默认不包含 7z.sfx，请先提供官方裸 SFX stub（7z.sfx 或 7zCon.sfx）并放置到 engine\\7z.sfx。";
            return false;
        }
        if (!File.Exists(modulePath))
        {
            reason = $"SFX 模块不存在：{modulePath}";
            return false;
        }
        try
        {
            using var stream = new FileStream(modulePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.Length;
            if (length < MinimumStubBytes)
            {
                reason = $"SFX 模块文件过小（{length} 字节），不是有效的 Windows 可执行模块。";
                return false;
            }
            if (length < 0x40)
            {
                reason = "SFX 模块的 DOS 头不完整。";
                return false;
            }

            Span<byte> dos = stackalloc byte[0x40];
            ReadAt(stream, 0, dos);
            if (dos[0] != (byte)'M' || dos[1] != (byte)'Z')
            {
                reason = "SFX 模块缺少有效 MZ 文件头。";
                return false;
            }
            var peOffset = (long)BitConverter.ToUInt32(dos[0x3C..]);
            if (peOffset < 0x40 || peOffset > length - 24)
            {
                reason = "SFX 模块的 PE 头偏移无效。";
                return false;
            }

            Span<byte> pe = stackalloc byte[24];
            ReadAt(stream, peOffset, pe);
            if (pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0)
            {
                reason = "SFX 模块缺少有效的 PE 签名。";
                return false;
            }
            var machine = BitConverter.ToUInt16(pe[4..]);
            var numberOfSections = BitConverter.ToUInt16(pe[6..]);
            var characteristics = BitConverter.ToUInt16(pe[22..]);
            var sizeOfOptionalHeader = BitConverter.ToUInt16(pe[20..]);
            if (machine != MachineI386 && machine != MachineAmd64)
            {
                reason = "SFX 模块不是受支持的 x86/x64 Windows PE 可执行文件。";
                return false;
            }
            if (numberOfSections == 0 || numberOfSections > 96)
            {
                reason = "SFX 模块的 PE 节数量无效。";
                return false;
            }
            if (sizeOfOptionalHeader < MinimumPe32OptionalHeader)
            {
                reason = "SFX 模块缺少完整的 PE 可选头（SizeOfOptionalHeader 过小或为 0）。";
                return false;
            }

            var optionalStart = peOffset + 24;
            var optionalEnd = optionalStart + sizeOfOptionalHeader;
            if (optionalEnd > length)
            {
                reason = "SFX 模块的 PE 可选头超出文件长度。";
                return false;
            }
            Span<byte> magicBytes = stackalloc byte[2];
            ReadAt(stream, optionalStart, magicBytes);
            var magic = BitConverter.ToUInt16(magicBytes);
            ushort minimumOptionalHeader;
            int numberOfRvaAndSizesOffset;
            if (magic == Pe32Magic)
            {
                minimumOptionalHeader = MinimumPe32OptionalHeader;
                numberOfRvaAndSizesOffset = 92;
            }
            else if (magic == Pe32PlusMagic)
            {
                minimumOptionalHeader = MinimumPe32PlusOptionalHeader;
                numberOfRvaAndSizesOffset = 108;
            }
            else
            {
                reason = "SFX 模块的 PE 可选头 magic 不是 PE32/PE32+。";
                return false;
            }
            if (sizeOfOptionalHeader < minimumOptionalHeader)
            {
                reason = "SFX 模块的 PE 可选头被截断，基本字段不完整。";
                return false;
            }

            Span<byte> optional = stackalloc byte[minimumOptionalHeader];
            ReadAt(stream, optionalStart, optional);
            var addressOfEntryPoint = BitConverter.ToUInt32(optional[16..]);
            var sectionAlignment = BitConverter.ToUInt32(optional[32..]);
            var fileAlignment = BitConverter.ToUInt32(optional[36..]);
            var sizeOfImage = BitConverter.ToUInt32(optional[56..]);
            var sizeOfHeaders = BitConverter.ToUInt32(optional[60..]);
            var subsystem = BitConverter.ToUInt16(optional[68..]);
            var numberOfRvaAndSizes = BitConverter.ToUInt32(optional[numberOfRvaAndSizesOffset..]);

            if (numberOfRvaAndSizes > 16 ||
                (ulong)sizeOfOptionalHeader < minimumOptionalHeader + (ulong)numberOfRvaAndSizes * 8UL)
            {
                reason = "SFX 模块的 PE 数据目录声明与可选头长度不一致。";
                return false;
            }
            if (sectionAlignment == 0 || fileAlignment == 0 ||
                !IsPowerOfTwo(sectionAlignment) || !IsPowerOfTwo(fileAlignment) ||
                fileAlignment < 512 || fileAlignment > 65536 ||
                sectionAlignment < fileAlignment ||
                (sectionAlignment < 4096 && sectionAlignment != fileAlignment))
            {
                reason = "SFX 模块的 PE 节对齐/文件对齐字段无效。";
                return false;
            }
            if (sizeOfImage == 0 || sizeOfHeaders == 0 ||
                sizeOfHeaders % fileAlignment != 0 ||
                sizeOfHeaders > length || sizeOfImage < sizeOfHeaders)
            {
                reason = "SFX 模块的 PE SizeOfImage/SizeOfHeaders 字段无效或超出文件长度。";
                return false;
            }
            if (subsystem == 0 || subsystem > 16)
            {
                reason = "SFX 模块的 PE 子系统字段无效。";
                return false;
            }
            var isDll = (characteristics & ImageFileDll) != 0;
            if ((!isDll && addressOfEntryPoint == 0) || addressOfEntryPoint >= sizeOfImage)
            {
                reason = "SFX 模块的 PE 入口点无效。";
                return false;
            }

            var sectionTable = optionalEnd;
            var sectionTableEnd = sectionTable + numberOfSections * 40L;
            if (sectionTableEnd > length || sectionTableEnd > sizeOfHeaders)
            {
                reason = "SFX 模块的 PE 节表超出文件头或文件长度。";
                return false;
            }

            Span<byte> section = stackalloc byte[40];
            var hasRawData = false;
            for (var i = 0; i < numberOfSections; i++)
            {
                ReadAt(stream, sectionTable + i * 40L, section);
                var virtualSize = BitConverter.ToUInt32(section[8..]);
                var virtualAddress = BitConverter.ToUInt32(section[12..]);
                var sizeOfRawData = BitConverter.ToUInt32(section[16..]);
                var pointerToRawData = BitConverter.ToUInt32(section[20..]);

                if (virtualSize == 0 && sizeOfRawData == 0)
                {
                    reason = $"SFX 模块的第 {i} 个 PE 节为空。";
                    return false;
                }
                if (sizeOfRawData > 0)
                {
                    hasRawData = true;
                    if (pointerToRawData == 0 ||
                        pointerToRawData % fileAlignment != 0 ||
                        pointerToRawData < sizeOfHeaders ||
                        (ulong)pointerToRawData + sizeOfRawData > (ulong)length)
                    {
                        reason = $"SFX 模块的第 {i} 个 PE 节的原始数据范围超出文件长度。";
                        return false;
                    }
                }
                if ((ulong)virtualAddress + Math.Max(virtualSize, sizeOfRawData) > sizeOfImage)
                {
                    reason = $"SFX 模块的第 {i} 个 PE 节超出 SizeOfImage 声明的映像范围。";
                    return false;
                }
            }
            if (!hasRawData)
            {
                reason = "SFX 模块不包含任何带原始数据的 PE 节。";
                return false;
            }
            reason = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = "无法读取 SFX 模块：" + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Validates that the module is a complete PE image whose file name is one of the known bare
    /// SFX stubs: 7z.sfx / 7zCon.sfx (or their 7z.exe / 7zCon.exe file-name aliases), case-insensitive.
    /// Ordinary application EXEs and installer/setup stubs (7zSD.sfx, 7zS2.sfx, 7zS.sfx, ...) are
    /// rejected. This name whitelist does not prove the content semantics of the chosen module.
    /// </summary>
    public static bool IsValidSfxStub(string? modulePath, out string? reason)
    {
        if (!IsValidPeStub(modulePath, out reason))
            return false;
        var stem = Path.GetFileNameWithoutExtension(modulePath!);
        var extension = Path.GetExtension(modulePath!);
        var knownStem = string.Equals(stem, "7z", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(stem, "7zCon", StringComparison.OrdinalIgnoreCase);
        var knownExtension = string.Equals(extension, ".sfx", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase);
        if (!knownStem || !knownExtension)
        {
            reason = "不支持的 SFX 模块：仅支持裸自解压模块 7z.sfx 或 7zCon.sfx（文件名须匹配，大小写不敏感）。" +
                     "7zSD/7zS2 等安装器配置型 stub 需要额外的 ;!@Install@! 配置段，普通应用程序 EXE 也不能直接与归档拼接。" +
                     "此检查只验证 PE 结构与文件名，不保证模块内容语义。";
            return false;
        }
        reason = null;
        return true;
    }

    public static void Build(
        string archivePath,
        string outputExePath,
        string? sfxModulePath,
        bool deleteSourceArchive = false,
        bool overwriteExisting = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputExePath);
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("源压缩包不存在。", archivePath);
        if (!IsValidSfxStub(sfxModulePath, out var reason))
            throw new InvalidOperationException(reason ?? "SFX 模块无效。");

        var fullArchive = Path.GetFullPath(archivePath);
        var fullOut = Path.GetFullPath(outputExePath);
        var fullModule = Path.GetFullPath(sfxModulePath!);
        if (PathSafety.IsSamePath(fullArchive, fullOut))
            throw new InvalidOperationException("输出 SFX 文件不能与源压缩包是同一个文件。");
        if (PathSafety.IsSamePath(fullModule, fullOut))
            throw new InvalidOperationException("输出 SFX 文件不能覆盖 SFX 模块本身。");
        if (PathSafety.IsSamePath(fullArchive, fullModule))
            throw new InvalidOperationException("SFX 模块不能与源压缩包是同一个文件（删除源压缩包时会破坏模块）。");

        var outDir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        // Without explicit authorization an existing output is never replaced. The early check
        // gives a clear error before copying anything; the non-replacing File.Move below is the
        // authoritative atomic check if the output appears while the temp file is being built.
        if (!overwriteExisting && (File.Exists(fullOut) || Directory.Exists(fullOut)))
            throw new IOException("输出 SFX 文件已存在，拒绝覆盖：" + fullOut);

        // Short random staging leaf in the same directory (255-character component limit: the old
        // "<output>.hz-sfx-<pid>-<tick>-<guid>" broke legal long output names).
        var outDirectory = Path.GetDirectoryName(fullOut);
        if (string.IsNullOrEmpty(outDirectory))
            outDirectory = ".";
        var tempPath = Path.Combine(outDirectory, $".hz-sfx-{Environment.ProcessId}-{Environment.TickCount64}-{Guid.NewGuid():N}");
        try
        {
            var buffer = new byte[1 << 20];
            using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length))
            {
                CopyFile(fullModule, output, buffer);
                CopyFile(fullArchive, output, buffer);
                output.Flush(flushToDisk: true);
            }
            // R2-03: only an explicit overwriteExisting request may replace a file that appeared
            // at the output path after the caller's existence check. The default publish is
            // non-replacing, so a concurrently created file is preserved and this build fails
            // (cleaning the temp file) instead of silently overwriting it.
            File.Move(tempPath, fullOut, overwrite: overwriteExisting);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // best effort cleanup
            }
            throw;
        }

        if (deleteSourceArchive)
            File.Delete(fullArchive);
    }

    private static void CopyFile(string sourcePath, Stream target, byte[] buffer)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.SequentialScan);
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            target.Write(buffer, 0, read);
    }

    private static void ReadAt(FileStream stream, long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset + buffer.Length > stream.Length)
            throw new EndOfStreamException("PE 结构超出文件长度。");
        stream.Position = offset;
        stream.ReadExactly(buffer);
    }

    private static bool IsPowerOfTwo(uint value) => value != 0 && (value & (value - 1)) == 0;
}
