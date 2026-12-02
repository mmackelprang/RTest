# `ARCH-4` — make Recognition standalone

[← Builder Queue index](../BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-3`](ARCH-3.md). No plan
yet; this dossier is the scope the owner approved.

## Why

`Radio.Fingerprinting` is described and packed as a standalone package, but uses `Radio.Core` in 8 files
(2026-12-02, namespace matching). Its tests, `Radio.Fingerprinting.Tests`, reference `Radio.Infrastructure`
for **one type**: `FingerprintDbContext` (`src/Radio.Infrastructure/Audio/Fingerprinting/Data/`), the
`IFingerprintDataConnection` implementation the SQLite repository tests open, in 5 files. Five more files
import `Radio.Infrastructure.Audio.Fingerprinting`, whose only type is `SoundFlowAudioTap`, and use nothing
from it. The repositories and services under test already live in `Radio.Fingerprinting`
([`ARCH-1`](../../archive/queue/ARCH-1.md) § Test-project references, corrected by its pre-merge review). So the edge is small,
but the package still needs `Radio.Core` to build and the console's Infrastructure to be tested.

## Scope

1. Give `Radio.Fingerprinting` its own small contracts for what it takes from `Radio.Core` now.
2. Move the recognition pieces under `Audio/Fingerprinting` that are not tied to the audio engine into it
   (target name in ADR-037: `Radio.Recognition`; rename or not is the plan's call). The tap adapter
   (`SoundFlowAudioTap`) stays with the host or the engine.
3. The host adapts the package's contracts to `Radio.Core`.
4. `Radio.Fingerprinting.Tests` drops its `Radio.Infrastructure` reference (move `FingerprintDbContext`
   into the package or give the tests their own connection; delete the dead usings), and joins
   `Libraries.slnf`.

## Constraints

- ⛔ Do not rename `useShazamForAllSources` or any persisted config key (`AUD-1`: the SQLite store row would
  orphan and Bluetooth art dies).
- The SQLite schema and file (`fingerprints.db`) do not change.
- `Radio.Configuration.Tests` binds `Radio.Fingerprinting.FingerprintingOptions`; keep the type or move the
  test with it.
- Run `pack-local.ps1` for the package to prove it packs without `Radio.Core`. Publishing it is not in scope
  (ADR-037: a package is produced once a second app consumes it).
