# `ARCH-5` plan — draft for owner review (2026-12-03)

[← ARCH-5 dossier](ARCH-5.md) · [← Builder Queue index](../../docs/BUILDER_QUEUE.md)

Written overnight 2026-12-02/03 by a read-only planning agent, against `f6f2ec8` (the head of PR #838,
`ARCH-4`, since merged as `7282211`). It **recommends re-scoping the row** the owner approved on 2026-12-02.

**Ruling, 2026-12-03:** the owner merged `ARCH-4` and said "continue" without answering § 5 item by item.
Taken as **the § 4 recommendation**: 5.0 + 5a (steps 1–4) now. 5a step 5 (the Cast disconnect contract)
waits for 5b, since it only matters once the engine is its own project. 5b stays optional, and 5c, 5d, 5f
and 5g are parked as § 3 says. Question 8 is answered: types moved, ADR-037 amended (#838). Questions 2–7
stay open and block nothing in 5a.

## 0. Method and limits

- **Compiler edges**: the SDK's `csc` run directly over the tree's own `.cs` files with the net10.0 and
  ASP.NET Core reference packs, the exact NuGet DLLs and the source generators, with an output path that
  cannot be written. Validated by a whole-Infrastructure baseline (367 files) that compiled with zero errors.
  Each carve was probed by closure: compile, add the file defining each missing type, repeat until clean.
- **Limits**: library sources were merged into one compilation, so their `internal`s looked visible (a
  symbol grep finds no carve candidate using one, beyond the known `*ForTests` seams and
  `CastConsoleVolumeFollower.cs:115`). `cref`s are not compiler-checked in these runs; those edges come from
  grep and step 5.0 must re-check them with `GenerateDocumentationFile`.
- "Measured" = compiler or `wc -l`; "text" = whole-word grep; "estimated" is labelled.

## 1. Inventory at `f6f2ec8` (measured, `wc -l` over `*.cs`)

`src/Radio.Infrastructure`: 114 files, **43,478** lines.

| Area | Files | Lines |
|---|---|---|
| `Audio/Services` | 28 | 11,447 |
| `Audio/Sources` (root 545, `Events` 1,088, `Primary` 8,384) | 16 | 10,017 |
| `Platform/Bluetooth` (root 5,007, `Linux` 411, `Native` 2,023) | 17 | 7,441 |
| `Audio/SoundFlow` | 17 | 7,199 |
| `Audio/Fingerprinting` (`SoundFlowAudioTap` 379, `Data` 1,145) | 5 | 1,524 |
| `External` | 6 | 1,294 |
| `Configuration` | 4 | 889 |
| `DependencyInjection` | 6 | 887 |
| `Bluetooth` (PBAP) | 3 | 767 |
| `Audio/Diagnostics` | 4 | 577 |
| `Audio/Factories` | 2 | 431 |
| `Audio/Outputs` (`LocalAudioOutput`, `CastDeviceCacheRepository`) | 2 | 338 |
| `Audio/AlbumArtCacheService.cs` | 1 | 280 |
| `Audio/Playlists` | 1 | 214 |
| `Services` (`RadioBandService`, `SdrReceivingDevice`) | 2 | 173 |

Non-C# assets a Bluetooth carve must carry: `Platform/Bluetooth/Native/pw_helper.c` and
`build-pw-helper.sh` (`deploy/provision/build-native.sh:15` hard-codes the directory), and
`Bluetooth/pbap_download.py` (copied by the csproj; `PbapSyncService.cs:235` resolves it from
`AppContext.BaseDirectory/Bluetooth/`).

`src/Radio.Core`: 9,928 lines. The audio contracts are **44 files, 4,990 lines**, and (measured) **compile on
their own** against the BCL and `Microsoft.Extensions.*`. Core without them fails on only three enums:
`RepeatMode` (`Configuration/AudioPreferences.cs:102`), `RadioBand` (`Configuration/RadioPreferences.cs:19`),
`RadioEqualizerMode` (`:39`). Web uses `BandUnits` only (`FrequencyFormatter.cs:26-60`,
`BandMapText.cs:75-98`) and binds `DuckingPolicy`, `TTSOptions`, `AudioOutputOptions` from
`Radio.Core.Configuration`. **308 files** in `src`, `tests`, `tools` import `Radio.Core.Interfaces.Audio` or
`Radio.Core.Models.Audio` — the churn if those namespaces are ever renamed.

## 2. Compiler edge lists

### 2a. Engine (`Audio/SoundFlow`)

- RTLSDRCore: `SDRSoundGenerator.cs:2,22,44,120` — the SDR source's generator; belongs to Tuner.
- Services: `SoundFlowPlaybackService.cs:152,287,359,429,727,875` → `AudioPreferencePersistence.MinGain` /
  `MaxGain`, two `const float`s (`AudioPreferencePersistence.cs:196,203`).
- Bluetooth: `SrcVariableResampler.cs:5,75` → `PipeWireNative` (libsamplerate P/Invokes).
- Cast: `SoundFlowAudioEngine.cs:486` tests `is Radio.Audio.Cast.GoogleCastOutput` to call `DisconnectAsync`.
- cref (text): `SoundFlowAudioEngine.cs:1186` → `DiagnosticCaptureService`.

**A real engine ↔ Bluetooth cycle:** `PipeWireNativeStream.cs:45,52,191,205` constructs `SrcVariableResampler`
and `BufferLevelRatioController`, while `SrcVariableResampler.cs:5` imports `PipeWireNative`. Both classes
are used only by `PipeWireNativeStream` — Bluetooth code sitting in the engine folder.

### 2b. Sources ↔ Services

Sources → Services (complete, compiler-proven): `SDRRadioAudioSource.cs:28` (`ILiveBandSweeper`), `:31,:94`
(`SdrDeviceGate`), `:32,:95` (`IScanStationMap`), `:535,:933` (`ScanStationList`), `:1168`
(`RadioBandSwitch.TuneAsync`); `FilePlayerAudioSource.cs:2122,2599` → `AudioTagReader.Read` (→
`AccurateDurationReader`, `AudioTagReader.cs:77`); plus the engine's gain constants (2a).

Services → Sources: `AudioSourceFactory.cs:121-122,139-140,164-165,208-209,226-227`;
`AudioFileEventSourceFactory.cs:16,31,68,129,149`; `TTSFactory.cs:27,40,132`; `AudioManager.cs:266,302`
(`is PrimaryAudioSourceBase`); `BluetoothAutoSwitchService.cs:482`; `PlayHistoryTracker.cs:317,324,447,465,470,476,491`
(`SourceMetadataPrecedence`), `:536,:769` (`is FilePlayerAudioSource`); `Audio/Factories/RadioFactory.cs`.

**The cycle needs no contract.** Every Sources → Services edge is either radio-domain (moves into Tuner with
the SDR source) or FilePlayer → `AudioTagReader` (both stay in the host). What remains is one-way:
host → sources → engine.

Sources → engine internals: `SoundFlowPlaybackService` (every source), `BufferedSoundGenerator<float>`
(Bluetooth, SDR, USB base), `SerializedMiniAudioEngine` (internal; FilePlayer, USB base),
`NativeAudioDeviceGate` (internal; USB base), `SineToneGenerator` (TestTone). Other edges:
`BluetoothAudioSource.cs:555,648,1108` → `IBluetoothLoopbackCapture` (internal);
`FilePlayerAudioSource.cs:34,112` → concrete `AlbumArtCacheService` (only `.Save`, which the interface has).
`BluetoothAudioSource` derives from `USBAudioSourceBase`, so the USB base sits below both Bluetooth and the
host.

Dead `using Radio.Infrastructure.Audio.Fingerprinting;` in 10 files (`BluetoothAudioSource.cs:9`,
`FilePlayerAudioSource.cs:8`, `GenericUSBAudioSource.cs:6`, `SDRRadioAudioSource.cs:9`,
`USBAudioSourceBase.cs:6`, `VinylAudioSource.cs:6`, `AudioManager.cs:4`, `AudioSourceFactory.cs:9`,
`PlayHistoryTracker.cs:7`, `RadioFactory.cs:8`). `SoundFlowAudioTap` names FilePlayer and Bluetooth sources
(`:100,120,129,146,147`), so it stays in the host.

### 2c. Bluetooth (`Platform/Bluetooth/**` + PBAP)

`LinuxBluetoothService.cs:25` implements `ICaptureStreamSnapshotSource` (internal, Services); `:29,30,196,198`
→ `SoundFlowDeviceManager`, `SoundFlowPlaybackService`; `:143,163,1645,2205,2455,2608,2826,2884,3978` →
`BufferedSoundGenerator<float>`; `PipeWireNativeStream.cs:45,52,191,205` → the resampler pair;
`BluetoothServiceFactory.cs:33,41,42` and `IPlatformBluetoothServiceFactory.cs:40,42,43` → the engine types
and concrete `AlbumArtCacheService`. PBAP depends on nothing in Infrastructure. The text matrix's 14
Bluetooth → Sources lines are all refuted by the compiler.

### 2d. Verified layering (each layer compiled with only the layers below it)

- **L1 engine**: 19 files, 8,239 lines — `Audio/SoundFlow` minus `SDRSoundGenerator` and the resampler pair,
  plus `AudioSourceBase`, `PrimaryAudioSourceBase`, `EventAudioSourceBase`, `SourceMetadataPrecedence`,
  `USBAudioSourceBase`; against Core, Configuration, Metrics, Fingerprinting, Cast, SoundFlow only.
- **L2a Bluetooth**: 24 files, 10,554 lines, against L1 + Tmds.DBus.
- **L2b Tuner**: 17 files, 5,035 lines (SDR source and factories, band switching/memory/presets, band map,
  `SdrDeviceGate`, `RadioBandService`, `SdrReceivingDevice`), against L1 + RTLSDRCore.
- **Host remainder**: 54 files, 19,650 lines (by subtraction).

## 3. Sequenced slices

Method as `ARCH-3`/`ARCH-4`. **No slice changes a registration, lifetime or order**: registration stays in
the host's `AudioServiceExtensions`, moved projects export no `Add*`, so the five interleaved hosted services
(`BandMapService`, `BluetoothMgmtMonitor`, `BluetoothCaptureWatchdog`, `PlayHistoryShutdownFinalizer`,
`PbapSyncService`) keep their order.

| Slice | What | Risk | Mechanical? |
|---|---|---|---|
| **5.0** | Re-measure after #838 (Infrastructure alone, solution `--no-incremental`, Infrastructure.Tests both platforms); re-run 2a–2d as real scratch projects with `GenerateDocumentationFile`. Stop if any edge not in § 2 appears. | none | docs only |
| **5a** | Seams inside Infrastructure, no new project: (1) delete the 10 dead usings; (2) `SourceGainLimits` consts in `Audio/SoundFlow`, `AudioPreferencePersistence.MinGain/MaxGain` alias them (prove identical IL); (3) move the resampler pair to `Platform/Bluetooth/Native` (update `AudioHotPathLoggingLintTests.cs:40`); (4) `IAlbumArtCacheService` instead of the concrete type in the Bluetooth factory and FilePlayer, `DetectMimeFromBytes` to a Core utility, registration test; (5, optional) a one-method graceful-disconnect contract so the engine no longer names `GoogleCastOutput`. Breaks both real cycles. | low | 1, 3 yes; 2, 4, 5 small code |
| **5b** | `Radio.Audio.SoundFlow` (L1). `InternalsVisibleTo` for host, `Radio.Bluetooth.Windows`, tests. Path-pinned lints to repoint with a minimum-file-count assert (`PlaybackDeviceLifecycleGatingTests.cs:42`, `AudioHotPathLoggingLintTests.cs:36-38`, `PlaybackKeyLintTests.cs:58`, `EventSourceStopIsNotActivityGuardedLintTests.cs:89`). Logging: add `"Radio.Audio.SoundFlow": "Information"` + `ShippedLogLevelsTests`. | medium (hot path) | yes |
| **5c** | `Radio.Tuner` (L2b). `IRadioBandSwitch` **stays in Core** (Input must not reference Tuner — refines the 3b amendment); `Radio.Input.Tests` swaps Infrastructure for Tuner. Logging split: `Radio.Tuner.Sdr` held at Warning by override (today's `Radio.Infrastructure.Audio` hold), `Radio.Tuner` at Information (today's `.Audio.Services` carve-out); update `bt_drift_analyze.py` and CLAUDE.md's LOG-2 note. | medium-high (SDR path) | yes + one reference swap |
| **5d** | `Radio.Bluetooth` (L2a without PBAP, ~9.8k lines). Tmds.DBus, `pw_helper.c`, `build-pw-helper.sh` move (update `build-native.sh:15`); PBAP stays in the host. Logging: `Radio.Bluetooth.*` override at Warning; update `bt_stall_detect.py`, `bt_drift_analyze.py`. `Radio.Bluetooth.Windows` then references Radio.Bluetooth + L1 instead of Infrastructure. | high (A2DP capture, PipeWire interop; open rows `AUD-113`, `AUD-83`, `AUD-114`, `AUD-25`) | yes, plus deploy/native assets |
| **5e** | Move remaining engine/Bluetooth/SDR tests out of Infrastructure.Tests with TRX accounting. | low | yes |
| **5f** | `Radio.Audio.Abstractions`: **park**. Not a prerequisite — every carve compiles against Core. If ever done: keep `RepeatMode`, `RadioBand`, `RadioEqualizerMode`, `BandUnits` in Core; move the other 40 files; keep or rename the `Radio.Core.*` namespaces (308 files). | — | — |
| **5g** | Rename the host to `Radio.Console.Host`: **don't** — every remaining logger category would move for no behaviour change (`ARCH-4`'s reasoning). | — | — |

