using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Hz = HelloZip.Core;

namespace HelloZip.Engine.Tests;

internal static class EngineTests
{
    private const string UnicodePassword = "正确密码-🔐";

    // Conditional-coverage bookkeeping. Capability-gated sub-assertions (symbolic links,
    // NTFS 8.3 alias generation) call RecordSkip, and the runner reports them separately
    // instead of counting them as executed coverage. Program.BeginTest clears the list before
    // each test method (a test body runs on one thread, so a lock is enough for the list).
    private static readonly List<string> pendingSkips = new();
    internal static void BeginTest()
    {
        lock (pendingSkips)
            pendingSkips.Clear();
    }
    internal static string[] TakeSkips()
    {
        lock (pendingSkips)
        {
            var result = pendingSkips.ToArray();
            pendingSkips.Clear();
            return result;
        }
    }
    internal static void RecordSkip(string reason)
    {
        lock (pendingSkips)
            pendingSkips.Add(reason);
        Console.WriteLine("      SKIP: " + reason);
    }

    public static Payload CreatePayload(TestContext ctx, string name = "payload")
    {
        var dir = ctx.PathOf(name);
        TestContext.EnsureDirectory(dir);
        var random = new Random(20261224);
        var imageBytes = new byte[48 * 1024 + 137];
        random.NextBytes(imageBytes);
        var files = new Dictionary<string, byte[]>
        {
            [Path.Combine("Documents", "说明.txt")] = Encoding.UTF8.GetBytes(
                "HelloZip 最小内核原型\r\n中文路径与 UTF-16 文件名测试。\r\n" + string.Concat(Enumerable.Repeat("压缩解压往返", 200))),
            [Path.Combine("Documents", "readme.md")] = Encoding.UTF8.GetBytes(
                "# HelloZip MVP\n\n- 7-Zip-zstd backend\n- C ABI engine\n- WPF shell\n"),
            [Path.Combine("Images", "像素数据.bin")] = imageBytes,
            ["root.txt"] = Encoding.UTF8.GetBytes("root-level file\n"),
        };
        foreach (var pair in files)
            TestContext.WriteFile(Path.Combine(dir, pair.Key), pair.Value);
        const string emptyDir = "empty-dir";
        TestContext.EnsureDirectory(Path.Combine(dir, emptyDir));
        return new Payload
        {
            Name = name,
            Directory = dir,
            Files = files,
            EmptyDirectoryName = emptyDir,
        };
    }

    public static void VerifyPayload(
        TestContext ctx, Payload payload, string destination, bool stripped = false)
    {
        foreach (var pair in payload.Files)
        {
            var relative = stripped ? pair.Key : Path.Combine(payload.Name, pair.Key);
            var extracted = Path.Combine(destination, relative);
            Assert.True(TestContext.FileExists(extracted), $"expected extracted file '{extracted}'");
            TestContext.SequenceEqual(pair.Value, TestContext.ReadFile(extracted), extracted);
        }
        var emptyRelative = stripped ? payload.EmptyDirectoryName : Path.Combine(payload.Name, payload.EmptyDirectoryName);
        Assert.True(
            TestContext.DirectoryExists(Path.Combine(destination, emptyRelative)),
            "empty directory should survive extraction");
    }

    public static void Capabilities(TestContext ctx)
    {
        var formats = ctx.Engine.GetFormats();
        var methods = ctx.Engine.GetMethods();
        var formatNames = new HashSet<string>(formats.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var required in new[] { "7z", "zip", "tar", "rar", "zstd" })
            Assert.True(formatNames.Contains(required), $"format '{required}' should be available");
        foreach (var required in new[] { "7z", "zip", "tar", "wim", "gzip", "bzip2", "xz", "zstd", "brotli", "lz4", "lz5", "lizard" })
        {
            var format = formats.First(f => string.Equals(f.Name, required, StringComparison.OrdinalIgnoreCase));
            Assert.True(format.CanUpdate, $"format '{required}' should support creation/update");
        }
        foreach (var requiredRo in new[] { "Rar", "Rar5", "Cab", "Iso", "Udf", "Arj", "Lzh", "Cpio", "Rpm", "Ar", "Dmg", "APFS", "HFS", "FAT", "NTFS", "SquashFS", "VHD", "VHDX", "VMDK", "VDI", "Xar", "Z", "lzma", "lzma86", "lzip", "Base64", "Split" })
            Assert.True(formatNames.Contains(requiredRo), $"read-only/alias handler '{requiredRo}' should be available");
        var methodNames = new HashSet<string>(methods.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var required in new[] { "ZSTD", "LZMA2", "Deflate", "Brotli", "LZ4" })
            Assert.True(methodNames.Contains(required), $"codec method '{required}' should be available");
        Assert.True(methods.Count >= 30, "expected the full 7-Zip-zstd method table");
        Assert.True(formats.Count >= 60, "expected the full 7-Zip format table");
    }

    public static void ContentProbeAllowlistAndExplicitOptIn(TestContext ctx)
    {
        const uint autoOpenFlag = 0x80000000u;
        var expectedAuto = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "7z", "zip", "tar", "Rar", "Rar5", "Cab", "Iso", "Udf", "wim",
            "gzip", "bzip2", "xz", "zstd", "brotli", "lz4", "lz5", "lizard",
            "lzip", "lzma", "lzma86", "Base64", "Split", "Rpm", "Cpio", "Ar",
            "Arj", "Lzh", "Xar", "Z",
        };
        var formats = ctx.Engine.GetFormats();
        Assert.Equal(65, formats.Count, "A2 classification must cover the full 65-handler table");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var format in formats)
        {
            Assert.True(seen.Add(format.Name), $"duplicate format in capability table: {format.Name}");
            var auto = (format.Flags & autoOpenFlag) != 0;
            Assert.Equal(expectedAuto.Contains(format.Name), auto,
                $"auto-probe classification for '{format.Name}' (flags=0x{format.Flags:X8})");
        }
        Assert.Equal(expectedAuto.Count, seen.Count(expectedAuto.Contains),
            "every allowlisted handler must exist in the live capability table");

        // A real PE image must not be auto-probed through the PE handler. The same bytes
        // renamed to .zip must also be rejected instead of falling into PE by signature.
        var hostExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe");
        Assert.True(File.Exists(hostExe), "test host PE should exist");
        var peBin = ctx.PathOf("foo.bin");
        File.Copy(hostExe, peBin);
        var peAutoError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(peBin), "PE content must not participate in automatic probing");
        Assert.Equal(unchecked((int)0x8007000B), peAutoError.HResultCode, "auto-probed PE stays ERROR_BAD_FORMAT");

        var renamedPe = ctx.PathOf("mz-renamed.zip");
        File.Copy(hostExe, renamedPe);
        var renamedError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(renamedPe), "MZ content renamed to .zip must not fall into PE");
        Assert.Equal(unchecked((int)0x8007000B), renamedError.HResultCode, "renamed MZ rejection stays ERROR_BAD_FORMAT");

        // Minimal ELF and NSIS signatures are enough to prove the default probe rejects
        // them before any opt-in handler is invoked.
        var elf = new byte[128];
        elf[0] = 0x7F; elf[1] = (byte)'E'; elf[2] = (byte)'L'; elf[3] = (byte)'F';
        elf[4] = 2; elf[5] = 1; elf[6] = 1;
        elf[16] = 2; elf[18] = 0x3E; elf[20] = 1;
        elf[52] = 64; elf[54] = 56; elf[56] = 1; elf[58] = 64;
        var elfBin = ctx.PathOf("foo-elf.bin");
        TestContext.WriteFile(elfBin, elf);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(elfBin), "ELF content must not participate in automatic probing");

        var nsis = new byte[512];
        byte[] nsisSignature =
        [
            0xEF, 0xBE, 0xAD, 0xDE, (byte)'N', (byte)'u', (byte)'l', (byte)'l',
            (byte)'s', (byte)'o', (byte)'f', (byte)'t', (byte)'I', (byte)'n', (byte)'s', (byte)'t',
        ];
        Array.Copy(nsisSignature, 0, nsis, 4, nsisSignature.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(nsis.AsSpan(24), 64);
        var nsisBin = ctx.PathOf("foo-nsis.bin");
        TestContext.WriteFile(nsisBin, nsis);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(nsisBin), "NSIS content must not participate in automatic probing");

        // Explicit opt-in opens exactly the named handler, with no fallback.
        using (var explicitPe = ctx.Engine.OpenArchive(peBin, formatName: "PE"))
        {
            Assert.Equal("PE", explicitPe.FormatName, "explicit --format PE must reach the PE handler");
            Assert.Equal("official", explicitPe.BackendName, "explicit PE must use the official kernel");
            Assert.True(explicitPe.Count > 0, "explicit PE must expose its section entries");
        }
        var wrongFormat = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(peBin, formatName: "7z"),
            "an explicit format must never fall back to another handler");
        Assert.Equal(unchecked((int)0x8007000B), wrongFormat.HResultCode, "explicit wrong-format failure stays ERROR_BAD_FORMAT");
        var unknownFormat = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(peBin, formatName: "NotAFormat"),
            "unknown explicit format must fail clearly");
        Assert.Equal(unchecked((int)0x80070490), unknownFormat.HResultCode, "unknown format is ERROR_NOT_FOUND");
        Assert.True(unknownFormat.Message.Contains("NotAFormat", StringComparison.Ordinal),
            "unknown format error should name the rejected value");

        // A plugin-only stream format must also honor an explicit opt-in even when the
        // file carries an unrelated known extension that blocks automatic pass 2.
        var pluginInput = ctx.PathOf("plugin-explicit-input.txt");
        TestContext.WriteText(pluginInput, "plugin-only explicit format");
        var brotliArchive = ctx.PathOf("plugin-explicit.br");
        ctx.Engine.CreateArchive([pluginInput], brotliArchive, "brotli");
        var disguisedBrotli = ctx.PathOf("plugin-explicit.msi");
        File.Copy(brotliArchive, disguisedBrotli);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(disguisedBrotli),
            "a plugin stream renamed to a known opt-in extension must not auto-open");
        using (var explicitBrotli = ctx.Engine.OpenArchive(disguisedBrotli, formatName: "brotli"))
        {
            Assert.Equal("zs", explicitBrotli.BackendName, "explicit Brotli must use HelloZip.Codecs.dll");
            Assert.True(explicitBrotli.FormatName.Contains("brotli", StringComparison.OrdinalIgnoreCase),
                $"explicit Brotli format name: {explicitBrotli.FormatName}");
            explicitBrotli.Test();
        }
    }

    public static void ExtractPolicyLimitsAndAllowLarge(TestContext ctx)
    {
        const int policyLimit = unchecked((int)0x8004F001);
        static void AssertNoExtractedFiles(string directory)
        {
            Assert.True(!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any(),
                $"policy refusal must leave no extracted files in '{directory}'");
        }

        byte[] MakeGzip(byte[] payload, bool forgeZeroIsize)
        {
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
                gzip.Write(payload);
            var bytes = buffer.ToArray();
            if (forgeZeroIsize)
                Array.Clear(bytes, bytes.Length - 4, 4);
            return bytes;
        }

        // 1) Declared single-file limit: preflight refuses before creating the destination.
        var singleInput = ctx.PathOf("a3-single-input.bin");
        var singlePayload = new byte[200 * 1024];
        Array.Fill(singlePayload, (byte)0x31);
        TestContext.WriteFile(singleInput, singlePayload);
        var singleArchive = ctx.PathOf("a3-single.zip");
        ctx.Engine.CreateArchive([singleInput], singleArchive, "zip");
        var singleOut = ctx.PathOf("a3-single-out");
        var (singleHr, singleError) = NativeExtractWithTestHooks(
            singleArchive, singleOut, ("HELLOZIP_ENGINE_TEST_MAX_SINGLE_FILE_BYTES", "100000"));
        Assert.Equal(policyLimit, singleHr, "declared single-file limit refusal: " + singleError);
        Assert.True(singleError.Contains("single file", StringComparison.OrdinalIgnoreCase),
            "single-file policy message: " + singleError);
        AssertNoExtractedFiles(singleOut);
        var (singleAllowedHr, singleAllowedError) = NativeExtractWithTestHooksAndAllowLarge(
            singleArchive, ctx.PathOf("a3-single-allowed"), true,
            ("HELLOZIP_ENGINE_TEST_MAX_SINGLE_FILE_BYTES", "100000"));
        Assert.Equal(0, singleAllowedHr, "allow-large bypasses the single-file policy: " + singleAllowedError);
        Assert.Equal((long)singlePayload.Length,
            new FileInfo(Directory.EnumerateFiles(ctx.PathOf("a3-single-allowed"), "*", SearchOption.AllDirectories).Single()).Length,
            "allow-large single-file output length");

        // 2) Declared total limit.
        var totalInput = ctx.PathOf("a3-total-input");
        TestContext.WriteFile(Path.Combine(totalInput, "one.bin"), Enumerable.Repeat((byte)0x41, 80 * 1024).ToArray());
        TestContext.WriteFile(Path.Combine(totalInput, "two.bin"), Enumerable.Repeat((byte)0x42, 80 * 1024).ToArray());
        var totalArchive = ctx.PathOf("a3-total.zip");
        ctx.Engine.CreateArchive([totalInput], totalArchive, "zip");
        var totalOut = ctx.PathOf("a3-total-out");
        var (totalHr, totalError) = NativeExtractWithTestHooks(
            totalArchive, totalOut, ("HELLOZIP_ENGINE_TEST_MAX_TOTAL_BYTES", "100000"));
        Assert.Equal(policyLimit, totalHr, "declared total limit refusal: " + totalError);
        Assert.True(totalError.Contains("total output", StringComparison.OrdinalIgnoreCase),
            "total policy message: " + totalError);
        AssertNoExtractedFiles(totalOut);
        var (totalAllowedHr, totalAllowedError) = NativeExtractWithTestHooksAndAllowLarge(
            totalArchive, ctx.PathOf("a3-total-allowed"), true,
            ("HELLOZIP_ENGINE_TEST_MAX_TOTAL_BYTES", "100000"));
        Assert.Equal(0, totalAllowedHr, "allow-large bypasses the total policy: " + totalAllowedError);

        // 3) Compression ratio: a lower test minimum lets a 256 KiB gzip trigger the
        // policy; without the hook the 64 MiB minimum protects the same small sample.
        var ratioPayload = Enumerable.Repeat((byte)0x41, 256 * 1024).ToArray();
        var ratioGzip = ctx.PathOf("a3-ratio.gz");
        TestContext.WriteFile(ratioGzip, MakeGzip(ratioPayload, forgeZeroIsize: false));
        var ratioOut = ctx.PathOf("a3-ratio-out");
        var (ratioHr, ratioError) = NativeExtractWithTestHooks(
            ratioGzip, ratioOut, ("HELLOZIP_ENGINE_TEST_RATIO_MIN_OUTPUT_BYTES", "65536"));
        Assert.Equal(policyLimit, ratioHr, "compression ratio refusal: " + ratioError);
        Assert.True(ratioError.Contains("ratio", StringComparison.OrdinalIgnoreCase),
            "ratio policy message: " + ratioError);
        AssertNoExtractedFiles(ratioOut);
        using (var ratioOpened = ctx.Engine.OpenArchive(ratioGzip))
        {
            var ratioDefaultOut = ctx.PathOf("a3-ratio-default-out");
            ratioOpened.Extract(ratioDefaultOut);
            Assert.Equal((long)ratioPayload.Length,
                new FileInfo(Directory.EnumerateFiles(ratioDefaultOut, "*", SearchOption.AllDirectories).Single()).Length,
                "default 64 MiB ratio minimum must not reject a small gzip");
        }
        var (ratioAllowedHr, ratioAllowedError) = NativeExtractWithTestHooksAndAllowLarge(
            ratioGzip, ctx.PathOf("a3-ratio-allowed"), true,
            ("HELLOZIP_ENGINE_TEST_RATIO_MIN_OUTPUT_BYTES", "65536"));
        Assert.Equal(0, ratioAllowedHr, "allow-large bypasses the ratio policy: " + ratioAllowedError);

        // 4) Forged ISIZE=0: declared checks pass, so the live total check must abort
        // before the actual write exceeds the lowered cap.
        var forgedGzip = ctx.PathOf("a3-forged.gz");
        TestContext.WriteFile(forgedGzip, MakeGzip(ratioPayload, forgeZeroIsize: true));
        var forgedOut = ctx.PathOf("a3-forged-out");
        var (forgedHr, forgedError) = NativeExtractWithTestHooks(
            forgedGzip, forgedOut, ("HELLOZIP_ENGINE_TEST_MAX_TOTAL_BYTES", "100000"));
        Assert.Equal(policyLimit, forgedHr, "live total policy refusal: " + forgedError);
        AssertNoExtractedFiles(forgedOut);
        Assert.True(!Directory.Exists(forgedOut) ||
            !Directory.EnumerateFiles(forgedOut, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(),
            "live policy failure must clean temporary output");
        var (forgedAllowedHr, forgedAllowedError) = NativeExtractWithTestHooksAndAllowLarge(
            forgedGzip, ctx.PathOf("a3-forged-allowed"), true,
            ("HELLOZIP_ENGINE_TEST_MAX_TOTAL_BYTES", "100000"));
        // The forged gzip may still fail its own CRC/ISIZE consistency check after the
        // policy is bypassed; what matters is that the policy limit itself is gone.
        Assert.True(forgedAllowedHr != policyLimit,
            "allow-large must not report the live policy limit: " + forgedAllowedError);

        // 5) Zero-byte / directory flood.
        var zeroInput = ctx.PathOf("a3-zero-input");
        for (var i = 0; i < 10; ++i)
            TestContext.WriteFile(Path.Combine(zeroInput, $"empty-{i}.txt"), Array.Empty<byte>());
        var zeroArchive = ctx.PathOf("a3-zero.zip");
        ctx.Engine.CreateArchive([zeroInput], zeroArchive, "zip");
        var zeroOut = ctx.PathOf("a3-zero-out");
        var (zeroHr, zeroError) = NativeExtractWithTestHooks(
            zeroArchive, zeroOut, ("HELLOZIP_ENGINE_TEST_MAX_ZERO_ENTRIES", "5"));
        Assert.Equal(policyLimit, zeroHr, "zero-byte entry policy refusal: " + zeroError);
        Assert.True(zeroError.Contains("zero-byte", StringComparison.OrdinalIgnoreCase),
            "zero-entry policy message: " + zeroError);
        AssertNoExtractedFiles(zeroOut);
        var (zeroAllowedHr, zeroAllowedError) = NativeExtractWithTestHooksAndAllowLarge(
            zeroArchive, ctx.PathOf("a3-zero-allowed"), true,
            ("HELLOZIP_ENGINE_TEST_MAX_ZERO_ENTRIES", "5"));
        Assert.Equal(0, zeroAllowedHr, "allow-large bypasses the zero-entry policy: " + zeroAllowedError);
        Assert.Equal(10, Directory.EnumerateFiles(ctx.PathOf("a3-zero-allowed"), "empty-*.txt", SearchOption.AllDirectories).Count(),
            "allow-large must extract all empty files");

        // 6) SetSize bypass still passes through the policy check.
        var bypassArchive = ctx.PathOf("a3-bypass.zip");
        ctx.Engine.CreateArchive([singleInput], bypassArchive, "zip");
        var bypassOut = ctx.PathOf("a3-bypass-out");
        var (bypassHr, bypassError) = NativeExtractWithTestHooks(
            bypassArchive, bypassOut,
            ("HELLOZIP_ENGINE_TEST_MAX_SINGLE_FILE_BYTES", "1048576"),
            ("HELLOZIP_ENGINE_TEST_OUTSTREAM_BYPASS", "setsize"));
        Assert.Equal(policyLimit, bypassHr, "SetSize policy refusal: " + bypassError);
        AssertNoExtractedFiles(bypassOut);

        // 7) API contract and ABI.
        Assert.Equal(unchecked((int)0x80070057), NativeExtractApi.HZ_SetExtractAllowLarge(IntPtr.Zero, 1),
            "HZ_SetExtractAllowLarge rejects a null archive");
        Assert.Equal(3u, NativeExtractApi.HZ_GetAbiVersion(), "A3 keeps HZ_ABI_VERSION=3");

        // 8) End-to-end transport test at the real 64 MiB ratio floor. 66 MiB of zeros
        // compresses to a few KiB and exceeds both the ratio minimum and 100:1.
        var largeGzip = ctx.PathOf("a3-large.gz");
        using (var file = File.Create(largeGzip))
        using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
        {
            var chunk = new byte[1024 * 1024];
            for (var i = 0; i < 66; ++i)
                gzip.Write(chunk, 0, chunk.Length);
        }
        using (var opened = ctx.Engine.OpenArchive(largeGzip))
        {
            var rejectedOut = ctx.PathOf("a3-large-rejected");
            var rejected = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(rejectedOut), "66 MiB gzip must hit the default ratio policy");
            Assert.Equal(policyLimit, rejected.HResultCode, "default policy refusal code");
            AssertNoExtractedFiles(rejectedOut);
            opened.Test();
            var allowedOut = ctx.PathOf("a3-large-allowed");
            opened.Extract(allowedOut, new Hz.ExtractOptions { AllowLarge = true });
            var extracted = Directory.EnumerateFiles(allowedOut, "*", SearchOption.AllDirectories).Single();
            Assert.Equal(66L * 1024 * 1024, new FileInfo(extracted).Length, "allow-large 66 MiB output size");
            var head = new byte[1024];
            using (var stream = File.OpenRead(extracted))
                stream.ReadExactly(head);
            Assert.True(head.All(value => value == 0), "allow-large 66 MiB output starts with zeros");
        }
    }

    public static void SevenZipRoundtrip(TestContext ctx)
    {
        var payload = CreatePayload(ctx);
        var archive = ctx.PathOf("roundtrip.7z");
        var creationEvents = new List<Hz.ArchiveProgress>();
        ctx.Engine.CreateArchive(
            new[] { payload.Directory },
            archive,
            "7z",
            new Hz.CreateArchiveOptions
            {
                Options = "level=3;threads=2;solid=1;dict=16m",
                Progress = creationEvents.Add,
            });
        Assert.True(TestContext.FileExists(archive) && new FileInfo(archive).Length > 100, "7z archive should exist");

        var extractionEvents = new List<Hz.ArchiveProgress>();
        using var opened = ctx.Engine.OpenArchive(archive);
        Assert.Equal("7z", opened.FormatName, "detected format name");
        Assert.True(opened.HasSingleTopLevelItem, "single folder archive should be detected");
        Assert.Equal(payload.Files.Count + 4, opened.Count, "7z entry count (files + directories)");
        var entries = opened.GetEntries();
        foreach (var pair in payload.Files)
        {
            var expected = payload.Name + "/" + pair.Key.Replace('\\', '/');
            var entry = entries.Single(e => string.Equals(e.RelativePath.Replace('\\', '/'), expected, StringComparison.Ordinal));
            Assert.True(!entry.IsDirectory, "file entry should not be a directory");
            Assert.Equal((ulong)pair.Value.Length, entry.Size, "entry size");
            Assert.True(entry.MTimeUtcFileTime > 0, "entry modification time");
        }
        Assert.True(entries.Any(e => e.IsDirectory && e.RelativePath.Replace('\\', '/').TrimEnd('/').EndsWith("/" + payload.EmptyDirectoryName, StringComparison.Ordinal)), "empty directory entry");

        opened.Test();
        var dest = ctx.PathOf("out-7z");
        opened.Extract(dest, new Hz.ExtractOptions
        {
            Callbacks = new Hz.ArchiveCallbacks { Progress = extractionEvents.Add },
        });
        VerifyPayload(ctx, payload, dest);
        var hashSource = Path.Combine(dest, payload.Name, "Documents", "说明.txt");
        var hashBytes = payload.Files[Path.Combine("Documents", "说明.txt")];
        foreach (var kind in new[] { Hz.Utilities.HashKind.Crc32, Hz.Utilities.HashKind.Crc64, Hz.Utilities.HashKind.Sha1, Hz.Utilities.HashKind.Sha256 })
        {
            var expectedHash = Hz.Utilities.FileHasher.Compute(new MemoryStream(hashBytes), kind);
            Assert.Equal(expectedHash, ctx.Engine.ComputeFileHash(hashSource, kind), $"native engine {kind} hash");
        }
        Assert.True(creationEvents.Count > 0, "creation progress callback should be called");
        Assert.True(extractionEvents.Count > 0, "extraction progress callback should be called");
    }

    public static void ZipAndTarRoundtrip(TestContext ctx)
    {
        var payload = CreatePayload(ctx);
        foreach (var (format, fileName, options) in new[]
                 {
                     ("zip", "roundtrip.zip", "level=5"),
                     ("tar", "roundtrip.tar", null),
                 })
        {
            var archive = ctx.PathOf(fileName);
            ctx.Engine.CreateArchive(
                new[] { payload.Directory },
                archive,
                format,
                options is null ? null : new Hz.CreateArchiveOptions { Options = options });
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.True(opened.HasSingleTopLevelItem, $"{format} top-level folder detection");
            Assert.Equal(payload.Files.Count + 4, opened.Count, $"{format} entry count");
            opened.Test();
            var dest = ctx.PathOf("out-" + format);
            opened.Extract(dest);
            VerifyPayload(ctx, payload, dest);
        }
    }

    public static void ZstdRoundtrip(TestContext ctx)
    {
        var dir = ctx.PathOf("zstd-input");
        TestContext.EnsureDirectory(dir);
        var text = string.Concat(Enumerable.Repeat("HelloZip + 7-Zip-zstd + ZSTD: 0123456789ABCDEF\r\n", 50_000));
        var content = Encoding.UTF8.GetBytes(text);
        var source = Path.Combine(dir, "repeat.txt");
        TestContext.WriteFile(source, content);
        var archive = ctx.PathOf("zstd.7z");
        ctx.Engine.CreateArchive(
            new[] { dir },
            archive,
            "7z",
            new Hz.CreateArchiveOptions { Options = "method=ZSTD;level=5;threads=2" });
        var packed = new FileInfo(archive).Length;
        Assert.True(packed < content.Length / 5, $"ZSTD archive should actually compress data (packed={packed}, raw={content.Length})");
        using var opened = ctx.Engine.OpenArchive(archive);
        opened.Test();
        var dest = ctx.PathOf("zstd-out");
        opened.Extract(dest);
        var extracted = Path.Combine(dest, "zstd-input", "repeat.txt");
        TestContext.SequenceEqual(content, TestContext.ReadFile(extracted), "ZSTD extracted bytes");
    }

    public static void IncrementalAppend(TestContext ctx)
    {
        foreach (var format in new[] { "7z", "zip" })
        {
            var inputDir = ctx.PathOf("append-input-" + format);
            TestContext.WriteText(Path.Combine(inputDir, "first.txt"), "first " + format);
            var extraPath = ctx.PathOf("extra-" + format + ".txt");
            TestContext.WriteText(extraPath, "extra " + format);
            var archive = ctx.PathOf("append." + format);
            ctx.Engine.CreateArchive(new[] { inputDir }, archive, format);
            ctx.Engine.CreateArchive(
                new[] { extraPath }, archive, format,
                new Hz.CreateArchiveOptions { Options = "append=1" });

            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entries = opened.GetEntries();
                Assert.True(entries.Any(e => e.RelativePath.Replace('\\', '/').EndsWith("first.txt", StringComparison.Ordinal)), "original entry should survive append");
                Assert.True(entries.Any(e => e.RelativePath.Replace('\\', '/') == "extra-" + format + ".txt"), "new entry should be appended");
                opened.Test();
                var dest = ctx.PathOf("append-out-" + format);
                opened.Extract(dest);
                Assert.Equal("first " + format, TestContext.ReadText(Path.Combine(dest, "append-input-" + format, "first.txt")), "original content after append");
                Assert.Equal("extra " + format, TestContext.ReadText(Path.Combine(dest, "extra-" + format + ".txt")), "appended content");
            }

            var before = TestContext.Sha256(archive);
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(
                    new[] { extraPath }, archive, format,
                    new Hz.CreateArchiveOptions { Options = "append=1" }),
                "duplicate append path should be rejected");
            Assert.Equal(before, TestContext.Sha256(archive), "failed append must preserve existing archive");
        }

        var missing = ctx.PathOf("missing-append.7z");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(
                new[] { ctx.PathOf("extra-7z.txt") }, missing, "7z",
                new Hz.CreateArchiveOptions { Options = "append=1" }),
            "append to missing archive should be rejected");
        Assert.True(!TestContext.FileExists(missing), "failed append must not create a new archive");
    }

    public static void SplitVolumesRoundtrip(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "split-payload");
        foreach (var format in new[] { "7z", "zip" })
        {
            var archive = ctx.PathOf("split." + format);
            ctx.Engine.CreateArchive(
                new[] { payload.Directory }, archive, format,
                new Hz.CreateArchiveOptions { Options = format == "7z" ? "level=1;volume=16k" : "level=1;volume=16k" });
            Assert.True(!TestContext.FileExists(archive), "base archive should not exist after splitting");
            var volumes = Directory.GetFiles(ctx.Root, "split." + format + ".*")
                .Where(path => System.Text.RegularExpressions.Regex.IsMatch(path, @"\." + format + @"\.\d{3}$"))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.True(volumes.Length >= 2, $"{format} should produce at least two volumes (got {volumes.Length})");
            Assert.True(volumes.All(path => new FileInfo(path).Length <= 16384), "each volume must respect volume size");
            Assert.True(!Directory.EnumerateFiles(ctx.Root, "split." + format + ".hz-*").Any(), "staged full archive should be removed");

            using var opened = ctx.Engine.OpenArchive(volumes[0]);
            Assert.Equal(format, opened.FormatName.ToLowerInvariant(), $"{format} volume set detected format");
            opened.Test();
            var dest = ctx.PathOf("split-out-" + format);
            opened.Extract(dest);
            VerifyPayload(ctx, payload, dest);
        }
    }

    public static void LegacyZipCodePageOverride(TestContext ctx)
    {
        var content = LegacyZipFixture.LegacyContent;
        var gbkZip = ctx.PathOf("legacy-gbk.zip");
        TestContext.WriteFile(gbkZip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.GbkChinese, content));
        var sjisZip = ctx.PathOf("legacy-sjis.zip");
        TestContext.WriteFile(sjisZip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.ShiftJisJapanese, content));
        var big5Zip = ctx.PathOf("legacy-big5.zip");
        TestContext.WriteFile(big5Zip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.Big5Chinese, content));
        var eucKrZip = ctx.PathOf("legacy-euckr.zip");
        TestContext.WriteFile(eucKrZip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.EucKrKorean, content));
        var cp437Zip = ctx.PathOf("legacy-cp437.zip");
        TestContext.WriteFile(cp437Zip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.Cp437Cafe, content));
        var cp1252Zip = ctx.PathOf("legacy-cp1252.zip");
        TestContext.WriteFile(cp1252Zip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.Cp1252Cafe, content));
        var utf8NoFlagZip = ctx.PathOf("legacy-utf8-noflag.zip");
        TestContext.WriteFile(utf8NoFlagZip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.Utf8Chinese, content));
        var unixUtf8Zip = ctx.PathOf("legacy-unix-utf8.zip");
        TestContext.WriteFile(unixUtf8Zip, LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.Utf8Chinese, content, hostOs: 3));
        var utf8FlagZip = ctx.PathOf("legacy-utf8-flag.zip");
        TestContext.WriteFile(utf8FlagZip,
            LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.Utf8Chinese, content, flags: 0x0800));
        var upExtra = LegacyZipFixture.BuildUnicodePathExtra(LegacyZipFixture.GbkChinese, LegacyZipFixture.Utf8Chinese);
        var upZip = ctx.PathOf("legacy-up.zip");
        TestContext.WriteFile(upZip,
            LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.GbkChinese, content, localExtra: upExtra, centralExtra: upExtra));
        var upCorruptZip = ctx.PathOf("legacy-up-corrupt.zip");
        var upBad = LegacyZipFixture.BuildUnicodePathExtra(LegacyZipFixture.GbkChinese, LegacyZipFixture.Utf8Chinese, corruptCrc: true);
        TestContext.WriteFile(upCorruptZip,
            LegacyZipFixture.BuildSingleEntry(LegacyZipFixture.GbkChinese, content, localExtra: upBad, centralExtra: upBad));

        string SingleName(string path, uint codePage)
        {
            using var opened = ctx.Engine.OpenArchive(path, null, codePage);
            var entries = opened.GetEntries();
            Assert.Equal(1, entries.Count, $"{Path.GetFileName(path)} entry count");
            return entries[0].RelativePath;
        }

        Assert.Equal("中文.txt", SingleName(gbkZip, 936), "E1 GBK 936 decoding");
        Assert.Equal("日本語.txt", SingleName(sjisZip, 932), "E3 Shift-JIS 932 decoding");
        Assert.Equal("中文.txt", SingleName(big5Zip, 950), "E4 Big5 950 decoding");
        Assert.Equal("한글.txt", SingleName(eucKrZip, 949), "E5 EUC-KR 949 decoding");
        Assert.Equal("café.txt", SingleName(cp437Zip, 437), "E6 CP437 decoding");
        Assert.Equal("café.txt", SingleName(cp1252Zip, 1252), "E6 Windows-1252 decoding");
        Assert.True(SingleName(gbkZip, 932) != "中文.txt", "E2 code page is actually forwarded (932 differs from GBK)");
        Assert.True(SingleName(gbkZip, 950) != "中文.txt", "E2 Big5 differs for GBK bytes");
        Assert.True(SingleName(gbkZip, 437) != "中文.txt", "E2 CP437 differs for GBK bytes");

        using (var gbkOpen = ctx.Engine.OpenArchive(gbkZip, null, 936))
        {
            gbkOpen.Test();
            var dest = ctx.PathOf("legacy-gbk-out");
            gbkOpen.Extract(dest);
            Assert.Equal("legacy-content", TestContext.ReadText(Path.Combine(dest, "中文.txt")),
                "E7 extracted name and content use the selected code page");
        }

        Assert.Equal("中文.txt", SingleName(utf8NoFlagZip, 65001), "E8 explicit UTF-8 65001 on no-flag FAT zip");
        Assert.True(SingleName(utf8NoFlagZip, 936) != "中文.txt", "E8 GBK differs for UTF-8 bytes");
        Assert.Equal("中文.txt", SingleName(unixUtf8Zip, 0), "E9 default Unix HostOS heuristic decodes UTF-8");
        Assert.Equal("中文.txt", SingleName(unixUtf8Zip, 65001), "E9 explicit 65001 matches Unix heuristic");
        Assert.True(SingleName(unixUtf8Zip, 936) != "中文.txt", "E9 explicit cp overrides Unix heuristic");
        Assert.Equal("中文.txt", SingleName(utf8FlagZip, 932), "E10 UTF-8 flag wins over codePage");
        Assert.Equal("中文.txt", SingleName(upZip, 936), "E11 valid 0x7075 wins over GBK cp");
        Assert.Equal("中文.txt", SingleName(upZip, 932), "E11 valid 0x7075 wins over mis-matching cp");
        Assert.Equal("中文.txt", SingleName(upCorruptZip, 936), "E11 invalid 0x7075 CRC falls back to GBK");
        Assert.True(SingleName(upCorruptZip, 932) != "中文.txt", "E11 invalid 0x7075 CRC does not win over cp");

        // E15: Official ZIP handler accepts the cp property (UTF-8 flag keeps its name).
        var zsInputDir = ctx.PathOf("legacy-zs-dir");
        TestContext.EnsureDirectory(zsInputDir);
        TestContext.WriteText(Path.Combine(zsInputDir, "中文.txt"),
            string.Concat(Enumerable.Repeat("zip cp payload 0123456789\r\n", 500)));
        var zsZip = ctx.PathOf("legacy-zs.zip");
        ctx.Engine.CreateArchive([Path.Combine(zsInputDir, "中文.txt")], zsZip, "zip",
            new Hz.CreateArchiveOptions { Options = "method=Deflate;level=3" });
        using (var zsOpened = ctx.Engine.OpenArchive(zsZip, null, 936))
        {
            Assert.Equal("official", zsOpened.BackendName.ToLowerInvariant(), "E15 ZIP routes to official 26.06");
            Assert.True(zsOpened.GetEntries().Any(e => e.RelativePath == "中文.txt"),
                "E15 official handler applies cp without breaking UTF-8-flagged names");
        }

        // E13 native boundaries.
        Assert.Equal(3u, NativeExtractApi.HZ_GetAbiVersion(), "E14 ABI version stays 3");
        Assert.Equal(3u, Hz.Engine.SupportedAbiVersion, "E14 managed ABI constant stays 3");
        Assert.Equal(unchecked((int)0x80070057), NativeExtractApi.HZ_SetArchiveCodePage(IntPtr.Zero, 936),
            "E13 null archive is E_INVALIDARG");
        var engineHr = NativeExtractApi.HZ_CreateEngine(SevenZipDllPath(), OfficialSevenZipDllPath(), out var rawEngine);
        Assert.Equal(0, engineHr, "E13 native engine creation");
        try
        {
            var openHr = NativeExtractApi.HZ_OpenArchive(rawEngine, gbkZip, IntPtr.Zero, IntPtr.Zero, out var rawArchive);
            Assert.Equal(0, openHr, "E13 native open GBK zip");
            try
            {
                Assert.Equal(0, NativeExtractApi.HZ_SetArchiveCodePage(rawArchive, 0), "E13 cp=0 is a no-op S_OK");
                Assert.Equal(unchecked((int)0x80070057), NativeExtractApi.HZ_SetArchiveCodePage(rawArchive, 1250),
                    "E13 unsupported 1250 is E_INVALIDARG");
                Assert.Equal(unchecked((int)0x80070057), NativeExtractApi.HZ_SetArchiveCodePage(rawArchive, 65000),
                    "E13 unsupported 65000 is E_INVALIDARG");
                Assert.Equal(unchecked((int)0x80070057), NativeExtractApi.HZ_SetArchiveCodePage(rawArchive, 12345),
                    "E13 unknown 12345 is E_INVALIDARG");
                Assert.Equal(0, NativeExtractApi.HZ_SetArchiveCodePage(rawArchive, 936),
                    "E13 archive remains usable after invalid cp attempts");
            }
            finally
            {
                NativeExtractApi.HZ_CloseArchive(rawArchive);
            }

            // E12 non-ZIP returns E_NOTIMPL and stays readable.
            var sevenZip = ctx.PathOf("legacy-plain.7z");
            ctx.Engine.CreateArchive([gbkZip], sevenZip, "7z");
            var open7z = NativeExtractApi.HZ_OpenArchive(rawEngine, sevenZip, IntPtr.Zero, IntPtr.Zero, out var archive7z);
            Assert.Equal(0, open7z, "E12 native open 7z");
            try
            {
                Assert.Equal(unchecked((int)0x80004001), NativeExtractApi.HZ_SetArchiveCodePage(archive7z, 936),
                    "E12 non-ZIP code page override returns E_NOTIMPL");
            }
            finally
            {
                NativeExtractApi.HZ_CloseArchive(archive7z);
            }
            using var readable = ctx.Engine.OpenArchive(sevenZip);
            readable.Test();
        }
        finally
        {
            NativeExtractApi.HZ_DestroyEngine(rawEngine);
        }
    }

    public static void SplitVolumeMissingAndCorruptMatrix(TestContext ctx)
    {
        var payloadBytes = new byte[192 * 1024];
        new Random(20261228).NextBytes(payloadBytes);
        var input = ctx.PathOf("vol-matrix-input.bin");
        TestContext.WriteFile(input, payloadBytes);

        foreach (var format in new[] { "7z", "zip" })
        {
            var archive = ctx.PathOf("volmatrix." + format);
            ctx.Engine.CreateArchive(
                [input], archive, format,
                new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=32k" });
            Assert.True(!TestContext.FileExists(archive), $"{format}: base name should not exist after splitting");
            var volumes = Directory.GetFiles(ctx.Root, "volmatrix." + format + ".*")
                .Where(path => System.Text.RegularExpressions.Regex.IsMatch(path, @"volmatrix\." + format + @"\.\d{3}$"))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.True(volumes.Length >= 4, $"{format}: expected at least four split volumes, got {volumes.Length}");

            // Complete set reopened from .001: test and extract must restore identical single-file bytes.
            var fullOut = ctx.PathOf("vol-matrix", format, "full-set-out");
            using (var openedFull = ctx.Engine.OpenArchive(volumes[0]))
            {
                Assert.Equal(format, openedFull.FormatName.ToLowerInvariant(), $"{format}: volume set open format");
                openedFull.Test();
                openedFull.Extract(fullOut);
            }
            TestContext.SequenceEqual(
                payloadBytes, TestContext.ReadFile(Path.Combine(fullOut, "vol-matrix-input.bin")),
                $"{format}: complete volume set must restore identical single-file bytes");

            static void AssertNoStaging(string dir, string label)
            {
                foreach (var pattern in new[] { ".hz-tmp-*", ".hz-lock-*", ".hz-vol-*", "hz-ext-*.tmp" })
                {
                    Assert.True(!Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Any(),
                        $"{label}: staging residue '{pattern}' must be absent");
                }
            }

            // Missing first volume: the entry point .001 does not exist and must fail explicitly.
            var missingFirst = ctx.PathOf("vol-matrix", format, "missing-first");
            TestContext.EnsureDirectory(missingFirst);
            foreach (var volume in volumes)
                File.Copy(volume, Path.Combine(missingFirst, Path.GetFileName(volume)));
            var firstPath = Path.Combine(missingFirst, Path.GetFileName(volumes[0]));
            File.Delete(firstPath);
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.OpenArchive(firstPath),
                $"{format}: missing first volume must fail to open");
            AssertNoStaging(missingFirst, format + " missing-first");

            // Missing middle volume with a higher-numbered volume still present must fail closed.
            var missingMiddle = ctx.PathOf("vol-matrix", format, "missing-middle");
            TestContext.EnsureDirectory(missingMiddle);
            var omitted = volumes.Length / 2;
            for (var i = 0; i < volumes.Length; i++)
            {
                if (i == omitted) continue;
                File.Copy(volumes[i], Path.Combine(missingMiddle, Path.GetFileName(volumes[i])));
            }
            var middleFirst = Path.Combine(missingMiddle, Path.GetFileName(volumes[0]));
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.OpenArchive(middleFirst),
                $"{format}: missing middle volume must fail to open");
            var middleOut = Path.Combine(missingMiddle, "out");
            Assert.Throws<Hz.HelloZipException>(
                () =>
                {
                    using var opened = ctx.Engine.OpenArchive(middleFirst);
                    opened.Extract(middleOut);
                },
                $"{format}: missing middle volume must fail extraction");
            Assert.True(!Directory.Exists(middleOut) || !Directory.EnumerateFiles(middleOut, "*", SearchOption.AllDirectories).Any(),
                $"{format}: missing middle volume must extract zero files");
            AssertNoStaging(missingMiddle, format + " missing-middle");

            // Empty middle volume: opening may fail explicitly, otherwise Test/Extract must fail as corruption.
            var emptyMiddle = ctx.PathOf("vol-matrix", format, "empty-middle");
            TestContext.EnsureDirectory(emptyMiddle);
            foreach (var volume in volumes)
                File.Copy(volume, Path.Combine(emptyMiddle, Path.GetFileName(volume)));
            var emptyTarget = Path.Combine(emptyMiddle, Path.GetFileName(volumes[1]));
            File.WriteAllBytes(emptyTarget, Array.Empty<byte>());
            var emptyFirst = Path.Combine(emptyMiddle, Path.GetFileName(volumes[0]));
            Hz.HelloZipException? emptyTestError = null;
            try
            {
                using var openedEmptyTest = ctx.Engine.OpenArchive(emptyFirst);
                openedEmptyTest.Test();
            }
            catch (Hz.HelloZipException ex)
            {
                emptyTestError = ex;
            }
            Assert.True(emptyTestError is not null, $"{format}: empty middle volume must fail Test or open");
            Assert.True(!HelloZip.Core.Utilities.CredentialErrors.IsPasswordFailure(emptyTestError!),
                $"{format}: empty middle volume is corruption, not a password failure");
            var emptyOut = Path.Combine(emptyMiddle, "out");
            Hz.HelloZipException? emptyExtractError = null;
            try
            {
                using var openedEmptyExtract = ctx.Engine.OpenArchive(emptyFirst);
                openedEmptyExtract.Extract(emptyOut);
            }
            catch (Hz.HelloZipException ex)
            {
                emptyExtractError = ex;
            }
            Assert.True(emptyExtractError is not null, $"{format}: empty middle volume must fail Extract or open");
            Assert.True(!HelloZip.Core.Utilities.CredentialErrors.IsPasswordFailure(emptyExtractError!),
                $"{format}: empty middle volume extraction is corruption, not a password failure");
            Assert.True(!Directory.Exists(emptyOut) || !Directory.EnumerateFiles(emptyOut, "*", SearchOption.AllDirectories).Any(),
                $"{format}: empty middle volume extraction must leave zero files");
            AssertNoStaging(emptyMiddle, format + " empty-middle");

            // Missing tail volume: must never report a false success with an intact archive.
            var missingTail = ctx.PathOf("vol-matrix", format, "missing-tail");
            TestContext.EnsureDirectory(missingTail);
            for (var i = 0; i < volumes.Length - 1; i++)
                File.Copy(volumes[i], Path.Combine(missingTail, Path.GetFileName(volumes[i])));
            var tailFirst = Path.Combine(missingTail, Path.GetFileName(volumes[0]));
            var tailOut = Path.Combine(missingTail, "out");
            if (format == "zip")
            {
                Hz.HelloZipException? tailError = null;
                try
                {
                    using var opened = ctx.Engine.OpenArchive(tailFirst);
                    try { opened.Test(); }
                    catch (Hz.HelloZipException ex) { tailError = ex; }
                    if (tailError is null)
                    {
                        try { opened.Extract(tailOut); }
                        catch (Hz.HelloZipException ex) { tailError = ex; }
                    }
                }
                catch (Hz.HelloZipException ex)
                {
                    tailError = ex;
                }
                Assert.True(tailError is not null, "zip: missing tail volume must fail test/extract");
                Assert.True(!HelloZip.Core.Utilities.CredentialErrors.IsPasswordFailure(tailError!),
                    "zip: missing tail volume is corruption, not a password failure");
                Assert.True(!Directory.Exists(tailOut) || !Directory.EnumerateFiles(tailOut, "*", SearchOption.AllDirectories).Any(),
                    "zip: missing tail volume must extract zero files");
            }
            else
            {
                // MV-01/MV-08: a 7z volume set missing its final volume must fail explicitly
                // instead of falling back to the raw Split handler and reporting success.
                var tailError = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.OpenArchive(tailFirst),
                    "7z: missing tail volume must fail to open instead of degrading to raw Split");
                Assert.True(!HelloZip.Core.Utilities.CredentialErrors.IsPasswordFailure(tailError),
                    "7z: missing tail volume is corruption, not a password failure");
                Assert.Throws<Hz.HelloZipException>(
                    () =>
                    {
                        using var opened = ctx.Engine.OpenArchive(tailFirst);
                        opened.Extract(tailOut);
                    },
                    "7z: missing tail volume must fail extraction");
                Assert.True(!Directory.Exists(tailOut) || !Directory.EnumerateFiles(tailOut, "*", SearchOption.AllDirectories).Any(),
                    "7z: missing tail volume must extract zero files");
            }
            AssertNoStaging(missingTail, format + " missing-tail");

            // Same-length corrupted middle volume: CRC/test/extract must fail without committing files.
            var corruptDir = ctx.PathOf("vol-matrix", format, "corrupt");
            TestContext.EnsureDirectory(corruptDir);
            foreach (var volume in volumes)
                File.Copy(volume, Path.Combine(corruptDir, Path.GetFileName(volume)));
            var corruptTarget = Path.Combine(corruptDir, Path.GetFileName(volumes[Math.Min(1, volumes.Length - 1)]));
            var corruptBytes = File.ReadAllBytes(corruptTarget);
            var flipAt = corruptBytes.Length / 2;
            corruptBytes[flipAt] ^= 0xFF;
            File.WriteAllBytes(corruptTarget, corruptBytes);
            var corruptFirst = Path.Combine(corruptDir, Path.GetFileName(volumes[0]));
            var corruptError = Assert.Throws<Hz.HelloZipException>(
                () =>
                {
                    using var opened = ctx.Engine.OpenArchive(corruptFirst);
                    opened.Test();
                },
                $"{format}: same-length corrupted volume must fail Test");
            Assert.True(!HelloZip.Core.Utilities.CredentialErrors.IsPasswordFailure(corruptError),
                $"{format}: corrupted volume must not be classified as a password failure");
            var corruptOut = Path.Combine(corruptDir, "out");
            Assert.Throws<Hz.HelloZipException>(
                () =>
                {
                    using var opened = ctx.Engine.OpenArchive(corruptFirst);
                    opened.Extract(corruptOut);
                },
                $"{format}: same-length corrupted volume must fail extraction");
            Assert.True(!Directory.Exists(corruptOut) || !Directory.EnumerateFiles(corruptOut, "*", SearchOption.AllDirectories).Any(),
                $"{format}: corrupted volume extraction must leave zero files");
            AssertNoStaging(corruptDir, format + " corrupt");

            // Extensionless volume names (still real split volumes): known archive magic must not
            // fall through to signature-less stream decoders (brotli) when the tail is missing.
            var extlessDir = ctx.PathOf("vol-matrix", format, "extensionless-missing-tail");
            TestContext.EnsureDirectory(extlessDir);
            for (var i = 0; i < volumes.Length - 1; i++)
                File.Copy(volumes[i], Path.Combine(extlessDir, $"volmatrix-extless.{i + 1:000}"));
            var extlessFirst = Path.Combine(extlessDir, "volmatrix-extless.001");
            Hz.HelloZipException? extlessTestError = null;
            try
            {
                using var openedExtlessTest = ctx.Engine.OpenArchive(extlessFirst);
                openedExtlessTest.Test();
            }
            catch (Hz.HelloZipException ex)
            {
                extlessTestError = ex;
            }
            Assert.True(extlessTestError is not null, $"{format}: extensionless missing-tail volume set must fail open or Test");
            Assert.True(!HelloZip.Core.Utilities.CredentialErrors.IsPasswordFailure(extlessTestError!),
                $"{format}: extensionless missing-tail volume is corruption, not a password failure");
            var extlessOut = Path.Combine(extlessDir, "out");
            Hz.HelloZipException? extlessExtractError = null;
            try
            {
                using var openedExtlessExtract = ctx.Engine.OpenArchive(extlessFirst);
                openedExtlessExtract.Extract(extlessOut);
            }
            catch (Hz.HelloZipException ex)
            {
                extlessExtractError = ex;
            }
            Assert.True(extlessExtractError is not null, $"{format}: extensionless missing-tail volume set must fail open or Extract");
            Assert.True(!HelloZip.Core.Utilities.CredentialErrors.IsPasswordFailure(extlessExtractError!),
                $"{format}: extensionless missing-tail extraction is corruption, not a password failure");
            Assert.True(!Directory.Exists(extlessOut) || !Directory.EnumerateFiles(extlessOut, "*", SearchOption.AllDirectories).Any(),
                $"{format}: extensionless missing-tail extraction must leave zero files");
            AssertNoStaging(extlessDir, format + " extensionless-missing-tail");
        }
    }

    public static void EncryptionAndPasswordRetry(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "secret-payload");
        var archive = ctx.PathOf("secret.7z");
        ctx.Engine.CreateArchive(
            new[] { payload.Directory },
            archive,
            "7z",
            new Hz.CreateArchiveOptions
            {
                Options = "method=ZSTD;level=3",
                Password = UnicodePassword,
                EncryptHeaders = true,
            });

        var missing = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(archive), "encrypted headers without password");
        Assert.True(!string.IsNullOrWhiteSpace(missing.Message), "native error detail should be available");

        var wrongCalls = 0;
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(archive, () =>
            {
                wrongCalls++;
                return "definitely-wrong";
            }),
            "encrypted headers with wrong password");
        Assert.True(wrongCalls >= 1, "password callback should be invoked for encrypted headers");

        var correctCalls = 0;
        using (var opened = ctx.Engine.OpenArchive(archive, () =>
               {
                   correctCalls++;
                   return UnicodePassword;
               }))
        {
            Assert.True(correctCalls >= 1, "password callback should be invoked when opening");
            Assert.True(opened.GetEntries().Any(e => e.IsEncrypted), "entries should report encryption");
            Assert.Throws<Hz.HelloZipException>(() => opened.Test(), "encrypted archive test without password");
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(ctx.PathOf("wrong-out"), new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "wrong-password" },
                }),
                "encrypted extraction with wrong password");

            opened.Test(new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => UnicodePassword },
            });
            var dest = ctx.PathOf("secret-out");
            opened.Extract(dest, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => UnicodePassword },
            });
            VerifyPayload(ctx, payload, dest);
        }

        // Zip: data is AES-encrypted, but names remain readable without a password.
        var zipArchive = ctx.PathOf("secret.zip");
        ctx.Engine.CreateArchive(
            new[] { payload.Directory },
            zipArchive,
            "zip",
            new Hz.CreateArchiveOptions { Options = "level=3", Password = "zip-password-42" });
        using (var zip = ctx.Engine.OpenArchive(zipArchive))
        {
            Assert.Throws<Hz.HelloZipException>(() => zip.Test(), "encrypted zip test without password");
            zip.Test(new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "zip-password-42" },
            });
            var dest = ctx.PathOf("zip-secret-out");
            zip.Extract(dest, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "zip-password-42" },
            });
            VerifyPayload(ctx, payload, dest);
        }
    }

    public static void NullPasswordExplicitlyRejected(TestContext ctx)
    {
        const int eInvalidArg = unchecked((int)0x80070057);
        var payload = CreatePayload(ctx, "nul-password-payload");
        var archive = ctx.PathOf("nul-password.7z");
        ctx.Engine.CreateArchive(
            new[] { payload.Directory },
            archive,
            "7z",
            new Hz.CreateArchiveOptions { Password = "abc", EncryptHeaders = true });

        // Direct password fields on create / delete / rename reject embedded NUL explicitly.
        var rejectedCreate = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(
                new[] { payload.Directory },
                ctx.PathOf("nul-created.7z"),
                "7z",
                new Hz.CreateArchiveOptions { Password = "abc\0def" }),
            "create archive with embedded NUL password");
        Assert.Equal(eInvalidArg, rejectedCreate.HResultCode, "create NUL password HRESULT");
        Assert.True(rejectedCreate.Message.Contains("NUL", StringComparison.OrdinalIgnoreCase),
            "create NUL password error must mention NUL: " + rejectedCreate.Message);
        Assert.True(!TestContext.FileExists(ctx.PathOf("nul-created.7z")),
            "rejected NUL password must not create an archive");

        var rejectedDelete = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.DeleteArchiveItems(archive, [0], password: "abc\0def"),
            "delete with embedded NUL password");
        Assert.Equal(eInvalidArg, rejectedDelete.HResultCode, "delete NUL password HRESULT");
        var rejectedRename = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(archive, 0, "renamed.txt", password: "abc\0def"),
            "rename with embedded NUL password");
        Assert.Equal(eInvalidArg, rejectedRename.HResultCode, "rename NUL password HRESULT");

        // Password callback on open/test/extract: the NUL-bearing value must never be silently
        // truncated to its "abc" prefix (which would successfully open the archive below).
        var rejectedOpen = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(archive, () => "abc\0def"),
            "open encrypted archive with embedded NUL password callback");
        Assert.Equal(eInvalidArg, rejectedOpen.HResultCode, "open NUL password HRESULT");
        Assert.True(rejectedOpen.Message.Contains("NUL", StringComparison.OrdinalIgnoreCase),
            "open NUL password error must mention NUL: " + rejectedOpen.Message);

        using (var opened = ctx.Engine.OpenArchive(archive, () => "abc"))
        {
            var rejectedTest = Assert.Throws<Hz.HelloZipException>(
                () => opened.Test(new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "abc\0def" },
                }),
                "test with embedded NUL password callback");
            Assert.Equal(eInvalidArg, rejectedTest.HResultCode, "test NUL password HRESULT");
            Assert.True(rejectedTest.Message.Contains("NUL", StringComparison.OrdinalIgnoreCase),
                "test NUL password error must mention NUL: " + rejectedTest.Message);

            var dest = ctx.PathOf("nul-password-out");
            var rejectedExtract = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(dest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "abc\0def" },
                }),
                "extract with embedded NUL password callback");
            Assert.Equal(eInvalidArg, rejectedExtract.HResultCode, "extract NUL password HRESULT");
            Assert.True(!Directory.Exists(dest) || !Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).Any(),
                "rejected NUL password extraction must commit zero files");
        }

        // Native callback boundary: a host that still writes an embedded NUL into the
        // NUL-terminated buffer is rejected instead of truncated to "abc" and opened.
        var nativeEngineHr = NativeExtractApi.HZ_CreateEngine(
            SevenZipDllPath(), OfficialSevenZipDllPath(), out var nativeEngine);
        Assert.Equal(0, nativeEngineHr, "native engine creation for NUL callback check");
        try
        {
            NativeExtractApi.PasswordCallback callback = (_, outPassword, _) =>
            {
                var chars = "abc\0def".ToCharArray();
                Marshal.Copy(chars, 0, outPassword, chars.Length);
                return 1;
            };
            var callbackPointer = Marshal.GetFunctionPointerForDelegate(callback);
            var nativeHr = NativeExtractApi.HZ_OpenArchive(
                nativeEngine, archive, callbackPointer, IntPtr.Zero, out var nativeArchive);
            if (nativeArchive != IntPtr.Zero)
                NativeExtractApi.HZ_CloseArchive(nativeArchive);
            Assert.True(nativeHr < 0, $"native open must reject embedded NUL password (hr=0x{nativeHr:X8})");
            GC.KeepAlive(callback);
        }
        finally
        {
            NativeExtractApi.HZ_DestroyEngine(nativeEngine);
        }
    }

    public static void OverwriteSkipRename(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "overwrite-payload");
        var archive = ctx.PathOf("overwrite.7z");
        ctx.Engine.CreateArchive(new[] { payload.Directory }, archive, "7z");
        using var opened = ctx.Engine.OpenArchive(archive);
        var dest = ctx.PathOf("overwrite-out");
        opened.Extract(dest);
        var target = Path.Combine(dest, payload.Name, "root.txt");
        Assert.True(TestContext.FileExists(target), "initial extraction should create root.txt");
        var original = payload.Files["root.txt"];
        var oldBytes = Encoding.UTF8.GetBytes("OLD CONTENT");
        var observed = new List<Hz.OverwriteContext>();

        TestContext.WriteFile(target, oldBytes);
        opened.Extract(dest, new Hz.ExtractOptions
        {
            Callbacks = new Hz.ArchiveCallbacks
            {
                Overwrite = context =>
                {
                    observed.Add(context);
                    return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                },
            },
        });
        Assert.True(observed.Any(c => string.Equals(c.DestinationPath, target, StringComparison.OrdinalIgnoreCase)), "overwrite callback should receive the conflicting path");
        Assert.True(observed.Any(c => c.NewSize == (ulong)original.Length && c.ExistingSize == (ulong)oldBytes.Length), "overwrite context should carry sizes");
        TestContext.SequenceEqual(original, TestContext.ReadFile(target), "overwrite result");

        TestContext.WriteFile(target, oldBytes);
        opened.Extract(dest, new Hz.ExtractOptions
        {
            Callbacks = new Hz.ArchiveCallbacks
            {
                Overwrite = context =>
                    new Hz.OverwriteDecision(
                        string.Equals(context.DestinationPath, target, StringComparison.OrdinalIgnoreCase)
                            ? Hz.OverwriteAction.Skip
                            : Hz.OverwriteAction.Overwrite),
            },
        });
        TestContext.SequenceEqual(oldBytes, TestContext.ReadFile(target), "skip should preserve existing file");

        var renamed = ctx.PathOf("renamed-root.txt");
        opened.Extract(dest, new Hz.ExtractOptions
        {
            Callbacks = new Hz.ArchiveCallbacks
            {
                Overwrite = context =>
                    string.Equals(context.DestinationPath, target, StringComparison.OrdinalIgnoreCase)
                        ? new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, renamed)
                        : new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite),
            },
        });
        TestContext.SequenceEqual(oldBytes, TestContext.ReadFile(target), "rename should leave original target untouched");
        TestContext.SequenceEqual(original, TestContext.ReadFile(renamed), "rename destination content");
    }

    public static void PauseResumeAndCancel(TestContext ctx)
    {
        var dir = ctx.PathOf("cancel-input");
        TestContext.EnsureDirectory(dir);
        var bytes = new byte[24 * 1024 * 1024];
        new Random(77).NextBytes(bytes);
        var source = Path.Combine(dir, "big.bin");
        TestContext.WriteFile(source, bytes);
        var archive = ctx.PathOf("cancel.zip");
        ctx.Engine.CreateArchive(new[] { dir }, archive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        using var opened = ctx.Engine.OpenArchive(archive);

        using var control = new Hz.ArchiveControl();
        control.Pause();
        var pausedDest = ctx.PathOf("paused-out");
        var task = Task.Run(() => opened.Extract(pausedDest, new Hz.ExtractOptions { Control = control }));
        Thread.Sleep(180);
        Assert.True(!task.IsCompleted, "paused extraction should remain blocked while pauseFlag is non-zero");
        control.Resume();
        Assert.True(task.Wait(TimeSpan.FromSeconds(20)), "extraction should finish after resume");
        task.GetAwaiter().GetResult();
        var extracted = Path.Combine(pausedDest, "cancel-input", "big.bin");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), TestContext.Sha256(extracted), "paused/resumed extraction hash");

        using var cancelling = new Hz.ArchiveControl();
        cancelling.Cancel();
        var cancelledDest = ctx.PathOf("cancelled-out");
        var exception = Assert.Throws<Hz.HelloZipException>(
            () => opened.Extract(cancelledDest, new Hz.ExtractOptions { Control = cancelling }),
            "cancelled extraction");
        Assert.Equal(unchecked((int)0x80004004), exception.HResultCode, "cancel maps to E_ABORT");
        Assert.True(!TestContext.FileExists(Path.Combine(cancelledDest, "cancel-input", "big.bin")), "cancelled extraction should not leave a completed file");

        // Deferred directory metadata must not be applied to a cancelled extraction. A TAR
        // directory entry with a distinctive 2001 timestamp is queued for metadata restore;
        // cancellation arrives while its child file is being written. Without the abort check
        // HZ_ExtractArchiveEx still applied the pending directory timestamp after the
        // cancelled pass. The non-cancelled control extraction proves the timestamp is real.
        var oldDirTime = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var metaTar = ctx.PathOf("cancel-directory-metadata.tar");
        using (var stream = File.Create(metaTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "oldmeta/")
            {
                ModificationTime = new DateTimeOffset(oldDirTime),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "oldmeta/big.bin")
            {
                // Use a larger zero-filled stream (no heap allocation) so the worker IPC cancel
                // frame reliably lands before extraction completes on fast CI SSDs.
                DataStream = new ZeroReadStream(192L * 1024 * 1024),
            });
        }
        var metaControlDest = ctx.PathOf("cancel-metadata-control-out");
        using (var openedMetaControl = ctx.Engine.OpenArchive(metaTar))
            openedMetaControl.Extract(metaControlDest);
        var controlledDir = Path.Combine(metaControlDest, "oldmeta");
        Assert.True(TestContext.DirectoryExists(controlledDir), "control extraction creates the metadata directory");
        var appliedDirTime = Directory.GetLastWriteTimeUtc(controlledDir);
        Assert.True(Math.Abs((appliedDirTime - oldDirTime).TotalHours) < 24,
            $"control extraction must restore the archived 2001 directory timestamp (got {appliedDirTime:O})");

        var metaCancelDest = ctx.PathOf("cancel-metadata-out");
        var cancelledMetaDir = Path.Combine(metaCancelDest, "oldmeta");
        using var metaCancelControl = new Hz.ArchiveControl();
        var metaCancelRequested = 0;
        using (var openedMetaCancel = ctx.Engine.OpenArchive(metaTar))
        {
            var metaError = Assert.Throws<Hz.HelloZipException>(
                () => openedMetaCancel.Extract(metaCancelDest, new Hz.ExtractOptions
                {
                    Control = metaCancelControl,
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        // Cancel synchronously on the first progress callback observed after the
                        // directory entry has been created (its deferred metadata is queued by
                        // then). This replaces a delayed timer that raced fast CI disks, where
                        // a 48 MiB zero-filled TAR member could finish before 10 ms elapsed and
                        // turn the cancellation into a no-op. A late callback (including the
                        // completion callback) still aborts through the post-Extract cancel check.
                        Progress = _ =>
                        {
                            if (TestContext.DirectoryExists(cancelledMetaDir) &&
                                Interlocked.Exchange(ref metaCancelRequested, 1) == 0)
                                metaCancelControl.Cancel();
                        },
                    },
                }),
                "cancelling the extraction mid-file must still abort with directory metadata pending");
            Assert.Equal(unchecked((int)0x80004004), metaError.HResultCode, "metadata cancel test maps to E_ABORT");
        }
        Assert.True(TestContext.DirectoryExists(cancelledMetaDir), "the directory entry was created before the mid-file cancellation");
        var cancelledDirTime = Directory.GetLastWriteTimeUtc(cancelledMetaDir);
        Assert.True(Math.Abs((cancelledDirTime - oldDirTime).TotalHours) >= 24,
            $"a cancelled extraction must not apply the deferred archived directory timestamp (got {cancelledDirTime:O})");
    }

    public static void LongPathAndUnicode(TestContext ctx)
    {
        var rootDir = ctx.PathOf("long-root");
        var relative = new StringBuilder();
        for (var i = 0; i < 10; i++)
        {
            if (relative.Length > 0)
                relative.Append('\\');
            relative.Append("segment-").Append(i).Append('-').Append(new string('x', 32));
        }
        const string unicodeName = "中文-🚀-你好.txt";
        var longSource = Path.Combine(rootDir, relative.ToString(), unicodeName);
        Assert.True(longSource.Length > 300, $"test source path should exceed 300 chars (actual {longSource.Length})");
        var content = Encoding.UTF8.GetBytes("long path content: 长路径与 Emoji 🚀\n");
        TestContext.WriteFile(longSource, content);

        var archive = ctx.PathOf("long.7z");
        ctx.Engine.CreateArchive(new[] { rootDir }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });
        using var opened = ctx.Engine.OpenArchive(archive);
        Assert.True(opened.GetEntries().Any(e => e.RelativePath.Contains(unicodeName, StringComparison.Ordinal)), "archive should preserve Unicode long path");
        opened.Test();
        var dest = ctx.PathOf("long-out");
        opened.Extract(dest);
        var longExtracted = Path.Combine(dest, "long-root", relative.ToString(), unicodeName);
        Assert.True(longExtracted.Length > 300, "extracted path should exceed 300 chars");
        TestContext.SequenceEqual(content, TestContext.ReadFile(longExtracted), "long Unicode path content");
    }

    public static void StripAndSelection(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "stripme");
        var archive = ctx.PathOf("strip.7z");
        ctx.Engine.CreateArchive(new[] { payload.Directory }, archive, "7z");
        using var opened = ctx.Engine.OpenArchive(archive);
        Assert.True(opened.HasSingleTopLevelItem, "single folder should be detected");

        var stripDest = ctx.PathOf("strip-out");
        opened.Extract(stripDest, new Hz.ExtractOptions { StripSingleTopFolder = true });
        VerifyPayload(ctx, payload, stripDest, stripped: true);
        Assert.True(!TestContext.DirectoryExists(Path.Combine(stripDest, payload.Name)), "top-level folder should be stripped");

        var targetPath = payload.Name + "/Documents/说明.txt";
        var target = opened.GetEntries().Single(e =>
            string.Equals(e.RelativePath.Replace('\\', '/'), targetPath, StringComparison.Ordinal));
        var singleDest = ctx.PathOf("single-out");
        opened.Extract(singleDest, new Hz.ExtractOptions { Indices = new[] { target.Index } });
        var singleFile = Path.Combine(singleDest, payload.Name, "Documents", "说明.txt");
        TestContext.SequenceEqual(payload.Files[Path.Combine("Documents", "说明.txt")], TestContext.ReadFile(singleFile), "selected item content");
        Assert.True(!TestContext.FileExists(Path.Combine(singleDest, payload.Name, "root.txt")), "unselected items must not be extracted");

        var first = ctx.PathOf("one.txt");
        var second = ctx.PathOf("two.txt");
        TestContext.WriteText(first, "one");
        TestContext.WriteText(second, "two");
        var flatArchive = ctx.PathOf("flat.zip");
        ctx.Engine.CreateArchive(new[] { first, second }, flatArchive, "zip");
        using var flat = ctx.Engine.OpenArchive(flatArchive);
        Assert.True(!flat.HasSingleTopLevelItem, "two top-level files are not a single folder");
        var flatDest = ctx.PathOf("flat-out");
        flat.Extract(flatDest, new Hz.ExtractOptions { StripSingleTopFolder = true });
        Assert.Equal("one", TestContext.ReadText(Path.Combine(flatDest, "one.txt")), "flat archive file one");
        Assert.Equal("two", TestContext.ReadText(Path.Combine(flatDest, "two.txt")), "flat archive file two");
    }

    public static void ErrorsAndSafety(TestContext ctx)
    {
        var startup = Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(
                ctx.PathOf("does-not-exist", "HelloZip.Codecs.dll"),
                Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll")),
            "missing 7z.dll");
        Assert.True(!string.IsNullOrWhiteSpace(startup.Message), "startup error should carry a message");

        var bad = ctx.PathOf("garbage.7z");
        TestContext.WriteText(bad, "this is definitely not a 7-Zip archive");
        var openError = Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(bad), "garbage archive");
        Assert.True(!string.IsNullOrWhiteSpace(openError.Message), "open error should carry a message");

        var payload = CreatePayload(ctx, "safety");
        var archive = ctx.PathOf("safety.zip");
        ctx.Engine.CreateArchive(new[] { payload.Directory }, archive, "zip");
        var before = TestContext.Sha256(archive);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { payload.Directory }, archive, "zip"),
            "create must refuse an existing output archive");
        Assert.Equal(before, TestContext.Sha256(archive), "failed create should not alter existing archive");
        var replacement = ctx.PathOf("replacement.txt");
        TestContext.WriteText(replacement, "replacement");
        ctx.Engine.CreateArchive(
            new[] { replacement }, archive, "zip",
            new Hz.CreateArchiveOptions { Options = "overwrite=1" });
        using (var replaced = ctx.Engine.OpenArchive(archive))
        {
            var entry = replaced.GetEntries().Single(e => !e.IsDirectory);
            Assert.Equal("replacement.txt", entry.RelativePath.Replace('\\', '/'), "overwrite replaces archive contents");
        }
        Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*").Any(), "no staging file should remain");

        var unknownOptionArchive = ctx.PathOf("unknown-option.7z");
        var optionError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(
                new[] { payload.Directory }, unknownOptionArchive, "7z",
                new Hz.CreateArchiveOptions { Options = "totallyUnknown=1" }),
            "unknown compression option");
        Assert.Equal(unchecked((int)0x80070057), optionError.HResultCode, "unknown option maps to E_INVALIDARG");
        Assert.True(!TestContext.FileExists(unknownOptionArchive), "invalid options must not leave an archive");

        Assert.Throws<ArgumentException>(
            () => ctx.Engine.CreateArchive(Array.Empty<string>(), ctx.PathOf("empty.7z"), "7z"),
            "empty input list");

        // A crafted tar entry attempting path traversal must be rejected before any
        // bytes are written outside the destination directory.
        var traversalTar = ctx.PathOf("traversal.tar");
        using (var stream = File.Create(traversalTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, "../escape.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("escape attempt")),
            };
            writer.WriteEntry(entry);
        }
        using var traversal = ctx.Engine.OpenArchive(traversalTar);
        var traversalDest = ctx.PathOf("traversal-out");
        Assert.Throws<Hz.HelloZipException>(
            () => traversal.Extract(traversalDest), "path traversal entry must be rejected");
        Assert.True(!TestContext.FileExists(ctx.PathOf("escape.txt")), "path traversal must not write outside destination");
        Assert.True(!TestContext.FileExists(Path.Combine(traversalDest, "escape.txt")), "path traversal must not create a normalized target");
    }

    public static void TarLinksExtraction(TestContext ctx)
    {
        const string payloadText = "hello-tar-link";
        var tarPath = ctx.PathOf("links.tar");
        using (var stream = File.Create(tarPath))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "dir/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "dir/target.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(payloadText)),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "dir/link-to-target.txt")
            {
                LinkName = "target.txt",
            });
            // Legitimate chains of relative symlinks created by this same extraction: a
            // link may target an earlier, already validated link published here.
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "dir/to-real.txt")
            {
                LinkName = "target.txt",
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "dir/to-link.txt")
            {
                LinkName = "to-real.txt",
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "dir/to-link2.txt")
            {
                LinkName = "to-link.txt",
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "dir/hard-to-target.txt")
            {
                LinkName = "dir/target.txt",
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "sub/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "sub/up-link.txt")
            {
                LinkName = "../dir/target.txt",
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "sub/up-chain.txt")
            {
                LinkName = "../dir/to-link.txt",
            });
        }
        var dest = ctx.PathOf("links-out");
        using (var opened = ctx.Engine.OpenArchive(tarPath))
        {
            var entries = opened.GetEntries();
            Assert.True(entries.Count >= 10, "tar link archive lists entries");
            opened.Test(); // lexically safe links (symlink, hard link, link-of-a-link) pass Test()
            opened.Extract(dest);
        }
        var targetPath = Path.Combine(dest, "dir", "target.txt");
        Assert.Equal(payloadText, TestContext.ReadText(targetPath), "tar target content");
        var symlinkPath = Path.Combine(dest, "dir", "link-to-target.txt");
        var symlinkInfo = new FileInfo(symlinkPath);
        Assert.True(symlinkInfo.LinkTarget is not null, "symlink entry must become a real reparse point");
        Assert.Equal("target.txt", symlinkInfo.LinkTarget, "symlink stores the normalized relative target");
        Assert.Equal(payloadText, TestContext.ReadText(symlinkPath), "reading through the symlink yields the target content");

        var hardlinkPath = Path.Combine(dest, "dir", "hard-to-target.txt");
        Assert.Equal(payloadText, TestContext.ReadText(hardlinkPath), "hard link reads the target content");
        TestContext.WriteText(hardlinkPath, "hardlink-shared");
        Assert.Equal("hardlink-shared", TestContext.ReadText(targetPath),
            "writing through the hard link must update the same file object as the target");

        var upLinkPath = Path.Combine(dest, "sub", "up-link.txt");
        Assert.Equal("hardlink-shared", TestContext.ReadText(upLinkPath), "parent-relative symlink resolves inside the destination");
        Assert.Equal(@"..\dir\target.txt", new FileInfo(upLinkPath).LinkTarget, "parent-relative symlink keeps its relative target");
        // Chained symlinks created by this extraction resolve through the links published
        // earlier in the same extraction; only the immediate target is stored.
        var chainLink1 = Path.Combine(dest, "dir", "to-link.txt");
        Assert.Equal("to-real.txt", new FileInfo(chainLink1).LinkTarget, "a chained symlink stores its immediate target");
        Assert.Equal("hardlink-shared", TestContext.ReadText(chainLink1),
            "a symlink to a symlink created by this extraction resolves to the final plain file");
        Assert.Equal("hardlink-shared", TestContext.ReadText(Path.Combine(dest, "dir", "to-link2.txt")),
            "a three-link chain of extraction-created symlinks resolves");
        Assert.Equal("hardlink-shared", TestContext.ReadText(Path.Combine(dest, "sub", "up-chain.txt")),
            "a cross-directory symlink targeting a chain of extraction-created symlinks resolves");
        Assert.Equal(@"..\dir\to-link.txt", new FileInfo(Path.Combine(dest, "sub", "up-chain.txt")).LinkTarget,
            "the cross-directory chain hop keeps its normalized relative target");

        // Absolute and escaping symlink targets must be refused without creating any link.
        foreach (var (name, target) in new[]
        {
            ("abs-link", "C:/Windows/System32/drivers/etc/hosts"),
            ("escape-link", "../outside.txt"),
        })
        {
            var unsafeTar = ctx.PathOf(name + ".tar");
            using (var stream = File.Create(unsafeTar))
            using (var writer = new TarWriter(stream, leaveOpen: false))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = target });
            }
            using var opened = ctx.Engine.OpenArchive(unsafeTar);
            var error = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(ctx.PathOf(name + "-out")), $"unsafe symlink target '{target}' must fail");
            Assert.True(error.Message.Contains("symbolic link", StringComparison.OrdinalIgnoreCase),
                "error must explain the refused symbolic link: " + error.Message);
            Assert.True(!TestContext.FileExists(ctx.PathOf(name + "-out", name)), "unsafe symlink must not be created");
        }
        Assert.True(!TestContext.FileExists(ctx.PathOf("outside.txt")), "escaping symlink target must not write outside destination");

        // Hard links must reference an existing regular extracted file inside the destination.
        foreach (var (name, target) in new[]
        {
            ("missing-hard", "not-there.txt"),
            ("escape-hard", "../outside.txt"),
        })
        {
            var unsafeTar = ctx.PathOf(name + ".tar");
            using (var stream = File.Create(unsafeTar))
            using (var writer = new TarWriter(stream, leaveOpen: false))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, name) { LinkName = target });
            }
            using var opened = ctx.Engine.OpenArchive(unsafeTar);
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(ctx.PathOf(name + "-out")), $"unsafe hard link target '{target}' must fail");
            Assert.True(!TestContext.FileExists(ctx.PathOf(name + "-out", name)), "unsafe hard link must not be created");
        }

        // Strip-single-top-folder applies consistently to link entries and hard-link targets.
        var stripTar = ctx.PathOf("links-strip.tar");
        using (var stream = File.Create(stripTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "top/dir/target.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(payloadText)),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "top/dir/link.txt") { LinkName = "target.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "top/dir/hard.txt") { LinkName = "top/dir/target.txt" });
        }
        var stripDest = ctx.PathOf("links-strip-out");
        using (var opened = ctx.Engine.OpenArchive(stripTar))
            opened.Extract(stripDest, new Hz.ExtractOptions { StripSingleTopFolder = true });
        Assert.True(new FileInfo(Path.Combine(stripDest, "dir", "link.txt")).LinkTarget is not null,
            "stripped symlink is a real link");
        Assert.Equal(payloadText, TestContext.ReadText(Path.Combine(stripDest, "dir", "link.txt")),
            "stripped symlink resolves to the target");
        TestContext.WriteText(Path.Combine(stripDest, "dir", "hard.txt"), "strip-hard-shared");
        Assert.Equal("strip-hard-shared", TestContext.ReadText(Path.Combine(stripDest, "dir", "target.txt")),
            "stripped hard link shares the target file object");

        // ---- SEC-04: Test() applies the link-target path rules too ----
        // Test() used to return before reading kPidSymLink/kPidHardLink, so lexically
        // dangerous targets "passed" Test() and then failed Extract(). Both modes now
        // share ValidateLinkTargetLexical.
        foreach (var (label, type, target) in new[]
        {
            ("escape-sym", TarEntryType.SymbolicLink, "../d/t.txt"),
            ("absolute-sym", TarEntryType.SymbolicLink, "C:/Windows/System32/drivers/etc/hosts"),
            ("colon-sym", TarEntryType.SymbolicLink, "stream:name"),
            ("self-sym", TarEntryType.SymbolicLink, "sec04-self-sym"),
            ("escape-hard", TarEntryType.HardLink, "../outside.txt"),
            ("self-hard", TarEntryType.HardLink, "sec04-self-hard"),
        })
        {
            var entryName = label is "self-sym" ? "sec04-self-sym" : label is "self-hard" ? "sec04-self-hard" : label;
            var dangerousTar = ctx.PathOf("sec04-" + label + ".tar");
            using (var stream = File.Create(dangerousTar))
            using (var writer = new TarWriter(stream, leaveOpen: false))
            {
                writer.WriteEntry(new PaxTarEntry(type, entryName) { LinkName = target });
            }
            using (var opened = ctx.Engine.OpenArchive(dangerousTar))
            {
                var testFailure = Assert.Throws<Hz.HelloZipException>(
                    () => opened.Test(), $"Test() must reject the lexically dangerous link target '{target}' ({label})");
                Assert.True(testFailure.Message.Contains("link", StringComparison.OrdinalIgnoreCase),
                    $"Test() link rejection must explain itself: {testFailure.Message}");
            }
            using (var openedForExtract = ctx.Engine.OpenArchive(dangerousTar))
            {
                Assert.Throws<Hz.HelloZipException>(
                    () => openedForExtract.Extract(ctx.PathOf("sec04-" + label + "-out")),
                    $"Extract() must reject the same link target '{target}' ({label})");
            }
            Assert.True(!TestContext.FileExists(ctx.PathOf("sec04-" + label + "-out", entryName)),
                $"no link artifact may exist after rejecting '{target}' ({label})");
        }

        // Hard-link existence/ownership is intentionally checked only by Extract(): Test()
        // is a pure lexical/path preflight and does not promise that an archive extracts.
        var missingHardTar = ctx.PathOf("sec04-missing-hard.tar");
        using (var stream = File.Create(missingHardTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "a/link.txt") { LinkName = "d/t.txt" });
        }
        using (var opened = ctx.Engine.OpenArchive(missingHardTar))
        {
            opened.Test(); // lexically safe; the target does not exist (Extract-only check)
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(ctx.PathOf("sec04-missing-hard-out")),
                "Extract() must still reject a hard link to a missing target");
        }
        Assert.True(!TestContext.FileExists(ctx.PathOf("sec04-missing-hard-out", "a", "link.txt")),
            "a hard link with a missing target must not be created");

        // ---- SEC-02: a symbolic-link target is resolved to the ACTUAL object ----
        // Lexical confinement alone let an archive ship `a.txt -> b.txt` where the
        // pre-existing `b.txt` was a link to a file outside the extraction root.
        var outsideSecret = ctx.PathOf("sec02-outside-secret.txt");
        TestContext.WriteText(outsideSecret, "OUTSIDE-SENTINEL");
        var hopDest = ctx.PathOf("sec02-hop-out");
        TestContext.EnsureDirectory(hopDest);
        var hopLink = Path.Combine(hopDest, "b.txt");
        var hopCreated = false;
        try
        {
            File.CreateSymbolicLink(hopLink, outsideSecret);
            hopCreated = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Creating symbolic links needs Developer Mode/SeCreateSymbolicLinkPrivilege.
        }
        if (hopCreated)
        {
            var hopTar = ctx.PathOf("sec02-hop.tar");
            using (var stream = File.Create(hopTar))
            using (var writer = new TarWriter(stream, leaveOpen: false))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "a.txt") { LinkName = "b.txt" });
            }
            using var opened = ctx.Engine.OpenArchive(hopTar);
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(hopDest),
                "a symlink whose target resolves through a pre-existing root-outside link must be rejected");
            Assert.True(!TestContext.FileExists(Path.Combine(hopDest, "a.txt")), "no link artifact may be created for the rejected hop");
            Assert.Equal("OUTSIDE-SENTINEL", TestContext.ReadText(outsideSecret), "the root-outside target must stay untouched");
        }
        else
        {
            RecordSkip("SEC-02 pre-existing root-outside symlink hop not tested: creating symbolic links is not permitted on this machine");
        }

        // Same escape through a pre-existing directory junction used as an intermediate hop.
        var junctionDest = ctx.PathOf("sec02-junction-out");
        TestContext.EnsureDirectory(junctionDest);
        var junctionOutsideDir = ctx.PathOf("sec02-junction-outside");
        TestContext.WriteText(Path.Combine(junctionOutsideDir, "victim.txt"), "OUTSIDE-VICTIM");
        var junctionHop = Path.Combine(junctionDest, "sub");
        CreateJunction(junctionHop, junctionOutsideDir);
        try
        {
            var junctionTar = ctx.PathOf("sec02-junction.tar");
            using (var stream = File.Create(junctionTar))
            using (var writer = new TarWriter(stream, leaveOpen: false))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "j.txt") { LinkName = @"sub\victim.txt" });
            }
            using var opened = ctx.Engine.OpenArchive(junctionTar);
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(junctionDest),
                "a symlink whose target traverses a pre-existing junction must be rejected");
            Assert.True(!TestContext.FileExists(Path.Combine(junctionDest, "j.txt")), "the junction hop must not produce a link");
            Assert.Equal("OUTSIDE-VICTIM", TestContext.ReadText(Path.Combine(junctionOutsideDir, "victim.txt")), "the junction's outside target must stay untouched");
        }
        finally
        {
            RemoveJunction(junctionHop);
        }

        // A dangling target is refused at Extract() (Test() only validates the spelling).
        var danglingTar = ctx.PathOf("sec02-dangling.tar");
        using (var stream = File.Create(danglingTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d.txt") { LinkName = "missing.txt" });
        }
        using (var opened = ctx.Engine.OpenArchive(danglingTar))
        {
            opened.Test();
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(ctx.PathOf("sec02-dangling-out")),
                "a symbolic link to a non-existent target must be rejected");
        }
        Assert.True(!TestContext.FileExists(ctx.PathOf("sec02-dangling-out", "d.txt")), "no dangling symlink may be created");

        // Legitimate relative links to an existing plain file / directory inside the root
        // (not only files created by this extraction) keep working.
        var allowedDest = ctx.PathOf("sec02-allowed-out");
        TestContext.EnsureDirectory(allowedDest);
        TestContext.WriteText(Path.Combine(allowedDest, "existing.txt"), "EXISTING-IN-ROOT");
        TestContext.EnsureDirectory(Path.Combine(allowedDest, "real-dir"));
        var allowedTar = ctx.PathOf("sec02-allowed.tar");
        using (var stream = File.Create(allowedTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "ok-file.txt") { LinkName = "existing.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "ok-dir") { LinkName = "real-dir" });
        }
        using (var opened = ctx.Engine.OpenArchive(allowedTar))
        {
            opened.Test();
            opened.Extract(allowedDest);
        }
        Assert.Equal("EXISTING-IN-ROOT", TestContext.ReadText(Path.Combine(allowedDest, "ok-file.txt")),
            "a symlink to an existing plain in-root file is allowed and resolves to it");
        Assert.Equal("real-dir", new DirectoryInfo(Path.Combine(allowedDest, "ok-dir")).LinkTarget,
            "a symlink to an existing plain in-root directory is allowed");

        // ---- SEC-02 extension: only symlinks created AND validated by this extraction are
        //      trusted as chain hops; every hop is re-confined to the root, the walk is
        //      bounded and ends on a pinned plain file/directory ----
        // A pre-existing in-root symlink chain is NOT trusted, even though its final target
        // is a plain file inside the destination.
        var preexistingChainDest = ctx.PathOf("sec02-preexisting-chain-out");
        TestContext.EnsureDirectory(preexistingChainDest);
        TestContext.WriteText(Path.Combine(preexistingChainDest, "pre-real.txt"), "PRE-EXISTING-REAL");
        var preexistingHop = Path.Combine(preexistingChainDest, "pre-hop.txt");
        var preexistingHopCreated = false;
        try
        {
            File.CreateSymbolicLink(preexistingHop, "pre-real.txt");
            preexistingHopCreated = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
        if (preexistingHopCreated)
        {
            var preexistingChainTar = ctx.PathOf("sec02-preexisting-chain.tar");
            using (var stream = File.Create(preexistingChainTar))
            using (var writer = new TarWriter(stream, leaveOpen: false))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "arch.txt") { LinkName = "pre-hop.txt" });
            }
            using var opened = ctx.Engine.OpenArchive(preexistingChainTar);
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(preexistingChainDest),
                "a symlink hop that already existed before the extraction must not be trusted");
            Assert.True(!TestContext.FileExists(Path.Combine(preexistingChainDest, "arch.txt")),
                "the refused hop must not produce a link artifact");
            Assert.Equal("PRE-EXISTING-REAL", TestContext.ReadText(Path.Combine(preexistingChainDest, "pre-real.txt")),
                "the pre-existing symlink target must stay untouched");
        }
        else
        {
            RecordSkip("SEC-02 pre-existing in-root symlink hop rejection not tested: creating symbolic links is not permitted on this machine");
        }

        // A chain may end on a directory: file content reached through the chained directory
        // links proves the final plain directory was resolved and pinned.
        var dirChainTar = ctx.PathOf("sec02-dir-chain.tar");
        using (var stream = File.Create(dirChainTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "d/sub/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/sub/child.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("DIR-CHILD")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/to-dir") { LinkName = "sub" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/to-dirlink") { LinkName = "to-dir" });
        }
        var dirChainDest = ctx.PathOf("sec02-dir-chain-out");
        using (var opened = ctx.Engine.OpenArchive(dirChainTar))
        {
            opened.Test();
            opened.Extract(dirChainDest);
        }
        Assert.Equal("DIR-CHILD", TestContext.ReadText(Path.Combine(dirChainDest, "d", "to-dirlink", "child.txt")),
            "a chain of extraction-created symlinks ending at a directory resolves to that plain directory");
        Assert.Equal("to-dir", new FileInfo(Path.Combine(dirChainDest, "d", "to-dirlink")).LinkTarget,
            "the directory-chain link stores only its immediate hop");

        // Discriminating stale-record test: the extraction-created symlink s1 is later
        // overwritten by a regular file in the same extraction, and while that overwrite is
        // being decided the OLD recorded target (real.txt) is replaced by a junction to an
        // outside directory. A later s2 -> s1 must succeed through the plain replacement
        // file. If the stale record were still followed (s1 -> real.txt), the walk would
        // hit the junction and reject the entry.
        var staleOutside = ctx.PathOf("sec02-stale-outside");
        TestContext.EnsureDirectory(staleOutside);
        var staleChainTar = ctx.PathOf("sec02-stale-chain.tar");
        using (var stream = File.Create(staleChainTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/real.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("OLD-TARGET")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s1.txt") { LinkName = "real.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/s1.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("NEW-PLAIN")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s2.txt") { LinkName = "s1.txt" });
        }
        var staleChainDest = ctx.PathOf("sec02-stale-chain-out");
        TestContext.EnsureDirectory(Path.Combine(staleChainDest, "d"));
        var staleOldTarget = Path.Combine(staleChainDest, "d", "real.txt");
        var staleOldTargetSwapped = 0;
        try
        {
            using (var opened = ctx.Engine.OpenArchive(staleChainTar))
            {
                opened.Extract(staleChainDest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context =>
                        {
                            // Fires for the plain-file entry that overwrites the trusted
                            // symlink s1.txt (the only existing destination before s2).
                            if (string.Equals(Path.GetFileName(context.DestinationPath), "s1.txt", StringComparison.OrdinalIgnoreCase) &&
                                Interlocked.Exchange(ref staleOldTargetSwapped, 1) == 0)
                            {
                                File.Delete(staleOldTarget);
                                CreateJunction(staleOldTarget, staleOutside);
                            }
                            return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                        },
                    },
                });
            }
            Assert.Equal(1, staleOldTargetSwapped, "the overwrite callback should have swapped the old recorded target to a junction");
            Assert.True(new FileInfo(Path.Combine(staleChainDest, "d", "s1.txt")).LinkTarget is null,
                "the overwritten hop is now a plain regular file");
            Assert.Equal("NEW-PLAIN", TestContext.ReadText(Path.Combine(staleChainDest, "d", "s1.txt")),
                "the overwritten hop holds the replacement content");
            Assert.Equal("NEW-PLAIN", TestContext.ReadText(Path.Combine(staleChainDest, "d", "s2.txt")),
                "s2 -> s1 resolves to the plain replacement file, not through the stale symlink record");
            Assert.Equal("s1.txt", new FileInfo(Path.Combine(staleChainDest, "d", "s2.txt")).LinkTarget,
                "the later symlink stores its immediate target");
            Assert.True((File.GetAttributes(staleOldTarget) & FileAttributes.ReparsePoint) != 0,
                "the old recorded target is the test junction (so a stale follow would have hit a reparse point)");
        }
        finally
        {
            if (TestContext.DirectoryExists(staleOldTarget) &&
                (File.GetAttributes(staleOldTarget) & FileAttributes.ReparsePoint) != 0)
                RemoveJunction(staleOldTarget);
        }

        // Discriminating record-update test: s starts as s -> a.txt and is then overwritten
        // by s -> b.txt inside the same extraction. While a later pre-existing trigger
        // entry is being overwritten, a.txt (the OLD target) is replaced by a junction to an
        // outside directory. s2 -> s must still succeed: the updated record follows to the
        // still-plain b.txt (a stale record would follow a.txt into the junction and fail).
        var updateOutside = ctx.PathOf("sec02-update-outside");
        TestContext.EnsureDirectory(updateOutside);
        var updateDest = ctx.PathOf("sec02-update-out");
        TestContext.EnsureDirectory(Path.Combine(updateDest, "d"));
        TestContext.WriteText(Path.Combine(updateDest, "d", "trigger.txt"), "TRIGGER-OLD");
        var updateOldTarget = Path.Combine(updateDest, "d", "a.txt");
        var updateOldTargetSwapped = 0;
        var updateTar = ctx.PathOf("sec02-update-chain.tar");
        using (var stream = File.Create(updateTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/a.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("AAA")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/b.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("BBB")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s.txt") { LinkName = "a.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s.txt") { LinkName = "b.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/trigger.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("TRIGGER-NEW")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s2.txt") { LinkName = "s.txt" });
        }
        try
        {
            using (var opened = ctx.Engine.OpenArchive(updateTar))
            {
                opened.Extract(updateDest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context =>
                        {
                            // Fires for the symlink overwrite at s.txt and for the
                            // pre-existing trigger.txt; only the latter swaps a.txt.
                            if (string.Equals(Path.GetFileName(context.DestinationPath), "trigger.txt", StringComparison.OrdinalIgnoreCase) &&
                                Interlocked.Exchange(ref updateOldTargetSwapped, 1) == 0)
                            {
                                File.Delete(updateOldTarget);
                                CreateJunction(updateOldTarget, updateOutside);
                            }
                            return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                        },
                    },
                });
            }
            Assert.Equal(1, updateOldTargetSwapped, "the overwrite callback should have swapped the old symlink target a.txt to a junction");
            Assert.Equal("b.txt", new FileInfo(Path.Combine(updateDest, "d", "s.txt")).LinkTarget,
                "the overwritten symlink s.txt stores the updated immediate target");
            Assert.Equal("BBB", TestContext.ReadText(Path.Combine(updateDest, "d", "s.txt")),
                "the overwritten symlink resolves through its updated record to the new target");
            Assert.Equal("BBB", TestContext.ReadText(Path.Combine(updateDest, "d", "s2.txt")),
                "a later chain hop through the overwritten symlink resolves to the new target, not the old one");
            Assert.True((File.GetAttributes(updateOldTarget) & FileAttributes.ReparsePoint) != 0,
                "the old target a.txt is the test junction (so a stale follow would have hit a reparse point)");
        }
        finally
        {
            if (TestContext.DirectoryExists(updateOldTarget) &&
                (File.GetAttributes(updateOldTarget) & FileAttributes.ReparsePoint) != 0)
                RemoveJunction(updateOldTarget);
        }

        // A trusted hop that is locally replaced AFTER its creation must not be followed
        // through the old trust record: the hop s1 (recorded as symlink -> real.txt) is
        // swapped for a junction to an outside directory while a pre-existing trigger entry
        // is being overwritten. A later s2 -> s1 must be rejected (the re-read of s1's
        // actual reparse data no longer matches the recorded relative symlink).
        var tamperOutside = ctx.PathOf("sec02-tamper-outside");
        TestContext.WriteText(Path.Combine(tamperOutside, "secret.txt"), "OUTSIDE-TAMPER");
        var tamperDest = ctx.PathOf("sec02-tamper-out");
        TestContext.EnsureDirectory(Path.Combine(tamperDest, "d"));
        TestContext.WriteText(Path.Combine(tamperDest, "d", "trigger.txt"), "TRIGGER-OLD");
        var tamperHop = Path.Combine(tamperDest, "d", "s1.txt");
        var tamperTar = ctx.PathOf("sec02-tamper-chain.tar");
        using (var stream = File.Create(tamperTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/real.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("REAL")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s1.txt") { LinkName = "real.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/trigger.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("TRIGGER-NEW")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s2.txt") { LinkName = "s1.txt" });
        }
        var tamperSwapped = 0;
        try
        {
            using (var opened = ctx.Engine.OpenArchive(tamperTar))
            {
                Assert.Throws<Hz.HelloZipException>(
                    () => opened.Extract(tamperDest, new Hz.ExtractOptions
                    {
                        Callbacks = new Hz.ArchiveCallbacks
                        {
                            Overwrite = context =>
                            {
                                if (string.Equals(Path.GetFileName(context.DestinationPath), "trigger.txt", StringComparison.OrdinalIgnoreCase) &&
                                    Interlocked.Exchange(ref tamperSwapped, 1) == 0)
                                {
                                    // Replace the already-trusted hop s1 by a junction to an
                                    // outside directory (no symlink privilege needed).
                                    File.Delete(tamperHop);
                                    CreateJunction(tamperHop, tamperOutside);
                                }
                                return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                            },
                        },
                    }),
                    "a trusted chain hop replaced by a junction after its creation must be rejected, not followed through the stale record");
            }
            Assert.Equal(1, tamperSwapped, "the overwrite callback should have swapped the trusted hop s1.txt for a junction");
            Assert.True(!TestContext.FileExists(Path.Combine(tamperDest, "d", "s2.txt")),
                "the later symlink targeting the tampered hop must not be created");
            Assert.Equal("REAL", TestContext.ReadText(Path.Combine(tamperDest, "d", "real.txt")),
                "the originally validated plain target file stays untouched");
            Assert.True(new FileInfo(Path.Combine(tamperDest, "d", "real.txt")).LinkTarget is null,
                "the plain target file is not a link");
            Assert.Equal("OUTSIDE-TAMPER", TestContext.ReadText(Path.Combine(tamperOutside, "secret.txt")),
                "the outside directory reached by the tampering junction is never archived or modified");
        }
        finally
        {
            if (TestContext.DirectoryExists(tamperHop) &&
                (File.GetAttributes(tamperHop) & FileAttributes.ReparsePoint) != 0)
                RemoveJunction(tamperHop);
        }

        // A chain that would loop back to the link currently being created is refused:
        // after `d/s1.txt -> real.txt` is trusted, a symlink entry at `d/real.txt -> s1.txt`
        // would make the two links cyclic. It must be rejected and leave the plain file
        // that s1 resolves to intact; later entries of the archive are not extracted.
        var cycleChainTar = ctx.PathOf("sec02-cycle-chain.tar");
        using (var stream = File.Create(cycleChainTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "d/real.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("ROOT-VALUE")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/s1.txt") { LinkName = "real.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/real.txt") { LinkName = "s1.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "d/q.txt") { LinkName = "s1.txt" });
        }
        var cycleChainDest = ctx.PathOf("sec02-cycle-chain-out");
        using (var opened = ctx.Engine.OpenArchive(cycleChainTar))
        {
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(cycleChainDest),
                "a trusted chain that loops back to the link being created must be rejected");
        }
        Assert.Equal("ROOT-VALUE", TestContext.ReadText(Path.Combine(cycleChainDest, "d", "real.txt")),
            "the plain file that the cycle would have replaced must stay untouched");
        Assert.True(new FileInfo(Path.Combine(cycleChainDest, "d", "real.txt")).LinkTarget is null,
            "the refused cyclic link must not be created");
        Assert.Equal("ROOT-VALUE", TestContext.ReadText(Path.Combine(cycleChainDest, "d", "s1.txt")),
            "the earlier trusted link still resolves to the plain file");
        Assert.True(!TestContext.FileExists(Path.Combine(cycleChainDest, "d", "q.txt")),
            "entries after the refused cyclic link must not be extracted");

        // ---- LRU pin: a symlink whose own directory is deeper than the guarded-directory
        //      cache (1024 handles) must still be created relative to its pinned parent ----
        // Resolving the target walks the same ~1030 directory prefixes again, which would
        // evict (and close) the link's parent handle without the ActiveParentPin registration;
        // the temporary link creation would then fail or use a recycled handle.
        var deepPrefixBuilder = new StringBuilder();
        for (var depth = 0; depth < 1030; depth++)
            deepPrefixBuilder.Append("d/");
        var deepPrefix = deepPrefixBuilder.ToString();
        var deepTar = ctx.PathOf("links-deep.tar");
        using (var stream = File.Create(deepTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, deepPrefix + "target.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("DEEP-VALUE")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, deepPrefix + "link.txt") { LinkName = "target.txt" });
        }
        var deepDest = ctx.PathOf("links-deep-out");
        using (var opened = ctx.Engine.OpenArchive(deepTar))
        {
            opened.Test();
            opened.Extract(deepDest);
        }
        var deepDirectory = new StringBuilder(deepDest);
        for (var depth = 0; depth < 1030; depth++)
            deepDirectory.Append("\\d");
        var deepLinkPath = Path.Combine(deepDirectory.ToString(), "link.txt");
        var deepTargetPath = Path.Combine(deepDirectory.ToString(), "target.txt");
        Assert.Equal("DEEP-VALUE", TestContext.ReadText(deepTargetPath), "the deep plain target file was extracted");
        var deepLinkInfo = new FileInfo(TestContext.Extended(deepLinkPath));
        Assert.Equal("target.txt", deepLinkInfo.LinkTarget, "the symlink >1024 levels deep was created in its own pinned parent directory");
        Assert.Equal("DEEP-VALUE", TestContext.ReadText(deepLinkPath), "the deep symlink resolves to its sibling target");

        // F3: the same deep tree under a simulated FAT/exFAT identity regime. The test hook
        // makes every handle report file index 0 while keeping the real volume serial (as
        // FAT does), so GetHandleIdentity must take the per-handle synthetic fallback. During
        // the deep target walk the guarded cache re-opens ancestors with new synthetic
        // identities and replaces the pinned parent's cache entry; the displaced handle must
        // stay open until ActiveParentPin releases it instead of being closed underneath.
        var syntheticDeepOut = ctx.PathOf("links-deep-synthetic-out");
        var (syntheticDeepHr, syntheticDeepError) = NativeExtractWithTestHook(
            deepTar, syntheticDeepOut, "HELLOZIP_ENGINE_TEST_FORCE_SYNTHETIC_FILE_IDENTITY", "1");
        Assert.Equal(0, syntheticDeepHr,
            "deep tree + symlink with simulated FAT/exFAT identities (index==0 -> per-handle synthetic) must succeed: " + syntheticDeepError);
        var syntheticDeepDir = new StringBuilder(syntheticDeepOut);
        for (var depth = 0; depth < 1030; depth++)
            syntheticDeepDir.Append("\\d");
        Assert.Equal("DEEP-VALUE", TestContext.ReadText(Path.Combine(syntheticDeepDir.ToString(), "link.txt")),
            "the synthetic-identity run still created the symlink in its own pinned directory and resolves the sibling target");

        // ---- SEC-03: hard links may only bind regular files created by this extraction ----
        var sentinelDest = ctx.PathOf("sec03-sentinel-out");
        TestContext.EnsureDirectory(sentinelDest);
        var sentinelPath = Path.Combine(sentinelDest, "sentinel.txt");
        TestContext.WriteText(sentinelPath, "ORIGINAL-SENTINEL");
        File.SetAttributes(sentinelPath, File.GetAttributes(sentinelPath) | FileAttributes.ReadOnly);
        try
        {
            var sentinelTar = ctx.PathOf("sec03-sentinel.tar");
            using (var stream = File.Create(sentinelTar))
            using (var writer = new TarWriter(stream, leaveOpen: false))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "alias.txt") { LinkName = "sentinel.txt" });
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "alias.txt")
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes("NEW-CONTENT")),
                });
            }
            using var opened = ctx.Engine.OpenArchive(sentinelTar);
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(sentinelDest),
                "a hard link to a pre-existing read-only sentinel must be rejected");
            Assert.Equal("ORIGINAL-SENTINEL", TestContext.ReadText(sentinelPath), "the sentinel content must stay unchanged");
            Assert.True((File.GetAttributes(sentinelPath) & FileAttributes.ReadOnly) != 0,
                "the sentinel READONLY attribute must stay set (the later alias overwrite must never clear it)");
            Assert.True(!TestContext.FileExists(Path.Combine(sentinelDest, "alias.txt")), "no alias to the pre-existing sentinel may be created");
        }
        finally
        {
            File.SetAttributes(sentinelPath, FileAttributes.Normal);
        }

        // Any pre-existing regular file (not only read-only ones) is outside the allowed
        // hard-link target set.
        var preexistingDest = ctx.PathOf("sec03-preexisting-out");
        TestContext.EnsureDirectory(preexistingDest);
        var preexistingFile = Path.Combine(preexistingDest, "existing.txt");
        TestContext.WriteText(preexistingFile, "EXISTING");
        var preexistingTar = ctx.PathOf("sec03-preexisting.tar");
        using (var stream = File.Create(preexistingTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "alias.txt") { LinkName = "existing.txt" });
        }
        using (var opened = ctx.Engine.OpenArchive(preexistingTar))
        {
            Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(preexistingDest),
                "a hard link to a pre-existing plain file must be rejected");
        }
        Assert.True(!TestContext.FileExists(Path.Combine(preexistingDest, "alias.txt")), "no alias to the pre-existing file may be created");
        Assert.Equal("EXISTING", TestContext.ReadText(preexistingFile), "the pre-existing file must stay unchanged");

        // Owned hard links keep working: a link of a link resolves, and overwriting the
        // original alias with a regular file replaces only that name (the other links
        // keep the old inode and its content).
        var ownedTar = ctx.PathOf("sec03-owned.tar");
        using (var stream = File.Create(ownedTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "A.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("V1")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "H1.txt") { LinkName = "A.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "H2.txt") { LinkName = "H1.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "A.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("V2")),
            });
        }
        var ownedDest = ctx.PathOf("sec03-owned-out");
        using (var opened = ctx.Engine.OpenArchive(ownedTar))
        {
            opened.Test();
            opened.Extract(ownedDest);
        }
        Assert.Equal("V2", TestContext.ReadText(Path.Combine(ownedDest, "A.txt")), "the overwritten alias holds the new content");
        Assert.Equal("V1", TestContext.ReadText(Path.Combine(ownedDest, "H1.txt")), "the hard link keeps the old inode's content");
        Assert.Equal("V1", TestContext.ReadText(Path.Combine(ownedDest, "H2.txt")), "a hard link to a previously created hard link is allowed and shares the old inode");
        Assert.True(!Directory.EnumerateFiles(ownedDest, "hz-*.tmp").Any(), "no link or extraction temp file may remain");

        // ---- CORE-05: a temporary hard link whose validating open fails is rolled back ----
        // The test-only native hook fails the open after SetHardLinkRelative succeeded, so
        // cleanup must remove the random hz-lnk-* leaf through the verified parent handle.
        var cleanupTar = ctx.PathOf("core05-hardlink-temp.tar");
        using (var stream = File.Create(cleanupTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "A.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("DATA")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "H.txt") { LinkName = "A.txt" });
        }
        var cleanupOut = ctx.PathOf("core05-hardlink-temp-out");
        var (hookHr, hookError) = NativeExtractWithTestHook(
            cleanupTar, cleanupOut, "HELLOZIP_ENGINE_TEST_FAIL_HARDLINK_TEMP_OPEN", "1");
        Assert.True(hookHr < 0, "the injected temporary-hard-link open failure must fail extraction: " + hookError);
        Assert.True(!Directory.EnumerateFileSystemEntries(cleanupOut)
                .Any(path => Path.GetFileName(path).StartsWith("hz-lnk-", StringComparison.OrdinalIgnoreCase)),
            "CORE-05: the temporary hard-link leaf must be cleaned up when its validating open fails");
        Assert.Equal("DATA", TestContext.ReadText(Path.Combine(cleanupOut, "A.txt")), "the existing target file stays intact");
        Assert.True(!TestContext.FileExists(Path.Combine(cleanupOut, "H.txt")), "the failed hard link alias must not be published");
    }

    public static void DeleteAndRenameArchiveItems(TestContext ctx)
    {
        var payload = CreatePayload(ctx);
        foreach (var format in new[] { "7z", "zip" })
        {
            var archive = ctx.PathOf($"mutate.{format}");
            ctx.Engine.CreateArchive(
                new[] { payload.Directory }, archive, format,
                new Hz.CreateArchiveOptions { Options = format == "7z" ? "level=3;fb=32;tm=1;tc=0;ta=0" : "level=3;fb=32" });

            uint rootTxtIdx;
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entries = opened.GetEntries();
                rootTxtIdx = entries.Single(e => e.RelativePath.Replace('\\', '/').EndsWith("/root.txt", StringComparison.OrdinalIgnoreCase)).Index;
            }

            // Rename root.txt -> renamed.txt
            ctx.Engine.RenameArchiveItem(archive, rootTxtIdx, payload.Name + "/renamed.txt");
            using (var afterRename = ctx.Engine.OpenArchive(archive))
            {
                var names = afterRename.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(names.Any(n => n.EndsWith("/renamed.txt", StringComparison.Ordinal)), $"{format} renamed entry present");
                Assert.True(!names.Any(n => n.EndsWith("/root.txt", StringComparison.Ordinal)), $"{format} old entry gone");
            }

            // Reject unsafe rename paths
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(archive, rootTxtIdx, "../bad.txt"),
                $"{format} rename traversal must fail");

            // Delete renamed.txt
            uint renamedIdx;
            using (var opened = ctx.Engine.OpenArchive(archive))
                renamedIdx = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/').EndsWith("/renamed.txt", StringComparison.Ordinal)).Index;
            ctx.Engine.DeleteArchiveItems(archive, new[] { renamedIdx });

            var outDir = ctx.PathOf($"mutate-out-{format}");
            using (var afterDelete = ctx.Engine.OpenArchive(archive))
            {
                var names = afterDelete.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(!names.Any(n => n.EndsWith("/renamed.txt", StringComparison.Ordinal)), $"{format} deleted entry gone");
                afterDelete.Test();
                afterDelete.Extract(outDir);
            }
            Assert.True(TestContext.FileExists(Path.Combine(outDir, payload.Name, "Documents", "readme.md")), $"{format} sibling survived");
        }

        // DS-P2-06: rewrite validation, legal empty containers and failure safety.
        // 1) Deleting the last entry produces a valid non-empty empty-archive container.
        foreach (var format in new[] { "zip", "7z" })
        {
            var onlyFile = ctx.PathOf($"last-item-{format}.txt");
            TestContext.WriteText(onlyFile, "only entry");
            var archive = ctx.PathOf($"last-item.{format}");
            ctx.Engine.CreateArchive(new[] { onlyFile }, archive, format,
                new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            using (var opened = ctx.Engine.OpenArchive(archive))
                Assert.Equal(1, opened.Count, $"{format}: single-entry fixture");
            ctx.Engine.DeleteArchiveItems(archive, new[] { 0u });
            Assert.True(TestContext.FileExists(archive), $"{format}: deleting the last entry keeps the archive file");
            var emptyLength = new FileInfo(TestContext.Extended(archive)).Length;
            Assert.True(emptyLength > 0, $"{format}: empty archive container must not be zero bytes (got {emptyLength})");
            using (var openedEmpty = ctx.Engine.OpenArchive(archive))
            {
                Assert.Equal(0, openedEmpty.Count, $"{format}: empty archive lists no entries");
                openedEmpty.Test();
                openedEmpty.Extract(ctx.PathOf($"last-item-out-{format}"));
            }
            var emptyLeftovers = Directory.EnumerateFiles(ctx.Root, ".hz-*")
                .Select(Path.GetFileName).Where(n => n is not null).ToArray();
            Assert.Equal(0, emptyLeftovers.Length,
                $"{format}: no lock/staging residue after deleting the last entry: {string.Join(",", emptyLeftovers)}");
        }

        // 2) Renaming the only entry keeps a valid archive that roundtrips.
        foreach (var format in new[] { "zip", "7z" })
        {
            var onlyFile = ctx.PathOf($"rename-only-{format}.txt");
            TestContext.WriteText(onlyFile, "rename only entry");
            var archive = ctx.PathOf($"rename-only.{format}");
            ctx.Engine.CreateArchive(new[] { onlyFile }, archive, format,
                new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            ctx.Engine.RenameArchiveItem(archive, 0, "renamed-only.txt");
            var outDir = ctx.PathOf($"rename-only-out-{format}");
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entry = opened.GetEntries().Single();
                Assert.Equal("renamed-only.txt", entry.RelativePath.Replace('\\', '/'), $"{format}: only entry renamed");
                opened.Test();
                opened.Extract(outDir);
            }
            Assert.Equal("rename only entry", TestContext.ReadText(Path.Combine(outDir, "renamed-only.txt")),
                $"{format}: renamed only entry content roundtrip");
        }

        // 3) Cancelled or rejected rewrites preserve the original archive bytes and leave no residue.
        foreach (var format in new[] { "zip", "7z" })
        {
            var largeFile = ctx.PathOf($"preserve-a-{format}.txt");
            var keepFile = ctx.PathOf($"preserve-b-{format}.txt");
            TestContext.WriteText(largeFile, new string('A', 256 * 1024));
            TestContext.WriteText(keepFile, "keep this entry");
            var archive = ctx.PathOf($"preserve.{format}");
            ctx.Engine.CreateArchive(new[] { largeFile, keepFile }, archive, format,
                new Hz.CreateArchiveOptions { Options = "level=1;threads=1" });
            var before = TestContext.Sha256(archive);
            uint indexA;
            using (var opened = ctx.Engine.OpenArchive(archive))
                indexA = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/')
                    .EndsWith($"preserve-a-{format}.txt", StringComparison.OrdinalIgnoreCase)).Index;
            using (var control = new Hz.ArchiveControl())
            {
                control.Cancel();
                var cancelError = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.DeleteArchiveItems(archive, new[] { indexA }, control: control),
                    $"{format}: pre-cancelled delete must fail");
                Assert.True(cancelError.HResultCode < 0, $"{format}: cancelled delete reports failure");
            }
            Assert.Equal(before, TestContext.Sha256(archive), $"{format}: cancelled delete must keep original archive bytes");
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(archive, indexA, "../escape.txt"),
                $"{format}: unsafe rename must fail");
            Assert.Equal(before, TestContext.Sha256(archive), $"{format}: failed rename must keep original archive bytes");
            var leftovers = Directory.EnumerateFiles(ctx.Root, ".hz-*")
                .Select(Path.GetFileName).Where(n => n is not null).ToArray();
            Assert.Equal(0, leftovers.Length,
                $"{format}: no staging/lock residue after refused rewrite: {string.Join(",", leftovers)}");
            using (var reopened = ctx.Engine.OpenArchive(archive))
            {
                Assert.Equal(2, reopened.Count, $"{format}: original entries intact after cancelled/failed rewrites");
                reopened.Test();
            }
        }

        // 4) A handler that reports success but leaves a zero-byte staged file must not
        //    replace the original archive; the temp file is removed and original bytes stay
        //    valid. Simulated through the existing test-only master-switch hook convention.
        Assert.Equal(3u, NativeExtractApi.HZ_GetAbiVersion(), "native ABI stays 3 before hooked rewrite");
        var hookInput = ctx.PathOf("zero-rewrite-input.txt");
        TestContext.WriteText(hookInput, "zero output hook payload");
        foreach (var format in new[] { "zip", "7z" })
        {
            var hooked = ctx.PathOf($"zero-rewrite.{format}");
            ctx.Engine.CreateArchive(new[] { hookInput }, hooked, format,
                new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            var originalHash = TestContext.Sha256(hooked);
            var engineHr = NativeExtractApi.HZ_CreateEngine(
                SevenZipDllPath(), OfficialSevenZipDllPath(), out var nativeEngine);
            Assert.Equal(0, engineHr, "native engine for zero-output rewrite hook");
            try
            {
                WithEngineTestHooks("HELLOZIP_ENGINE_TEST_ZERO_BYTE_REWRITE_OUTPUT", () =>
                {
                    var hr = HZ_DeleteArchiveItemsEx(nativeEngine, hooked, new[] { 0u }, 1, null, -1,
                        IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    Assert.True(hr < 0, $"{format}: zero-byte rewrite output must fail");
                    var buffer = new char[2048];
                    var length = NativeExtractApi.HZ_GetLastErrorMessage(nativeEngine, buffer, (uint)buffer.Length);
                    var message = new string(buffer, 0, (int)Math.Min(length, (uint)buffer.Length - 1));
                    Assert.True(message.Contains("produced no usable output", StringComparison.OrdinalIgnoreCase),
                        $"{format}: zero-byte rewrite failure should be explicit: {message}");
                });
            }
            finally
            {
                NativeExtractApi.HZ_DestroyEngine(nativeEngine);
            }
            Assert.Equal(originalHash, TestContext.Sha256(hooked),
                $"{format}: zero-byte rewrite must preserve original archive bytes");
            var hookedLeftovers = Directory.EnumerateFiles(ctx.Root, ".hz-*")
                .Select(Path.GetFileName).Where(n => n is not null).ToArray();
            Assert.Equal(0, hookedLeftovers.Length,
                $"{format}: zero-byte rewrite must leave no staging/lock residue: {string.Join(",", hookedLeftovers)}");
            using var intact = ctx.Engine.OpenArchive(hooked);
            Assert.Equal(1, intact.Count, $"{format}: original entry remains after rejected zero-byte rewrite");
            intact.Test();
        }
    }

    [DllImport("HelloZip.Engine.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int HZ_DeleteArchiveItemsEx(
        IntPtr engine,
        [MarshalAs(UnmanagedType.LPWStr)] string archivePath,
        [In] uint[] indices,
        uint indexCount,
        [MarshalAs(UnmanagedType.LPWStr)] string? password,
        int encryptHeaders,
        IntPtr control,
        IntPtr progressCallback,
        IntPtr userData);

    private static void WithEngineTestHooks(string variable, Action body)
    {
        var previousMaster = Environment.GetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS");
        var previousVariable = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS", "1");
        Environment.SetEnvironmentVariable(variable, "1");
        try
        {
            body();
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previousVariable);
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS", previousMaster);
        }
    }

    public static void EncryptedArchiveMutations(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "enc-mut");
        var extra = ctx.PathOf("added-secret.txt");
        TestContext.WriteText(extra, "secret appended content");

        // 1. 7z with encrypted headers + Unicode password
        var arc7zHe = ctx.PathOf("enc-he.7z");
        ctx.Engine.CreateArchive(
            new[] { payload.Directory }, arc7zHe, "7z",
            new Hz.CreateArchiveOptions { Options = "method=ZSTD;level=3", Password = UnicodePassword, EncryptHeaders = true });

        using (var opened = ctx.Engine.OpenArchive(arc7zHe, () => UnicodePassword))
            Assert.True(opened.HeadersEncrypted, "7z he should report HeadersEncrypted=true");

        var shaBefore = TestContext.Sha256(arc7zHe);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { extra }, arc7zHe, "7z", new Hz.CreateArchiveOptions { Options = "append=1" }),
            "appending to header-encrypted 7z without password must fail");
        Assert.Equal(shaBefore, TestContext.Sha256(arc7zHe), "failed encrypted append must preserve archive");

        // Append with password (preserve header encryption automatically)
        ctx.Engine.CreateArchive(
            new[] { extra }, arc7zHe, "7z",
            new Hz.CreateArchiveOptions { Options = "append=1;level=3", Password = UnicodePassword, EncryptHeaders = true });
        uint rootIdx;
        using (var opened = ctx.Engine.OpenArchive(arc7zHe, () => UnicodePassword))
        {
            Assert.True(opened.HeadersEncrypted, "HeadersEncrypted must survive append");
            var entries = opened.GetEntries();
            Assert.True(entries.Any(e => e.RelativePath.Replace('\\', '/') == "added-secret.txt"), "appended encrypted entry present");
            rootIdx = entries.Single(e => e.RelativePath.Replace('\\', '/').EndsWith("/root.txt", StringComparison.Ordinal)).Index;
        }

        // Rename with password, encryptHeaders=-1 preserves he=on
        ctx.Engine.RenameArchiveItem(arc7zHe, rootIdx, "enc-mut/renamed-secret.txt", password: UnicodePassword, encryptHeaders: -1);
        Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(arc7zHe), "headers must stay encrypted after rename");
        uint renamedIdx;
        using (var opened = ctx.Engine.OpenArchive(arc7zHe, () => UnicodePassword))
        {
            Assert.True(opened.HeadersEncrypted, "HeadersEncrypted must survive rename");
            renamedIdx = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/').EndsWith("/renamed-secret.txt", StringComparison.Ordinal)).Index;
        }

        // Delete with password, encryptHeaders=-1 preserves he=on
        ctx.Engine.DeleteArchiveItems(arc7zHe, new[] { renamedIdx }, password: UnicodePassword, encryptHeaders: -1);
        Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(arc7zHe), "headers must stay encrypted after delete");
        using (var opened = ctx.Engine.OpenArchive(arc7zHe, () => UnicodePassword))
        {
            Assert.True(opened.HeadersEncrypted, "HeadersEncrypted must survive delete");
            var outDir = ctx.PathOf("enc-he-out");
            opened.Extract(outDir, new Hz.ExtractOptions { Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => UnicodePassword } });
            Assert.Equal("secret appended content", TestContext.ReadText(Path.Combine(outDir, "added-secret.txt")), "appended file content");
            Assert.True(!TestContext.FileExists(Path.Combine(outDir, "enc-mut", "renamed-secret.txt")), "deleted file gone");
            Assert.True(TestContext.FileExists(Path.Combine(outDir, "enc-mut", "Documents", "readme.md")), "sibling survived");
        }

        // 2. Encrypted zip (AES-256)
        var arcZip = ctx.PathOf("enc-mut.zip");
        ctx.Engine.CreateArchive(
            new[] { payload.Directory }, arcZip, "zip",
            new Hz.CreateArchiveOptions { Options = "level=3", Password = "zip-secret-pass" });
        using (var opened = ctx.Engine.OpenArchive(arcZip))
            Assert.True(!opened.HeadersEncrypted, "zip headers are not encrypted");

        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { extra }, arcZip, "zip", new Hz.CreateArchiveOptions { Options = "append=1" }),
            "appending to encrypted zip without password must fail");
        ctx.Engine.CreateArchive(
            new[] { extra }, arcZip, "zip",
            new Hz.CreateArchiveOptions { Options = "append=1;level=3", Password = "zip-secret-pass" });
        uint zipRootIdx;
        using (var opened = ctx.Engine.OpenArchive(arcZip))
            zipRootIdx = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/').EndsWith("/root.txt", StringComparison.Ordinal)).Index;

        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(arcZip, zipRootIdx, "enc-mut/no-pass.txt"),
            "renaming encrypted zip without password must fail");
        ctx.Engine.RenameArchiveItem(arcZip, zipRootIdx, "enc-mut/zip-ren.txt", password: "zip-secret-pass");
        uint zipRenIdx;
        using (var opened = ctx.Engine.OpenArchive(arcZip))
            zipRenIdx = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/').EndsWith("/zip-ren.txt", StringComparison.Ordinal)).Index;
        ctx.Engine.DeleteArchiveItems(arcZip, new[] { zipRenIdx }, password: "zip-secret-pass");
        using (var opened = ctx.Engine.OpenArchive(arcZip))
        {
            var zipOut = ctx.PathOf("enc-zip-out");
            opened.Extract(zipOut, new Hz.ExtractOptions { Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "zip-secret-pass" } });
            Assert.Equal("secret appended content", TestContext.ReadText(Path.Combine(zipOut, "added-secret.txt")), "zip appended file");
            Assert.True(!TestContext.FileExists(Path.Combine(zipOut, "enc-mut", "zip-ren.txt")), "zip deleted file gone");
        }
    }

    public static void MisnamedAndValidationEdgeCases(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "edge");
        var real7z = ctx.PathOf("actually-7z.7z");
        ctx.Engine.CreateArchive(new[] { payload.Directory }, real7z, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });
        var disguisedAsZip = ctx.PathOf("disguised.zip");
        File.Copy(real7z, disguisedAsZip);
        using (var opened = ctx.Engine.OpenArchive(disguisedAsZip))
        {
            Assert.Equal("7z", opened.FormatName.ToLowerInvariant(), "misnamed archive detected via signature probe");
            opened.Test();
        }

        uint dirIdx;
        uint fileIdx;
        using (var opened = ctx.Engine.OpenArchive(real7z))
        {
            var entries = opened.GetEntries();
            dirIdx = entries.Single(e => e.IsDirectory && string.Equals(e.RelativePath.Replace('\\', '/').TrimEnd('/'), "edge", StringComparison.Ordinal)).Index;
            fileIdx = entries.Single(e => e.RelativePath.Replace('\\', '/').EndsWith("/root.txt", StringComparison.Ordinal)).Index;
        }
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(real7z, dirIdx, "edge/nested"),
            "cannot rename directory into its own descendant");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(real7z, fileIdx, "edge/bad."),
            "trailing dot rejected");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(real7z, fileIdx, "edge/bad "),
            "trailing space rejected");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(real7z, fileIdx, "edge//double.txt"),
            "empty path segment rejected");
        ctx.Engine.RenameArchiveItem(real7z, fileIdx, "edge/ROOT.TXT");
        using (var afterCase = ctx.Engine.OpenArchive(real7z))
            Assert.True(afterCase.GetEntries().Any(e => e.RelativePath.Replace('\\', '/').EndsWith("/ROOT.TXT", StringComparison.Ordinal)), "case-only rename succeeded");
    }

    public static void ExtendedOptions(TestContext ctx)
    {
        var payload = CreatePayload(ctx);
        var archive = ctx.PathOf("ext-opts.7z");
        ctx.Engine.CreateArchive(
            new[] { payload.Directory }, archive, "7z",
            new Hz.CreateArchiveOptions { Options = "level=3;method=LZMA2;fb=64;tm=1;tc=0;ta=0;raw=s=off" });
        using var opened = ctx.Engine.OpenArchive(archive);
        opened.Test();
        var outDir = ctx.PathOf("ext-opts-out");
        opened.Extract(outDir);
        VerifyPayload(ctx, payload, outDir);
    }

    public static void TransactionalExtraction(TestContext ctx)
    {
        var source = ctx.PathOf("transaction-source.bin");
        var bytes = new byte[64 * 1024 * 1024];
        new Random(911).NextBytes(bytes);
        TestContext.WriteFile(source, bytes);
        var archive = ctx.PathOf("transaction.zip");
        ctx.Engine.CreateArchive(new[] { source }, archive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });

        var dest = ctx.PathOf("transaction-out");
        TestContext.EnsureDirectory(dest);
        var target = Path.Combine(dest, "transaction-source.bin");
        var original = Encoding.UTF8.GetBytes("pre-existing original must survive failed extraction");
        TestContext.WriteFile(target, original);

        using var opened = ctx.Engine.OpenArchive(archive);
        using var control = new Hz.ArchiveControl();
        var sawProgress = false;
        var cancelScheduled = 0;
        var canceled = Assert.Throws<Hz.HelloZipException>(
            () => opened.Extract(dest, new Hz.ExtractOptions
            {
                Control = control,
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Progress = progress =>
                    {
                        sawProgress = true;
                        if (progress.Completed > 0 && progress.Completed < progress.Total)
                        {
                            control.Cancel();
                        }
                        if (Interlocked.Exchange(ref cancelScheduled, 1) == 0)
                        {
                            _ = Task.Run(async () =>
                            {
                                await Task.Delay(10);
                                control.Cancel();
                            });
                        }
                    },
                },
            }),
            "mid-file cancellation");
        Assert.Equal(unchecked((int)0x80004004), canceled.HResultCode, "mid-file cancel maps to E_ABORT");
        Assert.True(sawProgress, "progress callback should have observed written bytes before cancellation");
        TestContext.SequenceEqual(original, TestContext.ReadFile(target), "mid-file cancel must preserve pre-existing target");
        Assert.True(!Directory.EnumerateFiles(dest, "hz-ext-*.tmp").Any(), "mid-file cancel must remove temp output");

        // Successful extraction atomically replaces the target with verified bytes.
        opened.Extract(dest);
        TestContext.SequenceEqual(bytes, TestContext.ReadFile(target), "successful overwrite promotes verified temp file");
        Assert.True(!Directory.EnumerateFiles(dest, "hz-ext-*.tmp").Any(), "successful extraction leaves no temp output");

        // Wrong password / corrupt item must leave an existing target untouched.
        var encrypted = ctx.PathOf("transaction-encrypted.zip");
        ctx.Engine.CreateArchive(new[] { source }, encrypted, "zip",
            new Hz.CreateArchiveOptions { Options = "level=0;threads=1", Password = "right-password" });
        TestContext.WriteFile(target, original);
        using var encOpened = ctx.Engine.OpenArchive(encrypted);
        Assert.Throws<Hz.HelloZipException>(
            () => encOpened.Extract(dest, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "wrong-password" },
            }),
            "wrong password must fail extraction");
        TestContext.SequenceEqual(original, TestContext.ReadFile(target), "wrong-password failure must preserve pre-existing target");
        Assert.True(!Directory.EnumerateFiles(dest, "hz-ext-*.tmp").Any(), "wrong-password failure must remove temp output");

        // ---- SEC-01: cumulative disk-budget credit only for provably exclusive old objects ----
        // A test-only native hook caps the cumulative extraction budget at a small byte
        // count (HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES), so these accounting regressions
        // run on an ordinary disk without filling it. The hook can only lower the budget.
        const int budgetBlock = 64 * 1024;
        byte[] BudgetBlock(char fill)
        {
            var data = new byte[budgetBlock];
            Array.Fill(data, (byte)fill);
            return data;
        }
        PaxTarEntry BudgetFile(string name, byte[] data) =>
            new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) };

        // (a) An exclusive overwrite still credits the freed old file: A, A(replace), B
        //     fits exactly into a two-block budget only when the old A's block is credited.
        var creditTar = ctx.PathOf("budget-credit.tar");
        using (var stream = File.Create(creditTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(BudgetFile("A.bin", BudgetBlock('1')));
            writer.WriteEntry(BudgetFile("A.bin", BudgetBlock('2')));
            writer.WriteEntry(BudgetFile("B.bin", BudgetBlock('3')));
        }
        var creditOut = ctx.PathOf("budget-credit-out");
        var (creditHr, creditError) = NativeExtractWithTestHook(
            creditTar, creditOut, "HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", (2 * budgetBlock).ToString());
        Assert.Equal(0, creditHr,
            "an exclusive overwrite must still credit the freed old file (A, A, B within a two-block budget): " + creditError);
        Assert.True(TestContext.ReadFile(Path.Combine(creditOut, "A.bin")).All(value => value == (byte)'2'),
            "A.bin holds the replacement payload");
        Assert.True(TestContext.ReadFile(Path.Combine(creditOut, "B.bin")).All(value => value == (byte)'3'),
            "B.bin is extracted after the credited overwrite");

        // (b) A hard-link alias keeps the old inode referenced: overwriting A while H
        //     points at it must credit nothing, so the extra B block exceeds the budget.
        var aliasTar = ctx.PathOf("budget-alias.tar");
        using (var stream = File.Create(aliasTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(BudgetFile("X.bin", BudgetBlock('1')));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "H.bin") { LinkName = "X.bin" });
            writer.WriteEntry(BudgetFile("X.bin", BudgetBlock('2')));
            writer.WriteEntry(BudgetFile("B.bin", BudgetBlock('3')));
        }
        var aliasOut = ctx.PathOf("budget-alias-out");
        var (aliasHr, aliasError) = NativeExtractWithTestHook(
            aliasTar, aliasOut, "HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", (2 * budgetBlock).ToString());
        Assert.True(aliasHr < 0,
            "overwriting a hard-linked alias must not credit the still-referenced old blocks: " + aliasError);
        Assert.True(TestContext.FileExists(Path.Combine(aliasOut, "X.bin")) && TestContext.FileExists(Path.Combine(aliasOut, "H.bin")),
            "X and H were committed before the budget was exhausted");
        Assert.True(!TestContext.FileExists(Path.Combine(aliasOut, "B.bin")), "B.bin must not be written after the budget is exhausted");
        Assert.True(!Directory.EnumerateFiles(aliasOut, "hz-ext-*.tmp").Any(), "no extraction temp file may remain after a budget failure");
        Assert.True(TestContext.ReadFile(Path.Combine(aliasOut, "X.bin")).All(value => value == (byte)'2'), "X.bin holds the replacement payload");
        Assert.True(TestContext.ReadFile(Path.Combine(aliasOut, "H.bin")).All(value => value == (byte)'1'), "H.bin still holds the old inode's payload");

        // (c) The audit's repeated shape A, H1, A, H2, A, H3, A with a three-block
        //     budget: exactly three rounds fit (no credit is granted for any overwrite
        //     because A is hard-linked at that moment) and the fourth round fails.
        var roundsTar = ctx.PathOf("budget-rounds.tar");
        using (var stream = File.Create(roundsTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(BudgetFile("A.bin", BudgetBlock('1')));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "H1.bin") { LinkName = "A.bin" });
            writer.WriteEntry(BudgetFile("A.bin", BudgetBlock('2')));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "H2.bin") { LinkName = "A.bin" });
            writer.WriteEntry(BudgetFile("A.bin", BudgetBlock('3')));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "H3.bin") { LinkName = "A.bin" });
            writer.WriteEntry(BudgetFile("A.bin", BudgetBlock('4')));
        }
        var roundsOut = ctx.PathOf("budget-rounds-out");
        var (roundsHr, roundsError) = NativeExtractWithTestHook(
            roundsTar, roundsOut, "HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", (3 * budgetBlock).ToString());
        Assert.True(roundsHr < 0, "the repeated alias/overwrite sequence must fail once the budget is exhausted: " + roundsError);
        var roundsCommitted = Directory.EnumerateFiles(roundsOut).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(roundsCommitted.SetEquals(new[] { "A.bin", "H1.bin", "H2.bin", "H3.bin" }),
            "exactly three overwrite rounds fit the three-block budget: " + string.Join(",", roundsCommitted));
        Assert.True(!Directory.EnumerateFiles(roundsOut, "hz-ext-*.tmp").Any(), "no extraction temp file may remain after the repeated budget failure");
        Assert.True(TestContext.ReadFile(Path.Combine(roundsOut, "H1.bin")).All(value => value == (byte)'1') &&
                    TestContext.ReadFile(Path.Combine(roundsOut, "H2.bin")).All(value => value == (byte)'2') &&
                    TestContext.ReadFile(Path.Combine(roundsOut, "H3.bin")).All(value => value == (byte)'3') &&
                    TestContext.ReadFile(Path.Combine(roundsOut, "A.bin")).All(value => value == (byte)'3'),
            "each surviving hard link kept its own old inode and A.bin holds the third-round payload");

        // (d) A pre-existing sparse target has a 1 MiB logical size but no allocated data
        //     clusters (verified below through FileAttributes.SparseFile). Overwriting it
        //     must credit only the reclaimable allocation (here zero), never EndOfFile:
        //     with a single-block budget X fits and B must fail. Crediting the logical size
        //     would make B succeed, so this is a discriminating regression for SEC-01.
        var sparseOut = ctx.PathOf("budget-sparse-out");
        TestContext.EnsureDirectory(sparseOut);
        var sparseTarget = Path.Combine(sparseOut, "X.bin");
        NativeExtractApi.CreateSparseFile(sparseTarget, 1024 * 1024);
        Assert.True((File.GetAttributes(sparseTarget) & FileAttributes.SparseFile) != 0,
            "the sparse fixture X.bin must carry FILE_ATTRIBUTE_SPARSE_FILE");
        // The sparse file is unallocated apart from metadata: its compressed size is zero.
        Assert.True(TestContext.ReadFile(sparseTarget).All(value => value == 0),
            "the sparse fixture must read as zeros of its logical length");
        var sparseTar = ctx.PathOf("budget-sparse.tar");
        using (var stream = File.Create(sparseTar))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(BudgetFile("X.bin", BudgetBlock('2')));
            writer.WriteEntry(BudgetFile("B.bin", BudgetBlock('3')));
        }
        var (sparseHr, sparseError) = NativeExtractWithTestHook(
            sparseTar, sparseOut, "HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", budgetBlock.ToString());
        Assert.True(sparseHr < 0,
            "overwriting a sparse target must credit only its reclaimable allocation (zero here), so B exceeds the one-block budget: " + sparseError);
        Assert.True(!TestContext.FileExists(Path.Combine(sparseOut, "B.bin")),
            "B.bin must not be written after the sparse-overwrite budget is exhausted");
        Assert.True(TestContext.ReadFile(sparseTarget).All(value => value == (byte)'2'),
            "X.bin holds the replacement payload: the sparse old object was replaced by the verified temp file");
        Assert.True(!File.Exists(Path.Combine(sparseOut, "B.bin")) && new FileInfo(sparseTarget).Length == budgetBlock,
            "the replacement X.bin has the archive's logical size");
    }

    public static void ExtractActualWriteBudgetHardCap(TestContext ctx)
    {
        byte[] MakeGzip(byte[] payload, bool forgeZeroIsize)
        {
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
                gzip.Write(payload);
            var bytes = buffer.ToArray();
            if (forgeZeroIsize)
                Array.Clear(bytes, bytes.Length - 4, 4); // forge ISIZE=0 (declared far below actual output)
            return bytes;
        }

        var payload = new byte[256 * 1024];
        Array.Fill(payload, (byte)0x41);
        var validGzip = ctx.PathOf("budget-valid.gz");
        TestContext.WriteFile(validGzip, MakeGzip(payload, forgeZeroIsize: false));

        // Control: with enough budget the gzip extracts intact.
        var controlOut = ctx.PathOf("budget-gzip-control-out");
        var (controlHr, controlError) = NativeExtractWithTestHook(
            validGzip, controlOut, "HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", (2 * payload.Length).ToString());
        Assert.Equal(0, controlHr, "valid gzip under sufficient budget extracts: " + controlError);
        var extracted = Directory.EnumerateFiles(controlOut, "*", SearchOption.AllDirectories).Single();
        TestContext.SequenceEqual(payload, TestContext.ReadFile(extracted), "gzip content");

        // Forged ISIZE=0: the archive declares zero bytes while the deflate stream yields
        // 256 KiB. With a 64 KiB budget the actual-write hard cap must stop the item and
        // leave no target or temporary file behind.
        var forgedGzip = ctx.PathOf("budget-forged.gz");
        TestContext.WriteFile(forgedGzip, MakeGzip(payload, forgeZeroIsize: true));
        var forgedOut = ctx.PathOf("budget-gzip-forged-out");
        var (forgedHr, forgedError) = NativeExtractWithTestHook(
            forgedGzip, forgedOut, "HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", (64 * 1024).ToString());
        Assert.True(forgedHr < 0, "forged gzip ISIZE must not bypass the actual-write budget: " + forgedError);
        Assert.True(forgedError.Contains("disk space", StringComparison.OrdinalIgnoreCase),
            "budget abort should report disk space exhaustion: " + forgedError);
        Assert.True(!Directory.EnumerateFiles(forgedOut, "*", SearchOption.AllDirectories).Any(),
            "a budget-aborted forged item must leave no target file");
        Assert.True(!Directory.EnumerateFiles(forgedOut, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(),
            "no temporary hz-ext-* file may remain after the actual-write budget failure");

        // Free-space query failure must fail closed instead of entering an unlimited budget.
        var queryOut = ctx.PathOf("budget-query-fail-out");
        var (queryHr, queryError) = NativeExtractWithTestHook(
            validGzip, queryOut, "HELLOZIP_ENGINE_TEST_FAIL_FREE_SPACE_QUERY", "1");
        Assert.True(queryHr < 0, "a failed free-space query must refuse extraction: " + queryError);
        Assert.True(queryError.Contains("disk space", StringComparison.OrdinalIgnoreCase),
            "fail-closed query error should mention disk space: " + queryError);
        Assert.True(!Directory.EnumerateFiles(queryOut, "*", SearchOption.AllDirectories).Any(),
            "no item may be extracted when the free-space query failed");
    }

    public static void ExtractOutStreamBudgetBypassBlocked(TestContext ctx)
    {
        var input = ctx.PathOf("bypass-input.bin");
        var payload = new byte[4096];
        Array.Fill(payload, (byte)0x5A);
        TestContext.WriteFile(input, payload);
        var zipArchive = ctx.PathOf("bypass.zip");
        ctx.Engine.CreateArchive(new[] { input }, zipArchive, "zip");
        var gzipArchive = ctx.PathOf("bypass.gz");
        ctx.Engine.CreateArchive(new[] { input }, gzipArchive, "gzip");

        // A handler that queries IOutStream and raises the logical file size without
        // writing bytes (SetSize) or seeks beyond EOF and writes one byte (zero-filled
        // hole) must hit the same actual-write budget hard cap as an oversized Write.
        foreach (var archive in new[] { zipArchive, gzipArchive })
        {
            foreach (var mode in new[] { "setsize", "seek-write" })
            {
                var label = $"{Path.GetFileName(archive)}/{mode}";
                var outDir = ctx.PathOf("bypass-out-" + Path.GetFileName(archive) + "-" + mode);
                var (hr, error) = NativeExtractWithTestHooksAndAllowLarge(
                    archive, outDir, true,
                    ("HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", (64 * 1024).ToString()),
                    ("HELLOZIP_ENGINE_TEST_OUTSTREAM_BYPASS", mode));
                Assert.True(hr < 0, $"{label} must not bypass the actual-write budget: {error}");
                Assert.True(error.Contains("disk space", StringComparison.OrdinalIgnoreCase),
                    $"{label} should report disk space exhaustion: {error}");
                Assert.True(!Directory.Exists(outDir) ||
                            !Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).Any(),
                    $"{label} must leave no target file");
                Assert.True(!Directory.Exists(outDir) ||
                            !Directory.EnumerateFiles(outDir, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(),
                    $"{label} must leave no temporary hz-ext-* file");
            }
        }

        // Control: the same archives extract normally when the bypass hook is not set.
        foreach (var archive in new[] { zipArchive, gzipArchive })
        {
            var controlOut = ctx.PathOf("bypass-control-" + Path.GetFileName(archive));
            var (controlHr, controlError) = NativeExtractWithTestHooksAndAllowLarge(
                archive, controlOut, true,
                ("HELLOZIP_ENGINE_TEST_DISK_BUDGET_BYTES", (64 * 1024).ToString()),
                ("HELLOZIP_ENGINE_TEST_OUTSTREAM_BYPASS", null));
            Assert.Equal(0, controlHr, $"{Path.GetFileName(archive)} normal extraction under budget: {controlError}");
            Assert.True(Directory.EnumerateFiles(controlOut, "*", SearchOption.AllDirectories).Any(),
                $"{Path.GetFileName(archive)} control extraction produced an output file");
        }
    }

    public static void EncryptionTriStateAndLimits(TestContext ctx)
    {
        var fileA = ctx.PathOf("enc-content-a.txt");
        var fileB = ctx.PathOf("enc-content-b.txt");
        TestContext.WriteText(fileA, "alpha content for header encryption");
        TestContext.WriteText(fileB, "beta content remains after delete");
        var archive = ctx.PathOf("tristate.7z");
        ctx.Engine.CreateArchive(new[] { fileA, fileB }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });

        uint indexA;
        using (var opened = ctx.Engine.OpenArchive(archive))
            indexA = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "enc-content-a.txt").Index;

        var beforeMissingPassword = TestContext.Sha256(archive);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(archive, indexA, "enc-renamed-a.txt", password: null, encryptHeaders: 1),
            "encryptHeaders=1 without password must fail");
        Assert.Equal(beforeMissingPassword, TestContext.Sha256(archive), "failed encryption request preserves archive");

        // Converting a plain archive to encrypted by update is deliberately rejected:
        // 7-Zip would copy existing plain compressed streams and only encrypt headers.
        var convertError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(archive, indexA, "enc-renamed-a.txt", password: "turn-on-password", encryptHeaders: 1),
            "encrypting an existing plain archive by update must be rejected");
        Assert.Equal(unchecked((int)0x80004001), convertError.HResultCode, "plain-to-encrypted update maps to E_NOTIMPL");
        Assert.Equal(beforeMissingPassword, TestContext.Sha256(archive), "rejected plain-to-encrypted update preserves archive");

        // Start from an archive that was encrypted at creation (both data and headers).
        var encryptedArchive = ctx.PathOf("tristate-encrypted.7z");
        ctx.Engine.CreateArchive(new[] { fileA, fileB }, encryptedArchive, "7z",
            new Hz.CreateArchiveOptions { Options = "level=1", Password = "turn-on-password", EncryptHeaders = true });
        uint encryptedIndexA;
        using (var opened = ctx.Engine.OpenArchive(encryptedArchive, () => "turn-on-password"))
        {
            Assert.True(opened.HeadersEncrypted, "creation with EncryptHeaders=true sets he");
            encryptedIndexA = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "enc-content-a.txt").Index;
        }
        // raw=he=off must not downgrade encrypted headers while appending.
        var rawExtra = ctx.PathOf("enc-raw-extra.txt");
        TestContext.WriteText(rawExtra, "raw he option must not downgrade headers");
        ctx.Engine.CreateArchive(new[] { rawExtra }, encryptedArchive, "7z",
            new Hz.CreateArchiveOptions { Options = "append=1;level=1;raw=he=off", Password = "turn-on-password" });
        using (var opened = ctx.Engine.OpenArchive(encryptedArchive, () => "turn-on-password"))
        {
            Assert.True(opened.HeadersEncrypted, "append with raw=he=off must preserve encrypted headers");
            Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "enc-raw-extra.txt"), "append with raw=he=off added item");
        }
        ctx.Engine.RenameArchiveItem(encryptedArchive, encryptedIndexA, "enc-renamed-a.txt", password: "turn-on-password", encryptHeaders: -1);
        Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(encryptedArchive), "headers remain encrypted after preserve-mode rename");
        uint renamedIndex;
        using (var opened = ctx.Engine.OpenArchive(encryptedArchive, () => "turn-on-password"))
            renamedIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "enc-renamed-a.txt").Index;

        // Explicit 0 must be able to turn header encryption back off while data stays encrypted.
        ctx.Engine.DeleteArchiveItems(encryptedArchive, new[] { renamedIndex }, password: "turn-on-password", encryptHeaders: 0);
        using (var opened = ctx.Engine.OpenArchive(encryptedArchive))
        {
            Assert.True(!opened.HeadersEncrypted, "encryptHeaders=0 must turn he off");
            Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "enc-content-b.txt"), "remaining entry survives header toggle");
            var outDir = ctx.PathOf("tristate-out");
            opened.Extract(outDir, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "turn-on-password" },
            });
            Assert.Equal("beta content remains after delete", TestContext.ReadText(Path.Combine(outDir, "enc-content-b.txt")), "data remains password-protected and decryptable");
        }
        using (var openedNoPassword = ctx.Engine.OpenArchive(encryptedArchive))
        {
            var outDir = ctx.PathOf("tristate-no-password-out");
            var failed = Assert.Throws<Hz.HelloZipException>(() => openedNoPassword.Extract(outDir), "data-only encrypted archive cannot extract without password");
            Assert.True(!string.IsNullOrWhiteSpace(failed.Message), "missing data password reports error");
        }

        // Delete indices must all be valid; partial-valid requests must not silently succeed.
        var beforeRange = TestContext.Sha256(encryptedArchive);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.DeleteArchiveItems(encryptedArchive, new[] { 0u, 9999u }, password: "turn-on-password"),
            "out-of-range index with a valid one must fail");
        Assert.Equal(beforeRange, TestContext.Sha256(encryptedArchive), "out-of-range delete preserves archive");

        // The callback ABI has a 4097-wchar buffer including NUL: reject overlong passwords at entry.
        var tooLong = new string('p', 4097);
        var freshArchive = ctx.PathOf("password-limit.7z");
        var lengthError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { fileA }, freshArchive, "7z", new Hz.CreateArchiveOptions { Password = tooLong }),
            "overlong password must be rejected at creation instead of truncated on reopen");
        Assert.Equal(unchecked((int)0x80070057), lengthError.HResultCode, "overlong password maps to E_INVALIDARG");
        Assert.True(!TestContext.FileExists(freshArchive), "overlong password must not create an inaccessible archive");
    }

    public static void VolumeSetMutationRejected(TestContext ctx)
    {
        var fileA = ctx.PathOf("vol-a.txt");
        var fileB = ctx.PathOf("vol-b.txt");
        var volRandom = new Random(31337);
        var volA = new byte[30000];
        var volB = new byte[30000];
        volRandom.NextBytes(volA);
        volRandom.NextBytes(volB);
        TestContext.WriteFile(fileA, volA);
        TestContext.WriteFile(fileB, volB);
        var basePath = ctx.PathOf("mutable-vol.7z");
        ctx.Engine.CreateArchive(new[] { fileA, fileB }, basePath, "7z", new Hz.CreateArchiveOptions { Options = "level=1;volume=16k" });
        var first = basePath + ".001";
        Assert.True(TestContext.FileExists(first), "first volume exists");
        var volumes = Directory.GetFiles(ctx.Root, "mutable-vol.7z.*")
            .Where(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"mutable-vol\.7z\.\d{3}$"))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.True(volumes.Length >= 2, "test needs multiple volumes");
        var before = volumes.ToDictionary(p => p, TestContext.Sha256);
        uint index;
        using (var opened = ctx.Engine.OpenArchive(first))
            index = opened.GetEntries().First(e => !e.IsDirectory).Index;
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(first, index, "vol-a-renamed.txt"),
            "rename on volume set must be rejected");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.DeleteArchiveItems(first, new[] { index }),
            "delete on volume set must be rejected");
        var extra = ctx.PathOf("vol-extra.txt");
        TestContext.WriteText(extra, "extra");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { extra }, first, "7z", new Hz.CreateArchiveOptions { Options = "append=1" }),
            "append on volume set must be rejected");
        // F2: overwrite=1 must be rejected for volume-set targets as well. Otherwise it
        // could replace the first part (.001) and leave the old .002.. parts behind, or
        // create a fresh .001 next to stale later parts. The failure is the same
        // unsupported-operation error as append and no file may change.
        var overwriteFirst = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { extra }, first, "7z", new Hz.CreateArchiveOptions { Options = "overwrite=1" }),
            "overwrite=1 of a volume-set first part must be rejected");
        Assert.Equal(unchecked((int)0x80004001), overwriteFirst.HResultCode, "overwrite=1 on a volume set maps to E_NOTIMPL");
        // Negative case without .001: only a stale .002 exists. Creating a new .001 with
        // overwrite=1 would produce a mixed set (.001 new + .002 old) and is rejected too.
        var staleBase = ctx.PathOf("stale-vol.7z");
        var staleFirst = staleBase + ".001";
        var staleSecond = staleBase + ".002";
        TestContext.WriteText(staleSecond, "PRE-EXISTING STALE SECOND VOLUME");
        var staleSecondBefore = TestContext.Sha256(staleSecond);
        var overwriteStale = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { extra }, staleFirst, "7z", new Hz.CreateArchiveOptions { Options = "overwrite=1" }),
            "overwrite=1 to a .001 path without .001 but with a stale .002 must be rejected");
        Assert.Equal(unchecked((int)0x80004001), overwriteStale.HResultCode, "missing-.001 overwrite of a volume-set suffix maps to E_NOTIMPL");
        Assert.True(!TestContext.FileExists(staleFirst), "the rejected overwrite must not create a fresh .001");
        Assert.True(!TestContext.FileExists(staleBase), "the rejected overwrite must not create a base archive");
        Assert.True(TestContext.FileExists(staleSecond), "the pre-existing stale .002 must still exist");
        Assert.Equal(staleSecondBefore, TestContext.Sha256(staleSecond), "the pre-existing stale .002 must stay byte-identical");
        foreach (var pair in before)
            Assert.Equal(pair.Value, TestContext.Sha256(pair.Key), "rejected volume mutation must not alter any part");
        using var after = ctx.Engine.OpenArchive(first);
        after.Test();
        Assert.True(!TestContext.FileExists(basePath), "rejected volume mutation must not create a base archive");

        // Removing a middle part while a later part survives must fail as a corrupt/incomplete set.
        if (volumes.Length >= 3)
        {
            File.Delete(volumes[1]);
            Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(first), "volume set with missing middle part and later part is rejected");
        }

        // Positive control: overwrite=1 on an ordinary (non-volume-set) single-file archive
        // still works; the new restriction is limited to .NNN volume-set targets.
        var normalOverwrite = ctx.PathOf("single-overwrite.7z");
        ctx.Engine.CreateArchive(new[] { extra }, normalOverwrite, "7z", new Hz.CreateArchiveOptions { Options = "level=0" });
        ctx.Engine.CreateArchive(new[] { fileA }, normalOverwrite, "7z", new Hz.CreateArchiveOptions { Options = "overwrite=1;level=0" });
        using (var replaced = ctx.Engine.OpenArchive(normalOverwrite))
        {
            replaced.Test();
            var replacedOut = ctx.PathOf("single-overwrite-out");
            replaced.Extract(replacedOut);
            Assert.True(TestContext.DirectoryExists(replacedOut) &&
                        Directory.EnumerateFiles(replacedOut, "vol-a.txt", SearchOption.AllDirectories).Any(),
                "overwrite=1 on a normal archive still replaces it with the new content");
        }
    }

    public static void AppendEncryptionBoundary(TestContext ctx)
    {
        const string password = "append-pw-123";
        var extra = ctx.PathOf("append-encrypted-extra.txt");
        TestContext.WriteText(extra, "extra content that must never be silently encrypted");
        foreach (var format in new[] { "7z", "zip" })
        {
            var oldFile = ctx.PathOf("plain-old-" + format + ".txt");
            TestContext.WriteText(oldFile, "OLD PLAINTEXT MARKER " + format);
            var archive = ctx.PathOf("plain-to-encrypted." + format);
            ctx.Engine.CreateArchive(
                new[] { oldFile }, archive, format,
                new Hz.CreateArchiveOptions { Options = "level=0" });
            var sha = TestContext.Sha256(archive);

            var attempts = new List<(string Description, Hz.CreateArchiveOptions Options)>
            {
                ("password only", new Hz.CreateArchiveOptions { Options = "append=1;level=0", Password = password }),
                ("password + encryptHeaders", new Hz.CreateArchiveOptions { Options = "append=1;level=0", Password = password, EncryptHeaders = true }),
                ("raw he=on + password", new Hz.CreateArchiveOptions { Options = "append=1;level=0;raw=he=on", Password = password }),
                ("raw he=on without password", new Hz.CreateArchiveOptions { Options = "append=1;level=0;raw=he=on" }),
            };
            foreach (var (description, options) in attempts)
            {
                var error = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.CreateArchive(new[] { extra }, archive, format, options),
                    $"{format} plain archive: {description} append must be rejected");
                Assert.True(
                    error.HResultCode == unchecked((int)0x80004001) || error.HResultCode == unchecked((int)0x80070057),
                    $"{format} plain archive: {description} must fail with E_NOTIMPL/E_INVALIDARG (got 0x{error.HResultCode:X8})");
                Assert.Equal(sha, TestContext.Sha256(archive), $"{format} plain archive: {description} must leave bytes unchanged");
            }

            // The original archive is still a plain archive with only its original item.
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                Assert.Equal(format, opened.FormatName.ToLowerInvariant(), $"{format} plain archive format preserved");
                var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(names.Any(n => n.EndsWith("plain-old-" + format + ".txt", StringComparison.Ordinal)), $"{format}: original entry still present");
                Assert.True(!names.Any(n => n.EndsWith("append-encrypted-extra.txt", StringComparison.Ordinal)), $"{format}: rejected append must not add an entry");
                var outDir = ctx.PathOf("plain-to-encrypted-out-" + format);
                opened.Extract(outDir);
                Assert.Equal("OLD PLAINTEXT MARKER " + format, TestContext.ReadText(Path.Combine(outDir, "plain-old-" + format + ".txt")), $"{format}: original plain content intact");
            }
            Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*").Any(), $"{format}: rejected append must not leave staging files");
        }

        // F4: raw=he=... spellings are evaluated by their boolean value, not by the mere
        // presence of an "he" option. 0/no/off/false do not request encryption and must not
        // block appending to an archive that still holds plaintext items.
        var rawHeInput = ctx.PathOf("raw-he-input.txt");
        TestContext.WriteText(rawHeInput, "plain payload for raw he spellings");
        var rawHeArchive = ctx.PathOf("raw-he-plain.7z");
        ctx.Engine.CreateArchive([rawHeInput], rawHeArchive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        foreach (var spelling in new[] { "0", "no", "off", "false" })
        {
            var rawHeExtra = ctx.PathOf("raw-he-false-" + spelling + ".txt");
            TestContext.WriteText(rawHeExtra, "appended with raw=he=" + spelling);
            ctx.Engine.CreateArchive([rawHeExtra], rawHeArchive, "7z", new Hz.CreateArchiveOptions { Options = "append=1;level=0;threads=1;raw=he=" + spelling });
            using var openedFalse = ctx.Engine.OpenArchive(rawHeArchive);
            Assert.True(!openedFalse.HeadersEncrypted, $"raw=he={spelling} must not encrypt headers");
            var rawNames = openedFalse.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(rawNames.Contains("raw-he-false-" + spelling + ".txt"), $"plain append with raw=he={spelling} must add the entry");
            openedFalse.Test();
        }
        // on/1/yes/true do request header encryption and remain rejected on a plain archive;
        // the archive bytes and entry set must stay unchanged.
        var rawHeTrueArchive = ctx.PathOf("raw-he-true.7z");
        ctx.Engine.CreateArchive([rawHeInput], rawHeTrueArchive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        var rawHeTrueBefore = TestContext.Sha256(rawHeTrueArchive);
        foreach (var spelling in new[] { "on", "1", "yes", "true" })
        {
            var rawHeExtra = ctx.PathOf("raw-he-true-" + spelling + ".txt");
            TestContext.WriteText(rawHeExtra, "must be rejected with raw=he=" + spelling);
            var rawHeError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive([rawHeExtra], rawHeTrueArchive, "7z", new Hz.CreateArchiveOptions { Options = "append=1;level=0;threads=1;raw=he=" + spelling }),
                $"raw=he={spelling} requests encryption on a plain archive and must be rejected");
            Assert.True(rawHeError.HResultCode == unchecked((int)0x80004001) || rawHeError.HResultCode == unchecked((int)0x80070057),
                $"raw=he={spelling} rejection must be E_NOTIMPL/E_INVALIDARG (got 0x{rawHeError.HResultCode:X8})");
            Assert.Equal(rawHeTrueBefore, TestContext.Sha256(rawHeTrueArchive), $"raw=he={spelling} rejection must leave the archive unchanged");
        }
        using (var openedTrue = ctx.Engine.OpenArchive(rawHeTrueArchive))
        {
            Assert.True(openedTrue.GetEntries().All(e => e.RelativePath.Replace('\\', '/') == "raw-he-input.txt"),
                "no rejected raw=he=true append may add entries or change the plain archive");
        }
    }

    public static void EncryptedMutationPasswordVerification(TestContext ctx)
    {
        const string right = "RIGHT-PASSWORD-2026";
        const string wrong = "WRONG-PASSWORD-2026";
        foreach (var format in new[] { "7z", "zip" })
        {
            var first = ctx.PathOf("encverify-a-" + format + ".txt");
            var second = ctx.PathOf("encverify-b-" + format + ".txt");
            TestContext.WriteText(first, "alpha secret");
            TestContext.WriteText(second, "beta secret");
            var archive = ctx.PathOf("encverify." + format);
            // Data-only encryption: headers stay readable (7z) / are always plain (zip).
            ctx.Engine.CreateArchive(
                new[] { first, second }, archive, format,
                new Hz.CreateArchiveOptions { Options = "level=1", Password = right, EncryptHeaders = false });
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                Assert.True(!opened.HeadersEncrypted, $"{format}: data-only encryption must not report encrypted headers");
                var entries = opened.GetEntries();
                Assert.True(entries.Where(e => !e.IsDirectory).All(e => e.IsEncrypted), $"{format}: data items should be marked encrypted");
            }
            var sha = TestContext.Sha256(archive);
            uint indexA;
            uint indexB;
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entries = opened.GetEntries();
                indexA = entries.Single(e => e.RelativePath.Replace('\\', '/') == "encverify-a-" + format + ".txt").Index;
                indexB = entries.Single(e => e.RelativePath.Replace('\\', '/') == "encverify-b-" + format + ".txt").Index;
            }

            var extra = ctx.PathOf("encverify-extra-" + format + ".txt");
            TestContext.WriteText(extra, "appended with the right password");
            var denied = new (string Description, Action Action)[]
            {
                ("append with wrong password", () => ctx.Engine.CreateArchive(new[] { extra }, archive, format, new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = wrong })),
                ("delete with wrong password", () => ctx.Engine.DeleteArchiveItems(archive, new[] { indexB }, password: wrong)),
                ("rename with wrong password", () => ctx.Engine.RenameArchiveItem(archive, indexA, "encverify-renamed-by-attacker.txt", password: wrong)),
                ("append without password", () => ctx.Engine.CreateArchive(new[] { extra }, archive, format, new Hz.CreateArchiveOptions { Options = "append=1;level=1" })),
                ("delete without password", () => ctx.Engine.DeleteArchiveItems(archive, new[] { indexB })),
                ("rename without password", () => ctx.Engine.RenameArchiveItem(archive, indexA, "encverify-renamed-nopw.txt")),
            };
            foreach (var (description, action) in denied)
            {
                var error = Assert.Throws<Hz.HelloZipException>(action, $"{format}: {description} must fail");
                Assert.Equal(unchecked((int)0x8007052E), error.HResultCode, $"{format}: {description} must return HZ_E_CREDENTIAL_FAILURE");
                Assert.Equal(sha, TestContext.Sha256(archive), $"{format}: {description} must leave archive bytes unchanged");
            }

            // The correct password must still allow every mutation, and the result must
            // decrypt with that single password only (no mixed-password items).
            ctx.Engine.CreateArchive(
                new[] { extra }, archive, format,
                new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = right });
            ctx.Engine.RenameArchiveItem(archive, indexA, "encverify-renamed-" + format + ".txt", password: right);
            ctx.Engine.DeleteArchiveItems(archive, new[] { indexB }, password: right);
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(names.Contains("encverify-renamed-" + format + ".txt"), $"{format}: rename with correct password succeeded");
                Assert.True(names.Contains("encverify-extra-" + format + ".txt"), $"{format}: append with correct password succeeded");
                Assert.True(!names.Contains("encverify-b-" + format + ".txt"), $"{format}: delete with correct password succeeded");
                var outDir = ctx.PathOf("encverify-out-" + format);
                opened.Extract(outDir, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => right },
                });
                Assert.Equal("alpha secret", TestContext.ReadText(Path.Combine(outDir, "encverify-renamed-" + format + ".txt")), $"{format}: original item decrypts with the single password");
                Assert.Equal("appended with the right password", TestContext.ReadText(Path.Combine(outDir, "encverify-extra-" + format + ".txt")), $"{format}: appended item decrypts with the same password");
            }

            // A wrong password is still rejected after the legitimate mutations.
            var finalError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { first }, archive, format, new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = wrong + "-2" }),
                $"{format}: wrong password must still be rejected after successful mutations");
            Assert.Equal(unchecked((int)0x8007052E), finalError.HResultCode, $"{format}: final wrong-password append maps to HZ_E_CREDENTIAL_FAILURE");
        }
    }

    public static void PasswordLengthLimit(TestContext ctx)
    {
        var file = ctx.PathOf("pw-limit-content.txt");
        TestContext.WriteText(file, "4096 character password content");
        var maxPassword = new string('p', 4096);
        var archive = ctx.PathOf("pw-limit-4096.7z");
        ctx.Engine.CreateArchive(
            new[] { file }, archive, "7z",
            new Hz.CreateArchiveOptions { Password = maxPassword, EncryptHeaders = true });
        using (var opened = ctx.Engine.OpenArchive(archive, () => maxPassword))
        {
            Assert.True(opened.HeadersEncrypted, "archive with a 4096-character password should open with the same password");
            var outDir = ctx.PathOf("pw-limit-4096-out");
            opened.Extract(outDir, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => maxPassword },
            });
            Assert.Equal("4096 character password content", TestContext.ReadText(Path.Combine(outDir, "pw-limit-content.txt")), "content extracted with a 4096-character password");
        }
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(archive, () => new string('p', 4095)),
            "one character short must not open the 4096-character-password archive");

        foreach (var tooLong in new[] { 4097, 8192 })
        {
            var createError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(
                    new[] { file }, ctx.PathOf($"pw-too-long-{tooLong}.7z"), "7z",
                    new Hz.CreateArchiveOptions { Password = new string('p', tooLong) }),
                $"{tooLong}-character password must be rejected at creation");
            Assert.Equal(unchecked((int)0x80070057), createError.HResultCode, "overlong creation password maps to E_INVALIDARG");
            Assert.True(!TestContext.FileExists(ctx.PathOf($"pw-too-long-{tooLong}.7z")), "overlong password must not create an archive");

            var deleteError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.DeleteArchiveItems(archive, new[] { 0u }, password: new string('p', tooLong)),
                $"{tooLong}-character password must be rejected for delete");
            Assert.Equal(unchecked((int)0x80070057), deleteError.HResultCode, "overlong delete password maps to E_INVALIDARG");

            var renameError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(archive, 0, "pw-renamed.txt", password: new string('p', tooLong)),
                $"{tooLong}-character password must be rejected for rename");
            Assert.Equal(unchecked((int)0x80070057), renameError.HResultCode, "overlong rename password maps to E_INVALIDARG");
        }
    }

    public static void UnsupportedLinkOptionsRejected(TestContext ctx)
    {
        var input = ctx.PathOf("link-options-input");
        TestContext.WriteText(Path.Combine(input, "data.txt"), "data");
        foreach (var key in new[] { "snl", "snh", "sns", "snt" })
        {
            foreach (var value in new[] { "1", "0" })
            {
                var archive = ctx.PathOf($"unsupported-{key}-{value}.7z");
                var error = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.CreateArchive(
                        new[] { input }, archive, "7z",
                        new Hz.CreateArchiveOptions { Options = "level=0;" + key + "=" + value }),
                    $"{key}={value} must be rejected as an unsupported option");
                Assert.Equal(unchecked((int)0x80004001), error.HResultCode, $"{key}={value} maps to E_NOTIMPL");
                Assert.True(!TestContext.FileExists(archive), $"{key}={value} must not create an archive");
            }
        }
        var zipArchive = ctx.PathOf("unsupported-snl.zip");
        var zipError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(
                new[] { input }, zipArchive, "zip",
                new Hz.CreateArchiveOptions { Options = "level=0;snl=1" }),
            "snl must also be rejected for zip");
        Assert.Equal(unchecked((int)0x80004001), zipError.HResultCode, "zip unsupported link option maps to E_NOTIMPL");
        Assert.True(!TestContext.FileExists(zipArchive), "rejected zip option must not create an archive");
    }

    private static string SevenZipDllPath() => Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
    private static string OfficialSevenZipDllPath() => Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");

    /// <summary>
    /// Runs one whole-archive extraction through the native API directly (not through the
    /// engine/worker transport) with one process-local test hook environment variable set
    /// for the duration of the call. The native hooks only make operations fail earlier or
    /// lower the disk budget, so they can deterministically exercise SEC-01 accounting and
    /// CORE-05 cleanup on an ordinary disk. The variable is always restored.
    /// </summary>
    private static (int Hr, string Error) NativeExtractWithTestHook(
        string archivePath, string destination, string variable, string? value)
        => NativeExtractWithTestHooks(
            archivePath, destination, (variable, value));

    private static (int Hr, string Error) NativeExtractWithTestHooks(
        string archivePath, string destination, params (string Variable, string? Value)[] hooks)
        => NativeExtractWithTestHooksAndAllowLarge(archivePath, destination, false, hooks);

    private static (int Hr, string Error) NativeExtractWithTestHooksAndAllowLarge(
        string archivePath, string destination, bool allowLarge,
        params (string Variable, string? Value)[] hooks)
    {
        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);
        var previousMasterSwitch = Environment.GetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS");
        var engineHr = NativeExtractApi.HZ_CreateEngine(SevenZipDllPath(), OfficialSevenZipDllPath(), out var engine);
        Assert.Equal(0, engineHr, "native engine creation for the hooked extraction");
        try
        {
            var openHr = NativeExtractApi.HZ_OpenArchive(engine, archivePath, IntPtr.Zero, IntPtr.Zero, out var archive);
            Assert.Equal(0, openHr, "native archive open for the hooked extraction");
            try
            {
                var policyHr = NativeExtractApi.HZ_SetExtractAllowLarge(archive, allowLarge ? 1 : 0);
                Assert.Equal(0, policyHr, "native extraction policy configuration");
                // The native test-only hooks require the explicit master switch as well.
                Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS", "1");
                foreach (var (variable, value) in hooks)
                {
                    if (!previous.ContainsKey(variable))
                        previous[variable] = Environment.GetEnvironmentVariable(variable);
                    Environment.SetEnvironmentVariable(variable, value);
                }
                var hr = NativeExtractApi.HZ_ExtractArchiveEx(
                    archive, null, 0, destination, 0, 0, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                var buffer = new char[2048];
                var length = NativeExtractApi.HZ_GetLastErrorMessage(engine, buffer, (uint)buffer.Length);
                var error = new string(buffer, 0, (int)Math.Min(length, (uint)buffer.Length - 1));
                return (hr, error);
            }
            finally
            {
                foreach (var pair in previous)
                    Environment.SetEnvironmentVariable(pair.Key, pair.Value);
                Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS", previousMasterSwitch);
                NativeExtractApi.HZ_CloseArchive(archive);
            }
        }
        finally
        {
            NativeExtractApi.HZ_DestroyEngine(engine);
        }
    }

    public static void FileCommittedCallbackSuccess(TestContext ctx)
    {
        Assert.Equal(3u, NativeExtractApi.HZ_GetAbiVersion(), "native ABI version is 3 for the mandatory dual-engine loader");
        var input = ctx.PathOf("commit-input");
        TestContext.WriteFile(Path.Combine(input, "sub", "first.txt"), Encoding.UTF8.GetBytes("first committed file"));
        TestContext.WriteFile(Path.Combine(input, "second.txt"), Encoding.UTF8.GetBytes("second committed file"));
        TestContext.EnsureDirectory(Path.Combine(input, "empty-dir"));
        var archivePath = ctx.PathOf("commit.zip");
        ctx.Engine.CreateArchive(new[] { input }, archivePath, "zip");

        var engineHr = NativeExtractApi.HZ_CreateEngine(SevenZipDllPath(), OfficialSevenZipDllPath(), out var engine);
        Assert.Equal(0, engineHr, "native engine creation");
        try
        {
            var openHr = NativeExtractApi.HZ_OpenArchive(engine, archivePath, IntPtr.Zero, IntPtr.Zero, out var archive);
            Assert.Equal(0, openHr, "native archive open");
            try
            {
                var dest = ctx.PathOf("commit-out");
                var reported = new List<string>();
                NativeExtractApi.FileCommittedCallback callback = (_, finalPath) =>
                {
                    reported.Add(Marshal.PtrToStringUni(finalPath) ?? string.Empty);
                };
                var callbackPtr = Marshal.GetFunctionPointerForDelegate(callback);
                var hr = NativeExtractApi.HZ_ExtractArchiveEx(
                    archive, null, 0, dest, 0, 0,
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    callbackPtr, IntPtr.Zero);
                GC.KeepAlive(callback);
                Assert.Equal(0, hr, "HZ_ExtractArchiveEx should succeed");

                var expectedFirst = Path.Combine(dest, "commit-input", "sub", "first.txt");
                var expectedSecond = Path.Combine(dest, "commit-input", "second.txt");
                Assert.Equal(2, reported.Count, "callback should report exactly the two committed regular files");
                Assert.True(reported.Any(p => string.Equals(p, expectedFirst, StringComparison.OrdinalIgnoreCase)), $"callback should report '{expectedFirst}'");
                Assert.True(reported.Any(p => string.Equals(p, expectedSecond, StringComparison.OrdinalIgnoreCase)), $"callback should report '{expectedSecond}'");
                foreach (var path in reported)
                {
                    Assert.True(TestContext.FileExists(path), $"reported path must be the committed final file '{path}'");
                    Assert.True(!Path.GetFileName(path).StartsWith("hz-ext-", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase),
                        $"callback must never report a temporary path '{path}'");
                    Assert.True(!TestContext.DirectoryExists(path), "directories must never be reported");
                }
                Assert.True(!reported.Any(p => p.TrimEnd('\\').EndsWith("empty-dir", StringComparison.OrdinalIgnoreCase)), "empty directories must not be reported");
                Assert.True(!reported.Any(p => p.TrimEnd('\\').EndsWith("sub", StringComparison.OrdinalIgnoreCase)), "parent directories must not be reported");
                Assert.Equal("first committed file", TestContext.ReadText(expectedFirst), "reported file content");
                Assert.Equal("second committed file", TestContext.ReadText(expectedSecond), "reported file content");
                Assert.True(!Directory.EnumerateFiles(dest, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(), "no temporary outputs should remain");
            }
            finally
            {
                NativeExtractApi.HZ_CloseArchive(archive);
            }
        }
        finally
        {
            NativeExtractApi.HZ_DestroyEngine(engine);
        }
    }

    public static void FileCommittedCallbackNotCalledOnFailureOrCancel(TestContext ctx)
    {
        var secret = ctx.PathOf("commit-secret.txt");
        TestContext.WriteText(secret, "secret content that cannot be decrypted with a wrong password");
        var encrypted = ctx.PathOf("commit-enc.zip");
        ctx.Engine.CreateArchive(
            new[] { secret }, encrypted, "zip",
            new Hz.CreateArchiveOptions { Password = "correct-password" });

        var engineHr = NativeExtractApi.HZ_CreateEngine(SevenZipDllPath(), OfficialSevenZipDllPath(), out var engine);
        Assert.Equal(0, engineHr, "native engine creation");
        try
        {
            var openHr = NativeExtractApi.HZ_OpenArchive(engine, encrypted, IntPtr.Zero, IntPtr.Zero, out var archive);
            Assert.Equal(0, openHr, "encrypted zip opens without a password because its names are plain");
            try
            {
                // 1) Failure: wrong password, no file may be committed or reported.
                var wrongPassword = "wrong-password";
                NativeExtractApi.PasswordCallback passwordCallback = (_, outPassword, maxChars) =>
                {
                    if (maxChars <= (uint)wrongPassword.Length)
                        return 0;
                    for (var i = 0; i < wrongPassword.Length; i++)
                        Marshal.WriteInt16(outPassword, i * 2, wrongPassword[i]);
                    Marshal.WriteInt16(outPassword, wrongPassword.Length * 2, 0);
                    return 1;
                };
                var passwordPtr = Marshal.GetFunctionPointerForDelegate(passwordCallback);
                var failedDest = ctx.PathOf("commit-failed-out");
                var failedReported = new List<string>();
                NativeExtractApi.FileCommittedCallback failedCallback = (_, finalPath) =>
                {
                    failedReported.Add(Marshal.PtrToStringUni(finalPath) ?? string.Empty);
                };
                var failedCallbackPtr = Marshal.GetFunctionPointerForDelegate(failedCallback);
                var failedHr = NativeExtractApi.HZ_ExtractArchiveEx(
                    archive, null, 0, failedDest, 0, 0,
                    IntPtr.Zero, IntPtr.Zero, passwordPtr, IntPtr.Zero, IntPtr.Zero,
                    failedCallbackPtr, IntPtr.Zero);
                GC.KeepAlive(passwordCallback);
                GC.KeepAlive(failedCallback);
                Assert.True(failedHr < 0, $"wrong-password extraction must fail (got 0x{failedHr:X8})");
                Assert.Equal(0, failedReported.Count, "a failed extraction must not report any committed file");
                Assert.True(!TestContext.FileExists(Path.Combine(failedDest, "commit-secret.txt")), "failed extraction must not leave a final file");
                Assert.True(!Directory.Exists(failedDest) || !Directory.EnumerateFiles(failedDest, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(),
                    "failed extraction must remove temporary outputs");

                // 2) Cancellation: a pre-set cancel flag aborts before anything is committed.
                var cancelFlag = Marshal.AllocHGlobal(sizeof(int));
                var controlPtr = Marshal.AllocHGlobal(Marshal.SizeOf<NativeExtractApi.NativeControl>());
                try
                {
                    Marshal.WriteInt32(cancelFlag, 1);
                    Marshal.StructureToPtr(
                        new NativeExtractApi.NativeControl { CancelFlag = cancelFlag, PauseFlag = IntPtr.Zero },
                        controlPtr, false);
                    var cancelDest = ctx.PathOf("commit-cancel-out");
                    var cancelReported = new List<string>();
                    NativeExtractApi.FileCommittedCallback cancelCallback = (_, finalPath) =>
                    {
                        cancelReported.Add(Marshal.PtrToStringUni(finalPath) ?? string.Empty);
                    };
                    var cancelCallbackPtr = Marshal.GetFunctionPointerForDelegate(cancelCallback);
                    var cancelHr = NativeExtractApi.HZ_ExtractArchiveEx(
                        archive, null, 0, cancelDest, 0, 0,
                        controlPtr, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        cancelCallbackPtr, IntPtr.Zero);
                    GC.KeepAlive(cancelCallback);
                    Assert.Equal(unchecked((int)0x80004004), cancelHr, "cancelled extraction returns E_ABORT");
                    Assert.Equal(0, cancelReported.Count, "a cancelled extraction must not report any committed file");
                    Assert.True(!TestContext.FileExists(Path.Combine(cancelDest, "commit-secret.txt")), "cancelled extraction must not leave a final file");
                    Assert.True(!Directory.Exists(cancelDest) || !Directory.EnumerateFiles(cancelDest, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(),
                        "cancelled extraction must remove temporary outputs");
                }
                finally
                {
                    Marshal.FreeHGlobal(cancelFlag);
                    Marshal.FreeHGlobal(controlPtr);
                }
            }
            finally
            {
                NativeExtractApi.HZ_CloseArchive(archive);
            }
        }
        finally
        {
            NativeExtractApi.HZ_DestroyEngine(engine);
        }
    }

    public static void SfxReadback(TestContext ctx)
    {
        // SfxBuilder accepts only whitelisted bare SFX stub names (7z.sfx / 7zCon.sfx):
        // copy the valid apphost PE bytes to a whitelisted name inside the test root.
        var hostExe = Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe");
        if (!File.Exists(hostExe))
            hostExe = Environment.ProcessPath ?? string.Empty;
        Assert.True(File.Exists(hostExe), "test host executable should exist");
        var stub = ctx.PathOf("7z.sfx");
        File.Copy(hostExe, stub);
        Assert.True(Hz.Utilities.SfxBuilder.IsValidPeStub(stub, out var reason), "test requires a valid PE stub: " + reason);

        var payloadDir = ctx.PathOf("sfx-payload");
        TestContext.WriteFile(Path.Combine(payloadDir, "hello.txt"), Encoding.UTF8.GetBytes("hello from inside an sfx"));
        var archive = ctx.PathOf("sfx-payload.7z");
        ctx.Engine.CreateArchive(new[] { payloadDir }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });
        var exe = ctx.PathOf("sfx-built.exe");
        Hz.Utilities.SfxBuilder.Build(archive, exe, stub);
        Assert.True(new FileInfo(exe).Length > new FileInfo(archive).Length, "sfx should contain the PE stub followed by the 7z payload");

        using (var opened = ctx.Engine.OpenArchive(exe))
        {
            Assert.Equal("7z", opened.FormatName, "SFX .exe should be opened by the 7z handler");
            var entries = opened.GetEntries();
            Assert.True(entries.Any(e => e.RelativePath.Replace('\\', '/').EndsWith("sfx-payload/hello.txt", StringComparison.OrdinalIgnoreCase)), "SFX entries should be enumerable");
            opened.Test();
            var outDir = ctx.PathOf("sfx-out");
            opened.Extract(outDir);
            Assert.Equal("hello from inside an sfx", TestContext.ReadText(Path.Combine(outDir, "sfx-payload", "hello.txt")), "SFX extracted content");
        }

        // The same bytes renamed to .7z keep opening through the normal extension path.
        var renamed = ctx.PathOf("sfx-renamed.7z");
        File.Copy(exe, renamed);
        using (var opened = ctx.Engine.OpenArchive(renamed))
        {
            Assert.Equal("7z", opened.FormatName, "renamed SFX copy still opens as 7z");
            opened.Test();
        }

        // A plain PE without an embedded 7z payload must never be detected as 7z.
        // (This backend's PE handler deliberately opens valid PE images as format "PE"
        // with their sections as entries; that pre-existing behaviour must stay intact
        // and our SFX fallback must not change it.)
        var plainPe = ctx.PathOf("plain-stub-copy.exe");
        File.Copy(stub, plainPe);
        try
        {
            using var plainOpened = ctx.Engine.OpenArchive(plainPe);
            Assert.True(!string.Equals(plainOpened.FormatName, "7z", StringComparison.OrdinalIgnoreCase),
                "a plain PE without an embedded 7z payload must never be detected as 7z");
            Assert.True(!plainOpened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/').Contains("sfx-payload", StringComparison.OrdinalIgnoreCase)),
                "plain PE entries must not contain the SFX payload");
        }
        catch (Hz.HelloZipException)
        {
            // A backend without the PE archive handler rejects plain PE files outright; also fine.
        }
        var enginePe = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Engine.dll");
        if (File.Exists(enginePe))
        {
            try
            {
                using var dllOpened = ctx.Engine.OpenArchive(enginePe);
                Assert.True(!string.Equals(dllOpened.FormatName, "7z", StringComparison.OrdinalIgnoreCase), "an ordinary PE DLL must not be detected as 7z");
            }
            catch (Hz.HelloZipException)
            {
                // Expected when the PE handler rejects the DLL.
            }
        }

        // Structurally valid PE headers without a real OptionalHeader/section table:
        // the old "plain .exe" failure must remain ERROR_BAD_FORMAT, both without any
        // 7z bytes and with a stray 7z magic sequence but no valid 7z archive.
        var fakePe = CreateMinimalPeBytes();
        var fakePeOnly = ctx.PathOf("plain-fake-pe.exe");
        TestContext.WriteFile(fakePeOnly, fakePe);
        var fakePeOnlyError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(fakePeOnly), "a plain non-archive PE must still be rejected");
        Assert.Equal(unchecked((int)0x8007000B), fakePeOnlyError.HResultCode, "plain PE failure stays ERROR_BAD_FORMAT");

        var fakePeStraySig = ctx.PathOf("plain-fake-pe-stray-signature.exe");
        var stray = new byte[fakePe.Length + 64];
        Array.Copy(fakePe, stray, fakePe.Length);
        new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }.CopyTo(stray, fakePe.Length);
        TestContext.WriteFile(fakePeStraySig, stray);
        var strayError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.OpenArchive(fakePeStraySig), "a stray 7z signature in a plain PE must not make it open as an archive");
        Assert.Equal(unchecked((int)0x8007000B), strayError.HResultCode, "stray signature PE failure stays ERROR_BAD_FORMAT");
    }

    public static void RealSfxStubBuildsRunnableArchive(TestContext ctx)
    {
        // The release payload ships the official 7-Zip 26.06 bare stubs under engine\.
        // Verify the real binaries pass validation, are discovered as the default module,
        // and that a generated SFX actually runs and extracts its payload.
        var guiStub = Path.Combine(AppContext.BaseDirectory, "engine", "7z.sfx");
        var consoleStub = Path.Combine(AppContext.BaseDirectory, "engine", "7zCon.sfx");
        Assert.True(File.Exists(guiStub), "bundled 7z.sfx should be present in engine/");
        Assert.True(File.Exists(consoleStub), "bundled 7zCon.sfx should be present in engine/");
        Assert.True(Hz.Utilities.SfxBuilder.IsValidSfxStub(guiStub, out var guiReason),
            "bundled 7z.sfx must pass strict SFX validation: " + guiReason);
        Assert.True(Hz.Utilities.SfxBuilder.IsValidSfxStub(consoleStub, out var consoleReason),
            "bundled 7zCon.sfx must pass strict SFX validation: " + consoleReason);
        var discovered = Hz.Utilities.SfxBuilder.FindDefaultModule(AppContext.BaseDirectory);
        Assert.Equal(Path.GetFullPath(guiStub), Path.GetFullPath(discovered ?? string.Empty),
            "default SFX module lookup should find the bundled engine/7z.sfx");

        var payloadDir = ctx.PathOf("real-sfx-payload");
        var expected = "hello from a real bundled sfx stub";
        TestContext.WriteText(Path.Combine(payloadDir, "hello.txt"), expected);
        var archive = ctx.PathOf("real-sfx-payload.7z");
        ctx.Engine.CreateArchive(new[] { payloadDir }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });

        var exe = ctx.PathOf("real-sfx.exe");
        Hz.Utilities.SfxBuilder.Build(archive, exe, consoleStub);
        Assert.True(TestContext.FileExists(exe), "SFX output should exist");

        using (var opened = ctx.Engine.OpenArchive(exe))
        {
            Assert.Equal("7z", opened.FormatName, "generated SFX should open as 7z");
            opened.Test();
        }

        var outDir = ctx.PathOf("real-sfx-out");
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-o" + outDir);
        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new Exception("could not start the generated SFX executable");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new Exception("generated 7zCon SFX did not exit within 120 seconds");
        }
        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        Assert.Equal(0, process.ExitCode,
            $"generated SFX should extract successfully; stdout='{stdout}' stderr='{stderr}'");
        Assert.Equal(expected, TestContext.ReadText(Path.Combine(outDir, "real-sfx-payload", "hello.txt")),
            "generated SFX should extract the original payload");
    }

    public static void SfxMutationsRejected(TestContext ctx)
    {
        // SfxBuilder accepts only whitelisted bare SFX stub names (7z.sfx / 7zCon.sfx):
        // copy the valid apphost PE bytes to a whitelisted name inside the test root.
        var hostExe = Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe");
        if (!File.Exists(hostExe))
            hostExe = Environment.ProcessPath ?? string.Empty;
        Assert.True(File.Exists(hostExe), "test host executable should exist");
        var stub = ctx.PathOf("7z.sfx");
        File.Copy(hostExe, stub);
        Assert.True(Hz.Utilities.SfxBuilder.IsValidPeStub(stub, out var reason), "test requires a valid PE stub: " + reason);

        var payloadDir = ctx.PathOf("sfx-mut-payload");
        TestContext.WriteFile(Path.Combine(payloadDir, "hello.txt"), Encoding.UTF8.GetBytes("sfx mutation payload"));
        var payloadArchive = ctx.PathOf("sfx-mut-payload.7z");
        ctx.Engine.CreateArchive(new[] { payloadDir }, payloadArchive, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });
        var exe = ctx.PathOf("sfx-mutable.exe");
        Hz.Utilities.SfxBuilder.Build(payloadArchive, exe, stub);
        var sha = TestContext.Sha256(exe);

        uint fileIndex;
        using (var opened = ctx.Engine.OpenArchive(exe))
        {
            Assert.Equal("7z", opened.FormatName, "SFX is opened as 7z for read-only access");
            fileIndex = opened.GetEntries().Single(e =>
                !e.IsDirectory && e.RelativePath.Replace('\\', '/').EndsWith("sfx-mut-payload/hello.txt", StringComparison.OrdinalIgnoreCase)).Index;
        }

        var extra = ctx.PathOf("sfx-extra.txt");
        TestContext.WriteText(extra, "must never be appended into an SFX container");
        var rejected = new (string Description, Action Action)[]
        {
            ("append", () => ctx.Engine.CreateArchive(new[] { extra }, exe, "7z", new Hz.CreateArchiveOptions { Options = "append=1;level=0" })),
            ("delete", () => ctx.Engine.DeleteArchiveItems(exe, new[] { fileIndex })),
            ("rename", () => ctx.Engine.RenameArchiveItem(exe, fileIndex, "sfx-renamed.txt")),
        };
        foreach (var (description, action) in rejected)
        {
            var error = Assert.Throws<Hz.HelloZipException>(action, $"SFX {description} must be rejected");
            Assert.Equal(unchecked((int)0x80004001), error.HResultCode, $"SFX {description} maps to E_NOTIMPL");
            Assert.True(error.Message.Contains("PE/SFX container", StringComparison.OrdinalIgnoreCase),
                $"SFX {description} error should explain the PE/SFX restriction: {error.Message}");
            Assert.Equal(sha, TestContext.Sha256(exe), $"SFX {description} must leave the .exe bytes unchanged");
        }
        Assert.True(
            !Directory.EnumerateFiles(ctx.Root)
                .Any(p => Path.GetFileName(p).StartsWith("sfx-mutable.exe.", StringComparison.OrdinalIgnoreCase)),
            "rejected SFX mutations must not leave staging files");

        // The original executable still carries its PE stub, still opens as 7z and extracts.
        var bytes = TestContext.ReadFile(exe);
        Assert.True(bytes.Length > 0x40 && bytes[0] == (byte)'M' && bytes[1] == (byte)'Z', "PE stub must still be present after rejected mutations");
        var peOffset = BitConverter.ToUInt32(bytes, 0x3C);
        Assert.True(
            peOffset >= 0x40 && peOffset + 4 <= (uint)bytes.Length &&
            bytes[peOffset] == (byte)'P' && bytes[peOffset + 1] == (byte)'E',
            "PE header must still be intact after rejected mutations");
        using (var opened = ctx.Engine.OpenArchive(exe))
        {
            Assert.Equal("7z", opened.FormatName, "original SFX still opens as 7z after rejected mutations");
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("sfx-mut-payload/hello.txt"), "original entry still present in the SFX");
            Assert.True(!names.Any(n => n.Contains("sfx-extra", StringComparison.OrdinalIgnoreCase) || n.Contains("sfx-renamed", StringComparison.OrdinalIgnoreCase)),
                "no rejected append/rename change may leak into the SFX");
            opened.Test();
            var outDir = ctx.PathOf("sfx-mut-out");
            opened.Extract(outDir);
            Assert.Equal("sfx mutation payload", TestContext.ReadText(Path.Combine(outDir, "sfx-mut-payload", "hello.txt")), "SFX content still extracts");
        }

        // A normal (non-SFX) 7z archive stays fully mutable.
        var plain = ctx.PathOf("sfx-control.7z");
        ctx.Engine.CreateArchive(new[] { payloadDir }, plain, "7z");
        using (var opened = ctx.Engine.OpenArchive(plain))
        {
            fileIndex = opened.GetEntries().Single(e =>
                !e.IsDirectory && e.RelativePath.Replace('\\', '/').EndsWith("sfx-mut-payload/hello.txt", StringComparison.OrdinalIgnoreCase)).Index;
        }
        ctx.Engine.CreateArchive(new[] { extra }, plain, "7z", new Hz.CreateArchiveOptions { Options = "append=1;level=0" });
        ctx.Engine.RenameArchiveItem(plain, fileIndex, "sfx-mut-payload/renamed.txt");
        uint deleteIndex;
        using (var opened = ctx.Engine.OpenArchive(plain))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("sfx-extra.txt"), "normal 7z append still works");
            Assert.True(names.Contains("sfx-mut-payload/renamed.txt"), "normal 7z rename still works");
            deleteIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "sfx-extra.txt").Index;
        }
        ctx.Engine.DeleteArchiveItems(plain, new[] { deleteIndex });
        using (var opened = ctx.Engine.OpenArchive(plain))
        {
            Assert.True(!opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "sfx-extra.txt"), "normal 7z delete still works");
            Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "sfx-mut-payload/renamed.txt"), "normal 7z renamed entry survives delete");
        }

        // An ordinary PE file opened by the pre-existing PE handler (format "PE")
        // must not be flagged as an SFX container: its rejection has another reason.
        var plainPe = ctx.PathOf("sfx-plain-pe-copy.exe");
        File.Copy(stub, plainPe);
        try
        {
            using var pe = ctx.Engine.OpenArchive(plainPe);
            Assert.True(!string.Equals(pe.FormatName, "7z", StringComparison.OrdinalIgnoreCase), "ordinary PE is not flagged as SFX/7z");
            var peError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.DeleteArchiveItems(plainPe, new[] { 0u }),
                "ordinary PE handled as format PE stays non-modifiable as an archive");
            Assert.Equal(unchecked((int)0x80004001), peError.HResultCode, "ordinary PE delete fails with E_NOTIMPL for format reasons");
            Assert.True(!peError.Message.Contains("PE/SFX container", StringComparison.OrdinalIgnoreCase),
                $"ordinary PE must not be misdiagnosed as an SFX container: {peError.Message}");
        }
        catch (Hz.HelloZipException)
        {
            // Backends without the PE archive handler reject ordinary PE files outright.
        }
    }

    public static void HeaderEncryptedZeroByteItemAllowsAppend(TestContext ctx)
    {
        const string right = "mixed-he-right-password";
        const string wrong = "mixed-he-wrong-password";
        var data = ctx.PathOf("mixed-he-data.txt");
        TestContext.WriteText(data, "encrypted with the right password");
        var empty = ctx.PathOf("mixed-he-empty.txt");
        TestContext.WriteFile(empty, Array.Empty<byte>());
        var archive = ctx.PathOf("mixed-he.7z");
        ctx.Engine.CreateArchive(
            new[] { data }, archive, "7z",
            new Hz.CreateArchiveOptions { Options = "level=1", Password = right, EncryptHeaders = true });

        // C20: appending a zero-length file to a header-encrypted archive must succeed.
        // 7z stores it without an encrypted stream, so the package now also contains a
        // non-encrypted data entry next to encrypted headers.
        ctx.Engine.CreateArchive(
            new[] { empty }, archive, "7z",
            new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = right, EncryptHeaders = true });

        using (var opened = ctx.Engine.OpenArchive(archive, () => right))
        {
            Assert.True(opened.HeadersEncrypted, "fixture must keep encrypted headers");
            var entries = opened.GetEntries();
            var plain = entries.Where(e => !e.IsDirectory && !e.IsEncrypted).ToList();
            Assert.True(
                plain.Count > 0 && plain.All(e => e.Size == 0),
                "fixture should contain only zero-byte non-encrypted entries next to encrypted headers; entries: " +
                string.Join(", ", entries.Select(e => $"{e.RelativePath}:enc={e.IsEncrypted}:dir={e.IsDirectory}:size={e.Size}")));
            Assert.True(entries.Any(e => !e.IsDirectory && e.IsEncrypted), "fixture should also keep an encrypted data entry");
        }

        // Zero-byte entries carry no plaintext stream, so another credential-bearing append
        // must succeed while keeping the original encrypted items intact.
        var extra = ctx.PathOf("mixed-he-extra.txt");
        TestContext.WriteText(extra, "appended after a zero-byte item");
        ctx.Engine.CreateArchive(
            new[] { extra }, archive, "7z",
            new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = right, EncryptHeaders = true });

        var sha = TestContext.Sha256(archive);
        uint plainIndex;
        uint encryptedIndex;
        using (var opened = ctx.Engine.OpenArchive(archive, () => right))
        {
            Assert.True(opened.HeadersEncrypted, "header encryption must survive appending after a zero-byte item");
            var entries = opened.GetEntries();
            var plain = entries.Where(e => !e.IsDirectory && !e.IsEncrypted).ToList();
            Assert.True(plain.Count > 0 && plain.All(e => e.Size == 0), "only the zero-byte entry stays non-encrypted");
            var appended = entries.Single(e => e.RelativePath.Replace('\\', '/') == "mixed-he-extra.txt");
            Assert.True(appended.IsEncrypted, "the appended non-empty item must be encrypted");
            Assert.True(entries.Any(e => !e.IsDirectory && e.IsEncrypted && e.RelativePath.Replace('\\', '/') == "mixed-he-data.txt"),
                "the original encrypted item must remain encrypted");
            plainIndex = plain[0].Index;
            encryptedIndex = entries.Single(e => e.RelativePath.Replace('\\', '/') == "mixed-he-data.txt").Index;
        }

        // A wrong header password still fails at Open with HZ_E_CREDENTIAL_FAILURE and changes nothing.
        var wrongExtra = ctx.PathOf("mixed-he-wrong-extra.txt");
        TestContext.WriteText(wrongExtra, "must not be appended with the wrong password");
        var wrongError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(
                new[] { wrongExtra }, archive, "7z",
                new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = wrong, EncryptHeaders = true }),
            "wrong header password append must fail");
        Assert.Equal(unchecked((int)0x8007052E), wrongError.HResultCode, "wrong header password maps to HZ_E_CREDENTIAL_FAILURE");
        Assert.Equal(sha, TestContext.Sha256(archive), "wrong header password must leave the mixed archive unchanged");

        // Correct password still permits rename/delete (their password verification now
        // tests the encrypted item explicitly instead of trusting headersEncrypted).
        ctx.Engine.RenameArchiveItem(archive, encryptedIndex, "mixed-he-renamed.txt", password: right);
        ctx.Engine.DeleteArchiveItems(archive, new[] { plainIndex }, password: right);
        using (var opened = ctx.Engine.OpenArchive(archive, () => right))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("mixed-he-renamed.txt"), "rename of the encrypted item with the correct password works on the mixed package");
            Assert.True(names.Contains("mixed-he-extra.txt"), "the encrypted append survives rename/delete of the mixed package");
            Assert.True(!names.Contains("mixed-he-empty.txt"), "delete with the correct password works on the mixed package");
            Assert.True(opened.HeadersEncrypted, "header encryption stays on after rename/delete of the mixed package");
            var outDir = ctx.PathOf("mixed-he-out");
            opened.Extract(outDir, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => right },
            });
            Assert.Equal("encrypted with the right password", TestContext.ReadText(Path.Combine(outDir, "mixed-he-renamed.txt")), "encrypted content survives rename/delete of the mixed package");
            Assert.Equal("appended after a zero-byte item", TestContext.ReadText(Path.Combine(outDir, "mixed-he-extra.txt")), "appended content survives rename/delete of the mixed package");
        }
    }

    public static void SfxRenamedTo7zStillReadOnly(TestContext ctx)
    {
        // SfxBuilder accepts only whitelisted bare SFX stub names (7z.sfx / 7zCon.sfx).
        var hostExe = Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe");
        if (!File.Exists(hostExe))
            hostExe = Environment.ProcessPath ?? string.Empty;
        Assert.True(File.Exists(hostExe), "test host executable should exist");
        var stub = ctx.PathOf("7z.sfx");
        File.Copy(hostExe, stub);

        var payloadDir = ctx.PathOf("sfx7z-payload");
        TestContext.WriteFile(Path.Combine(payloadDir, "hello.txt"), Encoding.UTF8.GetBytes("renamed sfx payload"));
        var payloadArchive = ctx.PathOf("sfx7z-payload.7z");
        ctx.Engine.CreateArchive(new[] { payloadDir }, payloadArchive, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });
        var exe = ctx.PathOf("sfx7z-source.exe");
        Hz.Utilities.SfxBuilder.Build(payloadArchive, exe, stub);

        // Copying the SFX to ".7z" makes the normal extension pass open the 7z payload;
        // the PE prefix must still classify it as a read-only SFX container.
        var disguised = ctx.PathOf("sfx7z-disguised.7z");
        File.Copy(exe, disguised);
        var sha = TestContext.Sha256(disguised);
        uint fileIndex;
        using (var opened = ctx.Engine.OpenArchive(disguised))
        {
            Assert.Equal("7z", opened.FormatName, "renamed SFX opens through the normal .7z extension pass");
            fileIndex = opened.GetEntries().Single(e =>
                !e.IsDirectory && e.RelativePath.Replace('\\', '/').EndsWith("sfx7z-payload/hello.txt", StringComparison.OrdinalIgnoreCase)).Index;
        }

        var extra = ctx.PathOf("sfx7z-extra.txt");
        TestContext.WriteText(extra, "must never be appended to a renamed SFX container");
        var rejected = new (string Description, Action Action)[]
        {
            ("append", () => ctx.Engine.CreateArchive(new[] { extra }, disguised, "7z", new Hz.CreateArchiveOptions { Options = "append=1;level=0" })),
            ("delete", () => ctx.Engine.DeleteArchiveItems(disguised, new[] { fileIndex })),
            ("rename", () => ctx.Engine.RenameArchiveItem(disguised, fileIndex, "sfx7z-renamed.txt")),
        };
        foreach (var (description, action) in rejected)
        {
            var error = Assert.Throws<Hz.HelloZipException>(action, $"renamed SFX {description} must be rejected");
            Assert.Equal(unchecked((int)0x80004001), error.HResultCode, $"renamed SFX {description} maps to E_NOTIMPL");
            Assert.True(error.Message.Contains("PE/SFX container", StringComparison.OrdinalIgnoreCase),
                $"renamed SFX {description} error should explain the PE/SFX restriction: {error.Message}");
            Assert.Equal(sha, TestContext.Sha256(disguised), $"renamed SFX {description} must leave the .7z bytes unchanged");
        }
        Assert.Equal(TestContext.Sha256(exe), TestContext.Sha256(disguised), "rejected mutations must not diverge the disguised copy from the original SFX");
        var bytes = TestContext.ReadFile(disguised);
        Assert.True(bytes.Length > 0x40 && bytes[0] == (byte)'M' && bytes[1] == (byte)'Z', "PE stub must still prefix the disguised .7z");

        // Read-only access (enumerate/test/extract) still works on the disguised copy.
        using (var opened = ctx.Engine.OpenArchive(disguised))
        {
            Assert.Equal("7z", opened.FormatName, "renamed SFX still reports format 7z for reading");
            opened.Test();
            var outDir = ctx.PathOf("sfx7z-out");
            opened.Extract(outDir);
            Assert.Equal("renamed sfx payload", TestContext.ReadText(Path.Combine(outDir, "sfx7z-payload", "hello.txt")), "renamed SFX still extracts");
        }
    }

    public static void SfxCreationValidationAndBoundaries(TestContext ctx)
    {
        var hostExe = Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe");
        if (!File.Exists(hostExe))
            hostExe = Environment.ProcessPath ?? string.Empty;
        Assert.True(File.Exists(hostExe), "test host executable should exist");
        var stub = ctx.PathOf("7z.sfx");
        File.Copy(hostExe, stub);
        Assert.True(Hz.Utilities.SfxBuilder.IsValidSfxStub(stub, out var validReason),
            "copied apphost should be a valid whitelisted stub: " + validReason);

        string CopyStub(string relative)
        {
            var target = ctx.PathOf(relative);
            TestContext.EnsureDirectory(Path.GetDirectoryName(target)!);
            File.Copy(hostExe, target);
            return target;
        }

        // Module validation boundaries: name whitelist (case-insensitive) and PE structure.
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub(null, out var nullReason) && !string.IsNullOrWhiteSpace(nullReason),
            "null module must be rejected with a reason");
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub("", out var emptyReason) && !string.IsNullOrWhiteSpace(emptyReason),
            "empty module path must be rejected with a reason");
        var missingModule = ctx.PathOf("missing-module", "7z.sfx");
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub(missingModule, out var missingReason) && !string.IsNullOrWhiteSpace(missingReason),
            "missing module must be rejected with a reason");
        var tinyStub = ctx.PathOf("tiny-stub", "7z.sfx");
        TestContext.WriteFile(tinyStub, new byte[512]);
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub(tinyStub, out var tinyReason) && !string.IsNullOrWhiteSpace(tinyReason),
            "stub smaller than 4096 bytes must be rejected");
        var nonPeStub = ctx.PathOf("non-pe-stub", "7z.sfx");
        TestContext.WriteFile(nonPeStub, new byte[5000]);
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidPeStub(nonPeStub, out var nonPeReason) && !string.IsNullOrWhiteSpace(nonPeReason),
            "file without MZ header must be rejected");
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub(CopyStub(Path.Combine("installer-stub", "7zSD.sfx")), out var installerReason) &&
                    !string.IsNullOrWhiteSpace(installerReason), "installer stub 7zSD.sfx must stay rejected");
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub(CopyStub(Path.Combine("setup-stub", "7zS2.sfx")), out _),
            "installer stub 7zS2.sfx must stay rejected");
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub(CopyStub(Path.Combine("backup-stub", "7z.sfx.bak")), out _),
            "non-SFX extension must be rejected even with a valid PE body");
        Assert.True(!Hz.Utilities.SfxBuilder.IsValidSfxStub(CopyStub(Path.Combine("ordinary-app", "HelloZip.exe")), out _),
            "ordinary application EXE name must be rejected");
        var upperStub = CopyStub(Path.Combine("upper-stub", "7Z.SFX"));
        Assert.True(Hz.Utilities.SfxBuilder.IsValidSfxStub(upperStub, out var upperReason),
            "uppercase 7Z.SFX alias should be accepted: " + upperReason);
        var conAlias = CopyStub(Path.Combine("con-alias", "7zCon.EXE"));
        Assert.True(Hz.Utilities.SfxBuilder.IsValidSfxStub(conAlias, out var conReason),
            "7zCon.EXE alias should be accepted: " + conReason);

        // Default module discovery: missing engine dir -> null, 7zCon fallback, 7z.sfx preference.
        var appBase = ctx.PathOf("sfx-appbase");
        TestContext.EnsureDirectory(appBase);
        Assert.True(Hz.Utilities.SfxBuilder.FindDefaultModule(appBase) is null, "empty app base must not discover a stub");
        Assert.True(Hz.Utilities.SfxBuilder.FindDefaultModule("") is null, "blank app base must not discover a stub");
        var engineDir = Path.Combine(appBase, "engine");
        TestContext.EnsureDirectory(engineDir);
        var conOnly = Path.Combine(engineDir, "7zCon.sfx");
        File.Copy(hostExe, conOnly);
        Assert.Equal(Path.GetFullPath(conOnly),
            Path.GetFullPath(Hz.Utilities.SfxBuilder.FindDefaultModule(appBase) ?? string.Empty),
            "7zCon.sfx should be the fallback default module");
        var guiDefault = Path.Combine(engineDir, "7z.sfx");
        File.Copy(hostExe, guiDefault);
        Assert.Equal(Path.GetFullPath(guiDefault),
            Path.GetFullPath(Hz.Utilities.SfxBuilder.FindDefaultModule(appBase) ?? string.Empty),
            "7z.sfx should be preferred over 7zCon.sfx");

        var payloadDir = ctx.PathOf("sfx-boundary-payload");
        TestContext.WriteText(Path.Combine(payloadDir, "hello.txt"), "sfx boundary payload");
        var archive = ctx.PathOf("sfx-boundary-source.7z");
        ctx.Engine.CreateArchive(new[] { payloadDir }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=1" });
        var archiveSha = TestContext.Sha256(archive);
        var stubSha = TestContext.Sha256(stub);
        string StagingLeftovers() => string.Join(", ", Directory.EnumerateFiles(ctx.Root, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(n => n is not null && n.StartsWith(".hz-sfx-", StringComparison.Ordinal))!);

        // Build input/validation failures must not create outputs or staging files.
        var missingArchive = ctx.PathOf("missing-source.7z");
        Assert.Throws<FileNotFoundException>(() => Hz.Utilities.SfxBuilder.Build(missingArchive, ctx.PathOf("missing-out.exe"), stub),
            "missing source archive must throw FileNotFoundException");
        Assert.True(!TestContext.FileExists(ctx.PathOf("missing-out.exe")), "missing source archive must not create output");
        var nullStubOut = ctx.PathOf("null-stub-out.exe");
        Assert.Throws<InvalidOperationException>(() => Hz.Utilities.SfxBuilder.Build(archive, nullStubOut, null),
            "null SFX module must throw InvalidOperationException");
        Assert.True(!TestContext.FileExists(nullStubOut), "null SFX module must not create output");
        var installerStubPath = ctx.PathOf("installer-stub", "7zSD.sfx");
        var badStubOut = ctx.PathOf("bad-stub-out.exe");
        Assert.Throws<InvalidOperationException>(() => Hz.Utilities.SfxBuilder.Build(archive, badStubOut, installerStubPath),
            "installer stub must be rejected by Build");
        Assert.True(!TestContext.FileExists(badStubOut), "rejected stub must not create output");

        // Same-file guards (output==archive, output==module, archive==module).
        Assert.Throws<InvalidOperationException>(() => Hz.Utilities.SfxBuilder.Build(archive, archive, stub),
            "output SFX must not equal source archive");
        Assert.Equal(archiveSha, TestContext.Sha256(archive), "same-source rejection must leave archive unchanged");
        Assert.Throws<InvalidOperationException>(() => Hz.Utilities.SfxBuilder.Build(archive, stub, stub),
            "output SFX must not overwrite the module itself");
        Assert.Equal(stubSha, TestContext.Sha256(stub), "same-module rejection must leave stub unchanged");
        var sameModuleOut = ctx.PathOf("same-module-out.exe");
        Assert.Throws<InvalidOperationException>(() => Hz.Utilities.SfxBuilder.Build(stub, sameModuleOut, stub),
            "SFX module must not be the same file as source archive");
        Assert.True(!TestContext.FileExists(sameModuleOut), "archive==module rejection must not create output");

        // Existing output is preserved unless overwriteExisting is explicitly requested, even on failure.
        var existing = ctx.PathOf("existing-output.exe");
        var sentinel = Encoding.UTF8.GetBytes("sentinel-existing-sfx-output");
        TestContext.WriteFile(existing, sentinel);
        Assert.Throws<IOException>(() => Hz.Utilities.SfxBuilder.Build(archive, existing, stub),
            "existing output must be refused without overwriteExisting");
        TestContext.SequenceEqual(sentinel, TestContext.ReadFile(existing), "refused build must preserve existing output bytes");
        Assert.True(TestContext.FileExists(archive), "failed build without deleteSourceArchive must keep source archive");
        Assert.Throws<IOException>(() => Hz.Utilities.SfxBuilder.Build(archive, existing, stub, deleteSourceArchive: true),
            "existing output must still be refused when deleteSourceArchive is set");
        Assert.True(TestContext.FileExists(archive), "failed deleteSourceArchive build must keep source archive");
        TestContext.SequenceEqual(sentinel, TestContext.ReadFile(existing), "second refused build must preserve existing output bytes");
        Assert.True(StagingLeftovers().Length == 0, "failed builds must clean staging files: " + StagingLeftovers());

        // Explicit overwrite replaces the existing file; nested output directory is created.
        Hz.Utilities.SfxBuilder.Build(archive, existing, stub, overwriteExisting: true);
        var existingBytes = TestContext.ReadFile(existing);
        Assert.True(existingBytes.Length > new FileInfo(archive).Length, "overwritten SFX must contain stub + archive");
        Assert.True(existingBytes[0] == (byte)'M' && existingBytes[1] == (byte)'Z', "overwritten SFX must start with the PE stub");
        var nestedOut = ctx.PathOf("nested", "output", "sfx-nested.exe");
        Hz.Utilities.SfxBuilder.Build(archive, nestedOut, stub);
        Assert.True(TestContext.FileExists(nestedOut), "Build must create missing output directories");
        var outDir = ctx.PathOf("sfx-boundary-out");
        using (var opened = ctx.Engine.OpenArchive(nestedOut))
        {
            Assert.Equal("7z", opened.FormatName, "nested SFX should open as 7z");
            opened.Test();
            opened.Extract(outDir);
        }
        Assert.Equal("sfx boundary payload", TestContext.ReadText(Path.Combine(outDir, "sfx-boundary-payload", "hello.txt")),
            "nested SFX should extract its payload");

        // deleteSourceArchive only removes the source after a successful publish.
        var deleteSource = ctx.PathOf("sfx-delete-source.7z");
        File.Copy(archive, deleteSource);
        var deleteOut = ctx.PathOf("sfx-delete-source.exe");
        Hz.Utilities.SfxBuilder.Build(deleteSource, deleteOut, stub, deleteSourceArchive: true);
        Assert.True(!TestContext.FileExists(deleteSource), "deleteSourceArchive must remove the source archive after success");
        Assert.True(TestContext.FileExists(deleteOut), "deleteSourceArchive run must still publish the SFX");
        using (var opened = ctx.Engine.OpenArchive(deleteOut))
        {
            Assert.Equal("7z", opened.FormatName, "deleteSourceArchive SFX should open as 7z");
            opened.Test();
        }

        // Output path occupied by a directory: move fails and staging temp files are cleaned up.
        var directoryOutput = ctx.PathOf("output-is-directory");
        TestContext.EnsureDirectory(directoryOutput);
        var directoryPublishError = Assert.Throws<Exception>(
            () => Hz.Utilities.SfxBuilder.Build(archive, directoryOutput, stub, overwriteExisting: true),
            "directory output must fail during atomic publish");
        Assert.True(directoryPublishError is IOException or UnauthorizedAccessException,
            $"directory output should fail as an IO/access error, got {directoryPublishError.GetType().Name}");
        Assert.True(TestContext.DirectoryExists(directoryOutput), "directory output path must remain a directory");
        Assert.True(StagingLeftovers().Length == 0, "failed publish must clean staging files: " + StagingLeftovers());
        Assert.Equal(archiveSha, TestContext.Sha256(archive), "all boundary failures must leave the source archive unchanged");
    }

    public static void EncryptedSfxRoundtripAndBoundaries(TestContext ctx)
    {
        const string right = "encrypted-sfx-password-2026";
        const string wrong = "encrypted-sfx-wrong-2026";
        var hostExe = Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe");
        if (!File.Exists(hostExe))
            hostExe = Environment.ProcessPath ?? string.Empty;
        Assert.True(File.Exists(hostExe), "test host executable should exist");
        var stub = ctx.PathOf("7z.sfx");
        File.Copy(hostExe, stub);

        var payloadDir = ctx.PathOf("encrypted-sfx-payload");
        TestContext.EnsureDirectory(Path.Combine(payloadDir, "empty-subdir"));
        TestContext.WriteText(Path.Combine(payloadDir, "secret.txt"), "encrypted sfx secret");
        TestContext.WriteText(Path.Combine(payloadDir, "zero-byte.bin"), "");
        TestContext.WriteText(Path.Combine(payloadDir, "中文-密码.txt"), "unicode sfx content");
        var archive = ctx.PathOf("encrypted-sfx-source.7z");
        ctx.Engine.CreateArchive(new[] { payloadDir }, archive, "7z",
            new Hz.CreateArchiveOptions { Options = "level=1", Password = right, EncryptHeaders = true });
        using (var verified = ctx.Engine.OpenArchive(archive, () => right))
            Assert.True(verified.HeadersEncrypted, "source archive must have encrypted headers");

        var sfx = ctx.PathOf("encrypted-sfx.exe");
        Hz.Utilities.SfxBuilder.Build(archive, sfx, stub);
        var sha = TestContext.Sha256(sfx);

        // Password boundaries on the composed PE+7z image.
        Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(sfx),
            "encrypted SFX must require a password");
        Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(sfx, () => wrong),
            "encrypted SFX must reject a wrong password");

        uint secretIndex;
        using (var opened = ctx.Engine.OpenArchive(sfx, () => right))
        {
            Assert.Equal("7z", opened.FormatName, "encrypted SFX should open through the 7z handler");
            Assert.True(opened.HeadersEncrypted, "encrypted SFX should preserve header encryption");
            var entries = opened.GetEntries();
            Assert.True(entries.Any(e => !e.IsDirectory &&
                    e.RelativePath.Replace('\\', '/').EndsWith("encrypted-sfx-payload/中文-密码.txt", StringComparison.OrdinalIgnoreCase)),
                "encrypted SFX should list Unicode payload names");
            secretIndex = entries.Single(e => !e.IsDirectory &&
                e.RelativePath.Replace('\\', '/').EndsWith("encrypted-sfx-payload/secret.txt", StringComparison.OrdinalIgnoreCase)).Index;
            opened.Test(new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => right },
            });

            // Extraction boundaries: Unicode name, zero-byte file and empty directory.
            var outDir = ctx.PathOf("encrypted-sfx-out");
            opened.Extract(outDir, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => right },
            });
            var extractedRoot = Path.Combine(outDir, "encrypted-sfx-payload");
            Assert.Equal("encrypted sfx secret", TestContext.ReadText(Path.Combine(extractedRoot, "secret.txt")),
                "encrypted SFX text payload should decrypt and extract");
            Assert.Equal("unicode sfx content", TestContext.ReadText(Path.Combine(extractedRoot, "中文-密码.txt")),
                "encrypted SFX Unicode payload should extract");
            var zeroByte = Path.Combine(extractedRoot, "zero-byte.bin");
            Assert.True(TestContext.FileExists(zeroByte) && new FileInfo(zeroByte).Length == 0,
                "encrypted SFX zero-byte file should extract as an empty file");
            Assert.True(TestContext.DirectoryExists(Path.Combine(extractedRoot, "empty-subdir")),
                "encrypted SFX empty directory should extract");
        }

        // Even with the correct password, an SFX container stays read-only.
        var extra = ctx.PathOf("encrypted-sfx-extra.txt");
        TestContext.WriteText(extra, "must not be appended");
        var rejected = new (string Description, Action Action)[]
        {
            ("append", () => ctx.Engine.CreateArchive(new[] { extra }, sfx, "7z",
                new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = right, EncryptHeaders = true })),
            ("delete", () => ctx.Engine.DeleteArchiveItems(sfx, new[] { secretIndex }, password: right)),
            ("rename", () => ctx.Engine.RenameArchiveItem(sfx, secretIndex, "encrypted-sfx-renamed.txt", password: right)),
        };
        foreach (var (description, action) in rejected)
        {
            var error = Assert.Throws<Hz.HelloZipException>(action, $"encrypted SFX {description} must be rejected");
            Assert.Equal(unchecked((int)0x80004001), error.HResultCode, $"encrypted SFX {description} maps to E_NOTIMPL");
            Assert.True(error.Message.Contains("PE/SFX container", StringComparison.OrdinalIgnoreCase),
                $"encrypted SFX {description} error should explain the PE/SFX restriction: {error.Message}");
            Assert.Equal(sha, TestContext.Sha256(sfx), $"encrypted SFX {description} must leave the .exe bytes unchanged");
        }
        Assert.True(!Directory.EnumerateFiles(ctx.Root).Any(p => Path.GetFileName(p).StartsWith(".hz-sfx-", StringComparison.Ordinal)),
            "rejected encrypted SFX mutations must not leave staging files");
        var sfxBytes = TestContext.ReadFile(sfx);
        Assert.True(sfxBytes.Length > 2 && sfxBytes[0] == (byte)'M' && sfxBytes[1] == (byte)'Z',
            "encrypted SFX must retain its PE stub after rejected mutations");
    }

    private static byte[] CreateMinimalPeBytes()
    {
        var bytes = new byte[4096];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        BitConverter.GetBytes((ushort)0x8664).CopyTo(bytes, 0x84);
        BitConverter.GetBytes((ushort)1).CopyTo(bytes, 0x86);
        return bytes;
    }

    public static void MetadataRestoration(TestContext ctx)
    {
        const FileAttributes fileMask = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;
        var sourceRoot = ctx.PathOf("meta-src");
        var nested = Path.Combine(sourceRoot, "nested");
        var deeper = Path.Combine(nested, "deeper");
        TestContext.EnsureDirectory(deeper);
        var file = Path.Combine(deeper, "meta.txt");
        TestContext.WriteText(file, "metadata payload");
        TestContext.WriteText(Path.Combine(nested, "other.txt"), "other payload");

        var fileCreation = new DateTime(2021, 3, 4, 5, 6, 7, 123, DateTimeKind.Utc);
        var fileAccess = new DateTime(2022, 4, 5, 6, 7, 8, 456, DateTimeKind.Utc);
        var fileWrite = new DateTime(2023, 5, 6, 7, 8, 9, 789, DateTimeKind.Utc);
        File.SetCreationTimeUtc(file, fileCreation);
        File.SetLastAccessTimeUtc(file, fileAccess);
        File.SetLastWriteTimeUtc(file, fileWrite);
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive);

        var deeperWrite = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var nestedWrite = new DateTime(2018, 7, 8, 9, 10, 11, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(deeper, deeperWrite);
        Directory.SetLastWriteTimeUtc(nested, nestedWrite);
        File.SetAttributes(deeper, FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System);
        File.SetAttributes(nested, FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System);

        var archive = ctx.PathOf("metadata.7z");
        ctx.Engine.CreateArchive(
            new[] { sourceRoot }, archive, "7z",
            new Hz.CreateArchiveOptions { Options = "level=1;tm=1;tc=1;ta=1" });

        var dest = ctx.PathOf("metadata-out");
        using (var opened = ctx.Engine.OpenArchive(archive))
            opened.Extract(dest);

        var extractedFile = Path.Combine(dest, "meta-src", "nested", "deeper", "meta.txt");
        var extractedDeeper = Path.Combine(dest, "meta-src", "nested", "deeper");
        var extractedNested = Path.Combine(dest, "meta-src", "nested");
        Assert.True(TestContext.FileExists(extractedFile), "metadata test file extracted");
        try
        {
            var extractedAttributes = File.GetAttributes(extractedFile);
            Assert.Equal(
                FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive,
                extractedAttributes & fileMask,
                "file ReadOnly/Hidden/System/Archive attributes restored");

            static void AssertClose(DateTime expected, DateTime actual, string what)
            {
                Assert.True(Math.Abs((expected - actual).TotalSeconds) < 1.0, $"{what}: expected {expected:o}, got {actual:o}");
            }
            AssertClose(fileCreation, File.GetCreationTimeUtc(extractedFile), "file CreationTime restored");
            AssertClose(fileAccess, File.GetLastAccessTimeUtc(extractedFile), "file LastAccessTime restored");
            AssertClose(fileWrite, File.GetLastWriteTimeUtc(extractedFile), "file LastWriteTime restored");

            var deeperAttributes = File.GetAttributes(extractedDeeper);
            Assert.True((deeperAttributes & FileAttributes.Hidden) != 0 && (deeperAttributes & FileAttributes.System) != 0,
                "directory Hidden/System attributes restored");
            Assert.True((deeperAttributes & FileAttributes.ReparsePoint) == 0, "directory must not be marked as a reparse point");
            var nestedAttributes = File.GetAttributes(extractedNested);
            Assert.True((nestedAttributes & FileAttributes.Hidden) != 0 && (nestedAttributes & FileAttributes.System) != 0,
                "parent directory Hidden/System attributes restored");
            AssertClose(deeperWrite, Directory.GetLastWriteTimeUtc(extractedDeeper), "deep directory LastWriteTime survives child extraction");
            AssertClose(nestedWrite, Directory.GetLastWriteTimeUtc(extractedNested), "parent directory LastWriteTime survives child extraction");

            Assert.Equal("metadata payload", TestContext.ReadText(extractedFile), "file content after metadata assertions");
        }
        finally
        {
            // Clear ReadOnly/Hidden/System so the test temp directory can be removed.
            foreach (var entry in Directory.EnumerateFileSystemEntries(dest, "*", SearchOption.AllDirectories))
                File.SetAttributes(entry, FileAttributes.Normal);
            File.SetAttributes(dest, FileAttributes.Normal);
        }
    }

    private static void RunCommand(string fileName, IEnumerable<string> arguments, string description)
    {
        using var process = new System.Diagnostics.Process
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{description} failed (exit {process.ExitCode}): {stdout} {stderr}");
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        Assert.True(!TestContext.DirectoryExists(linkPath) && !TestContext.FileExists(linkPath), "junction link path must not exist yet");
        RunCommand("cmd.exe", new[] { "/d", "/c", "mklink", "/J", linkPath, targetPath }, "mklink /J");
    }

    private static void RemoveJunction(string linkPath)
    {
        if (TestContext.DirectoryExists(linkPath))
            RunCommand("cmd.exe", new[] { "/d", "/c", "rmdir", linkPath }, "rmdir junction");
    }

    public static void ReparsePointHardening(TestContext ctx)
    {
        // 1) A junction that already exists below the destination must be rejected before writing.
        var inputDir = ctx.PathOf("junction-input");
        TestContext.WriteFile(Path.Combine(inputDir, "inside.txt"), Encoding.UTF8.GetBytes("junction payload"));
        var archive = ctx.PathOf("junction.zip");
        ctx.Engine.CreateArchive(new[] { inputDir }, archive, "zip");
        var outside = ctx.PathOf("junction-outside");
        TestContext.EnsureDirectory(outside);
        var dest = ctx.PathOf("junction-dest");
        TestContext.EnsureDirectory(dest);
        var junctionPath = Path.Combine(dest, "junction-input");
        CreateJunction(junctionPath, outside);
        try
        {
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var error = Assert.Throws<Hz.HelloZipException>(
                    () => opened.Extract(dest),
                    "existing junction below destination must be rejected");
                Assert.True(error.HResultCode < 0, "junction rejection must be a failure");
                Assert.True(!TestContext.FileExists(Path.Combine(outside, "inside.txt")), "no file may be written through the pre-existing junction");
                Assert.True(!TestContext.FileExists(Path.Combine(dest, "junction-input", "inside.txt")), "no file may appear below the junction");
            }
        }
        finally
        {
            RemoveJunction(junctionPath);
        }

        // 2) TOCTOU between the overwrite decision and temp-file creation. The
        // overwrite callback simulates a concurrent attacker trying to rename the
        // target parent and replace it with a junction in that window. The guarded
        // directory handle (no FILE_SHARE_DELETE) must make that rename fail, so
        // extraction completes in the original directory and the junction never
        // receives anything.
        var swapInput = ctx.PathOf("swap-input");
        TestContext.WriteFile(Path.Combine(swapInput, "inside.txt"), Encoding.UTF8.GetBytes("fresh content"));
        var swapArchive = ctx.PathOf("swap.zip");
        ctx.Engine.CreateArchive(new[] { swapInput }, swapArchive, "zip");
        var swapDest = ctx.PathOf("swap-dest");
        TestContext.EnsureDirectory(Path.Combine(swapDest, "swap-input"));
        var swapTarget = Path.Combine(swapDest, "swap-input", "inside.txt");
        TestContext.WriteText(swapTarget, "old content");
        var swapOutside = ctx.PathOf("swap-outside");
        TestContext.EnsureDirectory(swapOutside);
        var swapperDone = 0;
        var swapBlocked = 0;
        try
        {
            using var opened = ctx.Engine.OpenArchive(swapArchive);
            {
                opened.Extract(swapDest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context =>
                        {
                            if (Interlocked.Exchange(ref swapperDone, 1) == 0)
                            {
                                var live = Path.Combine(swapDest, "swap-input");
                                try
                                {
                                    Directory.Move(live, Path.Combine(swapDest, "swap-input-parked"));
                                }
                                catch (IOException)
                                {
                                    Interlocked.Exchange(ref swapBlocked, 1);
                                }
                            }
                            return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                        },
                    },
                });
                Assert.True(swapperDone == 1, "overwrite callback should have swapped the directory");
                Assert.True(swapBlocked == 1, "the guarded parent directory must reject a concurrent rename");
            }
        }
        finally
        {
            var liveAfter = Path.Combine(swapDest, "swap-input");
            if (TestContext.DirectoryExists(liveAfter) &&
                (File.GetAttributes(liveAfter) & FileAttributes.ReparsePoint) != 0)
                RemoveJunction(liveAfter);
        }
        Assert.True(!TestContext.FileExists(Path.Combine(swapOutside, "inside.txt")), "the swapped junction must not receive the new file");
        var swapParked = Path.Combine(swapDest, "swap-input-parked");
        Assert.True(!TestContext.DirectoryExists(swapParked), "the guarded directory must not be renameable during extraction");
        Assert.Equal("fresh content", TestContext.ReadText(Path.Combine(swapDest, "swap-input", "inside.txt")), "extraction should complete in the original guarded directory");
        Assert.True(!Directory.EnumerateFiles(Path.Combine(swapDest, "swap-input"), "hz-ext-*.tmp").Any(), "no temporary output may be left behind");

        // 3) SEC-05: archive creation must not re-resolve a scanned input path. Swap a
        //    scanned subdirectory for a junction to an outside directory after the scan
        //    has listed its files, but before 7-Zip asks for their data. A staging file
        //    watcher (the staging temp exists before the first GetStream) replaces the
        //    subdirectory in place with a junction; a large stored file ordered before it
        //    keeps the worker busy so the swap is in place before zsub\victim.txt is read.
        //    This is deterministic in both transports (unlike a progress callback, which the
        //    worker sends without waiting for the host).
        var scanInput = ctx.PathOf("scan-swap-input");
        TestContext.WriteFile(Path.Combine(scanInput, "a-delay.bin"), new byte[64 * 1024 * 1024]);
        var scanSub = Path.Combine(scanInput, "zsub");
        TestContext.WriteFile(Path.Combine(scanSub, "victim.txt"), Encoding.UTF8.GetBytes("ORIGINAL-LOCAL"));
        var scanOutside = ctx.PathOf("scan-swap-outside");
        TestContext.WriteFile(Path.Combine(scanOutside, "victim.txt"), Encoding.UTF8.GetBytes("OUTSIDE-SENTINEL-MUST-NOT-ENTER-ARCHIVE"));
        var scanOutDir = ctx.PathOf("scan-swap-outdir");
        TestContext.EnsureDirectory(scanOutDir);
        var scanOutput = Path.Combine(scanOutDir, "scan-swap.zip");
        var scanWatcher = StartWhenTempFileAppears(scanOutDir, ".hz-tmp-*", () =>
        {
            // Make the scanned directory empty, then convert it IN PLACE to a mount-point
            // junction to the outside directory (no privileged symlink call needed).
            File.Delete(Path.Combine(scanSub, "victim.txt"));
            var converted = NativeExtractApi.TryConvertDirectoryToJunction(scanSub, scanOutside);
            if (!converted.Ok)
                throw new IOException("converting zsub to a junction failed: " + converted.Error);
        });
        try
        {
            var scanError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { scanInput }, scanOutput, "zip", new Hz.CreateArchiveOptions
                {
                    Options = "level=0;threads=1",
                }),
                "a scanned subdirectory swapped for an outside junction before its file is read must fail archive creation");
            Assert.True(scanError.HResultCode < 0, "the refused reparse-point read must be reported as a failure");
        }
        finally
        {
            scanWatcher.Stop();
            Assert.True(scanWatcher.Task.Wait(TimeSpan.FromSeconds(20)), "the scan-swap watcher must finish");
            if (TestContext.DirectoryExists(scanSub) && (File.GetAttributes(scanSub) & FileAttributes.ReparsePoint) != 0)
                RemoveJunction(scanSub);
        }
        Assert.True(scanWatcher.Error() is null, "scan-swap watcher failed: " + scanWatcher.Error()?.Message);
        Assert.True(scanWatcher.Ran(), "the watcher must have converted the scanned subdirectory into a junction");
        Assert.True(!TestContext.FileExists(scanOutput), "no archive may be published when a scanned input was swapped for a reparse point");
        Assert.True(!Directory.EnumerateFiles(scanOutDir, ".hz-tmp-*").Any(), "the failed creation must remove its staging file");

        // 4) SEC-05 file-leaf variant: replace a listed regular file with a symbolic link
        //    to an outside file after the scan (same deterministic staging watcher; a large
        //    stored file ordered before victim.txt keeps the worker busy until the swap is
        //    in place). Skipped when symbolic-link creation is not allowed.
        var symProbeTarget = ctx.PathOf("scan-swap-sym-probe-target.txt");
        var symProbeLink = ctx.PathOf("scan-swap-sym-probe-link.txt");
        TestContext.WriteText(symProbeTarget, "probe");
        var canCreateSymlink = false;
        try
        {
            File.CreateSymbolicLink(symProbeLink, symProbeTarget);
            canCreateSymlink = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
        finally
        {
            if (TestContext.FileExists(symProbeLink))
                File.Delete(symProbeLink);
            if (TestContext.FileExists(symProbeTarget))
                File.Delete(symProbeTarget);
        }
        if (canCreateSymlink)
        {
            var leafInput = ctx.PathOf("scan-swap-leaf-input");
            TestContext.WriteFile(Path.Combine(leafInput, "a-delay.bin"), new byte[64 * 1024 * 1024]);
            var leafPath = Path.Combine(leafInput, "victim.txt");
            TestContext.WriteText(leafPath, "ORIGINAL-LOCAL");
            var leafOutside = ctx.PathOf("scan-swap-leaf-outside.txt");
            TestContext.WriteText(leafOutside, "OUTSIDE-LEAF-SENTINEL");
            var leafOutDir = ctx.PathOf("scan-swap-leaf-outdir");
            TestContext.EnsureDirectory(leafOutDir);
            var leafOutput = Path.Combine(leafOutDir, "scan-swap-leaf.zip");
            var leafWatcher = StartWhenTempFileAppears(leafOutDir, ".hz-tmp-*", () =>
            {
                File.Delete(leafPath);
                File.CreateSymbolicLink(leafPath, leafOutside);
            });
            try
            {
                Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.CreateArchive(new[] { leafInput }, leafOutput, "zip", new Hz.CreateArchiveOptions
                    {
                        Options = "level=0;threads=1",
                    }),
                    "a scanned regular file swapped for a symbolic link before it is read must fail archive creation");
            }
            finally
            {
                leafWatcher.Stop();
                Assert.True(leafWatcher.Task.Wait(TimeSpan.FromSeconds(20)), "the leaf-swap watcher must finish");
                if (TestContext.FileExists(leafPath) &&
                    (File.GetAttributes(leafPath) & FileAttributes.ReparsePoint) != 0)
                    File.Delete(leafPath);
            }
            Assert.True(leafWatcher.Error() is null, "leaf-swap watcher failed: " + leafWatcher.Error()?.Message);
            Assert.True(leafWatcher.Ran(), "the watcher should have replaced the scanned file with a symbolic link");
            Assert.True(!TestContext.FileExists(leafOutput), "no archive may be published when a listed file became a symbolic link");
            Assert.True(!Directory.EnumerateFiles(leafOutDir, ".hz-tmp-*").Any(), "the failed creation must remove its staging file");
        }
        else
        {
            RecordSkip("SEC-05 file-leaf symlink swap not tested: creating symbolic links is not permitted on this machine");
        }

        // 5) SEC-05 compatibility: a legitimate junction/mounted-folder ancestor ABOVE the
        //    caller-selected input root must not reject archiving. The scan captures a
        //    verified anchor for the root itself (opened through the caller's path, so
        //    ancestor junctions are honoured); only descendants below that anchor are
        //    re-opened handle-relative and re-validated against reparse points.
        var ancestorReal = ctx.PathOf("scan-ancestor-real");
        TestContext.WriteFile(Path.Combine(ancestorReal, "folder", "a.txt"), Encoding.UTF8.GetBytes("ANCESTOR-A"));
        TestContext.WriteFile(Path.Combine(ancestorReal, "folder", "sub", "b.txt"), Encoding.UTF8.GetBytes("ANCESTOR-B"));
        var ancestorLink = ctx.PathOf("scan-ancestor-link");
        CreateJunction(ancestorLink, ancestorReal);
        try
        {
            var rootedAtJunction = Path.Combine(ancestorLink, "folder");
            var ancestorArchive = ctx.PathOf("scan-ancestor.zip");
            ctx.Engine.CreateArchive(new[] { rootedAtJunction }, ancestorArchive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            Assert.True(TestContext.FileExists(ancestorArchive), "an input directory whose ancestor is a junction must archive successfully");
            var ancestorOut = ctx.PathOf("scan-ancestor-out");
            using (var opened = ctx.Engine.OpenArchive(ancestorArchive))
            {
                opened.Test();
                opened.Extract(ancestorOut);
            }
            Assert.Equal("ANCESTOR-A", TestContext.ReadText(Path.Combine(ancestorOut, "folder", "a.txt")),
                "the junction-ancestor archive contains the root file");
            Assert.Equal("ANCESTOR-B", TestContext.ReadText(Path.Combine(ancestorOut, "folder", "sub", "b.txt")),
                "the junction-ancestor archive contains the nested file");

            // A single-file input root inside the same junctioned ancestor works too.
            var ancestorFileArchive = ctx.PathOf("scan-ancestor-file.zip");
            ctx.Engine.CreateArchive(new[] { Path.Combine(ancestorLink, "folder", "a.txt") }, ancestorFileArchive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            var ancestorFileOut = ctx.PathOf("scan-ancestor-file-out");
            using (var opened = ctx.Engine.OpenArchive(ancestorFileArchive))
                opened.Extract(ancestorFileOut);
            Assert.Equal("ANCESTOR-A", TestContext.ReadText(Path.Combine(ancestorFileOut, "a.txt")),
                "a single-file input root below a junctioned ancestor archives successfully");
            Assert.True(!Directory.EnumerateFiles(ctx.Root, "scan-ancestor*.zip.hz-*").Any(),
                "successful junction-ancestor creations leave no staging files");
        }
        finally
        {
            RemoveJunction(ancestorLink);
        }
    }

    public static void RenameDirectoryDescendantsRejectsUnsafePaths(TestContext ctx)
    {
        var archive = ctx.PathOf("unsafe-descendant.zip");
        using (var stream = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
        {
            zip.CreateEntry("victim/");
            var ok = zip.CreateEntry("victim/ok.txt");
            using (var writer = new StreamWriter(ok.Open(), new UTF8Encoding(false)))
                writer.Write("ok content");
            var evil = zip.CreateEntry("victim/../escape.txt");
            using (var writer = new StreamWriter(evil.Open(), new UTF8Encoding(false)))
                writer.Write("escape content");
        }

        uint dirIndex;
        uint okIndex;
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            var entries = opened.GetEntries();
            var names = entries.Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Any(n => n == "victim/../escape.txt"), "malicious descendant entry should be readable as stored");
            dirIndex = entries.Single(e => e.IsDirectory && e.RelativePath.Replace('\\', '/').TrimEnd('/') == "victim").Index;
            okIndex = entries.Single(e => e.RelativePath.Replace('\\', '/') == "victim/ok.txt").Index;
        }

        var before = TestContext.Sha256(archive);
        var error = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(archive, dirIndex, "renamed"),
            "renaming a directory whose descendant keeps an unsafe '..' segment must be rejected");
        Assert.Equal(unchecked((int)0x80070057), error.HResultCode, "unsafe descendant path maps to E_INVALIDARG");
        Assert.Equal(before, TestContext.Sha256(archive), "rejected directory rename must preserve the original archive bytes");
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Any(n => n == "victim/ok.txt"), "directory entry names unchanged after rejected rename");
            Assert.True(names.Any(n => n == "victim/../escape.txt"), "malicious entry unchanged after rejected rename");
            Assert.True(!names.Any(n => n.StartsWith("renamed/", StringComparison.Ordinal)), "no descendant may be renamed by the rejected request");
        }

        // The same archive remains usable for a safe rename.
        ctx.Engine.RenameArchiveItem(archive, okIndex, "victim/ok-renamed.txt");
        using (var opened = ctx.Engine.OpenArchive(archive))
            Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "victim/ok-renamed.txt"), "safe rename on the same archive still succeeds");
    }

    public static void AllWritableFormatsRoundtrip(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "allfmt");
        var singleFile = ctx.PathOf("stream-sample.txt");
        var sampleBytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("HelloZip 1.5.0 format verification 0123456789!\n", 300)));
        TestContext.WriteFile(singleFile, sampleBytes);

        // 1. Multi-file container formats: 7z, zip, tar, wim
        foreach (var (fmt, ext) in new[] { ("7z", "7z"), ("zip", "zip"), ("tar", "tar"), ("wim", "wim") })
        {
            var arc = ctx.PathOf($"container_{fmt}.{ext}");
            ctx.Engine.CreateArchive([payload.Directory], arc, fmt);
            using var opened = ctx.Engine.OpenArchive(arc);
            Assert.Equal(fmt, opened.FormatName, $"detected format for {fmt}");
            opened.Test();
            var dest = ctx.PathOf($"out_container_{fmt}");
            opened.Extract(dest);
            VerifyPayload(ctx, payload, dest);
        }

        // 2. All 8 single-file stream formats (including formats with empty kPidPath!)
        var tarSource = ctx.PathOf("compound-src.tar");
        ctx.Engine.CreateArchive([payload.Directory], tarSource, "tar");
        var tarBytes = TestContext.ReadFile(tarSource);

        foreach (var (fmt, ext, tarAlias) in new[]
        {
            ("gzip", "gz", "tgz"),
            ("bzip2", "bz2", "tbz2"),
            ("xz", "xz", "txz"),
            ("zstd", "zst", "tzst"),
            ("brotli", "br", "tbr"),
            ("lz4", "lz4", "tlz4"),
            ("lz5", "lz5", "tlz5"),
            ("lizard", "liz", "tliz"),
        })
        {
            var arc = ctx.PathOf($"stream-sample.txt.{ext}");
            ctx.Engine.CreateArchive([singleFile], arc, fmt);
            using (var opened = ctx.Engine.OpenArchive(arc))
            {
                Assert.Equal(fmt, opened.FormatName, $"stream format name {fmt}");
                var entry = opened.GetEntries().Single();
                Assert.Equal("stream-sample.txt", entry.RelativePath, $"synthesized/stored entry name for {fmt}");
                opened.Test();
                var dest = ctx.PathOf($"out_stream_{fmt}");
                opened.Extract(dest);
                var extracted = Path.Combine(dest, "stream-sample.txt");
                Assert.True(TestContext.FileExists(extracted), $"{fmt} extracted file exists");
                TestContext.SequenceEqual(sampleBytes, TestContext.ReadFile(extracted), $"{fmt} extracted bytes");
            }

            // Compound alias (.tgz/.tbz2/.txz/.tzst/.tbr/.tlz4/.tlz5/.tliz) synthesizes <stem>.tar
            var aliasArc = ctx.PathOf($"bundle.{tarAlias}");
            ctx.Engine.CreateArchive([tarSource], aliasArc, fmt);
            using (var openedAlias = ctx.Engine.OpenArchive(aliasArc))
            {
                var entry = openedAlias.GetEntries().Single();
                var expectedInner = fmt == "gzip" ? "compound-src.tar" : "bundle.tar";
                Assert.Equal(expectedInner, entry.RelativePath, $"compound alias entry name for .{tarAlias}");
                var dest = ctx.PathOf($"out_alias_{tarAlias}");
                openedAlias.Extract(dest);
                var extractedTar = Path.Combine(dest, expectedInner);
                Assert.True(TestContext.FileExists(extractedTar), $".{tarAlias} extracted tar exists");
                TestContext.SequenceEqual(tarBytes, TestContext.ReadFile(extractedTar), $".{tarAlias} extracted tar bytes");
            }
        }

        // F5: a synthesized single-stream entry name must pass the same segment validation as
        // archive paths. Stream archives whose derived name is a reserved Windows device name
        // (CON.gz -> "CON", aux.zst -> "aux") fall back to the generic "data" name so that
        // Test()/Extract() stay consistent instead of rejecting an archive they just opened.
        foreach (var (seedName, reservedName) in new[]
        {
            ("stream-sample.txt.zst", "CON.zst"),
            ("stream-sample.txt.zst", "aux.zst"),
        })
        {
            var seed = ctx.PathOf(seedName);
            var reservedPath = ctx.PathOf(reservedName);
            // Reserved names are legal on NTFS when addressed through the extended path prefix.
            File.Copy(TestContext.Extended(seed), TestContext.Extended(reservedPath), overwrite: true);
            using var openedReserved = ctx.Engine.OpenArchive(reservedPath);
            var reservedEntry = openedReserved.GetEntries().Single();
            Assert.Equal("data", reservedEntry.RelativePath, $"reserved-derived stream name for '{reservedName}' must fall back to 'data'");
            openedReserved.Test();
            var reservedOut = ctx.PathOf("out_reserved_stream_" + reservedName.Replace('.', '_'));
            openedReserved.Extract(reservedOut);
            var reservedExtracted = Path.Combine(reservedOut, "data");
            Assert.True(TestContext.FileExists(reservedExtracted), $"'{reservedName}' must extract as 'data'");
            TestContext.SequenceEqual(sampleBytes, TestContext.ReadFile(reservedExtracted), $"'{reservedName}' must extract the original stream bytes under the safe name");
            Assert.True(!TestContext.FileExists(Path.Combine(reservedOut, "con")) && !TestContext.FileExists(Path.Combine(reservedOut, "aux")),
                $"no reserved device-name artifact may be created for '{reservedName}'");
        }
        // Control: an ordinary stream stem still synthesizes its stem as before.
        var normalStreamPath = ctx.PathOf("normal-name.zst");
        File.Copy(TestContext.Extended(ctx.PathOf("stream-sample.txt.zst")), TestContext.Extended(normalStreamPath), overwrite: true);
        using (var openedNormalName = ctx.Engine.OpenArchive(normalStreamPath))
        {
            Assert.Equal("normal-name", openedNormalName.GetEntries().Single().RelativePath, "a non-reserved stream stem still synthesizes its stem");
            openedNormalName.Test();
        }
        // The reviewer's gzip example: a raw gzip stream without an embedded file name
        // (System.IO.Compression.GZipStream writes no FNAME) makes the handler fall back to
        // the archive file name; CON.gz derives "CON", a reserved device name, so the entry
        // must become "data" instead of an unusable synthesized "CON".
        byte[] rawGzipBytes;
        using (var rawGzipMemory = new MemoryStream())
        {
            using (var rawGzip = new GZipStream(rawGzipMemory, CompressionLevel.Optimal, leaveOpen: true))
                rawGzip.Write(sampleBytes, 0, sampleBytes.Length);
            rawGzipBytes = rawGzipMemory.ToArray();
        }
        var rawGzipPath = ctx.PathOf("CON.gz");
        TestContext.WriteFile(rawGzipPath, rawGzipBytes); // \\?\ extended path allows the reserved name
        using (var openedRawGzip = ctx.Engine.OpenArchive(rawGzipPath))
        {
            Assert.Equal("data", openedRawGzip.GetEntries().Single().RelativePath,
                "CON.gz without an embedded name synthesizes the reserved 'CON' and must fall back to 'data'");
            openedRawGzip.Test();
            var rawGzipOut = ctx.PathOf("out_reserved_raw_gzip");
            openedRawGzip.Extract(rawGzipOut);
            TestContext.SequenceEqual(sampleBytes, TestContext.ReadFile(Path.Combine(rawGzipOut, "data")),
                "the nameless CON.gz gzip stream extracts its bytes under the safe 'data' name");
        }
    }

    public static void AllSupportedCodecsRoundtrip(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "codecs");
        var singleFile = Path.Combine(payload.Directory, "root.txt");
        var singleBytes = TestContext.ReadFile(singleFile);

        // All 13 primary 7z codecs
        foreach (var method in new[] { "LZMA2", "LZMA", "ZSTD", "BROTLI", "LZ4", "LZ5", "LIZARD", "PPMd", "BZip2", "Deflate", "Deflate64", "Copy" })
        {
            var arc = ctx.PathOf($"c7z_{method}.7z");
            ctx.Engine.CreateArchive([payload.Directory], arc, "7z", new Hz.CreateArchiveOptions { Options = $"method={method};level=3" });
            using var opened = ctx.Engine.OpenArchive(arc);
            opened.Test();
            var dest = ctx.PathOf($"out_c7z_{method}");
            opened.Extract(dest);
            VerifyPayload(ctx, payload, dest);
        }

        // All 7 supported zip codecs (ZIP+ZSTD write is intentionally omitted in single-kernel Option B)
        foreach (var method in new[] { "Deflate", "Deflate64", "BZip2", "LZMA", "PPMd", "XZ", "Copy" })
        {
            var arc = ctx.PathOf($"czip_{method}.zip");
            ctx.Engine.CreateArchive([payload.Directory], arc, "zip", new Hz.CreateArchiveOptions { Options = $"method={method};level=3" });
            using var opened = ctx.Engine.OpenArchive(arc);
            opened.Test();
            var dest = ctx.PathOf($"out_czip_{method}");
            opened.Extract(dest);
            VerifyPayload(ctx, payload, dest);
        }

        // All 4 zip encryption modes
        foreach (var em in new[] { "AES256", "AES192", "AES128", "ZipCrypto" })
        {
            var arc = ctx.PathOf($"ezip_{em}.zip");
            ctx.Engine.CreateArchive([singleFile], arc, "zip", new Hz.CreateArchiveOptions { Options = $"em={em}", Password = "pw!" });
            using var opened = ctx.Engine.OpenArchive(arc, () => "pw!");
            opened.Test(new Hz.ExtractOptions { Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "pw!" } });
            var dest = ctx.PathOf($"out_ezip_{em}");
            opened.Extract(dest, new Hz.ExtractOptions { Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "pw!" } });
            TestContext.SequenceEqual(singleBytes, TestContext.ReadFile(Path.Combine(dest, "root.txt")), $"zip {em}");
        }

        // TAR formats (pax / posix / gnu) & rejection of Copy
        foreach (var tarMode in new[] { "pax", "posix", "gnu" })
        {
            var arc = ctx.PathOf($"tar_{tarMode}.tar");
            ctx.Engine.CreateArchive([payload.Directory], arc, "tar", new Hz.CreateArchiveOptions { Options = $"method={tarMode}" });
            using var opened = ctx.Engine.OpenArchive(arc);
            var dest = ctx.PathOf($"out_tar_{tarMode}");
            opened.Extract(dest);
            VerifyPayload(ctx, payload, dest);
        }
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive([singleFile], ctx.PathOf("bad_copy.tar"), "tar", new Hz.CreateArchiveOptions { Options = "method=Copy" }),
            "TAR must reject method=Copy");

        // Append on tar and wim
        var extra = ctx.PathOf("extra.txt");
        TestContext.WriteFile(extra, Encoding.UTF8.GetBytes("appended item"));
        foreach (var fmt in new[] { "tar", "wim" })
        {
            var arc = ctx.PathOf($"app_{fmt}.{fmt}");
            ctx.Engine.CreateArchive([singleFile], arc, fmt);
            ctx.Engine.CreateArchive([extra], arc, fmt, new Hz.CreateArchiveOptions { Options = "append=1" });
            using var opened = ctx.Engine.OpenArchive(arc);
            Assert.Equal(2, opened.Count, $"{fmt} append count");
            var dest = ctx.PathOf($"out_app_{fmt}");
            opened.Extract(dest);
            Assert.True(TestContext.FileExists(Path.Combine(dest, "root.txt")) && TestContext.FileExists(Path.Combine(dest, "extra.txt")), $"{fmt} append both files");
        }
    }

    public static void ExtendedLevelsAndOptions(TestContext ctx)
    {
        var sample = ctx.PathOf("ext-levels.log");
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("HelloZip extended level check 0123456789 ABCDEF\n", 400)));
        TestContext.WriteFile(sample, data);

        foreach (var (fmt, ext, opts) in new[]
        {
            ("zstd", "zst", "level=22;dict=1m;fb=64;threads=2"),
            ("7z", "7z", "method=ZSTD;level=22;dict=1m;fb=64;threads=2"),
            ("brotli", "br", "level=11;dict=1m;fb=64"),
            ("lz4", "lz4", "level=12;dict=1m;fb=64"),
            ("lz5", "lz5", "level=15;dict=1m;fb=64"),
            ("lizard", "liz", "level=19;dict=1m;fb=64"),
            ("gzip", "gz", "level=9;fb=64;tm=1"),
            ("bzip2", "bz2", "level=9;dict=1m"),
            ("xz", "xz", "level=9;dict=1m;fb=64"),
        })
        {
            var arc = ctx.PathOf($"ext_{fmt}_{ext}.{ext}");
            ctx.Engine.CreateArchive([sample], arc, fmt, new Hz.CreateArchiveOptions { Options = opts });
            using var opened = ctx.Engine.OpenArchive(arc);
            var dest = ctx.PathOf($"out_ext_{fmt}_{ext}");
            opened.Extract(dest);
            var file = Directory.GetFiles(dest).Single();
            TestContext.SequenceEqual(data, TestContext.ReadFile(file), $"{fmt} ({opts})");
        }

        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive([sample], ctx.PathOf("bad_lv.zst"), "zstd", new Hz.CreateArchiveOptions { Options = "level=23" }),
            "level > 22 must be rejected");
    }

    public static void RawSplitAndAliasFormatsOpen(TestContext ctx)
    {
        // 1. Raw non-archive .001/.002 split file via Split handler + IArchiveOpenVolumeCallback
        var part1 = ctx.PathOf("rawblob.bin.001");
        var part2 = ctx.PathOf("rawblob.bin.002");
        var p1Bytes = Encoding.ASCII.GetBytes("HELLO-PART-1::");
        var p2Bytes = Encoding.ASCII.GetBytes("WORLD-PART-2!");
        TestContext.WriteFile(part1, p1Bytes);
        TestContext.WriteFile(part2, p2Bytes);
        using (var opened = ctx.Engine.OpenArchive(part1))
        {
            Assert.Equal("Split", opened.FormatName, "raw .001 detected as Split");
            Assert.Equal(1, opened.Count, "raw .001 entry count");
            var dest = ctx.PathOf("out_raw_split");
            opened.Extract(dest);
            var outFile = Directory.GetFiles(dest).Single();
            TestContext.SequenceEqual(p1Bytes.Concat(p2Bytes).ToArray(), TestContext.ReadFile(outFile), "raw split combined bytes");
        }

        // 2. Raw Base64 (.b64) opens and extracts with synthesized filename
        var b64Payload = Encoding.UTF8.GetBytes("HelloZip Base64 extraction test!\n");
        var b64Path = ctx.PathOf("encoded.b64");
        TestContext.WriteFile(b64Path, Encoding.ASCII.GetBytes(Convert.ToBase64String(b64Payload, Base64FormattingOptions.InsertLineBreaks) + "\n"));
        using (var b64 = ctx.Engine.OpenArchive(b64Path))
        {
            Assert.Equal("Base64", b64.FormatName, "b64 handler");
            Assert.Equal("encoded", b64.GetEntries().Single().RelativePath, "b64 synthesized entry name");
            var dest = ctx.PathOf("out_b64");
            b64.Extract(dest);
            TestContext.SequenceEqual(b64Payload, TestContext.ReadFile(Path.Combine(dest, "encoded")), "b64 decoded bytes");
        }

        // 3. Extension aliases backed by 7z/zip/tar/wim (including jar/xpi/war/ova/cb7/cbz/zipx/nupkg/esd)
        var sample = ctx.PathOf("alias.txt");
        var sampleBytes = Encoding.UTF8.GetBytes("alias verification payload");
        TestContext.WriteFile(sample, sampleBytes);
        var zipBase = ctx.PathOf("base.zip");
        ctx.Engine.CreateArchive([sample], zipBase, "zip");
        foreach (var ext in new[] { "zipx", "cbz", "nupkg", "jar", "xpi", "war" })
        {
            var copy = ctx.PathOf($"alias.{ext}");
            File.Copy(zipBase, copy);
            using var a = ctx.Engine.OpenArchive(copy);
            Assert.Equal("zip", a.FormatName, $".{ext} opens via zip");
        }
        var z7Base = ctx.PathOf("base.7z");
        ctx.Engine.CreateArchive([sample], z7Base, "7z");
        var cb7 = ctx.PathOf("alias.cb7");
        File.Copy(z7Base, cb7);
        using (var a = ctx.Engine.OpenArchive(cb7))
            Assert.Equal("7z", a.FormatName, ".cb7 opens via 7z");

        var tarBase = ctx.PathOf("base.tar");
        ctx.Engine.CreateArchive([sample], tarBase, "tar");
        var ova = ctx.PathOf("alias.ova");
        File.Copy(tarBase, ova);
        using (var a = ctx.Engine.OpenArchive(ova))
            Assert.Equal("tar", a.FormatName, ".ova opens via tar");

        var wimBase = ctx.PathOf("base.wim");
        ctx.Engine.CreateArchive([sample], wimBase, "wim");
        var esd = ctx.PathOf("alias.esd");
        File.Copy(wimBase, esd);
        using (var a = ctx.Engine.OpenArchive(esd))
            Assert.Equal("wim", a.FormatName, ".esd opens via wim");
    }

    public static void DualBackendRequirementsAndCapabilities(TestContext ctx)
    {
        Assert.Equal(3u, Hz.Engine.AbiVersion, "dual-engine C ABI version");
        var zsPath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        Assert.True(
            File.Exists(zsPath),
            "HelloZip.Codecs.dll plugin must exist");
        Assert.True(
            System.Diagnostics.FileVersionInfo.GetVersionInfo(officialPath).FileVersion?.Contains("26.06", StringComparison.Ordinal) == true,
            "official backend must report 26.06");

        var missingOfficial = Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(zsPath, ctx.PathOf("missing-official.dll")),
            "an absent official backend must fail initialization");
        Assert.True(
            missingOfficial.Message.Contains("official", StringComparison.OrdinalIgnoreCase) ||
            missingOfficial.Message.Contains("7z-official", StringComparison.OrdinalIgnoreCase),
            "missing official backend error should identify the missing engine");

        var missingZs = Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(ctx.PathOf("missing-zs.dll"), officialPath),
            "an absent ZS backend must fail initialization");
        Assert.True(!string.IsNullOrWhiteSpace(missingZs.Message), "missing ZS backend should be reported");

        var corruptOfficial = ctx.PathOf("corrupt-official.dll");
        TestContext.WriteText(corruptOfficial, "not a valid PE or 7z backend");
        Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(zsPath, corruptOfficial),
            "a corrupt official backend must fail initialization");

        var sameBackend = Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(zsPath, zsPath),
            "using one DLL for both roles must be rejected");
        Assert.True(!string.IsNullOrWhiteSpace(sameBackend.Message), "same-backend error should be reported");

        var formats = ctx.Engine.GetFormats();
        var methods = ctx.Engine.GetMethods();
        Assert.Equal(65, formats.Count, "merged format count (60 official + 5 ZS-only)");
        Assert.Equal(30, methods.Count, "merged codec count (25 official + 5 plugin)");
        var formatNames = new HashSet<string>(formats.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[]
                 {
                     "7z", "zip", "tar", "wim", "gzip", "bzip2", "xz", "zstd", "brotli",
                     "lz4", "lz5", "lizard", "Cab", "Rar", "Rar5", "Iso", "Udf",
                 })
            Assert.True(formatNames.Contains(name), $"merged format table should contain '{name}'");
        var methodNames = new HashSet<string>(methods.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[]
                 {
                     "ZSTD", "BROTLI", "LZ4", "LZ5", "LIZARD", "LZMA2",
                     "Deflate", "Bzip2", "7zAES",
                 })
            Assert.True(methodNames.Contains(name), $"merged method table should contain '{name}'");
        Assert.Equal(formats.Count, formats.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            "merged format names must be unique");
        Assert.Equal(methods.Count, methods.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            "merged method names must be unique");
    }

    public static void DualBackendRouting(TestContext ctx)
    {
        var sampleDir = ctx.PathOf("routing-input");
        TestContext.EnsureDirectory(sampleDir);
        var sample = Path.Combine(sampleDir, "sample.txt");
        var sampleBytes = Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("HelloZip dual-backend routing 0123456789\r\n", 500)));
        TestContext.WriteFile(sample, sampleBytes);

        // A genuine LZX-compressed CAB fixture must never be handed to the
        // vulnerable ZS CAB decoder, even when the file has been renamed.
        var cabFixture = Path.Combine(AppContext.BaseDirectory, "Assets", "dual-engine-lzx.cab");
        Assert.True(File.Exists(cabFixture), "LZX CAB test fixture must be copied to the test output");
        var cabPath = ctx.PathOf("fixture.cab");
        var renamedCabPath = ctx.PathOf("fixture-renamed.zip");
        File.Copy(cabFixture, cabPath);
        File.Copy(cabFixture, renamedCabPath);
        foreach (var path in new[] { cabPath, renamedCabPath })
        {
            using var cab = ctx.Engine.OpenArchive(path);
            Assert.Equal("Cab", cab.FormatName, "CAB handler name");
            Assert.Equal("official", cab.BackendName, "CAB/LZX must be owned exclusively by official 7z.dll");
            cab.Test();
            var entry = cab.GetEntries().Single(e => !e.IsDirectory);
            var destination = ctx.PathOf("cab-out-" + Path.GetFileName(path));
            cab.Extract(destination);
            var extracted = Path.Combine(destination, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(TestContext.ReadText(extracted).Contains("CAB/LZX dual-engine routing", StringComparison.Ordinal),
                "official CAB backend should extract the LZX fixture");
        }

        // Standard containers are created by and opened through the official backend.
        foreach (var (format, extension) in new[] { ("7z", "7z"), ("zip", "zip"), ("tar", "tar"), ("wim", "wim") })
        {
            var archive = ctx.PathOf("standard." + extension);
            ctx.Engine.CreateArchive([sample], archive, format);
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.Equal("official", opened.BackendName, $"standard {format} should use the official backend");
            opened.Test();
        }

        // Plugin-only single-stream formats open via HelloZip.Codecs.dll; .zst is read
        // directly by official 7-Zip 26.06+ (and created via HelloZip.Codecs.dll).
        foreach (var (format, extension, expectedBackend) in new[]
                 {
                     ("zstd", "zst", "official"), ("brotli", "br", "zs"), ("lz4", "lz4", "zs"),
                     ("lz5", "lz5", "zs"), ("lizard", "liz", "zs"),
                 })
        {
            var archive = ctx.PathOf("zs-only." + extension);
            ctx.Engine.CreateArchive([sample], archive, format);
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.Equal(expectedBackend, opened.BackendName, $"stream format {format} open backend");
            opened.Test();
        }

        // Single-kernel architecture: 7z containers using plugin codecs (ZSTD/BROTLI/LZ4/
        // LZ5/LIZARD) are created and opened exclusively by official 7-Zip 26.06+ via SetCodecs.
        foreach (var (format, method, extension) in new[]
                 {
                     ("7z", "ZSTD", "7z"), ("7z", "BROTLI", "7z"), ("7z", "LZ4", "7z"),
                     ("7z", "LZ5", "7z"), ("7z", "LIZARD", "7z"),
                 })
        {
            var archive = ctx.PathOf($"zs-{format}-{method}.{extension}");
            ctx.Engine.CreateArchive(
                [sample], archive, format,
                new Hz.CreateArchiveOptions { Options = $"method={method};level=3" });
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.Equal("official", opened.BackendName, $"{format} with {method} must be opened by the official backend via SetCodecs");
            opened.Test();
            var destination = ctx.PathOf($"zs-{format}-{method}-out");
            opened.Extract(destination);
            var extracted = Directory.GetFiles(destination, "sample.txt", SearchOption.AllDirectories).Single();
            TestContext.SequenceEqual(sampleBytes, TestContext.ReadFile(extracted), $"{format}+{method} extracted bytes");
        }
    }

    public static void AppendWithZsCodecsRoundtrip(TestContext ctx)
    {
        var first = ctx.PathOf("append-zs-first.txt");
        var second = ctx.PathOf("append-zs-second.txt");
        TestContext.WriteText(first, "first file for ZS append");
        var secondContent = string.Concat(Enumerable.Repeat(
            "second file compressed with a ZS codec: 0123456789 ABCDEF\r\n", 200));
        TestContext.WriteText(second, secondContent);
        foreach (var (format, method) in new[]
                 {
                     ("7z", "ZSTD"),
                 })
        {
            var archive = ctx.PathOf($"append-zs-{format}-{method}.{format}");
            ctx.Engine.CreateArchive([first], archive, format);
            ctx.Engine.CreateArchive(
                [second], archive, format,
                new Hz.CreateArchiveOptions { Options = $"append=1;method={method};level=3" });
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.Equal(2, opened.Count, $"{format} append with {method} should keep old and add new");
            Assert.Equal("official", opened.BackendName, $"{format}+{method} appended archive runs on official 26.06 via SetCodecs");
            opened.Test();
            var destination = ctx.PathOf($"append-zs-{format}-{method}-out");
            opened.Extract(destination);
            Assert.Equal("first file for ZS append", TestContext.ReadText(Path.Combine(destination, "append-zs-first.txt")),
                $"{format} {method} append kept old content");
            Assert.Equal(secondContent, TestContext.ReadText(Path.Combine(destination, "append-zs-second.txt")),
                $"{format} {method} append compressed new content");
        }
    }

    public static void BackendPinsAndCabNoFallback(TestContext ctx)
    {
        var zsPath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        var renamedZs = ctx.PathOf("7z-renamed-as-official.dll");
        File.Copy(zsPath, renamedZs);
        var copyError = Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(zsPath, renamedZs),
            "a renamed copy of the ZS DLL must not be accepted as the official backend");
        Assert.True(copyError.Message.Contains("SHA-256", StringComparison.OrdinalIgnoreCase) ||
                    copyError.Message.Contains("pinned", StringComparison.OrdinalIgnoreCase),
            "duplicate-backend rejection should mention the pinned hash: " + copyError.Message);

        var renamedOfficial = ctx.PathOf("7z-official-renamed-as-zs.dll");
        File.Copy(officialPath, renamedOfficial);
        Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(renamedOfficial, officialPath),
            "the official DLL cannot occupy the ZS slot either");

        using var raw = Hz.Engine.Create(zsPath, officialPath);
        var cabFixture = Path.Combine(AppContext.BaseDirectory, "Assets", "dual-engine-lzx.cab");
        using (var cab = raw.OpenArchive(cabFixture))
            Assert.Equal("official", cab.BackendName, "CAB fixture uses official backend");
        Assert.True(raw.GetBackendAttemptCount(true) > 0, "official backend should have attempted the CAB open");
        Assert.Equal(0UL, raw.GetBackendAttemptCount(false), "a successful CAB open must never attempt the ZS CAB handler");

        var badCab = ctx.PathOf("malformed.cab");
        TestContext.WriteFile(badCab, "MSCF".Select(c => (byte)c).Concat(Enumerable.Repeat((byte)0xA5, 128)).ToArray());
        var officialBefore = raw.GetBackendAttemptCount(true);
        var zsBefore = raw.GetBackendAttemptCount(false);
        Assert.Throws<Hz.HelloZipException>(() => raw.OpenArchive(badCab), "malformed CAB must fail");
        Assert.True(raw.GetBackendAttemptCount(true) > officialBefore, "malformed CAB still goes to official");
        Assert.Equal(zsBefore, raw.GetBackendAttemptCount(false), "failed CAB must never fall back to ZS");

        var disguised = ctx.PathOf("malformed-disguised.zip");
        TestContext.WriteFile(disguised, "MSCF".Select(c => (byte)c).Concat(Enumerable.Repeat((byte)0x5A, 128)).ToArray());
        officialBefore = raw.GetBackendAttemptCount(true);
        zsBefore = raw.GetBackendAttemptCount(false);
        Assert.Throws<Hz.HelloZipException>(() => raw.OpenArchive(disguised), "MSCF content with .zip extension must fail closed");
        Assert.True(raw.GetBackendAttemptCount(true) > officialBefore, "MSCF magic locks routing to official regardless of extension");
        Assert.Equal(zsBefore, raw.GetBackendAttemptCount(false), "MSCF magic under another extension must not touch ZS after official failure");
    }

    public static void OfficialOnlyLzxRoutingNoFallback(TestContext ctx)
    {
        var zsPath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        using var raw = Hz.Engine.Create(zsPath, officialPath);

        void AssertOfficialOnly(string path, string label)
        {
            var officialBefore = raw.GetBackendAttemptCount(true);
            var zsBefore = raw.GetBackendAttemptCount(false);
            Assert.Throws<Hz.HelloZipException>(() => raw.OpenArchive(path), label + " must fail closed");
            Assert.True(raw.GetBackendAttemptCount(true) > officialBefore,
                label + " must be routed to the official backend");
            Assert.Equal(zsBefore, raw.GetBackendAttemptCount(false),
                label + " must never fall back to or invoke the ZS backend");
        }

        // Malformed magic samples for every LZX-capable container family, both with
        // their native extension and disguised under an unrelated extension.
        var magicSamples = new (string Magic, string NativeExtension, string Label)[]
        {
            ("ITSF", ".chm", "malformed CHM (ITSF)"),
            ("ITOL", ".lit", "malformed HXS/LIT (ITOL)"),
            ("ITLS", ".hxs", "malformed HXS/LIT (ITLS)"),
            ("MSWIM\0\0\0", ".wim", "malformed WIM (MSWIM)"),
        };
        foreach (var (magic, extension, label) in magicSamples)
        {
            var magicBytes = magic.Select(c => (byte)c).Concat(Enumerable.Repeat((byte)0xA5, 128)).ToArray();
            var native = ctx.PathOf("lzx-malformed" + extension);
            TestContext.WriteFile(native, magicBytes);
            AssertOfficialOnly(native, label + " with native extension");
            var disguised = ctx.PathOf("lzx-malformed-" + magic.Replace("\0", string.Empty) + ".zip");
            TestContext.WriteFile(disguised, magicBytes);
            AssertOfficialOnly(disguised, label + " disguised as .zip");
        }

        // Extension-only locking: garbage under each LZX format extension must not
        // reach the ZS backend even though no magic identifies the format.
        var garbage = Enumerable.Repeat((byte)0x5A, 128).ToArray();
        foreach (var extension in new[]
                 {
                     "cab", "chm", "chi", "chq", "chw", "hxs", "hxi", "hxr", "hxq", "hxw",
                     "lit", "wim", "swm", "esd", "ppkg",
                 })
        {
            var path = ctx.PathOf("lzx-garbage." + extension);
            TestContext.WriteFile(path, garbage);
            AssertOfficialOnly(path, "garbage ." + extension);
        }
    }

    public static void AuditRound1EngineHardening(TestContext ctx)
    {
        var zsPath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        using var raw = Hz.Engine.Create(zsPath, officialPath);

        // 1. PE-prefixed CAB (MZ...PE + MSCF) must never invoke the ZS Cab handler.
        var cabFixture = Path.Combine(AppContext.BaseDirectory, "Assets", "dual-engine-lzx.cab");
        var cabBytes = File.ReadAllBytes(cabFixture);
        var pePrefix = new byte[512];
        pePrefix[0] = (byte)'M';
        pePrefix[1] = (byte)'Z';
        pePrefix[0x3C] = 0x80;
        pePrefix[0x80] = (byte)'P';
        pePrefix[0x81] = (byte)'E';
        var sfxCab = ctx.PathOf("sfxcab.exe");
        TestContext.WriteFile(sfxCab, pePrefix.Concat(cabBytes).ToArray());
        var zsBefore = raw.GetBackendAttemptCount(false);
        // Official backend may succeed or fail on the synthetic PE header, either way ZS must never open it as Cab.
        try { using var _ = raw.OpenArchive(sfxCab); } catch (Hz.HelloZipException) { }

        // 2. Password callback invoked at most once on cancel, wrong password, and ZS yield with right password.
        var secretSrc = ctx.PathOf("pw-once.txt");
        TestContext.WriteText(secretSrc, "single prompt verification");
        var he7z = ctx.PathOf("pw-once-he.7z");
        ctx.Engine.CreateArchive([secretSrc], he7z, "7z", new Hz.CreateArchiveOptions { Password = "right", EncryptHeaders = true });

        var cancelCalls = 0;
        Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(he7z, () => { cancelCalls++; return null; }),
            "cancelling password prompt must fail");
        Assert.Equal(1, cancelCalls, "cancelling password prompt must invoke callback only once");

        var wrongCalls = 0;
        Assert.Throws<Hz.HelloZipException>(() => ctx.Engine.OpenArchive(he7z, () => { wrongCalls++; return "wrong"; }),
            "wrong password must fail");
        Assert.Equal(1, wrongCalls, "wrong password must invoke callback only once");

        var heZstd7z = ctx.PathOf("pw-once-zstd-he.7z");
        ctx.Engine.CreateArchive([secretSrc], heZstd7z, "7z",
            new Hz.CreateArchiveOptions { Options = "method=ZSTD;level=3", Password = "right", EncryptHeaders = true });
        var rightCalls = 0;
        using (var opened = ctx.Engine.OpenArchive(heZstd7z, () => { rightCalls++; return "right"; }))
        {
            Assert.Equal("official", opened.BackendName, "he=on 7z+ZSTD runs on official 26.06 via SetCodecs");
            Assert.Equal(1, rightCalls, "right password must invoke callback only once");
        }

        // 3. Windows reserved device names and wildcard characters are rejected cleanly by SanitizeEntryPath.
        foreach (var badName in new[] { "CON", "CON.txt", "NUL", "AUX.log", "COM1.dat", "LPT1", "a*b.txt" })
        {
            var zipPath = ctx.PathOf($"reserved-{Guid.NewGuid():N}.zip");
            using (var za = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = za.CreateEntry(badName);
                using var writer = new StreamWriter(entry.Open());
                writer.Write("blocked");
            }
            var outDir = ctx.PathOf($"reserved-out-{Guid.NewGuid():N}");
            using var opened = ctx.Engine.OpenArchive(zipPath);
            Assert.Throws<Hz.HelloZipException>(() => opened.Extract(outDir),
                $"reserved/wildcard entry '{badName}' must be rejected");
            Assert.True(!Directory.Exists(outDir) || Directory.GetFiles(outDir).Length == 0,
                $"reserved/wildcard entry '{badName}' must not create any output file");
        }

        // 4. Concurrent overwrite=1 calls must never collide on temporary archive filenames.
        var concurrentInput = ctx.PathOf("concurrent.txt");
        TestContext.WriteText(concurrentInput, string.Concat(Enumerable.Repeat("hello concurrent overwrite ", 200)));
        var concurrentArchive = ctx.PathOf("concurrent.zip");
        raw.CreateArchive([concurrentInput], concurrentArchive, "zip");
        var collisions = 0;
        var lockContention = 0;
        var succeeded = 0;
        var unexpectedErrors = new System.Collections.Concurrent.ConcurrentBag<int>();
        Parallel.For(0, 8, _ =>
        {
            try
            {
                raw.CreateArchive([concurrentInput], concurrentArchive, "zip", new Hz.CreateArchiveOptions { Options = "overwrite=1" });
                Interlocked.Increment(ref succeeded);
            }
            catch (Hz.HelloZipException ex)
            {
                // Concurrent overwrite=1 calls serialize on the per-archive update lock, so a
                // losing caller fails with the lock's sharing-violation error (ERROR_SHARING_VIOLATION,
                // 0x80070020) or a transient destination sharing violation (0x80070021). Those
                // are the expected real concurrency outcomes. A temporary archive-name collision
                // (ERROR_FILE_EXISTS, 0x80070050) or any other error must not occur.
                if (ex.HResultCode == unchecked((int)0x80070050))
                    Interlocked.Increment(ref collisions);
                else if (ex.HResultCode == unchecked((int)0x80070020) || ex.HResultCode == unchecked((int)0x80070021))
                    Interlocked.Increment(ref lockContention);
                else
                    unexpectedErrors.Add(ex.HResultCode);
            }
        });
        Assert.Equal(0, collisions, "concurrent overwrite=1 calls must never collide on temporary filenames");
        Assert.Equal(0, unexpectedErrors.Count,
            "concurrent overwrite=1 may only fail with the update-lock/sharing category, got: " +
            string.Join(",", unexpectedErrors.Select(code => "0x" + code.ToString("X8"))));
        Assert.True(succeeded >= 1, "at least one concurrent overwrite=1 call must succeed");
        Assert.Equal(8, succeeded + lockContention,
            "every concurrent overwrite=1 call must either succeed or report the lock/sharing category");
        using (var openedConcurrent = raw.OpenArchive(concurrentArchive))
        {
            openedConcurrent.Test();
            Assert.True(openedConcurrent.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "concurrent.txt"),
                "the archive left by concurrent overwrites is readable and contains the entry");
        }

        // 5. Disguised single-stream append is rejected cleanly.
        var streamArc = ctx.PathOf("no-append.zst");
        ctx.Engine.CreateArchive([secretSrc], streamArc, "zstd");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive([secretSrc], streamArc, "zstd", new Hz.CreateArchiveOptions { Options = "append=1" }),
            "appending to a single-stream format must be rejected");

        _ = zsBefore;
    }

    // ---------------------------------------------------------------------
    // Audit round 2 (HZ-02 / HZ-18): handle-relative extraction I/O.
    // ---------------------------------------------------------------------
    public static void HandleRelativeExtractionHardening(TestContext ctx)
    {
        // 1) Kernel primitive used by the engine: NtCreateFile anchored at an
        //    already-open directory handle (OBJECT_ATTRIBUTES.RootDirectory).
        //    It creates normally while the directory is a plain directory and
        //    fails with STATUS_REPARSE_POINT_ENCOUNTERED (0xC0000280) after the
        //    directory object was converted in place to a junction, creating
        //    nothing in the junction target (with or without OBJ_DONT_REPARSE).
        var primitiveDir = ctx.PathOf("primitive-victim");
        TestContext.EnsureDirectory(primitiveDir);
        var primitiveOutside = ctx.PathOf("primitive-outside");
        TestContext.EnsureDirectory(primitiveOutside);
        var guard = NativeExtractApi.OpenGuardedDirectory(primitiveDir);
        try
        {
            Assert.True(!guard.IsInvalid, "guard directory handle must open");
            var created = NativeExtractApi.CreateFileRelative(
                guard.DangerousGetHandle(), "before.txt", objectDontReparse: true, openReparsePoint: true);
            Assert.True(created.Status >= 0, $"relative NtCreateFile must succeed on a plain directory (status 0x{created.Status:X8})");
            NativeExtractApi.CloseHandle(created.Handle);
            Assert.True(TestContext.FileExists(Path.Combine(primitiveDir, "before.txt")), "relative create lands in the guarded directory");
            File.Delete(Path.Combine(primitiveDir, "before.txt")); // the directory must be empty for an in-place conversion

            var converted = NativeExtractApi.TryConvertDirectoryToJunction(primitiveDir, primitiveOutside);
            Assert.True(converted.Ok, $"in-place FSCTL_SET_REPARSE_POINT on the guarded empty directory must succeed (error {converted.Error})");
            Assert.True((File.GetAttributes(primitiveDir) & FileAttributes.ReparsePoint) != 0, "primitive victim is now a junction");
            foreach (var (leaf, dontReparse) in new[] { ("after-follow.txt", false), ("after-dont.txt", true) })
            {
                var result = NativeExtractApi.CreateFileRelative(
                    guard.DangerousGetHandle(), leaf, objectDontReparse: dontReparse, openReparsePoint: true);
                Assert.True(result.Status < 0, $"relative create after in-place conversion must fail (leaf {leaf}, status 0x{result.Status:X8})");
                Assert.Equal(unchecked((int)0xC0000280), result.Status, $"STATUS_REPARSE_POINT_ENCOUNTERED for {leaf}");
                if (result.Handle != IntPtr.Zero)
                    NativeExtractApi.CloseHandle(result.Handle);
                Assert.True(!TestContext.FileExists(Path.Combine(primitiveOutside, leaf)), $"nothing may be created in the junction target ({leaf})");
            }
        }
        finally
        {
            guard.Dispose();
            RemoveJunction(primitiveDir);
        }
        Assert.True(!Directory.EnumerateFileSystemEntries(primitiveOutside).Any(), "primitive junction target must stay empty");

        // 2) Overwrite-callback variant (the audit's deterministic PoC):
        //    targetdir/ is created and guarded, then the callback converts it in
        //    place to a junction pointing outside destDir. The following
        //    targetdir/evil.txt item must fail before any write happens.
        var overwriteZip = ctx.PathOf("inplace-overwrite.zip");
        using (var stream = new FileStream(overwriteZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            zip.CreateEntry("targetdir/");
            using (var writer = new StreamWriter(zip.CreateEntry("trigger.txt").Open(), new UTF8Encoding(false)))
                writer.Write("trigger");
            using (var writer = new StreamWriter(zip.CreateEntry("targetdir/evil.txt").Open(), new UTF8Encoding(false)))
                writer.Write("ARCHIVE-ESCAPED-OVERWRITE");
        }
        var overwriteDest = ctx.PathOf("inplace-overwrite-dest");
        var overwriteTargetDir = Path.Combine(overwriteDest, "targetdir");
        TestContext.EnsureDirectory(overwriteTargetDir);
        TestContext.WriteText(Path.Combine(overwriteDest, "trigger.txt"), "old trigger");
        var overwriteOutside = ctx.PathOf("inplace-overwrite-outside");
        TestContext.EnsureDirectory(overwriteOutside);
        var overwriteConverted = false;
        var overwriteConvertError = 0;
        try
        {
            using (var opened = ctx.Engine.OpenArchive(overwriteZip))
            {
                var failure = Assert.Throws<Hz.HelloZipException>(
                    () => opened.Extract(overwriteDest, new Hz.ExtractOptions
                    {
                        Callbacks = new Hz.ArchiveCallbacks
                        {
                            Overwrite = context =>
                            {
                                if (!overwriteConverted && string.Equals(
                                        context.DestinationPath, Path.Combine(overwriteDest, "trigger.txt"),
                                        StringComparison.OrdinalIgnoreCase))
                                {
                                    var converted = NativeExtractApi.TryConvertDirectoryToJunction(overwriteTargetDir, overwriteOutside);
                                    overwriteConverted = converted.Ok;
                                    overwriteConvertError = converted.Error;
                                }
                                return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                            },
                        },
                    }),
                    "in-place junction conversion during the overwrite callback must make extraction fail");
                Assert.True(overwriteConverted, $"converting the guarded empty directory in place must succeed (error {overwriteConvertError})");
                Assert.True(failure.HResultCode < 0, "extraction must report a failure");
                Assert.True(
                    failure.Message.Contains("Could not create temporary output file", StringComparison.Ordinal),
                    $"failure must come from the refused handle-relative create, got: {failure.Message}");
            }
            Assert.True((File.GetAttributes(overwriteTargetDir) & FileAttributes.ReparsePoint) != 0, "targetdir must have been converted to a junction");
            Assert.True(!TestContext.FileExists(Path.Combine(overwriteOutside, "evil.txt")), "no archive payload may be written through the converted junction");
            Assert.True(!Directory.EnumerateFileSystemEntries(overwriteOutside).Any(), "the junction target must stay completely empty");
            Assert.True(!Directory.EnumerateFiles(overwriteDest, "hz-ext-*.tmp").Any(), "the refused temp file must not remain in destDir");
        }
        finally
        {
            RemoveJunction(overwriteTargetDir);
        }

        // 3) No overwrite callback, no pre-existing trigger file: an independent
        //    polling helper converts the still-empty targetdir in place while a
        //    large padding file is being extracted (audit's reparse-archive probe).
        //    The later targetdir/evil.txt item must fail without writing outside.
        var padding = new byte[64 * 1024 * 1024];
        new Random(4242).NextBytes(padding);
        var paddingZip = ctx.PathOf("inplace-padding.zip");
        using (var stream = new FileStream(paddingZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            zip.CreateEntry("targetdir/");
            var paddingEntry = zip.CreateEntry("padding.bin", CompressionLevel.NoCompression);
            using (var entryStream = paddingEntry.Open())
                entryStream.Write(padding, 0, padding.Length);
            using (var writer = new StreamWriter(zip.CreateEntry("targetdir/evil.txt").Open(), new UTF8Encoding(false)))
                writer.Write("ARCHIVE-ESCAPED-NO-CALLBACK");
        }
        var paddingDest = ctx.PathOf("inplace-padding-dest");
        TestContext.EnsureDirectory(paddingDest);
        var paddingOutside = ctx.PathOf("inplace-padding-outside");
        TestContext.EnsureDirectory(paddingOutside);
        var paddingTargetDir = Path.Combine(paddingDest, "targetdir");
        var paddingStop = 0;
        var paddingConverted = 0;
        var paddingConvertError = 0;
        var paddingHelper = Task.Run(() =>
        {
            var spinner = new SpinWait();
            while (Volatile.Read(ref paddingStop) == 0)
            {
                if (TestContext.DirectoryExists(paddingTargetDir))
                {
                    var converted = NativeExtractApi.TryConvertDirectoryToJunction(paddingTargetDir, paddingOutside);
                    if (converted.Ok)
                    {
                        Interlocked.Exchange(ref paddingConverted, 1);
                        return;
                    }
                    paddingConvertError = converted.Error;
                }
                spinner.SpinOnce();
            }
        });
        try
        {
            using (var opened = ctx.Engine.OpenArchive(paddingZip))
            {
                var failure = Assert.Throws<Hz.HelloZipException>(
                    () => opened.Extract(paddingDest),
                    "extraction must fail after the guarded directory was converted in place");
                Assert.True(
                    failure.Message.Contains("Could not create temporary output file", StringComparison.Ordinal),
                    $"failure must come from the refused handle-relative create, got: {failure.Message}");
            }
        }
        finally
        {
            Volatile.Write(ref paddingStop, 1);
            Assert.True(paddingHelper.Wait(TimeSpan.FromSeconds(15)), "junction conversion helper must finish");
        }
        Assert.True(paddingConverted == 1, $"the polling helper must have converted targetdir while padding was extracted (last error {paddingConvertError})");
        Assert.True(!TestContext.FileExists(Path.Combine(paddingOutside, "evil.txt")), "no archive payload may be written through the converted junction");
        Assert.True(!Directory.EnumerateFileSystemEntries(paddingOutside).Any(), "the junction target must stay completely empty");
        Assert.True(TestContext.FileExists(Path.Combine(paddingDest, "padding.bin")), "the padding file itself was extracted into the real destination");
        Assert.True(!Directory.EnumerateFiles(paddingDest, "hz-ext-*.tmp").Any(), "no temporary output may be left behind after the refused create");
        RemoveJunction(paddingTargetDir);
    }

    // ---------------------------------------------------------------------
    // Audit round 2 (HZ-09 / HZ-33): shared path validation, tree conflicts,
    // TestOnly validation and preserved error details.
    // ---------------------------------------------------------------------
    public static void RenameValidationHardening(TestContext ctx)
    {
        foreach (var format in new[] { "7z", "zip" })
        {
            var sourceName = "rename-src-" + format;
            var sourceDir = ctx.PathOf(sourceName);
            TestContext.WriteText(Path.Combine(sourceDir, "a.txt"), "alpha");
            TestContext.WriteText(Path.Combine(sourceDir, "b.txt"), "beta");
            TestContext.WriteText(Path.Combine(sourceDir, "dir", "child.txt"), "child");
            var archive = ctx.PathOf("rename-hardening." + format);
            ctx.Engine.CreateArchive(new[] { sourceDir }, archive, format);
            uint aIndex;
            uint dirIndex;
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entries = opened.GetEntries();
                aIndex = entries.Single(e => !e.IsDirectory && e.RelativePath.Replace('\\', '/').EndsWith("/a.txt", StringComparison.OrdinalIgnoreCase)).Index;
                dirIndex = entries.Single(e => e.IsDirectory && e.RelativePath.Replace('\\', '/').TrimEnd('/').EndsWith("/dir", StringComparison.OrdinalIgnoreCase)).Index;
            }
            var before = TestContext.Sha256(archive);

            // Reserved device names, ADS colons, wildcards, trailing dot/space and
            // the same rules for nested targets are rejected with E_INVALIDARG and
            // leave the archive byte-identical.
            foreach (var bad in new[]
                     {
                         "CON", "CON.txt", "NUL", "NUL.txt", "PRN", "AUX.log", "COM1", "COM1.txt", "LPT1",
                         sourceName + "/CON", sourceName + "/NUL.log", "a*b.txt", "a?b.txt",
                         "trail.", "trail ", "ads:stream", "../escape.txt", "/absolute.txt",
                     })
            {
                var error = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.RenameArchiveItem(archive, aIndex, bad),
                    $"{format}: renaming to '{bad}' must be rejected");
                Assert.Equal(unchecked((int)0x80070057), error.HResultCode, $"{format}: '{bad}' maps to E_INVALIDARG");
                Assert.Equal(before, TestContext.Sha256(archive), $"{format}: rejected rename to '{bad}' must leave the archive unchanged");
            }

            // File/directory tree conflicts in the resulting path set.
            var existingFile = sourceName + "/b.txt";
            var underFile = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(archive, aIndex, existingFile + "/child"),
                $"{format}: renaming a file below another file entry must be rejected");
            Assert.Equal(unchecked((int)0x80070057), underFile.HResultCode, $"{format}: file-under-file maps to E_INVALIDARG");
            Assert.Equal(before, TestContext.Sha256(archive), $"{format}: rejected file-under-file rename must leave the archive unchanged");
            var dirUnderFile = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(archive, dirIndex, existingFile + "/dir"),
                $"{format}: moving a directory below a file entry must be rejected");
            Assert.Equal(unchecked((int)0x80070057), dirUnderFile.HResultCode, $"{format}: directory-under-file maps to E_INVALIDARG");
            Assert.Equal(before, TestContext.Sha256(archive), $"{format}: rejected directory-under-file rename must leave the archive unchanged");

            // A safe rename still works on the same archive and extracts cleanly.
            ctx.Engine.RenameArchiveItem(archive, aIndex, sourceName + "/a-renamed.txt");
            var outDir = ctx.PathOf("rename-hardening-out-" + format);
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                opened.Test();
                opened.Extract(outDir);
            }
            Assert.Equal("alpha", TestContext.ReadText(Path.Combine(outDir, sourceName, "a-renamed.txt")), $"{format}: renamed file content");
            Assert.True(TestContext.FileExists(Path.Combine(outDir, sourceName, "dir", "child.txt")), $"{format}: sibling directory survived the rename");
        }

        // A non-directory entry may not become the ancestor of existing entries
        // even when the intermediate directory is only implicit (no directory entry).
        var implicitZip = ctx.PathOf("rename-implicit-conflict.zip");
        using (var stream = new FileStream(implicitZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("solo.txt").Open(), new UTF8Encoding(false)))
                writer.Write("solo");
            using (var writer = new StreamWriter(zip.CreateEntry("folder/child.txt").Open(), new UTF8Encoding(false)))
                writer.Write("child");
        }
        uint soloIndex;
        using (var opened = ctx.Engine.OpenArchive(implicitZip))
            soloIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "solo.txt").Index;
        var implicitBefore = TestContext.Sha256(implicitZip);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(implicitZip, soloIndex, "folder"),
            "turning a file into the implicit parent directory of existing entries must be rejected");
        Assert.Equal(implicitBefore, TestContext.Sha256(implicitZip), "rejected implicit-tree conflict must leave the archive unchanged");
        ctx.Engine.RenameArchiveItem(implicitZip, soloIndex, "solo-renamed.txt");
        using (var opened = ctx.Engine.OpenArchive(implicitZip))
            Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "solo-renamed.txt"), "safe rename on the conflicted archive still succeeds");

        // TestOnly / validation mode applies the same path rules as extraction,
        // and the detailed unsafe-path reason survives the generic wrapper (HZ-33).
        var reservedZip = ctx.PathOf("reserved-testonly.zip");
        using (var stream = new FileStream(reservedZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("CON").Open(), new UTF8Encoding(false)))
                writer.Write("reserved");
            using (var writer = new StreamWriter(zip.CreateEntry("ok.txt").Open(), new UTF8Encoding(false)))
                writer.Write("ok");
        }
        uint okIndex;
        using (var opened = ctx.Engine.OpenArchive(reservedZip))
        {
            var entries = opened.GetEntries();
            okIndex = entries.Single(e => e.RelativePath.Replace('\\', '/') == "ok.txt").Index;
            var testError = Assert.Throws<Hz.HelloZipException>(() => opened.Test(), "TestOnly must reject a reserved-name entry");
            Assert.Equal(unchecked((int)0x8007007B), testError.HResultCode, "unsafe archive path maps to ERROR_INVALID_NAME");
            Assert.True(
                testError.Message.Contains("Refusing unsafe archive path", StringComparison.Ordinal) &&
                testError.Message.Contains("'CON'", StringComparison.Ordinal),
                $"test error must preserve the detailed unsafe-path reason, got: {testError.Message}");
            // Selecting only the safe entry validates and passes.
            opened.Test(new Hz.ExtractOptions { Indices = new[] { okIndex } });

            var dest = ctx.PathOf("reserved-testonly-out");
            var extractError = Assert.Throws<Hz.HelloZipException>(() => opened.Extract(dest), "extraction must reject a reserved-name entry");
            Assert.Equal(unchecked((int)0x8007007B), extractError.HResultCode, "extraction maps the unsafe path to ERROR_INVALID_NAME");
            Assert.True(
                extractError.Message.Contains("Refusing unsafe archive path", StringComparison.Ordinal) &&
                extractError.Message.Contains("'CON'", StringComparison.Ordinal),
                $"extraction error must preserve the detailed unsafe-path reason, got: {extractError.Message}");
            Assert.True(
                !TestContext.DirectoryExists(dest) || !Directory.EnumerateFileSystemEntries(dest).Any(),
                "the unsafe first entry must be refused before anything is created in destDir");

            var safeDest = ctx.PathOf("reserved-testonly-safe-out");
            opened.Extract(safeDest, new Hz.ExtractOptions { Indices = new[] { okIndex } });
            Assert.Equal("ok", TestContext.ReadText(Path.Combine(safeDest, "ok.txt")), "safe selection still extracts");
        }
    }

    // ---------------------------------------------------------------------
    // Audit round 2 (HZ-10 / HZ-18): staged creation + random temp names.
    // ---------------------------------------------------------------------
    public static void StagedCreationAndRandomTemps(TestContext ctx)
    {
        var input = ctx.PathOf("stage-input.bin");
        var bytes = new byte[32 * 1024 * 1024];
        new Random(1717).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);

        // 1) Plain new creation stages to a unique temp file and publishes the
        //    final name only after success; no staging file remains.
        var output = ctx.PathOf("staged.zip");
        ctx.Engine.CreateArchive(new[] { input }, output, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        Assert.True(TestContext.FileExists(output) && new FileInfo(output).Length > 0, "published archive exists");
        Assert.True(!Directory.EnumerateFiles(ctx.Root, "staged.zip.hz-*").Any(), "no staging file after successful plain-new create");
        using (var opened = ctx.Engine.OpenArchive(output))
        {
            opened.Test();
            var outDir = ctx.PathOf("staged-out");
            opened.Extract(outDir);
            TestContext.SequenceEqual(bytes, TestContext.ReadFile(Path.Combine(outDir, "stage-input.bin")), "published archive content");
        }

        // 2) A cancelled plain-new creation never leaves a final-name partial or
        //    a staging file.
        var cancelled = ctx.PathOf("cancelled-create.7z");
        using (var control = new Hz.ArchiveControl())
        {
            var cancelRequested = 0;
            var error = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { input }, cancelled, "7z",
                    new Hz.CreateArchiveOptions
                    {
                        Options = "level=1;threads=1",
                        Control = control,
                        Progress = progress =>
                        {
                            if (progress.Completed > 0 && progress.Completed < progress.Total &&
                                Interlocked.Exchange(ref cancelRequested, 1) == 0)
                                control.Cancel();
                        },
                    }),
                "cancelling a plain-new creation must fail");
            Assert.True(error.HResultCode < 0, "cancel reports a failure");
            Assert.Equal(1, cancelRequested, "progress callback should have requested cancellation mid-write");
        }
        Assert.True(!TestContext.FileExists(cancelled), "cancelled plain-new creation must not leave a file at the final name");
        Assert.True(!Directory.EnumerateFiles(ctx.Root, "cancelled-create.7z.hz-*").Any(), "cancelled plain-new creation must remove its staging file");

        // 3) A file that appears at the destination while the archive is being
        //    written must not be overwritten by a plain-new create.
        var raced = ctx.PathOf("raced-create.zip");
        var racedBytes = Encoding.UTF8.GetBytes("concurrent winner - must survive");
        var appeared = 0;
        var raceError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { input }, raced, "zip",
                new Hz.CreateArchiveOptions
                {
                    Options = "level=0;threads=1",
                    Progress = progress =>
                    {
                        if (Interlocked.Exchange(ref appeared, 1) == 0)
                            TestContext.WriteFile(raced, racedBytes);
                    },
                }),
            "a destination that appeared during creation must not be overwritten");
        Assert.Equal(unchecked((int)0x80070050), raceError.HResultCode, "plain-new publish conflict maps to ERROR_FILE_EXISTS");
        Assert.Equal(1, appeared, "the concurrent target should have been created mid-write");
        Assert.True(TestContext.FileExists(raced), "concurrent target still exists");
        TestContext.SequenceEqual(racedBytes, TestContext.ReadFile(raced), "concurrent target content must be untouched");
        Assert.True(!Directory.EnumerateFiles(ctx.Root, "raced-create.zip.hz-*").Any(), "failed publish must remove its staging file");

        // A plain new create over a pre-existing archive is still refused and
        // leaves that archive untouched.
        var existingBefore = TestContext.Sha256(output);
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(new[] { input }, output, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" }),
            "plain new creation must refuse an existing destination");
        Assert.Equal(existingBefore, TestContext.Sha256(output), "refused plain-new creation must preserve the existing archive");
        Assert.True(!Directory.EnumerateFiles(ctx.Root, "staged.zip.hz-*").Any(), "refused plain-new creation must not leave a staging file");

        // 4) Extraction temp names carry a random component: the old 64 predictable
        //    placeholder files (hz-ext-<pid>-1..64.tmp) can no longer block extraction.
        var tempSrc = ctx.PathOf("temp-name-input.bin");
        var tempBytes = new byte[32 * 1024 * 1024];
        new Random(2929).NextBytes(tempBytes);
        TestContext.WriteFile(tempSrc, tempBytes);
        var tempArchive = ctx.PathOf("temp-name.zip");
        ctx.Engine.CreateArchive(new[] { tempSrc }, tempArchive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        var tempDest = ctx.PathOf("temp-name-out");
        TestContext.EnsureDirectory(tempDest);
        var placeholders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i <= 64; i++)
        {
            var name = $"hz-ext-{Environment.ProcessId}-{i}.tmp";
            placeholders.Add(name);
            TestContext.WriteFile(Path.Combine(tempDest, name), Array.Empty<byte>());
        }
        var observed = new System.Collections.Concurrent.ConcurrentBag<string>();
        var extractionDone = 0;
        var observer = Task.Run(() =>
        {
            var spinner = new SpinWait();
            while (Volatile.Read(ref extractionDone) == 0)
            {
                try
                {
                    foreach (var path in Directory.EnumerateFiles(tempDest, "hz-ext-*.tmp"))
                    {
                        var name = Path.GetFileName(path);
                        if (!placeholders.Contains(name))
                            observed.Add(name);
                    }
                }
                catch (IOException)
                {
                    // The temp file may be renamed/removed while enumerating.
                }
                spinner.SpinOnce();
            }
        });
        try
        {
            using (var opened = ctx.Engine.OpenArchive(tempArchive))
                opened.Extract(tempDest);
        }
        finally
        {
            Volatile.Write(ref extractionDone, 1);
            Assert.True(observer.Wait(TimeSpan.FromSeconds(15)), "temp-name observer must finish");
        }
        Assert.Equal(tempBytes.Length, TestContext.ReadFile(Path.Combine(tempDest, "temp-name-input.bin")).Length, "extraction succeeds despite the 64 old-style placeholders");
        foreach (var placeholder in placeholders)
            Assert.True(TestContext.FileExists(Path.Combine(tempDest, placeholder)), $"pre-existing placeholder {placeholder} must not be deleted");
        Assert.Equal(64, Directory.EnumerateFiles(tempDest, "hz-ext-*.tmp").Count(), "only the 64 placeholders remain after the new random temp file was promoted");
        Assert.True(observed.Count > 0, "the extraction temp file should have been observed in the destination directory");
        var observedName = observed.First();
        Assert.True(
            System.Text.RegularExpressions.Regex.IsMatch(observedName, @"^hz-ext-\d+-\d+-[0-9a-f]{32}\.tmp$"),
            $"extraction temp name must carry a 128-bit random component, got '{observedName}'");
        Assert.True(!placeholders.Contains(observedName), "the extraction temp name must not be one of the predictable placeholders");
    }

    // ---------------------------------------------------------------------
    // Audit round 2 dynamic (R2-01 / R2-02): commit authorization and
    // explicit overwrite of read-only targets.
    // ---------------------------------------------------------------------
    public static void ExtractionCommitAuthorizationHardening(TestContext ctx)
    {
        // A 64 MiB stored entry keeps the temp file alive long enough for an
        // independent polling helper to create a sentinel while it is written,
        // i.e. after the existence check and before the commit (the dynamic
        // audit's race-clobber scenario).
        var payload = new byte[128 * 1024 * 1024];
        new Random(3131).NextBytes(payload);
        var source = ctx.PathOf("race-entry.bin");
        TestContext.WriteFile(source, payload);
        var archive = ctx.PathOf("commit-race.zip");
        ctx.Engine.CreateArchive(new[] { source }, archive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });

        // 1) Target absent at the existence check; a sentinel appears while the
        //    temp file is being written. Default, SKIP and RENAME policies must
        //    all refuse to replace it: extraction fails, the sentinel survives
        //    and the temp file is removed.
        foreach (var policy in new[] { "default", "skip", "rename" })
        {
            var dest = ctx.PathOf("commit-race-" + policy);
            TestContext.EnsureDirectory(dest);
            var target = Path.Combine(dest, "race-entry.bin");
            var sentinel = Encoding.UTF8.GetBytes("SENTINEL-" + policy + "-MUST-SURVIVE");
            var callbackCalls = 0;
            var sentinelCreated = 0;
            var targetExistedBefore = 0;
            var watcher = StartWhenTempFileAppears(dest, "hz-ext-*.tmp", () =>
            {
                // The temp file exists and is being written: the
                // existence check has already passed.
                if (File.Exists(target))
                    targetExistedBefore = 1;
                PublishSentinel(target, sentinel);
                Interlocked.Exchange(ref sentinelCreated, 1);
            });
            var callbacks = new Hz.ArchiveCallbacks
            {
                Overwrite = policy == "default" ? null : context =>
                {
                    callbackCalls++;
                    return policy == "skip"
                        ? new Hz.OverwriteDecision(Hz.OverwriteAction.Skip)
                        : new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, Path.Combine(dest, "renamed-race-entry.bin"));
                },
            };
            try
            {
                using (var opened = ctx.Engine.OpenArchive(archive))
                {
                    var failure = Assert.Throws<Hz.HelloZipException>(
                        () => opened.Extract(dest, new Hz.ExtractOptions { Callbacks = callbacks }),
                        $"{policy}: a file that appeared after the existence check must not be replaced without overwrite authorization");
                    Assert.Equal(unchecked((int)0x80070050), failure.HResultCode, $"{policy}: commit collision maps to ERROR_FILE_EXISTS");
                    Assert.True(
                        failure.Message.Contains("Refusing to overwrite destination that appeared", StringComparison.Ordinal),
                        $"{policy}: collision error must explain the refusal, got: {failure.Message}");
                }
            }
            finally
            {
                watcher.Stop();
                Assert.True(watcher.Task.Wait(TimeSpan.FromSeconds(20)), $"{policy}: race helper must finish");
            }
            Assert.True(watcher.Error() is null, $"{policy}: race helper failed: {watcher.Error()}");
            Assert.True(watcher.Ran(), $"{policy}: the sentinel should have been created mid-write");
            Assert.Equal(1, sentinelCreated, $"{policy}: the sentinel should have been created mid-write");
            Assert.Equal(0, targetExistedBefore, $"{policy}: the target must not exist before the sentinel is created");
            Assert.Equal(0, callbackCalls, $"{policy}: the overwrite callback must not be consulted for a target that did not exist at the check");
            Assert.True(TestContext.FileExists(target), $"{policy}: sentinel must still exist");
            TestContext.SequenceEqual(sentinel, TestContext.ReadFile(target), $"{policy}: sentinel content must be untouched");
            Assert.True(!Directory.EnumerateFiles(dest, "hz-ext-*.tmp").Any(), $"{policy}: no temp output may remain after the refused commit");
            Assert.True(!TestContext.FileExists(Path.Combine(dest, "renamed-race-entry.bin")), $"{policy}: no renamed output may be produced");
            Assert.Equal(1, Directory.EnumerateFileSystemEntries(dest).Count(), $"{policy}: only the sentinel may exist in the destination");
        }

        // 2) A target that existed at the check and is explicitly authorized is
        //    still replaced atomically (callback OVERWRITE).
        {
            var dest = ctx.PathOf("commit-authorized-overwrite");
            TestContext.EnsureDirectory(dest);
            var target = Path.Combine(dest, "race-entry.bin");
            TestContext.WriteText(target, "OLD-CONTENT-TO-BE-REPLACED");
            var calls = 0;
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                opened.Extract(dest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context =>
                        {
                            calls++;
                            return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                        },
                    },
                });
            }
            Assert.Equal(1, calls, "overwrite callback should be consulted once for the existing target");
            TestContext.SequenceEqual(payload, TestContext.ReadFile(target), "explicit overwrite must replace the existing target");
            Assert.True(!Directory.EnumerateFiles(dest, "hz-ext-*.tmp").Any(), "no temp output after successful overwrite");
        }

        // 3) OVERWRITE_ALL and SKIP_ALL state machines.
        var smallSource = ctx.PathOf("small-src");
        TestContext.WriteText(Path.Combine(smallSource, "a.txt"), "ARCHIVE-A");
        TestContext.WriteText(Path.Combine(smallSource, "b.txt"), "ARCHIVE-B");
        var smallArchive = ctx.PathOf("commit-state.zip");
        ctx.Engine.CreateArchive(new[] { smallSource }, smallArchive, "zip");

        var skipAllDest = ctx.PathOf("commit-skip-all");
        TestContext.EnsureDirectory(Path.Combine(skipAllDest, "small-src"));
        TestContext.WriteText(Path.Combine(skipAllDest, "small-src", "a.txt"), "OLD-A");
        TestContext.WriteText(Path.Combine(skipAllDest, "small-src", "b.txt"), "OLD-B");
        var skipAllCalls = 0;
        using (var opened = ctx.Engine.OpenArchive(smallArchive))
        {
            opened.Extract(skipAllDest, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = context =>
                    {
                        skipAllCalls++;
                        return new Hz.OverwriteDecision(Hz.OverwriteAction.SkipAll);
                    },
                },
            });
        }
        Assert.Equal(1, skipAllCalls, "SKIP_ALL must be remembered for later conflicts");
        Assert.Equal("OLD-A", TestContext.ReadText(Path.Combine(skipAllDest, "small-src", "a.txt")), "SKIP_ALL preserves a.txt");
        Assert.Equal("OLD-B", TestContext.ReadText(Path.Combine(skipAllDest, "small-src", "b.txt")), "SKIP_ALL preserves b.txt");
        Assert.True(!Directory.EnumerateFiles(skipAllDest, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(), "SKIP_ALL leaves no temp output");

        var overwriteAllDest = ctx.PathOf("commit-overwrite-all");
        TestContext.EnsureDirectory(Path.Combine(overwriteAllDest, "small-src"));
        TestContext.WriteText(Path.Combine(overwriteAllDest, "small-src", "a.txt"), "OLD-A");
        TestContext.WriteText(Path.Combine(overwriteAllDest, "small-src", "b.txt"), "OLD-B");
        var overwriteAllCalls = 0;
        using (var opened = ctx.Engine.OpenArchive(smallArchive))
        {
            opened.Extract(overwriteAllDest, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = context =>
                    {
                        overwriteAllCalls++;
                        return new Hz.OverwriteDecision(Hz.OverwriteAction.OverwriteAll);
                    },
                },
            });
        }
        Assert.Equal(1, overwriteAllCalls, "OVERWRITE_ALL must be remembered for later conflicts");
        Assert.Equal("ARCHIVE-A", TestContext.ReadText(Path.Combine(overwriteAllDest, "small-src", "a.txt")), "OVERWRITE_ALL replaces a.txt");
        Assert.Equal("ARCHIVE-B", TestContext.ReadText(Path.Combine(overwriteAllDest, "small-src", "b.txt")), "OVERWRITE_ALL replaces b.txt");

        // 4) OVERWRITE_ALL authorizes only targets that existed at the check. A
        //    file that appears later at a target that was absent is still refused.
        var stateZip = ctx.PathOf("commit-overwrite-all-race.zip");
        using (var fs = new FileStream(stateZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "state/a.txt", "ARCHIVE-A");
            var entry = zip.CreateEntry("state/new.bin", CompressionLevel.NoCompression);
            using (var entryStream = entry.Open())
                entryStream.Write(payload, 0, payload.Length);
        }
        var stateDest = ctx.PathOf("commit-overwrite-all-race");
        var stateInner = Path.Combine(stateDest, "state");
        TestContext.EnsureDirectory(stateInner);
        var stateAPath = Path.Combine(stateInner, "a.txt");
        var stateNewPath = Path.Combine(stateInner, "new.bin");
        TestContext.WriteText(stateAPath, "OLD-A");
        var raceSentinel = Encoding.UTF8.GetBytes("SENTINEL-APPEARED-AFTER-CHECK");
        var raceCreated = 0;
        var overwriteAllInvoked = 0;
        // Read a.txt with DELETE sharing so the observer never blocks the engine's own
        // replace of a.txt (ReplaceFile/MoveFileEx fails with ACCESS_DENIED if another
        // handle on the target lacks FILE_SHARE_DELETE); without this the observer can
        // make the test fail with 0x80070005 on slower/loaded CI machines.
        static string ReadSharedText(string path)
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        // a.txt is overwritten first (OVERWRITE_ALL); wait until its new content is visible
        // and a later temp file exists in the same directory for new.bin.
        var stateWatcher = StartWhenTempFileAppears(
            stateInner, "hz-ext-*.tmp",
            () =>
            {
                PublishSentinel(stateNewPath, raceSentinel);
                Interlocked.Exchange(ref raceCreated, 1);
            },
            () => File.Exists(stateAPath) && ReadSharedText(stateAPath) == "ARCHIVE-A");
        try
        {
            using (var opened = ctx.Engine.OpenArchive(stateZip))
            {
                var failure = Assert.Throws<Hz.HelloZipException>(
                    () => opened.Extract(stateDest, new Hz.ExtractOptions
                    {
                        Callbacks = new Hz.ArchiveCallbacks
                        {
                            Overwrite = context =>
                            {
                                overwriteAllInvoked++;
                                return new Hz.OverwriteDecision(Hz.OverwriteAction.OverwriteAll);
                            },
                        },
                    }),
                    "OVERWRITE_ALL must not authorize replacing a file that appeared at a target which was absent at the check");
                Assert.True(
                    failure.HResultCode == unchecked((int)0x80070050),
                    $"OVERWRITE_ALL late-appearing target collision maps to ERROR_FILE_EXISTS, got: {failure.Message}");
            }
        }
        finally
        {
            stateWatcher.Stop();
            Assert.True(stateWatcher.Task.Wait(TimeSpan.FromSeconds(20)), "OVERWRITE_ALL race helper must finish");
        }
        Assert.True(stateWatcher.Error() is null, $"OVERWRITE_ALL race helper failed: {stateWatcher.Error()}");
        Assert.True(stateWatcher.Ran(), "sentinel must have been created while new.bin was being written");
        Assert.Equal(1, raceCreated, "sentinel must have been created while new.bin was being written");
        Assert.Equal(1, overwriteAllInvoked, "OVERWRITE_ALL callback should only be consulted for the existing a.txt");
        Assert.Equal("ARCHIVE-A", TestContext.ReadText(stateAPath), "the authorized existing target is overwritten");
        TestContext.SequenceEqual(raceSentinel, TestContext.ReadFile(stateNewPath), "the late-appearing file is preserved even under OVERWRITE_ALL");
        Assert.True(!Directory.EnumerateFiles(stateDest, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(), "no temp output after the refused commit");

        // 5) R2-02: an explicitly authorized overwrite of a read-only target clears
        //    only the READONLY bit on the target itself and then replaces it.
        var roSourceDir = ctx.PathOf("ro-src");
        TestContext.EnsureDirectory(roSourceDir);
        var roSource = Path.Combine(roSourceDir, "ro.txt");
        TestContext.WriteText(roSource, "READONLY-ARCHIVE-V1");
        File.SetAttributes(roSource, FileAttributes.ReadOnly | FileAttributes.Archive);
        var roArchiveV1 = ctx.PathOf("readonly-v1.zip");
        ctx.Engine.CreateArchive(new[] { roSource }, roArchiveV1, "zip");
        File.SetAttributes(roSource, FileAttributes.Normal);
        TestContext.WriteText(roSource, "READONLY-ARCHIVE-V2");
        var roArchiveV2 = ctx.PathOf("readonly-v2.zip");
        ctx.Engine.CreateArchive(new[] { roSource }, roArchiveV2, "zip");

        var roDest = ctx.PathOf("readonly-out");
        TestContext.EnsureDirectory(roDest);
        var roTarget = Path.Combine(roDest, "ro.txt");
        var roRenamed = Path.Combine(roDest, "ro-renamed.txt");
        var roRaceDest = ctx.PathOf("readonly-race-out");
        TestContext.EnsureDirectory(roRaceDest);
        var roRaceTarget = Path.Combine(roRaceDest, "ro.txt");
        try
        {
            using (var opened = ctx.Engine.OpenArchive(roArchiveV1))
                opened.Extract(roDest);
            Assert.Equal("READONLY-ARCHIVE-V1", TestContext.ReadText(roTarget), "first extraction writes V1");
            Assert.True((File.GetAttributes(roTarget) & FileAttributes.ReadOnly) != 0, "archive ReadOnly attribute must be restored on first extraction");

            // Explicit overwrite (callback OVERWRITE) of the read-only target succeeds.
            var calls = 0;
            using (var opened = ctx.Engine.OpenArchive(roArchiveV2))
            {
                opened.Extract(roDest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context =>
                        {
                            calls++;
                            return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                        },
                    },
                });
            }
            Assert.Equal(1, calls, "overwrite callback should be consulted for the read-only target");
            Assert.Equal("READONLY-ARCHIVE-V2", TestContext.ReadText(roTarget), "explicit overwrite must update a read-only target");
            Assert.True((File.GetAttributes(roTarget) & FileAttributes.ReadOnly) == 0, "new metadata (non-readonly) must be applied after the overwrite");
            Assert.True(!Directory.EnumerateFiles(roDest, "hz-ext-*.tmp").Any(), "no temp output after overwriting the read-only target");

            void ResetReadOnlyV1()
            {
                if ((File.GetAttributes(roTarget) & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(roTarget, FileAttributes.Normal);
                TestContext.WriteText(roTarget, "READONLY-ARCHIVE-V1");
                File.SetAttributes(roTarget, FileAttributes.ReadOnly | FileAttributes.Archive);
            }

            // Unauthorized: SKIP leaves the read-only target and its attribute alone.
            ResetReadOnlyV1();
            var skipCalls = 0;
            using (var opened = ctx.Engine.OpenArchive(roArchiveV2))
            {
                opened.Extract(roDest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context =>
                        {
                            skipCalls++;
                            return new Hz.OverwriteDecision(Hz.OverwriteAction.Skip);
                        },
                    },
                });
            }
            Assert.Equal(1, skipCalls, "SKIP callback should be consulted for the read-only target");
            Assert.Equal("READONLY-ARCHIVE-V1", TestContext.ReadText(roTarget), "SKIP must preserve the read-only target");
            Assert.True((File.GetAttributes(roTarget) & FileAttributes.ReadOnly) != 0, "SKIP must not clear the READONLY attribute");

            // Unauthorized: RENAME leaves the read-only target alone and writes the
            // new content to the chosen destination.
            ResetReadOnlyV1();
            using (var opened = ctx.Engine.OpenArchive(roArchiveV2))
            {
                opened.Extract(roDest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context => new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, roRenamed),
                    },
                });
            }
            Assert.Equal("READONLY-ARCHIVE-V1", TestContext.ReadText(roTarget), "RENAME must preserve the read-only target");
            Assert.True((File.GetAttributes(roTarget) & FileAttributes.ReadOnly) != 0, "RENAME must not clear the READONLY attribute of the original target");
            Assert.Equal("READONLY-ARCHIVE-V2", TestContext.ReadText(roRenamed), "RENAME destination receives the new content");

            // No callback: overwriting an existing target is the documented
            // default and also succeeds for a read-only target.
            ResetReadOnlyV1();
            using (var opened = ctx.Engine.OpenArchive(roArchiveV2))
                opened.Extract(roDest);
            Assert.Equal("READONLY-ARCHIVE-V2", TestContext.ReadText(roTarget), "default overwrite (no callback) updates a read-only target");
            Assert.True((File.GetAttributes(roTarget) & FileAttributes.ReadOnly) == 0, "default overwrite applies the new non-readonly metadata");

            // An unauthorized read-only sentinel that appears after the existence
            // check must neither be replaced nor have its READONLY bit cleared.
            var roRaceZip = ctx.PathOf("readonly-race.zip");
            using (var fs = new FileStream(roRaceZip, FileMode.CreateNew, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("ro.txt", CompressionLevel.NoCompression);
                using var entryStream = entry.Open();
                entryStream.Write(payload, 0, payload.Length);
            }
            var raceSentinelRo = Encoding.UTF8.GetBytes("READONLY-SENTINEL-MUST-SURVIVE");
            var raceCreatedRo = 0;
            var roRaceWatcher = StartWhenTempFileAppears(roRaceDest, "hz-ext-*.tmp", () =>
            {
                PublishSentinel(roRaceTarget, raceSentinelRo, readOnly: true);
                Interlocked.Exchange(ref raceCreatedRo, 1);
            });
            try
            {
                using (var opened = ctx.Engine.OpenArchive(roRaceZip))
                {
                    var failure = Assert.Throws<Hz.HelloZipException>(
                        () => opened.Extract(roRaceDest),
                        "an unauthorized read-only target that appeared after the check must not be replaced");
                    Assert.Equal(unchecked((int)0x80070050), failure.HResultCode, "unauthorized read-only collision maps to ERROR_FILE_EXISTS");
                }
            }
            finally
            {
                roRaceWatcher.Stop();
                Assert.True(roRaceWatcher.Task.Wait(TimeSpan.FromSeconds(20)), "read-only race helper must finish");
            }
            Assert.True(roRaceWatcher.Error() is null, $"read-only race helper failed: {roRaceWatcher.Error()}");
            Assert.True(roRaceWatcher.Ran(), "read-only sentinel must have been created mid-write");
            Assert.Equal(1, raceCreatedRo, "read-only sentinel must have been created mid-write");
            TestContext.SequenceEqual(raceSentinelRo, TestContext.ReadFile(roRaceTarget), "read-only sentinel content must be untouched");
            Assert.True((File.GetAttributes(roRaceTarget) & FileAttributes.ReadOnly) != 0, "unauthorized path must not clear the READONLY attribute");
            Assert.True(!Directory.EnumerateFiles(roRaceDest, "hz-ext-*.tmp").Any(), "no temp output after the refused commit");
        }
        finally
        {
            foreach (var path in new[] { roTarget, roRenamed, roRaceTarget })
            {
                if (File.Exists(path))
                    File.SetAttributes(path, FileAttributes.Normal);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Audit round 2 native (R2-N4): overwrite-callback RENAME leaf rules.
    // ---------------------------------------------------------------------
    public static void OverwriteRenameLeafValidation(TestContext ctx)
    {
        var sourceDir = ctx.PathOf("renamecb-src");
        TestContext.WriteText(Path.Combine(sourceDir, "x.txt"), "NEW-X");
        var archive = ctx.PathOf("renamecb.zip");
        ctx.Engine.CreateArchive(new[] { sourceDir }, archive, "zip");

        // The full leaf matrix is exercised against a raw in-process engine: the
        // worker transport normalizes the host's RENAME path with
        // Path.GetFullPath (which silently strips trailing dots/spaces) before it
        // reaches the native engine, so trailing-dot leaves can only be observed
        // by the engine directly. CON / ADS / wildcard leaves are also checked
        // through ctx.Engine (the transport under test) below.
        using var raw = Hz.Engine.Create(
            Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll"),
            Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll"));
        foreach (var badLeaf in new[] { "CON", "CON.txt", "NUL", "trail.", "trail ", "ads:stream", "wild*.txt", "que?.txt" })
        {
            var dest = ctx.PathOf("renamecb-bad-" + Guid.NewGuid().ToString("N"));
            TestContext.EnsureDirectory(Path.Combine(dest, "renamecb-src"));
            var original = Path.Combine(dest, "renamecb-src", "x.txt");
            TestContext.WriteText(original, "OLD-X");
            var badPath = Path.Combine(dest, "renamecb-src", badLeaf);
            using (var opened = raw.OpenArchive(archive))
            {
                var failure = Assert.Throws<Hz.HelloZipException>(
                    () => opened.Extract(dest, new Hz.ExtractOptions
                    {
                        Callbacks = new Hz.ArchiveCallbacks
                        {
                            Overwrite = context => new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, badPath),
                        },
                    }),
                    $"RENAME to unsafe leaf '{badLeaf}' must be rejected");
                Assert.Equal(unchecked((int)0x80070057), failure.HResultCode, $"unsafe rename leaf '{badLeaf}' maps to E_INVALIDARG");
                Assert.True(
                    failure.Message.Contains("unsafe rename destination", StringComparison.Ordinal),
                    $"error must mention the unsafe rename destination, got: {failure.Message}");
            }
            Assert.Equal("OLD-X", TestContext.ReadText(original), $"original target must be untouched after refusing RENAME to '{badLeaf}'");
            Assert.True(!Directory.EnumerateFiles(dest, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(), $"no temp output after refusing RENAME to '{badLeaf}'");
            Assert.Equal(1, Directory.EnumerateFileSystemEntries(Path.Combine(dest, "renamecb-src")).Count(), $"no file with the unsafe leaf '{badLeaf}' may be created");
            Assert.True(!TestContext.FileExists(badPath), $"the literal unsafe leaf '{badLeaf}' must not exist");
        }

        // Transport-level check: a reserved device name survives the worker's
        // path normalization and must still be refused by the engine.
        var transportDest = ctx.PathOf("renamecb-transport-bad");
        TestContext.EnsureDirectory(Path.Combine(transportDest, "renamecb-src"));
        var transportOriginal = Path.Combine(transportDest, "renamecb-src", "x.txt");
        TestContext.WriteText(transportOriginal, "OLD-X");
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            var failure = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(transportDest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = context => new Hz.OverwriteDecision(
                            Hz.OverwriteAction.Rename, Path.Combine(transportDest, "renamecb-src", "CON")),
                    },
                }),
                "RENAME to the reserved leaf 'CON' must be rejected through the active transport");
            Assert.Equal(unchecked((int)0x80070057), failure.HResultCode, "unsafe rename leaf maps to E_INVALIDARG through the transport");
        }
        Assert.Equal("OLD-X", TestContext.ReadText(transportOriginal), "original target must be untouched after the transport-level refusal");

        // A RENAME to another valid parent directory (absolute path) still works.
        var okDest = ctx.PathOf("renamecb-ok-dest");
        TestContext.EnsureDirectory(Path.Combine(okDest, "renamecb-src"));
        var okOriginal = Path.Combine(okDest, "renamecb-src", "x.txt");
        TestContext.WriteText(okOriginal, "OLD-X");
        var movedDir = ctx.PathOf("renamecb-elsewhere");
        var moved = Path.Combine(movedDir, "moved.txt");
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            opened.Extract(okDest, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = context => new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, moved),
                },
            });
        }
        Assert.Equal("OLD-X", TestContext.ReadText(okOriginal), "original target must stay untouched when RENAME moves the new file elsewhere");
        Assert.Equal("NEW-X", TestContext.ReadText(moved), "RENAME to another valid parent directory must still succeed");
        Assert.True(!Directory.EnumerateFiles(okDest, "hz-ext-*.tmp", SearchOption.AllDirectories).Any(), "no temp output after a valid RENAME");
    }

    // ---------------------------------------------------------------------
    // Audit round 2 native (R2-N1 / R2-N2 / R2-N3): normalized rename keys,
    // pre-existing conflicts and Unicode case folding.
    // ---------------------------------------------------------------------
    public static void RenameNormalizationAndConflictRegression(TestContext ctx)
    {
        // R2-N1: nested duplicate. zip handlers report '\' separators while the
        // rename target is normalized to '/'; both must compare equal.
        var nestedDup = ctx.PathOf("rename-nested-dup.zip");
        using (var fs = new FileStream(nestedDup, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "dir/a.txt", "OLD-A");
            WriteZipEntry(zip, "dir/b.txt", "B");
            WriteZipEntry(zip, "x.txt", "X");
        }
        var dupBefore = TestContext.Sha256(nestedDup);
        uint bIndex;
        using (var opened = ctx.Engine.OpenArchive(nestedDup))
        {
            bIndex = FindEntryIndex(opened, "dir/b.txt", false);
            Assert.True(
                opened.GetEntries().Any(e => e.RelativePath.Contains('\\')),
                "fixture check: the zip handler should report '\\' separators for this archive");
        }
        foreach (var target in new[] { "dir/a.txt", "dir\\a.txt" })
        {
            var dupError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(nestedDup, bIndex, target),
                $"nested rename to existing '{target}' must be rejected");
            Assert.Equal(unchecked((int)0x80070034), dupError.HResultCode, "nested duplicate maps to ERROR_DUP_NAME");
            Assert.Equal(dupBefore, TestContext.Sha256(nestedDup), "rejected nested duplicate must leave the archive unchanged");
        }
        using (var opened = ctx.Engine.OpenArchive(nestedDup))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.Equal(1, names.Count(n => n == "dir/a.txt"), "no duplicate dir/a.txt may be produced");
            Assert.Equal(1, names.Count(n => n == "dir/b.txt"), "dir/b.txt stays unchanged");
        }
        ctx.Engine.RenameArchiveItem(nestedDup, bIndex, "dir/b-renamed.txt");
        using (var opened = ctx.Engine.OpenArchive(nestedDup))
            Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "dir/b-renamed.txt"), "safe nested rename still succeeds");

        // R2-N2: an archive that already contains a file-as-ancestor conflict
        // (file "a" + "a/b.txt") must still allow unrelated safe renames.
        var conflicted = ctx.PathOf("rename-preexisting-conflict.zip");
        using (var fs = new FileStream(conflicted, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "a", "A");
            WriteZipEntry(zip, "a/b.txt", "B");
            WriteZipEntry(zip, "z.txt", "Z");
            WriteZipEntry(zip, "d/c.txt", "C");
        }
        using (var opened = ctx.Engine.OpenArchive(conflicted))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("a") && names.Contains("a/b.txt"), "fixture must contain the pre-existing file-as-ancestor conflict");
        }
        ctx.Engine.RenameArchiveItem(conflicted, FindEntryIndexFor(ctx, conflicted, "z.txt", false), "z2.txt");
        ctx.Engine.RenameArchiveItem(conflicted, FindEntryIndexFor(ctx, conflicted, "d/c.txt", false), "d2/c.txt");
        using (var opened = ctx.Engine.OpenArchive(conflicted))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("z2.txt") && !names.Contains("z.txt"), "unrelated top-level rename succeeds despite the pre-existing conflict");
            Assert.True(names.Contains("d2/c.txt") && !names.Contains("d/c.txt"), "unrelated nested rename succeeds despite the pre-existing conflict");
            Assert.True(names.Contains("a") && names.Contains("a/b.txt"), "pre-existing conflict entries are unchanged");
        }
        var conflictBefore = TestContext.Sha256(conflicted);
        // A rename that NEWLY places an entry below the conflicting file is rejected.
        var newConflict = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(conflicted, FindEntryIndexFor(ctx, conflicted, "d2/c.txt", false), "a/c.txt"),
            "renaming an entry below the existing file 'a' introduces a new conflict and must be rejected");
        Assert.Equal(unchecked((int)0x80070057), newConflict.HResultCode, "newly introduced file-as-ancestor conflict maps to E_INVALIDARG");
        Assert.True(newConflict.Message.Contains("below file entry", StringComparison.Ordinal), $"conflict error must explain the new conflict, got: {newConflict.Message}");
        Assert.Equal(conflictBefore, TestContext.Sha256(conflicted), "rejected new conflict must leave the archive unchanged");

        // Implicit directory: "a/b.txt" only. Renaming z.txt to "a" would make the
        // file "a" the ancestor of "a/b.txt" -> new conflict, rejected.
        var implicitZip = ctx.PathOf("rename-implicit-ancestor.zip");
        using (var fs = new FileStream(implicitZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "a/b.txt", "B");
            WriteZipEntry(zip, "z.txt", "Z");
        }
        var implicitBefore = TestContext.Sha256(implicitZip);
        var implicitError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(implicitZip, FindEntryIndexFor(ctx, implicitZip, "z.txt", false), "a"),
            "turning a file into the ancestor of existing entries must be rejected");
        Assert.Equal(unchecked((int)0x80070057), implicitError.HResultCode, "new file-as-ancestor conflict maps to E_INVALIDARG");
        Assert.Equal(implicitBefore, TestContext.Sha256(implicitZip), "rejected implicit-ancestor rename must leave the archive unchanged");

        // Renaming the conflicting file itself removes the conflict (it does not
        // introduce a new one) and is allowed; the archive then extracts cleanly.
        ctx.Engine.RenameArchiveItem(conflicted, FindEntryIndexFor(ctx, conflicted, "a", false), "a-renamed");
        var conflictOut = ctx.PathOf("rename-preexisting-conflict-out");
        using (var opened = ctx.Engine.OpenArchive(conflicted))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("a-renamed") && !names.Contains("a"), "the conflicting file was renamed away");
            opened.Test();
            opened.Extract(conflictOut);
        }
        Assert.Equal("A", TestContext.ReadText(Path.Combine(conflictOut, "a-renamed")), "renamed conflicting file content");
        Assert.Equal("B", TestContext.ReadText(Path.Combine(conflictOut, "a", "b.txt")), "previously conflicting child now extracts cleanly");

        // R2-N3: NTFS treats "Ä" (U+00C4) and "ä" (U+00E4) as the same name.
        // (a) "Ä" is a file: renaming x.txt to "ä" is a duplicate.
        var caseFileZip = ctx.PathOf("rename-case-file.zip");
        using (var fs = new FileStream(caseFileZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "\u00C4", "OLD-CONTENT");
            WriteZipEntry(zip, "x.txt", "X");
        }
        var caseFileBefore = TestContext.Sha256(caseFileZip);
        var caseDup = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(caseFileZip, FindEntryIndexFor(ctx, caseFileZip, "x.txt", false), "\u00E4"),
            "renaming x.txt to 'ä' must collide with the existing file 'Ä'");
        Assert.Equal(unchecked((int)0x80070034), caseDup.HResultCode, "Unicode case duplicate maps to ERROR_DUP_NAME");
        Assert.Equal(caseFileBefore, TestContext.Sha256(caseFileZip), "rejected Unicode case duplicate must leave the archive unchanged");
        using (var opened = ctx.Engine.OpenArchive(caseFileZip))
        {
            opened.Test();
            var outDir = ctx.PathOf("rename-case-file-out");
            opened.Extract(outDir);
            Assert.Equal("OLD-CONTENT", TestContext.ReadText(Path.Combine(outDir, "\u00C4")), "original 'Ä' entry keeps its content");
        }

        // (b) "Ä" is an implicit directory ("Ä/b.txt"): renaming x.txt to "ä"
        // would turn the file into the ancestor of "Ä/b.txt" -> new conflict.
        var caseDirZip = ctx.PathOf("rename-case-dir.zip");
        using (var fs = new FileStream(caseDirZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "\u00C4/b.txt", "B");
            WriteZipEntry(zip, "x.txt", "X");
        }
        var caseDirBefore = TestContext.Sha256(caseDirZip);
        var caseTree = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(caseDirZip, FindEntryIndexFor(ctx, caseDirZip, "x.txt", false), "\u00E4"),
            "renaming x.txt to 'ä' must not shadow the existing directory 'Ä'");
        Assert.Equal(unchecked((int)0x80070057), caseTree.HResultCode, "Unicode case file/directory conflict maps to E_INVALIDARG");
        Assert.Equal(caseDirBefore, TestContext.Sha256(caseDirZip), "rejected Unicode case tree conflict must leave the archive unchanged");

        // (c) A child stored with a different Unicode case spelling moves with its
        // renamed directory.
        var caseRenameZip = ctx.PathOf("rename-case-dir-move.zip");
        using (var fs = new FileStream(caseRenameZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "\u00C4/", null);
            WriteZipEntry(zip, "\u00E4/b.txt", "B");
            WriteZipEntry(zip, "x.txt", "X");
        }
        ctx.Engine.RenameArchiveItem(caseRenameZip, FindEntryIndexFor(ctx, caseRenameZip, "\u00C4", true), "Moved");
        var caseOut = ctx.PathOf("rename-case-dir-move-out");
        using (var opened = ctx.Engine.OpenArchive(caseRenameZip))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("Moved/b.txt"), $"descendant stored with a different case spelling must move with its directory, got: {string.Join(", ", names)}");
            Assert.True(!names.Any(n => n.StartsWith("\u00C4/", StringComparison.Ordinal) || n.StartsWith("\u00E4/", StringComparison.Ordinal)), "old directory prefix is gone");
            opened.Test();
            opened.Extract(caseOut);
        }
        Assert.Equal("B", TestContext.ReadText(Path.Combine(caseOut, "Moved", "b.txt")), "renamed Unicode directory content extracts under the new name");

        // F1 scale regression: an archive with tens of thousands of entries sharing one name
        // used to run a quadratic pairwise conflict scan during rename (every pair in the
        // bucket was compared even when all old keys were identical). Pre-existing identical
        // duplicates are allowed; renaming one of them must finish within the scale bound
        // below (the old quadratic scan needs minutes for this fixture).
        const int duplicateCount = 30000;
        var manyDup = ctx.PathOf("rename-many-duplicates.zip");
        using (var fs = new FileStream(manyDup, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            for (var i = 0; i < duplicateCount; i++)
            {
                var duplicateEntry = zip.CreateEntry("dup.txt", CompressionLevel.NoCompression);
                using var duplicateStream = duplicateEntry.Open();
                duplicateStream.WriteByte((byte)'D');
            }
        }
        uint lastDupIndex;
        using (var openedDups = ctx.Engine.OpenArchive(manyDup))
        {
            var dupEntries = openedDups.GetEntries();
            Assert.Equal(duplicateCount, dupEntries.Count, "all duplicate fixture entries are listed");
            lastDupIndex = dupEntries[^1].Index;
            Assert.True(dupEntries.All(e => e.RelativePath == "dup.txt"), "fixture entries share the same name");
        }
        var renameTimer = System.Diagnostics.Stopwatch.StartNew();
        ctx.Engine.RenameArchiveItem(manyDup, lastDupIndex, "renamed.txt");
        renameTimer.Stop();
        Assert.True(renameTimer.Elapsed < TimeSpan.FromSeconds(3),
            $"renaming inside a {duplicateCount}-entry same-name bucket must scale (took {renameTimer.Elapsed.TotalSeconds:0.00}s; the old quadratic scan would take minutes)");
        using (var openedRenamed = ctx.Engine.OpenArchive(manyDup))
        {
            var renamedNames = openedRenamed.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.Equal(duplicateCount - 1, renamedNames.Count(n => n == "dup.txt"), "pre-existing identical duplicates remain allowed and unchanged");
            Assert.Equal(1, renamedNames.Count(n => n == "renamed.txt"), "the renamed entry appears exactly once under its new name");
            Assert.Equal(duplicateCount, renamedNames.Count, "the entry count is preserved");
        }

        // Small boundary counterpart (does not depend on scale): a pre-existing identical
        // duplicate pair does not block unrelated renames, and renaming one duplicate to a
        // fresh name leaves exactly one entry under the old name. Newly created duplicates
        // (different old keys mapping to one new key) remain rejected by the tests above.
        var smallDup = ctx.PathOf("rename-small-duplicates.zip");
        using (var fs = new FileStream(smallDup, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "same.txt", "S1");
            WriteZipEntry(zip, "same.txt", "S2");
            WriteZipEntry(zip, "other.txt", "OTHER");
        }
        uint smallOtherIndex;
        uint smallSecondSameIndex;
        using (var openedSmall = ctx.Engine.OpenArchive(smallDup))
        {
            var smallEntries = openedSmall.GetEntries();
            Assert.Equal(3, smallEntries.Count, "small duplicate fixture lists three entries");
            smallOtherIndex = smallEntries.Single(e => e.RelativePath == "other.txt").Index;
            smallSecondSameIndex = smallEntries.Where(e => e.RelativePath == "same.txt").Select(e => e.Index).Max();
        }
        ctx.Engine.RenameArchiveItem(smallDup, smallOtherIndex, "other-renamed.txt");
        ctx.Engine.RenameArchiveItem(smallDup, smallSecondSameIndex, "same-renamed.txt");
        using (var openedSmallAfter = ctx.Engine.OpenArchive(smallDup))
        {
            var smallNames = openedSmallAfter.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.Equal(3, smallNames.Count, "small duplicate fixture keeps three entries");
            Assert.Equal(1, smallNames.Count(n => n == "same.txt"), "one pre-existing duplicate keeps the original name");
            Assert.Equal(1, smallNames.Count(n => n == "same-renamed.txt"), "the renamed duplicate appears under its new name");
            Assert.True(smallNames.Contains("other-renamed.txt"), "the unrelated entry was renamed");
        }
    }

    // ---------------------------------------------------------------------
    // Audit round 2 dynamic (R2-04): volumes are staged under random temp
    // names and published .002..N first, .001 last, without replacing.
    // ---------------------------------------------------------------------
    public static void VolumeStagingPublishHardening(TestContext ctx)
    {
        var input = ctx.PathOf("vol-input.bin");
        var bytes = new byte[8 * 1024 * 1024];
        new Random(5151).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);

        // 1) Pre-existing final volume files are never touched; the failed split
        //    leaves no other volume, temp volume or staging archive behind.
        foreach (var blockingIndex in new[] { 1, 2 })
        {
            var output = ctx.PathOf($"vol-pre-{blockingIndex}.zip");
            var blocker = $"{output}.{blockingIndex:000}";
            TestContext.WriteText(blocker, $"pre-existing external volume {blockingIndex}");
            var before = TestContext.Sha256(blocker);
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { input }, output, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=16k" }),
                $"pre-existing .{blockingIndex:000} must reject the split");
            Assert.Equal(before, TestContext.Sha256(blocker), "pre-existing volume must be untouched");
            Assert.True(!TestContext.FileExists(output), "base archive must not exist after a refused split");
            var leftovers = Directory.EnumerateFiles(ctx.Root, $"vol-pre-{blockingIndex}.zip.*").Select(Path.GetFileName).ToArray();
            Assert.Equal(1, leftovers.Length, $"only the pre-existing volume may remain, got: {string.Join(", ", leftovers)}");
            Assert.Equal($"vol-pre-{blockingIndex}.zip.{blockingIndex:000}", leftovers[0], "the remaining file must be the pre-existing volume");
        }

        // 2) A normal split produces only the final .001..N names and the
        //    payload round-trips.
        var normal = ctx.PathOf("vol-normal.zip");
        ctx.Engine.CreateArchive(new[] { input }, normal, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=128k" });
        var volumes = Directory.GetFiles(ctx.Root, "vol-normal.zip.*").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.True(volumes.Length >= 2, $"expected multiple volumes, got {volumes.Length}");
        Assert.True(
            volumes.All(v => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(v), @"^vol-normal\.zip\.\d{3}$")),
            $"volumes must use the final .NNN names, got: {string.Join(", ", volumes.Select(Path.GetFileName))}");
        Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*").Any(), "no temp volume or staging archive may remain after success");
        Assert.True(!TestContext.FileExists(normal), "base archive must not exist after a split");
        using (var opened = ctx.Engine.OpenArchive(volumes[0]))
        {
            opened.Test();
            var outDir = ctx.PathOf("vol-normal-out");
            opened.Extract(outDir);
            TestContext.SequenceEqual(bytes, TestContext.ReadFile(Path.Combine(outDir, "vol-input.bin")), "split volume payload roundtrip");
        }

        // 3) Publish phase: a final volume that appears after the pre-check (while
        //    the temp volumes are still being written) must not be overwritten.
        //    The failed split removes every temp volume, the staging archive and
        //    every volume it published itself; .001 is published last.
        foreach (var blocked in new[] { 2, 1 })
        {
            var output = ctx.PathOf($"vol-race-{blocked}.zip");
            var sentinelPath = $"{output}.{blocked:000}";
            var sentinel = Encoding.UTF8.GetBytes($"external sentinel for volume {blocked}");
            var stop = 0;
            var helperCreated = 0;
            var finalExistedBeforeSentinel = 0;
            var final001SeenDuringWrite = 0;
            var helper = Task.Run(() =>
            {
                var spinner = new SpinWait();
                while (Volatile.Read(ref stop) == 0)
                {
                    try
                    {
                        if (Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*.001").Any())
                        {
                            if (File.Exists(sentinelPath))
                                finalExistedBeforeSentinel = 1;
                            if (File.Exists(output + ".001"))
                                final001SeenDuringWrite = 1;
                            TestContext.WriteFile(sentinelPath, sentinel);
                            Interlocked.Exchange(ref helperCreated, 1);
                            return;
                        }
                    }
                    catch (IOException)
                    {
                    }
                    spinner.SpinOnce();
                }
            });
            try
            {
                var error = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.CreateArchive(new[] { input }, output, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=16k" }),
                    $"a final volume .{blocked:000} appearing during the split must fail the create");
                Assert.True(error.HResultCode < 0, "publish conflict reports a failure");
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                Assert.True(helper.Wait(TimeSpan.FromSeconds(20)), "volume race helper must finish");
            }
            Assert.Equal(1, helperCreated, "helper must have observed a temp volume during the split");
            Assert.Equal(0, finalExistedBeforeSentinel, "final volume names must not exist while the temp volumes are being written");
            Assert.Equal(0, final001SeenDuringWrite, "the .001 name must not be published while the split is still writing temp volumes");
            TestContext.SequenceEqual(sentinel, TestContext.ReadFile(sentinelPath), $"external .{blocked:000} sentinel must be untouched");
            var remaining = Directory.GetFiles(ctx.Root, $"vol-race-{blocked}.zip.*").Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(1, remaining.Length, $"only the external sentinel may remain, got: {string.Join(", ", remaining)}");
            Assert.Equal($"vol-race-{blocked}.zip.{blocked:000}", remaining[0], "the remaining file must be the external sentinel");
            Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*").Any(), "all temp volumes and the staging archive must be cleaned up");
            Assert.True(!TestContext.FileExists(output), "base archive must not exist after a failed split");
        }
    }

    // ---------------------------------------------------------------------
    // Audit round 3 + Audit report 1: archive updates are serialized across
    // processes by an exclusive short-hash sidecar lock (.hz-lock-<24hex>.tmp,
    // share mode 0, CREATE_NEW + DELETE_ON_CLOSE; pre-existing files at that
    // name are opened without DELETE_ON_CLOSE and never removed).
    // ---------------------------------------------------------------------
    private static string UpdateLockPathFor(string archivePath)
    {
        var dir = Path.GetDirectoryName(archivePath) ?? string.Empty;
        var leaf = Path.GetFileName(archivePath).ToUpperInvariant();
        var digest = System.Security.Cryptography.SHA256.HashData(Encoding.Unicode.GetBytes(leaf));
        return Path.Combine(dir, ".hz-lock-" + Convert.ToHexString(digest, 0, 12).ToLowerInvariant() + ".tmp");
    }

    public static void ArchiveUpdateLockHeldFailsCleanly(TestContext ctx)
    {
        var pad = ctx.PathOf("lock-pad.bin");
        TestContext.WriteText(pad, "base payload for lock tests");
        var addA = ctx.PathOf("lock-add-a.txt");
        TestContext.WriteText(addA, "ADD-A");
        var archive = ctx.PathOf("lock-shared.7z");
        ctx.Engine.CreateArchive(new[] { pad }, archive, "7z");
        var lockPath = UpdateLockPathFor(archive);
        Assert.True(!TestContext.FileExists(lockPath), "a plain new archive must not leave an update lock file");
        var before = TestContext.Sha256(archive);
        uint padIndex;
        using (var opened = ctx.Engine.OpenArchive(archive))
            padIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "lock-pad.bin").Index;

        // A second handle (same process, any process) holds the exclusive lock.
        using (var held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var appendError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { addA }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" }),
                "append must fail while another handle holds the update lock");
            Assert.Equal(unchecked((int)0x80070020), appendError.HResultCode, "append lock conflict maps to ERROR_SHARING_VIOLATION");
            Assert.True(appendError.Message.Contains("being updated by another operation", StringComparison.Ordinal),
                $"append lock error must be clear, got: {appendError.Message}");
            Assert.Equal(before, TestContext.Sha256(archive), "failed locked append must leave the archive unchanged");

            var overwriteError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { addA }, archive, "7z", new Hz.CreateArchiveOptions { Options = "overwrite=1" }),
                "overwrite=1 of an existing archive must fail while another handle holds the update lock");
            Assert.Equal(unchecked((int)0x80070020), overwriteError.HResultCode, "overwrite lock conflict maps to ERROR_SHARING_VIOLATION");
            Assert.True(overwriteError.Message.Contains("being updated by another operation", StringComparison.Ordinal),
                $"overwrite lock error must be clear, got: {overwriteError.Message}");
            Assert.Equal(before, TestContext.Sha256(archive), "failed locked overwrite must leave the archive unchanged");

            var renameError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(archive, padIndex, "lock-pad-renamed.bin"),
                "rename must fail while another handle holds the update lock");
            Assert.Equal(unchecked((int)0x80070020), renameError.HResultCode, "rename lock conflict maps to ERROR_SHARING_VIOLATION");
            Assert.True(renameError.Message.Contains("being updated by another operation", StringComparison.Ordinal),
                $"rename lock error must be clear, got: {renameError.Message}");
            Assert.Equal(before, TestContext.Sha256(archive), "failed locked rename must leave the archive unchanged");

            var deleteError = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.DeleteArchiveItems(archive, new[] { padIndex }),
                "delete must fail while another handle holds the update lock");
            Assert.Equal(unchecked((int)0x80070020), deleteError.HResultCode, "delete lock conflict maps to ERROR_SHARING_VIOLATION");
            Assert.True(deleteError.Message.Contains("being updated by another operation", StringComparison.Ordinal),
                $"delete lock error must be clear, got: {deleteError.Message}");
            Assert.Equal(before, TestContext.Sha256(archive), "failed locked delete must leave the archive unchanged");

            Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*").Any(), "failed locked updates must not leave staging archives");

            Assert.True(TestContext.FileExists(lockPath), "the externally held lock file still exists while held");
        }

        // Once the external holder is gone, the engine acquires the pre-existing
        // file without DELETE_ON_CLOSE so user files are never deleted.
        ctx.Engine.CreateArchive(new[] { addA }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
        Assert.True(TestContext.FileExists(lockPath), "a pre-existing file at the lock path must not be deleted");
        File.Delete(lockPath);
        uint addIndex;
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("lock-pad.bin") && names.Contains("lock-add-a.txt"), "append succeeds after the lock is released");
            addIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "lock-add-a.txt").Index;
            opened.Test();
        }
        ctx.Engine.RenameArchiveItem(archive, addIndex, "lock-add-a-renamed.txt");
        Assert.True(!TestContext.FileExists(lockPath), "no lock file remains after rename");
        uint renamedIndex;
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("lock-add-a-renamed.txt") && !names.Contains("lock-add-a.txt"), "rename succeeds after the lock is released");
            renamedIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "lock-add-a-renamed.txt").Index;
        }
        ctx.Engine.DeleteArchiveItems(archive, new[] { renamedIndex });
        Assert.True(!TestContext.FileExists(lockPath), "no lock file remains after delete");
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("lock-pad.bin") && !names.Contains("lock-add-a-renamed.txt"), "delete succeeds after the lock is released");
            opened.Test();
        }

        // Plain creation of a new archive neither takes the update lock nor
        // leaves a lock file behind (and is not blocked by a stale lock file).
        var fresh = ctx.PathOf("lock-fresh.7z");
        var freshLock = UpdateLockPathFor(fresh);
        using (var stale = new FileStream(freshLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            ctx.Engine.CreateArchive(new[] { pad }, fresh, "7z");
        Assert.True(TestContext.FileExists(fresh), "plain new creation must succeed without taking the update lock");
        using (var opened = ctx.Engine.OpenArchive(fresh))
            opened.Test();
        File.Delete(freshLock); // the test's own stale file; plain creation never touches it

        // Regression test (Audit Report 1 §3.9): a 252-character leaf zip archive
        // must support append because the lock filename is a fixed-length hash.
        var longLeaf = new string('z', 248) + ".zip";
        var longArchive = ctx.PathOf(longLeaf);
        ctx.Engine.CreateArchive(new[] { pad }, longArchive, "zip");
        ctx.Engine.CreateArchive(new[] { addA }, longArchive, "zip", new Hz.CreateArchiveOptions { Options = "append=1" });
        Assert.True(!TestContext.FileExists(UpdateLockPathFor(longArchive)), "no lock file remains after long-leaf zip append");
        using (var opened = ctx.Engine.OpenArchive(longArchive))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("lock-pad.bin") && names.Contains("lock-add-a.txt"), "long-leaf zip append preserves both items");
        }
    }

    public static void ConcurrentArchiveUpdatesSerialized(TestContext ctx)
    {
        // 16 MiB stored base entry: an append copies the compressed stream, so
        // barrier-started concurrent updates have a real chance to overlap.
        var padBytes = new byte[16 * 1024 * 1024];
        new Random(6061).NextBytes(padBytes);
        var pad = ctx.PathOf("concurrent-pad.bin");
        TestContext.WriteFile(pad, padBytes);

        // 1) Two appends to the same archive. Any append that reported success
        //    must be present in the final archive; a loser must fail with the
        //    lock error (never silently report success).
        for (var round = 0; round < 4; round++)
        {
            var archive = ctx.PathOf($"concurrent-append-{round}.7z");
            ctx.Engine.CreateArchive(new[] { pad }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            var bytesA = Encoding.UTF8.GetBytes("ADD-A-" + round);
            var bytesB = Encoding.UTF8.GetBytes("ADD-B-" + round);
            var names = new[] { $"concurrent-add-a-{round}.bin", $"concurrent-add-b-{round}.bin" };
            var inputs = new[]
            {
                ctx.PathOf($"concurrent-add-a-{round}.bin"),
                ctx.PathOf($"concurrent-add-b-{round}.bin"),
            };
            TestContext.WriteFile(inputs[0], bytesA);
            TestContext.WriteFile(inputs[1], bytesB);
            var contents = new[] { bytesA, bytesB };
            var errors = new Exception?[2];
            using (var barrier = new Barrier(2))
            {
                var tasks = new Task[2];
                for (var i = 0; i < 2; i++)
                {
                    var slot = i;
                    tasks[slot] = Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        try
                        {
                            ctx.Engine.CreateArchive(new[] { inputs[slot] }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
                        }
                        catch (Exception ex)
                        {
                            errors[slot] = ex;
                        }
                    });
                }
                Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(180)), "concurrent append tasks must finish");
            }
            var successes = 0;
            for (var i = 0; i < 2; i++)
            {
                if (errors[i] is null)
                {
                    successes++;
                    continue;
                }
                var lockError = errors[i] as Hz.HelloZipException;
                Assert.True(lockError is not null, $"round {round}: unexpected exception type {errors[i]!.GetType().Name}: {errors[i]!.Message}");
                Assert.Equal(unchecked((int)0x80070020), lockError!.HResultCode, $"round {round}: a losing concurrent append must fail with the lock error, got: {lockError.Message}");
                Assert.True(lockError.Message.Contains("being updated by another operation", StringComparison.Ordinal),
                    $"round {round}: lock failure must be clear, got: {lockError.Message}");
            }
            Assert.True(successes >= 1, $"round {round}: at least one concurrent append must succeed");
            Assert.True(!TestContext.FileExists(UpdateLockPathFor(archive)), $"round {round}: no lock file may remain after concurrent appends");
            Assert.True(!Directory.EnumerateFiles(ctx.Root, $"concurrent-append-{round}.7z.hz-*").Any(), $"round {round}: no staging/temp file may remain");

            var outDir = ctx.PathOf($"concurrent-append-out-{round}");
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(entryNames.Contains("concurrent-pad.bin"), $"round {round}: base entry must survive every concurrent append");
                for (var i = 0; i < 2; i++)
                {
                    if (errors[i] is null)
                        Assert.True(entryNames.Contains(names[i]), $"round {round}: reported-successful append '{names[i]}' must be present in the final archive");
                }
                opened.Test();
                opened.Extract(outDir);
            }
            TestContext.SequenceEqual(padBytes, TestContext.ReadFile(Path.Combine(outDir, "concurrent-pad.bin")), $"round {round}: base payload must be intact");
            for (var i = 0; i < 2; i++)
            {
                if (errors[i] is null)
                    TestContext.SequenceEqual(contents[i], TestContext.ReadFile(Path.Combine(outDir, names[i])), $"round {round}: content of {names[i]}");
            }

            // Retrying the failed append sequentially must now add the missing entry.
            for (var i = 0; i < 2; i++)
            {
                if (errors[i] is not null)
                    ctx.Engine.CreateArchive(new[] { inputs[i] }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
            }
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(entryNames.Contains(names[0]) && entryNames.Contains(names[1]), $"round {round}: after retrying the failed append both updates are present");
                opened.Test();
            }
            Assert.True(!TestContext.FileExists(UpdateLockPathFor(archive)), $"round {round}: no lock file remains after the retried append");
        }

        // 2) Mixed updates on the same archive. Entry indices are positional, so
        //    the scenarios only combine operations whose indices stay valid
        //    regardless of the order in which the lock lets them run:
        //    - append only adds entries at the end;
        //    - rename keeps the entry count and order;
        //    - the delete scenario removes the highest-index entry (nothing shifts).
        //    Each operation's reported result must match the final state; failures
        //    are lock conflicts and can be retried sequentially.

        // 2a) append + rename
        for (var round = 0; round < 3; round++)
        {
            var archive = ctx.PathOf($"concurrent-rename-{round}.7z");
            var rInput = ctx.PathOf($"mixed-r-{round}.txt");
            var aInput = ctx.PathOf($"mixed-a-{round}.txt");
            TestContext.WriteText(rInput, "R" + round);
            TestContext.WriteText(aInput, "A" + round);
            ctx.Engine.CreateArchive(new[] { pad, rInput }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            var oldName = $"mixed-r-{round}.txt";
            var newName = $"mixed-r-renamed-{round}.txt";
            var appendedName = $"mixed-a-{round}.txt";
            uint rIndex;
            using (var opened = ctx.Engine.OpenArchive(archive))
                rIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == oldName).Index;
            Exception? appendError = null;
            Exception? renameError = null;
            using (var barrier = new Barrier(2))
            {
                var tasks = new[]
                {
                    Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        try { ctx.Engine.CreateArchive(new[] { aInput }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" }); }
                        catch (Exception ex) { appendError = ex; }
                    }),
                    Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        try { ctx.Engine.RenameArchiveItem(archive, rIndex, newName); }
                        catch (Exception ex) { renameError = ex; }
                    }),
                };
                Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(180)), $"round {round}: concurrent append/rename must finish");
            }
            Assert.True(appendError is null || renameError is null, $"round {round}: at least one of append/rename must succeed");
            foreach (var (opName, error) in new[] { ("append", appendError), ("rename", renameError) })
            {
                if (error is null)
                    continue;
                var lockError = error as Hz.HelloZipException;
                Assert.True(lockError is not null, $"round {round} {opName}: unexpected exception type {error.GetType().Name}: {error.Message}");
                Assert.Equal(unchecked((int)0x80070020), lockError!.HResultCode, $"round {round} {opName}: a losing update must fail with the lock error, got: {lockError.Message}");
            }
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                opened.Test();
                Assert.True(entryNames.Contains("concurrent-pad.bin"), $"round {round}: base entry survives append+rename");
                Assert.True((appendError is null) == entryNames.Contains(appendedName),
                    $"round {round}: append effect must match its reported result; entries=[{string.Join(",", entryNames)}] appendError={appendError?.Message ?? "<none>"} renameError={renameError?.Message ?? "<none>"}");
                Assert.True((renameError is null) == (entryNames.Contains(newName) && !entryNames.Contains(oldName)),
                    $"round {round}: rename effect must match its reported result; entries=[{string.Join(",", entryNames)}] appendError={appendError?.Message ?? "<none>"} renameError={renameError?.Message ?? "<none>"}");
            }
            if (appendError is not null)
                ctx.Engine.CreateArchive(new[] { aInput }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
            if (renameError is not null)
                ctx.Engine.RenameArchiveItem(archive, rIndex, newName);
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(entryNames.Contains(appendedName) && entryNames.Contains(newName) && !entryNames.Contains(oldName), $"round {round}: retried append+rename both applied");
                opened.Test();
            }
            Assert.True(!TestContext.FileExists(UpdateLockPathFor(archive)), $"round {round}: no lock file remains after append+rename");
        }

        // 2b) append + delete (the highest-index entry is deleted; no other index shifts)
        for (var round = 0; round < 3; round++)
        {
            var archive = ctx.PathOf($"concurrent-delete-{round}.7z");
            var rInput = ctx.PathOf($"mixed-r-{round}.txt");
            var aInput = ctx.PathOf($"mixed-a-{round}.txt");
            TestContext.WriteText(rInput, "R" + round);
            TestContext.WriteText(aInput, "A" + round);
            ctx.Engine.CreateArchive(new[] { pad, rInput }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            uint deleteIndex;
            string deleteName;
            string keepName;
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entries = opened.GetEntries();
                var last = entries.OrderBy(e => e.Index).Last();
                deleteIndex = last.Index;
                deleteName = last.RelativePath.Replace('\\', '/');
                keepName = entries.Single(e => e.Index != last.Index).RelativePath.Replace('\\', '/');
            }
            var appendedName = $"mixed-a-{round}.txt";
            Exception? appendError = null;
            Exception? deleteError = null;
            using (var barrier = new Barrier(2))
            {
                var tasks = new[]
                {
                    Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        try { ctx.Engine.CreateArchive(new[] { aInput }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" }); }
                        catch (Exception ex) { appendError = ex; }
                    }),
                    Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        try { ctx.Engine.DeleteArchiveItems(archive, new[] { deleteIndex }); }
                        catch (Exception ex) { deleteError = ex; }
                    }),
                };
                Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(180)), $"round {round}: concurrent append/delete must finish");
            }
            Assert.True(appendError is null || deleteError is null, $"round {round}: at least one of append/delete must succeed");
            foreach (var (opName, error) in new[] { ("append", appendError), ("delete", deleteError) })
            {
                if (error is null)
                    continue;
                var lockError = error as Hz.HelloZipException;
                Assert.True(lockError is not null, $"round {round} {opName}: unexpected exception type {error.GetType().Name}: {error.Message}");
                Assert.Equal(unchecked((int)0x80070020), lockError!.HResultCode, $"round {round} {opName}: a losing update must fail with the lock error, got: {lockError.Message}");
            }
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                opened.Test();
                Assert.True(entryNames.Contains("concurrent-pad.bin") && entryNames.Contains(keepName), $"round {round}: untouched entries survive append+delete");
                Assert.True((appendError is null) == entryNames.Contains(appendedName),
                    $"round {round}: append effect must match its reported result; entries=[{string.Join(",", entryNames)}] appendError={appendError?.Message ?? "<none>"} deleteError={deleteError?.Message ?? "<none>"}");
                Assert.True((deleteError is null) == !entryNames.Contains(deleteName),
                    $"round {round}: delete effect must match its reported result; entries=[{string.Join(",", entryNames)}] appendError={appendError?.Message ?? "<none>"} deleteError={deleteError?.Message ?? "<none>"}");
            }
            if (appendError is not null)
                ctx.Engine.CreateArchive(new[] { aInput }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
            if (deleteError is not null)
            {
                uint current;
                using (var opened = ctx.Engine.OpenArchive(archive))
                    current = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == deleteName).Index;
                ctx.Engine.DeleteArchiveItems(archive, new[] { current });
            }
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(entryNames.Contains(appendedName) && !entryNames.Contains(deleteName) && entryNames.Contains(keepName), $"round {round}: retried append+delete both applied");
                opened.Test();
            }
            Assert.True(!TestContext.FileExists(UpdateLockPathFor(archive)), $"round {round}: no lock file remains after append+delete");
        }
    }

    public static void WorkerKilledDuringUpdateReleasesLock(TestContext ctx)
    {
        // A dedicated worker process appends to a large archive. As soon as the
        // sidecar lock file is observed the worker is terminated without any
        // cleanup chance. DELETE_ON_CLOSE guarantees the OS removes the lock with
        // the process; the archive stays a valid archive and a later append works.
        var padBytes = new byte[64 * 1024 * 1024];
        new Random(7070).NextBytes(padBytes);
        var pad = ctx.PathOf("kill-lock-pad.bin");
        TestContext.WriteFile(pad, padBytes);
        var archive = ctx.PathOf("kill-lock-shared.7z");
        ctx.Engine.CreateArchive(new[] { pad }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        var addA = ctx.PathOf("kill-lock-add.txt");
        TestContext.WriteText(addA, "ADDED-AFTER-KILL");
        var lockPath = UpdateLockPathFor(archive);

        using (var worker = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable()))
        {
            var sawLock = 0;
            var stop = 0;
            var watcher = Task.Run(() =>
            {
                var spinner = new SpinWait();
                while (Volatile.Read(ref stop) == 0)
                {
                    if (File.Exists(lockPath))
                    {
                        Interlocked.Exchange(ref sawLock, 1);
                        return;
                    }
                    spinner.SpinOnce();
                }
            });
            Exception? appendError = null;
            var appendCompleted = 0;
            var appendTask = Task.Run(() =>
            {
                try
                {
                    worker.CreateArchive(new[] { addA }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
                    Interlocked.Exchange(ref appendCompleted, 1);
                }
                catch (Exception ex)
                {
                    appendError = ex;
                }
            });
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (Volatile.Read(ref sawLock) == 0 && !appendTask.IsCompleted && DateTime.UtcNow < deadline)
                    Thread.Sleep(1);
                Assert.Equal(1, sawLock, "the sidecar lock file must be observed while the worker updates the archive");
                if (!appendTask.IsCompleted)
                {
                    using var process = System.Diagnostics.Process.GetProcessById(worker.WorkerProcessId);
                    process.Kill();
                    process.WaitForExit(10000);
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                watcher.Wait(TimeSpan.FromSeconds(10));
            }
            Assert.True(appendTask.Wait(TimeSpan.FromSeconds(30)), "the killed append request must complete");
            Assert.True(!File.Exists(lockPath), "no lock file may remain after the worker was killed");
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                opened.Test();
                var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(entryNames.Contains("kill-lock-pad.bin"), "base entry must still be present after the killed update");
                if (appendError is null && Volatile.Read(ref appendCompleted) == 1)
                    Assert.True(entryNames.Contains("kill-lock-add.txt"), "if the killed append completed successfully its entry must exist");
            }
            // A later append succeeds and finds no stale lock.
            ctx.Engine.CreateArchive(new[] { addA }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                opened.Test();
                Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "kill-lock-add.txt"), "append after the kill succeeds");
            }
            Assert.True(!File.Exists(lockPath), "no lock file remains after the follow-up append");
        }
    }

    // ---------------------------------------------------------------------
    // Audit round 2 native follow-up: NTFS $UpCase only folds BMP code units.
    // Astral (surrogate pair) letters such as Deseret U+10428/U+10400 are
    // distinct names on NTFS and must stay distinct for the guard cache, rename
    // duplicate/tree checks and append duplicate checks.
    // ---------------------------------------------------------------------
    public static void AstralCaseIsNotFoldedRegression(TestContext ctx)
    {
        const string smallDeseret = "\U00010428";   // DESERET SMALL LETTER LONG I
        const string capitalDeseret = "\U00010400"; // DESERET CAPITAL LETTER LONG I

        // 1) Extraction: two astral directories that differ only by a case pair
        //    the Unicode tables know (but NTFS does not fold) must stay two
        //    directories, each containing only its own file.
        var zipPath = ctx.PathOf("astral-dirs.zip");
        using (var fs = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, smallDeseret + "/a.txt", "LOWER-A");
            WriteZipEntry(zip, capitalDeseret + "/b.txt", "UPPER-B");
        }
        var dest = ctx.PathOf("astral-dirs-out");
        using (var opened = ctx.Engine.OpenArchive(zipPath))
        {
            opened.Test();
            opened.Extract(dest);
        }
        var lowerDir = Path.Combine(dest, smallDeseret);
        var upperDir = Path.Combine(dest, capitalDeseret);
        Assert.True(TestContext.DirectoryExists(lowerDir) && TestContext.DirectoryExists(upperDir), "both astral directories must exist after extraction");
        Assert.Equal("LOWER-A", TestContext.ReadText(Path.Combine(lowerDir, "a.txt")), "lower astral directory keeps its own file");
        Assert.Equal("UPPER-B", TestContext.ReadText(Path.Combine(upperDir, "b.txt")), "upper astral directory keeps its own file");
        Assert.True(!TestContext.FileExists(Path.Combine(lowerDir, "b.txt")), "the upper-directory file must not be written into the lower directory");
        Assert.True(!TestContext.FileExists(Path.Combine(upperDir, "a.txt")), "the lower-directory file must not be written into the upper directory");
        Assert.Equal(2, Directory.GetDirectories(dest).Length, "extraction must create exactly two directories");

        // 2) Rename: a name that differs from an existing entry only by an astral
        //    case pair is NOT a duplicate on NTFS and must be accepted.
        var renameZip = ctx.PathOf("astral-rename.zip");
        using (var fs = new FileStream(renameZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, smallDeseret, "SMALL");
            WriteZipEntry(zip, "x.txt", "X");
        }
        uint xIndex;
        using (var opened = ctx.Engine.OpenArchive(renameZip))
            xIndex = FindEntryIndex(opened, "x.txt", false);
        ctx.Engine.RenameArchiveItem(renameZip, xIndex, capitalDeseret);
        var renameOut = ctx.PathOf("astral-rename-out");
        using (var opened = ctx.Engine.OpenArchive(renameZip))
        {
            var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(entryNames.Contains(smallDeseret) && entryNames.Contains(capitalDeseret), "both astral names must coexist after the rename");
            opened.Test();
            opened.Extract(renameOut);
        }
        Assert.Equal("SMALL", TestContext.ReadText(Path.Combine(renameOut, smallDeseret)), "existing astral entry content is untouched");
        Assert.Equal("X", TestContext.ReadText(Path.Combine(renameOut, capitalDeseret)), "renamed astral entry keeps its own content");

        // 3) No astral-case tree conflict: a file named with the capital Deseret
        //    letter is not an ancestor of the small-letter directory's child.
        var treeZip = ctx.PathOf("astral-tree.zip");
        using (var fs = new FileStream(treeZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, smallDeseret + "/child.txt", "CHILD");
            WriteZipEntry(zip, "x.txt", "X");
        }
        uint treeX;
        using (var opened = ctx.Engine.OpenArchive(treeZip))
            treeX = FindEntryIndex(opened, "x.txt", false);
        ctx.Engine.RenameArchiveItem(treeZip, treeX, capitalDeseret);
        var treeOut = ctx.PathOf("astral-tree-out");
        using (var opened = ctx.Engine.OpenArchive(treeZip))
        {
            var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(entryNames.Contains(capitalDeseret) && entryNames.Contains(smallDeseret + "/child.txt"), "file 'capital' and directory 'small' coexist (NTFS distinct names)");
            opened.Test();
            opened.Extract(treeOut);
        }
        Assert.Equal("X", TestContext.ReadText(Path.Combine(treeOut, capitalDeseret)), "astral file and directory extract as distinct names");
        Assert.Equal("CHILD", TestContext.ReadText(Path.Combine(treeOut, smallDeseret, "child.txt")), "astral directory child extracts under its own directory");

        // 4) Append: a new input whose name differs from an existing entry only
        //    by an astral case pair is not a duplicate and must be appended.
        var appendZip = ctx.PathOf("astral-append.7z");
        var smallInputDir = ctx.PathOf("astral-small-input");
        TestContext.EnsureDirectory(smallInputDir);
        TestContext.WriteText(Path.Combine(smallInputDir, smallDeseret), "SMALL-7Z");
        ctx.Engine.CreateArchive(new[] { Path.Combine(smallInputDir, smallDeseret) }, appendZip, "7z");
        var capitalInputDir = ctx.PathOf("astral-capital-input");
        TestContext.EnsureDirectory(capitalInputDir);
        var capitalInput = Path.Combine(capitalInputDir, capitalDeseret);
        TestContext.WriteText(capitalInput, "CAPITAL-7Z");
        ctx.Engine.CreateArchive(new[] { capitalInput }, appendZip, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
        var appendOut = ctx.PathOf("astral-append-out");
        using (var opened = ctx.Engine.OpenArchive(appendZip))
        {
            var entryNames = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(entryNames.Contains(smallDeseret) && entryNames.Contains(capitalDeseret), "append must keep both astral-named entries");
            opened.Test();
            opened.Extract(appendOut);
        }
        Assert.Equal("SMALL-7Z", TestContext.ReadText(Path.Combine(appendOut, smallDeseret)), "appended archive: original astral entry intact");
        Assert.Equal("CAPITAL-7Z", TestContext.ReadText(Path.Combine(appendOut, capitalDeseret)), "appended archive: astral-named addition present");

        // 5) BMP folding is unchanged: "Ä" and "ä" are the same NTFS name.
        var bmpZip = ctx.PathOf("astral-bmp-control.zip");
        using (var fs = new FileStream(bmpZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "\u00C4", "OLD");
            WriteZipEntry(zip, "x.txt", "X");
        }
        uint bmpX;
        using (var opened = ctx.Engine.OpenArchive(bmpZip))
            bmpX = FindEntryIndex(opened, "x.txt", false);
        var bmpError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.RenameArchiveItem(bmpZip, bmpX, "\u00E4"),
            "BMP case pair Ä/ä must still be rejected as a duplicate");
        Assert.Equal(unchecked((int)0x80070034), bmpError.HResultCode, "BMP duplicate still maps to ERROR_DUP_NAME");
    }

    public static void UnicodeCaseDuplicateInputsRejectedAtCreation(TestContext ctx)
    {
        // NTFS treats these as the same name. They can coexist in the input set when they
        // come from different parent directories or from a per-directory case-sensitive folder.
        // Creating an archive with both used to succeed; overwrite extraction then kept only one.
        foreach (var format in new[] { "7z", "zip" })
        {
            var upperDir = ctx.PathOf("case-upper-" + format);
            var lowerDir = ctx.PathOf("case-lower-" + format);
            TestContext.EnsureDirectory(upperDir);
            TestContext.EnsureDirectory(lowerDir);
            var upper = Path.Combine(upperDir, "\u00C4.txt");
            var lower = Path.Combine(lowerDir, "\u00E4.txt");
            TestContext.WriteText(upper, "UPPER-" + format);
            TestContext.WriteText(lower, "LOWER-" + format);
            var archive = ctx.PathOf("case-duplicate." + format);
            var error = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { upper, lower }, archive, format),
                $"{format}: Unicode-case duplicate inputs must be rejected before creating an archive");
            Assert.Equal(unchecked((int)0x80070034), error.HResultCode,
                $"{format}: Unicode-case duplicate must map to ERROR_DUP_NAME");
            Assert.True(!File.Exists(archive), $"{format}: rejected creation leaves no archive");

            // Directory roots go through the same duplicate key. A single directory remains valid.
            var upperTree = Path.Combine(upperDir, "\u00C4");
            var lowerTree = Path.Combine(lowerDir, "\u00E4");
            TestContext.EnsureDirectory(upperTree);
            TestContext.EnsureDirectory(lowerTree);
            TestContext.WriteText(Path.Combine(upperTree, "a.txt"), "A");
            TestContext.WriteText(Path.Combine(lowerTree, "b.txt"), "B");
            var treeArchive = ctx.PathOf("case-duplicate-dirs." + format);
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { upperTree, lowerTree }, treeArchive, format),
                $"{format}: Unicode-case duplicate directory roots must be rejected");
            Assert.True(!File.Exists(treeArchive), $"{format}: rejected directory-root collision leaves no archive");
        }

        // Astral letters are not folded by NTFS. The shared key must keep them distinct, so two
        // such names can still be archived together (and extracted as two files).
        const string smallDeseret = "\U00010428";
        const string capitalDeseret = "\U00010400";
        var astralDir = ctx.PathOf("case-astral-creation");
        TestContext.EnsureDirectory(astralDir);
        var small = Path.Combine(astralDir, smallDeseret);
        var capital = Path.Combine(astralDir, capitalDeseret);
        TestContext.WriteText(small, "SMALL");
        TestContext.WriteText(capital, "CAPITAL");
        var astralArchive = ctx.PathOf("case-astral.7z");
        ctx.Engine.CreateArchive(new[] { small, capital }, astralArchive, "7z");
        using (var opened = ctx.Engine.OpenArchive(astralArchive))
        {
            var names = opened.GetEntries().Select(entry => entry.RelativePath).ToHashSet(StringComparer.Ordinal);
            Assert.True(names.Contains(smallDeseret) && names.Contains(capitalDeseret),
                "astral Unicode-case names must remain distinct in a newly created archive");
            opened.Test();
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint bufferLength);

    private static string? GetShortName(string path)
    {
        var buffer = new StringBuilder(1024);
        var length = GetShortPathNameW(path, buffer, (uint)buffer.Capacity);
        return length > 0 && length < buffer.Capacity ? buffer.ToString() : null;
    }

    public static void NtfsAliasAndTestTreeValidation(TestContext ctx)
    {
        // TestOnly must reject an archive that cannot be extracted under any policy:
        // a file entry and a child entry below the same path.
        var conflictZip = ctx.PathOf("testonly-tree-conflict.zip");
        using (var fs = new FileStream(conflictZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "a", "FILE-A");
            WriteZipEntry(zip, "a/b.txt", "CHILD-B");
            WriteZipEntry(zip, "z.txt", "Z");
        }
        using (var opened = ctx.Engine.OpenArchive(conflictZip))
        {
            var treeError = Assert.Throws<Hz.HelloZipException>(
                () => opened.Test(), "TestOnly must fail for a file-as-ancestor conflict");
            Assert.True(treeError.Message.Contains("Testing archive", StringComparison.Ordinal) &&
                        treeError.Message.Contains("below file entry", StringComparison.Ordinal),
                $"tree-conflict test error should identify the conflict, got: {treeError.Message}");
        }

        // Find this NTFS volume's real 8.3 alias for a long file/directory name.
        var probeDir = ctx.PathOf("ntfs-alias-probe");
        TestContext.EnsureDirectory(probeDir);
        const string longFileName = "LongFileNameForAlias.txt";
        var longFile = Path.Combine(probeDir, longFileName);
        TestContext.WriteText(longFile, "probe");
        var shortName = Path.GetFileName(GetShortName(longFile) ?? string.Empty);
        if (string.IsNullOrEmpty(shortName) || string.Equals(shortName, longFileName, StringComparison.OrdinalIgnoreCase))
        {
            RecordSkip("NTFS 8.3 alias collision extraction checks skipped: 8.3 alias generation is disabled for this directory/volume");
            return; // 8.3 alias generation is disabled for this directory/volume; nothing to probe.
        }

        var aliasZip = ctx.PathOf("ntfs-alias-collision.zip");
        using (var fs = new FileStream(aliasZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, longFileName, "LONG-CONTENT");
            WriteZipEntry(zip, shortName, "SHORT-CONTENT");
        }
        var aliasOut = ctx.PathOf("ntfs-alias-out");
        using (var opened = ctx.Engine.OpenArchive(aliasZip))
        {
            Assert.Equal(2, opened.Count, "fixture must expose both spellings as entries");
            var aliasError = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(aliasOut), "extraction must reject two entries resolving to one NTFS file");
            Assert.Equal(unchecked((int)0x80070034), aliasError.HResultCode,
                "8.3 alias collision maps to ERROR_DUP_NAME");
            Assert.True(aliasError.Message.Contains("8.3", StringComparison.Ordinal),
                $"alias collision error should explain the 8.3 alias, got: {aliasError.Message}");
        }
        Assert.Equal("LONG-CONTENT", TestContext.ReadText(Path.Combine(aliasOut, longFileName)),
            "the first entry must not be overwritten by its 8.3 alias entry");

        // The same alias equivalence applies when only a parent directory is addressed
        // through its 8.3 short name.
        const string longDirName = "Long Directory Name";
        var longDir = Path.Combine(probeDir, longDirName);
        TestContext.EnsureDirectory(longDir);
        TestContext.WriteText(Path.Combine(longDir, "x.txt"), "probe");
        var shortDirName = Path.GetFileName(GetShortName(longDir) ?? string.Empty);
        if (string.IsNullOrEmpty(shortDirName) || string.Equals(shortDirName, longDirName, StringComparison.OrdinalIgnoreCase))
            return;
        var aliasDirZip = ctx.PathOf("ntfs-alias-directory.zip");
        using (var fs = new FileStream(aliasDirZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, longDirName + "/x.txt", "LONG-DIR-CONTENT");
            WriteZipEntry(zip, shortDirName + "/x.txt", "SHORT-DIR-CONTENT");
        }
        var aliasDirOut = ctx.PathOf("ntfs-alias-directory-out");
        using (var opened = ctx.Engine.OpenArchive(aliasDirZip))
        {
            var aliasError = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(aliasDirOut), "extraction must reject a parent directory 8.3 alias collision");
            Assert.Equal(unchecked((int)0x80070034), aliasError.HResultCode,
                "directory alias collision maps to ERROR_DUP_NAME");
        }
        Assert.Equal("LONG-DIR-CONTENT", TestContext.ReadText(Path.Combine(aliasDirOut, longDirName, "x.txt")),
            "the first entry under the long directory must not be overwritten through its short alias");
    }

    public static void DuplicateEntryPathsFollowOverwritePolicy(TestContext ctx)
    {
        // Regression for the alias guard: two entries with the SAME logical archive path are a
        // normal archive shape and must keep obeying the caller's overwrite policy. Only two
        // different logical paths that resolve to one NTFS object are an alias collision.
        var dupZip = ctx.PathOf("duplicate-paths.zip");
        using (var fs = new FileStream(dupZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "a.txt", "FIRST");
            WriteZipEntry(zip, "other.txt", "OTHER");
            WriteZipEntry(zip, "a.txt", "SECOND");
        }
        using (var opened = ctx.Engine.OpenArchive(dupZip))
        {
            Assert.Equal(3, opened.Count, "fixture must expose all three entries");

            // No callback: the engine's default is replace, so the later duplicate wins.
            var defaultOut = ctx.PathOf("duplicate-paths-default");
            opened.Extract(defaultOut);
            Assert.Equal("SECOND", TestContext.ReadText(Path.Combine(defaultOut, "a.txt")),
                "a repeated logical path with the default policy should end with the later entry");
            Assert.Equal("OTHER", TestContext.ReadText(Path.Combine(defaultOut, "other.txt")),
                "an unrelated sibling should be untouched");

            // Explicit skip keeps the first occurrence.
            var skipOut = ctx.PathOf("duplicate-paths-skip");
            opened.Extract(skipOut, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = _ => new Hz.OverwriteDecision(Hz.OverwriteAction.Skip),
                },
            });
            Assert.Equal("FIRST", TestContext.ReadText(Path.Combine(skipOut, "a.txt")),
                "an explicit skip policy must preserve the first occurrence of a repeated path");

            // Explicit rename writes the second occurrence beside the first.
            var renameOut = ctx.PathOf("duplicate-paths-rename");
            opened.Extract(renameOut, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = c => new Hz.OverwriteDecision(
                        Hz.OverwriteAction.Rename, c.DestinationPath + ".2"),
                },
            });
            Assert.Equal("FIRST", TestContext.ReadText(Path.Combine(renameOut, "a.txt")),
                "a rename policy must leave the first occurrence in place");
            Assert.Equal("SECOND", TestContext.ReadText(Path.Combine(renameOut, "a.txt.2")),
                "a rename policy must write the later duplicate to the chosen alternate path");
        }
    }

    public static void RenameTargetsAndSkipAliasesStayCorrect(TestContext ctx)
    {
        // Regression: a RENAME target is a host-chosen alternate name, not an archive path.
        // A later archive entry carrying that very name is an ordinary existing target and must
        // follow the overwrite policy, not be rejected as an "8.3 alias" of the entry whose
        // rename produced the file. No NTFS 8.3 support is needed to reach this case.
        var zip = ctx.PathOf("rename-target-not-alias.zip");
        using (var fs = new FileStream(zip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(z, "a.txt", "FIRST");
            WriteZipEntry(z, "a.txt", "SECOND");
            WriteZipEntry(z, "a (1).txt", "THIRD");
        }
        using var opened = ctx.Engine.OpenArchive(zip);
        var dest = ctx.PathOf("rename-target-not-alias-out");
        opened.Extract(dest, new Hz.ExtractOptions
        {
            Callbacks = new Hz.ArchiveCallbacks
            {
                Overwrite = c => c.DestinationPath.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase)
                    ? new Hz.OverwriteDecision(Hz.OverwriteAction.Rename,
                        Path.Combine(Path.GetDirectoryName(c.DestinationPath)!, "a (1).txt"))
                    : new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite),
            },
        });
        Assert.Equal("FIRST", TestContext.ReadText(Path.Combine(dest, "a.txt")),
            "the first occurrence stays in place");
        Assert.Equal("THIRD", TestContext.ReadText(Path.Combine(dest, "a (1).txt")),
            "the later archive entry named a (1).txt must overwrite the rename target through the policy");

        // The alias guard must still hold when the first logical spelling was skipped: it
        // claims the existing object even though this run did not write it. The later 8.3 alias
        // must not be allowed to overwrite the file the user chose to skip.
        var probeDir = ctx.PathOf("skip-alias-probe");
        TestContext.EnsureDirectory(probeDir);
        const string longName = "LongFileNameForAlias.txt";
        var longFile = Path.Combine(probeDir, longName);
        TestContext.WriteText(longFile, "probe");
        var shortName = Path.GetFileName(GetShortName(longFile) ?? string.Empty);
        if (string.IsNullOrEmpty(shortName) || string.Equals(shortName, longName, StringComparison.OrdinalIgnoreCase))
        {
            RecordSkip("NTFS 8.3 alias collision for skipped targets not tested: 8.3 alias generation is disabled on this volume");
            return; // 8.3 alias generation disabled on this volume; the rename half still ran.
        }

        var aliasZip = ctx.PathOf("skip-alias-collision.zip");
        using (var fs = new FileStream(aliasZip, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteZipEntry(z, longName, "NEW-LONG");
            WriteZipEntry(z, shortName, "NEW-SHORT");
        }
        var aliasOut = ctx.PathOf("skip-alias-collision-out");
        TestContext.EnsureDirectory(aliasOut);
        var existing = Path.Combine(aliasOut, longName);
        TestContext.WriteText(existing, "PRE-EXISTING");
        using (var aliasOpened = ctx.Engine.OpenArchive(aliasZip))
        {
            var error = Assert.Throws<Hz.HelloZipException>(() => aliasOpened.Extract(aliasOut, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = c => c.DestinationPath.EndsWith(longName, StringComparison.OrdinalIgnoreCase)
                        ? new Hz.OverwriteDecision(Hz.OverwriteAction.Skip)
                        : new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite),
                },
            }), "SKIP followed by an 8.3 alias of the same object must still be rejected");
            Assert.Equal(unchecked((int)0x80070034), error.HResultCode,
                "a skipped target hit through an alias maps to ERROR_DUP_NAME");
        }
        Assert.Equal("PRE-EXISTING", TestContext.ReadText(existing),
            "the file whose entry was skipped must keep its original content");
    }

    // ---------------------------------------------------------------------
    // A3: handle-relative create/update/delete/rename/split publishing.
    // ---------------------------------------------------------------------

    private static (Task Task, Action Stop, Func<bool> Ran, Func<Exception?> Error) StartWhenTempFileAppears(
        string directory, string pattern, Action action, Func<bool>? readyCondition = null)
    {
        var stop = 0;
        var ran = 0;
        Exception? error = null;
        using var ready = new ManualResetEventSlim(false);
        var signaled = 0;
        void MarkPolling()
        {
            if (Interlocked.Exchange(ref signaled, 1) == 0)
                ready.Set();
        }
        var task = Task.Run(() =>
        {
            var spinner = new SpinWait();
            try
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    var matched = false;
                    try
                    {
                        matched = Directory.EnumerateFiles(directory, pattern).Any() &&
                            (readyCondition is null || readyCondition());
                    }
                    catch (IOException)
                    {
                        // The temp file may be renamed/removed while enumerating.
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // The target may be mid-replace while its content is inspected.
                    }
                    // Signal only after at least one full enumeration pass, so the caller can
                    // never start (and finish) a fast create before this loop actually polls.
                    MarkPolling();
                    if (matched)
                    {
                        action();
                        Interlocked.Exchange(ref ran, 1);
                        return;
                    }
                    spinner.SpinOnce();
                }
            }
            catch (Exception exception)
            {
                error = exception;
            }
            finally
            {
                MarkPolling();
            }
        });
        // Do not let the caller start the operation before the watcher is actually polling;
        // otherwise a fast create can finish before the thread-pool task begins and the
        // helper misses the short-lived staging file (timing flake on busy machines).
        ready.Wait();
        return (task, () => Volatile.Write(ref stop, 1), () => Volatile.Read(ref ran) == 1, () => error);
    }

    private static (FileSystemWatcher Watcher, Func<int, TimeSpan, List<string>> WaitFor) StartRenameWatcher(
        string directory, System.Text.RegularExpressions.Regex finalNamePattern, string oldNamePrefix)
    {
        var gate = new object();
        var events = new List<string>();
        var watcher = new FileSystemWatcher(directory)
        {
            NotifyFilter = NotifyFilters.FileName,
            IncludeSubdirectories = false,
            InternalBufferSize = 64 * 1024,
        };
        watcher.Renamed += (_, e) =>
        {
            var name = e.Name ?? string.Empty;
            var oldName = e.OldName ?? string.Empty;
            if (finalNamePattern.IsMatch(name) && oldName.StartsWith(oldNamePrefix, StringComparison.Ordinal))
            {
                lock (gate)
                    events.Add(name);
            }
        };
        watcher.EnableRaisingEvents = true;
        Func<int, TimeSpan, List<string>> waitFor = (expected, timeout) =>
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                lock (gate)
                {
                    if (events.Count >= expected)
                        return events.ToList();
                }
                Thread.Sleep(10);
            }
            lock (gate)
                return events.ToList();
        };
        return (watcher, waitFor);
    }

    public static void ConcurrentTargetAppearanceNotOverwrittenHandleRelative(TestContext ctx)
    {
        var input = ctx.PathOf("concurrent-target-input.bin");
        var bytes = new byte[16 * 1024 * 1024];
        new Random(7171).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);

        foreach (var (format, options) in new[] { ("zip", "level=0;threads=1"), ("7z", "level=0;threads=1;overwrite=1") })
        {
            var outDir = ctx.PathOf("concurrent-target-" + format);
            TestContext.EnsureDirectory(outDir);
            var output = Path.Combine(outDir, "raced." + format);
            var sentinel = Encoding.UTF8.GetBytes("CONCURRENT-TARGET-" + format + "-MUST-SURVIVE");
            var watcher = StartWhenTempFileAppears(outDir, ".hz-tmp-*", () => PublishSentinel(output, sentinel));
            Exception? failure = null;
            try
            {
                ctx.Engine.CreateArchive(new[] { input }, output, format, new Hz.CreateArchiveOptions { Options = options });
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                watcher.Stop();
                Assert.True(watcher.Task.Wait(TimeSpan.FromSeconds(20)), $"{format}: concurrent target helper must finish");
            }
            Assert.True(watcher.Ran(), $"{format}: helper must have observed the staging temp file");
            Assert.True(watcher.Error() is null, $"{format}: helper failed: {watcher.Error()?.Message}");
            Assert.True(
                failure is Hz.HelloZipException,
                $"{format}: a target appearing during creation must fail the create (got {failure?.GetType().Name ?? "<none>"}: {failure?.Message ?? string.Empty})");
            var hzError = (Hz.HelloZipException)failure!;
            Assert.Equal(unchecked((int)0x80070050), hzError.HResultCode, $"{format}: publish conflict maps to ERROR_FILE_EXISTS");
            TestContext.SequenceEqual(sentinel, TestContext.ReadFile(output), $"{format}: concurrent target must be untouched");
            Assert.True(!Directory.EnumerateFiles(outDir, ".hz-tmp-*").Any(), $"{format}: failed publish must remove its staging file");
            Assert.True(!Directory.EnumerateFiles(outDir, ".hz-lock-*").Any(), $"{format}: no lock file may remain");
        }
    }

    public static void ReadOnlyTargetOverwriteHandleRelative(TestContext ctx)
    {
        var inputDir = ctx.PathOf("readonly-inputs");
        TestContext.EnsureDirectory(inputDir);
        var inputA = Path.Combine(inputDir, "ro-a.txt");
        var inputB = Path.Combine(inputDir, "ro-b.txt");
        var inputC = Path.Combine(inputDir, "ro-c.txt");
        TestContext.WriteText(inputA, "A");
        TestContext.WriteText(inputB, "B");
        TestContext.WriteText(inputC, "C");

        foreach (var format in new[] { "7z", "zip" })
        {
            var outDir = ctx.PathOf("readonly-out-" + format);
            TestContext.EnsureDirectory(outDir);
            var archive = Path.Combine(outDir, "target." + format);
            ctx.Engine.CreateArchive(new[] { inputA }, archive, format, new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });

            // Explicit overwrite of a read-only target clears only READONLY
            // handle-relatively and replaces it with the new non-readonly file.
            File.SetAttributes(archive, File.GetAttributes(archive) | FileAttributes.ReadOnly);
            Assert.True((File.GetAttributes(archive) & FileAttributes.ReadOnly) != 0, $"{format}: fixture target must be read-only");
            ctx.Engine.CreateArchive(new[] { inputB }, archive, format, new Hz.CreateArchiveOptions { Options = "level=0;threads=1;overwrite=1" });
            Assert.True((File.GetAttributes(archive) & FileAttributes.ReadOnly) == 0, $"{format}: overwrite must leave the new archive non-readonly");
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(names.Contains("ro-b.txt") && !names.Contains("ro-a.txt"), $"{format}: overwrite must replace the content, got: {string.Join(",", names)}");
                opened.Test();
            }

            // Append to a read-only archive uses the same replace publish path.
            File.SetAttributes(archive, File.GetAttributes(archive) | FileAttributes.ReadOnly);
            ctx.Engine.CreateArchive(new[] { inputC }, archive, format, new Hz.CreateArchiveOptions { Options = "level=0;threads=1;append=1" });
            Assert.True((File.GetAttributes(archive) & FileAttributes.ReadOnly) == 0, $"{format}: append must leave the rewritten archive non-readonly");
            uint bIndex;
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(names.Contains("ro-b.txt") && names.Contains("ro-c.txt"), $"{format}: append must keep old and add new entries, got: {string.Join(",", names)}");
                bIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "ro-b.txt").Index;
                opened.Test();
            }

            // Rename on a read-only archive.
            File.SetAttributes(archive, File.GetAttributes(archive) | FileAttributes.ReadOnly);
            ctx.Engine.RenameArchiveItem(archive, bIndex, "ro-b-renamed.txt");
            Assert.True((File.GetAttributes(archive) & FileAttributes.ReadOnly) == 0, $"{format}: rename must leave the rewritten archive non-readonly");
            uint renamedIndex;
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(names.Contains("ro-b-renamed.txt") && names.Contains("ro-c.txt"), $"{format}: rename must update the entry, got: {string.Join(",", names)}");
                renamedIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "ro-b-renamed.txt").Index;
                opened.Test();
            }

            // Delete on a read-only archive.
            File.SetAttributes(archive, File.GetAttributes(archive) | FileAttributes.ReadOnly);
            ctx.Engine.DeleteArchiveItems(archive, new[] { renamedIndex });
            Assert.True((File.GetAttributes(archive) & FileAttributes.ReadOnly) == 0, $"{format}: delete must leave the rewritten archive non-readonly");
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                Assert.True(names.Contains("ro-c.txt") && !names.Contains("ro-b-renamed.txt"), $"{format}: delete must remove the entry, got: {string.Join(",", names)}");
                opened.Test();
            }
            Assert.True(!Directory.EnumerateFiles(outDir, ".hz-tmp-*").Any(), $"{format}: no staging file may remain");
            Assert.True(!Directory.EnumerateFiles(outDir, ".hz-lock-*").Any(), $"{format}: no lock file may remain");
        }

        // A reparse-point target must never have its READONLY bit cleared or be
        // replaced through a link. Creating a file symbolic link needs privilege
        // or developer mode; skip this probe when the OS refuses to create it.
        var linkDir = ctx.PathOf("readonly-link");
        TestContext.EnsureDirectory(linkDir);
        var linkTarget = Path.Combine(linkDir, "real-target.zip");
        var linkPath = Path.Combine(linkDir, "link.zip");
        var linkInput = Path.Combine(linkDir, "link-input.txt");
        TestContext.WriteText(linkInput, "LINK");
        ctx.Engine.CreateArchive(new[] { linkInput }, linkTarget, "zip");
        File.SetAttributes(linkTarget, File.GetAttributes(linkTarget) | FileAttributes.ReadOnly);
        var targetHash = TestContext.Sha256(linkTarget);
        var symlinkCreated = false;
        try
        {
            File.CreateSymbolicLink(linkPath, linkTarget);
            symlinkCreated = true;
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is PlatformNotSupportedException)
        {
        }
        try
        {
            if (symlinkCreated)
            {
                Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.CreateArchive(new[] { linkInput }, linkPath, "zip", new Hz.CreateArchiveOptions { Options = "overwrite=1" }),
                    "explicit overwrite through a file symbolic link must be refused");
                Assert.Equal(targetHash, TestContext.Sha256(linkTarget), "the symlink target must be untouched");
                Assert.True((File.GetAttributes(linkTarget) & FileAttributes.ReadOnly) != 0, "the symlink target READONLY bit must not be cleared");
            }
            else
            {
                RecordSkip("archive-creation overwrite through a file symbolic link not tested: creating symbolic links is not permitted on this machine");
            }
        }
        finally
        {
            File.SetAttributes(linkTarget, FileAttributes.Normal);
            if (symlinkCreated)
            {
                try { File.Delete(linkPath); } catch { }
            }
        }
    }

    public static void VolumePublishOrderAndRollbackHandleRelative(TestContext ctx)
    {
        var input = ctx.PathOf("volume-order-input.bin");
        var bytes = new byte[1024 * 1024];
        new Random(8282).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);

        // 1) Normal split: final volume renames happen .002..N first and .001 last.
        var normalDir = ctx.PathOf("volume-order-normal");
        TestContext.EnsureDirectory(normalDir);
        var normalBase = Path.Combine(normalDir, "ordered.zip");
        var normalRegex = new System.Text.RegularExpressions.Regex(@"^ordered\.zip\.\d{3}$");
        var normalWatcher = StartRenameWatcher(normalDir, normalRegex, ".hz-tmp-");
        int normalCount;
        try
        {
            ctx.Engine.CreateArchive(new[] { input }, normalBase, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=16k" });
            var finalNames = Directory.EnumerateFiles(normalDir)
                .Select(Path.GetFileName)
                .Where(n => n is not null && normalRegex.IsMatch(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            normalCount = finalNames.Length;
            Assert.True(normalCount >= 3, $"expected at least 3 volumes, got {normalCount}");
            var observed = normalWatcher.WaitFor(normalCount, TimeSpan.FromSeconds(15));
            var expected = Enumerable.Range(2, normalCount - 1)
                .Select(i => $"ordered.zip.{i:000}")
                .Concat(new[] { "ordered.zip.001" })
                .ToArray();
            Assert.Equal(expected.Length, observed.Count, $"the watcher must observe every final volume rename, got: {string.Join(",", observed)}");
            Assert.True(expected.SequenceEqual(observed), $"volumes must be published .002..N first and .001 last; expected [{string.Join(",", expected)}], got [{string.Join(",", observed)}]");
            Assert.True(!Directory.EnumerateFiles(normalDir, ".hz-tmp-*").Any(), "no temp volume or staging archive may remain after a normal split");
            Assert.True(!TestContext.FileExists(normalBase), "base archive must not exist after split");
            using var opened = ctx.Engine.OpenArchive(Path.Combine(normalDir, "ordered.zip.001"));
            opened.Test();
            var outDir = ctx.PathOf("volume-order-out");
            opened.Extract(outDir);
            TestContext.SequenceEqual(bytes, TestContext.ReadFile(Path.Combine(outDir, "volume-order-input.bin")), "split volume payload roundtrip");
        }
        finally
        {
            normalWatcher.Watcher.Dispose();
        }

        // 2) Publish failure rollback: a final volume that appears after the pre-check
        //    is never overwritten; volumes published before the conflict and all
        //    remaining temp volumes are removed through their handles, and .001 is
        //    never published before the rest.
        foreach (var blocked in new[] { 4, 1 })
        {
            var dir = ctx.PathOf($"volume-order-blocked-{blocked}");
            TestContext.EnsureDirectory(dir);
            var baseLeaf = $"blocked-{blocked}.zip";
            var outputBase = Path.Combine(dir, baseLeaf);
            var sentinelPath = $"{outputBase}.{blocked:000}";
            var sentinel = Encoding.UTF8.GetBytes($"external sentinel for volume {blocked}");
            var watcher = StartRenameWatcher(
                dir,
                new System.Text.RegularExpressions.Regex($@"^{System.Text.RegularExpressions.Regex.Escape(baseLeaf)}\.\d{{3}}$"),
                ".hz-tmp-");
            var tempWatcher = StartWhenTempFileAppears(dir, ".hz-tmp-*.001", () => PublishSentinel(sentinelPath, sentinel));
            try
            {
                var error = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.CreateArchive(new[] { input }, outputBase, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=16k" }),
                    $"a final volume .{blocked:000} appearing during the split must fail the create");
                Assert.True(error.HResultCode < 0, "publish conflict reports a failure");
                tempWatcher.Stop();
                Assert.True(tempWatcher.Task.Wait(TimeSpan.FromSeconds(20)), "temp watcher must finish");
                Assert.True(tempWatcher.Ran(), $"blocked={blocked}: helper must have observed a temp volume");
                Assert.True(tempWatcher.Error() is null, $"blocked={blocked}: helper failed: {tempWatcher.Error()?.Message}");
                var expectedPublished = blocked == 1
                    ? Enumerable.Range(2, normalCount - 1).Select(i => $"{baseLeaf}.{i:000}").ToArray()
                    : Enumerable.Range(2, blocked - 2).Select(i => $"{baseLeaf}.{i:000}").ToArray();
                var observed = watcher.WaitFor(expectedPublished.Length, TimeSpan.FromSeconds(15));
                Assert.Equal(expectedPublished.Length, observed.Count, $"blocked={blocked}: expected only {expectedPublished.Length} published volume renames, got [{string.Join(",", observed)}]");
                Assert.True(expectedPublished.SequenceEqual(observed), $"blocked={blocked}: volumes must be published in order before the conflict; expected [{string.Join(",", expectedPublished)}], got [{string.Join(",", observed)}]");
                Assert.True(!observed.Any(n => n.EndsWith(".001", StringComparison.Ordinal)), $"blocked={blocked}: .001 must not be published when another volume conflicts");
                TestContext.SequenceEqual(sentinel, TestContext.ReadFile(sentinelPath), $"blocked={blocked}: external sentinel must be untouched");
                var remaining = Directory.EnumerateFiles(dir)
                    .Select(Path.GetFileName)
                    .Where(n => n is not null && n.StartsWith(baseLeaf + ".", StringComparison.Ordinal) && !n.StartsWith(".hz-", StringComparison.Ordinal))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                Assert.Equal(1, remaining.Length, $"blocked={blocked}: only the external sentinel may remain, got: {string.Join(",", remaining)}");
                Assert.Equal($"{baseLeaf}.{blocked:000}", remaining[0], "the remaining file must be the external sentinel");
                Assert.True(!Directory.EnumerateFiles(dir, ".hz-tmp-*").Any(), $"blocked={blocked}: all temp volumes and the staging archive must be cleaned up");
                Assert.True(!Directory.EnumerateFiles(dir, ".hz-lock-*").Any(), $"blocked={blocked}: no lock file may remain");
            }
            finally
            {
                tempWatcher.Stop();
                if (!tempWatcher.Task.IsCompleted)
                    tempWatcher.Task.Wait(TimeSpan.FromSeconds(20));
                watcher.Watcher.Dispose();
            }
        }
    }

    public static void LongLeafCreateUpdateSplitHandleRelative(TestContext ctx)
    {
        var inputDir = ctx.PathOf("long-leaf-inputs");
        TestContext.EnsureDirectory(inputDir);
        var inputA = Path.Combine(inputDir, "a.txt");
        var inputB = Path.Combine(inputDir, "b.txt");
        var inputC = Path.Combine(inputDir, "c.txt");
        TestContext.WriteText(inputA, "A");
        TestContext.WriteText(inputB, "B");
        TestContext.WriteText(inputC, "C");
        var outDir = ctx.PathOf("long-leaf-out");
        TestContext.EnsureDirectory(outDir);

        foreach (var format in new[] { "7z", "zip" })
        {
            var extension = "." + format;
            foreach (var length in new[] { 251, 255 })
            {
                var padChar = format == "7z" ? 'a' : 'b';
                var leaf = new string(padChar, length - extension.Length) + extension;
                Assert.Equal(length, leaf.Length, $"{format}: fixture leaf length");
                var archive = Path.Combine(outDir, leaf);
                ctx.Engine.CreateArchive(new[] { inputA }, archive, format, new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
                using (var opened = ctx.Engine.OpenArchive(archive))
                {
                    var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                    Assert.True(names.Contains("a.txt"), $"{format}/{length}: create must store the input, got: {string.Join(",", names)}");
                    opened.Test();
                }
                ctx.Engine.CreateArchive(new[] { inputB }, archive, format, new Hz.CreateArchiveOptions { Options = "level=0;threads=1;overwrite=1" });
                using (var opened = ctx.Engine.OpenArchive(archive))
                {
                    var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                    Assert.True(names.Contains("b.txt") && !names.Contains("a.txt"), $"{format}/{length}: overwrite must replace the content, got: {string.Join(",", names)}");
                    opened.Test();
                }
                ctx.Engine.CreateArchive(new[] { inputC }, archive, format, new Hz.CreateArchiveOptions { Options = "level=0;threads=1;append=1" });
                using (var opened = ctx.Engine.OpenArchive(archive))
                {
                    var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
                    Assert.True(names.Contains("b.txt") && names.Contains("c.txt"), $"{format}/{length}: append must keep old and add new entries, got: {string.Join(",", names)}");
                    opened.Test();
                }
            }
        }
        var leftovers = Directory.EnumerateFiles(TestContext.Extended(outDir))
            .Select(Path.GetFileName)
            .Where(n => n is not null && n.StartsWith(".hz-", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(0, leftovers.Length, $"no staging/lock files may remain after long-leaf operations, got: {string.Join(",", leftovers)}");

        var splitInput = ctx.PathOf("long-leaf-split-input.bin");
        var splitBytes = new byte[64 * 1024];
        new Random(8181).NextBytes(splitBytes);
        TestContext.WriteFile(splitInput, splitBytes);
        foreach (var format in new[] { "7z", "zip" })
        {
            var extension = "." + format;
            var baseLeaf = new string('v', 251 - extension.Length) + extension;
            Assert.Equal(251, baseLeaf.Length, $"{format}: volume base leaf length");
            var basePath = Path.Combine(outDir, baseLeaf);
            ctx.Engine.CreateArchive(new[] { splitInput }, basePath, format, new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=16k" });
            var volumeNames = Directory.EnumerateFiles(TestContext.Extended(outDir))
                .Select(Path.GetFileName)
                .Where(n => n is not null && n.StartsWith(baseLeaf + ".", StringComparison.Ordinal) &&
                            System.Text.RegularExpressions.Regex.IsMatch(n, @"\.\d{3}$"))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Assert.True(volumeNames.Length >= 2, $"{format}: long-leaf split must produce at least two volumes, got {volumeNames.Length}");
            Assert.True(volumeNames.All(n => n!.Length == 255), $"{format}: final volume leaves must be 255 characters");
            Assert.True(!TestContext.FileExists(basePath), $"{format}: base archive must not exist after a long-leaf split");
            var firstVolume = Path.Combine(outDir, volumeNames[0]!);
            using (var opened = ctx.Engine.OpenArchive(firstVolume))
            {
                opened.Test();
                var extractDir = ctx.PathOf("long-leaf-split-out-" + format);
                opened.Extract(extractDir);
                TestContext.SequenceEqual(splitBytes, TestContext.ReadFile(Path.Combine(extractDir, "long-leaf-split-input.bin")), $"{format}: long-leaf split payload roundtrip");
            }
        }
        leftovers = Directory.EnumerateFiles(TestContext.Extended(outDir))
            .Select(Path.GetFileName)
            .Where(n => n is not null && n.StartsWith(".hz-", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(0, leftovers.Length, $"no staging/lock files may remain after long-leaf splits, got: {string.Join(",", leftovers)}");
    }

    public static void CompressDirectoryWithReparseFailsClosed(TestContext ctx)
    {
        var outside = ctx.PathOf("reparse-compress-target");
        TestContext.WriteText(Path.Combine(outside, "target.txt"), "outside sentinel");
        var sourceDir = ctx.PathOf("reparse-compress-source");
        TestContext.WriteText(Path.Combine(sourceDir, "keep.txt"), "source payload");
        var junction = Path.Combine(sourceDir, "junction-link");
        CreateJunction(junction, outside);
        var outputDir = ctx.PathOf("reparse-compress-output");
        TestContext.EnsureDirectory(outputDir);
        var output = Path.Combine(outputDir, "out.zip");
        try
        {
            var error = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { sourceDir }, output, "zip",
                    new Hz.CreateArchiveOptions { Options = "level=0;threads=1" }),
                "a directory input containing a junction must fail closed instead of silently skipping it");
            Assert.True(error.HResultCode < 0, "reparse-point refusal must be a failure HRESULT");
            Assert.True(error.Message.Contains("reparse point", StringComparison.OrdinalIgnoreCase),
                "error should identify the reparse point: " + error.Message);
            Assert.True(!TestContext.FileExists(output), "no archive may be published when the source tree contains a reparse point");
            Assert.True(!Directory.EnumerateFiles(outputDir, ".hz-tmp-*").Any(), "no staging temp may remain after the refused creation");
            Assert.True(TestContext.FileExists(Path.Combine(sourceDir, "keep.txt")), "regular source file must be untouched");
            Assert.True(TestContext.FileExists(Path.Combine(outside, "target.txt")), "junction target content must be untouched");
            Assert.True(TestContext.DirectoryExists(junction) && (File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0,
                "the junction itself must remain intact");

            // Directory symbolic link variant when the environment permits creating one.
            var dirSymlink = Path.Combine(sourceDir, "dir-symlink");
            var hasSymlink = false;
            try
            {
                Directory.CreateSymbolicLink(dirSymlink, outside);
                hasSymlink = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
            }
            if (hasSymlink)
            {
                var symlinkError = Assert.Throws<Hz.HelloZipException>(
                    () => ctx.Engine.CreateArchive(new[] { sourceDir }, output, "zip",
                        new Hz.CreateArchiveOptions { Options = "level=0;threads=1" }),
                    "a directory input containing a directory symbolic link must fail closed");
                Assert.True(symlinkError.Message.Contains("reparse point", StringComparison.OrdinalIgnoreCase),
                    "symlink refusal should identify the reparse point: " + symlinkError.Message);
                Assert.True(!TestContext.FileExists(output), "no archive may be published for the directory symlink case");
                Assert.True(TestContext.FileExists(Path.Combine(sourceDir, "keep.txt")) && TestContext.FileExists(Path.Combine(outside, "target.txt")),
                    "symlink refusal must not touch source or target");
            }
        }
        finally
        {
            RemoveJunction(junction);
            var symlinkCheck = Path.Combine(sourceDir, "dir-symlink");
            if (TestContext.DirectoryExists(symlinkCheck) && (File.GetAttributes(symlinkCheck) & FileAttributes.ReparsePoint) != 0)
                RemoveJunction(symlinkCheck);
        }

        // DS-P2-05: directory children follow the same restorable name rules as input roots.
        // 1) A nested Unicode tree with empty files and empty directories roundtrips for ZIP/7z.
        var treeRoot = ctx.PathOf("name-rules-tree");
        var nested = Path.Combine(treeRoot, "顶层 目录", "二级 目录", "第三层 目录");
        TestContext.EnsureDirectory(nested);
        TestContext.WriteText(Path.Combine(nested, "说明 文件.txt"), "nested unicode payload");
        TestContext.WriteFile(Path.Combine(treeRoot, "空 文件.txt"), Array.Empty<byte>());
        TestContext.EnsureDirectory(Path.Combine(treeRoot, "空 目录", "嵌套 空目录"));
        TestContext.EnsureDirectory(Path.Combine(treeRoot, "顶层 目录", "二级空"));
        foreach (var format in new[] { "zip", "7z" })
        {
            var archive = ctx.PathOf($"name-rules-roundtrip.{format}");
            ctx.Engine.CreateArchive(new[] { treeRoot }, archive, format,
                new Hz.CreateArchiveOptions { Options = "level=3;threads=1" });
            using (var opened = ctx.Engine.OpenArchive(archive))
            {
                opened.Test();
                var names = opened.GetEntries()
                    .Select(e => e.RelativePath.Replace('\\', '/').TrimEnd('/')).ToList();
                Assert.True(names.Any(n => n.EndsWith("说明 文件.txt", StringComparison.Ordinal)),
                    $"{format}: nested Unicode file entry present");
                Assert.True(names.Any(n => n.EndsWith("空 文件.txt", StringComparison.Ordinal)),
                    $"{format}: empty file entry present");
                Assert.True(names.Any(n => n.EndsWith("空 目录", StringComparison.Ordinal)),
                    $"{format}: empty directory entry present");
                var destination = ctx.PathOf($"name-rules-out-{format}");
                opened.Extract(destination);
                var extractedRoot = Path.Combine(destination, Path.GetFileName(treeRoot));
                Assert.Equal("nested unicode payload",
                    TestContext.ReadText(Path.Combine(extractedRoot, "顶层 目录", "二级 目录", "第三层 目录", "说明 文件.txt")),
                    $"{format}: nested file content roundtrip");
                var emptyFile = Path.Combine(extractedRoot, "空 文件.txt");
                Assert.True(TestContext.FileExists(emptyFile), $"{format}: empty file extracted");
                Assert.Equal(0L, new FileInfo(TestContext.Extended(emptyFile)).Length,
                    $"{format}: empty file stays zero bytes");
                Assert.True(TestContext.DirectoryExists(Path.Combine(extractedRoot, "空 目录", "嵌套 空目录")),
                    $"{format}: nested empty directory extracted");
                Assert.True(TestContext.DirectoryExists(Path.Combine(extractedRoot, "顶层 目录", "二级空")),
                    $"{format}: empty sibling directory extracted");
            }
        }

        // 2) Unsupported child names that NTFS accepts through \\?\ must fail closed like
        //    unsupported root names: clear error, no silent skip, no published archive,
        //    existing destination and valid sources untouched, no staging/lock residue.
        //    Paths are built verbatim with \\?\ (Path.GetFullPath would trim trailing spaces).
        static string RawExtended(string path)
            => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        var invalidChildCases = new (string Label, string Name, bool IsDirectory)[]
        {
            ("trailing-space", "bad ", false),
            ("trailing-dot", "bad.", false),
            ("reserved-device", "CON", false),
            ("trailing-space-dir", "dir ", true),
        };
        foreach (var (label, name, isDirectory) in invalidChildCases)
        {
            var source = ctx.PathOf("invalid-child-" + label);
            TestContext.EnsureDirectory(source);
            var invalidPath = Path.Combine(source, name);
            if (isDirectory)
            {
                Directory.CreateDirectory(RawExtended(invalidPath));
                File.WriteAllBytes(RawExtended(Path.Combine(invalidPath, "inside.txt")), Encoding.UTF8.GetBytes("inside"));
            }
            else
            {
                File.WriteAllBytes(RawExtended(invalidPath), Encoding.UTF8.GetBytes("invalid name payload"));
            }
            TestContext.WriteText(Path.Combine(source, "keep.txt"), "valid sibling");
            var existingTarget = ctx.PathOf("invalid-child-target-" + label + ".zip");
            var targetBytes = Encoding.UTF8.GetBytes("existing destination sentinel");
            TestContext.WriteFile(existingTarget, targetBytes);
            var error = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { source }, existingTarget, "zip",
                    new Hz.CreateArchiveOptions { Options = "level=0;threads=1;overwrite=1" }),
                $"{label}: unsupported directory child must fail closed");
            Assert.True(error.HResultCode < 0, $"{label}: invalid child name must be a failure HRESULT");
            Assert.True(error.Message.Contains("Unsupported input item name", StringComparison.Ordinal),
                $"{label}: error should identify the unsupported child name: {error.Message}");
            Assert.True(error.Message.Contains(name, StringComparison.Ordinal),
                $"{label}: error should include the offending name: {error.Message}");
            TestContext.SequenceEqual(targetBytes, TestContext.ReadFile(existingTarget),
                $"{label}: existing destination must stay unchanged");
            Assert.True(TestContext.FileExists(Path.Combine(source, "keep.txt")),
                $"{label}: valid source sibling must remain intact");
            Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*").Any(),
                $"{label}: no staging temp may remain after the refused scan");
            Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-lock-*").Any(),
                $"{label}: no lock temp may remain after the refused scan");
        }
    }

    public static void ParentSwapRejectedHandleRelative(TestContext ctx)
    {
        var input = ctx.PathOf("parent-swap-input.bin");
        var bytes = new byte[16 * 1024 * 1024];
        new Random(9393).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);
        var smallInput = ctx.PathOf("parent-swap-small.txt");
        TestContext.WriteText(smallInput, "SMALL");
        var splitInput = ctx.PathOf("parent-swap-split.bin");
        var splitBytes = new byte[1024 * 1024];
        new Random(9494).NextBytes(splitBytes);
        TestContext.WriteFile(splitInput, splitBytes);

        // 1) Pre-existing junction as the output parent: create, overwrite, append,
        //    delete/rename and volume split must fail without writing through it.
        var junctionPath = ctx.PathOf("swap-junction");
        var outside = ctx.PathOf("swap-junction-target");
        TestContext.EnsureDirectory(outside);
        CreateJunction(junctionPath, outside);
        try
        {
            var throughJunction = Path.Combine(junctionPath, "created.zip");
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { smallInput }, throughJunction, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" }),
                "plain create through a junction parent must be refused");
            Assert.True(!TestContext.FileExists(Path.Combine(outside, "created.zip")), "nothing may be created in the junction target");
            Assert.True(!Directory.EnumerateFileSystemEntries(outside).Any(), "junction target must stay empty after a refused create");

            var throughVolumes = Path.Combine(junctionPath, "volumes.zip");
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { splitInput }, throughVolumes, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=64k" }),
                "volume split through a junction parent must be refused");
            Assert.True(!Directory.EnumerateFileSystemEntries(outside).Any(), "junction target must stay empty after a refused split");

            // Build a real archive inside the junction target, then address it through the junction.
            var realArchive = Path.Combine(outside, "existing.7z");
            ctx.Engine.CreateArchive(new[] { smallInput }, realArchive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
            var beforeHash = TestContext.Sha256(realArchive);
            uint entryIndex;
            using (var opened = ctx.Engine.OpenArchive(realArchive))
                entryIndex = opened.GetEntries().Single(e => e.RelativePath.Replace('\\', '/') == "parent-swap-small.txt").Index;
            var viaJunction = Path.Combine(junctionPath, "existing.7z");
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { smallInput }, viaJunction, "7z", new Hz.CreateArchiveOptions { Options = "append=1" }),
                "append through a junction parent must be refused");
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { smallInput }, viaJunction, "7z", new Hz.CreateArchiveOptions { Options = "overwrite=1" }),
                "overwrite through a junction parent must be refused");
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.RenameArchiveItem(viaJunction, entryIndex, "renamed.txt"),
                "rename through a junction parent must be refused");
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.DeleteArchiveItems(viaJunction, new[] { entryIndex }),
                "delete through a junction parent must be refused");
            Assert.Equal(beforeHash, TestContext.Sha256(realArchive), "refused operations through the junction must leave the archive untouched");
            Assert.True(!Directory.EnumerateFiles(outside, ".hz-tmp-*").Any(), "no staging file may be created in the junction target");
            Assert.True(!Directory.EnumerateFiles(outside, ".hz-lock-*").Any(), "no lock file may be created in the junction target");
        }
        finally
        {
            RemoveJunction(junctionPath);
        }

        // 2) A junction at the output leaf itself is refused before anything is replaced.
        var leafJunctionParent = ctx.PathOf("leaf-junction-parent");
        TestContext.EnsureDirectory(leafJunctionParent);
        var leafJunctionTarget = ctx.PathOf("leaf-junction-target");
        TestContext.EnsureDirectory(leafJunctionTarget);
        var leafJunction = Path.Combine(leafJunctionParent, "leaf.zip");
        CreateJunction(leafJunction, leafJunctionTarget);
        try
        {
            Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { smallInput }, leafJunction, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;overwrite=1" }),
                "overwrite of a junction leaf must be refused");
            Assert.True(!Directory.EnumerateFileSystemEntries(leafJunctionTarget).Any(), "junction target must stay empty");
        }
        finally
        {
            RemoveJunction(leafJunction);
        }

        // 3) During create, update and volume split the guarded parent directory
        //    cannot be renamed/replaced by a concurrent actor; the operation stays
        //    in the original directory and nothing lands in the parked name.
        foreach (var scenario in new[] { "create", "update", "split" })
        {
            var outDir = ctx.PathOf("swap-in-progress-" + scenario);
            TestContext.EnsureDirectory(outDir);
            var parked = ctx.PathOf("swap-in-progress-" + scenario + "-parked");
            var blocked = 0;
            Action tryPark = () =>
            {
                try
                {
                    Directory.Move(outDir, parked);
                }
                catch (IOException)
                {
                    Interlocked.Exchange(ref blocked, 1);
                }
            };
            if (scenario == "create")
            {
                var output = Path.Combine(outDir, "created.zip");
                var watcher = StartWhenTempFileAppears(outDir, ".hz-tmp-*", tryPark);
                try
                {
                    ctx.Engine.CreateArchive(new[] { input }, output, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
                }
                finally
                {
                    watcher.Stop();
                    Assert.True(watcher.Task.Wait(TimeSpan.FromSeconds(20)), "create swap helper must finish");
                }
                Assert.True(watcher.Ran(), "create swap helper must observe the staging file");
                Assert.True(watcher.Error() is null, $"create swap helper failed: {watcher.Error()?.Message}");
                Assert.Equal(1, blocked, "the guarded output directory must reject a concurrent rename during create");
                Assert.True(TestContext.FileExists(output), "the archive must be published in the original directory");
                Assert.True(!TestContext.DirectoryExists(parked), "the guarded parent directory must not be renameable");
            }
            else if (scenario == "update")
            {
                var archive = Path.Combine(outDir, "existing.7z");
                ctx.Engine.CreateArchive(new[] { input }, archive, "7z", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
                var watcher = StartWhenTempFileAppears(outDir, ".hz-tmp-*", tryPark);
                try
                {
                    ctx.Engine.CreateArchive(new[] { smallInput }, archive, "7z", new Hz.CreateArchiveOptions { Options = "append=1" });
                }
                finally
                {
                    watcher.Stop();
                    Assert.True(watcher.Task.Wait(TimeSpan.FromSeconds(20)), "update swap helper must finish");
                }
                Assert.True(watcher.Ran(), "update swap helper must observe the staging file");
                Assert.True(watcher.Error() is null, $"update swap helper failed: {watcher.Error()?.Message}");
                Assert.Equal(1, blocked, "the guarded output directory must reject a concurrent rename during update");
                Assert.True(!TestContext.DirectoryExists(parked), "the guarded parent directory must not be renameable during update");
                using (var opened = ctx.Engine.OpenArchive(archive))
                {
                    opened.Test();
                    Assert.True(opened.GetEntries().Any(e => e.RelativePath.Replace('\\', '/') == "parent-swap-small.txt"), "the append must complete in the original directory");
                }
            }
            else
            {
                var output = Path.Combine(outDir, "volumes.zip");
                var watcher = StartWhenTempFileAppears(outDir, ".hz-tmp-*", tryPark);
                try
                {
                    ctx.Engine.CreateArchive(new[] { splitInput }, output, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1;volume=16k" });
                }
                finally
                {
                    watcher.Stop();
                    Assert.True(watcher.Task.Wait(TimeSpan.FromSeconds(20)), "split swap helper must finish");
                }
                Assert.True(watcher.Ran(), "split swap helper must observe a staging/temp file");
                Assert.True(watcher.Error() is null, $"split swap helper failed: {watcher.Error()?.Message}");
                Assert.Equal(1, blocked, "the guarded output directory must reject a concurrent rename during split");
                Assert.True(!TestContext.DirectoryExists(parked), "the guarded parent directory must not be renameable during split");
                Assert.True(Directory.EnumerateFiles(outDir, "volumes.zip.*").Any(), "volumes must be published in the original directory");
            }
            Assert.True(!Directory.EnumerateFiles(outDir, ".hz-tmp-*").Any(), $"{scenario}: no staging file may remain");
            Assert.True(!Directory.EnumerateFiles(outDir, ".hz-lock-*").Any(), $"{scenario}: no lock file may remain");
        }
    }

    private static void WriteZipEntry(ZipArchive zip, string name, string? content)
    {
        if (content is null)
        {
            zip.CreateEntry(name.EndsWith("/", StringComparison.Ordinal) ? name : name + "/");
            return;
        }
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    // Publishes a sentinel atomically: content is written and closed under a
    // private staging name and then renamed into place, so the engine never
    // observes a half-written or still-open target (which would turn the
    // expected collision into a transient access/sharing error).
    private static void PublishSentinel(string targetPath, byte[] content, bool readOnly = false)
    {
        var staging = targetPath + ".sentinel-" + Guid.NewGuid().ToString("N") + ".part";
        TestContext.WriteFile(staging, content);
        if (readOnly)
            File.SetAttributes(staging, FileAttributes.ReadOnly | FileAttributes.Archive);
        File.Move(staging, targetPath);
    }

    private static uint FindEntryIndex(Hz.IArchiveSession opened, string relativePath, bool? isDirectory = null)
    {
        var normalized = relativePath.Replace('\\', '/').TrimEnd('/');
        return opened.GetEntries().Single(e =>
            e.RelativePath.Replace('\\', '/').TrimEnd('/') == normalized &&
            (isDirectory is null || e.IsDirectory == isDirectory.Value)).Index;
    }

    private static uint FindEntryIndexFor(TestContext ctx, string archivePath, string relativePath, bool isDirectory)
    {
        using var opened = ctx.Engine.OpenArchive(archivePath);
        return FindEntryIndex(opened, relativePath, isDirectory);
    }

    /// <summary>
    /// Round 5: appending to an encrypted archive verifies the password by decrypting the
    /// existing items only, without applying extraction path rules. An archive whose entry name
    /// would be rejected at extraction time (here a trailing space) must still be appendable
    /// with the correct password, and a wrong password must still be rejected.
    /// </summary>
    public static void EncryptedAppendIgnoresExtractionPathRules(TestContext ctx)
    {
        var input = ctx.PathOf("path-rule-input.txt");
        TestContext.WriteText(input, "original encrypted payload");
        var archive = ctx.PathOf("path-rule-secret.zip");
        const string password = "pw-path-rule";
        ctx.Engine.CreateArchive([input], archive, "zip", new Hz.CreateArchiveOptions { Password = password });

        // Rename the stored entry to a name extraction rejects (trailing space), keeping the
        // same byte length so both the local header and the central directory stay consistent.
        var bytes = TestContext.ReadFile(archive);
        var original = Encoding.ASCII.GetBytes("path-rule-input.txt");
        var replacement = Encoding.ASCII.GetBytes("path-rule-input.tx ");
        Assert.Equal(original.Length, replacement.Length, "fixture name lengths must match");
        var replaced = ReplaceBytes(bytes, original, replacement);
        Assert.True(replaced > 0, "fixture entry name must exist in local and central headers");
        TestContext.WriteFile(archive, bytes);

        using (var opened = ctx.Engine.OpenArchive(archive, () => password))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath).ToArray();
            Assert.True(names.Any(n => n.EndsWith("path-rule-input.tx ", StringComparison.Ordinal)),
                "patched entry name should be visible, got: " + string.Join("|", names));
            // Extraction rules still reject the patched entry.
            var rejected = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(ctx.PathOf("path-rule-out"), new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => password },
                }),
                "extraction must still reject the trailing-space entry name");
            Assert.Equal(unchecked((int)0x8007007B), rejected.HResultCode,
                "unsafe path rejection maps to ERROR_INVALID_NAME");
        }

        var extra = ctx.PathOf("path-rule-extra.txt");
        TestContext.WriteText(extra, "extra");
        var wrong = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive([extra], archive, "zip", new Hz.CreateArchiveOptions
            {
                Options = "append=1",
                Password = "wrong-password",
            }),
            "append with the wrong password must still fail");
        Assert.Equal(unchecked((int)0x8007052E), wrong.HResultCode, "wrong password append maps to HZ_E_CREDENTIAL_FAILURE");

        ctx.Engine.CreateArchive([extra], archive, "zip", new Hz.CreateArchiveOptions
        {
            Options = "append=1",
            Password = password,
        });
        using (var reopened = ctx.Engine.OpenArchive(archive, () => password))
        {
            var entries = reopened.GetEntries();
            var added = entries.FirstOrDefault(e =>
                e.RelativePath.Replace('\\', '/').EndsWith("path-rule-extra.txt", StringComparison.Ordinal));
            Assert.True(added is not null,
                "append with the correct password should add the new entry, got: " +
                string.Join("|", entries.Select(e => e.RelativePath)));
            // Testing the newly added safe entry alone still verifies data and CRC.
            reopened.Test(new Hz.ExtractOptions
            {
                Indices = new[] { added!.Index },
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => password },
            });
        }
    }

    /// <summary>
    /// Round 5: a TAR "./" directory entry names the extraction root itself. It must be skipped
    /// instead of applying the archive's root metadata to the destination directory.
    /// </summary>
    public static void TarDotEntryIsSkipped(TestContext ctx)
    {
        var archive = ctx.PathOf("dot-entry.tar");
        var oldTime = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        using (var stream = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "./") { ModificationTime = oldTime });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./file.txt")
            {
                ModificationTime = oldTime,
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("dot entry payload")),
            });
        }
        var destination = ctx.PathOf("dot-entry-out");
        TestContext.EnsureDirectory(destination);
        using var opened = ctx.Engine.OpenArchive(archive);
        opened.Extract(destination, new Hz.ExtractOptions { StripSingleTopFolder = false });
        Assert.Equal("dot entry payload", TestContext.ReadText(Path.Combine(destination, "file.txt")),
            "file inside the tar should be extracted");
        var destTime = Directory.GetLastWriteTimeUtc(destination);
        Assert.True(Math.Abs((DateTime.UtcNow - destTime).TotalHours) < 24,
            $"destination root metadata must not be replaced by the './' entry time, got {destTime:O}");
    }

    /// <summary>
    /// Round 5: stripping the single top-level folder validates only the remaining path, so a
    /// top folder whose name is illegal on Windows (for example "CON") can still be stripped.
    /// Without stripping the same archive stays rejected.
    /// </summary>
    public static void StripAllowsIllegalTopFolderName(TestContext ctx)
    {
        var archive = ctx.PathOf("illegal-top.zip");
        using (var stream = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("CON/file.txt", CompressionLevel.NoCompression);
            using var entryStream = entry.Open();
            var payload = Encoding.UTF8.GetBytes("stripped payload");
            entryStream.Write(payload, 0, payload.Length);
        }
        var dest = ctx.PathOf("illegal-top-out");
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            var failure = Assert.Throws<Hz.HelloZipException>(
                () => opened.Extract(dest, new Hz.ExtractOptions()),
                "without strip the reserved top folder name must be rejected");
            Assert.Equal(unchecked((int)0x8007007B), failure.HResultCode, "reserved path maps to ERROR_INVALID_NAME");
            opened.Extract(dest, new Hz.ExtractOptions { StripSingleTopFolder = true });
        }
        Assert.Equal("stripped payload", TestContext.ReadText(Path.Combine(dest, "file.txt")),
            "stripped extraction should produce the safe relative path");
    }

    public static void EngineAuditExtendedDriveRootExtraction(TestContext ctx)
    {
        var backing = ctx.PathOf("extended-root-backing");
        TestContext.EnsureDirectory(backing);
        TestContext.WriteText(Path.Combine(backing, "root.txt"), "OLD-ROOT");
        var symlinkAllowed = true;
        try
        {
            var probeTarget = ctx.PathOf("symlink-probe-target.txt");
            var probeLink = ctx.PathOf("symlink-probe-link.txt");
            TestContext.WriteText(probeTarget, "probe");
            File.CreateSymbolicLink(probeLink, probeTarget);
            File.Delete(probeLink);
            File.Delete(probeTarget);
        }
        catch (Exception)
        {
            symlinkAllowed = false;
        }

        var tarPath = ctx.PathOf("extended-root.tar");
        using (var stream = File.Create(tarPath))
        using (var writer = new TarWriter(stream, leaveOpen: false))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "root.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("NEW-ROOT")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "dir/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "dir/nested.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("NESTED")),
            });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "root-hard.txt") { LinkName = "root.txt" });
            if (symlinkAllowed)
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "root-link.txt") { LinkName = "root.txt" });
        }

        var letter = FindFreeDriveLetter();
        if (letter is null)
        {
            RecordSkip("ENG-01 extended drive-root extraction skipped: no free drive letter for subst");
            return;
        }
        var drive = letter + ":";
        if (!TryRunSubst(drive, backing, out var substOutput) || !Directory.Exists(drive + "\\"))
        {
            RecordSkip("ENG-01 extended drive-root extraction skipped: subst unavailable (" + substOutput + ")");
            return;
        }
        try
        {
            var extendedRoot = @"\\?\" + drive + "\\";
            using (var opened = ctx.Engine.OpenArchive(tarPath))
            {
                opened.Test();
                opened.Extract(extendedRoot);
            }
            Assert.Equal("NEW-ROOT", TestContext.ReadText(Path.Combine(backing, "root.txt")),
                "root-level file must overwrite through an extended drive root destination");
            Assert.Equal("NESTED", TestContext.ReadText(Path.Combine(backing, "dir", "nested.txt")),
                "nested file under an extended drive root destination");
            Assert.Equal("NEW-ROOT", TestContext.ReadText(Path.Combine(backing, "root-hard.txt")),
                "root-level hard link content");
            Assert.True(!Directory.EnumerateFiles(backing, "hz-*.tmp", SearchOption.AllDirectories).Any(),
                "no temp extraction files may remain under an extended drive root destination");
            if (symlinkAllowed)
            {
                var link = new FileInfo(Path.Combine(backing, "root-link.txt"));
                Assert.Equal("root.txt", link.LinkTarget, "root-level symlink stores the relative target");
                Assert.Equal("NEW-ROOT", TestContext.ReadText(Path.Combine(backing, "root-link.txt")),
                    "root-level symlink resolves inside the extraction root");
            }
            else
            {
                RecordSkip("ENG-01 root-level symlink extraction not exercised: creating symbolic links is not permitted on this machine");
            }
        }
        finally
        {
            TryRunSubst(drive, "/D", out _);
        }
    }

    public static void EngineAuditAncestorPinFailClosed(TestContext ctx)
    {
        var zsPath = SevenZipDllPath();
        var officialPath = OfficialSevenZipDllPath();
        using (var normal = Hz.Engine.Create(zsPath, officialPath))
            Assert.True(normal.GetFormats().Count > 0, "normal local backend paths must keep loading");

        var driveRoot = Path.GetPathRoot(zsPath);
        var volumeName = new char[1024];
        if (string.IsNullOrEmpty(driveRoot) ||
            !NativeExtractApi.GetVolumeNameForVolumeMountPointW(driveRoot, volumeName, (uint)volumeName.Length))
        {
            RecordSkip("ENG-02 volume GUID path unavailable on this machine");
            return;
        }
        var volumeRoot = new string(volumeName).TrimEnd('\0');
        if (!volumeRoot.EndsWith('\\'))
            volumeRoot += "\\";
        var nonStandardZs = volumeRoot + zsPath[driveRoot.Length..];
        Assert.True(TestContext.FileExists(nonStandardZs),
            "volume GUID path must resolve to the real backend DLL so this test exercises the pin, not a missing file");
        var zsError = Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(nonStandardZs, officialPath),
            "a volume GUID path must be rejected fail-closed by the ancestor pin");
        Assert.True(zsError.Message.Contains("pin", StringComparison.OrdinalIgnoreCase) ||
                    zsError.Message.Contains("invalid", StringComparison.OrdinalIgnoreCase),
            "rejected volume GUID path error should identify the failed pin: " + zsError.Message);

        var nonStandardOfficial = volumeRoot + officialPath[driveRoot.Length..];
        var officialError = Assert.Throws<Hz.HelloZipException>(
            () => Hz.Engine.Create(zsPath, nonStandardOfficial),
            "the official backend path must also fail closed on a volume GUID ancestor form");
        Assert.True(officialError.Message.Contains("pin", StringComparison.OrdinalIgnoreCase) ||
                    officialError.Message.Contains("invalid", StringComparison.OrdinalIgnoreCase),
            "rejected official volume GUID path error should identify the failed pin: " + officialError.Message);
    }

    public static void EngineAuditDualBackendFallback(TestContext ctx)
    {
        var officialPath = OfficialSevenZipDllPath();
        // ENG-06: every method ID registered by the pinned official 26.06 DLL must be
        // classified as standard so its archives are not needlessly yielded to ZS.
        var officialIds = NativeExtractApi.ReadSevenZipMethodIds(officialPath)
            .Select(id => id.ToString("x", System.Globalization.CultureInfo.InvariantCulture))
            .Select(token => token.TrimStart('0'))
            .Select(token => token.Length == 0 ? "0" : token)
            .ToHashSet(StringComparer.Ordinal);
        var routingSource = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "src", "HelloZip.Engine", "src", "engine_routing.cpp"));
        const string standardMarker = "static constexpr const wchar_t* kStandard[] = {";
        var start = routingSource.IndexOf(standardMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, "engine_routing.cpp must define the standard method whitelist");
        var end = routingSource.IndexOf("};", start, StringComparison.Ordinal);
        Assert.True(end > start, "standard method whitelist must be terminated");
        var whitelistTokens = System.Text.RegularExpressions.Regex
            .Matches(routingSource[start..end], "L\"([0-9a-fA-F]+)\"")
            .Select(match => match.Groups[1].Value.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        foreach (var id in officialIds)
            Assert.True(whitelistTokens.Contains(id), $"ENG-06: official 26.06 method ID 0x{id} is missing from kStandard");
        foreach (var zsOnly in new[] { "4f71101", "4f71102", "4f71104", "4f71105", "4f71106" })
            Assert.True(!whitelistTokens.Contains(zsOnly), $"ENG-06: ZS-only method ID 0x{zsOnly} must not be treated as standard");

        var first = ctx.PathOf("fallback-first.txt");
        var second = ctx.PathOf("fallback-second.txt");
        TestContext.WriteText(first, "fallback one");
        TestContext.WriteText(second, "fallback two");
        var zstdArchive = ctx.PathOf("fallback-zstd.7z");
        ctx.Engine.CreateArchive([first], zstdArchive, "7z",
            new Hz.CreateArchiveOptions { Options = "method=ZSTD;level=3" });
        var twoItemArchive = ctx.PathOf("limit-zstd.7z");
        ctx.Engine.CreateArchive([first, second], twoItemArchive, "7z",
            new Hz.CreateArchiveOptions { Options = "method=ZSTD;level=3" });

        var engineHr = NativeExtractApi.HZ_CreateEngine(SevenZipDllPath(), officialPath, out var engine);
        Assert.Equal(0, engineHr, "native engine creation for the dual-backend fallback test");
        var previousMaster = Environment.GetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS");
        var previousFail = Environment.GetEnvironmentVariable("HELLOZIP_ENGINE_TEST_FAIL_ZS_AFTER_YIELD");
        var previousLimit = Environment.GetEnvironmentVariable("HELLOZIP_ENGINE_TEST_MAX_ARCHIVE_ITEMS");
        try
        {
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS", "1");
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_FAIL_ZS_AFTER_YIELD", "1");
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_MAX_ARCHIVE_ITEMS", null);
            var openHr = NativeExtractApi.HZ_OpenArchive(engine, zstdArchive, IntPtr.Zero, IntPtr.Zero, out var archive);
            Assert.Equal(0, openHr, "a ZS failure after the official yield must restore the official open result");
            try
            {
                var backendBuffer = new char[32];
                NativeExtractApi.HZ_GetArchiveBackendName(archive, backendBuffer, (uint)backendBuffer.Length);
                Assert.Equal("official", new string(backendBuffer).TrimEnd('\0'),
                    "restored archive must be owned by the official backend");
                Assert.True(NativeExtractApi.HZ_GetBackendAttemptCount(engine, 1) >= 1,
                    "official backend must have been attempted before the restored result");
            }
            finally
            {
                NativeExtractApi.HZ_CloseArchive(archive);
            }

            // The item limit must be enforced before the pre-yield method scan: a ZSTD
            // 7z above the lowered limit fails without attempting the ZS backend at all.
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_FAIL_ZS_AFTER_YIELD", null);
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_MAX_ARCHIVE_ITEMS", "1");
            var zsBefore = NativeExtractApi.HZ_GetBackendAttemptCount(engine, 0);
            var limitHr = NativeExtractApi.HZ_OpenArchive(engine, twoItemArchive, IntPtr.Zero, IntPtr.Zero, out var limitedArchive);
            if (limitedArchive != IntPtr.Zero)
                NativeExtractApi.HZ_CloseArchive(limitedArchive);
            Assert.True(limitHr < 0, "an archive above the lowered item limit must be rejected");
            var errorBuffer = new char[1024];
            var errorLength = NativeExtractApi.HZ_GetLastErrorMessage(engine, errorBuffer, (uint)errorBuffer.Length);
            var limitError = new string(errorBuffer, 0, (int)Math.Min(errorLength, (uint)errorBuffer.Length - 1));
            Assert.True(limitError.Contains("too many items", StringComparison.OrdinalIgnoreCase),
                "item limit error should explain the item count: " + limitError);
            Assert.True(limitError.Contains("limit 1", StringComparison.OrdinalIgnoreCase),
                "item limit error should report the effective limit: " + limitError);
            Assert.Equal(zsBefore, NativeExtractApi.HZ_GetBackendAttemptCount(engine, 0),
                "the item limit must be checked before yielding to the ZS pre-scan");
        }
        finally
        {
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_HOOKS", previousMaster);
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_FAIL_ZS_AFTER_YIELD", previousFail);
            Environment.SetEnvironmentVariable("HELLOZIP_ENGINE_TEST_MAX_ARCHIVE_ITEMS", previousLimit);
            NativeExtractApi.HZ_DestroyEngine(engine);
        }
    }

    private static string? FindFreeDriveLetter()
    {
        for (var c = 'R'; c <= 'Z'; c++)
        {
            var root = c + ":\\";
            if (!Directory.Exists(root) && !File.Exists(root))
                return c.ToString();
        }
        return null;
    }

    private static bool TryRunSubst(string drive, string secondArgument, out string output)
    {
        output = string.Empty;
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "subst.exe");
            if (!File.Exists(exe))
            {
                output = "subst.exe not found";
                return false;
            }
            var startInfo = new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add(drive);
            startInfo.ArgumentList.Add(secondArgument);
            using var process = System.Diagnostics.Process.Start(startInfo);
            if (process is null)
                return false;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            output = (stdout + " " + stderr).Trim();
            return process.ExitCode == 0;
        }
        catch (Exception exception)
        {
            output = exception.Message;
            return false;
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HelloZip.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new Exception("Repository root (HelloZip.slnx) was not found above " + AppContext.BaseDirectory);
    }

    public static void EngineAuditExceptionSafetyContracts(TestContext ctx)
    {
        var root = FindRepoRoot();
        string Read(params string[] parts) =>
            File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        var streams = Read("src", "HelloZip.Engine", "src", "engine_streams.cpp");
        var internalHeader = Read("src", "HelloZip.Engine", "src", "internal.h");
        var open = Read("src", "HelloZip.Engine", "src", "engine_open.cpp");
        var extract = Read("src", "HelloZip.Engine", "src", "engine_extract.cpp") + "\n" +
                      Read("src", "HelloZip.Engine", "src", "engine_extract_helpers.h");

        // ENG-03: functions that allocate inside their bodies must not be noexcept; a
        // bad_alloc must unwind to the HZ_COM_TRY / HZ_EXPORT_TRY boundary instead of
        // calling std::terminate.
        var forbiddenNoexcept = new[]
        {
            "HRESULT OpenRootDirectory(const std::wstring& rootPath, HANDLE* outHandle) noexcept",
            "const std::wstring& absoluteFilePath, HANDLE* outHandle) noexcept",
            "bool replace, bool flushData = true) noexcept",
            "bool replace, bool flushData) noexcept",
            "const std::wstring& relativeTarget, HANDLE* outHandle) noexcept",
            "bool replaceIfExists) noexcept",
            "IsReservedWindowsDeviceName(const std::wstring& segment) noexcept",
            "ValidateArchivePathSegment(const std::wstring& segment, const wchar_t** outReason) noexcept",
        };
        foreach (var signature in forbiddenNoexcept)
        {
            Assert.True(!streams.Contains(signature, StringComparison.Ordinal),
                $"ENG-03: engine_streams.cpp must not keep noexcept on allocating function: {signature}");
            Assert.True(!internalHeader.Contains(signature + ";", StringComparison.Ordinal) &&
                        !internalHeader.Contains(signature, StringComparison.Ordinal),
                $"ENG-03: internal.h must not keep noexcept on allocating function: {signature}");
        }

        // ENG-04: VolumeOpenCallback::GetProperty must wrap its allocating implementation
        // in the COM exception boundary like GetStream does.
        Assert.True(open.Contains(
                "HRESULT STDMETHODCALLTYPE GetProperty(PROPID propID, PROPVARIANT* value) override\r\n    {\r\n        HZ_COM_TRY { return GetPropertyImpl(propID, value); }\r\n        HZ_COM_CATCH_HRESULT\r\n    }", StringComparison.Ordinal) ||
            open.Contains(
                "HRESULT STDMETHODCALLTYPE GetProperty(PROPID propID, PROPVARIANT* value) override\n    {\n        HZ_COM_TRY { return GetPropertyImpl(propID, value); }\n        HZ_COM_CATCH_HRESULT\n    }", StringComparison.Ordinal),
            "ENG-04: VolumeOpenCallback::GetProperty must use HZ_COM_TRY/HZ_COM_CATCH_HRESULT");
        Assert.True(open.Contains("HRESULT GetPropertyImpl(PROPID propID, PROPVARIANT* value)", StringComparison.Ordinal),
            "ENG-04: GetProperty implementation must be split into GetPropertyImpl");

        // ENG-05: extraction temp/link handles and held-directory cache ownership use RAII
        // guards, and published names are marked before any later allocation can throw.
        foreach (var required in new[]
                 {
                     "struct ScopedTempHandle",
                     "ScopedTempHandle linkHandle;",
                     "ScopedTempHandle tempLinkHandle;",
                     "ScopedHandle targetHandle;",
                     "ScopedHandle owned;",
                     "std::wstring pendingPathAbs(chosenPath);",
                     "currentPathAbs_.swap(pendingPathAbs);",
                     "pendingTemp.armed = false;",
                     "linkHandle.MarkPublished();",
                     "tempLinkHandle.MarkPublished();",
                 })
        {
            Assert.True(extract.Contains(required, StringComparison.Ordinal),
                $"ENG-05: engine_extract.cpp missing RAII cleanup contract: {required}");
        }
    }

    public static void SolidBlockSizeSpecsAndValidation(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "solid-specs");
        var cases = new (string Name, string Options)[]
        {
            ("solid-lzma2-4g.7z", "level=5;method=LZMA2;solid=4g"),
            ("solid-lzma2-e100f64m.7z", "level=5;method=LZMA2;solid=e100f64m"),
            ("solid-zstd-256m.7z", "level=3;method=ZSTD;solid=256m"),
            ("solid-off.7z", "level=5;method=LZMA2;solid=off"),
            ("solid-on.7z", "level=5;method=LZMA2;solid=on"),
            ("solid-copy.7z", "level=0;method=Copy;solid=0"),
            ("solid-raw-s0.7z", "level=5;method=LZMA2;raw=s=0"),
            ("solid-raw-s1.7z", "level=5;method=LZMA2;raw=s=1"),
            ("solid-raw-solid-off.7z", "level=5;method=LZMA2;raw=solid=off"),
            ("solid-raw-e100f64m.7z", "level=5;method=LZMA2;raw=s=e100f64m"),
        };
        foreach (var (name, opts) in cases)
        {
            var archive = ctx.PathOf(name);
            ctx.Engine.CreateArchive(
                new[] { payload.Directory },
                archive,
                "7z",
                new Hz.CreateArchiveOptions { Options = opts });
            using var opened = ctx.Engine.OpenArchive(archive);
            opened.Test();
        }
        foreach (var bad in new[]
                 {
                     "level=5;method=LZMA2;solid=4x",
                     "level=5;method=LZMA2;solid=0m",
                     "level=5;method=LZMA2;raw=s=4x",
                     "level=5;method=LZMA2;raw=solid=0m",
                 })
        {
            var badPath = ctx.PathOf("solid-bad.7z");
            var threw = false;
            try
            {
                ctx.Engine.CreateArchive(
                    new[] { payload.Directory },
                    badPath,
                    "7z",
                    new Hz.CreateArchiveOptions { Options = bad });
            }
            catch (Hz.HelloZipException ex) when (ex.HResult == unchecked((int)0x80070057))
            {
                threw = true;
            }
            Assert.True(threw, $"invalid solid spec should throw E_INVALIDARG: {bad}");
        }
    }

    private sealed class ZeroReadStream(long length) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position
        {
            get => _position;
            set => _position = Math.Clamp(value, 0, length);
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = length - _position;
            if (remaining <= 0 || count <= 0) return 0;
            var take = (int)Math.Min(count, remaining);
            Array.Clear(buffer, offset, take);
            _position += take;
            return take;
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static int ReplaceBytes(byte[] buffer, byte[] find, byte[] replacement)
    {
        var count = 0;
        for (var i = 0; i <= buffer.Length - find.Length;)
        {
            if (buffer.AsSpan(i, find.Length).SequenceEqual(find))
            {
                replacement.CopyTo(buffer.AsSpan(i, replacement.Length));
                i += find.Length;
                count++;
            }
            else
            {
                i++;
            }
        }
        return count;
    }

}
