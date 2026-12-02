# `ARCH-4` — make Recognition standalone

[← Builder Queue index](../BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-3`](ARCH-3.md). No plan
yet; this dossier is the scope the owner approved.

## Why

`Radio.Fingerprinting` is described and packed as a standalone package, but uses `Radio.Core` in 8 files
(2026-12-02, namespace matching). Its tests, `Radio.Fingerprinting.Tests`, reference `Radio.Infrastructure`:
10 files import `Radio.Infrastructure.Audio.Fingerprinting[.Data]` (the SQLite repositories,
`SongRecRecognitionService`, `MetadataLookupService`, the background identification service), because those
types live in Infrastructure ([`ARCH-1`](ARCH-1.md) § Test-project references). So the package cannot be
built or tested without the console.

## Scope

1. Give `Radio.Fingerprinting` its own small contracts for what it takes from `Radio.Core` now.
2. Move the recognition pieces under `Audio/Fingerprinting` that are not tied to the audio engine into it
   (target name in ADR-037: `Radio.Recognition`; rename or not is the plan's call). The tap adapter
   (`SoundFlowAudioTap`) stays with the host or the engine.
3. The host adapts the package's contracts to `Radio.Core`.
4. `Radio.Fingerprinting.Tests` drops its `Radio.Infrastructure` reference, and joins `Libraries.slnf`.

## Constraints

- ⛔ Do not rename `useShazamForAllSources` or any persisted config key (`AUD-1`: the SQLite store row would
  orphan and Bluetooth art dies).
- The SQLite schema and file (`fingerprints.db`) do not change.
- `Radio.Configuration.Tests` binds `Radio.Fingerprinting.FingerprintingOptions`; keep the type or move the
  test with it.
- Run `pack-local.ps1` for the package to prove it packs without `Radio.Core`. Publishing it is not in scope
  (ADR-037: a package is produced once a second app consumes it).
