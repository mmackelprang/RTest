# `TEST-13` — `FmWatchdogReceiverTests.ABlockQueuedBeforeABandChange_…` failed once on a 10 s rendezvous

[← Builder Queue index](../BUILDER_QUEUE.md)

📋 **Filed 2026-12-02** by the `ARCH-4` Builder, from the `ARCH-3c` gates ([`ARCH-3`](../../archive/queue/ARCH-3.md) § 3c, Gates). **Seen once,
not reproduced; cause not investigated.** No plan.

## What was seen

- `RTLSDRCore.Tests.FmWatchdog.FmWatchdogReceiverTests.ABlockQueuedBeforeABandChange_DoesNotTurnTheStartIntoARetune`
  failed once, on Linux (WSL), in the full gate run on the `ARCH-3c` carve commit `d33cda2`, with
  `DSP thread produced no audio event`. That message is `ReceiverHarness.WaitForEvents`
  (`tests/RTLSDRCore.Tests/AmChain/ReceiverHarness.cs:68`), a 10 s wait for each audio event.
- It passed in every other run recorded: Windows twice and Linux once during `ARCH-3c`, and Windows at `e741a6f`, Windows
  at `d3ca97e` and Linux at `d3ca97e` during `ARCH-4`.
- `RTLSDRCore` and its tests reference nothing `ARCH-3c` or `ARCH-4` changed.

## What is not known

- **Which wait timed out.** The `ARCH-3c` record says the failure was at `FmWatchdogReceiverTests.cs:288` "after a
  `SetBand`". The file is unchanged since `d33cda2`, and there `:288` is the **first** `WaitForEvents(1)`, which runs
  **before** `SetBand` (`:290`); the wait after it is `:292`. The stack trace was not kept, so the two cannot be
  reconciled now.
- The mechanism. Not read from code.

## The rule that applies

`CLAUDE.md` § *Test Timing — never race a wall clock against a wall clock*: a test must not depend on production code's
own thread doing something inside a wall-clock window. Find what the wait is synchronising on; prefer a rendezvous the
test controls to a longer timeout. Raising the 10 s would make it a slow flaky test, not a fixed one.

## Next step

Read the test against `FmWatchdogReceiver` and the harness's `DspGate` / `RaiseOnly`, and state whether a wait can be
starved or can miss its event. If it can, make it deterministic; if a run reproduces it, keep the stack trace.
