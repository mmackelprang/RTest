# `ARCH-5` — split the audio core

[← Builder Queue index](../BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-4`](ARCH-4.md). This
dossier is the scope the owner approved. **Highest risk of the five.**

📝 **2026-12-03: the plan is in [ARCH-5-plan.md](ARCH-5-plan.md).** It re-scopes the row: do the
re-measure (5.0) and in-place seams (5a) now, make the engine carve (5b) optional, and park Tuner, Bluetooth
and Abstractions until a second consumer exists or the open Bluetooth/SDR fix rows close. **The owner said
"continue" on 2026-12-03, taken as that recommendation**; 5.0 + 5a are in progress. The scope below is the
original approval, kept for the record.

## Why

What remains in `Radio.Infrastructure` after `ARCH-2`…`ARCH-4` is the audio core: `Audio/Services` (11.4k
lines), `Audio/Sources` (9.8k), `Audio/SoundFlow` (7.2k), Bluetooth (10.2k). By `using`/namespace matching
(2026-12-02, not a compiler graph), Services and Sources name each other, and SoundFlow is the hub that
Services, Sources, Outputs, Diagnostics and Bluetooth all use. `Radio.Core`'s `Interfaces/Audio` holds 33
contract files for every domain.

## Scope

1. Audio contracts out of `Radio.Core` into `Radio.Audio.Abstractions`.
2. Break the Sources ↔ Services cycle.
3. Move `Radio.Audio.SoundFlow` (engine), `Radio.Tuner` (RTLSDRCore, the SDR source, band switching,
   presets, band map) and `Radio.Bluetooth` out.
4. What is left becomes `Radio.Console.Host`: AudioManager, ducking, announcements, play history, DI
   composition.

## Before committing to it

- **Measure what `ARCH-1` and `ARCH-2` saved first** (ADR-037). If the build and test times they and
  `ARCH-3` bought are enough, this row can be re-scoped or parked by the owner.
- Plan each carve by building the moved project alone before moving anything else. The text-matched
  dependency facts can miss references; a carve that finds one stops and re-plans.

## Risks

- The Bluetooth capture path and the SDR source reach into the engine (`SoundFlowPlaybackService`,
  `BufferedSoundGenerator`, the mixer). Behaviour, not just compilation, is at stake: these paths have
  shipped silent-audio bugs that a green suite did not catch (`CLAUDE.md` § *Pre-Merge Review*).
- PipeWire native interop (`libpw_helper`, pinning) and `InternalsVisibleTo` seams.
- Needs box UAT with real audio on every moved source: FM, Bluetooth A2DP, file, vinyl, Cast, TTS.
