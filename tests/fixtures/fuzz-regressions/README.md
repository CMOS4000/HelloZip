# Fuzz regression corpus

This directory stores minimal inputs for defects confirmed by the night fuzz runners
(`tools/Invoke-NightFuzz.ps1`). The default test suites stay fast and deterministic: every
fuzz target is opt-in through `--fuzz --seconds N --seed S --work-dir D` on
`HelloZip.Engine.Tests.exe`, `HelloZip.Cli.Tests.exe` and `HelloZip.Core.Tests.exe`.

## Layout

- `manifest.json` lists every regression case (`phase`, `file`, `seed`, `case`, `expected`,
  `forbidden`, optional `notes`).
- One small artifact per case (`*.bin` for protocol/archive bytes, `*.json` for profile or
  option documents, `*.txt` for CLI token vectors), preferred size below 64 KiB. Larger archive
  samples should be produced by a small generator recorded in `notes`.
- Anomalies found by a live run are also written to `<work-dir>/findings/` by the runners; promote
  a confirmed one here with its seed/case/reproduction command.

## Rules

1. Cases are deterministic: replay uses the recorded `seed`/`case` or the exact bytes file.
2. Never commit secrets, user paths, or large temporary trees.
3. `expected` describes the safe contract (exit code, HRESULT/exception family, zero residue,
   fail-closed bytes unchanged); `forbidden` describes behavior that must never reappear
   (crash, hang, traversal write, password echo, silent corruption).
4. FZ-01/02 live in `HelloZip.Engine.Tests.exe`, FZ-04 in `HelloZip.Cli.Tests.exe`, FZ-05/06 in
   `HelloZip.Core.Tests.exe`. The orchestrator runs them sequentially on one thread with an
   isolated `%TEMP%\HelloZip.NightFuzz\<timestamp>-<seed>` directory and verifies zero worker or
   staging residue afterward.
