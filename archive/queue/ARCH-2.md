# `ARCH-2` — Windows Bluetooth in its own project; Infrastructure single-TFM

[← Builder Queue index](../../docs/BUILDER_QUEUE.md)

**Filed 2026-12-02** with [ADR-037](../../docs/decisions/DECISION-LOG.md). Depends on [`ARCH-1`](ARCH-1.md). No plan;
this dossier is the scope the owner approved. Outcome at the end.

## Why

*(As filed; describes `main` before this row.)* `Radio.Infrastructure` builds two target frameworks on Windows (`net10.0` and
`net10.0-windows10.0.19041.0`) for the WinRT Bluetooth code (`Platform/Bluetooth/Windows/`, plus
`Platform/Bluetooth/WindowsBluetoothService.cs`, which sits outside that folder) and NAudio's WASAPI pieces. Every
Windows build compiles about 62k lines twice, and the style warnings are counted twice: that is the gap
between the 46-warning Windows baseline and the 32-warning Linux one in `CLAUDE.md`.

## Scope

1. Move the Windows-only Bluetooth implementation (and NAudio's Windows-only WASAPI pieces, if they are the
   other reason for the second TFM — check) into a new `Radio.Bluetooth.Windows` project, the only
   Windows-TFM project. `Radio.Infrastructure` becomes `net10.0` on every host.
2. ⚠ **Today the platform choice is made at compile time, not by DI:** `BluetoothServiceFactory.cs` picks
   the implementation under `#if WINDOWS_TARGET`, and `WindowsBluetoothService.cs` carries 10 more
   `#if WINDOWS_TARGET` blocks (11 in `src/`, all in those two files, 2026-12-02). With a `net10.0`-only
   Infrastructure those bodies compile out, so this row needs a new seam: the Windows project registers its
   implementation, and the factory (or DI) takes it when present. Check how `Radio.API` and `Radio.Web`
   choose their own TFM on Windows; `Radio.Web` no longer needs the Windows TFM for anything Infrastructure
   gave it (`ARCH-1`).
3. Re-measure the Windows warning baseline `--no-incremental` on `main` and on the branch. It is expected
   to move toward 32. Update `CLAUDE.md` § *Build & Test Commands* with the measured figure and the date,
   and the memory note if one carries it.
4. Measure the Windows `RadioConsole.sln` build time before and after.

## Risks

- `#if WINDOWS_TARGET` blocks left in Infrastructure would silently stop compiling on Windows. Grep for
  every one before moving anything, and re-grep after.
- `Radio.Tools.BtSender` and any tool on the Windows TFM.
- Tests that run only on the Windows TFM.

## Done when

`dotnet build RadioConsole.sln -c Release --no-incremental` on Windows shows `Radio.Infrastructure` once, the
new baseline is in `CLAUDE.md`, and both platforms' gates are green at their (new) baselines.

## Outcome (2026-12-02)

✅ **Closed 2026-12-03: the last box check passed (§ Box check, at the end); row archived.** *(Was ✅🔬 until then:)*

