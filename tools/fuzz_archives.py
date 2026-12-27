"""Mutated-archive smoke fuzzer for HelloZip.

For each seed archive it writes HZ_FUZZ_PER_SEED mutants (default 36) and runs
the selected `hz` command on every mutant:

  --mode t   `hz t`   integrity test (default; same as the historical smoke fuzz)
  --mode l   `hz l --json`   listing; rc=0 output must be valid JSON
  --mode x   `hz x -o <dir> --overwrite`   extraction into a per-mutant temp dir
             with enforced size / file-count / timeout limits

A healthy parser may reject a mutant (exit 0/1/3), but must never crash, hang,
print a stack trace, or take down the worker process. In extract mode the
extraction directory is watched while `hz` runs; exceeding the configured size
or file-count limit (or the timeout) terminates the whole process tree (Windows
Job Object) and is reported as an anomaly.

The script is usable in CI: it exits non-zero when
  * the target executable does not exist,
  * any seed archive could not be created or fails its clean baseline test,
  * no mutants were produced, or
  * any anomaly was observed, or
  * the temporary fuzz root could not be removed (unless HZ_FUZZ_KEEP=1).

Environment:
  HZ_FUZZ_PER_SEED       mutants per seed (default 36)
  HZ_FUZZ_SEED           PRNG seed for mutation choices (default 20261226)
  HZ_FUZZ_HZ             optional override of the hz.exe path
  HZ_FUZZ_PASSWORD       password used for encrypted seeds (default fuzz-pw)
  HZ_FUZZ_MODE           default --mode value when the argument is omitted
  HZ_FUZZ_TIMEOUT        per-case timeout in seconds (default 8)
  HZ_FUZZ_MAX_EXTRACT_BYTES  extract-mode output byte limit (default 67108864)
  HZ_FUZZ_MAX_EXTRACT_FILES  extract-mode output file limit (default 2000)
  HZ_FUZZ_KEEP=1         keep the temporary fuzz root for debugging (default: always remove it;
                         a failed removal prints ERROR and makes the exit code 1)
"""

import argparse
import ctypes
import json
import os
import random
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
DEFAULT_HZ = REPO / "src" / "HelloZip.Cli" / "bin" / "Release" / "net10.0-windows" / "hz.exe"

# (file name, format, method or None, level or None, password or None, --he, input mode)
# input mode: "dir" = whole src tree, "file" = one regular file (stream formats)
# An entry with password=True uses the configured password (HZ_FUZZ_PASSWORD or
# the default below) so encrypted seeds can be exercised in t/l/x modes.
SEED_SPECS = [
    ("seed.zip", "zip", "Deflate", "5", False, False, "dir"),
    ("seed-zstd.7z", "7z", "ZSTD", "5", False, False, "dir"),
    ("seed-aes.zip", "zip", "Deflate", "1", True, False, "dir"),
    ("seed-he.7z", "7z", "LZMA2", "1", True, True, "dir"),
    ("seed-data.7z", "7z", "LZMA2", "1", True, False, "dir"),
    ("seed.tar", "tar", None, None, False, False, "dir"),
    ("seed.gz", "gzip", None, None, False, False, "file"),
    ("seed.zst", "zstd", None, None, False, False, "file"),
    ("seed.xz", "xz", None, None, False, False, "file"),
    ("seed.br", "brotli", None, None, False, False, "file"),
    ("seed.lz4", "lz4", None, None, False, False, "file"),
    ("seed.lz5", "lz5", None, None, False, False, "file"),
    ("seed.liz", "lizard", None, None, False, False, "file"),
    ("seed.wim", "wim", None, None, False, False, "dir"),
]

HZ = DEFAULT_HZ
BASE = Path(".")
SEEDS = Path(".")
MUTANTS = Path(".")
EXTRACT_ROOT = Path(".")
PASSWORD = "fuzz-pw"

# Windows job object constants (JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE).
_JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000
_JOB_OBJECT_EXTENDED_LIMIT_INFORMATION = 9
_PROCESS_ALL_ACCESS = 0x1F0FFF
_PROCESS_SUSPEND_RESUME = 0x0800
_CREATE_SUSPENDED = 0x00000004


