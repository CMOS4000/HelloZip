using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Runtime.InteropServices;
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

        // Batched committed paths (FileCommittedSynchronous = false) must still arrive before
        // Extract returns; the worker chunks them into a few notifications instead of one
        // synchronous host round trip per file.
        var batchedDestination = ctx.PathOf("worker-batch-committed-out");
        var batchedCommitted = new List<string>();
        using (var opened = ctx.Engine.OpenArchive(batchArchive))
        {
            opened.Extract(batchedDestination, new Hz.ExtractOptions
            {
                FileCommittedSynchronous = false,
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Progress = _ => { },
                    FileCommitted = path =>
                    {
                        lock (batchedCommitted) batchedCommitted.Add(path);
                    },
                },
            });
        }
        Assert.Equal(530, batchedCommitted.Count,
            "batched FileCommitted must deliver every committed path before Extract returns");
        Assert.True(batchedCommitted.All(File.Exists),
            "every batched committed path must exist after extraction");

        // WORKER-01/03 regressions folded into this registered worker test (the test runner's
        // test table lives in Engine.Tests/Program.cs, outside this file's change scope).
        RunSubStep("batch committed heartbeat", () => AssertBatchCommittedWithoutProgressStaysAlive(ctx));
        RunSubStep("sync committed failure", () => AssertSynchronousCommittedFailureIsNotSwallowed(ctx));
        RunSubStep("mutation heartbeat", () => AssertHeartbeatCoversNoProgressMutationPhases(ctx));
        RunSubStep("responded request drain", () => AssertRespondedRequestDrainDoesNotKillWorker(ctx));
        RunSubStep("dispose cancelled drain", () => AssertDisposeCancelsRespondedButUndrainedRequest(ctx));
    }

    private static void RunSubStep(string name, Action action)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            action();
        }
        catch (Exception exception)
        {
            watch.Stop();
            throw new InvalidOperationException(
                $"sub-step '{name}' failed after {watch.ElapsedMilliseconds} ms: {exception.Message}", exception);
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
        var destination = ctx.PathOf("worker-dispose-out");
        TestContext.EnsureDirectory(destination);
        // Pre-create the target so extraction deterministically reaches a host overwrite
        // callback, which proves the request is in flight before Dispose (a fixed sleep is
        // racy on loaded CI runners).
        TestContext.WriteText(Path.Combine(destination, "worker-dispose-input.bin"), "existing");
        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var opened = engine.OpenArchive(archive);
        var task = Task.Run(() => opened.Extract(destination, new Hz.ExtractOptions
        {
            Callbacks = new Hz.ArchiveCallbacks
            {
                Overwrite = _ =>
                {
                    entered.Set();
                    gate.Wait(5000);
                    return new Hz.OverwriteDecision(Hz.OverwriteAction.Skip);
                },
            },
        }));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)),
                "extraction should reach the host overwrite callback before Dispose");
            Assert.True(!task.IsCompleted, "in-flight extraction should still be waiting before Dispose");
            var disposeElapsed = Stopwatch.StartNew();
            engine.Dispose();
            disposeElapsed.Stop();
            Assert.True(disposeElapsed.Elapsed < TimeSpan.FromSeconds(3),
                $"engine.Dispose must be bounded even while the worker is busy (took {disposeElapsed.Elapsed.TotalSeconds:0.0}s)");
            var completed = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).GetAwaiter().GetResult();
            Assert.True(completed == task, "a pending worker operation must be released when its engine is disposed");
            var error = Assert.Throws<Hz.HelloZipException>(() => task.GetAwaiter().GetResult(),
                "disposed worker should fail its pending operation with HelloZipException");
            Assert.True(error.Message.Contains("关闭", StringComparison.Ordinal),
                "dispose error should explain that the worker was closed: " + error.Message);
        }
        finally
        {
            gate.Set();
            opened.Dispose();
            engine.Dispose();
        }
    }

    public static void StartupHandshakeDeadline(TestContext ctx)
    {
        // A worker that accepts the pipe and reads the hello frame but never answers must not
        // block WorkerEngine startup forever. The shared startup deadline has to fire, surface a
        // clear error, and terminate the silent child process.
        var originalTimeout = Hz.Worker.WorkerConnection.StartupTimeout;
        var originalFlag = Environment.GetEnvironmentVariable("HELLOZIP_TEST_SILENT_HANDSHAKE");
        var originalPidFile = Environment.GetEnvironmentVariable("HELLOZIP_TEST_SILENT_PIDFILE");
        var pidFile = ctx.PathOf("worker-silent-handshake.pid");
        var elapsed = Stopwatch.StartNew();
        Exception? failure = null;
        Hz.Worker.WorkerEngine? silent = null;
        try
        {
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_SILENT_HANDSHAKE", "1");
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_SILENT_PIDFILE", pidFile);
            Hz.Worker.WorkerConnection.StartupTimeout = TimeSpan.FromSeconds(1.5);
            silent = new Hz.Worker.WorkerEngine(
                Environment.ProcessPath ?? throw new InvalidOperationException("test process path is unavailable"));
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            elapsed.Stop();
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_SILENT_HANDSHAKE", originalFlag);
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_SILENT_PIDFILE", originalPidFile);
            Hz.Worker.WorkerConnection.StartupTimeout = originalTimeout;
        }
        try
        {
            Assert.True(failure is Hz.HelloZipException,
                $"a silent handshake must fail as HelloZipException, got: {failure?.GetType().Name ?? "success"}");
            Assert.Equal(unchecked((int)0x80004005), ((Hz.HelloZipException)failure!).HResultCode,
                "silent handshake failure maps to the worker-start error code");
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(9),
                $"startup must respect the deadline instead of hanging (elapsed {elapsed.Elapsed.TotalSeconds:0.0}s)");
            Assert.True(failure!.Message.Contains("startup", StringComparison.OrdinalIgnoreCase) ||
                        failure.Message.Contains("握手", StringComparison.Ordinal),
                $"startup failure should mention startup/handshake, got: {failure.Message}");
            Assert.True(File.Exists(pidFile), "the silent fake worker should have recorded its pid");
            var pid = int.Parse(File.ReadAllText(pidFile).Trim());
            var gone = false;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (proc.HasExited) { gone = true; break; }
                }
                catch (ArgumentException)
                {
                    gone = true;
                    break;
                }
                Thread.Sleep(100);
            }
            Assert.True(gone, $"silent worker {pid} must be terminated after the startup deadline");
        }
        finally
        {
            silent?.Dispose();
        }
    }

    public static void LanguageSyncWithWorker(TestContext ctx)
    {
        var previous = Hz.CoreText.IsEnglish;
        try
        {
            Hz.CoreText.IsEnglish = false;
            using var engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
            var formats = engine.GetFormats();
            Assert.True(formats.Count > 0, "formats available in Chinese mode");
            Hz.CoreText.IsEnglish = true;
            var englishFormats = engine.GetFormats();
            Assert.True(englishFormats.Count > 0, "formats available after switching the worker language");
            Hz.CoreText.IsEnglish = false;
            var chineseFormats = engine.GetFormats();
            Assert.True(chineseFormats.Count > 0, "formats available after switching back");
        }
        finally
        {
            Hz.CoreText.IsEnglish = previous;
        }
        var hostError = Assert.Throws<Hz.HelloZipException>(() =>
        {
            Hz.CoreText.IsEnglish = true;
            try
            {
                using var missing = new Hz.Worker.WorkerEngine(ctx.PathOf("missing-worker.exe"));
            }
            finally
            {
                Hz.CoreText.IsEnglish = false;
            }
        }, "missing worker surfaces an error");
        Assert.True(hostError.Message.Contains("Isolated engine worker not found", StringComparison.Ordinal),
            "host worker errors follow CoreText in English mode: " + hostError.Message);
    }

    public static void AuditRound1WorkerHardening(TestContext ctx)
    {
        var workerExe = Program.FindWorkerExecutable();
        var zsDll = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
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
            // The staged file is armed with delete disposition, so its directory-entry length
            // stays 0 while it is delete-pending; detect it by name and let the worker write
            // for a short moment before killing it mid-compression.
            inProgress = Directory.EnumerateFiles(archiveDir, ".hz-tmp-*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault();
            if (inProgress is not null)
            {
                Thread.Sleep(100);
                break;
            }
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
        Assert.True(!Directory.EnumerateFiles(archiveDir, ".hz-tmp-*", SearchOption.TopDirectoryOnly).Any(),
            "delete-on-close staging must leave no .hz-tmp-* temp file after the worker is killed");
        Assert.True(string.Equals(Path.GetDirectoryName(inProgress)!, archiveDir, StringComparison.OrdinalIgnoreCase),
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

    /// <summary>
    /// Round 5: malformed frames (non-string type/method, invalid JSON value kinds) must be
    /// ignored or rejected without terminating the worker's transport loop.
    /// </summary>
    public static void MalformedFramesDoNotKillWorker(TestContext ctx)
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

            // IPC-01: non-Object roots and invalid JSON frames are ignored without faulting the
            // transport; the frame length prefix has already been consumed so the stream stays aligned.
            WriteRawFrame(pipe, "[]");
            WriteRawFrame(pipe, "42");
            WriteRawFrame(pipe, "null");
            WriteRawFrame(pipe, "{\"broken\":");
            // Non-string "type" is ignored; the transport stays usable.
            frames.WriteAsync(new { type = 123 }).GetAwaiter().GetResult();
            // Non-string "method" is ignored as well.
            frames.WriteAsync(new { type = "request", id = 2, method = true, @params = new { } }).GetAwaiter().GetResult();
            frames.WriteAsync(new { type = "request", id = 3, method = "doesNotExistAfterMalformed", @params = new { } }).GetAwaiter().GetResult();
            var reply = frames.ReadAsync().GetAwaiter().GetResult();
            var response = reply ?? throw new Exception("worker must stay alive after malformed frames");
            Assert.Equal(3L, response.GetProperty("id").GetInt64(), "the next valid request is answered normally");
            Assert.True(response.GetProperty("ok").ValueKind == JsonValueKind.False, "unknown method still reports an error response");
            Assert.True(!proc.HasExited, "worker process must remain alive");

            frames.WriteAsync(new { type = "request", id = 4, method = "shutdown", @params = new { } }).GetAwaiter().GetResult();
            var shutdown = frames.ReadAsync().GetAwaiter().GetResult();
            Assert.True(shutdown.HasValue && shutdown.Value.GetProperty("ok").ValueKind == JsonValueKind.True,
                "worker acknowledges shutdown after malformed frames");
            Assert.True(proc.WaitForExit(5000), "worker exits cleanly");
            Assert.Equal(0, proc.ExitCode, "worker exit code is 0");
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        }
    }

    private static void WriteRawFrame(Stream stream, string payload)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        var length = BitConverter.GetBytes(bytes.Length);
        stream.Write(length, 0, length.Length);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    /// <summary>
    /// IPC-01 host side: malformed worker frames (non-Object JSON roots and invalid JSON) must be
    /// dropped by WorkerConnection's read loop without faulting or tearing down the transport.
    /// </summary>
    public static void HostIgnoresMalformedWorkerFrames(TestContext ctx)
    {
        var previous = Environment.GetEnvironmentVariable("HELLOZIP_TEST_MALFORMED_FRAMES");
        var enginePath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        Hz.Worker.WorkerEngine? fake = null;
        try
        {
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_MALFORMED_FRAMES", "1");
            fake = new Hz.Worker.WorkerEngine(Environment.ProcessPath!, enginePath, officialPath);
            var formats = fake.GetFormats();
            Assert.Equal(0, formats.Count, "host reads the valid response after ignoring malformed frames");
            Assert.True(fake.WorkerProcessId > 0, "host connection remains usable after malformed worker frames");
        }
        finally
        {
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_MALFORMED_FRAMES", previous);
            fake?.Dispose();
        }
    }

    /// <summary>
    /// IPC-02/IPC-03: a raw client that starts a long createArchive without controlId and then
    /// closes the pipe must make the worker cancel the in-flight local control, stop promptly,
    /// exit cleanly and remove its delete-on-close staging temp file.
    /// </summary>
    public static void WorkerTransportCloseCancelsLocalControl(TestContext ctx)
    {
        var workerExe = Program.FindWorkerExecutable();
        var zsDll = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialDll = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        var input = ctx.PathOf("close-cancel-input.bin");
        var bytes = new byte[32 * 1024 * 1024];
        new Random(20261228).NextBytes(bytes);
        TestContext.WriteFile(input, bytes);
        var archive = ctx.PathOf("close-cancel-output.7z");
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
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect(5000);
                using var frames = new Hz.Worker.JsonFrameStream(pipe);
                frames.WriteAsync(new { type = "request", id = 1, method = "hello", @params = new { protocolVersion = 1, token } }).GetAwaiter().GetResult();
                var hello = frames.ReadAsync().GetAwaiter().GetResult();
                Assert.True(hello.HasValue && hello.Value.GetProperty("ok").ValueKind == JsonValueKind.True, "raw worker hello must succeed");
                frames.WriteAsync(new { type = "request", id = 2, method = "createEngine", @params = new { zsPath = zsDll, officialPath = officialDll } }).GetAwaiter().GetResult();
                var engineReply = frames.ReadAsync().GetAwaiter().GetResult();
                Assert.True(engineReply.HasValue && engineReply.Value.GetProperty("ok").ValueKind == JsonValueKind.True, "raw worker createEngine must succeed");
                // No controlId: the worker must create and register a local active control.
                frames.WriteAsync(new
                {
                    type = "request",
                    id = 3,
                    method = "createArchive",
                    @params = new { inputs = new[] { input }, output = archive, format = "7z", options = "level=9;threads=1" },
                }).GetAwaiter().GetResult();
                var deadline = DateTime.UtcNow.AddSeconds(30);
                string? inProgress = null;
                while (DateTime.UtcNow < deadline && !proc.HasExited)
                {
                    // A delete-pending staging file has length 0 in the directory entry; detect
                    // it by name and give the worker a moment to enter the compression loop.
                    inProgress = Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*", SearchOption.TopDirectoryOnly)
                        .FirstOrDefault();
                    if (inProgress is not null)
                    {
                        Thread.Sleep(100);
                        break;
                    }
                    Thread.Sleep(5);
                }
                Assert.True(inProgress is not null, "createArchive without controlId should create a staged temp output before the pipe closes");
            }
            finally
            {
                pipe.Dispose();
            }
            Assert.True(proc.WaitForExit(15000), "closing the pipe must cancel the local control and let the worker exit promptly");
            Assert.Equal(0, proc.ExitCode, "worker exits cleanly after transport close cancellation");
            Assert.True(!File.Exists(archive), "cancelled createArchive must not publish a final archive");
            Assert.True(!Directory.EnumerateFiles(ctx.Root, ".hz-tmp-*", SearchOption.TopDirectoryOnly).Any(),
                "cancelled createArchive must remove its delete-on-close staging temp file");
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        }
    }

    /// <summary>
    /// The host inactivity deadline must not kill a worker that is legitimately silent because the
    /// host is driving the wait: (1) a password prompt answered after longer than the timeout, and
    /// (2) an extraction paused longer than the timeout. Both used to be misreported as an
    /// unresponsive worker and terminated.
    /// </summary>
    /// <summary>
    /// A request without progress notifications (computeFileHash) must still be bounded: a
    /// worker wedged inside native code is killed and the caller receives a timeout error.
    /// </summary>
    public static void SilentRequestTimeoutKillsWedgedWorker(TestContext ctx)
    {
        var originalTimeout = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalFlag = Environment.GetEnvironmentVariable("HELLOZIP_TEST_STALL_SILENT_REQUEST");
        var enginePath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialPath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        var input = ctx.PathOf("stall-silent-input.bin");
        TestContext.WriteFile(input, new byte[64 * 1024]);
        Hz.Worker.WorkerEngine? stalled = null;
        Hz.HelloZipException? error = null;
        var elapsed = Stopwatch.StartNew();
        try
        {
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_STALL_SILENT_REQUEST", "1");
            Hz.Worker.WorkerConnection.SilentRequestTimeout = TimeSpan.FromMilliseconds(700);
            stalled = new Hz.Worker.WorkerEngine(
                Environment.ProcessPath ?? throw new InvalidOperationException("test process path is unavailable"),
                enginePath, officialPath);
            try
            {
                stalled.ComputeFileHash(input, HashKind.Sha256);
            }
            catch (Hz.HelloZipException exception)
            {
                error = exception;
            }
        }
        finally
        {
            elapsed.Stop();
            Environment.SetEnvironmentVariable("HELLOZIP_TEST_STALL_SILENT_REQUEST", originalFlag);
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalTimeout;
            stalled?.Dispose();
        }
        Assert.True(error is not null, "a wedged silent request must fail with HelloZipException instead of hanging");
        Assert.Equal(unchecked((int)0x800705B4), error!.HResultCode, "silent request timeout maps to the liveness timeout HRESULT");
        Assert.True(error.Message.Contains("无响应", StringComparison.Ordinal),
            "timeout error should explain that the worker stopped responding: " + error.Message);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(6),
            $"silent request timeout must fire promptly (elapsed {elapsed.Elapsed.TotalSeconds:0.0}s)");
    }

    /// <summary>
    /// A worker callback (overwrite decision) whose host handler never answers must not block
    /// the single worker executor forever: the worker's callback wait times out and aborts.
    /// </summary>
    public static void HostCallbackWaitIsBounded(TestContext ctx)
    {
        var originalEnv = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS");
        var input = ctx.PathOf("callback-timeout-input.txt");
        TestContext.WriteText(input, "callback timeout payload");
        var archive = ctx.PathOf("callback-timeout.zip");
        ctx.Engine.CreateArchive([input], archive, "zip");
        var destination = ctx.PathOf("callback-timeout-out");
        TestContext.EnsureDirectory(destination);
        TestContext.WriteText(Path.Combine(destination, "callback-timeout-input.txt"), "existing content");

        using var gate = new ManualResetEventSlim(false);
        Hz.Worker.WorkerEngine? engine = null;
        Exception? failure = null;
        var elapsed = Stopwatch.StartNew();
        try
        {
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", "600");
            engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", originalEnv);
            using var opened = engine.OpenArchive(archive);
            var task = Task.Run(() => opened.Extract(destination, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = _ =>
                    {
                        gate.Wait(5000);
                        return new Hz.OverwriteDecision(Hz.OverwriteAction.Skip);
                    },
                },
            }));
            var completed = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(4))).GetAwaiter().GetResult();
            elapsed.Stop();
            Assert.True(completed == task, "extraction must not wait forever for an unanswered host overwrite callback");
            try { task.GetAwaiter().GetResult(); }
            catch (Exception exception) { failure = exception; }
        }
        finally
        {
            elapsed.Stop();
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", originalEnv);
            gate.Set();
            engine?.Dispose();
        }
        Assert.True(failure is not null, "an overwrite callback that never answers must abort extraction instead of succeeding");
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(3.5),
            $"worker callback timeout must fire promptly (elapsed {elapsed.Elapsed.TotalSeconds:0.0}s)");

        // WORKER-02 regression: the orphaned host handler above must not disable the host's
        // liveness timeout for later requests, hold a callback gate slot forever, or block Dispose.
        AssertOrphanCallbackDoesNotDisableTimeoutAfterwards(ctx);
    }

    public static void InteractiveCallbackAndPauseSurviveInactivityTimeout(TestContext ctx)
    {
        var worker = ctx.Engine as Hz.Worker.WorkerEngine;
        Assert.True(worker is not null, "inactivity timeout test must run against WorkerEngine");
        if (worker is null) return;

        var input = ctx.PathOf("inactivity-input.txt");
        TestContext.WriteText(input, "interactive timeout payload");
        var archive = ctx.PathOf("inactivity-secret.7z");
        ctx.Engine.CreateArchive([input], archive, "7z", new Hz.CreateArchiveOptions
        {
            Password = "pw-inactivity",
            EncryptHeaders = true,
        });

        var originalTimeout = Hz.Worker.WorkerConnection.RequestInactivityTimeout;
        try
        {
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = TimeSpan.FromMilliseconds(700);
            var originalPid = worker.WorkerProcessId;
            Assert.True(originalPid > 0, "worker process id should be available");

            // (1) A header-encrypted archive asks for the password while opening; answering after
            // more than one inactivity interval must still succeed.
            using (var opened = ctx.Engine.OpenArchive(archive, () =>
                   {
                       Thread.Sleep(1600);
                       return "pw-inactivity";
                   }))
            {
                Assert.Equal(1, opened.Count, "slow password callback still opens the archive");
            }

            // (2) An extraction held paused longer than the inactivity interval must resume and finish.
            using (var opened = ctx.Engine.OpenArchive(archive, () => "pw-inactivity"))
            using (var control = new Hz.ArchiveControl())
            {
                control.Pause();
                var dest = ctx.PathOf("inactivity-paused-out");
                var task = Task.Run(() => opened.Extract(dest, new Hz.ExtractOptions
                {
                    Control = control,
                    Callbacks = new Hz.ArchiveCallbacks { PasswordProvider = () => "pw-inactivity" },
                }));
                Thread.Sleep(1600);
                Assert.True(!task.IsCompleted, "paused extraction should still be waiting after the inactivity interval");
                control.Resume();
                var completed = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15))).GetAwaiter().GetResult();
                Assert.True(completed == task, "resumed extraction must finish instead of being killed as unresponsive");
                task.GetAwaiter().GetResult();
                Assert.Equal("interactive timeout payload", TestContext.ReadText(Path.Combine(dest, "inactivity-input.txt")),
                    "paused-then-resumed extraction output");
            }
            Assert.Equal(originalPid, worker.WorkerProcessId, "worker must not be restarted by the inactivity deadline");
        }
        finally
        {
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = originalTimeout;
        }
    }

    // ---- Regressions for WORKER-01 / WORKER-02 / WORKER-03 --------------------------------

    /// <summary>
    /// WORKER-01: an extraction that only supplies the ASYNCHRONOUS FileCommitted callback (no
    /// Progress handler at all) must keep the worker alive past a shortened inactivity deadline.
    /// The worker sends batched commits and its own internal progress notifications while it
    /// runs; the host must never invoke a nonexistent user Progress callback for those frames.
    /// </summary>
    private static void AssertBatchCommittedWithoutProgressStaysAlive(TestContext ctx)
    {
        var originalSilent = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalInactivity = Hz.Worker.WorkerConnection.RequestInactivityTimeout;
        var originalPoll = Hz.Worker.WorkerConnection.RequestPollInterval;
        var originalHeartbeat = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS");

        // Enough small files that a level-0 extraction outlasts the shortened deadline, making
        // the old silent-until-finally behaviour fail deterministically (the host would kill
        // the worker at the first poll after the deadline).
        var input = ctx.PathOf("worker-heartbeat-input");
        TestContext.EnsureDirectory(input);
        // The root-anchored create path is noticeably faster than walking every file from
        // the volume root, so keep enough files to outlast the shortened timeout with margin.
        const int fileCount = 16000;
        for (var i = 0; i < fileCount; i++)
            TestContext.WriteText(Path.Combine(input, $"item-{i:D4}.txt"), "heartbeat item " + i);
        var archive = ctx.PathOf("worker-heartbeat.zip");
        ctx.Engine.CreateArchive([input], archive, "zip", new Hz.CreateArchiveOptions { Options = "level=0;threads=2" });

        // Use a dedicated worker with a short keep-alive interval and a deadline several
        // heartbeats wide, so survival depends on the heartbeat instead of on native Progress
        // cadence or on the runner being fast (a loaded CI runner can pause between frames).
        // Only the activity-based deadline is shortened: the silent-request deadline (used by
        // OpenArchive) stays at its production value so CI I/O latency is never charged to it.
        // The 2 s deadline leaves room for GC/scheduler stalls on hosted runners while staying
        // well below the 16000-file extraction (~7 s) and five create-archive passes (~5 s).
        var timeout = TimeSpan.FromMilliseconds(2000);
        var destination = ctx.PathOf("worker-heartbeat-out");
        const int createPasses = 5;
        var createdArchives = new List<string>();
        var committed = new List<string>();
        var elapsed = Stopwatch.StartNew();
        var createElapsed = new Stopwatch();
        Hz.Worker.WorkerEngine? engine = null;
        try
        {
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS", "15");
            engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS", originalHeartbeat);
            var originalPid = engine.WorkerProcessId;
            Assert.True(originalPid > 0, "worker process id should be available before the heartbeat test");
            using var opened = engine.OpenArchive(archive);
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = timeout;
            Hz.Worker.WorkerConnection.RequestPollInterval = TimeSpan.FromMilliseconds(50);
            elapsed.Restart();
            opened.Extract(destination, new Hz.ExtractOptions
            {
                FileCommittedSynchronous = false,
                Callbacks = new Hz.ArchiveCallbacks
                {
                    // Deliberately NO Progress handler: only the asynchronous FileCommitted callback.
                    FileCommitted = path =>
                    {
                        lock (committed) committed.Add(path);
                    },
                },
            });
            elapsed.Stop();

            // WORKER-01 extended: archive creation with no Progress handler must get the same
            // internal heartbeat (not just extract/test) and survive the shortened deadline for
            // every pass, accumulating enough time to outlast the deadline with margin.
            createElapsed.Start();
            for (var pass = 0; pass < createPasses; pass++)
            {
                var createdArchive = ctx.PathOf($"worker-heartbeat-created-{pass}.zip");
                createdArchives.Add(createdArchive);
                engine.CreateArchive([input], createdArchive, "zip", new Hz.CreateArchiveOptions { Options = "level=5;threads=2" });
            }
            createElapsed.Stop();

            Assert.Equal(fileCount, committed.Count, "every batched committed path is delivered without a Progress handler");
            Assert.True(committed.All(File.Exists), "every batched committed path exists after extraction");
            Assert.Equal(originalPid, engine.WorkerProcessId, "the shortened inactivity deadline must not kill/restart the worker");
            Assert.True(elapsed.Elapsed > timeout,
                $"extraction must outlast the shortened timeout to prove the heartbeat (elapsed {elapsed.Elapsed.TotalSeconds:0.00}s, timeout {timeout.TotalSeconds:0.00}s)");
            Assert.True(createdArchives.All(path => File.Exists(path) && new FileInfo(path).Length > 0),
                "every createArchive heartbeat output exists and is non-empty");
            Assert.Equal(originalPid, engine.WorkerProcessId, "the shortened inactivity deadline must not kill/restart the worker during createArchive");
            Assert.True(createElapsed.Elapsed > timeout,
                $"createArchive must outlast the shortened timeout to prove its heartbeat (createElapsed {createElapsed.Elapsed.TotalSeconds:0.00}s, timeout {timeout.TotalSeconds:0.00}s)");
        }
        finally
        {
            elapsed.Stop();
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS", originalHeartbeat);
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = originalInactivity;
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalSilent;
            Hz.Worker.WorkerConnection.RequestPollInterval = originalPoll;
            try { engine?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// WORKER-03: a synchronous FileCommitted callback that the host rejects (handler throws)
    /// or that times out must fail the whole extraction, not be swallowed into a successful
    /// result. Password/overwrite cancel semantics are unchanged (covered by existing tests).
    /// </summary>
    private static void AssertSynchronousCommittedFailureIsNotSwallowed(TestContext ctx)
    {
        var input = ctx.PathOf("worker-sync-failure-input");
        TestContext.EnsureDirectory(input);
        const int fileCount = 12;
        for (var i = 0; i < fileCount; i++)
            TestContext.WriteText(Path.Combine(input, $"item-{i:D2}.txt"), "sync committed payload " + i);
        var archive = ctx.PathOf("worker-sync-failure.zip");
        ctx.Engine.CreateArchive([input], archive, "zip");

        // (1) The host handler throws (for example Zone.Identifier propagation failed).
        Hz.HelloZipException? thrown = null;
        var throwCalls = 0;
        using (var opened = ctx.Engine.OpenArchive(archive))
        {
            try
            {
                opened.Extract(ctx.PathOf("worker-sync-failure-out-throw"), new Hz.ExtractOptions
                {
                    Callbacks = new Hz.ArchiveCallbacks
                    {
                        FileCommitted = _ =>
                        {
                            Interlocked.Increment(ref throwCalls);
                            throw new IOException("simulated Zone.Identifier propagation failure");
                        },
                    },
                });
            }
            catch (Hz.HelloZipException exception)
            {
                thrown = exception;
            }
        }
        Assert.True(thrown is not null,
            "a throwing synchronous FileCommitted host handler must fail the extraction instead of succeeding silently");
        Assert.True(thrown!.Message.Contains("simulated Zone.Identifier propagation failure", StringComparison.Ordinal),
            "the extraction failure should carry the host callback error: " + thrown.Message);
        Assert.Equal(1, throwCalls,
            "after the first committed-file failure the worker must skip every later host callback (sticky), not repeat the host round trip per file");

        // (2) The host handler blocks longer than the worker's callback wait: the worker abandons
        //     the callback and the extraction must report the timeout, not succeed silently.
        //     With many files the failure is sticky: only the first callback waits for the host
        //     timeout; the remaining files must not add one timeout each.
        var originalEnv = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS");
        using var gate = new ManualResetEventSlim(false);
        Hz.Worker.WorkerEngine? engine = null;
        Hz.HelloZipException? timedOut = null;
        var timeoutCalls = 0;
        var timeoutWatch = new Stopwatch();
        try
        {
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", "600");
            engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", originalEnv);
            using var opened = engine.OpenArchive(archive);
            // Start timing only after the worker and archive are ready so slow CI startup is not
            // charged to the sticky-timeout assertion.
            timeoutWatch.Start();
            var task = Task.Run(() => opened.Extract(ctx.PathOf("worker-sync-failure-out-timeout"), new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    FileCommitted = _ =>
                    {
                        Interlocked.Increment(ref timeoutCalls);
                        gate.Wait(8000);
                    },
                },
            }));
            var done = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).GetAwaiter().GetResult();
            if (done == task)
            {
                try { task.GetAwaiter().GetResult(); }
                catch (Hz.HelloZipException exception) { timedOut = exception; }
            }
            timeoutWatch.Stop();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", originalEnv);
            gate.Set();
            try { engine?.Dispose(); } catch { }
        }
        Assert.True(timedOut is not null,
            "a timed-out synchronous FileCommitted callback must fail the extraction instead of succeeding silently");
        Assert.Equal(unchecked((int)0x800705B4), timedOut!.HResultCode,
            "the commit callback timeout should surface as the liveness-timeout HRESULT");
        Assert.Equal(1, timeoutCalls,
            "a timed-out synchronous FileCommitted callback must be sticky: later files are skipped without another host round trip");
        Assert.True(timeoutWatch.Elapsed < TimeSpan.FromSeconds(5),
            $"{fileCount} files after a timed-out commit callback must not wait one callback timeout per file (took {timeoutWatch.Elapsed.TotalSeconds:0.00}s)");
    }

    /// <summary>
    /// WORKER-02: after a worker times out a host callback and its host handler stays blocked
    /// (an orphan), a later request that genuinely stops responding must still hit the host's
    /// SilentRequestTimeout and be killed; Dispose must not wait for the orphan handler.
    /// The worker's test-only wedge seam makes the later computeFileHash never answer while its
    /// pipe read loop keeps accepting frames (so the host's request write cannot block).
    /// </summary>
    private static void AssertOrphanCallbackDoesNotDisableTimeoutAfterwards(TestContext ctx)
    {
        var originalEnv = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS");
        var originalTestMode = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TEST_MODE");
        var originalWedge = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TEST_WEDGE_METHOD");
        var originalSilent = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalPoll = Hz.Worker.WorkerConnection.RequestPollInterval;
        var input = ctx.PathOf("worker-orphan-input.txt");
        TestContext.WriteText(input, "orphan timeout payload");
        var archive = ctx.PathOf("worker-orphan.zip");
        ctx.Engine.CreateArchive([input], archive, "zip");
        var destination = ctx.PathOf("worker-orphan-out");
        TestContext.EnsureDirectory(destination);
        TestContext.WriteText(Path.Combine(destination, "worker-orphan-input.txt"), "existing");

        using var orphanGate = new ManualResetEventSlim(false);
        Hz.Worker.WorkerEngine? engine = null;
        try
        {
            // Both variables are inherited by the worker process at startup.
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", "600");
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_TEST_MODE", "1");
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_TEST_WEDGE_METHOD", "computeFileHash");
            engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", originalEnv);
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_TEST_MODE", originalTestMode);
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_TEST_WEDGE_METHOD", originalWedge);
            using var opened = engine.OpenArchive(archive);

            // (1) The host overwrite handler blocks; the worker gives up waiting for it and the
            //     extraction fails. The handler task is still blocked inside orphanGate.Wait.
            var first = Task.Run(() => opened.Extract(destination, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Overwrite = _ =>
                    {
                        orphanGate.Wait(8000);
                        return new Hz.OverwriteDecision(Hz.OverwriteAction.Cancel);
                    },
                },
            }));
            var firstDone = Task.WhenAny(first, Task.Delay(TimeSpan.FromSeconds(5))).GetAwaiter().GetResult();
            Assert.True(firstDone == first, "the first extraction returns after the worker gives up on the blocked callback");
            try { first.GetAwaiter().GetResult(); } catch { }
            Assert.True(!orphanGate.IsSet, "the orphan host handler is still blocked while later requests run");
            Assert.True(engine.WorkerProcessId > 0, "worker process id should still be available");

            // (2) A following request makes the worker's executor wedge silently (the worker's
            //     read loop still accepts the frame). Lower the silent-request deadline: with the
            //     orphan still counted as pending the old host skipped this timeout forever and
            //     the request hung; the worker must now be killed and the caller released.
            Hz.Worker.WorkerConnection.SilentRequestTimeout = TimeSpan.FromMilliseconds(700);
            Hz.Worker.WorkerConnection.RequestPollInterval = TimeSpan.FromMilliseconds(100);
            Hz.HelloZipException? timeoutError = null;
            var silentWatch = Stopwatch.StartNew();
            var silentRequest = Task.Run(() => engine.ComputeFileHash(input, HashKind.Sha256));
            var secondDone = Task.WhenAny(silentRequest, Task.Delay(TimeSpan.FromSeconds(6))).GetAwaiter().GetResult();
            silentWatch.Stop();
            Assert.True(secondDone == silentRequest,
                "after an orphaned callback, a later silent request must still be killed by SilentRequestTimeout instead of hanging");
            try { silentRequest.GetAwaiter().GetResult(); }
            catch (Hz.HelloZipException exception) { timeoutError = exception; }
            Assert.True(timeoutError is not null, "the wedged worker's silent request must fail with a timeout");
            Assert.Equal(unchecked((int)0x800705B4), timeoutError!.HResultCode,
                "the later silent request should report the liveness-timeout HRESULT");
            Assert.True(silentWatch.Elapsed < TimeSpan.FromSeconds(5),
                $"the restored timeout should fire promptly (took {silentWatch.Elapsed.TotalSeconds:0.0}s)");

            // (3) Dispose while the orphan handler is STILL blocked: it must return promptly and
            //     must not race/fault when the orphan later unwinds and releases its bookkeeping.
            var disposeWatch = Stopwatch.StartNew();
            engine.Dispose();
            disposeWatch.Stop();
            engine = null;
            Assert.True(disposeWatch.Elapsed < TimeSpan.FromSeconds(5),
                $"Dispose must not wait for an orphaned host callback handler (took {disposeWatch.Elapsed.TotalSeconds:0.0}s)");
            orphanGate.Set();
            Thread.Sleep(400); // let the late orphan handler finish; a disposed gate must not fault it
        }
        finally
        {
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_CALLBACK_TIMEOUT_MS", originalEnv);
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_TEST_MODE", originalTestMode);
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_TEST_WEDGE_METHOD", originalWedge);
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalSilent;
            Hz.Worker.WorkerConnection.RequestPollInterval = originalPoll;
            orphanGate.Set();
            try { engine?.Dispose(); } catch { }
        }
    }

    // ---- Regressions for the worker keep-alive timer and the responded-but-undrained state ----

    /// <summary>
    /// The worker's independent keep-alive timer (not native Progress) must cover long phases
    /// that emit no progress at all. Encrypted zip delete/rename first run
    /// VerifyExistingEncryptedItems and then rewrite the archive; the caller passes NO Progress
    /// handler, the worker interval is shortened through the test-only environment knob and the
    /// host deadlines are shorter than those operations take.
    /// </summary>
    private static void AssertHeartbeatCoversNoProgressMutationPhases(TestContext ctx)
    {
        var input = ctx.PathOf("worker-heartbeat-input");
        Assert.True(Directory.Exists(input), "heartbeat fixture input should exist from the batch heartbeat regression");
        var originalInterval = Environment.GetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS");
        var originalSilent = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalInactivity = Hz.Worker.WorkerConnection.RequestInactivityTimeout;
        var originalPoll = Hz.Worker.WorkerConnection.RequestPollInterval;
        // Keep the deadline far above scheduler/thread-pool starvation pauses that a loaded
        // 2-vCPU CI runner can show during CPU-heavy encrypted compression, while still staying
        // well below the 16000-file operations (each ~5-7 s locally). The shortened deadline is
        // only applied to activity-bearing mutations; silent requests (OpenArchive/GetEntries)
        // keep their production deadline.
        var timeout = TimeSpan.FromMilliseconds(3000);
        const string password = "pw-heartbeat-timer";
        var archive = ctx.PathOf("worker-heartbeat-encrypted.zip");
        Hz.Worker.WorkerEngine? engine = null;
        var createWatch = Stopwatch.StartNew();
        var deleteWatch = new Stopwatch();
        var renameWatch = new Stopwatch();
        try
        {
            // The worker process inherits the shortened heartbeat interval at startup.
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS", "25");
            engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS", originalInterval);
            var originalPid = engine.WorkerProcessId;
            Assert.True(originalPid > 0, "dedicated heartbeat worker pid should be available");
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = timeout;
            Hz.Worker.WorkerConnection.RequestPollInterval = TimeSpan.FromMilliseconds(100);

            // Encrypted zip of the 16000-file input; the caller passes no Progress handler.
            createWatch.Start();
            engine.CreateArchive([input], archive, "zip", new Hz.CreateArchiveOptions
            {
                Password = password,
                Options = "level=1;threads=2",
            });
            createWatch.Stop();
            Assert.True(createWatch.Elapsed > timeout,
                $"encrypted createArchive must outlast the shortened timeout (elapsed {createWatch.Elapsed.TotalSeconds:0.00}s)");
            Assert.True(engine.WorkerProcessId == originalPid, "encrypted createArchive must not kill/restart the worker");

            uint victimIndex;
            using (var listed = engine.OpenArchive(archive))
                victimIndex = listed.GetEntries().First(entry => !entry.IsDirectory).Index;

            // Delete one entry from the encrypted archive. VerifyExistingEncryptedItems and the
            // rewrite happen inside native code with no caller Progress involved.
            deleteWatch.Start();
            engine.DeleteArchiveItems(archive, [victimIndex], progress: null, password: password);
            deleteWatch.Stop();
            Assert.True(deleteWatch.Elapsed > timeout,
                $"encrypted delete must outlast the shortened timeout (elapsed {deleteWatch.Elapsed.TotalSeconds:0.00}s)");
            Assert.True(engine.WorkerProcessId == originalPid, "encrypted delete must not kill/restart the heartbeat worker");

            uint remainingIndex;
            using (var listed = engine.OpenArchive(archive))
            {
                var entries = listed.GetEntries();
                Assert.True(entries.Any(entry => !entry.IsDirectory), "delete must leave the remaining files");
                remainingIndex = entries.First(entry => !entry.IsDirectory).Index;
            }

            // Rename another entry: same native no-progress verification + rewrite phase, again
            // with no Progress handler on the caller side.
            renameWatch.Start();
            engine.RenameArchiveItem(archive, remainingIndex, "renamed-without-progress.txt", progress: null, password: password);
            renameWatch.Stop();
            Assert.True(renameWatch.Elapsed > timeout,
                $"encrypted rename must outlast the shortened timeout (elapsed {renameWatch.Elapsed.TotalSeconds:0.00}s)");
            Assert.True(engine.WorkerProcessId == originalPid, "encrypted rename must not kill/restart the heartbeat worker");

            using (var listed = engine.OpenArchive(archive))
                Assert.True(listed.GetEntries().Any(entry => !entry.IsDirectory &&
                        entry.RelativePath.EndsWith("renamed-without-progress.txt", StringComparison.Ordinal)),
                    "the renamed entry exists after the no-progress heartbeat mutation");
            Assert.True(engine.WorkerProcessId == originalPid, "all encrypted mutations must keep the same worker process");
        }
        finally
        {
            Environment.SetEnvironmentVariable("HELLOZIP_WORKER_HEARTBEAT_INTERVAL_MS", originalInterval);
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = originalInactivity;
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalSilent;
            Hz.Worker.WorkerConnection.RequestPollInterval = originalPoll;
            try { engine?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// A valid response may arrive while the host still drains queued Progress/async FileCommitted
    /// callbacks. The waiter must stay pending-but-responded: the timeout monitor must not kill
    /// the healthy worker for time spent in a blocking local Progress handler, and the request
    /// must still return its result once that handler finishes.
    /// </summary>
    private static void AssertRespondedRequestDrainDoesNotKillWorker(TestContext ctx)
    {
        var worker = ctx.Engine as Hz.Worker.WorkerEngine;
        Assert.True(worker is not null, "drain regression must run against WorkerEngine");
        if (worker is null) return;
        var archive = ctx.PathOf("worker-callbacks.zip");
        Assert.True(File.Exists(archive), "worker-callbacks.zip fixture should exist");
        var originalSilent = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalInactivity = Hz.Worker.WorkerConnection.RequestInactivityTimeout;
        var originalPoll = Hz.Worker.WorkerConnection.RequestPollInterval;
        var originalPid = worker.WorkerProcessId;
        Assert.True(originalPid > 0, "worker pid should be available before the drain test");
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var progressCalls = 0;
        var destination = ctx.PathOf("worker-drain-out");
        try
        {
            using var opened = ctx.Engine.OpenArchive(archive);
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = TimeSpan.FromMilliseconds(2000);
            Hz.Worker.WorkerConnection.SilentRequestTimeout = TimeSpan.FromMilliseconds(2000);
            Hz.Worker.WorkerConnection.RequestPollInterval = TimeSpan.FromMilliseconds(100);
            var task = Task.Run(() => opened.Extract(destination, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Progress = _ =>
                    {
                        if (Interlocked.Increment(ref progressCalls) == 1)
                        {
                            entered.Set();
                            gate.Wait(15000);
                        }
                    },
                },
            }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the blocking progress handler should start");
            // Let the small extraction finish and its response reach the host while the local
            // progress handler stays blocked: the request is responded but not drained for
            // several shortened inactivity deadlines.
            Thread.Sleep(3000);
            Assert.True(!task.IsCompleted,
                "a blocked local Progress handler must not get the healthy worker killed after its response arrived");
            Assert.True(worker.WorkerProcessId == originalPid,
                "the worker process must stay alive while the host drains a responded request");
            gate.Set();
            var completed = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15))).GetAwaiter().GetResult();
            Assert.True(completed == task, "releasing the blocked progress handler must let the responded request complete");
            task.GetAwaiter().GetResult();
        }
        finally
        {
            gate.Set();
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = originalInactivity;
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalSilent;
            Hz.Worker.WorkerConnection.RequestPollInterval = originalPoll;
        }
        Assert.True(worker.WorkerProcessId == originalPid, "the drained request must still use the same worker process");
        Assert.True(Directory.GetFiles(destination, "alpha.txt", SearchOption.AllDirectories).Length == 1,
            "the extraction completed correctly after the blocked progress drain");
    }

    /// <summary>
    /// Dispose must find a responded request whose local callback drain is still blocked and
    /// release the caller promptly (explicit closed error), instead of leaving it until the
    /// liveness timeout because HandleResponse already removed it from the pending table.
    /// </summary>
    private static void AssertDisposeCancelsRespondedButUndrainedRequest(TestContext ctx)
    {
        var archive = ctx.PathOf("worker-callbacks.zip");
        Assert.True(File.Exists(archive), "worker-callbacks.zip fixture should exist");
        var originalSilent = Hz.Worker.WorkerConnection.SilentRequestTimeout;
        var originalInactivity = Hz.Worker.WorkerConnection.RequestInactivityTimeout;
        var originalPoll = Hz.Worker.WorkerConnection.RequestPollInterval;
        using var gate = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var progressCalls = 0;
        var destination = ctx.PathOf("worker-drain-dispose-out");
        Hz.Worker.WorkerEngine? engine = null;
        var completedPromptly = false;
        Exception? failure = null;
        try
        {
            engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
            using var opened = engine.OpenArchive(archive);
            // Longer than the test's patience so only an explicit Dispose release can complete
            // the blocked request promptly.
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = TimeSpan.FromSeconds(10);
            Hz.Worker.WorkerConnection.SilentRequestTimeout = TimeSpan.FromSeconds(10);
            Hz.Worker.WorkerConnection.RequestPollInterval = TimeSpan.FromMilliseconds(50);
            var task = Task.Run(() => opened.Extract(destination, new Hz.ExtractOptions
            {
                Callbacks = new Hz.ArchiveCallbacks
                {
                    Progress = _ =>
                    {
                        if (Interlocked.Increment(ref progressCalls) == 1)
                        {
                            entered.Set();
                            gate.Wait(15000);
                        }
                    },
                },
            }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the blocking progress handler should start before Dispose");
            Thread.Sleep(1500); // the small extraction's response has reached the host by now
            Assert.True(!task.IsCompleted, "the request should still be draining its blocked progress handler before Dispose");
            var watch = Stopwatch.StartNew();
            engine.Dispose();
            watch.Stop();
            engine = null;
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5),
                $"Dispose must not wait for the blocked progress drain (took {watch.Elapsed.TotalSeconds:0.0}s)");
            var done = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2))).GetAwaiter().GetResult();
            completedPromptly = done == task;
            if (done == task)
            {
                try { task.GetAwaiter().GetResult(); }
                catch (Exception exception) { failure = exception; }
            }
        }
        finally
        {
            gate.Set();
            Hz.Worker.WorkerConnection.RequestInactivityTimeout = originalInactivity;
            Hz.Worker.WorkerConnection.SilentRequestTimeout = originalSilent;
            Hz.Worker.WorkerConnection.RequestPollInterval = originalPoll;
            try { engine?.Dispose(); } catch { }
        }
        Assert.True(completedPromptly,
            "Dispose must release a responded request whose local callback drain is still blocked instead of leaving it to the timeout");
        Assert.True(failure is Hz.HelloZipException,
            "the released request should fail with a HelloZipException (closed), got: " + (failure?.ToString() ?? "no exception"));
        Assert.Equal(unchecked((int)0x80004005), ((Hz.HelloZipException)failure!).HResultCode,
            "Dispose's explicit closed error should be surfaced, not a liveness timeout");
        Thread.Sleep(200); // let the released progress handler unwind after gate.Set()
    }

    public static void ProcessMitigationsActive(TestContext ctx)
    {
        using var worker = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
        Assert.True(worker.GetFormats().Count == 65,
            "the mitigated worker must load both native DLLs and expose all 65 formats");
        var pid = worker.WorkerProcessId;
        Assert.True(pid > 0, "worker process id should be available");
        using var process = Process.GetProcessById(pid);
        var strict = QueryProcessMitigation(process.Handle, 3 /* ProcessStrictHandleCheckPolicy */);
        var imageLoad = QueryProcessMitigation(process.Handle, 10 /* ProcessImageLoadPolicy */);
        Assert.True((strict & 0b11u) == 0b11u,
            $"strict handle check must raise on invalid handles and stay enabled (flags=0x{strict:X})");
        Assert.True((imageLoad & 0b11u) == 0b11u,
            $"image load policy must block remote and low-label images (flags=0x{imageLoad:X})");

        // Exercise the mitigated process end to end: 7z creation/read uses the official
        // kernel and the codec plugin is already loaded by GetFormats above.
        var input = ctx.PathOf("mitigation-input.txt");
        TestContext.WriteText(input, "worker mitigation end-to-end");
        var archive = ctx.PathOf("mitigation.7z");
        worker.CreateArchive([input], archive, "7z", new Hz.CreateArchiveOptions { Options = "method=ZSTD;level=3" });
        using var opened = worker.OpenArchive(archive);
        Assert.Equal("7z", opened.FormatName, "mitigated worker should create and reopen a 7z archive");
        opened.Test();
    }

    public static void PendingRequestLimitAndControlSignals(TestContext ctx)
    {
        var inputA = ctx.PathOf("a.txt");
        var inputB = ctx.PathOf("b.txt");
        TestContext.WriteText(inputA, "first");
        TestContext.WriteText(inputB, "second");
        var archive = ctx.PathOf("pending-limit.zip");
        ctx.Engine.CreateArchive([inputA, inputB], archive, "zip");

        var destination = ctx.PathOf("pending-limit-out");
        TestContext.EnsureDirectory(destination);
        TestContext.WriteText(Path.Combine(destination, "a.txt"), "existing-a");

        var originalMax = Hz.Worker.WorkerConnection.MaxPendingRequests;
        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        using var engine = new Hz.Worker.WorkerEngine(Program.FindWorkerExecutable());
        using var opened = engine.OpenArchive(archive);
        using var control = new Hz.ArchiveControl();
        var observedOverflow = false;
        var extractFailure = (Exception?)null;
        try
        {
            Hz.Worker.WorkerConnection.MaxPendingRequests = 1;
            var task = Task.Run(() =>
            {
                try
                {
                    opened.Extract(destination, new Hz.ExtractOptions
                    {
                        Control = control,
                        Callbacks = new Hz.ArchiveCallbacks
                        {
                            Overwrite = _ =>
                            {
                                entered.Set();
                                gate.Wait(15000);
                                return new Hz.OverwriteDecision(Hz.OverwriteAction.Overwrite);
                            },
                        },
                    });
                }
                catch (Exception ex)
                {
                    extractFailure = ex;
                }
            });

            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "blocking overwrite callback should enter while request #1 is in flight");

            var overflow = Assert.Throws<Hz.HelloZipException>(
                () => engine.GetFormats(),
                "a second normal request must be rejected when MaxPendingRequests=1 is saturated");
            Assert.Equal(unchecked((int)0x8007000E), overflow.HResultCode,
                "pending request limit rejection must report E_OUTOFMEMORY (0x8007000E)");
            observedOverflow = true;

            // Control signals (pause, resume, cancel) must bypass the pending-request rejection
            // so a saturated host can still control or abort the in-flight operation.
            control.Pause();
            Thread.Sleep(80);
            control.Resume();
            Thread.Sleep(80);
            control.Cancel();
            Thread.Sleep(150);

            var stillSaturated = Assert.Throws<Hz.HelloZipException>(
                () => engine.GetFormats(),
                "normal requests must remain rejected until the in-flight request finishes");
            Assert.Equal(unchecked((int)0x8007000E), stillSaturated.HResultCode,
                "still-saturated rejection must keep returning 0x8007000E");

            gate.Set();
            Assert.True(task.Wait(TimeSpan.FromSeconds(10)), "in-flight extract should finish after releasing overwrite callback");
            Assert.True(observedOverflow, "overflow check must have executed");
            Assert.True(extractFailure is OperationCanceledException ||
                        (extractFailure is Hz.HelloZipException hz && hz.HResultCode == unchecked((int)0x80004004)),
                "cancel control signal sent while saturated must abort the extract, got: " + (extractFailure?.ToString() ?? "no exception"));
            Assert.True(!File.Exists(Path.Combine(destination, "b.txt")),
                "second file must not be extracted after cancel was accepted while saturated");

            // Pending counter must return to 0 after completion so normal requests succeed again.
            var formats = engine.GetFormats();
            Assert.True(formats.Count == 65, "normal requests must succeed after in-flight request drains (no _pendingCount leak)");
        }
        finally
        {
            gate.Set();
            Hz.Worker.WorkerConnection.MaxPendingRequests = originalMax;
        }
    }

    public static void OutboundQueueSaturationFailsClosed(TestContext ctx)
    {
        var workerExe = Program.FindWorkerExecutable();
        var zsDll = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialDll = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");

        // Build an archive with 3,072 entries whose names are ~140 chars each (~430 KB total
        // fileCommitted payload across 12 batches of 256 paths), easily exceeding the OS named
        // pipe buffer plus the 4-slot outbound queue when the host stops reading.
        var archive = ctx.PathOf("outbound-sat.zip");
        var filler = new string('p', 120);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            for (var i = 0; i < 3072; i++)
            {
                var entry = zip.CreateEntry($"d{i / 256:D2}/f{i:D4}_{filler}.txt", CompressionLevel.NoCompression);
                using var stream = entry.Open();
                stream.WriteByte((byte)'x');
            }
        }
        var destination = ctx.PathOf("ob-out");
        TestContext.EnsureDirectory(destination);

        var pipeName = "HelloZip.Test.OB." + Guid.NewGuid().ToString("N");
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
        psi.Environment["HELLOZIP_WORKER_MAX_OUTBOUND"] = "4";
        psi.Environment["HELLOZIP_WORKER_OUTBOUND_TIMEOUT_MS"] = "400";

        using var proc = Process.Start(psi) ?? throw new Exception("could not start worker directly");
        var stderrTask = proc.StandardError.ReadToEndAsync();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            using var frames = new Hz.Worker.JsonFrameStream(pipe);
            frames.WriteAsync(new { type = "request", id = 1, method = "hello", @params = new { protocolVersion = 1, token } }).GetAwaiter().GetResult();
            _ = frames.ReadAsync().GetAwaiter().GetResult();
            frames.WriteAsync(new { type = "request", id = 2, method = "createEngine", @params = new { zsPath = zsDll, officialPath = officialDll } }).GetAwaiter().GetResult();
            _ = frames.ReadAsync().GetAwaiter().GetResult();
            frames.WriteAsync(new { type = "request", id = 3, method = "openArchive", @params = new { path = archive, askPassword = false, archiveId = 1 } }).GetAwaiter().GetResult();
            var opened = frames.ReadAsync().GetAwaiter().GetResult();
            Assert.True(opened.HasValue && opened.Value.GetProperty("ok").GetBoolean(), "openArchive should succeed before saturation test");

            var watch = Stopwatch.StartNew();
            frames.WriteAsync(new
            {
                type = "request",
                id = 4,
                method = "extract",
                @params = new
                {
                    archiveId = 1,
                    destination,
                    testOnly = false,
                    strip = false,
                    allowLarge = false,
                    askPassword = false,
                    askOverwrite = false,
                    reportProgress = true,
                    batchFileCommitted = true,
                    heartbeat = false,
                },
            }).GetAwaiter().GetResult();

            // Deliberately stop reading from the pipe so WriteLoopAsync stalls once the kernel
            // buffer fills and the bounded outbound queue saturates.
            Assert.True(proc.WaitForExit(15000),
                $"worker with maxOutbound=4 and timeout=400ms must fail closed promptly instead of hanging/OOMing (elapsed {watch.Elapsed.TotalSeconds:0.0}s)");
            watch.Stop();
            Assert.Equal(1, proc.ExitCode, "worker saturated on outbound queue must exit with fault code 1");
            var stderr = stderrTask.GetAwaiter().GetResult();
            Assert.True(stderr.Contains("outbound queue saturated", StringComparison.OrdinalIgnoreCase),
                "worker stderr must record outbound queue saturation, got: " + stderr);
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
            try { _ = stdoutTask.Wait(1000); } catch { }
            try { _ = stderrTask.Wait(1000); } catch { }
        }
    }

    private static uint QueryProcessMitigation(IntPtr process, int policy)
    {
        if (!GetProcessMitigationPolicy(process, policy, out var flags, (UIntPtr)sizeof(uint)))
        {
            var error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException(
                $"GetProcessMitigationPolicy({policy}) failed with Win32 error {error}");
        }
        return flags;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMitigationPolicy(
        IntPtr hProcess, int mitigationPolicy, out uint policy, UIntPtr length);
}
