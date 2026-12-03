# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Cross-Service Boundary (IMPORTANT)

This service shares the Ubuntu box (`radio`) with RotaryPhone. **Read before any BT/audio work:**

**`D:\prj\RotaryPhone\docs\prompts\RADIO-CONSOLE-BT-AUDIO-BOUNDARY.md`** — Defines which BT adapter, profiles, and WirePlumber configs each service owns. Violating these boundaries will break the other service's audio.

Key rules:
- Radio Console owns **TP-Link UB500** (`hci0`, `78:20:51:F5:FB:A7`) for music/A2DP
- RotaryPhone owns **Intel AX201** (`hci1`, `10:91:D1:FE:00:46`) for voice/HFP
- Radio Console manages all `/etc/wireplumber/bluetooth.lua.d/` configs
- Always `bluetoothctl select 78:20:51:F5:FB:A7` before any bluetoothctl commands
- If you need to change any boundary, update the boundary doc first

To request changes from the RotaryPhone session, update the boundary doc's Change Log and optionally create a prompt file at `D:\prj\RotaryPhone\docs\prompts/`. See the boundary doc's "Passing Work Between Sessions" section for the full protocol.

## Project Overview

**Grandpa Anderson's Console Radio Remade** - A modern audio command center restoring vintage console radio functionality with modern capabilities (Bluetooth A2DP, streaming, smart home events, Chromecast audio).

**Target Platform:** Intel N100 mini-PC (`x86_64`, Ubuntu); Raspberry Pi 5 (`linux-arm64`) is an untested ARM64 build. Windows and Linux development supported
**Stack:** .NET 10, ASP.NET Core, Blazor Server, SoundFlow audio engine, SQLite/JSON config

## Build & Test Commands

```bash
# Build
dotnet build --configuration Release

# Run all tests
dotnet test --configuration Release --verbosity normal

# Run single test
dotnet test --filter "FullyQualifiedName~TestClassName.TestMethodName"

# Build/test one area only (ARCH-1). For iteration; the gate is still RadioConsole.sln.
#   Web.slnf        Core, Configuration, Web, Web.Tests (+ RTLSDRCore, which Web.Tests uses) — no Infrastructure
#   Tuner.slnf      RTLSDRCore + tests
#   Libraries.slnf  the five extracted packages + Core, with their tests — no Infrastructure. Since ARCH-4
#                   Radio.Fingerprinting.Tests is in it (it compiles FingerprintDbContext in by link)
#   Leaves.slnf     Core + the projects carved out of Infrastructure by ARCH-3a (Radio.Audio.Dsp,
#                   Radio.Weather, Radio.Display) and Radio.AudioAnalysis, with those four test projects
#                   (not Radio.Core.Tests) — no Infrastructure. Radio.Input (ARCH-3b) is not in it:
#                   Radio.Input.Tests references Infrastructure for the real band switch. Radio.Audio.Cast
#                   (ARCH-3c) and its tests are, with Radio.Configuration and Radio.Metrics, which it uses.
#                   Radio.Audio.SoundFlow (ARCH-5b) and Radio.Audio.SoundFlow.Tests (ARCH-6) are, with
#                   Radio.Fingerprinting, which the engine uses (the tests also use AudioAnalysis and Dsp)
dotnet build Web.slnf -c Release
dotnet test Web.slnf -c Release

# Run API server (API docs: Scalar UI at http://localhost:5000/scalar/v1, OpenAPI JSON at
# /openapi/v1.json — also served on the box: http://radio:5000/scalar/v1, since OPS-14)
dotnet run --project src/Radio.API

# Run Web UI (http://localhost:5002)
dotnet run --project src/Radio.Web

# Run audio UAT tool
dotnet run --project tools/Radio.Tools.AudioUAT

# Deploy to Pi (from a Windows or Linux host running pwsh)
./deploy/Deploy-ToPi.ps1 -PiHost piradio -PiUser radio
```

### ⚠ Never pipe `dotnet test` into `tail` — it swallows the exit code

**Measured 2026-09-05: `dotnet test ... | tail` exited `0` while five tests were failing.** In a
pipeline the shell reports the exit status of the *last* command, and `tail` succeeds at tailing
whatever it was handed — including the output of a failed run. The same is true of `head`, `grep`,
and `cat`. Anything that reads a gate's result from `$?` or `$LASTEXITCODE` after a pipe is reading
`tail`'s opinion, not the suite's.

This matters more here than it looks, because the suite is large enough that piping to `tail` is the
natural reflex: a full run prints thousands of lines and only the last few are the summary.

```bash
# WRONG — always "passes"
dotnet test RadioConsole.sln -c Release | tail -30

# Right — keep the exit code, then read the file
dotnet test RadioConsole.sln -c Release > /tmp/test.log 2>&1; echo "exit=$?"
grep -E "Passed!|Failed!|error" /tmp/test.log
```

Read the **per-project summary lines** (`Passed! - Failed: 0, Passed: 141, ...`), one per test
project — a single missed `Failed: 4` is the whole point of the gate. Known-failing on Windows and
not a regression: six `SrcVariableResamplerTests` (`libsamplerate.so.0`, `TEST-5`; was four — re-measured 2026-09-30 by running the class alone on Windows, all six `DllNotFoundException`),
`NwsObservationIntegrationTests.RealNwsCall_*` (live network, `Category=Integration`, CI-excluded),
and `CoverArtPipelineIntegrationTests.CoverArtArchive_ReturnsValidUrl_ForKnownRecording` (added
2026-09-06 — same shape: `Category=Integration`, live Cover Art Archive API, fails on a 15 s HTTP
timeout, passes on re-run, and excluded by `build.yml:58`'s `Category!=Integration` filter, so CI
never runs it).

⚠ **The Release build baseline is 32 warnings, 0 errors on both Windows and Linux** — all
`IDE0011`, the same 32 file:line locations on each. *(Windows measured `--no-incremental` 2026-12-02 on
the `ARCH-2` branch, SDK 10.0.400; Linux 32/0 since 2026-09-28.)*

**Windows was 46 until `ARCH-2` (2026-12-02), and a commit from before it still measures 46.** The 14
extra were not separate warnings: `Radio.Infrastructure` built two target frameworks on Windows
(`net10.0` + `net10.0-windows10.0.19041.0`), so each of its 14 cross-platform `IDE0011` sites was
reported once per TFM. `ARCH-2` moved the WinRT Bluetooth code into `src/Radio.Bluetooth.Windows` and
made Infrastructure `net10.0` on every host. Measured on `main` `fc65ab7` against the branch: all 14
warnings that disappeared were the `net10.0-windows` twin of a `net10.0` warning at the same
file:line; the remaining 32 locations are identical, and the new project adds none. *(History: 47 →
46 on 2026-09-28, when `ENC-22` deleted `SleepService.SetDisplayPowerAsync` and its one `IDE0011`;
the Windows figure was first measured, as 47, on 2026-09-06 while shipping `OPS-2`; the Linux figure
twice on 2026-09-28, SDK 10.0.401 and 10.0.112, `main` at `d1674e4d`. Notes citing **53** are older
still.)* The number matters because the gate is *equality with the baseline*, not an absolute: a
Builder holding the wrong figure for its host either waves through new warnings or chases ones that
were never there.

