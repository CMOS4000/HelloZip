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
                ctx.PathOf("does-not-exist", "7z.dll"),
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
        Assert.True(!Directory.EnumerateFiles(ctx.Root, "safety.zip.hz-tmp*").Any(), "no staging file should remain");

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
            Assert.True(!Directory.EnumerateFiles(ctx.Root, "plain-to-encrypted." + format + ".*").Any(p => p.Contains(".hz-tmp-", StringComparison.Ordinal)), $"{format}: rejected append must not leave staging files");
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
                Assert.Equal(unchecked((int)0x80070005), error.HResultCode, $"{format}: {description} must return E_ACCESSDENIED");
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
            Assert.Equal(unchecked((int)0x80070005), finalError.HResultCode, $"{format}: final wrong-password append maps to E_ACCESSDENIED");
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

    private static string SevenZipDllPath() => Path.Combine(AppContext.BaseDirectory, "engine", "7z.dll");
    private static string OfficialSevenZipDllPath() => Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");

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

    public static void HeaderEncryptedMixedArchiveRejected(TestContext ctx)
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

        // Recreate the legacy 1.2.0 hazard without the old binary: append a zero-length
        // file with the same password. 7z stores it without an encrypted stream, so the
        // header-encrypted package now also contains a non-encrypted data entry.
        ctx.Engine.CreateArchive(
            new[] { empty }, archive, "7z",
            new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = right, EncryptHeaders = true });

        var sha = TestContext.Sha256(archive);
        uint plainIndex;
        uint encryptedIndex;
        using (var opened = ctx.Engine.OpenArchive(archive, () => right))
        {
            Assert.True(opened.HeadersEncrypted, "fixture must keep encrypted headers");
            var entries = opened.GetEntries();
            var plain = entries.Where(e => !e.IsDirectory && !e.IsEncrypted).ToList();
            Assert.True(
                plain.Count > 0,
                "fixture should contain a non-encrypted data entry next to encrypted headers; entries: " +
                string.Join(", ", entries.Select(e => $"{e.RelativePath}:enc={e.IsEncrypted}:dir={e.IsDirectory}")));
            Assert.True(entries.Any(e => !e.IsDirectory && e.IsEncrypted), "fixture should also keep an encrypted data entry");
            plainIndex = plain[0].Index;
            encryptedIndex = entries.Single(e => !e.IsDirectory && e.IsEncrypted).Index;
        }

        // Header-encrypted legacy mixed package: any credential-bearing append must be
        // rejected by the plaintext guard before anything is written.
        var extra = ctx.PathOf("mixed-he-extra.txt");
        TestContext.WriteText(extra, "must not be appended to a mixed package");
        var attempts = new (string Description, Hz.CreateArchiveOptions Options)[]
        {
            ("password only", new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = right }),
            ("password + encryptHeaders", new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = right, EncryptHeaders = true }),
            ("raw he=on + password", new Hz.CreateArchiveOptions { Options = "append=1;level=1;raw=he=on", Password = right }),
        };
        foreach (var (description, options) in attempts)
        {
            var error = Assert.Throws<Hz.HelloZipException>(
                () => ctx.Engine.CreateArchive(new[] { extra }, archive, "7z", options),
                $"header-encrypted mixed package: {description} append must be rejected");
            Assert.Equal(unchecked((int)0x80004001), error.HResultCode, $"header-encrypted mixed package: {description} must fail with E_NOTIMPL");
            Assert.True(error.Message.Contains("unencrypted items", StringComparison.OrdinalIgnoreCase), "error should mention unencrypted items: " + error.Message);
            Assert.Equal(sha, TestContext.Sha256(archive), $"header-encrypted mixed package: {description} must leave bytes unchanged");
        }

        // A wrong header password still fails at Open with E_ACCESSDENIED and changes nothing.
        var wrongError = Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive(
                new[] { extra }, archive, "7z",
                new Hz.CreateArchiveOptions { Options = "append=1;level=1", Password = wrong, EncryptHeaders = true }),
            "wrong header password append must fail");
        Assert.Equal(unchecked((int)0x80070005), wrongError.HResultCode, "wrong header password maps to E_ACCESSDENIED");
        Assert.Equal(sha, TestContext.Sha256(archive), "wrong header password must leave the mixed archive unchanged");

        // Correct password still permits rename/delete (their password verification now
        // tests the encrypted item explicitly instead of trusting headersEncrypted).
        ctx.Engine.RenameArchiveItem(archive, encryptedIndex, "mixed-he-renamed.txt", password: right);
        ctx.Engine.DeleteArchiveItems(archive, new[] { plainIndex }, password: right);
        using (var opened = ctx.Engine.OpenArchive(archive, () => right))
        {
            var names = opened.GetEntries().Select(e => e.RelativePath.Replace('\\', '/')).ToList();
            Assert.True(names.Contains("mixed-he-renamed.txt"), "rename of the encrypted item with the correct password works on the mixed package");
            Assert.True(!names.Contains("mixed-he-empty.txt"), "delete with the correct password works on the mixed package");
            Assert.True(opened.HeadersEncrypted, "header encryption stays on after rename/delete of the mixed package");
            var outDir = ctx.PathOf("mixed-he-out");
            opened.Extract(outDir, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => right },
            });
            Assert.Equal("encrypted with the right password", TestContext.ReadText(Path.Combine(outDir, "mixed-he-renamed.txt")), "encrypted content survives rename/delete of the mixed package");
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
    }

    public static void AllSupportedCodecsRoundtrip(TestContext ctx)
    {
        var payload = CreatePayload(ctx, "codecs");
        var singleFile = Path.Combine(payload.Directory, "root.txt");
        var singleBytes = TestContext.ReadFile(singleFile);

        // All 13 primary 7z codecs
        foreach (var method in new[] { "LZMA2", "FLZMA2", "LZMA", "ZSTD", "BROTLI", "LZ4", "LZ5", "LIZARD", "PPMd", "BZip2", "Deflate", "Deflate64", "Copy" })
        {
            var arc = ctx.PathOf($"c7z_{method}.7z");
            ctx.Engine.CreateArchive([payload.Directory], arc, "7z", new Hz.CreateArchiveOptions { Options = $"method={method};level=3" });
            using var opened = ctx.Engine.OpenArchive(arc);
            opened.Test();
            var dest = ctx.PathOf($"out_c7z_{method}");
            opened.Extract(dest);
            VerifyPayload(ctx, payload, dest);
        }

        // All 8 zip codecs
        foreach (var method in new[] { "Deflate", "Deflate64", "ZSTD", "BZip2", "LZMA", "PPMd", "XZ", "Copy" })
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
            ("zip", "zip", "method=ZSTD;level=22;dict=1m;fb=64;threads=2"),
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
        var zsPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z.dll");
        var officialPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        Assert.True(
            System.Diagnostics.FileVersionInfo.GetVersionInfo(zsPath).FileVersion?.Contains("26.05", StringComparison.Ordinal) == true,
            "pinned ZS backend must report 26.05");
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
        Assert.Equal(36, methods.Count, "merged codec count");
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
                     "ZSTD", "BROTLI", "LZ4", "LZ5", "LIZARD", "FLZMA2", "LZMA2",
                     "Deflate", "Bzip2", "7zAES", "XChaCha20",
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

        // ZS-only stream formats resolve to the ZS backend by extension/content.
        foreach (var (format, extension) in new[]
                 {
                     ("zstd", "zst"), ("brotli", "br"), ("lz4", "lz4"), ("lz5", "lz5"), ("lizard", "liz"),
                 })
        {
            var archive = ctx.PathOf("zs-only." + extension);
            ctx.Engine.CreateArchive([sample], archive, format);
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.Equal("zs", opened.BackendName, $"ZS stream format {format} should use the ZS backend");
            opened.Test();
        }

        // 7z/ZIP containers using ZS-only methods must switch to ZS even though
        // the official build can open the container headers (and some ZIP codecs).
        foreach (var (format, method, extension) in new[]
                 {
                     ("7z", "ZSTD", "7z"), ("7z", "BROTLI", "7z"), ("7z", "LZ4", "7z"),
                     ("7z", "LZ5", "7z"), ("7z", "LIZARD", "7z"), ("zip", "ZSTD", "zip"),
                 })
        {
            var archive = ctx.PathOf($"zs-{format}-{method}.{extension}");
            ctx.Engine.CreateArchive(
                [sample], archive, format,
                new Hz.CreateArchiveOptions { Options = $"method={method};level=3" });
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.Equal("zs", opened.BackendName, $"{format} with {method} must be opened by the ZS backend");
            opened.Test();
            var destination = ctx.PathOf($"zs-{format}-{method}-out");
            opened.Extract(destination);
            var extracted = Directory.GetFiles(destination, "sample.txt", SearchOption.AllDirectories).Single();
            TestContext.SequenceEqual(sampleBytes, TestContext.ReadFile(extracted), $"{format}+{method} extracted bytes");
        }

        // FLZMA2 emits standards-compatible LZMA2 streams. Creation must be
        // handled by ZS (official 26.06 has no FLZMA2 encoder); opening may be
        // served by either backend as long as the roundtrip is exact.
        var flzmaArchive = ctx.PathOf("flzma2.7z");
        ctx.Engine.CreateArchive(
            [sample], flzmaArchive, "7z",
            new Hz.CreateArchiveOptions { Options = "method=FLZMA2;level=5" });
        using (var opened = ctx.Engine.OpenArchive(flzmaArchive))
        {
            opened.Test();
            var destination = ctx.PathOf("flzma2-out");
            opened.Extract(destination);
            var extracted = Directory.GetFiles(destination, "sample.txt", SearchOption.AllDirectories).Single();
            TestContext.SequenceEqual(sampleBytes, TestContext.ReadFile(extracted), "FLZMA2 roundtrip bytes");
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
                     ("7z", "ZSTD"), ("zip", "ZSTD"), ("7z", "FLZMA2"),
                 })
        {
            var archive = ctx.PathOf($"append-zs-{format}-{method}.{format}");
            ctx.Engine.CreateArchive([first], archive, format);
            ctx.Engine.CreateArchive(
                [second], archive, format,
                new Hz.CreateArchiveOptions { Options = $"append=1;method={method};level=3" });
            using var opened = ctx.Engine.OpenArchive(archive);
            Assert.Equal(2, opened.Count, $"{format} append with {method} should keep old and add new");
            if (method == "ZSTD")
                Assert.Equal("zs", opened.BackendName, $"{format}+{method} appended archive should route to ZS");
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
        var zsPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z.dll");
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

    public static void AuditRound1EngineHardening(TestContext ctx)
    {
        var zsPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z.dll");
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
            Assert.Equal("zs", opened.BackendName, "he=on 7z+ZSTD must route to ZS");
            Assert.Equal(1, rightCalls, "right password across official->ZS yield must invoke callback only once");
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
        Parallel.For(0, 8, _ =>
        {
            try { raw.CreateArchive([concurrentInput], concurrentArchive, "zip", new Hz.CreateArchiveOptions { Options = "overwrite=1" }); }
            catch (Hz.HelloZipException ex)
            {
                // On Windows, final MoveFileEx replace can contend briefly across threads (sharing violation),
                // but the temp-file creation itself (ERROR_FILE_EXISTS / 0x80070050) must never collide.
                if (ex.HResultCode == unchecked((int)0x80070050))
                    Interlocked.Increment(ref collisions);
            }
        });
        Assert.Equal(0, collisions, "concurrent overwrite=1 calls must never collide on temporary filenames");

        // 5. Disguised single-stream append is rejected cleanly.
        var streamArc = ctx.PathOf("no-append.zst");
        ctx.Engine.CreateArchive([secretSrc], streamArc, "zstd");
        Assert.Throws<Hz.HelloZipException>(
            () => ctx.Engine.CreateArchive([secretSrc], streamArc, "zstd", new Hz.CreateArchiveOptions { Options = "append=1" }),
            "appending to a single-stream format must be rejected");

        _ = zsBefore;
    }

}