Box checks per slice (owner, after deploy): 5a — FM, ≥5 min Bluetooth A2DP with the drift tally, a file
with tags and art, Bluetooth art. 5b — every source audible (FM, Bluetooth, file, vinyl, TTS with ducking),
Cast to the Office speaker and back, volume/balance/mute, visualizer, no new `[ERR]`. 5c — tune and step,
band changes from UI and SOURCE knob, preset recall from knob and UI, band-map sweep and scan, RDS name,
song identified, no `[INF]` under `[Radio.Tuner.Sdr.`. 5d — `bluetoothctl select 78:20:51:F5:FB:A7` first;
phone on hci0 plays 10 min; AVRCP metadata/art; pause/play from phone and panel; Bluetooth → FM → Bluetooth
×3 (`AUD-113`); disconnect/reconnect and auto-switch; drift tally, no `pw-record` fallback; a RotaryPhone call
over hci1 still works.

## 4. Recommendation

Measured so far: `ARCH-1` Web build 14 s → 4 s warm; `ARCH-2` no wall-clock change, Windows warning baseline
46 → 32; `ARCH-3` Infrastructure.Tests on Windows 3m13s → 1m39s (almost all from moving Cast's slow tests;
Linux ~46–48 s throughout); whole-solution builds unchanged within noise; `ARCH-4` structural only.

