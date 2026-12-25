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

        var enginePath = Path.Combine(AppContext.BaseDirectory, "engine", "7z.dll");
        var officialEnginePath = Path.Combine(AppContext.BaseDirectory, "engine", "7z-official.dll");
        if (!File.Exists(enginePath) || !File.Exists(officialEnginePath))
        {
            Console.Error.WriteLine(
                $"Both 7z.dll backends are required at '{enginePath}' and '{officialEnginePath}'. Build HelloZip.Engine and copy native assets first.");
            return 2;
        }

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
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mode" && i + 1 < args.Length)
                modeOption = args[++i].ToLowerInvariant();
            else if (!args[i].StartsWith("--", StringComparison.Ordinal))
                filter = args[i];
        }
        if (modeOption is not ("both" or "in-process" or "worker"))
        {
            Console.Error.WriteLine("--mode must be both, in-process or worker");
            return 2;
        }

        var tests = new (string Name, Action<TestContext> Body)[]
        {
            ("capabilities", EngineTests.Capabilities),
            ("7z roundtrip", EngineTests.SevenZipRoundtrip),
            ("zip and tar roundtrip", EngineTests.ZipAndTarRoundtrip),
            ("7z + ZSTD roundtrip", EngineTests.ZstdRoundtrip),
            ("incremental append (7z / zip)", EngineTests.IncrementalAppend),
            ("split volumes (7z / zip)", EngineTests.SplitVolumesRoundtrip),
            ("AES-256 encryption and password retry", EngineTests.EncryptionAndPasswordRetry),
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
            ("encryption header tri-state and password bounds", EngineTests.EncryptionTriStateAndLimits),
            ("volume-set mutations rejected safely", EngineTests.VolumeSetMutationRejected),
            ("plain archive + encrypted append rejected", EngineTests.AppendEncryptionBoundary),
            ("encrypted mutation wrong/correct password verification", EngineTests.EncryptedMutationPasswordVerification),
            ("password limit 4096", EngineTests.PasswordLengthLimit),
            ("snl/snh/sns/snt rejected", EngineTests.UnsupportedLinkOptionsRejected),
            ("HZ_ExtractArchiveEx file-committed callback success", EngineTests.FileCommittedCallbackSuccess),
            ("file-committed callback silent on failure/cancel", EngineTests.FileCommittedCallbackNotCalledOnFailureOrCancel),
            ("SFX PE readback", EngineTests.SfxReadback),
            ("SFX container append/delete/rename rejected", EngineTests.SfxMutationsRejected),
            ("SFX renamed to .7z is still read-only", EngineTests.SfxRenamedTo7zStillReadOnly),
            ("header-encrypted mixed archive append rejected", EngineTests.HeaderEncryptedMixedArchiveRejected),
            ("metadata restoration (attributes + times + dir order)", EngineTests.MetadataRestoration),
            ("reparse point hardening (junction + TOCTOU)", EngineTests.ReparsePointHardening),
            ("rename directory rejects unsafe descendant paths", EngineTests.RenameDirectoryDescendantsRejectsUnsafePaths),
            ("all 12 writable formats roundtrip (incl. stream & compound tar.*)", EngineTests.AllWritableFormatsRoundtrip),
            ("all supported codecs & encryption modes (7z / zip / tar / wim)", EngineTests.AllSupportedCodecsRoundtrip),
            ("extended levels (ZSTD 22 / Brotli 11 / LZ4 12 / LZ5 15 / Lizard 19) & bounds", EngineTests.ExtendedLevelsAndOptions),
            ("raw .001 split files, Base64 & extension aliases", EngineTests.RawSplitAndAliasFormatsOpen),
            ("dual backends are mandatory and capabilities are merged", EngineTests.DualBackendRequirementsAndCapabilities),
            ("dual backend routing (CAB official, ZS codecs, standard formats)", EngineTests.DualBackendRouting),
            ("append with ZS-only codecs on standard 7z/zip containers", EngineTests.AppendWithZsCodecsRoundtrip),
            ("pinned backend hashes and CAB failure never falls back to ZS", EngineTests.BackendPinsAndCabNoFallback),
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
            ("worker callbacks, Zone.Identifier and batched entries", WorkerEngineTests.CallbacksZoneAndBatches),
            ("worker crash during operation and recovery", WorkerEngineTests.CrashAndRecover),
            ("worker host abrupt exit leaves no worker process", WorkerEngineTests.HostExitLeavesNoOrphan),
            ("worker dispose releases pending operation", WorkerEngineTests.DisposeUnblocksPendingOperation),
            ("worker audit round 1 hardening (fault preservation, rename CWD, no handle leak)", WorkerEngineTests.AuditRound1WorkerHardening),
            ("worker oversized request frame keeps the worker alive (HZ-17)", WorkerEngineTests.OversizedFrameKeepsWorkerAlive),
            ("worker killed during plain 7z creation leaves no final-name partial (HZ-10)", WorkerEngineTests.KillDuringPlainCreateLeavesNoFinalPartial),
            ("worker long-name archive entries are chunked under the frame budget (R2-CORE-02)", WorkerEngineTests.LongNameEntriesAreChunked),
            ("worker oversized response frame is isolated to its request (R2-CORE-02)", WorkerEngineTests.OversizedResponseIsolated),
            ("worker overwrite RENAME validates raw leaf before host path normalization (R2-N4)", WorkerEngineTests.OverwriteRenameRawLeafValidation),
        };

        var modes = modeOption == "both" ? new[] { "in-process", "worker" } : new[] { modeOption };
        var workerPath = FindWorkerExecutable();
        Console.WriteLine($"HelloZip.Engine.Tests | ABI {Hz.Engine.AbiVersion} | backends: {enginePath} + {officialEnginePath}");
        Console.WriteLine($"Worker: {workerPath}");
        var passed = 0;
        var failed = 0;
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
                using var ctx = new TestContext(engine);
                var timer = Stopwatch.StartNew();
                try
                {
                    body(ctx);
                    timer.Stop();
                    passed++;
                    Console.WriteLine($"PASS  [{mode}] {name} ({timer.ElapsedMilliseconds} ms)");
                }
                catch (Exception exception)
                {
                    timer.Stop();
                    failed++;
                    Console.WriteLine($"FAIL  [{mode}] {name} ({timer.ElapsedMilliseconds} ms)");
                    Console.WriteLine("      " + exception.Message.Replace("\n", "\n      "));
                    if (exception.InnerException is not null)
                        Console.WriteLine("      inner: " + exception.InnerException.Message);
                }
            }
        }
        total.Stop();
        Console.WriteLine($"Result: {passed} passed, {failed} failed, {total.ElapsedMilliseconds} ms total");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    internal static string FindWorkerExecutable()
    {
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
