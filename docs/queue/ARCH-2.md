# `ARCH-2` — Windows Bluetooth in its own project; Infrastructure single-TFM

[← Builder Queue index](../BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../decisions/DECISION-LOG.md). Depends on [`ARCH-1`](ARCH-1.md). No plan
yet; this dossier is the scope the owner approved.

## Why

`Radio.Infrastructure` builds two target frameworks on Windows (`net10.0` and
`net10.0-windows10.0.19041.0`) only for the WinRT Bluetooth code under `Platform/Bluetooth/Windows/`. Every
Windows build compiles about 62k lines twice, and the style warnings are counted twice: that is the gap
between the 46-warning Windows baseline and the 32-warning Linux one in `CLAUDE.md`.

## Scope

1. Move the Windows-only Bluetooth implementation (and NAudio's Windows-only WASAPI pieces, if they are the
   other reason for the second TFM — check) into a new `Radio.Bluetooth.Windows` project, the only
   Windows-TFM project. `Radio.Infrastructure` becomes `net10.0` on every host.
2. The API on Windows picks the implementation up by DI as it does today. Check how `Radio.API` and
   `Radio.Web` choose their own TFM on Windows; `Radio.Web` no longer needs the Windows TFM for anything
   Infrastructure gave it (`ARCH-1`).
3. Re-measure the Windows warning baseline `--no-incremental` on `main` and on the branch. It is expected
   to move toward 32. Update `CLAUDE.md` § *Build & Test Commands* with the measured figure and the date,
   and the memory note if one carries it.
4. Measure the Windows `RadioConsole.sln` build time before and after.

## Risks

- `#if WINDOWS_TARGET` blocks outside `Platform/Bluetooth/Windows/` would silently stop compiling on
  Windows. Grep for every one before moving anything.
- `Radio.Tools.BtSender` and any tool on the Windows TFM.
- Tests that run only on the Windows TFM.

## Done when

`dotnet build RadioConsole.sln -c Release --no-incremental` on Windows shows `Radio.Infrastructure` once, the
new baseline is in `CLAUDE.md`, and both platforms' gates are green at their (new) baselines.