class _JobBasicLimitInformation(ctypes.Structure):
    _fields_ = [
        ("PerProcessUserTimeLimit", ctypes.c_int64),
        ("PerJobUserTimeLimit", ctypes.c_int64),
        ("LimitFlags", ctypes.c_uint32),
        ("MinimumWorkingSetSize", ctypes.c_size_t),
        ("MaximumWorkingSetSize", ctypes.c_size_t),
        ("ActiveProcessLimit", ctypes.c_uint32),
        ("Affinity", ctypes.c_size_t),
        ("PriorityClass", ctypes.c_uint32),
        ("SchedulingClass", ctypes.c_uint32),
    ]


class _IoCounters(ctypes.Structure):
    _fields_ = [
        ("ReadOperationCount", ctypes.c_uint64),
        ("WriteOperationCount", ctypes.c_uint64),
        ("OtherOperationCount", ctypes.c_uint64),
        ("ReadTransferCount", ctypes.c_uint64),
        ("WriteTransferCount", ctypes.c_uint64),
        ("OtherTransferCount", ctypes.c_uint64),
    ]


class _JobExtendedLimitInformation(ctypes.Structure):
    _fields_ = [
        ("BasicLimitInformation", _JobBasicLimitInformation),
        ("IoInfo", _IoCounters),
        ("ProcessMemoryLimit", ctypes.c_size_t),
        ("JobMemoryLimit", ctypes.c_size_t),
        ("PeakProcessMemoryUsed", ctypes.c_size_t),
        ("PeakJobMemoryUsed", ctypes.c_size_t),
    ]


def _kernel32():
    if os.name != "nt":
        return None
    try:
        return ctypes.WinDLL("kernel32", use_last_error=True)
    except OSError:
        return None


def create_kill_job():
    """Create a Windows Job Object that kills all member processes on close."""
    kernel32 = _kernel32()
    if kernel32 is None:
        return None
    kernel32.CreateJobObjectW.restype = ctypes.c_void_p
    kernel32.CreateJobObjectW.argtypes = [ctypes.c_void_p, ctypes.c_wchar_p]
    job = kernel32.CreateJobObjectW(None, None)
    if not job:
        return None
    info = _JobExtendedLimitInformation()
    info.BasicLimitInformation.LimitFlags = _JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    kernel32.SetInformationJobObject.restype = ctypes.c_int
    kernel32.SetInformationJobObject.argtypes = [
        ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_uint32,
    ]
    if not kernel32.SetInformationJobObject(
            job, _JOB_OBJECT_EXTENDED_LIMIT_INFORMATION, ctypes.byref(info), ctypes.sizeof(info)):
        close_kill_job(job)
        return None
    return job


def assign_job(job, process):
    kernel32 = _kernel32()
    if kernel32 is None or not job:
        return False
    kernel32.OpenProcess.restype = ctypes.c_void_p
    kernel32.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
    kernel32.AssignProcessToJobObject.restype = ctypes.c_int
    kernel32.AssignProcessToJobObject.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
    kernel32.CloseHandle.restype = ctypes.c_int
    kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
    handle = kernel32.OpenProcess(_PROCESS_ALL_ACCESS, False, process.pid)
    if not handle:
        return False
    try:
        return bool(kernel32.AssignProcessToJobObject(job, handle))
    finally:
        kernel32.CloseHandle(handle)