⛔ **AND YOU MUST BUILD `--no-incremental` TO MEASURE IT. An incremental Release build reports
`0 Warning(s)`.** Measured 2026-09-09 while shipping `UI-8`: the incremental run said zero, and
`--no-incremental` restored the true **47/0**. MSBuild does not re-emit warnings for projects it did
not rebuild, so an unchanged project contributes nothing to the count.

⚠ **This is worse than an ordinary wrong number, because zero looks like success.** The gate is
*equality with the baseline*, so a Builder seeing `0 Warning(s)` does not think "my instrument is
cold" — it thinks the baseline improved, and every real warning after that is invisible against a
floor of zero. **A clean-looking gate is exactly what a broken one looks like here.**

```bash
dotnet build RadioConsole.sln -c Release --no-incremental > /tmp/build.log 2>&1; echo "exit=$?"
grep -E "^\s+[0-9]+ Warning\(s\)" /tmp/build.log   # the per-project summary lines
```

### ⚠ Two agents must never share one working tree — it put a red commit on `main` on 2026-09-08

**Measured, not hypothetical.** A Builder was mid-cycle on `UI-7` with a *deliberately red* lint commit
staged between two of its own commits, when a second session ran `git checkout -b` in the same
checkout. The red commit landed on the other session's branch and reached `main` through that branch's
squash merge. **`main` was red until the Builder's own PR closed it**, and nobody noticed at the time
because each session's own gates were green — they were gating different trees.

`git checkout` is **global to the checkout, not to the agent.** A branch switch by any participant
silently re-points every other participant's working files, mid-edit. It has cost three collisions in
one day: this one, a Builder halted when a coordinator's commit landed on its branch, and a Planner
whose anchors moved three times while it measured them.

**The rules that follow:**

- **One agent commits at a time.** Reading, grepping, editing and running tests concurrently are all
  fine. **It is branch switching and committing that must be serialized.** A Planner writing one new
  file alongside a Builder is safe; two agents that both `git checkout` are not.
- **Tell every dispatched agent what else is live in the tree**, and forbid `git add -A` / `git add .`
  / `git commit -a` so a stray file cannot ride along on someone else's PR.
- **If you need real parallelism, use a git worktree** — but ⚠ **it must sit OUTSIDE the repository
  directory.** `.claude/worktrees/` is *inside* it, so any tree-scanning test (the seam lint, the
  `NoRawMiniAudioEngineConstruction` scan) resolves to the wrong root and silently scans a copy.
- ⚠ **A verification run proves the tree it ran in.** After any concurrent-session incident, re-check
  `main` from a *fresh* checkout rather than the working tree you happen to be holding — that is how
  the 2026-09-08 red state was confirmed cleared.
- ⛔ **A quiet `git status` is NOT "the agent has finished", and neither is a completion
  notification.** This rule was violated a **fourth** time on 2026-09-08 — while it was being written
  — by exactly this reasoning: the coordinator saw a clean-looking tree, took a `completed`
  notification at face value, and branched. **The agent's own report had ended *"PR #623 is open.
  Waiting on CI before I close out the cycle."*** It said in words that it was not done, and the
  status field was believed over the sentence.
  **The signal is the agent's stated intent, not the tree's appearance and not the notification's
  status field.** An agent stops and resumes for many reasons — waiting on CI, waiting on a review,
  waiting on a subagent. **If its last report names something it is still waiting for, it is not
  finished.** When in doubt, ask it; a one-line message costs nothing next to yanking the branch out
  from under a Builder mid-push.
  ⭐ The Builder's own handling of the collision is the model: on finding the tree switched under it,
  it **deliberately did not switch it back**, on the grounds that doing so *"would yank the tree out
  from under the other session, which is the same mistake in reverse."*

### ⛔ Commit before any destructive revert — especially between mutation runs

The symmetrical twin of the rule above, and it cost real work on the same day. A Builder running
mutation tests reverted a mutation with `git checkout -- <source file>` — **but had not yet committed
the fix and the comment rewrite it had just written**, so both were discarded. It recovered fully and
nothing reached the remote badly, but only because it noticed.

⚠ **The interesting part is why it happened.** The same technique had been safe in an earlier mutation
round *because the work was committed first*. It was reused without re-establishing that precondition.

**The rule: `git checkout -- <path>`, `git restore`, `git reset --hard` and `git stash drop` are all
unrecoverable for uncommitted work. Commit — or at minimum `git stash` — before reaching for any of
them.** During mutation testing specifically, **commit the real change first, then mutate, then
revert**; the revert is only safe when the thing you would lose is already in an object.

⭐ **Both of that day's tree failures reduce to one sentence, and it is worth carrying beyond git:
state that *looks* settled isn't.** A quiet `git status`, a `completed` notification, a green gate, a
technique that worked last time — each is a *proxy* for the fact you want, and each was believed in
place of checking it.

## Solution Structure

