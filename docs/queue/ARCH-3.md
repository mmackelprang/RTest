# `ARCH-3` — carve out the leaves only DI uses: Visualization, Input, Weather/Display, then Cast

[← Builder Queue index](../BUILDER_QUEUE.md)

🚧 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-2`](ARCH-2.md). No plan
yet; this dossier is the scope the owner approved.

## Split into three PRs (owner, 2026-12-02)

| Slice | Scope | State |
|---|---|---|
| **3a** | `Radio.Audio.Dsp` (scope item 1) and Weather/Display (item 3) | Branch `refactor/arch-3a-dsp-weather-display`, PR open, not merged. Outcome below. |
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
| `Radio.Weather` | `Radio.Core`; `Microsoft.Extensions.Caching.Memory`, `.Http`, `.Options.ConfigurationExtensions` 10.0.0 | `AddRadioWeather`, which moved with it; `Radio.API`'s `Program.cs` was already its only caller, same line | No |
| `Radio.Display` | `Radio.Core`; `Microsoft.Extensions.Hosting.Abstractions` 10.0.0 | `Radio.API`'s `Program.cs`, Linux only, same lines (already the only site) | No |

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
