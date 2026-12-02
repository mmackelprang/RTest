# `ARCH-3` — carve out the leaves only DI uses: Visualization, Input, Weather/Display, then Cast

[← Builder Queue index](../BUILDER_QUEUE.md)

🚧 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-2`](ARCH-2.md). No plan
yet; this dossier is the scope the owner approved.

## Split into three PRs (owner, 2026-12-02)

| Slice | Scope | State |
|---|---|---|
| **3a** | `Radio.Audio.Dsp` (scope item 1) and Weather/Display (item 3) | Branch `refactor/arch-3a-dsp-weather-display`, [#835](https://github.com/mmackelprang/RTest/pull/835) open, not merged. Outcome below. |
| **3b** | `Radio.Input` (item 2) | Not started. Its `RadioBandSwitch` edge (Why, above) has to be resolved first. |
| **3c** | `Radio.Audio.Cast` (item 4) | Not started. |

The row stays 🚧 until 3c merges.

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
move Input after Tuner, in `ARCH-5`.
`Audio/Outputs` (8.7k: GoogleCast, DirectChannel, HttpStream, LAME) is next, but it uses `Audio/SoundFlow`,
so it needs the engine's contracts reachable without the rest of Infrastructure.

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
