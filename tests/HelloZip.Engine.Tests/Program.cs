using System.Diagnostics;
using System.Text;
using Hz = HelloZip.Core;

namespace HelloZip.Engine.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        if (args.Length >= 3 && args[0] == "--worker-orphan-host")
        {
            // Abruptly exit without disposing WorkerEngine: the OS closes the Job Object handle,
            // which must kill the isolated worker even though no graceful shutdown was requested.
            var orphanWorker = new Hz.Worker.WorkerEngine(args[2]);
            File.WriteAllText(args[1], orphanWorker.WorkerProcessId.ToString());
            Environment.Exit(0);
        }

        if (args.Length >= 2 && args[0] == "--pipe" &&
            Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TOKEN") is { Length: 64 } &&
            Environment.GetEnvironmentVariable("HELLOZIP_TEST_SILENT_HANDSHAKE") == "1")
            return SilentHandshakeWorker(args[1]);

        if (args.Length >= 2 && args[0] == "--pipe" &&
            Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TOKEN") is { Length: 64 } &&
            Environment.GetEnvironmentVariable("HELLOZIP_TEST_STALL_SILENT_REQUEST") == "1")
            return StallSilentRequestWorker(args[1]);

        if (args.Length >= 2 && args[0] == "--pipe" &&
            Environment.GetEnvironmentVariable("HELLOZIP_WORKER_TOKEN") is { Length: 64 } &&
            Environment.GetEnvironmentVariable("HELLOZIP_TEST_MALFORMED_FRAMES") == "1")
            return MalformedFrameWorker(args[1]);

        var enginePath = Path.Combine(AppContext.BaseDirectory, "engine", "HelloZip.Codecs.dll");
        var officialEnginePath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        if (!File.Exists(enginePath) || !File.Exists(officialEnginePath))
        {
            Console.Error.WriteLine(
                $"Both HelloZip.Codecs.dll and 7z-official.dll are required at '{enginePath}' and '{officialEnginePath}'. Build HelloZip.Engine/Codecs and copy native assets first.");
            return 2;
        }

        if (FuzzMode.IsRequested(args))
            return FuzzMode.Run(args, enginePath, officialEnginePath);

        if (args.Length >= 2 && args[0] == "--inspect")
        {
            try
            {
                using var inspectedEngine = Hz.Engine.Create(enginePath, officialEnginePath);
                using var archive = inspectedEngine.OpenArchive(
                    args[1], args.Length >= 3 ? () => args[2] : null);
                Console.WriteLine($"format='{archive.FormatName}'; count={archive.Count}; singleTop={archive.HasSingleTopLevelItem}");
                foreach (var entry in archive.GetEntries())
                    Console.WriteLine($"[{entry.Index}] dir={entry.IsDirectory} enc={entry.IsEncrypted} size={entry.Size} packed={entry.PackedSize} path='{entry.RelativePath}'");
            }
        catch (Exception exception)
            {
                Console.WriteLine("INSPECT ERROR: " + exception);
                return 3;
            }
            return 0;
        }

        var modeOption = "both";
        string? filter = null;
        var includeFlaky = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mode" && i + 1 < args.Length)
                modeOption = args[++i].ToLowerInvariant();
            else if (string.Equals(args[i], "--include-flaky", StringComparison.OrdinalIgnoreCase))
                includeFlaky = true;
            else if (!args[i].StartsWith("--", StringComparison.Ordinal))
                filter = args[i];
        }
        if (modeOption is not ("both" or "in-process" or "worker"))
        {
            Console.Error.WriteLine("--mode must be both, in-process or worker");
            return 2;
        }

        // Timing-sensitive test: it must publish a sentinel while the engine's sibling
        // .hz-tmp-* staging file exists. Under heavy CPU contention the watcher thread may not
        // be scheduled before the short-lived staging file is published (R7-D2 gate failure;
        // R8-D3 reproduced 2/244 under 16-way parallel stress, always "helper must have observed
        // the staging temp file", never a product error). Keep it out of the daily runner;
        // exercise it explicitly with --include-flaky (and optionally a name filter).
        var flakyTests = new HashSet<string>(StringComparer.Ordinal)
        {
            "A3 handle-relative: concurrent target appearance is never overwritten",
        };

        var tests = new (string Name, Action<TestContext> Body)[]
        {
            ("capabilities", EngineTests.Capabilities),
            ("content-probe allowlist and explicit opt-in (A2)", EngineTests.ContentProbeAllowlistAndExplicitOptIn),
            ("A3 extraction policy limits and allow-large", EngineTests.ExtractPolicyLimitsAndAllowLarge),
            ("7z roundtrip", EngineTests.SevenZipRoundtrip),
            ("zip and tar roundtrip", EngineTests.ZipAndTarRoundtrip),
            ("7z + ZSTD roundtrip", EngineTests.ZstdRoundtrip),
            ("7z solid block size specs and validation", EngineTests.SolidBlockSizeSpecsAndValidation),
            ("incremental append (7z / zip)", EngineTests.IncrementalAppend),
            ("legacy ZIP code page override", EngineTests.LegacyZipCodePageOverride),
            ("split volumes (7z / zip)", EngineTests.SplitVolumesRoundtrip),
            ("split volume missing/corrupt matrix (7z / zip)", EngineTests.SplitVolumeMissingAndCorruptMatrix),
            ("AES-256 encryption and password retry", EngineTests.EncryptionAndPasswordRetry),
            ("embedded NUL password explicitly rejected", EngineTests.NullPasswordExplicitlyRejected),
            ("overwrite / skip / rename", EngineTests.OverwriteSkipRename),
            ("pause / resume / cancel", EngineTests.PauseResumeAndCancel),
            ("long path and Unicode", EngineTests.LongPathAndUnicode),
            ("single-folder strip and selected indices", EngineTests.StripAndSelection),
            ("delete and rename archive items (7z / zip)", EngineTests.DeleteAndRenameArchiveItems),
            ("encrypted archive mutations (7z he / 7z / zip)", EngineTests.EncryptedArchiveMutations),
            ("misnamed archive detection and validation edge cases", EngineTests.MisnamedAndValidationEdgeCases),
            ("extended compression options (fb/tm/tc/ta/raw)", EngineTests.ExtendedOptions),
            ("errors and safety", EngineTests.ErrorsAndSafety),
            ("transactional extraction (corrupt/canceled overwrite)", EngineTests.TransactionalExtraction),
            ("extraction actual-write disk budget hard cap and fail-closed query", EngineTests.ExtractActualWriteBudgetHardCap),
            ("extraction output stream SetSize/Seek cannot bypass the disk budget", EngineTests.ExtractOutStreamBudgetBypassBlocked),
            ("encryption header tri-state and password bounds", EngineTests.EncryptionTriStateAndLimits),
            ("volume-set mutations rejected safely", EngineTests.VolumeSetMutationRejected),
            ("plain archive + encrypted append rejected", EngineTests.AppendEncryptionBoundary),
            ("encrypted mutation wrong/correct password verification", EngineTests.EncryptedMutationPasswordVerification),
            ("password limit 4096", EngineTests.PasswordLengthLimit),
            ("snl/snh/sns/snt rejected", EngineTests.UnsupportedLinkOptionsRejected),
            ("HZ_ExtractArchiveEx file-committed callback success", EngineTests.FileCommittedCallbackSuccess),
            ("file-committed callback silent on failure/cancel", EngineTests.FileCommittedCallbackNotCalledOnFailureOrCancel),
            ("SFX PE readback", EngineTests.SfxReadback),
            ("bundled official SFX stub builds a runnable self-extracting archive", EngineTests.RealSfxStubBuildsRunnableArchive),
            ("TAR symbolic and hard links extract safely as real links", EngineTests.TarLinksExtraction),
            ("SFX container append/delete/rename rejected", EngineTests.SfxMutationsRejected),
            ("SFX renamed to .7z is still read-only", EngineTests.SfxRenamedTo7zStillReadOnly),
            ("SFX builder validation, overwrite and atomic publish boundaries", EngineTests.SfxCreationValidationAndBoundaries),
            ("encrypted SFX readback and extraction boundaries", EngineTests.EncryptedSfxRoundtripAndBoundaries),
            ("header-encrypted archive with zero-byte item allows encrypted append", EngineTests.HeaderEncryptedZeroByteItemAllowsAppend),
            ("metadata restoration (attributes + times + dir order)", EngineTests.MetadataRestoration),
            ("reparse point hardening (junction + TOCTOU)", EngineTests.ReparsePointHardening),
            ("compression refuses input trees containing junctions or directory symlinks", EngineTests.CompressDirectoryWithReparseFailsClosed),
            ("rename directory rejects unsafe descendant paths", EngineTests.RenameDirectoryDescendantsRejectsUnsafePaths),
            ("all 12 writable formats roundtrip (incl. stream & compound tar.*)", EngineTests.AllWritableFormatsRoundtrip),
            ("all supported codecs & encryption modes (7z / zip / tar / wim)", EngineTests.AllSupportedCodecsRoundtrip),
            ("extended levels (ZSTD 22 / Brotli 11 / LZ4 12 / LZ5 15 / Lizard 19) & bounds", EngineTests.ExtendedLevelsAndOptions),
            ("raw .001 split files, Base64 & extension aliases", EngineTests.RawSplitAndAliasFormatsOpen),
            ("dual backends are mandatory and capabilities are merged", EngineTests.DualBackendRequirementsAndCapabilities),
            ("dual backend routing (CAB official, ZS codecs, standard formats)", EngineTests.DualBackendRouting),
            ("append with ZS-only codecs on standard 7z/zip containers", EngineTests.AppendWithZsCodecsRoundtrip),
            ("pinned backend hashes and CAB failure never falls back to ZS", EngineTests.BackendPinsAndCabNoFallback),
            ("official-only LZX routing (CAB/CHM/HXS/LIT/WIM) never calls ZS", EngineTests.OfficialOnlyLzxRoutingNoFallback),
            ("audit round 1 engine hardening (CAB, password once, reserved names, concurrency)", EngineTests.AuditRound1EngineHardening),
            ("engine audit round 2: handle-relative extraction and in-place junction hardening", EngineTests.HandleRelativeExtractionHardening),
            ("engine audit round 2: rename validation, tree conflicts, TestOnly and error detail", EngineTests.RenameValidationHardening),
            ("engine audit round 2: staged creation, atomic publish and random extraction temp names", EngineTests.StagedCreationAndRandomTemps),
            ("engine audit round 2 dynamic: extraction commit authorization and read-only overwrite", EngineTests.ExtractionCommitAuthorizationHardening),
            ("engine audit round 2 native: overwrite RENAME leaf validation", EngineTests.OverwriteRenameLeafValidation),
            ("engine audit round 2 native: rename normalization, Unicode case folding and pre-existing conflicts", EngineTests.RenameNormalizationAndConflictRegression),
            ("engine audit round 2 dynamic: staged volume publish and cleanup (R2-04)", EngineTests.VolumeStagingPublishHardening),
            ("engine audit round 3: archive update lock held by another handle fails cleanly", EngineTests.ArchiveUpdateLockHeldFailsCleanly),
            ("engine audit round 3: concurrent archive updates are serialized across processes", EngineTests.ConcurrentArchiveUpdatesSerialized),
            ("engine audit round 3: killed worker releases the archive update lock", EngineTests.WorkerKilledDuringUpdateReleasesLock),
            ("engine audit round 2 follow-up: astral (non-BMP) names are not case-folded", EngineTests.AstralCaseIsNotFoldedRegression),
            ("third audit follow-up: Unicode-case duplicate inputs are rejected at creation", EngineTests.UnicodeCaseDuplicateInputsRejectedAtCreation),
            ("third audit follow-up: NTFS 8.3 alias collisions and TestOnly tree conflicts", EngineTests.NtfsAliasAndTestTreeValidation),
            ("third audit follow-up: repeated logical entry paths keep the overwrite policy", EngineTests.DuplicateEntryPathsFollowOverwritePolicy),
            ("fourth audit: RENAME targets are not 8.3 aliases and skipped targets stay protected", EngineTests.RenameTargetsAndSkipAliasesStayCorrect),
            ("fifth audit: encrypted append verifies data without extraction path rules", EngineTests.EncryptedAppendIgnoresExtractionPathRules),
            ("fifth audit: TAR '.' entry is skipped and never rewrites destination root metadata", EngineTests.TarDotEntryIsSkipped),
            ("fifth audit: strip accepts an illegal top folder name while unstripped extraction rejects it", EngineTests.StripAllowsIllegalTopFolderName),
            ("engine audit P1: exception safety and temp cleanup contracts (ENG-03/04/05)", EngineTests.EngineAuditExceptionSafetyContracts),
            ("engine audit P1: extended drive root extraction (ENG-01)", EngineTests.EngineAuditExtendedDriveRootExtraction),
            ("engine audit P1: ancestor directory pin fails closed (ENG-02)", EngineTests.EngineAuditAncestorPinFailClosed),
            ("engine audit P1: dual-backend restore, method whitelist and item limit (ENG-06)", EngineTests.EngineAuditDualBackendFallback),
            ("A3 handle-relative: concurrent target appearance is never overwritten", EngineTests.ConcurrentTargetAppearanceNotOverwrittenHandleRelative),
            ("A3 handle-relative: read-only target explicit overwrite/update", EngineTests.ReadOnlyTargetOverwriteHandleRelative),
            ("A3 handle-relative: volume publish order and failure rollback", EngineTests.VolumePublishOrderAndRollbackHandleRelative),
            ("A3 handle-relative: long leaves (251/255) create/overwrite/append/split", EngineTests.LongLeafCreateUpdateSplitHandleRelative),
            ("A3 handle-relative: parent rename/junction swap rejected", EngineTests.ParentSwapRejectedHandleRelative),
            ("worker callbacks, Zone.Identifier and batched entries", WorkerEngineTests.CallbacksZoneAndBatches),
            ("worker crash during operation and recovery", WorkerEngineTests.CrashAndRecover),
            ("worker strict handle and image-load mitigations are active", WorkerEngineTests.ProcessMitigationsActive),
            ("worker host abrupt exit leaves no worker process", WorkerEngineTests.HostExitLeavesNoOrphan),
            ("worker dispose releases pending operation", WorkerEngineTests.DisposeUnblocksPendingOperation),
            ("worker hello/createEngine startup has an overall deadline and kills a silent worker", WorkerEngineTests.StartupHandshakeDeadline),
            ("worker audit round 1 hardening (fault preservation, rename CWD, no handle leak)", WorkerEngineTests.AuditRound1WorkerHardening),
            ("worker oversized request frame keeps the worker alive (HZ-17)", WorkerEngineTests.OversizedFrameKeepsWorkerAlive),
            ("worker killed during plain 7z creation leaves no final-name partial (HZ-10)", WorkerEngineTests.KillDuringPlainCreateLeavesNoFinalPartial),
            ("worker long-name archive entries are chunked under the frame budget (R2-CORE-02)", WorkerEngineTests.LongNameEntriesAreChunked),
            ("worker oversized response frame is isolated to its request (R2-CORE-02)", WorkerEngineTests.OversizedResponseIsolated),
            ("worker overwrite RENAME validates raw leaf before host path normalization (R2-N4)", WorkerEngineTests.OverwriteRenameRawLeafValidation),
            ("worker interactive callbacks and pause do not trigger the inactivity timeout", WorkerEngineTests.InteractiveCallbackAndPauseSurviveInactivityTimeout),
            ("worker silent request timeout kills a wedged worker", WorkerEngineTests.SilentRequestTimeoutKillsWedgedWorker),
            ("worker host callback wait is bounded", WorkerEngineTests.HostCallbackWaitIsBounded),
            ("worker ignores malformed frames without terminating the transport", WorkerEngineTests.MalformedFramesDoNotKillWorker),
            ("worker host ignores malformed worker frames", WorkerEngineTests.HostIgnoresMalformedWorkerFrames),
            ("worker transport close cancels local control and cleans staging", WorkerEngineTests.WorkerTransportCloseCancelsLocalControl),
            ("worker language sync follows CoreText across a live worker", WorkerEngineTests.LanguageSyncWithWorker),
            ("worker pending request limit rejects overflow and preserves control signals", WorkerEngineTests.PendingRequestLimitAndControlSignals),
            ("worker outbound queue bounds progress and fails closed on saturation", WorkerEngineTests.OutboundQueueSaturationFailsClosed),
        };

        var modes = modeOption == "both" ? new[] { "in-process", "worker" } : new[] { modeOption };
        var workerPath = FindWorkerExecutable();
        Console.WriteLine($"HelloZip.Engine.Tests | ABI {Hz.Engine.AbiVersion} | backends: {enginePath} + {officialEnginePath}");
        Console.WriteLine($"Worker: {workerPath}");
        var passed = 0;
        var failed = 0;
        var skippedChecks = 0;
        TestContext.BeginRun();
        var total = Stopwatch.StartNew();
        foreach (var mode in modes)
        {
            using Hz.IArchiveEngine engine = mode == "in-process"
                ? Hz.ArchiveEngineFactory.CreateInProcess(enginePath, officialEnginePath)
                : new Hz.Worker.WorkerEngine(workerPath);
            Console.WriteLine($"=== Transport: {mode} ===");
            foreach (var (name, body) in tests)
            {
                if (mode == "in-process" && name.StartsWith("worker ", StringComparison.OrdinalIgnoreCase)) continue;
                if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!includeFlaky && flakyTests.Contains(name))
                {
                    Console.WriteLine($"SKIP  [{mode}] {name} (flaky timing test; use --include-flaky for the independent regression)");
                    continue;
                }
                using var ctx = new TestContext(engine);
                var timer = Stopwatch.StartNew();
                EngineTests.BeginTest();
                try
                {
                    body(ctx);
                    timer.Stop();
                    passed++;
                    // Conditional checks skipped because a system capability (symbolic links,
                    // NTFS 8.3 alias generation) is unavailable are reported beside the PASS
                    // and counted separately, so they are not mistaken for executed coverage.
                    var skips = EngineTests.TakeSkips();
                    skippedChecks += skips.Length;
                    Console.WriteLine(skips.Length == 0
                        ? $"PASS  [{mode}] {name} ({timer.ElapsedMilliseconds} ms)"
                        : $"PASS  [{mode}] {name} ({timer.ElapsedMilliseconds} ms) [{skips.Length} conditional check(s) skipped: {string.Join(" | ", skips)}]");
                }
                catch (Exception exception)
                {
                    timer.Stop();
                    failed++;
                    ctx.RetainForFailure();
                    EngineTests.TakeSkips();
                    Console.WriteLine($"FAIL  [{mode}] {name} ({timer.ElapsedMilliseconds} ms)");
                    Console.WriteLine("      " + exception.Message.Replace("\n", "\n      "));
                    if (exception.InnerException is not null)
                        Console.WriteLine("      inner: " + exception.InnerException.Message);
                }
            }
        }
        total.Stop();
        var cleanupOk = TestContext.CompleteRun(failed);
        Console.WriteLine($"Result: {passed} passed, {failed} failed, {skippedChecks} conditional check(s) skipped, {total.ElapsedMilliseconds} ms total");
        return failed == 0 && passed > 0 && cleanupOk ? 0 : 1;
    }

    /// <summary>
    /// Emulates a worker that accepts the private pipe and reads the host's first frame, then
    /// never answers the handshake. Invoked as "--pipe &lt;name&gt;" with an environment flag so
    /// a test can pass this same executable to WorkerEngine as its worker path.
    /// </summary>
    private static int SilentHandshakeWorker(string pipeName)
    {
        var pidFile = Environment.GetEnvironmentVariable("HELLOZIP_TEST_SILENT_PIDFILE");
        if (!string.IsNullOrEmpty(pidFile))
        {
            try { File.WriteAllText(pidFile, Environment.ProcessId.ToString()); } catch { }
        }
        using var client = new System.IO.Pipes.NamedPipeClientStream(
            ".", pipeName, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        client.Connect(15000);
        var header = new byte[4];
        if (client.Read(header, 0, 4) != 4) return 4;
        var length = BitConverter.ToInt32(header, 0);
        var payload = new byte[length];
        var got = 0;
        while (got < length)
        {
            var read = client.Read(payload, got, length - got);
            if (read <= 0) break;
            got += read;
        }
        // Keep the pipe open and stay silent for far longer than the startup deadline.
        Thread.Sleep(TimeSpan.FromSeconds(60));
        return 0;
    }

    /// <summary>
    /// Emulates a worker whose handshake succeeds but which wedges inside a silent request
    /// (computeFileHash never receives a response). Used to prove the host's silent-request
    /// liveness deadline kills the worker instead of hanging the caller forever.
    /// </summary>
    private static int StallSilentRequestWorker(string pipeName)
    {
        using var server = new System.IO.Pipes.NamedPipeServerStream(
            pipeName, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        server.WaitForConnection();
        using var frames = new Hz.Worker.JsonFrameStream(server);
        while (true)
        {
            var frame = frames.ReadAsync().GetAwaiter().GetResult();
            if (frame is null) return 0;
            if (!frame.Value.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != System.Text.Json.JsonValueKind.String ||
                typeElement.GetString() != "request")
                continue;
            if (!frame.Value.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id))
                continue;
            var method = frame.Value.TryGetProperty("method", out var methodElement) &&
                         methodElement.ValueKind == System.Text.Json.JsonValueKind.String
                ? methodElement.GetString() : null;
            if (method == "computeFileHash")
                continue; // Wedged native call: never answer, keep the pipe open until killed.
            frames.WriteAsync(new
            {
                type = "response",
                id,
                ok = true,
                result = new { protocolVersion = Hz.Worker.WorkerProtocol.Version },
            }).GetAwaiter().GetResult();
            if (method == "shutdown")
                return 0;
        }
    }

    /// <summary>
    /// Fake worker used by the host-side IPC-01 test: answers the handshake and, for getFormats,
    /// emits malformed raw frames (non-Object roots and invalid JSON) before the valid response.
    /// </summary>
    private static int MalformedFrameWorker(string pipeName)
    {
        using var server = new System.IO.Pipes.NamedPipeServerStream(
            pipeName, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        server.WaitForConnection();
        using var frames = new Hz.Worker.JsonFrameStream(server);
        while (true)
        {
            var frame = frames.ReadAsync().GetAwaiter().GetResult();
            if (frame is null) return 0;
            if (frame.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            if (!frame.Value.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != System.Text.Json.JsonValueKind.String ||
                typeElement.GetString() != "request") continue;
            if (!frame.Value.TryGetProperty("id", out var idElement) || !idElement.TryGetInt64(out var id)) continue;
            var method = frame.Value.TryGetProperty("method", out var methodElement) &&
                         methodElement.ValueKind == System.Text.Json.JsonValueKind.String
                ? methodElement.GetString() : null;
            if (method == "getFormats")
            {
                WriteRawFrame(server, "[]");
                WriteRawFrame(server, "42");
                WriteRawFrame(server, "null");
                WriteRawFrame(server, "{\"broken\":");
                frames.WriteAsync(new
                {
                    type = "response",
                    id,
                    ok = true,
                    result = new { formats = Array.Empty<object>() },
                }).GetAwaiter().GetResult();
                continue;
            }
            frames.WriteAsync(new
            {
                type = "response",
                id,
                ok = true,
                result = new { protocolVersion = Hz.Worker.WorkerProtocol.Version },
            }).GetAwaiter().GetResult();
            if (method == "shutdown") return 0;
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

    internal static string FindWorkerExecutable()
    {
        var overridePath = Environment.GetEnvironmentVariable("HELLOZIP_TEST_WORKER");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return Path.GetFullPath(overridePath);
        var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent?.Name ?? "Release";
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var candidate = Path.Combine(
            repoRoot, "src", "HelloZip.Worker", "bin", configuration, "net10.0-windows", "HelloZip.Worker.exe");
        if (File.Exists(candidate)) return candidate;
        var direct = Path.Combine(AppContext.BaseDirectory, "HelloZip.Worker.exe");
        if (File.Exists(direct)) return direct;
        throw new FileNotFoundException(
            $"HelloZip.Worker.exe was not found at '{direct}' or '{candidate}'. Build the HelloZip.Worker project first.");
    }
}
