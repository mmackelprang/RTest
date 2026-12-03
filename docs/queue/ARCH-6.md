# `ARCH-6` — move the audio engine's tests out of `Radio.Infrastructure.Tests`

[← Builder Queue index](../BUILDER_QUEUE.md)

📋 **Filed 2026-12-03** by the Builder, on the owner's "Let's do 5e". It is the engine part of
[`ARCH-5`](../../archive/queue/ARCH-5.md)'s slice 5e ([plan](../../archive/queue/ARCH-5-plan.md) § 3, row 5e), which the
plan neither recommended nor parked and which `ARCH-5` closed without doing (§ Not done). `ARCH-5b` carved the engine into
`src/Radio.Audio.SoundFlow` and left its tests in `tests/Radio.Infrastructure.Tests`.

**Scope:** the engine's own tests only. Moving the Bluetooth and SDR tests waits for slices 5d and 5c (parked), since that
code has not left Infrastructure. No production code changes beyond `InternalsVisibleTo` grants.

✅ **Shipped in [#TBD](https://github.com/mmackelprang/RTest/pull/TBD) (branch `test/arch-6-engine-tests`, from `main`
`925c3f62`). No box UAT: the change is tests, project files and docs only, and nothing is deployed.** The proof is the TRX
accounting below, on both platforms.

## Outcome

`tests/Radio.Audio.SoundFlow.Tests` is new. It references `src/Radio.Audio.SoundFlow` (and through it `Radio.Core`,
`Radio.Configuration`, `Radio.Metrics` and `Radio.Fingerprinting`), plus two test instruments (below). **It references
nothing from Infrastructure**: built alone it builds Core, Configuration, Metrics, Fingerprinting, AudioAnalysis, Dsp, the
engine and itself (Linux, `--no-incremental`). It is in `RadioConsole.sln` (under `tests`) and in `Leaves.slnf`, with the
engine and `Radio.Fingerprinting`.

**272 tests moved, in 25 classes; none lost, none added** (§ Evidence). 26 files moved with `git mv` and changed only their
`namespace` line, and two new files split the hot-path lint:

| From `tests/Radio.Infrastructure.Tests/` | To `tests/Radio.Audio.SoundFlow.Tests/` | Namespace |
|---|---|---|
| `Audio/SoundFlow/*` (14 files: `BufferedSoundGenerator{,Diagnostics,Priming}Tests`, `BufferedTapModifierTests`, `DeviceFreePlaybackService`, `FmAudioDropoutDiagnosticTests`, `LimiterModifierTests`, `NativeAudioDeviceGateTests`, `NoRawMiniAudioEngineConstructionTests`, `OutputTapDiagnosticsContractTests`, `PlaybackDeviceLifecycleGatingTests`, `SoundFlowPlaybackService{Transport,VolumeReporting}Tests`, `TappedOutputStreamKeepAliveTests`) | root | `Radio.Audio.SoundFlow.Tests` |
| `Audio/` (8 files: `DeviceLessPlaybackService`, `SoundFlowAudioEngine{,ActiveOutput}Tests`, `SoundFlowDeviceManager{,Display,OptionsChange}Tests`, `SoundFlowMasterMixerTests`, `TappedOutputStreamTests`) | root | `Radio.Audio.SoundFlow.Tests` |
| `Audio/Diagnostics/PipelineDistortionTests` | `Diagnostics/` | `...Tests.Diagnostics` |
| `Audio/Sources/{AudioSourceBaseStopTests, SourceMetadataPrecedenceTests}` | `Sources/` | `...Tests.Sources` |
| `Audio/Sources/Primary/USBCaptureDeviceSelectionTests` | `Sources/Primary/` | `...Tests.Sources.Primary` |
| `Audio/AudioHotPathLoggingLintTests` (3 of its 8 rows) | `AudioHotPathLoggingLintTests` + `HotPathLint` (new) | `Radio.Audio.SoundFlow.Tests` |

The layout follows `src/Radio.Audio.SoundFlow` (engine at the root, source bases under `Sources/`).

