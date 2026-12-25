using System.Diagnostics;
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
}