Estimated for `ARCH-5`: **no full-build gain** (a serial engine → Bluetooth → host chain of ~38k lines plus
per-project overhead, the 3a–3c pattern); a modest incremental gain (host edits stop recompiling ~24k lines
below); area-scoped test runs. The remaining value is **structural** — compiler-enforced layering — and
**reuse has no consumer today**: RotaryPhone has its own BlueZ HFP adapter and PipeWire RTP bridge and uses
none of this code; House Audio in this repo is a panel tab driving `rnet-pi` over HTTP, with no audio engine.

**Recommended:** do **5.0 + 5a** now (low risk, breaks both real cycles, makes later carves mechanical);
**5b optional**; **park 5c and 5d** until a second consumer exists or no Bluetooth/SDR fix is in flight
(`AUD-113`, `AUD-83`, `AUD-114`, `AUD-25`, `AUD-20`, `AUD-4` all touch these files — a move would collide
with those fixes and confound their UAT); if they go ahead anyway, Tuner before Bluetooth. Re-scope 5f/5g as
above.

## 5. Owner questions

1. Proceed in part (5.0 + 5a, 5b optional) or the full row?
2. Engine keeps its `Radio.Audio.Cast` reference, or takes the one-method contract (5a step 5)?
3. `IRadioBandSwitch` stays in Core (deviates from the 3b amendment)?
4. If Abstractions ever happens: keep `Radio.Core.*` namespaces or rename 308 files?
5. Should Tuner/Bluetooth wait until `AUD-113` and `AUD-83` close? Is a capture-lifecycle fix in flight?
6. Is there a concrete second consumer (box and app) that would justify packaging engine, Tuner or
   Bluetooth?