def resume_suspended_process(process):
    """Resume a process created with CREATE_SUSPENDED (after it joined the job).

    subprocess.Popen does not expose the primary thread handle, so use the
    documented-by-ntdll equivalent NtResumeProcess on the process handle. The
    process must still be suspended: nothing has run yet, so hz cannot have
    created its Worker process outside the Job Object.
    """
    kernel32 = _kernel32()
    if kernel32 is None:
        raise OSError("kernel32 is unavailable; cannot resume the suspended fuzz process")
    try:
        ntdll = ctypes.WinDLL("ntdll", use_last_error=True)
    except OSError as exc:
        raise OSError(f"ntdll is unavailable; cannot resume the suspended fuzz process: {exc}") from exc
    kernel32.OpenProcess.restype = ctypes.c_void_p
    kernel32.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
    kernel32.CloseHandle.restype = ctypes.c_int
    kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
    ntdll.NtResumeProcess.restype = ctypes.c_long
    ntdll.NtResumeProcess.argtypes = [ctypes.c_void_p]
    handle = kernel32.OpenProcess(_PROCESS_SUSPEND_RESUME, False, process.pid)
    if not handle:
        raise OSError(f"OpenProcess(PROCESS_SUSPEND_RESUME) failed for pid {process.pid}: Win32 error {ctypes.get_last_error()}")
    try:
        status = ntdll.NtResumeProcess(handle)
        if status != 0:
            raise OSError(f"NtResumeProcess failed for pid {process.pid}: NTSTATUS 0x{status & 0xFFFFFFFF:08X}")
    finally:
        kernel32.CloseHandle(handle)


def terminate_job(job, process):
    kernel32 = _kernel32()
    if kernel32 is not None and job:
        kernel32.TerminateJobObject.restype = ctypes.c_int
        kernel32.TerminateJobObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
        kernel32.TerminateJobObject(job, 1)
    try:
        process.kill()
    except OSError:
        pass


def close_kill_job(job):
    if job and os.name == "nt":
        kernel32 = _kernel32()
        if kernel32 is not None:
            kernel32.CloseHandle.restype = ctypes.c_int
            kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
            kernel32.CloseHandle(job)


def run_limited(args, timeout, watchdog=None):
    """Run hz with a timeout and optional watchdog.

    Returns (returncode, stdout_text, stderr_text, limit_reason). When a limit
    fires, limit_reason is a short string ("timeout", "extract-bytes", ...)
    and the whole process tree (hz + worker) is terminated.
    """
    with tempfile.TemporaryFile() as out_file, tempfile.TemporaryFile() as err_file:
        job = create_kill_job()
        if os.name == "nt" and not job:
            raise OSError("could not create a Job Object; refusing to run hz without a whole-tree watchdog")
        process = None
        try:
            if os.name == "nt":
                # Start suspended, assign to the Job Object, and only then resume: hz must
                # not execute a single instruction (or spawn Worker) before it is in the job.
                process = subprocess.Popen(
                    [str(HZ), *args], stdout=out_file, stderr=err_file,
                    creationflags=_CREATE_SUSPENDED,
                )
                if not assign_job(job, process):
                    raise OSError(f"AssignProcessToJobObject failed for pid {process.pid}; terminating the suspended process instead of running it uncontained")
                resume_suspended_process(process)
            else:
                process = subprocess.Popen(
                    [str(HZ), *args], stdout=out_file, stderr=err_file,
                )
            reason = None
            start = time.monotonic()
            try:
                while process.poll() is None:
                    elapsed = time.monotonic() - start
                    if elapsed > timeout:
                        reason = "timeout"
                    elif watchdog is not None:
                        reason = watchdog()
                    if reason:
                        terminate_job(job, process)
                        break
                    time.sleep(0.05)
                try:
                    returncode = process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    if reason is None:
                        reason = "timeout"
                    terminate_job(job, process)
                    returncode = process.wait(timeout=10)
            finally:
                if process.poll() is None:
                    terminate_job(job, process)
                    try:
                        process.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        pass
        except Exception:
            # Startup/assignment/resume failure: never leave a suspended or partially
            # started process behind. It is not treated as a completed fuzz case.
            if process is not None and process.poll() is None:
                terminate_job(job, process)
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    pass
            raise
        finally:
            close_kill_job(job)
        out_file.seek(0)
        err_file.seek(0)
        out = out_file.read().decode("utf-8", "replace")
        err = err_file.read().decode("utf-8", "replace")
        return returncode, out, err, reason


def run(args, cwd=None, timeout=20):
    return subprocess.run(
        [str(HZ), *args], cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout
    )


