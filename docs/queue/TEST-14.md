# `TEST-14` — `GoogleCastOutputConcurrencyTests.ConnectThatSucceedsButLostTheRace_…` takes 30–35 s

[← Builder Queue index](../BUILDER_QUEUE.md)

📋 **Filed 2026-12-02** by the `ARCH-4` Builder, from the `ARCH-3c` measurements ([`ARCH-3`](../../archive/queue/ARCH-3.md) § 3c,
Measurements). **Pre-existing; the test did not change in `ARCH-3c` or `ARCH-4`.** No plan.

## What was measured

Per-test durations from the TRX files of `ARCH-4`'s full gate runs at `d3ca97e` (one sample per platform):

| | Windows | Linux (WSL) |
|---|---|---|
| `Radio.Audio.Cast.Tests.GoogleCastOutputConcurrencyTests.ConnectThatSucceedsButLostTheRace_DiscardsItselfAndStaysUsable` | **34.7 s** | **30.6 s** |
| `Radio.Audio.Cast.Tests` suite (Duration line) | 3 m 13 s | 31 s |
| Its tests' summed durations | 521 s | 105 s |
| Its tests over 5 s | 7 | 2 |

⚠ **This test is slow on both platforms**, not only on Windows: on Linux it is nearly the whole suite's 31 s. The
Windows/Linux gap in the suite comes from the others: on Windows six more Cast tests take 5–7.4 s each (the next
slowest is `GoogleCastOutputVolumeMemoryTests.AHeldConnect_PushesNoVolume_…` at 7.4 s), against one more on Linux
(that test, 5.3 s).

## Why it matters

The working rules (`~/.agent-gate/POLICY.md`, rule 9) allow no test over 5 s in the `full` tier: use a fake clock, share
the setup, or move it to `nightly`. The gate here runs every test, so this one alone holds `Radio.Audio.Cast.Tests`
to about half a minute on every run, on either platform.

## Related, not filed

Three `Radio.Infrastructure.Tests` tests also exceed 5 s on both platforms in the same runs (about 15.4–15.9 s each):
`SDRRadioAudioSourceScanTests.NoUsableMap_ScanSeeksLive_AndRecordsEveryStopOnTheBandMap`, `.AMapThatThrows_ScanSeeksLive`
and `.NoBandMaps_ScanSeeksLive`. Recorded here so the next pass over slow tests sees them; not investigated.

## Next step

Read what the test waits for. If it is a real connect or receive timeout, inject the timeout or a `TimeProvider`
(the house idiom, `CLAUDE.md` § *Test Timing*) so the test drives it; otherwise move it to a `nightly` category.