## Decisions

Each wrinkle the brief named, and the ones the compiler found.

1. **The candidate set.** A text grep found 27 files that mention `Radio.Audio.SoundFlow` and name no `Radio.Infrastructure.*`
   code. The compiler settled the rest: 25 of them moved whole and built in the new project with no Infrastructure
   reference once the two instrument references and one `InternalsVisibleTo` grant (Dsp) were in place (the first compile
   of the new project alone failed only on Dsp's `WaveformAnalyzer`). `CastDisconnectContractTests` stays (item 2), and
   `AudioHotPathLoggingLintTests` was split (item 3). One file the grep missed moved, making 26:
   **`NoRawMiniAudioEngineConstructionTests`** names no engine type (it scans text), but it enforces the engine's own
   invariant (every `MiniAudioEngine` comes from `SerializedMiniAudioEngine.Create`) and needs only the repository root. It
   still scans all of `src/`, Infrastructure included; mutation M3 below put the offending line in an Infrastructure file
   and the test, now in the engine's project, failed. No other test of an engine type was missed: `BalanceModifier`,
   `VisualizationTapModifier`, `SineToneGenerator`, `SerializedMiniAudioEngine` and the source bases appear, outside the
   candidate set, only in files that also use Infrastructure code (below) or in `WasapiLoopbackTests` (Bluetooth).
2. **`CastDisconnectContractTests` stays** in `Radio.Infrastructure.Tests/Audio/SoundFlow`. It pins the Cast ↔ engine
   contract (`GoogleCastOutput` implements `IDisconnectableAudioOutput`, and the engine's tear-down calls it), so it needs
   `Radio.Audio.Cast` as much as the engine. A Cast reference would make the engine's test project depend on a sibling
   carve for one contract test.
3. **The hot-path lint is split by the project that owns the file.** Of `AudioHotPathLoggingLintTests`' 8 rows, 3 are the
   engine's (`BufferedSoundGenerator.GenerateAudio`, `CompensateClockDrift`, `ApplyCrossfadeFloat`) and 5 are Bluetooth's
   (`PipeWireNativeStream.OnProcess`, three `OnProcessStatsWindow` members, `SrcVariableResampler.Process`). Moving the class
   whole would have put Bluetooth lints in the engine's project, which is 5d's business. The engine's 3 rows moved to a class
   of the same name in the new project; the 5 Bluetooth rows stay in Infrastructure.Tests' class. The mechanics (the
   forbidden and lock patterns, body extraction, the repository-root walk, and the missing-file assertion added in 5b) are
   one file, `HotPathLint.cs`, in the new project and compiled into Infrastructure.Tests by link, so the halves cannot
   disagree about what is forbidden. Test names: the engine rows' FQNs change by namespace only, the Bluetooth rows' are
   unchanged. Both halves were shown to bite (M1, M4).
4. **Shared helpers are moved and linked back, not copied.** `DeviceLessPlaybackService` (used by
   `SoundFlowPlaybackServiceVolumeReportingTests`, which moved, and by `AnnouncementServiceOutcomeTests`,
   `DuckingReachesTheActiveSourceTests` and `AudioSourceBasePlayStateTests`, which stay) and `DeviceFreePlaybackService`
   (used by `SoundFlowPlaybackServiceTransportTests`, which moved, and by `BluetoothAudioSourceTests`,
   `AudioFileEventSourceStopReachesThePlaybackServiceTests` and `FilePlayerAudioSourceTests`, which stay) live in the new
   project and are compiled into Infrastructure.Tests with `<Compile Include=... Link=...>`, the pattern `ARCH-3b` and
   `ARCH-3c` used. Both are `internal`, so each assembly has its own copy and nothing collides. The six stayers changed a
   `using` line or a qualified name to the helpers' new namespace, `Radio.Audio.SoundFlow.Tests`; nothing else.
5. **Two test-instrument references.** `PipelineDistortionTests` measures with `Radio.AudioAnalysis` (a dependency-free
   package), and `FmAudioDropoutDiagnosticTests.WaveformVisualization_CapturesZeroGaps` feeds the engine's output to
   `Radio.Audio.Dsp`'s internal `WaveformAnalyzer`. Infrastructure.Tests got both through its own references. The new project
   references both; neither is Infrastructure, and Dsp depends on `Radio.Core` only. The alternative, leaving two engine
   test classes behind for one instrument each, was worse.
6. **`InternalsVisibleTo`, each measured by removing the grant and building the consumer** (the `ARCH-5b` method):
   - `Radio.Audio.SoundFlow` → **`Radio.Audio.SoundFlow.Tests`** (new). Without it the project fails on
     `SoundFlowPlaybackService.RegisterComponentForTests`, `SoundFlowDeviceManager.UpdateDeviceCache`, `TappedOutputStream`
     (`CreateReader`, `GetAvailableForReader`), `NativeAudioDeviceGate`, `SerializedMiniAudioEngine`,
     `USBAudioSourceBase.CaptureDeviceMatch` and `SelectCaptureDevice`, and `BufferedSoundGenerator.IsDue`.
   - `Radio.Audio.SoundFlow` → **`Radio.Infrastructure.Tests` kept.** Re-measured after the move: without it Infrastructure.Tests
     fails on `MarkActivated` (`BluetoothAudioSourceTests`, `FilePlayerAudioSourceTests`, `AudioManagerActivationStampTests`),
     `PrimaryAudioSourceBase.LatestTrackBoundaryUtc` (`AudioManagerActivationStampTests`),
     `SoundFlowPlaybackService.RegisterComponentForTests` (`DuckingReachesTheActiveSourceTests`) and
     `SerializedMiniAudioEngine` (`USBAudioSourceTests`). The csproj comment now lists these instead of "the engine tests
     stay there until ARCH-5e".
   - `Radio.Audio.Dsp`: its grant to **`Radio.Infrastructure.Tests` moved to `Radio.Audio.SoundFlow.Tests`.** It existed for
     the one `WaveformAnalyzer` test (its comment called that "an SDR pipeline test"; it is a `BufferedSoundGenerator` one).
     Infrastructure.Tests builds without it.
7. **Path-reading lints still find their targets.** `HotPathLint`, `PlaybackDeviceLifecycleGatingTests` and
   `NoRawMiniAudioEngineConstructionTests` walk up from the test output directory to `RadioConsole.sln`, which the new
   project's `bin/` sits under just as Infrastructure.Tests' did. The first two keep their guards unchanged
   (`File.Exists` with the path in the message, in both; at least 7 gated lifecycle calls). `NoRawMiniAudioEngineConstructionTests`
   has neither a missing-file check nor a file-count floor, and never had; a missing `src/` makes it throw, not pass.
   Each passes on the head and fails under mutation (below).
8. **What stayed, and why** (the other half of the grep: files that mention the engine and also use Infrastructure code).
   `BluetoothAudioSourceTests`, `FilePlayerAudioSourceTests`, `SDRRadioAudioSourceFingerprintingTests`, `USBAudioSourceTests`
   (concrete sources); `AudioSourceBasePlayStateTests` (the bases' behaviour through Infrastructure's `TTSEventSource`,
   `AudioFileEventSource` and primary sources); `CrossAssemblyInternalOverrideTests` (pins Infrastructure's overrides of the
   engine's `internal virtual` members); `AudioManagerTests`, `AudioManagerActivationStampTests`, `AudioManagerDuckingLogTests`,
   `DuckingReachesTheActiveSourceTests`, `EventPlaybackServiceTests`, `CastConsoleVolumeFollowerTests` (Infrastructure's
   services); `SoundFlowMasterMixerLogSafetyTests` (Infrastructure's event sources and `Radio.Infrastructure.Tests.External`);
   `AdapterScopingTests`, `BluetoothServiceSelectionTests`, `CaptureNodeFollowTests` (Bluetooth). The six
   `SrcVariableResamplerTests` that fail on Windows (`libsamplerate.so.0`) are Bluetooth native and stay.

## Evidence

### Gates on `67bfef51` (the code commit; later commits are docs only)

| | Windows (SDK 10.0.400) | Linux (WSL, `~/dotnet10`) |
|---|---|---|
| `RadioConsole.sln -c Release --no-incremental` | **32 / 0**, 37 s | **32 / 0**, 20 s |
| Warning locations | the same 32 file:line locations as `main` (the 5b final run, whose `src`/`tests` are byte-identical to `925c3f62`); the new project adds none | identical to Linux `main` `925c3f62` (built in the same run), and to Windows |
| Tests, gate filter (`Category!=Integration&FullyQualifiedName!~E2ETests`) | green but the six known `SrcVariableResamplerTests`. Infrastructure.Tests 1,652 passed, 6 failed, 2 skipped of 1,660; Radio.Audio.SoundFlow.Tests 272 passed | all green. Infrastructure.Tests 1,659 passed, 1 skipped of 1,660; Radio.Audio.SoundFlow.Tests 272 passed |

### Test accounting

TRX name lists per project, `main` against `67bfef51`, compared by a script that maps each test that left
Infrastructure.Tests through the namespace change and requires it in the new project. Linux `main` is a fresh run of
`925c3f62`. Windows `main` is `ARCH-5b`'s final gate run at `29bc21c0`, whose `src/`, `tests/`, `tools/`, `.sln`, `.slnf`,
`.props` and `.targets` are byte-identical to `925c3f62` (`git diff --stat` is empty); the commits between are docs.

| Project | `main` | `ARCH-6` | Change |
|---|---|---|---|
| Radio.Infrastructure.Tests | 1,932 | **1,660** | −272: every one is in Radio.Audio.SoundFlow.Tests; the other 1,660 names are unchanged |
| Radio.Audio.SoundFlow.Tests | — | **272** | +272, all from Infrastructure.Tests, FQN changed by namespace only |
| 14 other projects (API 789, Web 2,298, Cast 251, Input 315, RTLSDRCore 576, Core 250, Fingerprinting 158, Dsp 130, Weather 117, Configuration 115, Display 43, AudioAnalysis 35, IntegrationTests 31, Metrics 28) | unchanged | unchanged | name lists identical |

Same result on both platforms; the per-class table of the 272 is identical on both. Namespace map:
`Radio.Infrastructure.Tests.Audio.SoundFlow.` and `Radio.Infrastructure.Tests.Audio.` → `Radio.Audio.SoundFlow.Tests.`;
`...Audio.Diagnostics.`, `...Audio.Sources.`, `...Audio.Sources.Primary.` → the same suffix under `Radio.Audio.SoundFlow.Tests.`.
Windows and Linux head lists differ only in the one `Radio.Audio.Dsp.Tests` display name that renders `-∞` on Windows and
`-Infinity` on Linux (on `main` too).

### The moved lints still bite

On Windows, after committing the move (`67bfef51`), then reverted with `git checkout --`:

| Mutation | Result |
|---|---|
| M1: `_logger.LogDebug(...)` added to `BufferedSoundGenerator.GenerateAudio` | new project: the `GenerateAudio` hot-path row fails (and three `BufferedSoundGeneratorDiagnosticsTests`, which check the same thing by behaviour) |
| M2: `NativeAudioDeviceGate.Run(_playbackDevice.Start);` → `_playbackDevice.Start();` in `SoundFlowAudioEngine` | both `PlaybackDeviceLifecycleGatingTests` fail (ungated call found; gated count below 7) |
| M3: `new MiniAudioEngine()` in an Infrastructure file (`FilePlayerAudioSource.cs`) | `NoRawMiniAudioEngineConstructionTests` fails, from the engine's project |
| M4: `Console.WriteLine(...)` in `PipeWireNativeStream.OnProcess` | Infrastructure.Tests: the `OnProcess` hot-path row fails through the linked `HotPathLint`; its other 4 rows pass |

M1–M3 ran together: exactly those 7 tests failed and 265 passed. Each mutation touches a different test, so the failures
are attributable one to one.

### Measurements

| | Windows (full gate run) | Linux |
|---|---|---|
| Radio.Infrastructure.Tests | 1,932 tests, 1 m 40 s → 1,660 tests, 1 m 38 s | 1,932, 48 s → 1,660, 47 s |
| Radio.Audio.SoundFlow.Tests (in the full run) | 272 tests, 9 s | 272, 8 s |
| Radio.Audio.SoundFlow.Tests alone, `--no-incremental` build | — | 1.5 s elapsed (warm build server), 8 projects, no Infrastructure |
| ... then its tests | — | 7 s (9 s wall) |
| `Leaves.slnf`, `--no-incremental` build | — | 3.4 s elapsed, **6 warnings** / 0 errors (was 3, `Radio.Core`'s `PhoneNumberNormalizer`; the added 3 are the engine's own `IDE0011`s, which the full-solution 32 already counts) |
| `Leaves.slnf` tests | — | 33 s wall; 848 tests, all green. Cast's 31 s is most of it (`TEST-14`); the engine's 272 take 7 s |

**Infrastructure.Tests does not get meaningfully faster**: the engine's tests ran in parallel with the rest and took
under 10 s of wall time. What the move buys is the engine's tests building and running without Infrastructure: an
engine change can be iterated on with `Leaves.slnf` or the test project alone. The gate is still `RadioConsole.sln`.
Web, Tuner and Libraries `.slnf` builds are clean (8, 0 and 3 warnings, 0 errors; the figures `ARCH-5b` recorded on Linux, though no before-run was made here).

## Pre-merge review

One independent reviewer (session model), read-only except for one mutation it ran and reverted, briefed to falsify.
**No HIGH, no MEDIUM.** What it checked by running something, not only by reading:
- It built the new project alone, `--no-incremental`: 8 projects, no Infrastructure.
- It re-derived the TRX accounting with its own `comm`-based script, on both platforms. It found the same 272 names, no
  mapping collisions, and the 14 other projects identical. It also confirmed that `src`, `tests` and the build files are
  byte-identical between `29bc21c0` and `925c3f62`.
- It re-ran mutation M1: the `GenerateAudio` row failed, and it reverted the change.
- It removed the engine's grant to Infrastructure.Tests and built. The errors were exactly the four members the csproj
  comment lists.

From reading, it found `HotPathLint` byte-identical to the original lint from the regexes on, and all 8 rows present with
the same arguments. The helper-usage list in the csproj comment was correct, and so were the counts here and in the queue.

- **LOW** (fixed): `.github/workflows/build.yml:9` still said "16 test projects". It now says 17.
- **LOW** (fixed): `docs/testing.md`'s Infrastructure.Tests row kept the v1.0.0 figure 2,443, which read as current. The row
  now gives the gate-filter counts.
- **LOW** (fixed): the `Leaves.slnf` warnings note here implied that the original 3 warnings were the engine's. They are
  `Radio.Core`'s; the added 3 are the engine's.
- **LOW** (fixed): Decision 7 credited all three path-reading lints with missing-file and count guards.
  `NoRawMiniAudioEngineConstructionTests` has neither, and never had.
- **Noted, not a finding:** inside `namespace Radio.Audio.SoundFlow.Tests`, a partly qualified `SoundFlow.X` binds to
  `Radio.Audio.SoundFlow`, not to the SoundFlow package. This predates the change (5b's pattern), and the file-level
  `using` directives are unaffected.
- **Noted:** the 1.5 s and 3.4 s figures come from MSBuild's `Time Elapsed` lines; the script's own timer rounds to whole
  seconds. The Web, Tuner and Libraries `.slnf` builds have no before-run to compare against; only that they build clean is
  claimed.

## Not done

- The Bluetooth and SDR tests stay in Infrastructure.Tests until their code moves (5d, 5c; parked, `ARCH-5` § Not done).
- `CastDisconnectContractTests` and `SoundFlowMasterMixerLogSafetyTests` stay (Decisions 2 and 8).
