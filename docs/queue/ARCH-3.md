# `ARCH-3` — carve out the leaves only DI uses: Visualization, Input, Weather/Display, then Cast

[← Builder Queue index](../BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-2`](ARCH-2.md). No plan
yet; this dossier is the scope the owner approved.

## Why

By `using`/namespace matching (2026-12-02, not a compiler graph), `Audio/Visualization` (1.2k lines),
`Platform/Input` (4.9k), `Weather` and `Display` (2.2k together) are named only by
`DependencyInjection`. They are the cheapest carves: nothing else in Infrastructure should need them.
`Audio/Outputs` (8.7k: GoogleCast, DirectChannel, HttpStream, LAME) is next, but it uses `Audio/SoundFlow`,
so it needs the engine's contracts reachable without the rest of Infrastructure.

## Scope

One new project per leaf, in this order, each a separate commit that builds on its own first:

1. `Radio.Audio.Dsp`: `Audio/Visualization` plus `Radio.AudioAnalysis` (merge or reference, decide in the plan).
2. `Radio.Input`: `Platform/Input`.
3. Weather and Display: one project or two, decide in the plan.
4. `Radio.Audio.Cast`: `Audio/Outputs` Cast, HttpStream and LAME. ⚠ Stop and re-plan if it needs more of
   the engine than an interface; that is `ARCH-5`'s territory.

For each: split its tests out of `Radio.Infrastructure.Tests` into a matching test project, and add the pair
to a solution filter.

## Measure

- Per-project test counts before and after. The moved tests must add up: a test lost in a move is a red gate.
- `Radio.Infrastructure.Tests` run time on both platforms (2,739 tests, 3m15s Windows / 47s Linux on
  2026-12-02).
- Build time of each new project alone.

## Risks

- `InternalsVisibleTo` seams: tests in `Radio.Infrastructure.Tests` that reach `internal` members of a moved
  type need the new assembly's `InternalsVisibleTo`.
- Tree-scanning tests (seam lint, `NoRawMiniAudioEngineConstruction`) that assume a path under
  `src/Radio.Infrastructure/`.
- DI registration order in `DependencyInjection`.