```
RadioConsole.sln
├── src/Radio.Core              # Domain interfaces, models, events (no dependencies)
├── src/Radio.Infrastructure    # BT, the concrete sources, the local output, services, DI wiring
│   ├── Audio/SoundFlow/        # SDRSoundGenerator only (the engine moved out, ARCH-5b)
│   ├── Audio/Sources/          # Primary (SDR radio, BT, File, Vinyl, USB) + Event (TTS, AudioFile); bases moved out
│   ├── Audio/Outputs/          # LocalAudioOutput, CastDeviceCacheRepository (Cast moved out, ARCH-3c)
│   ├── Audio/Fingerprinting/   # SoundFlowAudioTap, FingerprintDbContext (12-table SQLite)
│   ├── Platform/Bluetooth/     # Linux (BlueZ D-Bus); the Windows implementation is Radio.Bluetooth.Windows
│   └── Configuration/          # DeviceOptionsResolver, PreferencesPersistence (Radio-specific)
├── src/Radio.Configuration     # Standalone NuGet: JSON/SQLite stores, secrets, backup, bridge
├── src/Radio.Fingerprinting    # Standalone NuGet: SongRec, MusicBrainz, background ID, repos, and its own models/contracts (no Radio.Core, ARCH-4)
├── src/Radio.Metrics           # Standalone NuGet: time-series metrics collection + SQLite storage
├── src/Radio.AudioAnalysis     # Standalone NuGet: waveform comparison, THD, silence detection
├── src/RTLSDRCore              # Standalone NuGet: RTL-SDR software-defined radio library
├── src/Radio.Bluetooth.Windows # Windows BT (WinRT, WASAPI loopback); Windows TFM only, ARCH-2
├── src/Radio.Audio.Dsp         # Visualization DSP: FFT spectrum, display bands, levels, waveform (ARCH-3a)
├── src/Radio.Weather           # NWS weather client + AddRadioWeather (ARCH-3a)
├── src/Radio.Display           # Kiosk panel power over Mutter, ENC-22/23 (ARCH-3a)
├── src/Radio.Input             # Rotary encoders (HID), action router, SOURCE/PRESETS selectors (ARCH-3b)
├── src/Radio.Audio.Cast        # Google Cast (HttpMp3 + DirectChannel), HTTP MP3 stream, LAME (ARCH-3c)
├── src/Radio.Audio.SoundFlow   # Audio engine: mixer, device manager, playback service, generators, tap, source bases (ARCH-5b)
├── src/Radio.API               # REST controllers, SignalR hubs, middleware
├── src/Radio.Web               # Blazor Server UI (Radzen.Blazor)
├── tests/                      # 17 xUnit test projects (5,907 tests at v1.0.0, incl. Playwright E2E)
│   ├── Radio.Metrics.Tests         # Metrics package tests
│   ├── Radio.Configuration.Tests   # Configuration package tests
│   ├── Radio.Fingerprinting.Tests  # Fingerprinting package tests
│   ├── RTLSDRCore.Tests            # RTL-SDR package tests
│   ├── Radio.AudioAnalysis.Tests   # Audio analysis package tests
│   ├── Radio.Core.Tests            # Core domain tests
│   ├── Radio.Infrastructure.Tests  # Infrastructure integration tests (the concrete sources, services, BT)
│   ├── Radio.Audio.Dsp.Tests       # Visualization DSP tests (split from Infrastructure.Tests, ARCH-3a)
│   ├── Radio.Weather.Tests         # Weather tests (split from Infrastructure.Tests, ARCH-3a)
│   ├── Radio.Display.Tests         # Panel power tests (split from Infrastructure.Tests, ARCH-3a)
│   ├── Radio.Input.Tests           # Encoder + selector tests (split from Infrastructure.Tests, ARCH-3b)
│   ├── Radio.Audio.Cast.Tests      # Cast output tests (split from Infrastructure.Tests, ARCH-3c)
│   ├── Radio.Audio.SoundFlow.Tests # Audio engine tests (split from Infrastructure.Tests, ARCH-6)
│   ├── Radio.API.Tests             # API controller tests
│   ├── Radio.Web.Tests             # Web UI component tests
│   ├── Radio.Web.E2ETests          # Playwright end-to-end tests (needs browsers + a running app)
│   └── Radio.IntegrationTests      # Cross-cutting integration tests
├── tools/                      # AudioUAT, ConfigurationManager CLIs
├── deploy/                     # Linux deployment scripts, systemd services, kiosk
├── docs/                       # Current docs (index: docs/README.md), decisions, live work queue
└── archive/                    # Historical plans, handoffs, UAT records (not maintained)
```

## Architecture