def create_seeds():
    """Create every seed and require a clean baseline test; returns seed info.

    Each item is a dict: {"path": Path, "password": str|None}.
    """
    src = BASE / "src"
    src.mkdir()
    (src / "hello.txt").write_bytes(b"HelloZip fuzz seed 0123456789 abcdef\n" * 300)
    (src / "small.bin").write_bytes(bytes(range(256)) * 5)
    sub = src / "dir" / "nested"
    sub.mkdir(parents=True)
    (sub / "中文名.txt").write_bytes(b"unicode payload " * 50)
    (sub / "empty.bin").write_bytes(b"")
    (src / "empty-dir").mkdir()
    seeds = []
    failures = []
    for name, fmt, method, level, uses_password, headers, mode in SEED_SPECS:
        password = PASSWORD if uses_password else None
        output = SEEDS / name
        input_path = src if mode == "dir" else src / "hello.txt"
        args = ["a", str(output), str(input_path), "-f", fmt]
        if method:
            args += ["-m", method]
        if level:
            args += ["-l", level]
        if password:
            args += ["-p", password]
        if headers:
            args += ["--he"]
        try:
            p = run(args)
        except Exception as exc:  # noqa: BLE001 - record every seed failure
            failures.append(f"{name}: {exc}")
            continue
        if p.returncode != 0 or not output.is_file():
            failures.append(f"{name}: create rc={p.returncode} {p.stderr.decode('utf-8', 'replace')[:200]}")
            continue
        test_args = ["t", str(output)] + (["-p", password] if password else [])
        test = run(test_args)
        if test.returncode != 0:
            failures.append(f"{name}: clean baseline test rc={test.returncode} {test.stderr.decode('utf-8', 'replace')[:200]}")
            continue
        seeds.append({"path": output, "password": password})
    if failures:
        print("SEED FAILURES:")
        for item in failures:
            print("  " + item)
    return seeds, failures


def mutate(data: bytes, rng: random.Random):
    buf = bytearray(data)
    op = rng.randrange(8)
    if op == 0 and len(buf) > 1:  # truncate
        return bytes(buf[: rng.randrange(0, len(buf))]), "truncate"
    if op == 1 and buf:  # single byte flip
        for _ in range(rng.randint(1, 4)):
            i = rng.randrange(len(buf))
            buf[i] ^= 1 << rng.randrange(8)
        return bytes(buf), "bitflip"
    if op == 2 and buf:  # random range overwrite
        i = rng.randrange(len(buf))
        n = min(len(buf) - i, rng.choice([1, 2, 4, 8, 16, 32, 64, 256]))
        buf[i : i + n] = bytes(rng.randrange(256) for _ in range(n))
        return bytes(buf), "overwrite"
    if op == 3 and buf:  # zero a range
        i = rng.randrange(len(buf))
        n = min(len(buf) - i, rng.choice([4, 16, 64, 256, 1024]))
        buf[i : i + n] = b"\x00" * n
        return bytes(buf), "zero"
    if op == 4:  # append garbage
        return bytes(buf) + bytes(rng.randrange(256) for _ in range(rng.choice([1, 16, 64, 512, 4096]))), "append"
    if op == 5 and buf:  # truncate and append garbage
        cut = rng.randrange(0, len(buf))
        return bytes(buf[:cut]) + bytes(rng.randrange(256) for _ in range(rng.choice([16, 128, 1024]))), "trunc-app"
    if op == 6 and len(buf) > 16:  # duplicate a chunk
        i = rng.randrange(len(buf) - 16)
        n = rng.randrange(1, min(512, len(buf) - i))
        buf[i : i + n] = buf[i : i + n] * 2
        return bytes(buf), "dup-chunk"
    # random small buffer
    return bytes(rng.randrange(256) for _ in range(rng.randrange(0, 4096))), "random"


def dir_stats(path: Path):
    """Return (file_count, total_bytes) for an extraction directory."""
    files = 0
    total = 0
    try:
        for root, _dirs, names in os.walk(path):
            for name in names:
                files += 1
                try:
                    total += os.path.getsize(os.path.join(root, name))
                except OSError:
                    pass
    except OSError:
        pass
    return files, total


def remove_tree(path: Path):
    """Best-effort recursive delete that also removes read-only files."""
    def _on_error(func, target, _exc):
        try:
            os.chmod(target, 0o700)
            func(target)
        except OSError:
            pass

    if path.exists():
        shutil.rmtree(path, onerror=_on_error)


