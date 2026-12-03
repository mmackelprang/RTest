# `ARCH-3` — carve out the leaves only DI uses: Visualization, Input, Weather/Display, then Cast

[← Builder Queue index](../../docs/BUILDER_QUEUE.md)

🚧 **Filed 2026-12-02** with [ADR-037](../../docs/decisions/DECISION-LOG.md). Depends on [`ARCH-2`](ARCH-2.md). No plan
yet; this dossier is the scope the owner approved.

## Split into three PRs (owner, 2026-12-02)

| Slice | Scope | State |
|---|---|---|
| **3a** | `Radio.Audio.Dsp` (scope item 1) and Weather/Display (item 3) | Merged in [#835](https://github.com/mmackelprang/RTest/pull/835) (`f772c89`). Outcome below. |
| **3b** | `Radio.Input` (item 2) | Merged in [#836](https://github.com/mmackelprang/RTest/pull/836) (`bc5c61a`). Its `RadioBandSwitch` edge (Why, below) is resolved by a contract; outcome below. |
| **3c** | `Radio.Audio.Cast` (item 4) | Branch `refactor/arch-3c-cast`, [#837](https://github.com/mmackelprang/RTest/pull/837) open, not merged. The compiler found three Infrastructure edges, each covered by a contract, so the stop condition did not apply; outcome below. |

✅ **Closed 2026-12-03: the owner's box checks for 3a, 3b and 3c all passed; row archived** (§ Result, at the end).
*(Was: "With 3c the scope is done; the row is ✅🔬 until the owner's box checks for 3a, 3b and 3c are recorded.")*

## Why

By `using`/namespace matching (2026-12-02, not a compiler graph), inside Infrastructure
`Audio/Visualization` (1.2k lines), `Platform/Input` (4.9k) and `Weather` are named only by
`DependencyInjection`, and `Platform/Display` by nothing: `Radio.API`'s `Program.cs` registers it. `Radio.API`
names all four (`IntegrationsController`, `VisualizationModels`, `RotaryEncoderHostedService`, `Program`).
Visualization, Weather and Display (2.2k with Weather) should be the cheapest carves.

⚠ **`Platform/Input` is not a leaf. Its edge is outbound, which the inbound count above does not see**
(found by `ARCH-1`'s pre-merge review). `PresetSelectorService` and `SourceSelectorService` call
`RadioBandSwitch` in `Audio/Services` (`PresetSelectorService.cs:460`, `SourceSelectorService.cs:257`). A
`Radio.Input` project would need Infrastructure while Infrastructure's DI (`AudioServiceExtensions`)
registers Input: a reference cycle. Band switching moves only in `ARCH-5` (Tuner). The plan picks one of:
move Input's DI registration to the API host; carve `RadioBandSwitch` (or an interface for it) out first; or
move Input after Tuner, in `ARCH-5`. *(3b resolved it with a contract in `Radio.Core`, `IRadioBandSwitch`; see 3b below.)*
`Audio/Outputs` (8.7k: GoogleCast, DirectChannel, HttpStream, LAME) is next, but it uses `Audio/SoundFlow`,
so it needs the engine's contracts reachable without the rest of Infrastructure. *(Measured in 3c: two diagnostics members, for
log lines, were all it used of the engine; see 3c below.)*

## Scope

One new project per leaf, in this order, each a separate commit that builds on its own first:

1. `Radio.Audio.Dsp`: `Audio/Visualization` plus `Radio.AudioAnalysis` (merge or reference, decide in the plan).
2. `Radio.Input`: `Platform/Input`, only once its `RadioBandSwitch` edge is resolved (above).
3. Weather and Display: one project or two, decide in the plan.
4. `Radio.Audio.Cast`: `Audio/Outputs` Cast, HttpStream and LAME. ⚠ Stop and re-plan if it needs more of
   the engine than an interface; that is `ARCH-5`'s territory.

For each: split its tests out of `Radio.Infrastructure.Tests` into a matching test project, and add the pair
to a solution filter.

## Measure

- Per-project test counts before and after. The moved tests must add up: a test lost in a move is a red gate.
- `Radio.Infrastructure.Tests` run time on both platforms (2,751 tests at `c94c493`; 3m13s on Windows in
  `ARCH-1`'s gate run, under a minute on Linux).
- Build time of each new project alone.

## Risks

- `InternalsVisibleTo` seams: tests in `Radio.Infrastructure.Tests` that reach `internal` members of a moved
  type need the new assembly's `InternalsVisibleTo`.
- Tree-scanning tests (seam lint, `NoRawMiniAudioEngineConstruction`) that assume a path under
  `src/Radio.Infrastructure/`.
- DI registration order in `DependencyInjection`.

## 3a — `Radio.Audio.Dsp`, `Radio.Weather`, `Radio.Display`

### Decisions

**`Radio.Audio.Dsp` holds Visualization only; `Radio.AudioAnalysis` sits beside it, neither merged nor
referenced.** Checked before deciding:

- No code crosses between the two. Visualization (`VisualizerService`, `SpectrumAnalyzer`, `LogSpectrumBands`,
  `LevelMeter`, `WaveformAnalyzer`) uses `System.Numerics`, `Microsoft.Extensions.Logging`/`Options` and
  `Radio.Core` (`IVisualizerService`, `VisualizerOptions`, `AudioEngineOptions`). AudioAnalysis uses nothing outside
  the BCL. Nothing in `src/` references AudioAnalysis at all: its users are `Radio.AudioAnalysis.Tests`,
  `Radio.Infrastructure.Tests` (two diagnostics test files) and `Radio.IntegrationTests`.
- AudioAnalysis is one of the five packed libraries (`pack-local.ps1`, the CI pack step), described as having zero
  dependencies. Merging Visualization into it would give the package a `Radio.Core` dependency; merging it into
  `Radio.Audio.Dsp` would end the package or rename it. A reference would be one nothing uses.
- So AudioAnalysis's project, package identity, packing, CI step and tests are untouched. ADR-037's target shape
  ("Visualization + AudioAnalysis") is amended to say so.

**Visualization needs nothing from Infrastructure beyond `Radio.Core` contracts.** `VisualizationTapModifier`
(`Audio/SoundFlow`) stays in Infrastructure as the adapter; it calls `IVisualizerService` (Core).
`AddVisualization` stays in `AudioServiceExtensions`, unchanged and called from the same place, so Infrastructure
references `Radio.Audio.Dsp` and the edge runs one way.

**Weather and Display are two projects.** They share no code and no dependency (an HTTP client with a memory
cache, against a `gdbus` process driver that is an `IHostedService`), and a second consumer would want one without
the other.

**Registration, and why there is no cycle.** Neither new project references Infrastructure.

| Project | References | Registered by | Infrastructure → it? |
|---|---|---|---|
| `Radio.Audio.Dsp` | `Radio.Core` | `AddVisualization` in Infrastructure's `AudioServiceExtensions` (unchanged) | Yes |
| `Radio.Weather` | `Radio.Core`; `Microsoft.Extensions.Caching.Memory`, `.Http`, `.Options.ConfigurationExtensions` 10.0.0 | `AddRadioWeather`, which moved with it; `Radio.API`'s `Program.cs` was already its only caller, and the call keeps its place in the sequence | No |
| `Radio.Display` | `Radio.Core`; `Microsoft.Extensions.Hosting.Abstractions` 10.0.0 | `Radio.API`'s `Program.cs`, Linux only, same place in the sequence (already the only site) | No |

`Radio.API` references all three directly (its own code names their types); the AudioUAT tool references
`Radio.Audio.Dsp` (it registers `VisualizerService` itself). `Microsoft.Extensions.Caching.Memory` left
Infrastructure with Weather: nothing else there used it.

**Namespaces follow the assemblies**: `Radio.Audio.Dsp.Visualization`, `Radio.Weather` (+ `.Dtos`),
`Radio.Display`, as `ARCH-2` did for `Radio.Bluetooth.Windows`. That changes logger categories; see Behaviour
changes below.

**Solution filter.** `Leaves.slnf`: `Radio.Core`, the three new projects, `Radio.AudioAnalysis`, and their four
test projects. Input and Cast join it, or get their own, as 3b/3c carve them.

**Tree-scanning tests.** Every test that walks the tree (`NoRawMiniAudioEngineConstructionTests`,
`RotaryEncoderProvisioningPromisesTests`, and in `Radio.Core.Tests` `LogSafetyLint`, `TestSeamLabelLint`,
`AsyncEventFanOutLint`) enumerates all of `src/`, so the moved files are still scanned. The ones pinned to one path
(`PlaybackKeyLint`, `EventSourceStopIsNotActivityGuardedLint`, `FilePlayerSeekReachesTheEngineLint`,
`PlaybackDeviceLifecycleGatingTests`, `AudioHotPathLoggingLintTests`) name `Audio/Sources`, `Audio/SoundFlow` or
`Platform/Bluetooth` files, none of which moved. No test, script or workflow named a moved file's path. `PanelPowerCommandParityTests`
moved with Display and still finds the repo root by `RadioConsole.sln`.

**`InternalsVisibleTo`.** `Radio.Audio.Dsp` → `Radio.Audio.Dsp.Tests` and `Radio.Infrastructure.Tests`
(`FmAudioDropoutDiagnosticTests`, an SDR pipeline test that stays, constructs the internal `WaveformAnalyzer`).
`Radio.Weather` → `Radio.Weather.Tests` (internal mappers, DTOs, cache seams). `Radio.Display` →
`Radio.Display.Tests` (`BuildArguments`, `PumpIdle`). The live-NWS test in `Radio.IntegrationTests` uses public
types only.

### Test accounting (gate filter `Category!=Integration&FullyQualifiedName!~E2ETests`)

Measured on Windows (SDK 10.0.400) and on Linux (WSL, `~/dotnet10`), `main` `5cff831` against `f9f83fc`.

| Project | `main` | 3a | Moved |
|---|---|---|---|
| Radio.Infrastructure.Tests | 2,759 | **2,469** | −290 |
| Radio.Audio.Dsp.Tests (new) | — | **130** | `LevelMeterTests` 20, `LogSpectrumBandsTests` 39, `SpectrumAnalyzerTests` 25, `VisualizerServiceTests` 24, `WaveformAnalyzerTests` 22 |
| Radio.Weather.Tests (new) | — | **117** | `NwsIconMapperTests` 61, `NwsWeatherServiceTests` 37, `ZipCoordinatesResolverTests` 19 |
| Radio.Display.Tests (new) | — | **43** | `PanelPowerServiceTests` 40, `PanelPowerCommandParityTests` 3 |
| Radio.AudioAnalysis.Tests | 35 | 35 | — |
| Every other project | unchanged | unchanged | — |

130 + 117 + 43 = 290 = 2,759 − 2,469. The 290 test names (theory cases included) were listed from a TRX on `main`
(filtered to the three old namespaces) and from the three new projects; after mapping the namespace prefix the two
lists are identical, with no duplicates. On Windows Infrastructure.Tests is 2,461 passed, 6 failed (the known
`SrcVariableResamplerTests`), 2 skipped; on Linux 2,468 passed, 1 skipped.

### Measurements

| | `main` | 3a |
|---|---|---|
| `Radio.Infrastructure.Tests`, Windows (suite Duration line) | 3 m 14 s | 3 m 13 s |
| `Radio.Infrastructure.Tests`, Linux (wall / Duration) | 49 s / 47 s | 49 s / 47 s |
| `Radio.Audio.Dsp` alone, `--no-incremental` (includes `Radio.Core`), Windows / Linux | — | 1.41 s / 1.24 s |
| `Radio.Weather` alone, same | — | 1.49 s / 1.25 s |
| `Radio.Display` alone, same | — | 1.42 s / 1.12 s |
| `Leaves.slnf`, `--no-incremental`, Windows | — | 1.96 s, 3 warnings (`Radio.Core`'s), no Infrastructure |
| `RadioConsole.sln -c Release --no-incremental`, Windows | 22.1 s | 22.6–25.9 s (four runs) |

**Infrastructure.Tests' run time does not move.** The 290 moved tests took 0.8 s together on `main`; the suite's
time is elsewhere. What 3a buys is the three areas building and testing without Infrastructure. Build times are
MSBuild's `Time Elapsed` with a warm compiler server, one sample each, on a machine running other work: read the
direction, not the decimals.

### Warnings

32 / 0 on both platforms, `--no-incremental`, before and after. On Windows the 32 file:line locations are identical
to `main`'s; none was in a moved file. The new projects add none.

### Publish diff (deploy-shaped: `-f net10.0 -r linux-x64`, framework-dependent, on Linux)

| | Files | Libraries in `deps.json` |
|---|---|---|
| Before | 61 | 41 |
| After | 70 | 44: `Radio.Audio.Dsp`, `Radio.Display`, `Radio.Weather` added (projects); **no package added, removed or changed version** |

- Added: `Radio.Audio.Dsp`, `Radio.Weather`, `Radio.Display` (`.dll` + `.pdb` + `.xml` each; the `.dll`s are 18,944,
  52,736 and 25,088 bytes).
- `Radio.Infrastructure.dll` 1,494,528 → 1,419,776 bytes (and its `.pdb`, `.xml`): the moved code.
- `Radio.API.dll` 2,880,512 → 2,878,976 bytes. Its own code changed only in names (`Program.cs`'s Display block,
  one `using`). The rest is .NET 10's OpenAPI XML-comment generator, which embeds documentation IDs of referenced
  projects' public members: the `LogSpectrumBands` IDs now carry the shorter `Radio.Audio.Dsp.Visualization`
  namespace (seen in the binary's strings).
- `Radio.API.xml` −33 bytes: three `cref`s to `LogSpectrumBands` (`VisualizationModels.cs`), each 11 characters
  shorter. `Radio.API.deps.json` gains the three project entries. `.pdb` follows the `.dll`.
- `Radio.API.runtimeconfig.json` byte-identical; every other file byte-identical.
- `Microsoft.Extensions.Caching.Memory` moving from Infrastructure to Radio.Weather changes nothing in the output:
  it is in the ASP.NET Core shared framework, so a framework-dependent publish ships no copy either way.

### Registrations

A throwaway console app (Linux) called `AddSoundFlowAudio` and `AddRadioWeather` on fresh `ServiceCollection`s,
against `main` and 3a: 135 and 33 descriptors both times, same order, lifetimes and implementation kinds. The only
differences are the moved types' namespaces (`VisualizerService` at index 89; `ZipCoordinatesResolver` and
`NwsWeatherService` at 31–32). `Program.cs`'s weather call and Display block keep their place in the registration sequence (one `using` line added above them shifts their line numbers by one; the Weather and Display commit messages say "same line(s)", which is true of the statements, not the numbers).

### Behaviour changes

- **Logger categories follow the namespaces.** `VisualizerService` was `Radio.Infrastructure.Audio.Visualization`,
  held at Warning by `LOG-2`'s `Radio.Infrastructure.Audio` override; it is now `Radio.Audio.Dsp.Visualization`,
  under `Radio` (Information). Its two Information lines (`VisualizerService initialized ...` at start-up and
  `VisualizerService disposed`) now reach the file sink: seen in the local UAT below. It logs nothing per frame.
  Weather and Display were under `Radio` before (`Radio.Infrastructure.Weather`, `...Platform.Display`) and still
  are (`Radio.Weather`, `Radio.Display`): no level change. The console (journald) sink stays Warning-only, so
  journald sees nothing new. No override was added; `ShippedLogLevelsTests` is unchanged and green.
- Nothing else: same registrations, same order, same packages.

### UAT (local, Windows)

The Release `Radio.API` (Windows TFM, `Development`, Kestrel on `127.0.0.1:5199`, `Bluetooth:EnableOnStartup` and
`AutoAcceptConnections` off) was started from its output directory, built from `main` and then from 3a, probed,
and stopped by PID each time (no `Radio.API` process left afterwards).

| Request | `main` | 3a |
|---|---|---|
| `GET /api/health/version` | 200, `5cff831` | 200, `f9f83fc` |
| `GET /api/configuration/visualizer` | 200 | 200, byte-identical |
| `GET /api/audio` | 200 | 200, identical but for the random file-player source id |
| `GET /api/weather/forecast?zip=27312` (twice) | 200, live NWS forecast | 200, identical but for `fetchedAtUtc` |
| `POST /hubs/visualization/negotiate?negotiateVersion=1` | 200 | 200 |
| `GET /api/system/logging/levels`, `GET /api/system/sleep` | 200 | 200, byte-identical |

File sink: 0 `[ERR]`/`[FTL]` lines on either. Both logged the same `Observation chain failed for ZIP 27312 with
no cached fallback` at Information on the first forecast (the forecast itself was fetched), now under
`[Radio.Weather.NwsWeatherService]`; 3a adds the `VisualizerService initialized` line (above).

Not exercised: spectrum frames over the visualization hub (no client subscribed, no audio on this PC); Display
(Linux only, so not registered on Windows; its 43 tests ran on both platforms); the box (no deploy).

## 3b — `Radio.Input`

### The edge, measured by the compiler

The eleven files of `Platform/Input` were compiled in a scratch project that referenced `Radio.Core` and
`Radio.Configuration` only (plus `HidSharp`), at `f772c89`. The first pass stopped at declarations: two `using
Radio.Infrastructure.Audio.Services;` lines (`PresetSelectorService.cs:9`, `SourceSelectorService.cs:7`). With
those removed, the method bodies bound and reported exactly two errors, both `CS0103 The name 'RadioBandSwitch'
does not exist`:

| Site | Call |
|---|---|
| `PresetSelectorService.cs:460` | `RadioBandSwitch.TuneAsync(radio, preset.Band, frequency, _logger)`, the AUD-108 in-band recall |
| `SourceSelectorService.cs:257` | `RadioBandSwitch.SwitchAsync(radio, bandMemory, band, _logger)`, the AUD-105 band change |

plus one doc reference, `<see cref="RadioBandSwitch"/>` at `SourceSelectorService.cs:250`. Nothing else: no
engine, source or output type, no Infrastructure internal (the probe had no `InternalsVisibleTo`), no
`Radio.Configuration` internal. Inbound, only `AudioServiceExtensions.AddRotaryEncoders` (Infrastructure's DI),
`Radio.API` (`RotaryEncoderHostedService`, `IntegrationsController`) and the tests named Input's types.

`RadioBandSwitch` itself is a static class over `Radio.Core` contracts only (`IRadioControl`, `IRadioBandMemory`,
`RadioBand`, `Frequency`) and an `ILogger`.

### Decision: a contract in `Radio.Core`; Infrastructure implements it

- **`IRadioBandSwitch`** (`src/Radio.Core/Interfaces/Audio`, beside `IRadioControl` and `IRadioBandMemory`): two
  members, `SwitchAsync` and `TuneAsync`, mirroring the static methods parameter for parameter, **the caller's
  `ILogger` included**, so the three Warnings `RadioBandSwitch` can write (two in `SwitchAsync`, one in
  `TuneAsync`) keep the selectors' logger categories as
  before. It is the minimum Input needs. ⚠ **An `ARCH-5` move candidate**: ADR-037 puts band switching in
  `Radio.Tuner`, and this contract goes with it.
- **`RadioBandSwitcher`** (`Infrastructure/Audio/Services`) forwards each call to the static class unchanged.
  `RadioController` and `SDRRadioAudioSource` keep calling the static class; nothing about them changed.
- **The selectors take `Func<IRadioBandSwitch>`**, the same deferral they already use for `IRadioBandMemory`, so
  `RotaryEncoderRegistrationTests`' deliberately minimal provider (`AddLogging` + `AddRotaryEncoders` only) still
  resolves them. `AddSoundFlowAudio` registers `IRadioBandSwitch` → `RadioBandSwitcher` (singleton, stateless)
  immediately before it calls `AddRotaryEncoders`. A new `RadioBandSwitchRegistrationTests` pins that
  registration, which the minimal provider cannot see; without it a missing registration would surface on the
  panel at the first band commit or preset recall.

**Registration stays where it was.** The brief offered moving Input's registration to the API host; that was the
way out of a cycle, and with the contract there is none (`Radio.Input` references `Radio.Core` and
`Radio.Configuration` only). So `AddRotaryEncoders` moved into `Radio.Input` (`InputServiceExtensions`; unchanged
from the seam commit, and against `main` it differs only by the `IRadioBandSwitch` `Func<>` passed to each selector) and `AddSoundFlowAudio` still calls it at the same point, which keeps every host's registration order
exactly as it was, and every caller of `AddSoundFlowAudio` (the API host, and the Infrastructure tests that
call it) gets the same container plus that one registration. Infrastructure → `Radio.Input` is one-way, as Infrastructure → `Radio.Audio.Dsp` is. The name
`AddRotaryEncoders` was kept: the comments that describe the minimal provider and five test names use it.

| Project | References | Registered by | Infrastructure → it? |
|---|---|---|---|
| `Radio.Input` | `Radio.Core`, `Radio.Configuration`; `HidSharp` 2.6.4 (moved from Infrastructure, its only user), `Microsoft.Extensions.Options` and `.Options.ConfigurationExtensions` 10.0.0 | `AddRotaryEncoders`, called by Infrastructure's `AddSoundFlowAudio` (unchanged position) | Yes |

`Radio.API` references it directly: its own `RotaryEncoderHostedService` and `IntegrationsController` name
`RotaryEncoderActionRouter`. Namespace `Radio.Input` (was `Radio.Infrastructure.Platform.Input`).

### Tests

`tests/Radio.Input.Tests` holds the 308 `Platform/Input` tests and the 7 `RotaryEncoderRegistrationTests`
(315). ⚠ **It references `Radio.Infrastructure`, for one type**: the selectors in those tests are built with the
production `RadioBandSwitcher` (`SelectorBandSwitch.Real`, `EncoderSelectorTestDoubles.cs`), not a fake. Their
band-change and recall assertions (which band, which frequency, in what order, what is remembered) are
assertions about `RadioBandSwitch` as the selectors reach it, and a recording double would have stopped them
testing that. Checked by mutation on the seam commit: with `RadioBandSwitcher`'s two members turned into no-ops,
14 selector tests failed (7 preset recall, 7 band commit); with the registration line deleted,
`RadioBandSwitchRegistrationTests` failed. Checked by compilation: the test files built against `Radio.Input`
alone fail on `RadioBandSwitcher` and on nothing else from Infrastructure (they also need
`Microsoft.Extensions.DependencyInjection` and `.Logging`, which today arrive through Infrastructure). So
**`Radio.Input` is a leaf and `Radio.Input.Tests` is not**; when `ARCH-5` moves band switching, the reference
follows it. For that reason the pair is **not** in `Leaves.slnf`.

**Nothing that tests AUD-108 through the real tuner had to stay**: no Input test constructs `SDRRadioAudioSource`
or `RadioReceiver` (they use `FakeRadioSource`). The real-tuner AUD-108 tests
(`SDRRadioAudioSourceFrequencyTuneStepTests`) and `RadioBandSwitchTests` were never in `Platform/Input` and stay
in Infrastructure.Tests. `RadioBandSwitchTests` uses the selectors' `FakeRadioSource` and `FakeBandMemory`, which
moved; Infrastructure.Tests compiles `EncoderSelectorTestDoubles.cs` in by link rather than keeping a copy that
could drift.

**`InternalsVisibleTo`.** `Radio.Input` → `Radio.Input.Tests` (decoder, config codec and verifier, the
`HidRotaryEncoderService` and router test seams). Nothing else needs Input's internals, and Input uses none of
Infrastructure's.

**Tree-scanning tests.** `RotaryEncoderProvisioningPromisesTests` (moved) enumerates all of `src/` and finds the
repo root by `RadioConsole.sln`, so it still scans the moved files; the `Radio.Core.Tests` lints do the same. No
path-pinned test named a `Platform/Input` file. `VirtualEncoderHarnessProtocolTests` reads `report-vectors.json`
from its output directory; the `Content` item that copies it moved to `Radio.Input.Tests.csproj`. The encoder
harness (`tools/encoder-harness`) names the new paths.

### Test accounting (gate filter `Category!=Integration&FullyQualifiedName!~E2ETests`)

Measured on Windows (SDK 10.0.400) and on Linux (WSL, `~/dotnet10`, SDK 10.0.403), `main` `f772c89` against the carve commit
`5e97d23`.

| Project | `main` | 3b | Moved |
|---|---|---|---|
| Radio.Infrastructure.Tests | 2,469 | **2,155** | −315, +1 (`RadioBandSwitchRegistrationTests`, new) |
| Radio.Input.Tests (new) | — | **315** | `RotaryEncoderRouterMappingTests` 78, `PresetSelectorServiceTests` 33, `EncoderLongPressGestureTests` 30, `SourceSelectorServiceTests` 26, `RotaryEncoderConfigVerifierTests` 21, `VirtualEncoderHarnessProtocolTests` 21, `RotaryEncoderClampTests` 14, `EncoderFeedbackServiceTests` 13, `RotaryEncoderConfigCodecTests` 13, `RotaryEncoderFirmwareCheckTests` 13, `RotaryEncoderDecoderTests` 12, `EncoderSelectorStateTests` 9, `RotaryEncoderRegistrationTests` 7, `RotaryEncoderConfigStatusEventTests` 6, `RotaryEncoderDesignedConfigTests` 6, `RotaryEncoderMaintenanceChannelTests` 4, `RotaryEncoderMappingTableTests` 4, `RotaryEncoderConfigDefaultsValidityTests` 3, `RotaryEncoderProvisioningPromisesTests` 2 |
| Every other project | unchanged | unchanged | — |

2,469 − 315 + 1 = 2,155. From the TRX files on Windows: the 315 names on `main` under
`Radio.Infrastructure.Tests.Platform.Input.` and `...DependencyInjection.RotaryEncoderRegistrationTests.` (theory
cases included), with the prefix mapped to `Radio.Input.Tests.`, are exactly the 315 names `Radio.Input.Tests`
reports; Infrastructure.Tests' 2,155 names are `main`'s 2,154 that stayed plus the one new test; no duplicate
anywhere, and every other project's name list is identical to `main`'s. On Windows Infrastructure.Tests is 2,147
passed, 6 failed (the known `SrcVariableResamplerTests`), 2 skipped; on Linux 2,154 passed, 1 skipped.
`Radio.Input.Tests` is 315 passed on both.

### Registrations

A throwaway console app called `AddSoundFlowAudio` on a fresh `ServiceCollection` against `main` and 3b, on Windows
and on Linux. `main`: 134 descriptors on Windows, 135 on Linux (Linux-only registrations). 3b: one more on each,
**`IRadioBandSwitch` → `RadioBandSwitcher`, Singleton**, at index 92 on Windows (93 on Linux), immediately before
the encoder block. With that line removed, the index column dropped and `Radio.Infrastructure.Platform.Input.`
read as `Radio.Input.`, the two dumps are **identical on both platforms**: same services, same order, same
lifetimes, same implementation kinds. The `IHostedService` entries `AddSoundFlowAudio` adds keep their positions
(the last shifts by one), so hosted-service start order is unchanged. `Radio.API`'s `Program.cs`, which registers
`RotaryEncoderHostedService` and everything else outside `AddSoundFlowAudio`, is not touched by this PR.

### Logging

Logger categories follow the namespace: `Radio.Infrastructure.Platform.Input.<Type>` → `Radio.Input.<Type>`. In
`src/Radio.API/appsettings.json` the old categories matched no override but `Radio` (Information): there is no
`Radio.Infrastructure` or `Radio.Infrastructure.Platform` key, and `LOG-2` holds only `...Audio` and
`...Platform.Bluetooth` at Warning. The new categories match the same `Radio` key. **Effective level unchanged
(Information to the file sink); journald is Warning-only on `radio-api` (`LOG-11`) either way, so it sees nothing
new and nothing less.** No override added; `ShippedLogLevelsTests` unchanged. No deploy overlay or script named
the old category. Anyone grepping the file sink for encoder lines now searches `[Radio.Input.`.
`docs/appsettings.example.json`'s `Logging:LogLevel` block (`"Radio.Infrastructure": "Debug"`) no longer covers
the encoder categories; it is left alone because `Radio.API` logs through `UseSerilog()`, whose levels come from
`Serilog:MinimumLevel`, not from that block (it did not cover 3a's moved categories either).

The three Warnings `RadioBandSwitch` can write for the selectors (SOURCE can reach two, PRESETS one) keep `Radio.Input.SourceSelectorService` /
`Radio.Input.PresetSelectorService` as their category, because the selector still passes its own logger.

### Measurements

| | `main` | 3b |
|---|---|---|
| `Radio.Infrastructure.Tests`, Windows (suite Duration line) | 3 m 13 s | 3 m 13 s |
| `Radio.Infrastructure.Tests`, Linux (wall / Duration) | 48 s / 46 s | 48 s / 46 s |
| `Radio.Input.Tests` (Duration), Windows / Linux | — | 2 s / 2 s |
| `Radio.Input` alone, `--no-incremental` (includes `Radio.Core`, `Radio.Configuration`), Windows / Linux | — | 3.93 s / 1.12 s |
| `RadioConsole.sln -c Release --no-incremental`, Windows | 25.3 s | 20.8 s |

**Infrastructure.Tests' run time does not move.** The 315 moved tests take about 2 s on their own; the suite's
time is elsewhere, as in 3a. What 3b buys is `Radio.Input` building without Infrastructure (1.1 s on Linux); its
test project still needs Infrastructure (above). Times are MSBuild's `Time Elapsed`, one sample each, on a machine
running other work: read the direction, not the decimals.

**Warnings: 32 / 0 on both platforms**, `--no-incremental`, before and after. On Windows the 32 file:line locations
are identical to `main`'s; on Linux the location list is identical too. `Radio.Input` adds none (its 3 alone are
`Radio.Core`'s). Every `.slnf` builds on Linux: Web 8 warnings, Tuner 0, Libraries 3, Leaves 3, all 0 errors;
Leaves.slnf still builds nothing from Infrastructure.

### Publish diff (deploy-shaped: `-f net10.0 -r linux-x64`, framework-dependent, on Linux)

Measured at `5e97d23`. The pre-merge review fixes after it change comments only (XML docs in `Radio.Core`,
`Radio.Input` and a test project), which moves the `.xml` files' sizes and the doc strings embedded in
`Radio.API.dll`, and nothing else.

| | Files | Libraries in `deps.json` |
|---|---|---|
| Before | 70 | 44 |
| After | 73 | 45: `Radio.Input` added (project); **no package added, removed or changed version** |

- Added: `Radio.Input.dll` (99,840 bytes), `.pdb`, `.xml`.
- `HidSharp.dll` byte-identical, still shipped: in `deps.json` its dependent is now `Radio.Input/1.0.0` (was
  `Radio.Infrastructure/1.0.0`). `Radio.Input`'s entry lists `HidSharp` 2.6.4, `Radio.Configuration`, `Radio.Core`.
- `Radio.Infrastructure.dll` 1,419,776 → 1,326,592 bytes (and its `.pdb`, `.xml`): the moved code.
- `Radio.Core.dll` 250,880 → 251,392 and `Radio.Core.xml` +2,015 bytes: `IRadioBandSwitch` (the `.xml` gains its
  three members) and the five reworded doc comments.
- `Radio.API.dll` 2,878,976 → 2,880,512 bytes. Its own code changed only in two `using` lines. The rest is .NET
  10's OpenAPI XML-comment generator, which embeds documentation of referenced projects' public members: the
  strings that differ are the Input members' documentation IDs (`Radio.Infrastructure.Platform.Input.*` →
  `Radio.Input.*`), the new `IRadioBandSwitch` / `RadioBandSwitcher` docs, the removed
  `AudioServiceExtensions.AddRotaryEncoders` ID and the reworded Core comments (seen with `strings`). `.pdb` follows.
- `Radio.Audio.Dsp`, `Radio.Display`, `Radio.Fingerprinting`, `Radio.Weather` `.dll`/`.pdb`: same size, 72 bytes
  differ in each. All four reference `Radio.Core`, whose content changed, and a deterministic build's MVID and PDB id
  hash the references; the projects that do not reference `Radio.Core` (`Radio.Configuration`, `Radio.Metrics`,
  `RTLSDRCore`) are byte-identical.
- `Radio.API.deps.json` gains the `Radio.Input` entry and moves `HidSharp` under it. `Radio.API.runtimeconfig.json`
  byte-identical; every other file byte-identical.

### UAT (local, Windows)

The Release `Radio.API` (Windows TFM, `Development`, Kestrel on `127.0.0.1:5199`, `Bluetooth:EnableOnStartup` and
`AutoAcceptConnections` off) was copied to a fresh directory, started, probed, and stopped, built from `main`
(`f772c89`) and then from 3b (`5e97d23`). No `Radio.API` process was left afterwards.

| Request | `main` | 3b |
|---|---|---|
| `GET /api/health/version` | 200, `f772c89` | 200, `5e97d23` |
| `GET /api/radio/presets` (empty) | 200 | 200, byte-identical |
| `POST /api/radio/presets` FM 101.1 MHz, then VHF 101.1 MHz | 201, 201 | 201, 201, identical but for `id`/`createdAt` |
| `GET /api/radio/presets` (two) | 200 | 200, identical but for `id`/`createdAt` |
| `POST /api/radio/presets/{id}/load` | 400 `Radio is not the active source` | same, byte-identical |
| `POST /api/radio/band` AM | 400 `Radio is not the active source` | same, byte-identical |
| `GET /api/sources`, `/api/sources/active`, `/api/sources/primary` | 200 | 200, identical but for the random file-player source id |
| `GET /api/integrations/encoder/status`, `/encoder/provisioning`, `/encoder/mapping` | 200 | 200, byte-identical |
| `GET /api/system/logging/levels` | 200 | 200, byte-identical |

`/encoder/mapping` resolves `RotaryEncoderActionRouter` from the running host, and through it both selectors, so
the Input chain resolved in the real container on both builds. File sink: 86 lines each, 0 `[ERR]`/`[FTL]`. After
normalising timestamps and ids the two logs differ only in (a) the two `HidRotaryEncoderService` lines' category
(`[Radio.Input.HidRotaryEncoderService] No rotary encoder found ...; will keep watching` and `... service started`)
and (b) the order of lines written in the same millisecond by `BackgroundService.ExecuteAsync` bodies that run
concurrently (`RotaryEncoderHostedService`'s "Starting rotary encoder service" against
`PhoneCallIntegrationService`'s, and the metrics services'); registration order did not change (above).

Not exercised: a real recall or band change (needs the SDR tuner; the 400 path is what a PC without one reaches,
and the selector tests cover the in-band recall against the production `RadioBandSwitcher`); a real encoder (Linux
HID hardware; `No rotary encoder found` on both builds); the box (no deploy).

### Pre-merge review

One reviewer (session model), briefed to falsify: no HIGH. It re-derived the test reconciliation and the DI dump
diff from the raw files and found them as stated, found no Infrastructure type in `src/Radio.Input`, no change in
argument order, logger or exception path at the two call sites, and no setting keyed on the old log category.
Fixed: two MEDIUM (the `IRadioBandSwitch.TuneAsync` summary said it always keeps the band, but a frequency outside
the band falls back to tuning by frequency; "body unchanged" for `AddRotaryEncoders` was true only against the seam
commit, not `main`) and the LOW wording findings (three `RadioBandSwitch` Warnings, not two; stale `Func<>` counts
in `RotaryEncoderRegistrationTests`; `InputServiceExtensions`' list of what it resolves; "same container plus one
registration"; the `SwitchAsync` summary; the ADR amendment's probe included `HidSharp`). Left: the
`appsettings.example.json` `Logging` block (Logging, above).

### For the owner after a deploy (encoders are Linux hardware; not exercised here)

1. `curl -s http://radio:5000/api/health/version` shows the merge SHA.
2. Turn each knob both ways: VOLUME changes the volume and the HUD, SOURCE opens the source overlay and moves its
   highlight, PRESETS opens the preset overlay, TUNING retunes.
3. SOURCE: press to commit a band (e.g. FM → AM): the dial lands on AM's last-tuned frequency, not a band edge.
4. PRESETS: press to recall a preset, once from radio and once from another source; for a VHF/AIR/WB preset,
   the band shown afterwards is the preset's band.
5. Long-press PRESETS saves the current station.
6. `/api/integrations/encoders` (or System Config → Integrations) reports the encoder connected; the file sink
   shows the encoder's lines under `[Radio.Input.`.

## 3c — `Radio.Audio.Cast`

### The edges, measured by the compiler

The dossier's stop condition was "if it needs more of the engine than an interface". Measured at `bc5c61a`: the
Cast files of `Audio/Outputs` (everything but `LocalAudioOutput.cs`) compiled in a scratch project that referenced
`Radio.Core`, `Radio.Configuration` and `Radio.Metrics` only, plus their own packages (SharpCaster 3.0.0,
NAudio.Lame.CrossPlatform 2.2.1, Microsoft.Data.Sqlite, Microsoft.Extensions.Options/Http), with no
`InternalsVisibleTo` from anything. Each pass stubbed what the last one reported, so the next could bind method
bodies; the last pass also generated XML docs, to catch `cref`s.

| Pass | Errors (all outbound edges into Infrastructure) |
|---|---|
| 1 | `using Radio.Infrastructure.Audio.Fingerprinting.Data` (`CastDeviceCacheRepository.cs:3`), `using Radio.Infrastructure.Audio.SoundFlow` (`DirectCastStreamingService.cs:6`) |
| 2 | `FingerprintDbContext` (`CastDeviceCacheRepository.cs:12,16`; it calls `GetConnectionAsync` three times) |
| 3 | `SoundFlowAudioEngine` (`DirectCastStreamingService.cs:270`, then `GetOutputTapDiagnostics()` and the `OutputTapDiagnostics` struct at `:272`); `TappedOutputStreamReader` (`:297`, `:447`; `ReaderId` and `Available`) |
| 4 (docs on) | CS1574: `<see cref="Services.AudioPreferencePersistence"/>` (`CastDeviceVolumeStore.cs:37`) |

Nothing else: no mixer, no SoundFlow type, no `TappedOutputStream` member beyond those two reader properties, no
Infrastructure internal. The audio itself already arrives through `Radio.Core`
(`IAudioEngine.CreateStreamReader`/`GetMixedOutputStream`). The two engine edges are **diagnostics only**: each
is an `is` test that, when it matches, writes a log line (the tap state when DirectChannel starts; a reader's id
and available bytes at start and for the first five chunks). So the stop condition does not apply, and 3c went
ahead.

Inbound (Infrastructure naming Cast types) is fine for a one-way reference: `AddAudioOutputs` registers the outputs,
`CastConsoleVolumeFollower` (AUD-81) holds a `GoogleCastOutput`, and `SoundFlowAudioEngine` tests its Cast output for
`GoogleCastOutput` to call `DisconnectAsync` when it stops Cast.

### Decisions

- **`ICastDeviceCache`, in `Radio.Audio.Cast`; `CastDeviceCacheRepository` stays in Infrastructure and implements
  it.** The table it reads lives in the fingerprint database, so the repository stays with `FingerprintDbContext`.
  The interface is the three members `GoogleCastOutput` calls (`GetAllAsync`, `SaveAllAsync`, `RemoveStaleAsync`).
  ⚠ `GoogleCastOutput`'s constructor takes it as an **optional** parameter, so with no registration the container
  would pass `null` and the output would fall back to its JSON file without a word. `AddAudioOutputs` forwards it to
  the existing repository singleton, and `CastDeviceCacheRegistrationTests` pins that (checked by deleting the
  line: it fails).
- **`IOutputTapDiagnosticsSource` and `IOutputTapReaderDiagnostics`, in `Radio.Core`** (`Interfaces/Audio`), with
  `OutputTapDiagnostics` moved there unchanged from `TappedOutputStream.cs`. `SoundFlowAudioEngine` and
  `TappedOutputStreamReader` implement them, and `DirectCastStreamingService` tests for the interfaces where it tested
  for the classes. Nothing else implements them, so the tests match exactly when they matched before.
  `OutputTapDiagnosticsContractTests` pins both (checked by removing each interface: both fail). Defined in Core, not
  in Cast, so the engine does not come to depend on the Cast assembly; ARCH-5 move candidates
  (`Radio.Audio.Abstractions`).
- **`AudioOutputBase` moved unchanged to `Radio.Core`** (namespace `Radio.Core.Interfaces.Audio`, beside
  `IAudioOutput`). It is the base of `LocalAudioOutput`, which stays, and of the two Cast outputs. In
  `Radio.Audio.Cast` it would have made the local speaker output depend on the Cast assembly, and the engine project
  ARCH-5 carves would have inherited that. It logs only through the derived class's `Logger`, so its lines keep the
  derived categories. An ARCH-5 move candidate. Every file that used it already imported `Radio.Core.Interfaces.Audio`.
- **`CastConsoleVolumeFollower` and `CastConsoleVolumeCurve` stay in Infrastructure** (`Audio/Services`): the follower
  listens to the SoundFlow master mixer. It wires itself in through the internal
  `GoogleCastOutput.AttachConsoleFollower`, so `Radio.Audio.Cast` grants `InternalsVisibleTo` to
  `Radio.Infrastructure` (the same arrangement as Infrastructure → `Radio.Bluetooth.Windows`, ARCH-2).
- **What moved:** `GoogleCastOutput.cs` (with `ChromecastDeviceInfo`, `CachedCastDevice`, `CastNowPlayingMetadata` and
  the other types declared in it), `DirectCastStreamingService`, `DirectCastAudioChannel`, `HttpStreamOutput`,
  `WavChunkEncoder`, `CastDeviceVolumeStore.cs` (`ICastDeviceVolumeStore`, `ConfigStoreCastDeviceVolumeStore`),
  `SharpCasterCallbackGuard`, `ICastDeviceCache`. Namespace `Radio.Audio.Cast`. Each file differs from its original
  only in its `namespace` line, except `GoogleCastOutput.cs` (the seam's constructor parameter type, and the LOG-2
  comment above `_consoleLogger`, which now names `Radio.Audio.Cast`), `DirectCastStreamingService.cs` (the seam) and
  `CastDeviceVolumeStore.cs` (the `cref`). `WavChunkEncoder` moved as it was although nothing in `src/`, `tests/` or
  `tools/` calls it any more (DirectChannel sends raw PCM); deleting it is not this PR's business.
- **Packages:** SharpCaster 3.0.0 and NAudio.Lame.CrossPlatform 2.2.1 moved from Infrastructure to
  `Radio.Audio.Cast`; nothing else in Infrastructure used them. `Radio.Bluetooth.Windows` declares its own `NAudio`,
  and `tools/CastDebug` its own SharpCaster (not in the solution).

| Project | References | Registered by | Infrastructure → it? |
|---|---|---|---|
| `Radio.Audio.Cast` | `Radio.Core`, `Radio.Configuration`, `Radio.Metrics`; SharpCaster 3.0.0, NAudio.Lame.CrossPlatform 2.2.1 (both moved), Microsoft.Extensions.Options 10.0.0 | `AddAudioOutputs` in Infrastructure's `AudioServiceExtensions`, unchanged, plus the `ICastDeviceCache` forward | Yes |

`Radio.API` (four files name Cast types) and the AudioUAT tool reference it directly. `InternalsVisibleTo`:
`Radio.Audio.Cast.Tests`; `Radio.Infrastructure` (above); `Radio.Infrastructure.Tests` and `Radio.API.Tests`, whose
Cast tests set `GoogleCastOutput`'s internal `*OverrideForTests` seams, which they reached through Infrastructure's
own `InternalsVisibleTo` before the move.

### Tests

`tests/Radio.Audio.Cast.Tests` holds the 251 Cast tests from `Radio.Infrastructure.Tests/Audio/Outputs` (namespace
`Radio.Audio.Cast.Tests`) and references `Radio.Audio.Cast` only, so the pair is in `Leaves.slnf`, with
`Radio.Configuration` and `Radio.Metrics`. `LocalAudioOutputTests` (24) stays with `LocalAudioOutput`.
`CastConsoleTestHarness.cs` moved with the Cast tests; `CastConsoleVolumeFollowerTests` (the follower stays) still
drives a real `GoogleCastOutput` through it, so `Radio.Infrastructure.Tests` compiles that one file in by link, as
3b did with `EncoderSelectorTestDoubles.cs`. Its types are `internal`, so each assembly has its own copy.

New tests: `CastDeviceCacheRegistrationTests` (2) and `OutputTapDiagnosticsContractTests` (2) in
Infrastructure.Tests, and `ShippedLogLevelsTests.CastOutputs_KeepTheLevelTheyHadAsInfrastructureAudio` (6 cases) in
API.Tests (Logging, below).

**Tree-scanning tests.** The `Radio.Core.Tests` lints (`LogSafetyLint`, `TestSeamLabelLint`, `AsyncEventFanOutLint`)
and `NoRawMiniAudioEngineConstructionTests` enumerate all of `src/`, so they still scan the moved files. The
path-pinned ones name `Audio/Sources`, `Audio/SoundFlow` or `Platform/Bluetooth` files, none of which moved; no test,
script or workflow names an `Audio/Outputs` path.

### Test accounting (gate filter `Category!=Integration&FullyQualifiedName!~E2ETests`)

Measured on Windows (SDK 10.0.400), `main` `bc5c61a` against `700fbc0` (the carve plus the review fixes), from TRX
files; the same counts on Linux (WSL, `~/dotnet10`, SDK 10.0.403).

| Project | `main` | 3c | Moved |
|---|---|---|---|
| Radio.Infrastructure.Tests | 2,155 | **1,908** | −251, +4 new (`CastDeviceCacheRegistrationTests` 2, `OutputTapDiagnosticsContractTests` 2) |
| Radio.Audio.Cast.Tests (new) | — | **251** | `GoogleCastOutputConsoleVolumeTests` 68, `GoogleCastOutputConsoleVolumeTests_OnTheDeviceModel` 68, `GoogleCastOutputDirectChannelFallbackTests` 29, `GoogleCastOutputTests` 23, `HttpStreamOutputTests` 20, `GoogleCastOutputLifecycleTests` 9, `GoogleCastOutputConnectionLossTests` 8, `GoogleCastOutputVolumeMemoryTests` 7, `SharpCasterCallbackGuardTests` 6, `GoogleCastOutputStartSupersededTests` 5, `GoogleCastOutputConcurrencyTests` 4, `ConfigStoreCastDeviceVolumeStoreTests` 2, `DirectCastStreamingServiceTests` 2 |
| Radio.API.Tests | 767 | **773** | +6 new (`ShippedLogLevelsTests` Cast cases) |
| Every other project | unchanged | unchanged | — |

2,155 − 251 + 4 = 1,908. The 251 names on `main` under `Radio.Infrastructure.Tests.Audio.Outputs.` other than
`LocalAudioOutputTests.`, with that prefix mapped to `Radio.Audio.Cast.Tests.`, are exactly the 251 names
`Radio.Audio.Cast.Tests` reports; Infrastructure.Tests' 1,908 are `main`'s 1,904 that stayed plus the four new
tests; API.Tests is `main`'s 767 plus the six new cases; every other project's name list is identical to `main`'s. No duplicate
name in any list but `Radio.Web.Tests`, whose one (`UnknownPhase_RendersNothing`, reported twice without a class name) is the same on
`main`.

### Registrations

A throwaway console app called `AddSoundFlowAudio` on a fresh `ServiceCollection` against `main` and 3c, on Windows
(`d33cda2`) and on Linux (`700fbc0`). `main`: 135 descriptors on Windows, 136 on Linux (Linux-only registrations);
3c: one more on each. The one added is **`ICastDeviceCache`, Singleton, factory** (the
forward to `CastDeviceCacheRepository`), at index 82 on Windows (83 on Linux), immediately after the repository it
forwards to. With that line
removed, the index column dropped, and `Radio.Infrastructure.Audio.Outputs.{ICastDeviceVolumeStore, GoogleCastOutput,
HttpStreamOutput}` read as `Radio.Audio.Cast.*`, the two dumps are **identical on both platforms**: same services, same order, same
lifetimes, same implementation kinds. `LocalAudioOutput` and `CastDeviceCacheRepository` keep their names. The
`IHostedService` entries keep their positions (the last shifts by one), so hosted-service start order is unchanged.
`Radio.API`'s `Program.cs` is not touched by this PR.

### Logging

Logger categories follow the namespace: `Radio.Infrastructure.Audio.Outputs.{GoogleCastOutput, HttpStreamOutput,
ConfigStoreCastDeviceVolumeStore}` → `Radio.Audio.Cast.*`. `DirectCastStreamingService`, `DirectCastAudioChannel`
and `SharpCasterCallbackGuard` write through `GoogleCastOutput`'s logger; the AUD-81 console lines through the
follower's (`Radio.Infrastructure.Audio.Services.CastConsoleVolumeFollower`, Information), unchanged; and
`AudioOutputBase` through the derived output's.

⚠ **Unlike 3a and 3b, this move would have changed a level.** The old categories sat under LOG-2's
`Radio.Infrastructure.Audio` override (Warning); `Radio.Audio.Cast.*` would fall under `Radio` (Information), and
the Cast outputs log per connection, per stream start and per reader. So `src/Radio.API/appsettings.json` adds
**`"Radio.Audio.Cast": "Warning"`** (and a sentence to the LOG-2 `"//"` note). `ShippedLogLevelsTests` gained
`CastOutputs_KeepTheLevelTheyHadAsInfrastructureAudio`, six cases (three categories, with and without the deploy
overlay): Debug, Information and Warning written through the old and the new category are filtered identically, only
the two Warnings get through. Checked by mutation: with the override removed the six fail, and with it set to
Information (and the switch assertion taken out) the six fail on the Information line reaching the sink.
**Effective level unchanged (Warning) in the file sink and in journald.** `deploy/*/appsettings.Production.json`
have no Serilog section, and `Deploy-ToLinux.ps1` replaces `appsettings.json` on the box, so the override ships
with the binaries.

One runtime difference (LOG-5): the override is a new switch, `Radio.Audio.Cast`, listed by
`GET /api/system/logging/levels`. Raising `Radio.Infrastructure.Audio` used to raise Cast's lines too; now Cast has
its own switch, so it needs its own `PUT`. The DevTray *Verbose logs* card lowers every `Radio*` switch
(`SystemApiService.cs:354`), so it covers it. Recorded in `CLAUDE.md`'s LOG-2 note.

### UAT (local, Windows)

The Release `Radio.API` (Windows TFM, `Development`, Kestrel on `127.0.0.1:5199`, `Bluetooth:EnableOnStartup` and
`AutoAcceptConnections` off) was copied to a fresh directory (empty data store, so no saved default Cast device and
no auto-connect), started, probed with GETs only, and stopped by PID, built from `main` (`bc5c61a`) and then from 3c
(`d33cda2`). Nothing connected or cast to a speaker. No `Radio.API` process was left afterwards.

| Request | `main` | 3c |
|---|---|---|
| `GET /api/health/version` | 200, `bc5c61a` | 200, `d33cda2` |
| `GET /api/devices/cast/diagnostics` (before and after discovery) | 200 | 200, identical but for tap counters and timestamps (the engine runs on this PC's speakers) |
| `GET /api/devices/cast` (mDNS discovery, 15 s) | 200, 9 speakers | 200, the same 9 plus one more (`Master Bedroom speaker` answered the second run only) |
| `GET /api/devices/cast/cached` (before / after discovery) | 200 | 200, byte-identical before; after, as discovery |
| `GET /api/devices/cast/volume` | 409 | 409, byte-identical |
| `GET /api/devices/cast/default` | 404 | 404, byte-identical |
| `GET /api/devices/output`, `/output/default` | 200 | 200, byte-identical |
| `GET /api/diagnostics/audio-pipeline` | 200 | 200, identical but for counters and timestamps |
| `GET /api/system/logging/levels` | 200 | 200, identical plus the new `Radio.Audio.Cast` switch (`Warning`, configured `Warning`) |
| `GET :8080/stream/audio/mp3` | connection refused | connection refused |

`cast/diagnostics` reads the engine's tap through `SoundFlowAudioEngine.GetOutputTapDiagnostics()`, the method
`IOutputTapDiagnosticsSource` now names. The HTTP stream listener is not started on this PC on either build (it
starts with a Cast session), so `/stream/audio/mp3` was not reachable to compare. File sink: 86 lines each, 0
`[ERR]`/`[FTL]`, no line from a Cast category on either build (held at Warning on both). After sorting and
normalising timestamps and ids, the two logs differ only in the run directory, the discovery count (9 against 10)
and a Data Protection key id.

Not exercised here: connecting, casting, the DirectChannel stream and its diagnostics lines, the volume follower, the
AUD-112 fallback, the MP3 stream body (all need a speaker; the 251 moved tests and the API tests cover them, and the
owner checks below cover the box).

### Measurements

| | `main` | 3c |
|---|---|---|
| `Radio.Infrastructure.Tests`, Windows (suite Duration line) | 3 m 13 s | **1 m 39 s** |
| `Radio.Infrastructure.Tests`, Linux (wall / Duration) | 48 s / 46 s | — / 48 s (Duration, in the full-solution run) |
| `Radio.Audio.Cast.Tests` (Duration), Windows / Linux | — | 3 m 12 s / 31 s |
| `Radio.Audio.Cast` alone, `--no-incremental` (includes `Radio.Core`, `Radio.Configuration`, `Radio.Metrics`), Windows / Linux | — | 2.83 s / 1.28 s |
| `RadioConsole.sln -c Release --no-incremental`, Windows | 25.8 s | 26.3 s (`d33cda2`), 30.6 s (`700fbc0`) |

**On Windows the Cast tests were most of Infrastructure.Tests' time.** Infrastructure.Tests drops from 3 m 13 s to
1 m 39 s, and the 3 m 12 s moved with the Cast tests: on Windows their summed per-test time is about 519 s, led by
`GoogleCastOutputConcurrencyTests.ConnectThatSucceedsButLostTheRace_DiscardsItselfAndStaysUsable` at 35 s and a
handful of connect/volume tests at 5 to 7 s each. On Linux the same 251 tests take 31 s. Not investigated here (the
tests did not change); worth a look, since the slowest Windows test is far over the 5 s the `full` tier allows.
Times are one sample each, on a machine running other work: read the direction, not the decimals.

**Warnings: 32 / 0 on both platforms**, `--no-incremental`, at `main` and at `700fbc0`. On Windows the 32 file:line
locations are identical to `main`'s; on Linux the location list is identical too. `Radio.Audio.Cast` adds none (its
3 alone are `Radio.Core`'s). Every `.slnf` builds on Linux: Web 8 warnings, Tuner 0, Libraries 3, Leaves 3, all 0
errors; Leaves builds nothing from Infrastructure.

### Publish diff (deploy-shaped: `-f net10.0 -r linux-x64`, framework-dependent, on Linux)

`main` `bc5c61a` against `700fbc0`.

| | Files | Libraries in `deps.json` |
|---|---|---|
| Before | 73 | 45 |
| After | 76 | 46: `Radio.Audio.Cast` added (project); **the 34 packages are the same set at the same versions** |

- Added: `Radio.Audio.Cast.dll` (235,008 bytes), `.pdb`, `.xml`.
- `Sharpcaster.dll`, `NAudio.Lame.dll`, `NAudio.Core.dll`, `Google.Protobuf.dll`: byte-identical, still shipped. In
  `deps.json`, `Sharpcaster` 3.0.0 and `NAudio.Lame.CrossPlatform` 2.2.1 are now dependencies of
  `Radio.Audio.Cast/1.0.0` (were `Radio.Infrastructure/1.0.0`).
- `Radio.Infrastructure.dll` 1,326,592 → 1,084,416 bytes (and its `.pdb`, `.xml`): the moved code.
- `Radio.Core.dll` 251,392 → 256,512, `.xml` +10,086, `.pdb` follows: `AudioOutputBase`, `OutputTapDiagnostics` and
  the two interfaces (the `.xml` gains exactly their members).
- `Radio.API.dll` 2,881,024 → 2,882,560 and `.pdb`: its own code changed only in `using` lines; the rest is .NET 10's
  OpenAPI XML-comment generator embedding referenced projects' documentation (the moved members' IDs, the new Core
  docs). `Radio.API.xml` −306 bytes: 17 documentation IDs that name a moved Cast type are 18 characters shorter
  (`Radio.Audio.Cast.` for `Radio.Infrastructure.Audio.Outputs.`); the one naming `LocalAudioOutput` is unchanged.
- `Radio.Audio.Dsp`, `Radio.Display`, `Radio.Fingerprinting`, `Radio.Input`, `Radio.Weather` `.dll`/`.pdb`: same size,
  a few bytes differ: they reference `Radio.Core`, whose content changed (deterministic MVID and PDB id), as in 3b.
- `appsettings.json` +242 bytes: the `Radio.Audio.Cast` override and the sentence added to the LOG-2 note.
- `Radio.API.deps.json` gains the `Radio.Audio.Cast` entry and moves the two packages under it.
  `Radio.API.runtimeconfig.json` byte-identical; every other file byte-identical.

### Gates (final, `700fbc0`; later commits are docs only)

| | Windows (SDK 10.0.400) | Linux (WSL, SDK 10.0.403) |
|---|---|---|
| `RadioConsole.sln -c Release --no-incremental` | 32 / 0, locations identical to `main` | 32 / 0, locations identical to `main` |
| Tests | all green but the six known `SrcVariableResamplerTests`; Infrastructure.Tests 1,900 passed, 6 failed, 2 skipped of 1,908; Cast.Tests 251/251 | all green; Infrastructure.Tests 1,907 passed, 1 skipped of 1,908; Cast.Tests 251/251 |

⚠ One unrelated failure, recorded rather than retried: the Linux run on the carve commit `d33cda2` failed
`RTLSDRCore.Tests.FmWatchdog.FmWatchdogReceiverTests.ABlockQueuedBeforeABandChange_DoesNotTurnTheStartIntoARetune`
(`DSP thread produced no audio event`, a 10 s rendezvous at `FmWatchdogReceiverTests.cs:288` after a `SetBand`). It
passed in every other run (Windows twice, Linux at `700fbc0`). `RTLSDRCore` and its tests reference nothing this PR
changed. It looks like a race in the test between a queued block and the band change; not fixed here, since it is
outside 3c; worth a row.

### Pre-merge review

One reviewer (session model), briefed to falsify; read-only. **No HIGH.** It found the moved files differ from their
originals only as listed above, `IAudioEngine` is registered only as a forward to `SoundFlowAudioEngine` and
`CreateStreamReader` always returns the sealed `TappedOutputStreamReader` (so the interface tests match exactly when
the class tests did), `GoogleCastOutput` has one public constructor and no host passed a repository that would now be
lost (the AudioUAT tool registered none before or after), every moved logger is one of the three categories above, and
nothing else (script, deploy file, live doc) names the old category.

- **MEDIUM** (fixed): the dossier had no Linux evidence. The Linux registrations, warnings, test run and publish diff
  above answer it.
- **LOW** (fixed): `CastDeviceCacheRegistrationTests` pinned the forward but not what the output receives. A second
  test resolves `GoogleCastOutput` from the container and checks it holds the repository singleton; with the forward
  deleted it fails on exactly the silent `null`.
- **LOW** (fixed): `IOutputTapReaderDiagnostics`' remark said both values are logged for the first reads (only
  `Available` is); `ICastDeviceCache.GetAllAsync` said empty on any failure (the repository returns the rows read so
  far); `CLAUDE.md`'s Infrastructure line still said Cast; the LOG-2 comment in `GoogleCastOutput` named the wrong key.
- **LOW** (left, for ARCH-5): the `InternalsVisibleTo` to `Radio.Infrastructure` exists for `AttachConsoleFollower`
  alone but exposes all of `GoogleCastOutput`'s internals (the `*OverrideForTests` seams among them) to production
  Infrastructure code. Not a regression: it was one assembly before.

### For the owner after a deploy (Cast is the live audio path; none of this was exercised here)

1. `curl -s http://radio:5000/api/health/version` shows the merge SHA (and `:5002` the same).
2. `curl -s http://radio:5000/api/system/logging/levels` lists `Radio.Audio.Cast` at `Warning` (configured `Warning`).
   This also confirms the box's installed `appsettings.Production.json`, which this PR did not read, does not
   override it.
3. Cast to the **Office speaker** (Home Mini, CastLite). Audio plays. `journalctl -u radio-api --since '-10min'`
   has AUD-112's one fallback Warning (`... cannot play DirectChannel ... falling back to HttpMp3 via receiver
   CC1AD845`), and `curl -s http://radio:5000/api/devices/cast/diagnostics` shows `effectiveMode` `HttpMp3`,
   `applicationId` `CC1AD845`, and the same `directChannelCapability` as before the deploy.
4. Cast to **one other speaker**. Audio plays, and `cast/diagnostics` shows the same decision that speaker got
   before the deploy (if it streams DirectChannel, `directChannel` shows chunks being sent).
5. While casting, turn the console volume and mute/unmute it: the speaker follows (AUD-81).
6. Stop casting: the speaker stops and the console plays locally again.
7. In the file sink, the Cast lines carry the new category and only at Warning or above:
   `grep -h '\[Radio\.Audio\.Cast\.' /opt/radio-console/logs/radio-*.txt | grep -c '\[INF\]'` prints `0`.

#### Result (2026-12-03, box on `39c9b23`, which contains 3c's `e741a6f`)

✅ **3c Cast: owner verified casting manually.** The owner's report was "casting" as a whole, not items 3–6 one by
one. Read off the box:
- item 1 is covered by the deploy's SHA verification;
- item 2: `Radio.Audio.Cast` at `Warning`, configured `Warning`;
- item 3: the journal has AUD-112's "falling back to HttpMp3" Warning once in the 90 minutes before;
- item 7: 0 `[INF]` lines under `[Radio.Audio.Cast.` in the file sink.

*(As first recorded: **still outstanding (owner):** 3a (visualizer animates, sleep-screen forecast renders) and 3b (the encoder checks
above). The row stays ✅🔬 until they are recorded.)*

✅ **3a and 3b passed, 2026-12-03, owner, box on `39c9b23`:** "Visualizer and sleep screens pass. Knobs pass."
That is the visualizer animating and the sleep screen with its forecast (3a), and the encoder checks above (3b).
For 3b item 6, the file sink has 12 lines under `[Radio.Input.` since the deploy: the encoder's firmware check
passed and its configuration was applied and verified. **ARCH-3 closed; row archived.**