✅🔬 **Shipped in [#834](https://github.com/mmackelprang/RTest/pull/834); deployed 2026-12-02 (box on `5cff831`).
Owner box checks passed except a phone connecting and playing, still outstanding (§ Box check, at the end).**
Windows figures from SDK
10.0.400, one run at a time, `main` `fc65ab7` against the branch. The linux-x64 publish changes (two
unused assemblies leave it, see below), so the box gets a different `Radio.API` on its next deploy: hence 🔬.

### 1. What moved

- `src/Radio.Bluetooth.Windows` (new, `net10.0-windows10.0.19041.0`, `EnableWindowsTargeting` so the Linux
  solution build restores it): `WindowsBluetoothService`, `WindowsA2dpSinkManager`, `WindowsMediaSessionWatcher`,
  `WasapiLoopbackCaptureSource`, namespace `Radio.Bluetooth.Windows`. It owns `InTheHand.Net.Bluetooth` 4.2.2
  and `NAudio` 2.2.1; only that code used either.
- **NAudio's WASAPI pieces were the only other reason for the second TFM**, and they were already inside
  `Platform/Bluetooth/Windows/` (`WasapiLoopbackCaptureSource`). Nothing else in Infrastructure needed it.
- `Radio.Infrastructure` is `net10.0` on every host. `Tmds.DBus` is unconditional (it was `net10.0`-only).

### 2. The seam

- `IPlatformBluetoothServiceFactory` (public, Infrastructure). `BluetoothServiceFactory.Create`: disabled →
  null service; Linux → `LinuxBluetoothService`; otherwise the registered platform factory's service; else
  the null service.
- On Linux nothing changes: `AddSoundFlowAudio` registers `LinuxBluetoothService` and the `IBluetoothService`
  registration returns it without reaching the factory, exactly as before. Infrastructure registers no
  platform factory.
- `Radio.API` references the Windows project only when its `TargetFramework` is the Windows TFM, and
  `Program.cs` calls `AddWindowsBluetooth()` under `#if WINDOWS` (the SDK's symbol for that TFM).
- `BluetoothAudioSource`'s three `is WindowsBluetoothService` checks are `is IBluetoothLoopbackCapture`
  (internal interface; only the Windows service implements it).
- Tests: `BluetoothServiceSelectionTests` (Infrastructure.Tests, +8: the selection rule on every host;
  `Create` on the real OS, so the Windows gate covers the platform arm and the Linux gate the Linux arm;
  `AddSoundFlowAudio` registers no platform factory and `LinuxBluetoothService` on Linux only) and
  `BluetoothPlatformRegistrationTests` (API.Tests, +1: the API host resolves `WindowsBluetoothService` on the
  Windows TFM and `LinuxBluetoothService` on Linux).

### 3. Conditional-compilation sites

Before, in `src/` and `tests/`: 11 `#if WINDOWS_TARGET` (`BluetoothServiceFactory.cs` 1, `WindowsBluetoothService.cs`
10) and 9 `#if !WINDOWS_TARGET` (`SrcVariableResampler.cs`, `AudioServiceExtensions.cs` ×3, `Native/IBtCaptureStream.cs`,
`PipeWireNative.cs`, `PipeWireNativeStream.cs`, `PipeWireRegistryListener.cs`, `SrcVariableResamplerTests.cs`).
After: none. The ten in the Windows service kept their Windows branch (two `#else` stubs from the net8 era
deleted); the factory's became the run-time seam; the nine `!WINDOWS_TARGET` bodies are unconditional, which is
what Linux always compiled. Each of the three in `AudioServiceExtensions` already had a run-time Linux check
inside. New: two `#if WINDOWS` in `Radio.API/Program.cs` (the `using` and the registration). Run-time
`OperatingSystem.IsWindows`/`IsOSPlatform(Windows)` sites are unchanged apart from the factory's, which went.

### 4. Warning baseline

| | Windows | Linux |
|---|---|---|
| `main` `fc65ab7`, `--no-incremental` | 46 / 0 | 32 / 0 |
| Branch | **32 / 0** | **32 / 0** |

The 14 that went on Windows were each the `net10.0-windows10.0.19041.0` copy of a `net10.0` `IDE0011` at the same
file:line in `Radio.Infrastructure` (SoundFlowPlaybackService ×2, BluetoothAudioSource, USBAudioSourceBase,
PbapContactRepository ×3, PbapSyncService, VCardParser ×4, BluetoothMgmtEventParser, BluetoothMgmtMonitor). The
32 locations left are the same 32 as on `main`; no warning went for another reason and the new project adds
none (its files produced none under the Windows TFM on `main` either). The build log lists `Radio.Infrastructure`
once. On Linux (WSL, `~/dotnet10`) the 32 locations are identical on `main` and the branch, and identical to the Windows 32: `Radio.Bluetooth.Windows` builds there too (`EnableWindowsTargeting`) and adds none.

### 5. Build time (Windows, `RadioConsole.sln -c Release --no-incremental`, after a restore)

| | Runs (wall clock) |
|---|---|
| `main` | 25.2 s, 26.3 s, 23.3 s, 21.9 s |
| Branch | 26.0 s, 29.3 s, 26.2 s |

**No wall-clock saving.** The second Infrastructure compile ran in parallel with other projects, so dropping it
does not shorten the build; the branch adds one project to the critical path (Infrastructure →
Radio.Bluetooth.Windows → Radio.API), which fits it being, if anything, a few seconds slower. The machine was
running other work: read the direction, not the decimals. What the row did save is the duplicate compile and
the 14 duplicate warnings.

### 6. Publish diff (deploy-shaped: `-f net10.0 -r linux-x64`, framework-dependent, from Windows)

| | Files | Libraries in `deps.json` |
|---|---|---|
| Before | 63 | 43 |
| After | 61 | 41: `InTheHand.Net.Bluetooth` 4.2.2 and `Linux.Bluetooth` 5.67.1 gone, **none added, every remaining version identical** |

- `InTheHand.Net.Bluetooth.dll` and `Linux.Bluetooth.dll` leave. On `main` InTheHand was used only by
  `WindowsBluetoothService`, which a Linux host never constructs, and `Linux.Bluetooth` came only as InTheHand's
  dependency; no code names it. `Radio.Bluetooth.Windows` is not restored or published (the restore log does
  not name it).
- `Radio.Infrastructure.dll` / `.pdb` / `.xml` change: the code above (`.dll` 1,513,984 → 1,495,040 bytes).
- `Radio.API.dll` grows 3,584 bytes with no change to its code on `net10.0` (the `#if WINDOWS` block compiles
  out): .NET 10's OpenAPI XML-comment source generator embeds the doc comments of referenced projects' public
  types, and Infrastructure gained a public, documented interface (its summary text is in the new binary, not
  the old one).
- `Radio.API.deps.json` loses the two libraries.
- `RTLSDRCore`, `Radio.Core`, `Radio.Configuration`, `Radio.Fingerprinting`, `Radio.Metrics`: same size; the
  bytes differ only because each `.pdb` embeds the SourceLink map (worktree root and commit SHA), which changes
  the PDB id and checksum the `.dll` carries. With paths mapped, the only differing PDB content was that map.
- `Radio.API.runtimeconfig.json` byte-identical.

A Windows-TFM publish (not what the deploy ships) adds `Radio.Bluetooth.Windows.dll` (+`.pdb`, `.xml`) and
`Tmds.DBus.dll` (Infrastructure's `net10.0` build carries the Linux Bluetooth code on Windows too, unused there);
InTheHand and NAudio are still present through the new project and `runtimeconfig.json` is identical.

### 7. Behaviour changes, Windows only

- `WindowsBluetoothService`'s logger category is now `Radio.Bluetooth.Windows.WindowsBluetoothService`, outside
  the `Radio.Infrastructure.Platform.Bluetooth` Warning override in `src/Radio.API/appsettings.json`, so its
  Information lines reach the file sink on a Windows host.
- A non-Linux host that registers no platform factory (an Infrastructure-only tool on Windows) gets the null
  service, where `main` gave it a `WindowsBluetoothService` compiled without WinRT. Radio.API is unaffected.
- Possible follow-up, not done: `Radio.Web` still picks the Windows TFM on Windows though nothing in it needs one.

### Gates (test filter `Category!=Integration&FullyQualifiedName!~E2ETests`)

| Project | `main`, Windows | Branch, Windows | Branch, Linux |
|---|---|---|---|
| Radio.Infrastructure.Tests | 2,743 passed, 6 failed, 2 skipped / 2,751 | 2,751 passed, 6 failed, 2 skipped / **2,759** | 2,758 passed, 1 skipped / 2,759 |
| Radio.API.Tests | 766 | **767** | 767 |
| Radio.Web.Tests | 2,298 | 2,298 | 2,298 |
| RTLSDRCore.Tests | 576 | 576 | 576 |
| Radio.Core.Tests | 269 | 269 | 269 |
| Radio.Fingerprinting.Tests | 150 | 150 | 150 |
| Radio.Configuration.Tests | 115 | 115 | 115 |
| Radio.AudioAnalysis.Tests | 35 | 35 | 35 |
| Radio.IntegrationTests | 29 passed, 2 skipped / 31 | same | same |
| Radio.Metrics.Tests | 28 | 28 | 28 |

+8 in Infrastructure.Tests and +1 in API.Tests are the new tests; nothing moved or was removed. The six Windows
failures are the known `SrcVariableResamplerTests` (`libsamplerate.so.0`). `Web.slnf`, `Tuner.slnf` and
`Libraries.slnf` build on Linux (8, 0 and 3 warnings, as at `ARCH-1`).

### UAT

Local, Windows: the Release `Radio.API` (Windows TFM, `Development`) started from its output directory with
`Bluetooth:EnableOnStartup` and `AutoAcceptConnections` off, so the PC's radio stayed connectable rather than
discoverable. `GET /api/health/version` 200. The file sink logged
`[Radio.Bluetooth.Windows.WindowsBluetoothService] Bluetooth radio found: …, Mode: "Connectable"`, and
`GET /api/bluetooth/status` returned `isAvailable: true`, `state: On` with the PC's paired devices, read through
InTheHand: the Windows implementation is the one selected. No Error or Fatal line. Stopped by PID.

Linux: no deploy. The registration tests above, the registration dump below and the unchanged publish stand in.
Registration dump (WSL): a throwaway console app calling `AddSoundFlowAudio` on a fresh `ServiceCollection`, run
against `main` and the branch, printed the same 135 descriptors (service type, lifetime, implementation kind,
order), `LinuxBluetoothService` / `IBluetoothService` / `ICaptureStreamSnapshotSource` among them, and no
`IPlatformBluetoothServiceFactory`. The linux-x64 publish diff run on Linux matched the one above (61 files,
the same two libraries gone), and there the five unchanged project assemblies were byte-identical.

*(As filed:)* ⚠ **Box check outstanding (owner's call to deploy):** after a deploy, `/api/health/version` on `:5000`
reports the merge SHA, `GET /api/bluetooth/status` answers as before, and a phone connects and plays through the
console.

### Box check (owner, 2026-12-02, after deploying `5cff831`)

- ✅ `/api/health/version` on `:5000` (and on `:5002`) reports `5cff831`; the deploy verified both. `radio-api` and
  `radio-web` active; kiosk live (14 connections to `:5002`, `radio-kiosk` active).
- ✅ `GET /api/bluetooth/status` on `:5000`: `isAvailable: true`, `state: On`, the paired phone listed. Not connected,
  which is expected straight after the restart.
- ⚠ **Outstanding (owner): a phone actually connects and plays through the console.** Until that is recorded the row
  stays ✅🔬.

**Closed 2026-12-03: ✅ a phone connects and plays.** This was recorded by the owner's ARCH-5a live UAT on `39c9b23`,
which contains this row's `5cff831`. The deploy restart dropped Bluetooth, so the phone reconnected before that
check's 5+ minutes of A2DP playback. Play history on the box shows Bluetooth plays at 08:54–08:55 with `Avrcp`
metadata. Row archived.