def build_command(mode: str, mutant: Path, password, extract_dir):
    """Return the hz argument vector for one mutant in the given mode."""
    pwd = ["-p", password] if password else []
    if mode == "t":
        return ["t", str(mutant), *pwd]
    if mode == "l":
        return ["l", str(mutant), "--json", *pwd]
    return ["x", str(mutant), "-o", str(extract_dir), "--overwrite", *pwd]


def check_common(returncode, stdout, stderr, mode):
    """Return a list of suspicious findings shared by all modes."""
    suspicious = []
    if returncode not in (0, 1, 3):
        suspicious.append(f"rc={returncode}")
    if "Unhandled exception" in stderr or "   at " in stderr or "Stack trace" in stderr:
        suspicious.append("stacktrace")
    if "异常退出" in stderr or "连接异常中断" in stderr or "worker stderr" in stderr:
        suspicious.append("worker-fault")
    if "启动或握手失败" in stderr or "Worker process exited before connecting" in stderr:
        suspicious.append("worker-startup-fault")
    if mode == "l" and returncode == 0:
        try:
            document = json.loads(stdout)
        except ValueError:
            suspicious.append("invalid-json")
        else:
            if not isinstance(document, dict) or not isinstance(document.get("entries"), list):
                suspicious.append("invalid-json-shape")
    return suspicious


