# `ARCH-5` — split the audio core

[← Builder Queue index](../BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-4`](../../archive/queue/ARCH-4.md). This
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

## 5a outcome (2026-12-03, branch `refactor/arch-5a-seams`)

Four commits, no new project:

1. **13 dead usings deleted** of `Radio.Infrastructure.Audio.Fingerprinting`, whose only type is `SoundFlowAudioTap`.
   The plan counted 10; `AudioController`, `AudioStateUpdateService` and `AudioServiceExtensions` were dead too.
2. **The engine clamps to `SourceGainLimits`** (`Audio/SoundFlow`, 0.0f..5.0f). `AudioPreferencePersistence.MinGain`
   and `MaxGain` alias it. Both are `const`, so every clamp compiles to the same literal. The engine no longer
   imports `Audio/Services`.
3. **`SrcVariableResampler` and `BufferLevelRatioController` moved to `Platform/Bluetooth/Native`**, with their
   tests and namespace. `AudioHotPathLoggingLintTests` was repointed. Logger categories are unchanged: the
   resampler logs through `PipeWireNativeStream`'s logger, and the controller does not log. The six
   `SrcVariableResamplerTests` that fail on Windows (`libsamplerate.so.0`) now have the namespace
   `Radio.Infrastructure.Tests.Platform.Bluetooth.Native`.
4. **The album art cache is passed by interface.** `BluetoothServiceFactory`, `IPlatformBluetoothServiceFactory`,
   `Radio.Bluetooth.Windows`, `AudioSourceFactory` and `FilePlayerAudioSource` take `IAlbumArtCacheService`.
   `AlbumArtCacheService.DetectMimeFromBytes` became `Radio.Core.Utilities.ImageMimeSniffer.Detect`, unchanged.
   The registrations already forwarded the interface to the singleton, and two new tests pin that the source
   factory and the platform Bluetooth factory receive it.

The engine → Cast contract (5a step 5) waits for 5b.

**Evidence.**
- **Build:** Release `--no-incremental` gives 32/0 on Windows and Linux. The warning set is the same 32;
  four locations moved up one line in the three files that each lost a using line.
- **Tests (gate filter, both platforms):** green, apart from the six known Windows resampler failures.
  Compared name by name with `ARCH-4`'s final run:
  - 4 MIME tests moved from `AlbumArtCacheServiceTests` to `Radio.Core.Tests` `ImageMimeSnifferTests`, and the
    pre-merge review fix renamed them from `DetectMimeFromBytes_*` to `Detect_*`;
  - the resampler and controller tests changed namespace;
  - one lint-theory case's display name follows the new path;
  - 3 tests are new (WebP, two injection tests);
  - nothing was lost.

  Core.Tests went 245 → 250 and Infrastructure.Tests 1,929 → 1,927.
- **DI:** the `AddSoundFlowAudio` and `AddFingerprinting` dumps (138 + 49 descriptors) are byte-identical,
  `main` vs branch.
- **Layering:** the 5.0 probe shows L1 compiling alone ([plan § 6](ARCH-5-plan.md#6-step-50-results-2026-12-03-measured-on-the-5a-branch)).

**Box checks (owner, after deploy): ✅ all four passed in live UAT, 2026-12-03,** on `39c9b23`. The deploy
was verified first: API and Web both reported `39c9b23`, the kiosk was live, and the new process logged no
`[ERR]` after startup.
- FM plays.
- At least 5 minutes of Bluetooth A2DP from the phone, with no new `[ERR]`.
- A local file with embedded tags and art shows its art.
- Bluetooth track art appears.

**Pre-merge review (independent, session model, 2026-12-03): nothing blocking.**
- **Fixed:**
  - a stale reason on Infrastructure's `InternalsVisibleTo` for `Radio.Bluetooth.Windows`, which still cited
    `DetectMimeFromBytes` (should-fix);
  - the `AudioSourceFactory.AlbumArtCache` doc, which left out the Bluetooth sources;
  - the `SourceGainLimits` summary, which named one of its three clamp uses;
  - the MIME test method names.
- **Left alone:**
  - `LogRateLimiterTests.cs:70` uses the old namespace as an arbitrary category label, which nothing keys on.
  - Step 2's "identical IL" rests on C# constant semantics (each clamp still loads the literals 0 and 5), with
    no IL dump recorded; the review accepted that reasoning.