7. Are `Radio.Tuner.Sdr` / `Radio.Bluetooth` acceptable as new log-switch names, given the research scripts
   and DevTray habits built on the old ones?
8. `ARCH-4` (#838): ruling on moving the 25 recognition types instead of mirroring them behind adapters.

## 6. Step 5.0 results (2026-12-03, measured on the 5a branch)

Measured on `refactor/arch-5a-seams` (`3ec8d07`, on `main` `81db223`). The 5a seams are in, so these numbers
describe the tree 5b would start from.

| | Windows | Linux (WSL) |
|---|---|---|
| `RadioConsole.sln` Release `--no-incremental` | 34 s, 32/0 | 20 s, 32/0 |
| `Radio.Infrastructure` alone, `--no-incremental` (warm compiler server) | 2.5–4.5 s | — |
| `Radio.Infrastructure.Tests` (gate filter) | 1 m 41 s, 1,927 tests | 47 s, 1,927 tests |

Infrastructure.Tests is where `ARCH-3` left it (Windows 1 m 39 s, Linux 46–48 s). Whole-solution builds remain
small next to the test run, as § 4 expected.

**L1 compiles alone after 5a (compiler, not text).** A scratch project with `GenerateDocumentationFile` built the
20 L1 files (§ 2d's 19 plus the new `SourceGainLimits`: `Audio/SoundFlow` minus `SDRSoundGenerator`, plus `AudioSourceBase`, `SourceMetadataPrecedence`,
`PrimaryAudioSourceBase`, `USBAudioSourceBase`, `EventAudioSourceBase`) against Core, Configuration, Metrics,
Fingerprinting, Cast and SoundFlow only: **0 errors**. No Services, Bluetooth, RTLSDRCore or Dsp reference is
needed, so both real cycles of § 2 are broken. The engine still names `Radio.Audio.Cast` (§ 2a; 5a step 5,
deferred to 5b).

**Two cref-only edges remain** (warnings CS1574, not errors):
- `SoundFlowAudioEngine.cs:1186` → `DiagnosticCaptureService`, already in § 2a.
- `USBAudioSourceBase.cs:541` → `BluetoothAudioSource`. **Not in § 2**; a doc link from L1 up to the Bluetooth
  source. It does not affect compilation, and 5b would turn both into `<c>`. Recorded here rather than stopping,
  since § 3's stop rule is about compile edges.

L2a, L2b and the host remainder were not re-probed: their carves are parked.