def main(argv=None):
    global HZ, BASE, SEEDS, MUTANTS, EXTRACT_ROOT, PASSWORD

    parser = argparse.ArgumentParser(
        description="Mutated-archive smoke fuzzer for HelloZip (hz).",
        epilog="Environment: HZ_FUZZ_PER_SEED, HZ_FUZZ_SEED, HZ_FUZZ_HZ, HZ_FUZZ_PASSWORD, "
               "HZ_FUZZ_MODE, HZ_FUZZ_TIMEOUT, HZ_FUZZ_MAX_EXTRACT_BYTES, HZ_FUZZ_MAX_EXTRACT_FILES, "
               "HZ_FUZZ_KEEP (1 = keep the temp root for debugging)",
    )
    parser.add_argument("--mode", choices=("t", "x", "l"),
                        default=os.environ.get("HZ_FUZZ_MODE", "t"),
                        help="hz command to fuzz: t=test (default), l=list --json, x=extract")
    parser.add_argument("--per-seed", type=int, default=None,
                        help="mutants per seed (default HZ_FUZZ_PER_SEED or 36)")
    parser.add_argument("--seed", type=int, default=None,
                        help="PRNG seed (default HZ_FUZZ_SEED or 20261226)")
    args = parser.parse_args(argv)
    mode = args.mode

    per_seed = args.per_seed if args.per_seed is not None else int(os.environ.get("HZ_FUZZ_PER_SEED", "36"))
    seed_value = args.seed if args.seed is not None else int(os.environ.get("HZ_FUZZ_SEED", "20261226"))
    timeout = float(os.environ.get("HZ_FUZZ_TIMEOUT", "8"))
    max_bytes = int(os.environ.get("HZ_FUZZ_MAX_EXTRACT_BYTES", str(64 * 1024 * 1024)))
    max_files = int(os.environ.get("HZ_FUZZ_MAX_EXTRACT_FILES", "2000"))
    PASSWORD = os.environ.get("HZ_FUZZ_PASSWORD") or "fuzz-pw"
    HZ = Path(os.environ.get("HZ_FUZZ_HZ", str(DEFAULT_HZ)))

    if per_seed < 1:
        print(f"invalid HZ_FUZZ_PER_SEED={per_seed}", file=sys.stderr)
        return 2
    if timeout <= 0 or max_bytes <= 0 or max_files < 1:
        print("invalid timeout/extract limits", file=sys.stderr)
        return 2
    if not HZ.is_file():
        print(f"hz executable not found: {HZ}", file=sys.stderr)
        return 2

    BASE = Path(tempfile.mkdtemp(prefix="hz-fuzz-", dir=os.environ.get("TEMP", None)))
    SEEDS = BASE / "seeds"
    MUTANTS = BASE / "mutants"
    EXTRACT_ROOT = BASE / "extract"
    SEEDS.mkdir()
    MUTANTS.mkdir()
    EXTRACT_ROOT.mkdir()
    keep_base = os.environ.get("HZ_FUZZ_KEEP") == "1"
    exit_code = 0
    try:
        rng = random.Random(seed_value)
        seeds, seed_failures = create_seeds()
        print(f"mode={mode} seeds={len(seeds)} expected={len(SEED_SPECS)} base={BASE}")
        if seed_failures or len(seeds) != len(SEED_SPECS):
            print("ERROR: seed creation failed; refusing to report zero anomalies as success", file=sys.stderr)
            exit_code = 2
        else:
            cases = []
            for seed in seeds:
                data = seed["path"].read_bytes()
                for i in range(per_seed):
                    mutated, kind = mutate(data, rng)
                    name = f"{len(cases):04d}_{seed['path'].stem}_{kind}"
                    path = MUTANTS / (name + ".bin")
                    path.write_bytes(mutated)
                    cases.append({"path": path, "password": seed["password"], "kind": kind})
            print(f"mutants={len(cases)}")
            anomalies = []
            summary = {}
            start = time.time()
            for idx, case in enumerate(cases):
                mutant = case["path"]
                extract_dir = None
                watchdog = None
                if mode == "x":
                    extract_dir = EXTRACT_ROOT / mutant.stem
                    remove_tree(extract_dir)
                    extract_dir.mkdir(parents=True, exist_ok=True)

                    def watchdog(directory=extract_dir):
                        files, total = dir_stats(directory)
                        if files > max_files:
                            return "extract-files"
                        if total > max_bytes:
                            return "extract-bytes"
                        return None

                cmd = build_command(mode, mutant, case["password"], extract_dir)
                try:
                    returncode, out, err, reason = run_limited(cmd, timeout, watchdog)
                except Exception as exc:  # noqa: BLE001 - any launcher failure is an anomaly
                    if extract_dir is not None:
                        remove_tree(extract_dir)
                    anomalies.append({"file": mutant.name, "kind": "launch-error", "error": str(exc)[-400:]})
                    print("ANOMALY", mutant.name, "launch-error", exc)
                    continue

                summary[returncode] = summary.get(returncode, 0) + 1
                suspicious = check_common(returncode, out, err, mode)
                if reason and reason not in suspicious:
                    suspicious.append(reason)
                if mode == "x" and extract_dir is not None and reason is None:
                    files, total = dir_stats(extract_dir)
                    if files > max_files:
                        suspicious.append("extract-files")
                    if total > max_bytes:
                        suspicious.append("extract-bytes")
                if extract_dir is not None:
                    remove_tree(extract_dir)
                if suspicious:
                    anomalies.append({
                        "file": mutant.name, "kind": ",".join(suspicious), "rc": returncode,
                        "stdout": out[-300:], "stderr": err[-600:],
                    })
                    print("ANOMALY", mutant.name, suspicious, err[-200:].replace("\n", " | "))
                if (idx + 1) % 100 == 0:
                    print(f"progress {idx+1}/{len(cases)} elapsed={time.time()-start:.1f}s summary={summary}", flush=True)
            print(f"done mode={mode} cases={len(cases)} elapsed={time.time()-start:.1f}s summary={summary} anomalies={len(anomalies)}")
            for a in anomalies:
                print("ANOMALY_RECORD", a)
            if len(cases) == 0:
                print("ERROR: no mutants were produced", file=sys.stderr)
                exit_code = 2
            else:
                exit_code = 1 if anomalies else 0
    finally:
        # The fuzz root is always removed (success, failure, or exception), unless the
        # developer explicitly opts in to keeping it with HZ_FUZZ_KEEP=1 for debugging.
        if keep_base:
            # Keep mode: the root is intentionally retained; never claim it was removed.
            print("KEEP_BASE=" + str(BASE), flush=True)
        else:
            remove_tree(BASE)
            if BASE.exists():
                # A leftover temp root is a run failure even if all fuzz cases passed.
                print("ERROR: could not fully remove fuzz temp root " + str(BASE), file=sys.stderr, flush=True)
                exit_code = 1
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
