using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HelloZip.Core.Utilities;
using Hz = HelloZip.Core;

namespace HelloZip.Engine.Tests;

internal static class WorkerEngineTests
{
    public static void CallbacksZoneAndBatches(TestContext ctx)
    {
        var input = ctx.PathOf("worker-callbacks-input");
        TestContext.WriteText(Path.Combine(input, "alpha.txt"), "alpha callback content");
        TestContext.WriteText(Path.Combine(input, "beta.txt"), "beta callback content");
        var archive = ctx.PathOf("worker-callbacks.zip");
        ctx.Engine.CreateArchive([input], archive, "zip");

        // Mark the archive on NTFS with a Zone.Identifier stream. On non-NTFS this write would fail;
        // the test temp directory is expected to be on the local NTFS system volume.
        var zoneText = "[ZoneTransfer]\r\nZoneId=3\r\nZoneUrl=about:internet\r\n";
        File.WriteAllText(archive + ":Zone.Identifier", zoneText, Encoding.ASCII);
        Assert.True(ZoneIdHelper.ReadZoneStream(archive) is { Length: > 0 }, "test archive should carry a Zone.Identifier stream");

        var committed = new List<string>();
        var committedLock = new object();
        var progressCount = 0;
        var destination = ctx.PathOf("worker-callbacks-out");
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            opened.Extract(destination, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Progress = _ => Interlocked.Increment(ref progressCount),
                    FileCommitted = path =>
                    {
                        lock (committedLock) committed.Add(path);
                        // Host-side Zone.Identifier propagation in the synchronous callback proves
                        // the worker waits for the acknowledgement before the next commit.
                        _ = ZoneIdHelper.PropagateToFiles(archive, [path], 1);
                    },
                },
            });
        }
        Assert.True(progressCount > 0, "worker progress notifications should reach the host");
        Assert.Equal(2, committed.Count, "FileCommitted should report exactly the two regular files");
        foreach (var path in committed)
        {
            Assert.True(File.Exists(path), $"committed path should exist: {path}");
            var zone = ZoneIdHelper.ReadZoneStream(path);
            Assert.True(zone is not null && Encoding.ASCII.GetString(zone).Contains("ZoneId=3", StringComparison.Ordinal),
                $"host callback should propagate Zone.Identifier to '{path}'");
        }

        var batchInput = ctx.PathOf("worker-batch-input");
        TestContext.EnsureDirectory(batchInput);
        for (var i = 0; i < 530; i++)
            TestContext.WriteText(Path.Combine(batchInput, $"file-{i:D4}.txt"), $"batch item {i}");
        var batchArchive = ctx.PathOf("worker-batch.zip");
        ctx.Engine.CreateArchive([batchInput], batchArchive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=2" });
        using (var opened = ctx.Engine.OpenArchive(batchArchive))
        {
            Assert.True(opened.Count > Hz.Worker.WorkerProtocol.EntryBatchSize,
                "batched archive must exceed one fixed entry batch");
            var entries = opened.GetEntries();
            Assert.Equal(opened.Count, entries.Count, "all batches should be reassembled in host order");
            Assert.True(entries.Any(e => !e.IsDirectory && e.RelativePath.Replace('\\', '/').EndsWith("file-0000.txt", StringComparison.Ordinal)),
                "first batch should include the first file");
            Assert.True(entries.Any(e => !e.IsDirectory && e.RelativePath.Replace('\\', '/').EndsWith("file-0529.txt", StringComparison.Ordinal)),
                "later batch should include the last file");
        }
    }

    public static void CrashAndRecover(TestContext ctx)
    {
        var worker = ctx.Engine as Hz.Worker.WorkerEngine;
        Assert.True(worker is not null, "worker crash test must run against WorkerEngine");
        if (worker is null) return;
        var input = ctx.PathOf("worker-crash-input.bin");
        var bytes = new byte[8 * 1024 * 1024];
        new Random(20261225).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);
        var archive = ctx.PathOf("worker-crash.zip");
        ctx.Engine.CreateArchive([input], archive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        var originalPid = worker.WorkerProcessId;
        Assert.True(originalPid > 0, "worker process id should be available");

        using var control = new Hz.ArchiveControl();
        control.Pause();
        using var opened = ctx.Engine.OpenArchive(archive);
        var destination = ctx.PathOf("worker-crash-out");
        var task = Task.Run(() => opened.Extract(destination, new Hz.ExtractOptions { Control = control }));
        Thread.Sleep(250);
        Assert.True(!task.IsCompleted, "paused worker extraction should remain blocked before the kill");
        using (var process = Process.GetProcessById(originalPid))
        {
            process.Kill();
            Assert.True(process.WaitForExit(5000), "test should be able to kill the worker process");
        }

        var error = Assert.Throws<Hz.HelloZipException>(() =>
        {
            var completed = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15))).GetAwaiter().GetResult();
            Assert.True(completed == task, "pending extraction should fail promptly after worker kill");
            task.GetAwaiter().GetResult();
        }, "killed worker should surface as HelloZipException on the host");
        Assert.True(error.Message.Contains("工作进程", StringComparison.Ordinal), "crash error should identify the worker process: " + error.Message);
        Assert.True(error.Message.Contains("异常退出", StringComparison.Ordinal) ||
                    error.Message.Contains("连接异常中断", StringComparison.Ordinal),
            "crash error should explain the unexpected termination: " + error.Message);
        control.Resume();

        // The same host engine lazily starts a fresh worker and continues with a normal archive.
        using (var recovered = ctx.Engine.OpenArchive(archive))
        {
            // Disposing the pre-crash session must not close a new archive that happens to have
            // the same worker-local ordinal. Host-allocated archive ids are unique across restarts.
            opened.Dispose();
            recovered.Test();
            var recoveredOut = ctx.PathOf("worker-recovered-out");
            recovered.Extract(recoveredOut, new Hz.ExtractOptions { Control = control });
            TestContext.SequenceEqual(bytes, TestContext.ReadFile(Path.Combine(recoveredOut, "worker-crash-input.bin")),
                "archive extraction after worker recovery");
        }
        var newPid = worker.WorkerProcessId;
        Assert.True(newPid > 0 && newPid != originalPid, "a fresh worker process should be running after recovery");
    }

    public static void HostExitLeavesNoOrphan(TestContext ctx)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "HelloZip.Engine.Tests.exe");
        Assert.True(File.Exists(helper), $"test host helper should exist: {helper}");
        var pidFile = ctx.PathOf("orphan-worker.pid");
        var info = new ProcessStartInfo(helper)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        info.ArgumentList.Add("--worker-orphan-host");
        info.ArgumentList.Add(pidFile);
        info.ArgumentList.Add(Program.FindWorkerExecutable());
        using var host = Process.Start(info) ?? throw new Exception("could not start orphan-host helper");
        Assert.True(host.WaitForExit(20000), "orphan-host helper did not exit");
        var helperError = host.StandardError.ReadToEnd();
        Assert.Equal(0, host.ExitCode, "orphan-host helper should exit cleanly after writing its pid: " + helperError);
        Assert.True(File.Exists(pidFile), "orphan-host helper should write the worker process id");
        var workerPid = int.Parse(File.ReadAllText(pidFile).Trim());
        Assert.True(workerPid > 0, "worker pid should be positive");

        var gone = false;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                using var worker = Process.GetProcessById(workerPid);
                if (worker.HasExited) { gone = true; break; }
            }
            catch (ArgumentException)
            {
                gone = true;
                break;
            }
            Thread.Sleep(100);
        }
        Assert.True(gone, $"worker process {workerPid} remained alive after its host exited abruptly");
    }

    public static void DisposeUnblocksPendingOperation(TestContext ctx)
    {
        var engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
        var input = ctx.PathOf("worker-dispose-input.bin");
        var bytes = new byte[4 * 1024 * 1024];
        new Random(77).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);
        var archive = ctx.PathOf("worker-dispose.zip");
        engine.CreateArchive([input], archive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=1" });
        using var control = new Hz.ArchiveControl();
        control.Pause();
        var opened = engine.OpenArchive(archive);
        var task = Task.Run(() => opened.Extract(
            ctx.PathOf("worker-dispose-out"), new Hz.ExtractOptions { Control = control }));
        try
        {
            Thread.Sleep(200);
            Assert.True(!task.IsCompleted, "paused extraction should still be waiting before Dispose");
            engine.Dispose();
            var completed = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).GetAwaiter().GetResult();
            Assert.True(completed == task, "a pending worker operation must be released when its engine is disposed");
            var error = Assert.Throws<Hz.HelloZipException>(() => task.GetAwaiter().GetResult(),
                "disposed worker should fail its pending operation with HelloZipException");
            Assert.True(error.Message.Contains("关闭", StringComparison.Ordinal),
                "dispose error should explain that the worker was closed: " + error.Message);
        }
        finally
        {
            control.Resume();
            opened.Dispose();
            engine.Dispose();
        }
    }

    public static void AuditRound1WorkerHardening(TestContext ctx)
    {
        var workerExe = Program.FindWorkerExecutable();
        var zsDll = Path.Combine(AppContext.BaseDirectory, "engine", "7z.dll");
        var officialDll = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");

        // 1. Disposing a pre-crash session must not swallow pendingFault or spawn a fresh worker.
        using (var we = new Hz.Worker.WorkerEngine(workerExe))
        {
            var input = ctx.PathOf("w-fault.txt");
            TestContext.WriteText(input, "fault check");
            var archive = ctx.PathOf("w-fault.zip");
            we.CreateArchive([input], archive, "zip");
            var staleSession = we.OpenArchive(archive);
            var pid1 = we.WorkerProcessId;
            using (var proc = Process.GetProcessById(pid1))
            {
                proc.Kill();
                Assert.True(proc.WaitForExit(5000), "worker kill should complete");
            }
            Thread.Sleep(200);
            staleSession.Dispose();
            Assert.Equal(0, we.WorkerProcessId, "disposing stale session must not spawn a new worker");
            var crashError = Assert.Throws<Hz.HelloZipException>(() => we.OpenArchive(archive),
                "next operation after idle worker crash must still report the crash");
            Assert.True(crashError.Message.Contains("异常退出", StringComparison.Ordinal) ||
                        crashError.Message.Contains("连接异常中断", StringComparison.Ordinal),
                "crash message preserved: " + crashError.Message);
            // Retry succeeds cleanly on a new worker.
            using var recovered = we.OpenArchive(archive);
            Assert.True(we.WorkerProcessId > 0 && we.WorkerProcessId != pid1, "fresh worker started on retry");
        }

        // 2. Relative OverwriteDecision.Rename resolves against host CWD, never the worker directory.
        using (var we = new Hz.Worker.WorkerEngine(workerExe))
        {
            var input = ctx.PathOf("w-rename.txt");
            TestContext.WriteText(input, "new renamed data");
            var archive = ctx.PathOf("w-rename.zip");
            we.CreateArchive([input], archive, "zip");
            var outDir = ctx.PathOf("w-rename-out");
            TestContext.EnsureDirectory(outDir);
            TestContext.WriteText(Path.Combine(outDir, "w-rename.txt"), "existing");
            var relName = "host-cwd-" + Guid.NewGuid().ToString("N")[..8] + ".txt";
            var prevCwd = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = outDir;
                using var opened = we.OpenArchive(archive);
                opened.Extract(outDir, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = _ => new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, relName),
                    },
                });
                Assert.True(File.Exists(Path.Combine(outDir, relName)), "relative rename must land in host CWD");
                Assert.True(!File.Exists(Path.Combine(Path.GetDirectoryName(workerExe)!, relName)),
                    "relative rename must never write into worker binary directory");
            }
            finally
            {
                Environment.CurrentDirectory = prevCwd;
            }
        }

        // 3. Invalid archiveId=0 rejected BEFORE opening native archive (no file-handle leak).
        var pipeName = "HelloZip.Test." + Guid.NewGuid().ToString("N");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var psi = new ProcessStartInfo(workerExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.Environment["HELLOZIP_WORKER_TOKEN"] = token;
        using var proc2 = Process.Start(psi) ?? throw new Exception("could not start worker directly");
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            using var frames = new Hz.Worker.JsonFrameStream(pipe);
            frames.WriteAsync(new { type = "request", id = 1, method = "hello", @params = new { protocolVersion = 1, token } }).GetAwaiter().GetResult();
            _ = frames.ReadAsync().GetAwaiter().GetResult();
            frames.WriteAsync(new { type = "request", id = 2, method = "createEngine", @params = new { zsPath = zsDll, officialPath = officialDll } }).GetAwaiter().GetResult();
            _ = frames.ReadAsync().GetAwaiter().GetResult();

            var src = ctx.PathOf("w-leak.txt");
            TestContext.WriteText(src, "leak check");
            var arc = ctx.PathOf("w-leak.zip");
            frames.WriteAsync(new { type = "request", id = 3, method = "createArchive", @params = new { inputs = new[] { src }, output = arc, format = "zip" } }).GetAwaiter().GetResult();
            _ = frames.ReadAsync().GetAwaiter().GetResult();

            frames.WriteAsync(new { type = "request", id = 4, method = "openArchive", @params = new { path = arc, askPassword = false, archiveId = 0 } }).GetAwaiter().GetResult();
            var bad = frames.ReadAsync().GetAwaiter().GetResult();
            Assert.True(bad.HasValue && bad.Value.GetProperty("ok").ValueKind == JsonValueKind.False,
                "archiveId=0 must be rejected");
            using (var exclusive = new FileStream(arc, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(exclusive.Length > 0, "archive file must not remain locked after rejected openArchive");
            }
            frames.WriteAsync(new { type = "request", id = 5, method = "shutdown", @params = new { } }).GetAwaiter().GetResult();
            _ = frames.ReadAsync().GetAwaiter().GetResult();
            Assert.True(proc2.WaitForExit(5000), "worker should exit cleanly after shutdown");
        }
        finally
        {
            try { if (!proc2.HasExited) proc2.Kill(true); } catch { }
        }
    }

    /// <summary>
    /// HZ-17: a request whose locally serialized JSON frame exceeds the 16 MiB protocol limit is
    /// a caller error (E_INVALIDARG). It must not be treated as a transport fault, must not kill
    /// or restart the healthy worker, and the same worker must keep serving requests.
    /// </summary>
    public static void OversizedFrameKeepsWorkerAlive(TestContext ctx)
    {
        var worker = ctx.Engine as Hz.Worker.WorkerEngine;
        Assert.True(worker is not null, "oversized request test must run against WorkerEngine");
        if (worker is null) return;
        var input = ctx.PathOf("worker-oversized-input.txt");
        TestContext.WriteText(input, "oversized options check");
        var archive = ctx.PathOf("worker-oversized.7z");
        var originalPid = worker.WorkerProcessId;
        Assert.True(originalPid > 0, "worker process id should be available before the oversized request");

        var oversizedOptions = new string('a', Hz.Worker.WorkerProtocol.MaxFrameBytes + 1024 * 1024);
        var error = Assert.Throws<Hz.HelloZipException>(() =>
            ctx.Engine.CreateArchive([input], archive, "7z", new Hz.CreateArchiveOptions { Options = oversizedOptions }),
            "a request frame over 16 MiB must surface as HelloZipException");
        Assert.Equal(unchecked((int)0x80070057), error.HResultCode,
            "oversized local frame must be reported as E_INVALIDARG");
        Assert.True(error.Message.Contains("16 MiB", StringComparison.Ordinal) || error.Message.Contains("过大", StringComparison.Ordinal),
            "oversized frame error should explain the protocol limit: " + error.Message);
        Assert.True(!File.Exists(archive), "the rejected oversized request must not create an archive");
        Assert.True(error.Message.Contains("工作进程", StringComparison.Ordinal),
            "error should name the worker request rather than a dead connection: " + error.Message);

        // Same healthy process, no fault, no restart.
        Assert.Equal(originalPid, worker.WorkerProcessId,
            "oversized local request must not kill, fault or restart the healthy worker");
        var formats = ctx.Engine.GetFormats();
        Assert.True(formats.Count > 0, "GetFormats must succeed after the oversized request was rejected");
        Assert.Equal(originalPid, worker.WorkerProcessId, "GetFormats must be served by the original worker process");

        var recoveredArchive = ctx.PathOf("worker-oversized-recovered.zip");
        ctx.Engine.CreateArchive([input], recoveredArchive, "zip");
        Assert.True(File.Exists(recoveredArchive), "normal archive creation still works on the surviving worker");
        using var opened = ctx.Engine.OpenArchive(recoveredArchive);
        opened.Test();
        Assert.Equal(originalPid, worker.WorkerProcessId, "follow-up archive operations reuse the original worker");
    }

    /// <summary>
    /// HZ-10 / CORE-R01: killing the worker while a plain (non-overwrite, non-append, non-volume)
    /// 7z creation is in progress must never leave a half-written archive under the final output
    /// name. The host reports the crash and the engine recovers with a fresh worker.
    /// </summary>
    public static void KillDuringPlainCreateLeavesNoFinalPartial(TestContext ctx)
    {
        var worker = ctx.Engine as Hz.Worker.WorkerEngine;
        Assert.True(worker is not null, "worker kill test must run against WorkerEngine");
        if (worker is null) return;

        var bytes = new byte[64 * 1024 * 1024];
        new Random(20261226).NextBytes(bytes);
        var input = ctx.PathOf("worker-kill-create-input.bin");
        TestContext.WriteFile(input, bytes);
        var archive = ctx.PathOf("worker-kill-create.7z");
        var archiveDir = Path.GetDirectoryName(archive)!;
        var originalPid = worker.WorkerProcessId;
        Assert.True(originalPid > 0, "worker process id should be available before the kill");

        // High level + single thread keeps the worker busy long enough to kill it mid-write.
        var createTask = Task.Run(() => ctx.Engine.CreateArchive(
            [input], archive, "7z", new Hz.CreateArchiveOptions { Options = "level=9;threads=1" }));

        // Wait until an in-progress output exists beside the final path and already has bytes.
        // With staged creation this is a temporary sibling (never the final name); if the final
        // name itself appeared, the assertions below will catch that regression after the kill.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        string? inProgress = null;
        while (DateTime.UtcNow < deadline && !createTask.IsCompleted)
        {
            inProgress = Directory.EnumerateFiles(archiveDir, Path.GetFileName(archive) + "*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(path =>
                {
                    try { return new FileInfo(path).Length > 0; }
                    catch { return false; }
                });
            if (inProgress is not null) break;
            Thread.Sleep(5);
        }
        Assert.True(inProgress is not null && !createTask.IsCompleted,
            "creation should be in progress with a staged output receiving data before the kill");

        using (var process = Process.GetProcessById(originalPid))
        {
            process.Kill();
            Assert.True(process.WaitForExit(5000), "test should be able to kill the worker process");
        }

        var error = Assert.Throws<Hz.HelloZipException>(() =>
        {
            var completed = Task.WhenAny(createTask, Task.Delay(TimeSpan.FromSeconds(15))).GetAwaiter().GetResult();
            Assert.True(completed == createTask, "pending creation should fail promptly after the worker is killed");
            createTask.GetAwaiter().GetResult();
        }, "a worker killed during archive creation must surface as HelloZipException");
        Assert.True(error.Message.Contains("工作进程", StringComparison.Ordinal),
            "kill error should identify the worker process: " + error.Message);
        Assert.True(error.Message.Contains("异常退出", StringComparison.Ordinal) ||
                    error.Message.Contains("连接异常中断", StringComparison.Ordinal),
            "kill error should explain the unexpected termination: " + error.Message);

        // The final archive name must never hold a half-written archive after the kill.
        Assert.True(!File.Exists(archive),
            "killed plain 7z creation must not leave a partial archive under the final output name");
        Assert.True(inProgress!.StartsWith(archive, StringComparison.OrdinalIgnoreCase),
            "the in-progress output should be a sibling of the final path: " + inProgress);

        // Recovery: the same host engine lazily starts a fresh worker and serves new operations.
        var formats = ctx.Engine.GetFormats();
        Assert.True(formats.Count > 0, "worker should recover and answer GetFormats after the kill");
        var newPid = worker.WorkerProcessId;
        Assert.True(newPid > 0 && newPid != originalPid, "a fresh worker process should be running after recovery");
        var smallInput = ctx.PathOf("worker-kill-create-small.txt");
        TestContext.WriteText(smallInput, "after worker recovery");
        var recoveredArchive = ctx.PathOf("worker-kill-create-recovered.zip");
        ctx.Engine.CreateArchive([smallInput], recoveredArchive, "zip");
        Assert.True(File.Exists(recoveredArchive), "archive creation after worker recovery should succeed");
        using var opened = ctx.Engine.OpenArchive(recoveredArchive);
        opened.Test();
        Assert.True(worker.WorkerProcessId == newPid, "recovered operations should stay on the fresh worker");
    }

    /// <summary>
    /// R2-CORE-02: 512 entries with 32,700-character ASCII names serialize to about 16.8 MB in
    /// one getEntries response, above the 16 MiB frame limit. The server must split the batch by
    /// a conservative byte budget, the host must reassemble all entries across the non-empty
    /// batches, and the same healthy worker process must survive.
    /// </summary>
    public static void LongNameEntriesAreChunked(TestContext ctx)
    {
        var worker = ctx.Engine as Hz.Worker.WorkerEngine;
        Assert.True(worker is not null, "long-name entries test must run against WorkerEngine");
        if (worker is null) return;

        const int entryCount = 512;
        const int nameLength = 32700;
        var archivePath = ctx.PathOf("worker-longnames.zip");
        var expectedNames = new HashSet<string>(StringComparer.Ordinal);
        using (var stream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            for (var i = 0; i < entryCount; i++)
            {
                var suffix = "-" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".txt";
                var name = new string((char)('a' + (i % 26)), nameLength - suffix.Length) + suffix;
                expectedNames.Add(name);
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                using var entryStream = entry.Open();
                entryStream.WriteByte((byte)(i & 0xFF));
            }
        }
        Assert.True(new FileInfo(archivePath).Length > 30L * 1024 * 1024,
            "fixture ZIP should be about 33 MB (local + central headers for 512 long names)");

        // Prove the fixture is a real trigger: one unbudgeted 512-entry batch would exceed 16 MiB.
        var unbudgetedEntries = expectedNames.Select((name, i) => new Hz.EntryInfo(
            (uint)i, name, false, false, 0, 0, false, 1, 1, 0)).ToList();
        var unbudgetedFrame = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "response",
            id = 1,
            ok = true,
            result = new Hz.Worker.WorkerEntryBatch { Entries = unbudgetedEntries, Total = entryCount },
        }, Hz.Worker.WorkerProtocol.JsonOptions);
        Assert.True(unbudgetedFrame.Length > Hz.Worker.WorkerProtocol.MaxFrameBytes,
            $"unbudgeted 512-entry batch must exceed the 16 MiB frame limit (got {unbudgetedFrame.Length} bytes)");

        var originalPid = worker.WorkerProcessId;
        Assert.True(originalPid > 0, "worker process id should be available before GetEntries");
        using (var opened = ctx.Engine.OpenArchive(archivePath))
        {
            Assert.Equal(entryCount, opened.Count, "archive count reflects all long-name entries");
            var entries = opened.GetEntries();
            Assert.Equal(entryCount, entries.Count, "all long-name entries are returned across budgeted batches");
            var actualNames = new HashSet<string>(entries.Select(e => e.RelativePath), StringComparer.Ordinal);
            Assert.True(actualNames.SetEquals(expectedNames), "long-name entry paths match the archive exactly (no truncation/duplication)");
            Assert.True(entries.Select(e => e.Index).Distinct().Count() == entryCount, "entry indices are unique and complete");
            Assert.True(entries.All(e => !e.IsDirectory && e.RelativePath.Length == nameLength),
                "all returned entries are regular files with full-length names");
        }
        Assert.Equal(originalPid, worker.WorkerProcessId, "getEntries over long-name entries must not kill or restart the worker");
        Assert.True(ctx.Engine.GetFormats().Count > 0, "the same worker keeps serving requests after long-name GetEntries");

        // A tiny archive with just a few very long names also works.
        var smallArchive = ctx.PathOf("worker-longnames-small.zip");
        using (var stream = new FileStream(smallArchive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            for (var i = 0; i < 3; i++)
            {
                var entry = zip.CreateEntry(new string('z', 32000) + "-" + i + ".bin", CompressionLevel.NoCompression);
                using var entryStream = entry.Open();
                entryStream.WriteByte(1);
            }
        }
        using (var small = ctx.Engine.OpenArchive(smallArchive))
        {
            Assert.Equal(3, small.Count, "small long-name archive count");
            Assert.Equal(3, small.GetEntries().Count, "small long-name archive entries");
        }
        Assert.Equal(originalPid, worker.WorkerProcessId, "worker survives both long-name archives");
    }

    /// <summary>
    /// R2-CORE-02 write-loop isolation: a response whose serialized frame exceeds 16 MiB must
    /// fail only its own request with a small E_INVALIDARG error response. The worker must stay
    /// connected, keep answering later requests, and exit cleanly on shutdown.
    /// A raw client sends an unknown method name of almost 16 MiB: the resulting "Unknown worker
    /// method '<name>'" error frame would be just over the limit and used to kill the worker.
    /// </summary>
    public static void OversizedResponseIsolated(TestContext ctx)
    {
        var workerExe = Program.FindWorkerExecutable();
        var pipeName = "HelloZip.Test." + Guid.NewGuid().ToString("N");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var psi = new ProcessStartInfo(workerExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.Environment["HELLOZIP_WORKER_TOKEN"] = token;
        using var proc = Process.Start(psi) ?? throw new Exception("could not start worker directly");
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            using var frames = new Hz.Worker.JsonFrameStream(pipe);
            frames.WriteAsync(new { type = "request", id = 1, method = "hello", @params = new { protocolVersion = 1, token } }).GetAwaiter().GetResult();
            var hello = frames.ReadAsync().GetAwaiter().GetResult();
            Assert.True(hello.HasValue && hello.Value.GetProperty("ok").ValueKind == JsonValueKind.True, "raw worker hello must succeed");

            // Request frame is sized to exactly the 16 MiB limit; the resulting error response
            // (which repeats the method name plus a longer envelope) is slightly over the limit.
            var requestOverhead = JsonSerializer.SerializeToUtf8Bytes(
                new { type = "request", id = 2, method = "", @params = new { } },
                Hz.Worker.WorkerProtocol.JsonOptions).Length;
            var hugeMethod = new string('a', Hz.Worker.WorkerProtocol.MaxFrameBytes - requestOverhead);
            frames.WriteAsync(new { type = "request", id = 2, method = hugeMethod, @params = new { } }).GetAwaiter().GetResult();
            var oversizedReply = frames.ReadAsync().GetAwaiter().GetResult();
            var oversized = oversizedReply ?? throw new Exception("oversized response must be replaced by a small error frame, not a closed connection");
            Assert.True(oversized.GetProperty("type").GetString() == "response", "oversized fallback is a response frame");
            Assert.Equal(2L, oversized.GetProperty("id").GetInt64(), "oversized fallback keeps the request id");
            Assert.True(oversized.GetProperty("ok").ValueKind == JsonValueKind.False, "oversized fallback reports ok:false");
            var fallbackError = oversized.GetProperty("error");
            Assert.Equal(unchecked((int)0x80070057), fallbackError.GetProperty("hresult").GetInt32(),
                "oversized response is reported as E_INVALIDARG for that request");
            var fallbackMessage = fallbackError.GetProperty("message").GetString() ?? string.Empty;
            Assert.True(fallbackMessage.Contains("16 MiB", StringComparison.Ordinal) && fallbackMessage.Contains("超过", StringComparison.Ordinal),
                "oversized fallback message explains the 16 MiB frame limit: " + fallbackMessage);
            Assert.True(!proc.HasExited, "worker must remain alive after rejecting an oversized response");

            // The writer loop continues with later frames on the same connection.
            frames.WriteAsync(new { type = "request", id = 3, method = "doesNotExistAfterOversize", @params = new { } }).GetAwaiter().GetResult();
            var followUp = frames.ReadAsync().GetAwaiter().GetResult();
            var follow = followUp ?? throw new Exception("worker still answers requests after an oversized response");
            Assert.Equal(3L, follow.GetProperty("id").GetInt64(), "follow-up response id");
            Assert.True(follow.GetProperty("ok").ValueKind == JsonValueKind.False, "follow-up unknown method is a normal error response");
            Assert.Equal(unchecked((int)0x80004001), follow.GetProperty("error").GetProperty("hresult").GetInt32(),
                "follow-up request gets its own normal E_NOTIMPL error, not the oversized fallback");

            frames.WriteAsync(new { type = "request", id = 4, method = "shutdown", @params = new { } }).GetAwaiter().GetResult();
            var shutdownReply = frames.ReadAsync().GetAwaiter().GetResult();
            Assert.True(shutdownReply.HasValue && shutdownReply.Value.GetProperty("ok").ValueKind == JsonValueKind.True,
                "worker acknowledges shutdown on the same healthy transport");
            Assert.True(proc.WaitForExit(5000), "worker exits cleanly after shutdown");
            Assert.Equal(0, proc.ExitCode, "worker exit code is 0 (no transport-fatal write failure)");
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        }
    }

    /// <summary>
    /// R2-N4 worker path: overwrite RENAME destinations are resolved against the host current
    /// directory only when the RAW leaf is valid. Path.GetFullPath strips trailing dots/spaces
    /// ("trail." -> "trail"), which used to hide the invalid name from the engine and create
    /// "trail". Raw unsafe leaves (absolute and relative) must be rejected with E_INVALIDARG by
    /// the worker engine, leaving the original target untouched and creating no renamed file.
    /// </summary>
    public static void OverwriteRenameRawLeafValidation(TestContext ctx)
    {
        var worker = ctx.Engine as Hz.Worker.WorkerEngine;
        Assert.True(worker is not null, "overwrite RENAME leaf test must run against WorkerEngine");
        if (worker is null) return;
        var input = ctx.PathOf("payload.txt");
        TestContext.WriteText(input, "NEW-CONTENT");
        var archive = ctx.PathOf("worker-rename-leaf.zip");
        ctx.Engine.CreateArchive([input], archive, "zip");
        var dest = ctx.PathOf("worker-rename-leaf-out");
        TestContext.EnsureDirectory(dest);
        var target = Path.Combine(dest, "payload.txt");

        var badCases = new List<(string Label, string RenamePath)>
        {
            ("trailing dot absolute", Path.Combine(dest, "trail.")),
            ("trailing space absolute", Path.Combine(dest, "trail ")),
            ("trailing dot+space absolute", Path.Combine(dest, "trail. ")),
            ("reserved CON absolute", Path.Combine(dest, "CON")),
            ("reserved NUL.txt absolute", Path.Combine(dest, "NUL.txt")),
            ("ADS absolute", Path.Combine(dest, "evil.txt") + ":Zone.Identifier"),
            ("wildcard star absolute", Path.Combine(dest, "wild*.txt")),
            ("wildcard question absolute", Path.Combine(dest, "wild?.txt")),
            ("trailing separator absolute", Path.Combine(dest, "ok-name") + "\\"),
            ("trailing dot relative", "trail-rel."),
            ("trailing space relative", "trail-rel "),
            ("reserved CON relative", "CON"),
        };
        foreach (var (label, badPath) in badCases)
        {
            TestContext.WriteText(target, "OLD-CONTENT");
            var failure = Assert.Throws<Hz.HelloZipException>(() =>
            {
                using var opened = ctx.Engine.OpenArchive(archive);
                opened.Extract(dest, new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        Overwrite = _ => new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, badPath),
                    },
                });
            }, $"RENAME to unsafe leaf must be rejected through the worker ({label}): '{badPath}'");
            Assert.Equal(unchecked((int)0x80070057), failure.HResultCode,
                $"{label}: unsafe rename leaf maps to E_INVALIDARG");
            Assert.True(failure.Message.Contains("unsafe rename destination", StringComparison.Ordinal),
                $"{label}: error must mention the unsafe rename destination, got: {failure.Message}");
            Assert.Equal("OLD-CONTENT", TestContext.ReadText(target), $"{label}: original target untouched");
            Assert.True(!File.Exists(Path.Combine(dest, "trail")) && !File.Exists(Path.Combine(dest, "trail ")),
                $"{label}: no trailing-dot/space alias such as 'trail' was created");
            Assert.True(!File.Exists(Path.Combine(dest, "trail-rel")) && !File.Exists(Path.Combine(dest, "CON")),
                $"{label}: no normalized renamed file was created");
            var remaining = Directory.EnumerateFileSystemEntries(dest).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.True(remaining.Length == 1 && remaining[0] == "payload.txt",
                $"{label}: destination contains only the original target, got: {string.Join("|", remaining)}");
        }
        Assert.True(worker.WorkerProcessId > 0, "worker stays alive after all rejected RENAME requests");

        // A valid rename destination still works through the same worker.
        TestContext.WriteText(target, "OLD-CONTENT");
        var renamed = Path.Combine(dest, "renamed-ok.txt");
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            opened.Extract(dest, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = _ => new Hz.OverwriteDecision(Hz.OverwriteAction.Rename, renamed),
                },
            });
        }
        Assert.Equal("OLD-CONTENT", TestContext.ReadText(target), "valid RENAME leaves original target untouched");
        Assert.Equal("NEW-CONTENT", TestContext.ReadText(renamed), "valid RENAME writes the new content to the chosen path");
        Assert.True(worker.WorkerProcessId > 0, "worker stays alive after valid RENAME");
    }
}
