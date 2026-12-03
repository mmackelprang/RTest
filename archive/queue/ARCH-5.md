# `ARCH-5` — split the audio core

[← Builder Queue index](../../docs/BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../../docs/decisions/DECISION-LOG.md). Depends on [`ARCH-4`](ARCH-4.md). This
dossier is the scope the owner approved. **Highest risk of the five.**

📝 **2026-12-03: the plan is in [ARCH-5-plan.md](ARCH-5-plan.md).** It re-scopes the row: do the
re-measure (5.0) and in-place seams (5a) now, make the engine carve (5b) optional, and park Tuner, Bluetooth
and Abstractions until a second consumer exists or the open Bluetooth/SDR fix rows close. **The owner said
"continue" on 2026-12-03, taken as that recommendation**; 5.0 + 5a shipped (§ 5a outcome), and on the owner's
"Dispatch 5b" the engine carve was built (§ 5b outcome). The scope below is the original approval, kept for the record.

✅ **Closed 2026-12-03; row archived.** 5a ([#840](https://github.com/mmackelprang/RTest/pull/840), `39c9b23`) and 5b
([#844](https://github.com/mmackelprang/RTest/pull/844), `997aca4`) were both merged, deployed and passed the owner's box
checks the same day (§ 5b Box checks, Result). What the row does not do is listed in § Not done, at the end.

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

## 5b outcome (2026-12-03, branch `refactor/arch-5b-engine`)

The owner asked for 5b ("Dispatch 5b"). **The engine is its own project, `src/Radio.Audio.SoundFlow`.** No
registration, lifetime, order or log level changed; the only behaviour-adjacent change is the Cast tear-down's type
test, which now matches through an interface that only `GoogleCastOutput` implements.

**What moved** (`git mv`, 20 files, the set [plan § 6](ARCH-5-plan.md#6-step-50-results-2026-12-03-measured-on-the-5a-branch)
compiled alone): `Audio/SoundFlow/*` except `SDRSoundGenerator.cs` (it stays, it belongs to the tuner), and
`Audio/Sources/AudioSourceBase.cs`, `SourceMetadataPrecedence.cs`, `Primary/PrimaryAudioSourceBase.cs`,
`Primary/USBAudioSourceBase.cs`, `Events/EventAudioSourceBase.cs`. Namespaces follow the project:
`Radio.Infrastructure.Audio.SoundFlow` → `Radio.Audio.SoundFlow`, `Radio.Infrastructure.Audio.Sources[.Primary|.Events]`
→ `Radio.Audio.SoundFlow.Sources[.Primary|.Events]`. Each moved file differs from its original only in its
`namespace` line, except: `USBAudioSourceBase` (its engine `using`, and a `cref` to `BluetoothAudioSource` → `<c>`),
`SoundFlowAudioEngine` (the Cast seam, and a `cref` to `DiagnosticCaptureService` → `<c>`; both crefs pointed up into
Infrastructure, plan § 6), and `SoundFlowPlaybackService` (a comment about which log override governs its Debug lines).

**Commits:**
1. **Contract.** `IDisconnectableAudioOutput` (`Radio.Core`, one method:
   `DisconnectAsync(bool automaticAttempt, CancellationToken)`). `GoogleCastOutput` implements it with the method it
   already had; `TearDownCastOutputAsync` tests `_castOutput is IDisconnectableAudioOutput` where it tested
   `is Radio.Audio.Cast.GoogleCastOutput`. Same call, same condition (no other implementer, nothing subclasses
   `GoogleCastOutput`), same await and catch. The engine project therefore does not reference `Radio.Audio.Cast`.
   `CastDisconnectContractTests` (3) pins both halves; with the interface removed from `GoogleCastOutput` and the
   engine reverted to the class test, all three fail.
2. **Carve.** The new project references `Radio.Core`, `Radio.Configuration`, `Radio.Metrics`, `Radio.Fingerprinting`
   and SoundFlow 1.4.1; Infrastructure references it. Built alone with `GenerateDocumentationFile`: 0 errors, no
   CS1574.
3. **Consumers.** Usings and qualified names in `src`, `tests` and `tools`. `Radio.API`, `Radio.Bluetooth.Windows` and
   the AudioUAT tool reference the project directly (their own code names engine types, the 3c pattern); test
   projects get it through Infrastructure. `TappedOutputStreamTests` looked the internal type up by name in
   Infrastructure's assembly, which would have returned `null`; it now anchors on the engine's.
   **`InternalsVisibleTo`**, each measured by removing it and building the consumer (the csproj lists what each
   uses): `Radio.Infrastructure` (the concrete sources override `PrimaryAudioSourceBase`'s two `internal virtual`
   members, `KeepPlaceOnNextStop` and `PrepareForSwitchAwayAsync`; `AudioManager` calls them and `MarkActivated`;
   `FilePlayerAudioSource` constructs `SerializedMiniAudioEngine`; `DiagnosticCaptureService` uses the engine's
   diagnostic-modifier members), `Radio.Bluetooth.Windows` (`SerializedMiniAudioEngine`) and
   `Radio.Infrastructure.Tests`. `Radio.API.Tests` and `Radio.IntegrationTests` build without one. Infrastructure's
   four grants all still have a user, so none was removed. ⚠ An `internal virtual` overridden from another assembly
   compiles only through `InternalsVisibleTo`, and if the runtime did not put the override in the base's slot both
   calls (made through a `PrimaryAudioSourceBase` reference) would reach the base's no-op silently.
   `CrossAssemblyInternalOverrideTests` (2) pins the slot with `GetBaseDefinition`.
4. **Logging** (below).
5. **Lints.** `PlaybackKeyLintTests` and `EventSourceStopIsNotActivityGuardedLintTests` scan the old and the new
   `Sources` directories, each with its own file-count floor (old 7 and 9, new 2 and 4; counts 9/11 and 2/5).
   ⚠ With the old directory alone `PlaybackKeyLintTests`' match floors would still have passed (13 ≥ 12, 15 ≥ 14)
   while `USBAudioSourceBase` went unscanned. `AudioHotPathLoggingLintTests`' three `BufferedSoundGenerator` rows and
   `PlaybackDeviceLifecycleGatingTests` point at the new files, and the hot-path lint fails a missing file by name.
   Checked by mutation: a minted `_playbackId` and a bool-guarded stop in the moved `USBAudioSourceBase` fail the two
   source lints, and a `_logger.LogDebug` in the moved `GenerateAudio` fails the hot-path lint. No other test names a
   moved path (the remaining scans walk all of `src/` or match by file name).
6. **Review fixes** (comments only), below.

**Registrations** stay in Infrastructure's `AddSoundFlowAudio`; the new project exports no `Add*`. A throwaway app
dumped `AddSoundFlowAudio` + `AddFingerprinting` on `main` `648802a6` and on the branch: Windows 137 + 49
descriptors, Linux 138 + 49, on both trees. **Four lines differ, each only in the namespace of a type name**
(`SoundFlowMasterMixer`, `SoundFlowDeviceManager`, `SoundFlowAudioEngine`, `SoundFlowPlaybackService`, at the same
indexes 21/23/25/27, same lifetimes, same implementation kind); with `Radio.Infrastructure.Audio.SoundFlow.` mapped to
`Radio.Audio.SoundFlow.` the dumps are identical on both platforms.

### Logging

Every category's effective level under the shipped `src/Radio.API/appsettings.json` is unchanged.

| Logger | Category before | Category after | Effective level before → after |
|---|---|---|---|
| `SoundFlowAudioEngine` (and `FingerprintTapModifier`, which writes through the engine's logger) | `Radio.Infrastructure.Audio.SoundFlow.SoundFlowAudioEngine` | `Radio.Audio.SoundFlow.SoundFlowAudioEngine` | Information → Information |
| `SoundFlowDeviceManager`, `SoundFlowMasterMixer`, `SoundFlowPlaybackService` | `Radio.Infrastructure.Audio.SoundFlow.*` | `Radio.Audio.SoundFlow.*` | Information → Information |
| `BufferedSoundGenerator` (drift, underrun, stats lines) | its owner's: `...Audio.Sources.Primary.{BluetoothAudioSource, SDRRadioAudioSource, GenericUSBAudioSource, VinylAudioSource}`, `...Platform.Bluetooth.LinuxBluetoothService`, Windows BT's | unchanged | Warning → Warning |
| The source bases (`AudioSourceBase`, `PrimaryAudioSourceBase`, `USBAudioSourceBase`, `EventAudioSourceBase`) | the derived source's `ILogger<Derived>`, `Radio.Infrastructure.Audio.Sources.*` | unchanged | Warning → Warning |
| `BalanceModifier`, `LimiterModifier`, `VisualizationTapModifier`, `BufferedTapModifier`, `SineToneGenerator`, `TappedOutputStream`, `SerializedMiniAudioEngine`, `NativeAudioDeviceGate`, `SourceGainLimits`, `SourceMetadataPrecedence` | no logger | — | — |

The override key `"Radio.Infrastructure.Audio.SoundFlow": "Information"` became `"Radio.Audio.SoundFlow": "Information"`.
Without it the engine would still log at Information (under `Radio`), but it would lose its own runtime switch (LOG-5)
and raising `Radio` would raise it. The old key would have named no logger: `SDRSoundGenerator`, the one type left in
that namespace, takes its logger from a caller and nothing in `src/` constructs it. So `GET /api/system/logging/levels`
lists `Radio.Audio.SoundFlow` where it listed `Radio.Infrastructure.Audio.SoundFlow`, and a `PUT` to the old name
returns 404. The DevTray *Verbose logs* card lowers every `Radio*` switch, so it covers the new one. The
`🔄 Clock drift compensation` line (`BufferedSoundGenerator`, through its owner's logger) and `🔬 PipeWire OnProcess`
(`OnProcessStatsWindow`, not moved) keep their categories, so `bt_drift_analyze.py` and `bt_stall_detect.py` are
unaffected (one docstring path updated). `ShippedLogLevelsTests`: the switch assertion follows the key; 8 cases pin the
four engine categories at Information with Debug dropped (with and without the deploy overlay); 8 pin that each derived
source's category is still its old string and stays under the Warning hold. Checked by mutation: with the key removed
10 fail, at Warning 11 fail. `deploy/*/appsettings.Production.json` have no Serilog section.

### Evidence

**Gates on `29bc21c0`** (the last code commit; later commits are docs only):

| | Windows (SDK 10.0.400) | Linux (WSL, `~/dotnet10`) |
|---|---|---|
| `RadioConsole.sln -c Release --no-incremental` | 32 / 0, 34 s | 32 / 0, 20 s |
| Warning locations | the same 32 as `main`: three moved with their files (`SoundFlowPlaybackService.cs` ×2, `USBAudioSourceBase.cs`, now under `src/Radio.Audio.SoundFlow`), and `BluetoothAudioSource.cs:783` is `:785` (two `using` lines). The new project adds none | identical to Windows, and the same transformation of Linux `main`'s list |
| Tests (gate filter) | green but the six known `SrcVariableResamplerTests`; Infrastructure.Tests 1,924 passed, 6 failed, 2 skipped of 1,932 (1 m 40 s) | all green; Infrastructure.Tests 1,931 passed, 1 skipped of 1,932 (47 s, as on `main`) |

**Test accounting**, TRX name lists, Linux `main` `648802a6` against `29bc21c0` (Windows head identical to Linux head
but for one Dsp display name that renders `-∞` on Windows and `-Infinity` on Linux, on `main` too):

| Project | `main` | 5b | Change |
|---|---|---|---|
| Radio.Infrastructure.Tests | 1,927 | **1,932** | +3 `CastDisconnectContractTests`, +2 `CrossAssemblyInternalOverrideTests`; 3 `AudioHotPathLoggingLintTests` theory rows renamed (their path argument is the new path) |
| Radio.API.Tests | 773 | **789** | +16 `ShippedLogLevelsTests` (8 engine, 8 derived sources) |
| Every other project | unchanged | unchanged | name lists identical |

No test lost; no FQN changed beyond the three theory display names.

**Publish diff** (deploy-shaped, `-f net10.0 -r linux-x64`, framework-dependent, Linux): 76 → 79 files. Added
`Radio.Audio.SoundFlow.dll` (164,352 bytes), `.pdb`, `.xml`; `deps.json` libraries 46 → 47 (the project; the package set
is identical). `Radio.Audio.SoundFlow/1.0.0` depends on Configuration, Core, Fingerprinting, Metrics and SoundFlow only (no
Cast). Changed: `Radio.Infrastructure.dll` 1,087,488 → 933,376 (the moved code), its `.pdb`/`.xml`; `Radio.Audio.Cast.dll`
235,008 → 235,520 (`GoogleCastOutput` implements the interface); `Radio.Core` `.dll` same size, `.xml` +1,746 (the
interface's docs); `Radio.API.dll` 2,887,680 → 2,884,608 and `.xml` −90 (type references and embedded doc IDs name the
shorter namespace); `Radio.Audio.Dsp`, `Radio.Display`, `Radio.Input`, `Radio.Weather` same size with a few bytes
different (they reference `Radio.Core`, whose content changed); `appsettings.json` +448 (the key and the note);
`deps.json`. `runtimeconfig.json` byte-identical.

**Other measurements.** `Radio.Audio.SoundFlow` alone, `--no-incremental`, Linux: 2 s, building Core, Configuration,
Metrics and Fingerprinting with it. Every `.slnf` builds on Linux (Web 8 warnings, Tuner 0, Libraries 3, Leaves 3,
all 0 errors). **Not added to any `.slnf`**: Libraries is the five packages, and Leaves pairs each carved project with
its own tests, which the engine does not have until 5e.

### Pre-merge review

One reviewer (session model), read-only, briefed to falsify the comments, the logging table and the claims above.
**No HIGH.** It found the moved files differ only as listed, the Cast tear-down binds to the same method, the
consumer rewrite re-qualifies only, the two named `internal virtual` members are the only cross-boundary overrides,
the `InternalsVisibleTo` comments match the code, the logging table holds (including Serilog's dot-boundary prefix
match, so `Radio.Audio.SoundFlow` does not shadow `Radio.Audio.Cast`), and the registrations are unchanged.
- **MEDIUM** (fixed in the docs commit): `docs/architecture.md`, `CLAUDE.md`'s LOG-2 note, `docs/fingerprinting.md`,
  `docs/known-issues-and-future-work.md` and `bt_drift_analyze.py`'s docstring still placed the engine in
  Infrastructure.
- **LOW** (fixed): `SoundFlowPlaybackService`'s comment said its Debug lines never reach the box (true by default
  only, LOG-5); "only `GoogleCastOutput` implements" is now stated as of 5b, with what a second implementer would get;
  `EventSourceStopIsNotActivityGuardedLintTests` now says it collects bool fields per file, so a base-class flag tested
  in a derived file is not caught (pre-existing, more likely now the bases are elsewhere);
  `SoundFlowAudioEngineActiveOutputTests` points at the interface seam.
- **LOW** (left): the carve commit does not build on its own (consumers follow in the next commit); squash-merge.
  `LogRateLimiterTests.cs:70` uses an old namespace as an arbitrary category string that nothing keys on (as noted in 5a).

### Box checks (owner, after deploy)

Not exercised here: no box access. Read the deployed SHA first (`curl -s http://radio:5000/api/health/version`, and
`:5002`).
1. Every source audible: FM, Bluetooth (phone on hci0, `bluetoothctl select 78:20:51:F5:FB:A7` first), a local file,
   vinyl, and TTS with the music ducking under it.
2. Cast to the Office speaker and back to local.
3. Volume, balance and mute.
4. The visualizer animates.
5. No new `[ERR]` after startup in the file sink, and `curl -s http://radio:5000/api/system/logging/levels` lists
   `Radio.Audio.SoundFlow` at Information (configured Information) and no `Radio.Infrastructure.Audio.SoundFlow`.
6. The engine's Information lines carry the new category:
   `grep -h '\[Radio\.Audio\.SoundFlow\.' /opt/radio-console/logs/radio-*.txt | head` shows the startup's engine and
   device-selection lines.

### Result (2026-12-03, box on `997aca4`)

Deployed on the owner's ask with `Deploy-ToLinux.ps1`: exit 0, API and Web both report `997aca4`, kiosk live (14
established connections to `:5002`).

- **Checks 1–4 PASSED** (owner, on the box: "audio checks pass"): every source audible (FM, Bluetooth, a local file,
  vinyl, TTS with the music ducking), Cast to the Office speaker and back, volume, balance and mute, and the visualizer.
- **Check 5 PASSED** (read off the box by the coordinator): no `[ERR]` from the new radio-api process since startup;
  the journal shows only the usual startup warnings plus the Office speaker's expected DirectChannel → HttpMp3
  fallback Warning (`AUD-112`). `/api/system/logging/levels` lists `Radio.Audio.SoundFlow` at Information,
  configured Information, and no `Radio.Infrastructure.Audio.SoundFlow`.
- **Check 6 PASSED** (coordinator): 28 file-sink lines under `[Radio.Audio.SoundFlow.` after startup, including the
  engine's initialisation (48 kHz, stereo, 1024-sample buffer) and device selection; none under the old category.

## Not done

Recorded so the parked work does not disappear with the archived row. None of these is a queue row; each needs the
owner to file one.

| Slice | State | Why |
|---|---|---|
| 5c `Radio.Tuner` | Parked | No second consumer, and the open rows `AUD-113`, `AUD-83`, `AUD-114`, `AUD-25`, `AUD-20`, `AUD-4` touch these files; a move would collide with their fixes and confound their UAT ([plan](ARCH-5-plan.md) § 4). If unparked, Tuner before Bluetooth |
| 5d `Radio.Bluetooth` | Parked | Same reason (plan § 4); its own open rows are `AUD-113`, `AUD-83`, `AUD-114`, `AUD-25` (plan § 3) |
| 5e engine tests out of Infrastructure.Tests | Engine part: filed and done as [`ARCH-6`](../../docs/queue/ARCH-6.md) (owner: "Let's do 5e", 2026-12-03). Bluetooth and SDR parts: waiting | The plan neither recommended nor parked it. The engine's own tests are in `tests/Radio.Audio.SoundFlow.Tests` (in `Leaves.slnf`), which references no Infrastructure. The Bluetooth and SDR test moves wait for 5d and 5c, since their code has not left Infrastructure |
| 5f `Radio.Audio.Abstractions` | Parked | Not a prerequisite: every carve compiles against Core (plan § 3) |
| 5g rename the host | Not done | The plan recommends against it (plan § 3) |