**Layered Architecture:**
- **Core** - Pure domain (interfaces: IAudioEngine, IAudioSource, IConfigurationStore, IBluetoothService, etc.)
- **Extracted Libraries** - Standalone NuGet packages: Configuration, Fingerprinting, Metrics, AudioAnalysis, RTLSDRCore
- **Infrastructure** - the concrete sources (SDR radio/File/BT/TTS), the local output, the audio services, Bluetooth (Linux BlueZ), DI wiring. `net10.0` only
- **Radio.Audio.SoundFlow** - the audio engine: the SoundFlow wrapper (`SoundFlowAudioEngine`, device manager, master mixer, `SoundFlowPlaybackService`), `BufferedSoundGenerator` and the modifiers, `TappedOutputStream`, `SerializedMiniAudioEngine` and its native-device gate, and the source base classes (`Sources/`: `AudioSourceBase`, `PrimaryAudioSourceBase`, `USBAudioSourceBase`, `EventAudioSourceBase`, `SourceMetadataPrecedence`). References Core, Configuration, Metrics and Fingerprinting only; its Cast tear-down reaches `DisconnectAsync` through `IDisconnectableAudioOutput` (Core). `SDRSoundGenerator` stayed in Infrastructure. Registered by Infrastructure's `AddSoundFlowAudio`, unchanged; it exports no `Add*`. `InternalsVisibleTo` Infrastructure, `Radio.Bluetooth.Windows`, `Radio.Audio.SoundFlow.Tests` (the engine's own tests, moved out of Infrastructure.Tests by `ARCH-6`; no Infrastructure reference) and Infrastructure.Tests (the concrete sources' and `AudioManager`'s tests still use engine internals). Logger categories `Radio.Audio.SoundFlow.*`, with the Information carve-out that was `Radio.Infrastructure.Audio.SoundFlow`'s (`ARCH-5b`)
- **Radio.Input** - rotary encoders (HID), the action router and the SOURCE/PRESETS selectors. References Core and Configuration only; reaches band switching through `IRadioBandSwitch` (Core), which Infrastructure implements. Registered by `AddRotaryEncoders`, which Infrastructure's `AddSoundFlowAudio` calls (`ARCH-3b`)
- **Radio.Audio.Cast** - the Cast outputs: `GoogleCastOutput` (HttpMp3 on the Default Media Receiver, DirectChannel, AUD-112's per-device fallback), `HttpStreamOutput` (the LAME MP3 stream), DirectChannel streaming, per-device volume memory. References Core, Configuration and Metrics only. Its former Infrastructure edges are contracts: `ICastDeviceCache` (Cast; `CastDeviceCacheRepository` in Infrastructure implements it), `IOutputTapDiagnosticsSource`/`IOutputTapReaderDiagnostics` and `AudioOutputBase` (Core). Registered by Infrastructure's `AddAudioOutputs`, unchanged. Logger categories `Radio.Audio.Cast.*`, held at Warning in `appsettings.json` like the `Radio.Infrastructure.Audio` they came from (`ARCH-3c`)
- **Radio.Bluetooth.Windows** - the Windows (WinRT/WASAPI) Bluetooth implementation; the one `src/` project whose code needs a Windows TFM. Radio.API references it on its Windows TFM only (`ARCH-2`)
- **API** - REST endpoints under `/api/*`, SignalR hubs at `/hubs/visualization` and `/hubs/audio`
- **Web** - Blazor Server UI, 12 pages, shared components, SignalR client

**Key Patterns:**
- Constructor-based dependency injection
- Dual config stores (SQLite/JSON) switchable via appsettings.json
- Encrypted secrets with tag substitution: `${secret:identifier}`
- Audio ducking with priority system (1-10 scale)
- Platform Bluetooth chosen at run time: Linux registers `LinuxBluetoothService`; elsewhere `BluetoothServiceFactory` takes the `IPlatformBluetoothServiceFactory` the host registered (Radio.API: `AddWindowsBluetooth()` under `#if WINDOWS`), else a null service. Radio.API, Radio.Web and four test projects still pick `net10.0-windows10.0.19041.0` when built on Windows
- Extracted libraries packable as NuGet (`pack-local.ps1`)

**Audio Pipeline:**
```
Sources (SDR radio/File/BT/TTS) → Master Mixer → Modifiers (Balance, FingerprintTap, Viz)
                                                ↓
                                     Playback Device (local speakers)
                                     TappedOutputStream → HTTP Stream → Google Cast
                                     TappedOutputStream → Visualization (FFT/Levels/Waveform)
```

## API Endpoints

- `/api/audio` - Volume, mute, playback state, now playing
- `/api/sources` - Switch audio sources, TTS engines/voices
- `/api/devices` - Enumerate input/output devices, Cast discovery/connection
- `/api/radio` - Tuner controls, presets, band selection
- `/api/bluetooth` - BT pairing, discovery, AVRCP controls
- `/api/queue` - Queue management, reordering
- `/api/files` - File browsing, playback
- `/api/playhistory` - Play history with search
- `/api/configuration` - Config CRUD, import/export
- `/stream/audio` - Raw PCM audio stream (16-bit, stereo, 48kHz)
- `/stream/audio/mp3` - MP3 stream (for Google Cast)

## Deployment

### Reaching the box

**Use `mmack@radio` for SSH from WSL. Do NOT use the bare IP.**

```bash
ssh mmack@radio
```

`radio` resolves fine from WSL and is the working form (verified 2026-08-10) — `radio` →
`radio.lan` → `192.168.86.50`. The bare IP **fails** — `mmack@192.168.86.50` gives
`Permission denied (publickey,password)`. The login user is **`mmack`**, not `radio`.

*Why*, so this stops getting rediscovered: `~/.ssh/config` has a `Host radio radio.local` block
that supplies `IdentityFile ~/.ssh/id_ed25519_radio` together with `IdentitiesOnly yes`.
Connecting by IP does not match that block, so the correct key is never offered and
`IdentitiesOnly` suppresses every other key — hence the instant rejection. It is the *SSH
identity* that is hostname-bound, not DNS. The IP (`192.168.86.50`) is still accurate as
*reference* information (`curl`, browser, and `ssh -i ~/.ssh/id_ed25519_radio
mmack@192.168.86.50` all work), it just must not be the default form for SSH.

> An earlier revision of this note claimed the opposite — that `radio`/`piradio` do not resolve
> from WSL and the IP must be used. That was wrong and cost several sessions time. Six
> independent checks confirm `mmack@radio` works.

The in-app service URLs (`http://radio:5004`, etc.) resolve *on* the box and should not be changed.

### What the box actually is

**An Intel N100, `x86_64`, running Ubuntu + GNOME 46 on Wayland** (GDM3 with auto-login; `loginctl`
session 1, seat0). Not a Raspberry Pi — the project *targets* Pi/ARM64 as well, but the deployed
appliance is x64, and several traps below follow from that.

✅ **Fixed by `OPS-1` (2026-09-01).** `Deploy-ToLinux.ps1` now defaults to `-Runtime linux-x64` and
`-TargetHost radio`, so the documented invocation targets this box correctly and no longer needs the
flags spelled out. **`Deploy-ToPi.ps1` now passes `-TargetHost piradio` explicitly** — it always passed
`-Runtime linux-arm64` but never a host, so flipping the shared default without fixing the wrapper
would have started shipping ARM64 binaries to this x64 box, which is worse than the bug it replaced.
*Previously:* the default was `linux-arm64` against an x86_64 appliance, so the literal documented
invocation shipped ARM binaries here.

⚠ **The box is resource-constrained, and WiFi is its only route off the LAN.** Heavy `journalctl`
reads correlate with audio distortion — always bound queries (`--since '-30min'`) and never tail.
**`wlp0s20f3` (`192.168.86.50/24`) is the sole management link**; do not restart anything that could
drop it while nobody is physically present.

⚠ **`enp1s0` is NOT unavailable — an earlier revision of this file said so and it was wrong.** Since
2026-09-06 it carries a **point-to-point link to the Grandstream HT801 ATA**, which is what makes the
rotary phone work. Link is up at 100 Mb/s full duplex; no crossover cable is needed or wanted.

The addressing is deliberately unusual, so do not "tidy" it:

| | |
|---|---|
| HT801 | `192.168.86.240` static, configured on the device itself |
| `enp1s0` | `192.168.86.50/32` + host route `192.168.86.240/32 dev enp1s0` |
| Persistence | NetworkManager profile **`ht801-direct`**, `autoconnect yes` |

**`192.168.86.50` is intentionally on TWO interfaces.** The `/32` host route beats WiFi's `/24` by
longest-prefix match, which is the only reason traffic to the HT801 takes the cable. This is safe
**only because that cable is a dead end with one device on it** — ARP replies on `enp1s0` cannot
reach the house LAN. ⚠ **If anything else is ever plugged into `enp1s0`, you get address conflicts
on the LAN.** The profile also sets `ipv4.never-default yes` (so the cable never steals the default
route from WiFi) and `ipv4.dad-timeout 0` (duplicate-address detection would otherwise refuse to
activate a deliberately duplicated address).

**The HT801's NET LED flashes permanently and that is expected, not a fault.** Its configured
gateway is `192.168.86.1`, which does not exist on a point-to-point cable, so it ARPs and gets
nothing. Dial tone, inbound and outbound calls all verified working 2026-09-06 regardless — the
device only needs to reach the box. Pointing its gateway at `192.168.86.50` would make the LED go
solid; it was left alone rather than change a working configuration.

### Services

- `radio-api.service` — Radio.API on port 5000 (audio engine, BT, all hardware)
- `radio-web.service` — Radio.Web on port 5002 (Blazor UI, depends on API)
- Shared: `/opt/radio-console/{api,web,data,logs}`

**`radio-kiosk.service` is a *transient user* unit — there is no unit file to find.** It is created
on the fly by `systemd-run --user --collect --unit=radio-kiosk` inside
`/usr/local/bin/radio-kiosk-launch`, so it lives only while the kiosk Chrome does. Query it with
`systemctl --user status radio-kiosk` (note `--user`; `sudo systemctl status radio-kiosk` will
report it does not exist, which is correct and not a fault). Starting it that way is the point:
the transient unit is created by the *graphical session's own* service manager and therefore
inherits that session's `WAYLAND_DISPLAY` / `DBUS_SESSION_BUS_ADDRESS` / `XDG_RUNTIME_DIR`, which
a detached SSH shell does not have.

**The kiosk command line has exactly one definition:** `deploy/debian-x64/kiosk/bin/radio-kiosk-launch`,
installed to `/usr/local/bin/` by `deploy/debian-x64/kiosk/setup-kiosk.sh`. The autostart entry and
`Deploy-ToLinux.ps1` both call it. Change flags there and nowhere else — three callers carrying
three different flag sets is how the box drifted in the first place. The `~/Desktop` entries and
the helper scripts also come from that directory: **do not hand-edit `~/Desktop`**, re-run
`setup-kiosk.sh` from a checkout instead. Since 2026-08-18 that directory is also the source of
truth for the desktop icon assets, the dialogs' GTK touch override, and four helper scripts —
`radio-kiosk-launch`, `radio-kiosk-exit`, `radio-console-open` (the Radio Console icon: probe,
start what is down, then open the kiosk) and `radio-shutdown-confirm`.

### ⚠ Kiosk Chrome must pass `--password-store=basic`

GDM auto-login never unlocks the login keyring. Without this flag Chrome asks gnome-keyring for it and
gnome-shell raises a modal **"Authentication required"** dialog that **grabs input and covers the
panel**. On 2026-08-02 this blocked the kiosk for ~33 hours, and the failure was worse than a dialog on
top of the UI — Chrome never reached navigation at all (0 connections to `:5002`, 0 renderers) while
`radio-web` returned 200 the whole time. Every launch path carries the flag; keep it that way. Since
2026-08-18 the boot path and the deploy relaunch both get it from the single definition in
`radio-kiosk-launch`, so there is one place to keep right rather than three.

**Do not apply the same flag to a browser whose profile already holds `v11` cookies.** `v11` cookies are
encrypted with the keyring-derived key, and `basic` makes that key unobtainable, so Chrome **discards
them** — measured live at 45 `v11` → 16 `v10`, destroying the Google Voice session. It is only safe on a
profile that was `basic` from first run, or paired with a planned re-login.

The kiosk is now the worked example of the safe case. Since 2026-08-18 it runs on its own
`--user-data-dir=~/.config/radio-kiosk-chrome`, created `basic` from first run and only ever
pointed at `localhost:5002` — it holds no Google session to lose. The **Google Voice bridge**
Chrome (`~/.config/gv-bridge-chrome`) is the profile the warning above is about: it holds the only
authenticated Google session on the box. Never point `--password-store=basic` at it, and never
widen a kill to `pkill -f chrome` — `radio-kiosk-exit` matches on the kiosk profile path precisely
so the bridge survives.

**The real fix is PAM auto-unlock or an empty-password login keyring** (needs physical access) — that
resolves every browser at once and costs no session. Full write-up:
`archive/uat/2026-08-03-osk-wayland-viability/REPORT.md`.

### Remote UI driving: CDP is back, AT-SPI works, screen capture is not

**Kiosk CDP on `:9223` works again as of 2026-08-18.** Chrome ≥136 silently ignores
`--remote-debugging-port` on the *default* user-data-dir, and this box runs Chrome 151 — so the flag
was inert for as long as the kiosk shared that profile. The kiosk now launches with
`--user-data-dir=~/.config/radio-kiosk-chrome`, which is the documented fix, and
`curl -sf http://localhost:9223/json/version` returns the browser version JSON. The Google Voice
bridge keeps its own CDP on **`:9224`**; the two ports are deliberately distinct, and driving the
bridge is RotaryPhone's business, not this repo's.

**`radio-refresh-browser` is still broken, and the dedicated profile does not fix it.** It fails for
a different reason: it drives `xdotool`, which is X11-only and cannot see a native Wayland window.
Nothing calls it — the deploy stops and relaunches the kiosk itself. Re-implementing it over the
restored CDP would work, but nothing has done that yet.

For screen capture, Shell's screenshot API and `GetWindows` are `AccessDenied` on GNOME 46, and
`gnome-screenshot`/`grim`/`scrot` are absent. The working route is
`org.gnome.Mutter.ScreenCast` → `RecordMonitor` → PipeWire → `gst-launch-1.0 pipewiresrc`. **Mutter only
emits buffers on damage**, so a static screen starves the stream — force damage, and validate the
instrument before trusting a "nothing changed" result.

**But a screenshot is often not what you needed. AT-SPI works here, and it answers most UI questions
directly** (established 2026-08-18 while verifying `KIOSK-2`). `python3-gi` + `Atspi` are installed,
and the accessibility bus exposes, for any GTK app and for Chrome:

- the **widget tree** — roles, names, and nesting;
- the **rendered text** of every label, which is how dialog copy gets checked without seeing it;
- **screen extents in pixels**, which is how the kiosk dialogs' 58 px buttons were measured;
- a working **`click` action**, so buttons can actually be pressed — that is how `Try again` /
  `Open anyway` / `Cancel` were exercised end to end;
- window **states**, including `ACTIVE`, which is a usable proxy for stacking: a dialog mapping over
  the fullscreen kiosk takes `ACTIVE` off it.

Chrome exposes its tree because the kiosk flag set includes `--force-renderer-accessibility`. Prefer
this over the ScreenCast route whenever the question is *"what does it say / how big is it / does the
button work"* rather than *"what does it look like"*. It needs the graphical session's environment —
`eval "$(systemctl --user show-environment | grep -E 'WAYLAND_DISPLAY|XDG_RUNTIME_DIR|DBUS_SESSION_BUS_ADDRESS' | sed 's/^/export /')"`.

**`--window-position` is a no-op under Wayland.** Windows described elsewhere as "off-screen" are not;
what makes one visible is stacking order, i.e. whichever browser restarted most recently.

**⚠ Since `LOG-11` (2026-09-02), `journalctl -u radio-api` only carries WARNING and above. ⚠ This is
true of `radio-api` ONLY — read the `radio-web` note below before concluding an `Information` line is
safe from the journal.** The API's console sink is level-restricted, and under systemd the console *is*
the journal — so its `Information` lines no longer appear there. They go to the file sink instead (except
the namespaces `LOG-2` holds at Warning — see below). This
changes how the box gets triaged: a startup sequence you expect to see in `journalctl -u radio-api` will
look like it never happened.

⚠ **`radio-web` did NOT get the same treatment, and the asymmetry is documented nowhere else.**
`src/Radio.Web/appsettings.json`'s `Serilog` block sets `MinimumLevel.Default: "Information"`, and its
Console sink carries **no `restrictedToMinimumLevel`** — that string appears nowhere in the file. So
**every `Information` line in `Radio.Web` is a journald line**, on a box where log volume correlates with
audible audio distortion. Measured 2026-09-05 while planning `PHN-5`, the row that found it:
`src/Radio.Web/Services/Hub/PhoneHubService.cs:82` logs
`LogInformation("Incoming call from {PhoneNumber}", …)`, so a raw phone number reaches
`journalctl -u radio-web` on every incoming call, on a stock box. **Treat any `Information` line you add
to `Radio.Web` as public and persistent until that sink is restricted.** `radio-web.service` also sets no
`SyslogLevelPrefix`/`SyslogLevel` (unlike `radio-api.service`, which sets both and pairs them with
`SystemdConsoleFormatter`), so **every `radio-web` journal line is priority `info` whatever its Serilog
level** — `journalctl -p warning -u radio-web` returns **none of `radio-web`'s own lines**. It is not
necessarily empty: `-u <unit>` also matches systemd's own messages *about* the unit (`Main process
exited…`, `Failed with result 'exit-code'`), which PID 1 emits at warning/err, so on a box that has had a
crash you will see those and nothing from the app. Grep for a substring instead.

```bash
# Warnings and errors — journald
ssh mmack@radio "journalctl -u radio-api --since '-30min' --no-pager | tail -50"

# Information detail — the file sink (minus LOG-2's Warning-held namespaces unless raised; see below)
ssh mmack@radio 'F=$(ls -t /opt/radio-console/logs/radio-*.txt | head -1); tail -100 $F'
```

The split is deliberate: every line used to be stored twice, once in the journal and once in the file, on
a box where log volume correlates with audible audio distortion.

**Log levels on `radio-api` can be changed at runtime, without a restart (`LOG-5`, 2026-09-28).** Every
level configuration names — `Serilog:MinimumLevel:Default` and each `Override` key — is backed by a
switch. Only configured sources are switchable: to make a namespace independently switchable, give it an
override line. A more specific override shadows its prefix (raising `Radio` does not raise
`Radio.Infrastructure.Audio` if that has its own line). **Changes are not persisted** — a restart
restores configuration, deliberately. The console sink stays Warning-only regardless, so lowering a
switch never widens journald; the extra lines go to the file sink. Levels above Warning are refused
(unless configured) — the endpoint is unauthenticated, and Fatal would blind triage until a restart.
⚠ Lowering `Default` below Warning lets request logging write full request paths (which can carry phone
numbers, `PHN-5`) to the file sink. The DevTray's *Verbose logs* card lowers every `Radio*` switch to
Debug — never `Default` — and resets them.

⚠ **Since `LOG-2` (2026-09-28), `Radio.Infrastructure.Audio` and `Radio.Infrastructure.Platform.Bluetooth`
are held at Warning** in the shipped `src/Radio.API/appsettings.json`, so most of their Information lines
are in **neither** the journal **nor** the file sink by default — including the SDR and BT
`🔄 Clock drift compensation` lines, `BluetoothAudioSource`'s state lines and the `🔬 PipeWire OnProcess`
heartbeat. Two carve-outs stay at Information: `...Audio.Services` (source switching, announcements) and
the engine and device selection, which is **`Radio.Audio.SoundFlow` since `ARCH-5b`** (it was
`Radio.Infrastructure.Audio.SoundFlow`; the switch was renamed with the code, same level). **Raising `Radio`
does not raise these namespaces** (a more specific override shadows it) — `PUT` each one, or use the DevTray
*Verbose logs* card. The source base classes moved with the engine but log through the derived sources'
loggers, and `BufferedSoundGenerator` through its owner's, so the drift and state lines kept their categories.
⚠ **Since `ARCH-3c` the Cast outputs log as `Radio.Audio.Cast.*`** (they were
`Radio.Infrastructure.Audio.Outputs.*`), **with their own Warning override**: same default level, but raising
`Radio.Infrastructure.Audio` no longer raises Cast's lines. `PUT` `Radio.Audio.Cast` too (the DevTray card
lowers every `Radio*` switch, so it already does).
**They are switched off, not deleted:** `scripts/research/bt_drift_analyze.py` / `bt_stall_detect.py`
read the **file sink** (they could not parse it before `LOG-2`; journald has had no Information since
`LOG-11`) and `bt_stall_detect.py` needs **both** namespaces raised. Since `LOG-12` the compensation line
is a 5-minute tally at Information (5 s at Debug), RDS station-name changes after the first per tune are
Debug, and RDS sync loss is Debug with a 5-minute Information tally — raise `RTLSDRCore` to Debug to see
the per-event lines. (Deliberately not in
`deploy/*/appsettings.Production.json`: that overlay is seed-only — `Deploy-ToLinux.ps1` leaves an
installed copy alone — so a change there never reaches the box.)

```bash
curl -s http://radio:5000/api/system/logging/levels                       # every switch, current + configured
curl -s -X PUT http://radio:5000/api/system/logging/levels/Radio.Infrastructure.Audio \
  -H 'Content-Type: application/json' -d '{"level":"Information"}'        # one switch
curl -s -X POST http://radio:5000/api/system/logging/levels/reset          # back to configuration
```

**Verifying a deploy actually landed.** ✅ **Closed by `OPS-1` (2026-09-01) — both services are now
verified by SHA.** `Radio.Web` serves `/api/health/version` on **port 5002**, the twin of the API's on
5000, and `Deploy-ToLinux.ps1` polls both and `exit 1`s on a mismatch. The SHA parsing behind both is
one implementation, `Radio.Core.Utilities.AssemblyBuildInfo` — two copies would be two chances for the
services to derive a version differently and quietly pass a check that should fail.
⚠ **Since `OPS-13` (2026-09-28) the deploy reads both endpoints ON THE BOX over ssh
(`curl http://localhost:<port>/...`), not from the dev host.** The old `Invoke-RestMethod` against
`http://radio:5000` depended on the dev host's OS resolver knowing `radio`, which the Linux dev box does
not (its `~/.ssh/config` pins the IP for ssh only). Measured 2026-09-28: a deploy that had succeeded
failed its own check ten times on a name lookup, exited 1 **before the kiosk relaunch**, and left the
panel dark. **`./deploy/Deploy-ToLinux.ps1 -VerifyOnly`** now runs that same box-side check on its own —
no build, no stop, no sync — and is the four-second gate to run before a human UATs anything.

```bash
curl -s http://radio:5000/api/health/version   # API  — gitSha, assemblyName "Radio.API"
curl -s http://radio:5002/api/health/version   # Web  — gitSha, assemblyName "Radio.Web"
```


### ⛔ Read the deployed SHA BEFORE a human runs UAT — merged is not deployed

**Measured 2026-09-10: an owner ran a four-part cabinet UAT on `PHN-10` against a box that did not
have the fix.** It was merged to `main`; the coordinator had offered to deploy, asked *"say when"*,
and never closed the loop. Four checks, run by a person, against a binary that did not contain the
thing under test.

**The check that catches it takes four seconds and must run before the human sits down, not after:**

```bash
curl -s http://radio:5000/api/health/version | grep -o '"gitShaShort":"[^"]*"'
git log --oneline -1 origin/main       # the two must match, or the UAT tests nothing
```

⚠ **`main` is what we read; the box is what runs, and nothing in the workflow makes the difference
loud.** The same failure occurred in the RotaryPhone repo within hours of this one, unprompted and
independently — an alarm that merged the previous day and was never installed. **Treat the
merge→deploy gap as structurally invisible rather than as a thing you will remember.**

⭐ **AND IF YOU DISCOVER IT AFTERWARDS, READ THE RESULTS BEFORE DISCARDING THEM.** That sitting
produced better evidence than a correct one would have: two of the plan's five predicted-broken paths
**passed on the unfixed build**, falsifying the blast-radius claim the row's P0 tier rested on. Had
the deploy happened on time, those passes would have read as *"the fix works"* and the overstated
claim would have entered the record as verified.

**A pre-fix baseline is only ever produced by a mistake** — nobody schedules a measurement of the
thing they are about to change — **so the only way to get one is to notice you have been handed it,
at the moment you are most motivated to throw the evidence away and move on.**

**An unmatched path under `/api/` on either service returns 404, and since `UI-11` `Radio.Web` says so
in JSON.** ⚠ **`Radio.Web` has no SPA fallback and never had one** — it is a Blazor Web App, so
`MapRazorComponents` registers one endpoint per `@page` route and **no catch-all**, and a mistyped API
path has therefore always 404'd rather than returning an app shell. There is no `index.html` in the
project, and `git log -S "MapFallback" --all -- src/` returned **nothing at all** until `UI-11`'s own
commit — so the single hit it returns today is the terminal 404 described here, not a fallback.
**The `200`-with-`index.html` symptom
that `UI-11` was filed against came from RotaryPhone's service on `:5004`, not from ours** — the row
survived only because our 404 was *bodyless*: zero bytes and no `Content-Type` at all, which is what
cost the other repo a probe on a box where both services expose `/api/*`. `Radio.API` returns a bare
404 and was already locked (`ApiTests.cs:32-43`). ⚠ **The body is a compile-time constant and echoes
nothing from the request** — no path, no query, no route values, no trace id — and the handler logs
nothing at any level, because the paths people mistype here carry phone numbers and `Radio.Web`'s
Console sink is unrestricted (see the `radio-web` note above, and `PHN-5`).

⛔ **Do not add `UseStatusCodePagesWithReExecute("/not-found")`.** It is what the .NET 10 Blazor Web App
template ships and what current Microsoft docs steer you to, and it would give every `/api/*` 404 a
**body it did not write** — most of `UI-11`'s originally-reported bug arriving through the front door.
⭐ **Both halves of that were measured during `UI-11`, not argued:** with `UseStatusCodePages()` added
*and* the terminal `/api/` rule removed, an unmatched `/api/*` path came back
`404 Content-Type: text/plain` with the body `Status Code: 404; Not Found` — a body injected by
middleware into a response the API contract owns (point it at a Razor page and that becomes
`text/html`). With the terminal rule **in place**, the same middleware left the response alone and it
stayed `application/problem+json`, suite 24/24 green. **Status-code pages only fire on responses that
have no body and no content type**, so giving `/api/*` a body of its own is what forecloses this —
that protection is the reason the body exists, not a nice-to-have.

```bash
curl -sS -o /dev/null -w '%{http_code} %{content_type}\n' http://radio:5002/api/nope   # 404 application/problem+json
curl -sS -o /dev/null -w '%{http_code} %{content_type}\n' http://radio:5000/api/nope   # 404
curl -sS -o /dev/null -w '%{http_code} %{content_type}\n' http://radio:5002/phone      # 200 text/html
```

*Previously:* `radio-web` was checked only with `systemctl is-active`, which is exactly as true of a
stale binary as a fresh one, and the interim gate was grepping the deployed binary for a branch-only
symbol (`grep -ac <symbol> /opt/radio-console/web/Radio.Web`). That workaround is no longer needed.

**That SHA guarantee covered the binaries and, until `OPS-5` (2026-09-02), nothing else.** It reports
which assembly is running, which is a true statement that says nothing about the bytes a browser is
painting. `Radio.Web` sent `ETag` and `Last-Modified` on every static asset but **no `Cache-Control`
at all**, so browsers applied heuristic freshness and reused `css/`, `js/`, fonts and the Radzen theme
without revalidating. A CSS-only change could land, pass the SHA check on both services, and still not
be on the panel — measured on 2026-09-02, when the kiosk painted a `design-system.css` that predated a
deploy earlier the same day. Restarting the browser is not itself a fix: Chrome's HTTP cache lives in
the profile directory and outlives the process. The deploy separately deletes that directory for the
kiosk profile (since 2026-08-18) — which is one profile on one box, does nothing for a laptop or tablet
on the LAN, and nothing at all under `-NoRestart`. It is still there; it is just no longer the thing
correctness depends on.
`OPS-5` set `Cache-Control: no-cache` on everything `UseStaticFiles` serves — revalidate before reuse,
which the existing `ETag` answers with a `304` and no body. **Deployed and displayed are now the same
thing**, and a styling change that looks like it "didn't work" is once again a reason to suspect the
CSS rather than the cache. `Radio.API` serves no static files, so it needed no equivalent.

```bash
curl -sI http://radio:5002/css/design-system.css | grep -i cache-control   # cache-control: no-cache
```

**The deploy now also verifies the kiosk itself, and it checks liveness rather than existence.**
After relaunching, `Deploy-ToLinux.ps1` polls for up to 20s and prints either
`Kiosk is live (N established connections to :5002)` in green, or
`WARNING: 0 established connections to :5002 - the kiosk did not reach the UI.` in red. The warning
means the **binaries landed and verified fine** — what failed is the browser coming back; the deploy
does not exit non-zero for it.
⚠ **The relaunch runs on every path that stopped the kiosk except one (`OPS-13`, 2026-09-28).** Step 2
stops the kiosk unconditionally; until `OPS-13` the relaunch lived only behind a *successful* SHA
verification, so any `exit 1` between them — including a verification that merely could not be *reached* —
left the panel dark. Now: verified → relaunch; endpoint unreachable → relaunch **and** exit 1; a service
not active → relaunch **and** exit 1; a SHA that was reached and **mismatched** → kiosk deliberately left
down, exit 1, because a panel showing the wrong binary is worse than a dark one. **A red exit code from
the deploy therefore no longer implies a dark panel, and a live panel no longer implies a verified deploy —
read the verdict line.** The transport is likewise decided and *proven* in step 1.5 before step 2 stops
anything (`OPS-12`): `-Transport rsync|scp|auto`, with `auto` = scp on Windows, rsync elsewhere when on PATH. Established connections are the check because process existence is
not: during the 2026-08-02 outage Chrome was running and `radio-web` returned 200 for ~33 hours
while the connection count was **0**. Recover with
`ssh mmack@radio '/usr/local/bin/radio-kiosk-launch'`, and diagnose with
`ssh mmack@radio 'systemctl --user status radio-kiosk.service'`.

**One-time cutover, already done on `radio` 2026-08-18 but needed on any box still running the
old kiosk.** `radio-kiosk-exit` matches the kiosk *by profile path*, so it deliberately does not
match a kiosk started the old way on the default profile — that Chrome must be stopped once by
hand (`kill` its PID; **never** `pkill -f chrome`, which takes the Google Voice bridge with it).
Until it is, a deploy will relaunch on the new profile and leave two kiosks stacked on screen.

**`Deploy-ToLinux.ps1` calls `/usr/local/bin/radio-kiosk-exit` and `/usr/local/bin/radio-kiosk-launch`,
which `setup-kiosk.sh` installs.** On a box that has never run that installer the deploy prints a
`WARNING: ... is missing` line and skips the kiosk stop/relaunch rather than falling back to a
broader `pkill` — a wider match would take the Google Voice bridge with it.

## Cross-Platform Requirements

Code must run on Raspberry Pi (Linux). Avoid:
- Windows-only APIs (WPF, WinForms, WinRT) anywhere but a project whose code needs a Windows TFM — today
  only `src/Radio.Bluetooth.Windows` (and `tools/Radio.Tools.BtSender`). Radio.API and Radio.Web also build
  the Windows TFM on a Windows host, but their code must stay cross-platform. There is no `WINDOWS_TARGET` symbol
  any more (`ARCH-2`); a Windows-TFM build of Radio.API sees the SDK's `WINDOWS` symbol
- Platform-specific paths without abstraction
- Libraries without Linux/ARM64 support

Use: System.Device.Gpio, SoundFlow (MiniAudio), cross-platform .NET APIs
Exception: WinRT BT APIs and NAudio WASAPI are Windows-only, in `src/Radio.Bluetooth.Windows`.

## Code Style

- 2-space indentation (EditorConfig enforced)
- File-scoped namespaces
- Nullable reference types enabled
- Warnings as errors in Release builds
- Comment internal logic, edge cases, protocol details
- Explicit type annotations preferred

## Test Timing — never race a wall clock against a wall clock

**A test must not depend on production code's own timer firing inside a `Task.Delay` the test
performs.** There is no rendezvous between those two clocks, so the assertion holds only while the
machine is fast enough — which is why this shape passes locally and fails on CI, where the runner is
`[self-hosted, linux, x64, appserver]` and shared.

**The rule:** if an assertion depends on the component under test having *observed* something,
synchronize on the observation, not on elapsed time. Count events; don't time them.

`BluetoothCaptureWatchdogTests` is the worked example (`TEST-4`). It set a value, slept 60 ms, and
assumed the watchdog's 20 ms poll loop had seen it. Under load one tick stretched past the entire
window, the value was never observed, and the test failed — **13/200 under CPU saturation**, and once
on `main` at `2a81f56`. The fix was **test-only**: the fake source now parks the watchdog on entry to
every poll until the test grants it, so polls are counted rather than timed and every assertion runs
while the component is frozen. That took the same 200 iterations at the same load to **200/200**. Read
that file's class-level `<remarks>` before writing a similar test.

**Prefer determinism over patience.** Raising a timeout or adding a sleep converts a flaky test into a
*slow* flaky test; the failure rate drops but never reaches zero, and the suite gets slower for it.
Where production code has no seam to drive it deterministically, the house idiom is an injectable
`TimeProvider` defaulting to `TimeProvider.System` (see `EncoderHudService`, and the note in
`AudioServiceExtensions.cs`) with `FakeTimeProvider` in the test. Note that advancing a fake clock is
only half the job when the callback is `async` — you still need a completion rendezvous before
asserting on what it wrote.

**Know which direction a timing dependency fails in.** It is dangerous only when starvation can flip
the assertion to *fail*. A bounded negative check that starvation can merely weaken — "no event
arrived within 200 ms" — is safe, and sometimes unavoidable. Say which one a test is, as
`DisabledByZeroThreshold_DoesNotRaise` does, rather than implying a determinism it does not have.

## The merge gate — CI is advisory, your local gates are the truth

**`main` branch protection is OFF. CI does not block a merge and is not supposed to.** The
merge-blocking truth is the Builder's own local gates: `dotnet build -c Release` at the **32-warning,
0-error** baseline on both Windows and Linux (Windows was 46 before `ARCH-2` — see *Build & Test Commands*), and `dotnet test` green apart from the known-failing set named above.

This is stated in five workflow files — `build.yml:13`, `audit-configuration.yml:13`,
`pages-docs.yml:11`, `todo-to-issues.yml:39`, and `llm-review.yml:20` — and **until 2026-09-09 it was
stated nowhere else.**

⚠ **That gap caused a false belief, which is why this section exists.** A Builder went looking for
merge policy in this file, found none, and concluded `CLAUDE.md` **permits an admin merge**. It does
not, and never did: the words `admin`, `--admin`, `bypass` and `branch protection` appeared **zero
times** in this file. The Builder was not being careless — **it read the only document it was pointed
at, and the policy was not in it.** A rule that lives only in comments on files nobody is told to read
is a rule that will be reinvented.

⛔ **There is no admin-merge provision to invoke, and none is needed** — protection is off, so an
ordinary merge already works. If you find yourself reaching for `--admin`, the question to ask is not
"am I allowed" but **"why do I think something is blocking me"**; the answer is usually that a gate is
genuinely red.

⭐ **A red or pending CI run is therefore not a reason to stop — and not a reason to merge, either.**
It is a second opinion on a build you have already gated locally. Read it, and if it disagrees with
your local result, **find out which one is lying before merging.** Waiting on CI is a legitimate
choice; treating a green CI as permission you did not otherwise have is not.

### ⚠ `git push` fails over HTTP/2 on this box — and its failure output ends `Everything up-to-date`

Measured 2026-09-09 while shipping `UI-14`, reproducibly: `git push` dies with `curl 16`
(an HTTP/2 framing error). The fix is one config, already set locally on this checkout:

```bash
git config --local http.version HTTP/1.1
```

⛔ **The trap is not the failure, it is the message.** The failed push's output **ends with
`Everything up-to-date`** — the single most reassuring line git emits. A Builder that reads the last
line and moves on will believe it pushed. It did not: `git ls-remote` showed **no branch at all** on
the remote.

**So verify a push by asking the remote, not by reading the push's own output:**

```bash
git ls-remote --heads origin <branch>     # the branch exists remotely, or it does not
git rev-parse HEAD origin/main            # two identical SHAs, or you have not pushed
git log origin/main..HEAD --oneline | wc -l   # 0 means synced
```

⭐ **Same family as the `dotnet test | tail` trap above**, and worth stating as one rule: **a command's
own summary line is not evidence that the command did what it says.** One reports the exit code of
`tail`; this one reports a reassuring string on the path where it failed. Both are instruments that
cannot see the state they claim to measure — which is also, separately, what `UI-14` was about.

## Pre-Merge Review

Checks the reviewer runs on every PR, on top of the generic pass. Short list — these are the
failure modes this repo actually ships, not a general-purpose rubric.

- **Do comments, log messages, and XML docs assert only what the code actually does?** Flag any
  comment claiming an invariant the code does not enforce — *"this lock guards every access"*,
  *"X is the only code that does Y"*, *"if the state is already Z"* — and any log message
  describing an action stronger than what actually occurred. Where a comment states a
  **precondition** that makes unsynchronized or unguarded access safe, verify that precondition is
  still true *in this diff*.

  *Why, so this stops getting rediscovered:* the repo has shipped four such mismatches, two of
  which caused real bugs.
  1. `SoundFlowMasterMixer` logs *"Removed audio source … from mixer"* while only mutating a
     `List<IAudioSource>` — the real detach lives elsewhere. A later fix (`03a6fea`) trusted the
     wording, landed one layer too high, and silently did nothing for months.
  2. `BluetoothAudioSource` carried *"If source is already Playing … route to mixer now"* two
     lines below an assignment of `State = Ready`, making the `Playing` branch statically
     unreachable — BT song recognition was silently disabled (fixed in #469).
  3. `GoogleCastOutput._lifecycleLock` was documented as guarding *every* read/write of
     `_client` / `_connectedReceiver`; most reads were always outside it. Caught before it cost
     anything — but note *how*. The corrected comment's own first draft overclaimed in turn
     (*"never a null one"* — the field is in fact null before the first `InitializeAsync`), and
     only a reviewer briefed to actively **falsify** it caught that. Reviewing a comment for
     plausibility is not the same as checking it against the code.
  4. `BluetoothAudioSource.ApplyDeferredCaptureState`'s doc comment (`:447-452` pre-`TEST-2`; those
     lines now hold the corrected comment) justified an
     `internal` seam by asserting the real call sites *"require a native SoundFlow `AudioEngine`
     … and cannot be exercised directly in a unit test"* — untrue when written, and refuted by a
     `Mock<SoundComponent>` test that was already green in CI. Queue row `TEST-2` cited it as
     authority and sat open for four weeks waiting for a harness nobody needed; the first
     victim here was a queue row rather than a code change (fixed by `TEST-2`, ADR-030).

  A wrong comment is worse than no comment: it survives the code it described, and the next
  engineer debugs the description instead of the behavior. When a comment offers a reason a thing
  is safe, the reason is the claim to check — not the conclusion.

## Database Paths

Configured via `appsettings.json` Database section:
- Configuration: `./data/config/configuration.db`
- Metrics: `./data/metrics/metrics.db`
- Fingerprints: `./data/fingerprints/fingerprints.db`
- Backups: `./data/backups/`
- Logs: `./logs/`
- Album art cache: `./data/albumart/`
