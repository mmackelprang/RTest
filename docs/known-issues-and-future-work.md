# Known Issues and Future Work

## Open items at v1.0.0

Taken from the GA punch list's status of 2026-10-04
([archive/handoffs/HANDOFF-GA-PUNCH-LIST.md](../archive/handoffs/HANDOFF-GA-PUNCH-LIST.md)). No P0 items are
open. Live work items are tracked in [BUILDER_QUEUE.md](BUILDER_QUEUE.md).

**Known issues**
- **Ignore does not reject the call on the cell.** The incoming-call banner's Ignore stops the rotary phone
  ringing, but the cell keeps ringing. The fix belongs to the RotaryPhone repo; it is tracked on `PHN-13` and in
  [queue/CROSS-REPO-HANDOFFS.md](queue/CROSS-REPO-HANDOFFS.md).
- **AM and shortwave** wait on all-band tuner hardware (`AUD-94`, on hold).
- **`AUD-18`:** the capture watchdog has shipped, but the root cause of the long-running capture stall is still
  open.
- **`LOG-3`:** the log-viewer endpoint reads a whole file with `ReadToEnd()` (`SystemController`). It has no
  queue row.
- **`AUD-37` part (b):** the HttpMp3 Cast path has a stalled-write gap. Auto-reconnect shipped, and the box runs
  DirectChannel, so this is not the production path. It has no queue row.
- **`TTS-8`:** a fresh install ships the robotic `en-US-Standard-A` voice. The fix is box configuration.
- **`AUD-112`: Cast speakers without Web Audio cannot play DirectChannel.** A Google Home Mini (CastLite) was
  silent on every DirectChannel cast. With DirectChannel configured, such a speaker now falls back to HttpMp3,
  logs a Warning and says so in the diagnostics. Details and remaining limits are in the section below.
- **Raspberry Pi is an untested build target.** `Deploy-ToPi.ps1` / `deploy-to-pi.sh` build `linux-arm64`, but
  no Pi has run this release. `deploy-to-pi.sh` is also known to destroy both `appsettings.Production.json`
  overlays on every run (§ 25 below, priority high, unexercised on hardware).
- **Bundled alarm and alert sounds have unverified provenance.** The `PD - *` files in
  `src/Radio.API/media/audio/alarm/` and `src/Radio.API/media/audio/alerts/` are labelled public domain, but
  their source and licence have not been verified. Replace them with CC0 sounds of known origin. (Music is not
  bundled; see `src/Radio.API/media/audio/music/README.md`.)

**Install-path work (P1):** `OPS-3` (`BindsTo=` for `radio-web`; the owner reviews the merge), plus `LOG-3` and
`AUD-37` (b) above.

**Queued rows:** `AUD-19` (pre-GA by owner ruling; built and held for UAT), `PHN-7`, `PHN-8`, `PHN-9`,
`AUD-18`, `AUD-20`, `AUD-25`, `AUD-83`, `AUD-86`, `AUD-88`, `AUD-89`, `AUD-90`, `AUD-92`, `AUD-93`,
`UI-18`, `UI-19`, `UI-33`, `OPS-10`, `AUD-4` and `GV-7`. Each has a dossier in `queue/<ID>.md`.

**Waiting on owner decisions:** `TEST-11` part 2 (map `pipewire-0.3` to `.so.0` in production), `UX-2` (what
the skeleton shimmer is for), `AUD-75` (the file player's media root on the box), and `PHN-13` M3 (caller-name
precedence).

**Waiting on owner UAT:** `PHN-13` checks 2 and 3, `PHN-14` (name resolution with no phone connected),
`AUD-110`, `AUD-111` and `AUD-112` (the Cast fixes; `AUD-112` steps 2–4 deferred by the owner), and the three radio tuning fixes shipped and deployed together
on 2026-12-02 (box on `583483d`): `AUD-108` (preset recall and startup restore stay in the saved band, #829),
`AUD-109` (stereo is a pilot-lock verdict, #830) and `AUD-95` (a tune into another band takes that band's step,
#831). Their UAT steps are in each dossier's Outcome section.

**Not re-checked:** `TTS-1` part (iii), which validates the engine and voice on save.

---

## Stubbed and unimplemented features

This document catalogs features that have been designed at the interface level but not yet fully implemented. Each entry includes the rationale for the stub, the platform APIs needed to complete it, and any known gotchas.

> **Rule:** When a feature is stubbed rather than implemented, it must be documented here with enough context for a future developer (or LLM) to pick it up without re-researching the problem.

---

## Cast speakers that cannot play DirectChannel: the HttpMp3 fallback and its limits (`AUD-112`)

**What was measured (2026-11-28).** The house "Office speaker" is a Google Home Mini running CastLite
(`Castlite/1.0 (Google Inc.; Google Home Mini) CrKey/1.68.000001`). It loads our DirectChannel receiver page,
but `typeof AudioContext` and `typeof webkitAudioContext` are both `"undefined"` there. The page plays PCM
only through Web Audio, so every DirectChannel cast to it was silent. Meanwhile the console reported
`Streaming` with 0 % silence and 0 send errors.

**What exists.** With `StreamingMode: DirectChannel`:

- A speaker whose mDNS model is in `GoogleCast:DirectChannelUnsupportedModels` (default `"Google Home
  Mini"`) is sent HttpMp3 on `HttpMp3FallbackApplicationId` (default `CC1AD845`).
- Otherwise the receiver is pinged after launch. Receiver v12 reports `webAudio` in its pong, and `false`
  triggers the same fallback.
- The fallback logs one Warning naming the device, model and reason. `GET /api/devices/cast/diagnostics`
  reports it under `cast.streamingDecision`.
- HttpMp3 mode is unchanged.

Full design: [direct-cast-channel.md § Speakers that cannot play DirectChannel](direct-cast-channel.md#speakers-that-cannot-play-directchannel-aud-112).

**Limits, deliberately not addressed:**

1. **A remembered "cannot play" lasts until the API restarts.** A speaker whose receiver reported no Web
   Audio skips the probe for the rest of the process. A firmware update that adds Web Audio is noticed only
   after a restart.
2. **Only "Google Home Mini" is listed by default.** It is the only model measured. A Google Nest Mini is
   probably CastLite too (its `cast_build_revision` has the same `1.68.cast_…` shape), but that is unverified.
   Until the v12 receiver page is published and fetched, an unlisted CastLite model is still silent on
   DirectChannel. After that the receiver's own report catches it.
3. **The probe trusts an old receiver page.** A pre-v12 page answers `pong` without `webAudio`, which is
   "unknown", and DirectChannel is kept. A Cast device that serves a cached copy of the old page therefore
   relies on the model list.
4. **The older fallbacks were not changed.** "No audio engine" and "no transport id in the launch status"
   still start HttpMp3 on the receiver already launched. That is the DirectChannel receiver, which does not
   play a media LOAD. They are rare and predate AUD-112.
5. **The reconnect host does not track an HTTP output a fallback started.** When an abandoned automatic
   reconnect is torn down, `AudioEngineInitializationService`'s reconnect host stops only an HTTP output that
   it started itself (`_startedHttpOutput`). An HTTP output started by a fallback is left serving with no
   reader until the output gate next leaves Cast. That is harmless (it is a no-op with no clients), but it is
   not symmetrical.
6. **The repo's own `appsettings.json` pairs `HttpMp3` with `ApplicationId: 567E3DBA`.** HttpMp3 then
   launches the DirectChannel receiver page and LOADs media onto it. AUD-112 does not change HttpMp3 mode, so
   this default is untouched. PR #824 fixes the seed overlays; the base file still needs an owner decision.
7. **Auto-reconnect (AUD-37) stands down on a speaker that fell back.** After a drop, the reconnect host
   counts only the configured `ApplicationId` as ours, so our own `CC1AD845` session reads as another
   sender's, and the host stands down. That is deliberate. A stranger casting to the same speaker also uses
   `CC1AD845`, and the receiver-status read carries no session id to tell the two apart. Taking `CC1AD845` as
   ours would end their session, which AUD-37's review M5 forbids. The cost is that the owner has to pick
   Cast again after a drop. The fix would be to record our receiver session id at launch and compare it
   against the device's status.

---

## ✅ CLOSED — The incoming-call banner's **Ignore** is switched on (`PHN-11`, `PHN-13`, #780)

**Closed 2026-10-04 by #780.** `RotaryPhone:DeclineSupported` now ships `true` in `src/Radio.Web/appsettings.json`,
so both Ignores call RotaryPhone's decline route on a stock install. The one remaining gap — the cell keeps
ringing after Ignore — is listed under *Open items at v1.0.0* above. The history below is kept for reference.

**Status (2026-10-03, `PHN-13`).** RotaryPhone shipped the route (`POST /api/phone/decline?phoneId=`, its
`PhoneController.Decline`; reply `RotaryPhone/docs/handoffs/radioconsole-decline-endpoint-reply.md` on their
`main`). Both Ignores are wired to it — the banner's and the Phone page hero's (the hero's disabled **Reject** is
now **Ignore**, owner 2026-10-02: *"d - yes - ignore is the label I want"*). What was left was a switch, not code:
`RotaryPhone:DeclineSupported` shipped `false` until #780 turned it on.

**How the answers are read** (`PhoneApiService.DeclineCallAsync` → `DeclineCallOutcome`):
- `200 {"declined": true}` — the banner shows **ENDING CALL** until the `Idle` that follows (or reports a failure
  if the call is still ringing 5 s later); the hero shows *Ending call…* the same way.
- `409 {"declined": false, "state": …}` — **benign**. `InCall`: the handset was lifted first and the call goes on;
  `Idle`: the caller gave up. The banner closes as it would on the hub's own `InCall`/`Idle` (ANSWERED or CALL
  ENDED), the hero resets, and neither shows an error. Any `409` counts, whatever its body.
- Anything else — transport failure, 5xx, `404` (unknown phone id), a 2xx without `"declined": true` — shows
  *"Couldn't end the call. Try again."* and Ignore works again.

**To switch it off or on again** at runtime:

```bash
curl -s -X POST http://radio:5000/api/configuration/RotaryPhone \
  -H 'Content-Type: application/json' -d '{"DeclineSupported": true}'
```

That writes `rotaryphone:DeclineSupported = true` to the shared config store, which radio-web reads through its
bridge over the shipped default; the API's `ConfigChanged` push makes radio-web reload, and both Ignores read the
flag on every use, so the next call has it. If the push is missed, `sudo systemctl restart radio-web` (or reload
the kiosk page) picks it up. The same POST with `false` switches it off. Pinned end to end by
`RotaryPhoneDeclineEnableStepTests`.

**Gotchas.**
- ⛔ Do not substitute `POST /api/phone/simulate/hook?offHook=false`. It reaches the same `CallManager.HangUp()`
  but is unconditional: a tap a moment after the handset is lifted would hang up the answered call. The decline
  route is decided atomically against the lift (RotaryPhone raced it 200×).
- An older RotaryPhone build's SPA fallback answered an unknown route `200` with `index.html`. The client requires
  the JSON body `{"declined": true}`, so that never reads as a decline. Do not relax that to a status-code test.
- What the caller experiences, per RotaryPhone (from code, untested): **Bluetooth/HFP** — the cell rejects the
  call; the carrier usually sends the caller to voicemail. **Google Voice** — the GV leg is answered at INVITE, so
  the caller hears the call drop, with no voicemail (making that voicemail needs RotaryPhone to hold `200 OK`
  until a lift; owner-deferred on their side). **SIP trunk** — probably keeps ringing on the caller's end until
  the provider's no-answer timeout; RotaryPhone recorded it as a follow-up.

**Priority.** P2 — owner-requested; the console works without it (answer and hang up, or let it ring).

---

## All-band reception — the hardware needed to make AM (MW) and shortwave work (`AUD-94`)

**Status:** ✅ **Hardware installed 2026-10-11; the software is queued.** The owner installed the **Nooelec NESDR
SMArt v5** (option C below; serial `56001418`), fed from an HF/VHF diplexer with an AM antenna on the HF leg and
an FM antenna on the VHF leg. FM works on it. The work is queued as `AUD-99` (Q-mode probe and device layer),
`AUD-101` (AM DSP), `AUD-102` (bands/API/UI), `AUD-103` (band map) and `AUD-104` (fingerprinting on AM/SW, owner
decision). See [`queue/AUD-94.md`](../archive/queue/AUD-94.md).

**2026-10-11, `AUD-99` (on branch, pending box UAT): direct sampling is implemented.** AM and SW switch the dongle to
Q-branch direct sampling, every other band switches it off, on the radio, the live sweep and the idle sweep.
Which dongles get it is the `RTLSDR:HfDirectSampling` setting (`Auto` | `Q` | `I` | `Off`, default `Auto` = Q for a
`NESDR SMArt v5`, Off otherwise). Tune failures now propagate (503 from the API, not 400), and
`/api/radio/devices` shows the product, the real tuner and the HF state. **Still pending:** the AM DSP chain
(`AUD-101`: channel filter, AGC, the software carrier offset), so AM/SW audio is not yet expected to be usable;
then `AUD-102` (bands/UI) and `AUD-103` (AM/SW sweep plans). Details: [`queue/AUD-99.md`](../archive/queue/AUD-99.md).

**2026-10-12, `AUD-101` (on branch, pending box UAT): the AM DSP chain is done.** AM, SW and AIR now tune the
dongle 60 kHz below the station and shift it back in software (the DC spike is filtered out), filter IQ to the
channel and decimate to 48 kHz, apply an AGC (max gain 30), and low-pass the audio at the channel's
half-bandwidth. `signalStrength` / `rssiDbu` on AM and SW are the in-channel level (`rssiDbu` ≈ in-channel
dBFS, 0.6 dB steps); AIR keeps the wideband linear scale for its level, squelch and seek stop, because on the box
its tuner AGC holds empty channels at −18 to −26 dBFS in the channel. Proved by synthetic tests (no station is
receivable at the box); HF squelch stays bypassed. NFM (Weather, VHF) got the same channel filter in `AUD-107`
(2026-10-12: flat to 6 kHz, −6 dB at 8 kHz, 48 kHz discriminator; level, squelch and seek keep the wideband scale). Details: [`queue/AUD-101.md`](../archive/queue/AUD-101.md).

**2026-10-12, `AUD-103` (on branch, pending box UAT): the band map covers AM and SW.** Discover, the BAND view
and map-driven Scan now work on AM (530–1710 kHz at 10 kHz, the whole band) and on SW (one ITU broadcast segment
at a time at 5 kHz, the one containing or nearest the radio's frequency, shown as `SW 31 m` with the segment's
range). Both sweep paths run in HF direct sampling for AM/SW; a live sweep is refused when the radio is in the
other mode. Whether AM/SW can be swept now reads the dongle's range (the same device the band list reads), so a
dongle without HF still shows them as out of range. The 960 kHz crystal spur is measured and drawn but is never
a station: it is no peak, map-driven Scan does not hop to it, the live seek steps past it without stopping, a seek
stop on it is not recorded (so no "found by scan" ring), and it does not set the bar-height scale. The spur table
is frequency-only and applies to every dongle (every RTL2832U board runs from a 28.8 MHz reference; only the NESDR
SMArt v5 has been measured); 1030 kHz and 28.8 MHz ÷ 28 = 1028.6 kHz are deliberately not in it. AM/SW sweep
tunes keep every channel's window at least 12 kHz from the tune centre, where the direct-sampling DC spike sits
(AM: 14 tunes, about 3 s; SW: 2 to 9 tunes per segment). **Known limitation, not fixed:** with no HF front-end
filter, direct sampling at 28.8 MHz folds `28.8 MHz − f` onto `f`, so a map of an upper SW segment can show
images of lower ones (31 m appears across 15 m, 41 m at the bottom of 13 m); a low-pass filter at the antenna is
the fix. Not changed: the `UI-22` colour thresholds (on the box's passive antenna every real AM/SW signal measured
so far would draw as *weak*). Details: [`queue/AUD-103.md`](../archive/queue/AUD-103.md). The cost: a real 960 kHz station would also never be a peak or a Scan/seek stop (it can still be tuned directly or from a preset).

The "~2 days" estimate in the table below predates a code survey that
found the AM path has no channel filter, never applies its AGC and swallows tune failures. Read the rows, not the
estimate. *History:* **Owner, 2026-10-01:** *"We're not going to change hardware now. There are not
many AM stations nearby."* then *"Spec out what HW I would need to make all the bands work, and add that to
the roadmap."* No code or hardware change is planned until the owner schedules it. **2026-10-02:** owner chose to
keep AM/SW selectable as they are in the meantime (*"#4 - keep as it is. Once I have the new hardware,
we'll execute the roadmap item."*), and asked for the Nooelec NESDR SMArt v5 to be added — it is now
**option C, recommended for this owner's use**. Roadmap entry:
[`archive/roadmaps/ROADMAP.md`](../archive/roadmaps/ROADMAP.md) § Queued → *All-band reception*.

### Why today's radio can't do it (measured, not inferred)

The appliance's tuner is a generic RTL2832U dongle with a **Rafael Micro R820T** (`0bda:2838`; journal line
`Found Rafael Micro R820T tuner`; stock `librtlsdr2 2.0.1`). Measured on `radio` during `AUD-91`
(2026-10-01, console muted), via the radio's own tuning:

| Band | Result |
|---|---|
| AM 600 / 1000 / 1400 / 1710 kHz | signal 0, rssi −60, `[R82XX] PLL not locked!` on every tune |
| SW 5 / 10 / 15 MHz | signal 0, PLL not locked |
| SW 23 / 25 MHz | signal 0 |
| SW 27 / 29 MHz | signal 17 / −49.8 dBu — the noise floor |
| AIR, WB, VHF | tune normally (signal 45 / 39 / 49, no PLL warning) |

The R820T's synthesiser cannot lock below ~24 MHz, so **no AM or SW station is receivable at any signal
strength** — this is not a sensitivity problem an antenna can fix. The software side is closer than the
hardware: `RTLSDRCore/DSP/AmDemodulator.cs` already exists. What is missing is an HF signal path, and the
library has no direct-sampling or upconverter-offset support (`RtlSdrDevice.cs:19,25` hard-code
24 MHz – 1.766 GHz, reported at `:115-116`).

### Requirements for any option

1. Cover **AM 530–1710 kHz, SW 1.6–30 MHz (1.711–30 MHz since `AUD-102`), FM 87.5–108, AIR 108–137, WB 162.40–162.55, VHF 30–300 MHz**.
2. **Switch between HF and VHF automatically, per band, from software.** It is a sealed cabinet — a manual
   pass-through switch is not acceptable.
3. Stay on a `librtlsdr`-compatible API if at all possible (`RTLSDRCore` is a P/Invoke wrapper around it);
   a different SDR family (SDRplay, Airspy) would mean a new device layer.
4. Fit the box's USB budget and the cabinet; no new mains supply if avoidable.

### Option C — one Nooelec NESDR SMArt v5 with built-in direct sampling (recommended for this owner's use)

Added 2026-10-02 at the owner's request after he asked about the
[NESDR SMArt v5 bundle](https://www.amazon.com/dp/B01GDN1T4S) (owner: *"Yes - add this to the roadmap."*).

- **What:** an RTL2832U + **R820T2/R860** dongle (same tuner family as today's) whose board brings the
  RTL2832U's **direct-sampling Q branch** out natively, so it covers **100 kHz – 1.75 GHz with no solder
  mod**: below ~25 MHz it bypasses the tuner and feeds the antenna straight to the ADC; above that it is the
  normal R820T2 path, exactly as today. 0.5 PPM TCXO, SMA input, aluminium enclosure; the bundle adds three
  (VHF/UHF) antennas.
- **Automatic switching (requirement 2):** ✅ — direct sampling is a software mode switch,
  `rtlsdr_set_direct_sampling(dev, 2)` ("Q" branch), ON for AM/SW and OFF for FM/AIR/WB/VHF. No physical
  switch.
- **Driver (requirement 3):** ✅ — `rtlsdr_set_direct_sampling` is part of the **stock** `librtlsdr`, so
  unlike option A there is **no driver swap** on the box. (One user report could not tune below 24 MHz until
  direct-sampling Q mode was enabled — expected; that is exactly the switch the software adds.)
- **Cost:** ~US$35–45 for the bundle — the cheapest option, one device.
- **Trade-off:** direct sampling bypasses the tuner's LNA and filtering, so HF **sensitivity and dynamic range
  are lower** than an upconverter (A or B), and strong out-of-band signals can alias. Fine for local AM and
  strong shortwave broadcasters with a decent HF antenna (the owner notes few AM stations nearby); weak or
  distant DX will be marginal. A low-pass filter on the HF antenna feed helps against aliasing.
- **Why recommended here:** lowest cost and least box change (no driver fork, one dongle, current FM path
  unchanged in behaviour); its HF quality matches the owner's stated need. Choose A or B instead if serious
  shortwave listening becomes the goal.

### Option A — one HF-capable RTL-SDR dongle with a built-in upconverter (best HF quality on one dongle, *if* obtainable)

- **What:** an RTL-SDR Blog dongle with a **built-in HF upconverter** that the driver switches in
  automatically below ~28.8 MHz — "simply tune to an HF frequency and it functions normally", no direct
  sampling. The original **RTL-SDR Blog V4 (R828D, 500 kHz – 1.766 GHz, 1 PPM TCXO, bias tee, single SMA)
  is now discontinued** — the R828D supply ran out. Its announced successor, the **RTL-SDR Blog V4 Lite
  (R828S)**, is *expected* to keep the V4's HF upconverter architecture but with simplified VHF/UHF
  filtering and limited production; its HF coverage was **not confirmed** in the sources checked
  (2026-10-01). A "Blog V5" is in early scoping. ⚠ **Verify HF coverage and availability at purchase time.**
- **Cost:** ~US$30–45 for the dongle (V4 pricing was $29.95 dongle-only / $39.95 with antennas at launch;
  later $44.95).
- **Box change:** replace the stock `librtlsdr2` with the **RTL-SDR Blog driver fork** (the V4 required it;
  the V4 Lite needs updated Blog or Osmocom drivers and identifies via EEPROM strings `RTLSDRBlog` / `V4L`).
  That is a system-library change on the appliance — plan it with `deploy/provision/` so it is reproducible.
- **Why preferred:** one device, one antenna input, the driver does the HF switching — closest to "it just
  works" and the least code.

### Option B — keep today's dongle for VHF, add a second dongle permanently behind an HF upconverter

- **What:** leave the current R820T dongle on FM / AIR / WB / VHF exactly as it is. Add a **second RTL-SDR
  dongle** with an **HF upconverter permanently in front of it** — e.g. **Nooelec Ham It Up Plus v2**
  (125 MHz LO, TCXO, covers down to 300 Hz; ⚠ its upconvert/pass-through switch is **manual**, so it must
  stay in upconvert mode and be dedicated to HF) or **Airspy SpyVerter R2** (120 MHz LO; measured as the
  lowest noise floor and best SNR of the common upconverters). Software tunes the HF dongle at
  `f + LO` and labels the result `f`.
- **Cost:** upconverter ~US$50–100 + second dongle ~US$30 (+ USB port).
- **Software:** per-band **device selection** (two RTL devices, chosen by serial; the band-map
  `SdrDeviceGate` and the radio both need to know which device owns which band) plus a configurable LO
  offset. More code than A, but no system-library swap and the current FM path is untouched.
- **Variant (verify first):** a single dongle with a *software-controllable* bias tee (RTL-SDR Blog
  V3/V4-class) powering an upconverter that passes VHF through when unpowered — would give automatic
  switching on one dongle. Not confirmed for any specific upconverter; check before relying on it.

### Not recommended

- **Direct sampling on the current dongle:** requires soldering the antenna to the RTL2832U's Q-branch
  pins plus a software mode switch; poor sensitivity and a hardware mod inside the cabinet. (Option C gets
  the same direct-sampling path with no mod, because the NESDR SMArt v5 wires the Q branch natively.)
- **Manual upconverter switching on a single dongle:** violates requirement 2.

### Antennas (needed for A, B or C — the FM antenna will be weak on MW)

- **MW + SW:** an **active wideband loop** (e.g. the MLA-30+ class, ~100 kHz–30 MHz, USB-powered) placed
  away from the N100 and switching supplies, or a long wire (several metres; outdoors is far better) with a
  9:1 unun. MW reception indoors in a cabinet will be modest — the owner notes few AM stations nearby.
- **Sharing one input (options A and C):** HF and VHF antennas into one SMA need an **HF/VHF diplexer**;
  option B avoids this (each dongle has its own antenna). For C, a low-pass filter on the HF leg also
  reduces direct-sampling aliasing.
- Expect noise from the PC and LED/switching supplies; ferrite chokes on the antenna feed and USB cable.

### Software work once hardware exists (estimates)

| Item | C | A | B |
|---|---|---|---|
| Replace the hard-coded 24 MHz – 1.766 GHz range (`RtlSdrDevice.cs:19,25`) with the device's real range; per-band "receivable" flag (also unblocks `AUD-94`'s UI) | ✓ | ✓ | ✓ |
| Band-map sweep plans: AM 118 channels @ 10 kHz; SW the broadcast segments (49/41/31/25/19/16 m) @ 5 kHz | ✓ | ✓ | ✓ |
| AM channel-power window (FM's `ChannelPowerMeter` uses 8–80 kHz; AM needs ~±5 kHz). *2026-10-11: already provided: `AUD-91`'s narrowband plans pass ±4 kHz / 1 kHz DC, see `AUD-103`* | ✓ | ✓ | ✓ |
| Verify AM demod quality (`AmDemodulator`) and AGC on real MW/SW stations | ✓ | ✓ | ✓ |
| P/Invoke `rtlsdr_set_direct_sampling` in `RTLSDRCore`; switch Q-mode on for AM/SW and off for the rest, in both the radio and the band-map sweep (`SdrDeviceGate`), with tests | ✓ | — | — |
| Driver fork install in `deploy/provision/` + UAT | — | ✓ | — |
| Per-band device selection (two dongles), LO offset config, gate ownership per device | — | — | ✓ |
| **Estimate** | **~2 days** | **~2 days** | **~3–4 days** |

Everything above the radio — the BAND view, signal-colour bars (`UI-22`), the preset bar (`UI-20`/`UI-21`)
and the knob — works unchanged once a band can be swept, which is what makes all bands consistent.

### Sources (checked 2026-10-01)

- RTL-SDR Blog V4 user guide — HF without direct sampling; updated drivers required: <https://www.rtl-sdr.com/V4/>
- V4 specs (500 kHz–1.766 GHz, R828D, built-in upconverter, TCXO, bias tee) and launch pricing: <https://www.cnx-software.com/2023/08/17/rtl-sdr-blog-v4-dongle-launched-with-rafeal-r828d-tuner-chip/>
- V4 end of line: <https://www.hackster.io/news/rtl-sdr-com-announces-the-end-of-the-line-for-its-popular-rtl-sdr-blog-v4-software-defined-radio-76f628f18e0d>
- NESDR SMArt v5 (100 kHz–1.75 GHz; HF via native direct sampling; R820T2/R860; 0.5 PPM TCXO) — checked 2026-10-02: <https://www.nooelec.com/store/sdr/sdr-receivers/nesdr-smart-sdr.html>, bundle <https://www.amazon.com/dp/B01GDN1T4S>, review <https://osintbench.com/tools/nooelec-nesdr-smart-v5/>, the "can't tune below 24 MHz until Q mode is enabled" report <https://groups.google.com/g/gqrx/c/RBtRRHDVZTs>
- V4 Lite (R828S): <https://www.sdrstore.eu/rtl-sdr-blog-v4-lite-r828s-driver-update-changes/>, <https://www.sdrstore.eu/rtl-sdr-blog-v4-end-of-life-v4-lite-explained/>
- Ham It Up Plus v2 (125 MHz, manual pass-through): <https://www.nooelec.com/store/ham-it-up-plus.html>
- SpyVerter review (noise floor / SNR): <https://www.rtl-sdr.com/review-of-the-spyverter-upconverter/>

---

## AM and SW station identity — not built (filed by `AUD-102`, 2026-10-12)

**What exists.** On FM the station name comes from RDS: `RdsStationNameStable` (the call sign decoded from
the PI code) seeds the save-preset dialog and the encoder's preset name. AM and SW have
**no RDS**, so on those bands the name is always empty and every fallback uses the band and frequency instead:
an unnamed preset is `AM - 1010` or `SW - 5905` (`RadioPreset.GetDefaultName`, kHz since `AUD-102`), and the
panel's save dialog is seeded `SW 5905 kHz`.

**What would be needed.** One of:
- **A lookup table by frequency and location.** For AM in North America, the FCC's AM station data (call sign,
  frequency, city, day/night power) keyed by frequency, filtered by distance from the box's configured
  location. Day and night differ: skywave brings in distant stations after dark (see `AUD-101`'s 1030 kHz
  reading), so a nearest-station guess is right by day and often wrong at night.
- **For SW, a broadcast schedule** (e.g. the EiBi or HFCC schedules: frequency, time in UTC, station,
  language). SW stations change frequency through the day and by season, so the lookup needs the time as well
  as the frequency.
- **Fingerprinting.** The existing song-recognition pipeline identifies music, not the station, and AM/SW talk
  formats would rarely match.

**Gotchas.** A guessed name must not be written as if it were decoded: RDS's `Stable` name is authoritative,
a table guess is not, and the preset name is kept as written (`AUD-102` renames nothing). Any table needs a
refresh path, and a shipped file is safer than a live call: a lookup must not fail a save when the box has no
internet.

**Priority.** Low. Not requested; recorded so the empty name on AM/SW is understood as a known gap, not a bug.

---

## Skeleton shimmer (`UX-1`) — two things measured, or deliberately not measured, and NOT shipped

**Filed 2026-09-09 by `UX-1`, which shipped the amplitude change only.** The row raised the shimmer's
highlight from `--surface-overlay` (26) to its own `--skeleton-shimmer-highlight` at **56**
(`#38383F`), the value the owner chose at the panel in a dark room and again in daylight. Two things
the plan called for did **not** ship, and both are recorded here so they are not re-derived.

> ⚠ **The value in that paragraph is REOPENED — 2026-09-09, later the same day.** Two further
> sittings chose **36 (`#24242B`)**, contradicting the dark-room sitting on the same rung. **Neither
> is being called wrong and it is not a 2-to-1 verdict**: the ambient conditions of both recent
> sittings are unrecorded, and the dark-room one used the v1 harness later found broken.
> **Unresolved, not settled** — both confounds are set out in
> [`archive/queue/UX-1.md`](../archive/queue/UX-1.md).
>
> ⛔ **This makes item 2 below load-bearing in a way it was not before.** The disagreement is
> tolerable only because the shimmer is not on screen on the panels measured — so if dwell is ever
> fixed, **the value must be re-judged at that point**, because that is the first time anyone will
> actually see it. **Dwell is orthogonal to amplitude; it is the *stakes* of the value choice that
> changed, not the value.**
>
> ⛔ **Item 1 (geometry) is NOT orthogonal, and an earlier draft of this banner wrongly said it was.**
> The Designer's finding is that *"amplitude and geometry **multiply**"* — factors that multiply are
> not independent. More concretely, **item 1 below says in its own words that it "becomes live again
> only if someone wants the shimmer calmer without losing visibility"** — and moving from delta 36 to
> delta 16 is exactly that. If the dark-room question is ever pressed against `#24242B`, Task 5b's
> 3.3×-steeper ramp is **the** lever that could rescue delta 16. Item 1 is the most affected thing in
> this file, not the least.

### 1. The narrowed gradient geometry — proposed, never validated, not shipped

`archive/design/plans/UX-1-the-shimmer-nobody-can-see.md` Task 5b specifies narrowing the ramp from 50% of
the tile to 15% (stops at `35% / 50% / 65%` instead of `0% / 50% / 100%`), and the Designer rated it
**the larger half of the fix** — 3.3× steeper for free.

⛔ **It was not shipped, and reviving it needs a new sighting, not a re-read of the plan.** The only
experiment ever run on that geometry was the `v1` harness of 2026-09-08, and that harness was
afterwards found unable to measure what it claimed to. The owner read its columns as static.

⚠ **But the published explanation for WHY is wrong, and it was corrected by measurement while `UX-1`
shipped.** `NIGHT-SITTING.md` § *"My v1 harness was flawed"* says the band *"is on the element only
~0.49 s per 1.5 s cycle"* and that *"two-thirds of every cycle"* was static. **The two figures are
swapped.** That arithmetic counts a single tile, but the harness sets `background` as a shorthand,
which resets `background-repeat` to its initial `repeat` — so the 2W tile recurs and the band crosses
the element **twice** per cycle. Sampled in Chromium at wall-clock intervals over two cycles: the
band is on the element **~1.01 s** and off it **~0.49 s** (duty cycle 0.63–0.67).

⭐ **The real mechanism is the timing function, and it is a better explanation than a duty cycle.**
`animation: shimmer 1.5s infinite` declares none, so `ease` applies. Measured sweep speed falls to
**2.1 %/s against a median of 221.7 %/s** — a ~100× stall — at each cycle boundary, giving off-element
gaps of **~390 ms** at the boundary and **~110 ms** mid-cycle. A narrow band spends those pauses off
the element entirely; the shipping full-width ramp never leaves it. **The conclusion is unchanged —
that harness could not fairly test geometry — but the reason now survives being checked.**

The `56` that shipped was chosen on the **`v2` harness, at the shipping geometry**, in both lighting
conditions. Shipping the narrowed ramp on top of it would have put an unvalidated change underneath
a validated one.

⚠ **What is genuinely unknown: whether a steeper ramp would let a LOWER amplitude work.** The
daylight record says so in as many words — *"Whether a better geometry would let a lower amplitude
work is still unknown."* It is moot for `UX-1` because 56 is acceptable in both conditions as
shipped; it becomes live again only if someone wants the shimmer calmer without losing visibility.
Answering it needs a harness whose band is on the element continuously, and an owner sitting.

> ⚠ **The "moot" clause above is superseded — 2026-09-09, kept legible.** It was written when 56 had
> shipped. **The value has since moved to 36 (`#24242B`), which IS "the shimmer calmer"** — the exact
> trigger this paragraph names for the question becoming live again. ⛔ So this item is **no longer
> moot**: if the dark-room disagreement is ever pressed against `#24242B`, a steeper ramp is the one
> lever that could rescue delta 16 without going back up in amplitude. **It still has not been
> tested**, and it still needs the same continuous-band harness and an owner sitting.

### 2. Real skeleton dwell time — the plan's own pre-check, never run

> ## ⭐ PARTLY ANSWERED 2026-09-09 — and the answer is that the shimmer is effectively never on screen
>
> **Measured on the box:** `/api/playhistory` returns in **0.0030–0.0051 s** and `/api/queue` in
> **0.0051–0.0067 s**, against a **1500 ms** cycle — **under 0.5% of one cycle at the slowest time
> measured** (an earlier draft said "roughly 0.3%", which is the mean presented as a bound). **On
> those two panels, in warm steady state, no sweep is painted at any highlight value** — the outcome
> §1.3 named as gating. ⛔ **Scope:** two panels of the 27+ call sites; **Devices, Radio and the phone
> thread are unmeasured**, and a cold or slow path dwells longer, where a sweep *is* painted.
> ⭐ Corroborated by a live kiosk sample over CDP: **zero `.skeleton-loading` nodes** on the home page.
>
> **Reduced motion was falsified as a cause**, not assumed: `enable-animations: true`, and the
> `prefers-reduced-motion` block that overrides `.skeleton-loading` — which would kill the animation
> outright — is **not firing**. ⚠ **Cited by selector, not by line.** `design-system.css` holds
> **five** `@media (prefers-reduced-motion: reduce)` blocks (a `grep` for the bare string returns
> seven — two are prose), so a bare line number is doing real disambiguating work and is also the
> thing most likely to rot: it is `:1779` on `main` @ `f4d71b28`, and **no branch line number is
> quoted as the citation** — the token's comment block sits above it, so it shifted twice (`:1805`,
> then `:1817`) during the single change that reopened this. ⛔ **This said "six" until pre-merge
> review counted it**, and the count was the whole justification for the citation change.
>
> ⚠ **This is a bound, not the plan's measurement.** What was timed is the **data fetch** for two
> panels, which bounds how long their skeletons *can* be up; it is not a `MutationObserver` on
> actual DOM presence, and it covers **Play History and Queue only**. **Devices, Radio and the phone
> thread are still unmeasured**, and a slow or cold path on any surface would dwell longer. The
> `MutationObserver` run below is still the right way to close this properly.
>
> ⛔ **Nothing about this was fixed.** The amplitude work did not and must not address dwell.

Plan Task 0 measures how long a `.skeleton-loading` node actually stays in the DOM, and §1.3 makes it
gating: **one shimmer pass is 750 ms**, so if typical dwell is materially under that, no shape
completes a pass and the block looks static **at any amplitude**.

⚠ **That measurement was never taken.** The owner's decision was made on a standalone harness whose
elements animate continuously, which cannot answer it. So the amplitude is now right and the question
of whether production skeletons are on screen long enough to show it is **still open**. It needs a
`MutationObserver` on the box (the plan's Task 0 carries the script) driven through Devices, Play
History, Radio and a phone thread.

If dwell turns out to be short, the remedies are **not** more amplitude — they are shortening the
1.5 s cycle (a cadence question, new design input needed) or dropping the animation for a flat block.
Neither is a `UX-1` follow-up; both are new rows.

---

## The source metadata bag is an unsynchronized `Dictionary` shared across threads (`AUD-12` `C-175`)

**Filed 2026-09-08 by `AUD-12`, which deliberately did NOT make it load-bearing rather than fix it.**

`USBAudioSourceBase` holds its metadata in a plain, unsynchronized dictionary:

```csharp
  private readonly Dictionary<string, object> _metadata = new();          // :26
  public override IReadOnlyDictionary<string, object> Metadata => _metadata;   // :83
  protected Dictionary<string, object> MetadataInternal => _metadata;          // :98
```

⚠ **`:83` and `:98` are the SAME object**, not a copy and not a snapshot — the public read-only
view and the mutable internal handle alias one dictionary.

**It is written from D-Bus callback threads** — `BluetoothAudioSource.OnPlaybackStatusChanged` and
`OnMetadataChanged`, both invoked from BlueZ property-change signals — **and enumerated on ASP.NET
request threads** by `AudioDtoMapper.ExtractMetadataToNowPlaying`
(`src/Radio.API/Mappers/AudioDtoMapper.cs`):

```csharp
  var extendedKeys = metadata.Keys.Except(new[] { "Title", "Artist", "Album", "AlbumArtUrl" });  // :148
  foreach (var key in extendedKeys)                                                              // :152
  {
    nowPlaying.ExtendedMetadata[key] = metadata[key];                                            // :154
  }
```

`Except` is lazy, so the enumeration actually runs inside the `foreach`. **A concurrent write during
it throws `InvalidOperationException`** ("Collection was modified"), on the `/api/audio/nowplaying`
request thread. The window is small — a phone must change AVRCP status or track in the microseconds
a request is projecting the bag — which is why it has not been observed rather than why it cannot
happen.

**What's needed.** One of: a `ConcurrentDictionary`, a lock around both write and enumeration, or an
immutable snapshot taken on read. All three are viable; the choice is a real trade-off, because this
is a resource-constrained Intel N100 and the bag is projected on every `nowplaying` poll, so an
allocation-per-read snapshot is not obviously the cheap option it looks like.

**Blast radius: every source class deriving from `USBAudioSourceBase`**, not just Bluetooth. That is
why it wants its own row rather than a drive-by.

⛔ **Why `AUD-12` did not fix it, and the part worth carrying forward.** `AUD-12`'s suggested shape
was to re-derive the source's playback state by reading `MetadataInternal["PlaybackStatus"]` back
out. That would have made this hazard **load-bearing for audio-path recovery** — and it would have
done so through the unguarded `(string)pbStatus` cast that stood in `InitializeAsync` at the time —
an `InvalidCastException` the day anything writes a non-string under that key. ⚠ **Do not go looking
for that cast: `AUD-12` deleted it**, replacing it with `TryPromoteToPlayingFromLastAvrcpStatus()`,
so `pbStatus` has zero occurrences under `src/` today. It is quoted here as the shape the rejected
design would have made load-bearing (it is at `BluetoothAudioSource.cs:190` in `c9ebd824`), not as a
hazard still present. `AUD-12` instead recorded the same fact in a dedicated
`volatile bool` field on the source and left the dictionary alone. **The metadata key itself is
still written and must stay written**: it is a shipped API observable, pinned by
`BluetoothAudioSourceTests.PlaybackStatusChanged_UpdatesMetadata` and read by `AUD-12`'s own UAT.

---

## Async event fan-out (`UI-7`) — five things filed and deliberately NOT fixed

`UI-7` routed all 15 of `AudioStateHubService`'s raise sites through a mandatory `GetInvocationList()`
seam and added `AsyncEventFanOutLintTests` to keep them there. Five adjacent problems were found while
doing it and left alone on purpose, because each one's review has nothing to do with a fan-out diff.

**1. `SystemConfigPage.razor` leaks three handlers per navigation — `UI-9`, and arguably outranks the
row that found it.** `:2219`, `:2229` and `:2239` subscribe `SourceChanged`, `EncoderConnectionChanged`
and `PhoneCallStateChanged` with **anonymous lambdas**, and there is no `-=` anywhere in the file. An
anonymous lambda cannot be unsubscribed even in principle without keeping the delegate. So every visit
to `/system` permanently adds three handlers to a process-lifetime singleton, each closing over a
disposed component's `InvokeAsync`/`StateHasChanged`. ⚠ It interacts with `UI-7` and is still not part
of it: unbounded list growth makes the now-sequential fan-out slower over process lifetime, and it is
the mechanism by which `PhoneCallStateChanged` — a one-subscriber event by census — becomes an
N-subscriber event after N navigations. But it is a **lifecycle** defect, not a fan-out one.

✅ **SHIPPED 2026-09-08 as `UI-9` ([#628](https://github.com/mmackelprang/RTest/pull/628)); see
[ADR-031](decisions/DECISION-LOG.md).** Two claims in the paragraph above were wrong and are left standing
only so the correction is visible:

- *"the fix is three named handlers and an `IDisposable` on a 2,000-line page"* — **the page already
  declared `@implements IDisposable`** (`:15`) with a live `Dispose()` (`:4192`), so there was no
  interface to add and no lifecycle to introduce. And it is **4,213** lines, not 2,000.
- *"Read from source, not observed — no growing invocation list was measured."* — **it is measured
  now.** Against the unfixed page: 1 handler per event per visit, and five visits leaving five, i.e.
  15 retained handlers. Exactly 3 per visit, so no child component contributes.

⭐ It also **closed the class**: a repo-wide sweep found `SystemConfigPage` was the only component in
`Radio.Web` subscribing to a singleton service event without a matching `-=`.

**2. `PhoneUnreadState.cs:23`'s starvation exposure.** `event Action<int>?` — void-returning, so
`Delegate.Invoke` really does run every handler and there is no discarded `Task`. The dropped-`Task`
half of the `UI-6`/`UI-7` defect **cannot** apply, which is why it was excluded from both rows and from
the lint's rule (`ConsolePlaybackState.cs:44-46` documented the exclusion before `UI-7` existed). The
**starvation** half can still bite: one subscriber throwing synchronously starves the rest. ⭐ And it is
the one site of the three the row grouped together that is **genuinely multicast** — singleton, one
`MainLayout` handler per circuit, 15 publishers in `PhonePage.razor`. Wants a row about synchronous
multicast events, which would also cover `Radio.Infrastructure`'s `EventHandler<T>` events and
`DuckingService`'s own documented limitation at `:550-552`.

**3. The lint does not scan `tests/`.** `UI-7` `C-213` found the defect in the test harness itself:
twelve sites across five files fired hub events with `await del.Invoke(dto)` on a reflected backing
field. All twelve were repaired by hand into `HubEventFire`, but nothing automated stops a thirteenth.
Extending the lint there would have to model the reflection that produces the delegate, which a regex
cannot — the guard is `HubEventFire` being the only way tests fire a hub event.

**4. `ConfigChanged` is dead.** `AudioStateHubService` declares it and raises it; **nothing subscribes**,
in `src/` or `tests/` (`C-208`). Its only live effect is `_configStoreNotifier?.NotifyReload()`, which is
not the event. **Not deleted:** it is public API, `VisualizerPanelTests` pins this class's event set by
name, and a dead-code deletion inside a defect-class PR muddies a diff whose value is that it is
mechanical. `UI-7` corrected the comment that described a subscriber which has never existed; deleting
the event is a separate decision.

**5. `Home.razor:4` injects `AudioStateHubService HubService` and never uses it**, and
`HomePageTests.cs:61` constructs a hub solely to satisfy it. One line each. Same argument as 4.

---

## Encoder HUD (ENC-4) — three seams left open on purpose, of which ONE is still open

> Seam **1** was closed by `ENC-7`, seam **3** by the owner's decision `D27`, and the `ENC-5`/`ENC-7`
> warning below was discharged by `ENC-4c`. **Only seam 2 (no exit animation) remains.** The closed ones
> are struck through rather than deleted, because each is a decision a later session would otherwise
> re-derive and possibly reverse.

**1. ~~The PRESETS long-press consumer is not wired.~~ CLOSED by `ENC-7`.** Both long-press actions the design
names now exist — VOLUME → Standby and PRESETS → Save — and there is deliberately no third. `OnLongPress`
switches on indices 0 and 2; `PublishHold` publishes for those two only, and for index 2 only on the `HoldStart`
edge — and only while the PRESETS overlay is **not already open**, because a hold phase is not a selector phase,
so a card published over the open list would replace it with a label-only card for the whole of every press. The
save's own `SelectorNotice` is what collapses the ring. Indices 1 and 3 still publish no hold phase at all, for
the original reason: a progress ring that fills and then does nothing is a promise the code does not keep.

**2. There is no exit animation.** The card enters with `.snackbar-enter` and then simply unmounts. A 200 ms exit
needs a two-phase teardown (keep the element alive while it animates out), which changes `EncoderHudService`'s
contract and would be inherited by the `ENC-5`/`ENC-7` overlays. Judged not worth a state machine: the enter is the
perceptually load-bearing half.

**3. ~~`prefers-reduced-motion` keeps the ring sweeping — an open question for the owner.~~ ✅ CLOSED by `D27`,
2026-09-02 — the owner ratified the shipped behaviour.** Handoff §6.5 asked that the ring *"become a filling bar"*
under reduced motion. It keeps sweeping, because freezing it hides the only indication that a 600 ms hold is arming
standby — and the plan's own draft CSS (`animation-name: none`) would not have produced a filling bar either, since
it freezes `--ring-turn` at `0turn`, i.e. an empty ring.

⛔ **Do NOT re-open this, and do not "restore" §6.5 on a later consistency pass.** Punch list §6 records it as
**WON'T DO — owner-accepted deviation, D27**, and §6.5 has been amended to describe what actually ships. This is a
*declared* deviation from an accessibility line item, not drift. The entry is kept, struck through rather than
deleted, because an empty space here is what invites the next session to re-derive the question and re-ask a closed
one.

**Also unverified rather than stubbed:** the encoder-disconnect → `Dismiss()` wiring is confirmed by inspection
only. `AudioStateHubService.EncoderConnectionChanged` is a field-like event, so a unit test cannot raise it, and
unplugging USB is not reachable remotely.

**✅ ~~`ENC-5`/`ENC-7` must deal with this before they add a phase.~~ DONE by `ENC-4c`
([#526](https://github.com/mmackelprang/RTest/pull/526)) — the instruction outlived the work.** *The problem, kept
for the record:* `EncoderHudService.Publish` used to map an unrecognised phase to `_ => IsHolding`, i.e. it
*preserved* the current hold state, and a true `IsHolding` cancels the dismissal timer — so `HoldStart` → unknown
phase → `Value` left the card up with a ring and **no timer to take it down**, on a kiosk nobody is watching. It was
unreachable while both builds knew the same four phase names, but `ENC-5`/`ENC-7` added phases and API-ahead-of-Web
skew is an ordinary deploy-window state.

**What `ENC-4c` actually shipped** (`src/Radio.Web/Services/EncoderHudService.cs:140-146`) is the recommended
resolution: four explicit arms, `_ => false`, under the comment *"Handoff 6.10 — four explicit arms, and the fourth
one is the point."* ⚠ **`"Value" => IsHolding` is deliberately its own arm and must stay one** — turning the knob
mid-hold publishes a `Value` card and the ring has to keep drawing through it, so the obvious edit of flipping a
shared default to `false` would fix the stranding and silently break hold-and-turn.

⚠ **The test named above no longer exists under that name.** `UnknownPhase_LeavesIsHoldingAlone` was **renamed, not
deleted**, and now asserts the opposite behaviour with its reason in the title:
`UnknownPhase_IsNotHolding_SoTheCardCannotBeStranded`
(`tests/Radio.Web.Tests/Services/EncoderHudServiceTests.cs:159`), joined by
`UnknownPhaseMidHold_StillDismissesOnTime` (`:182`). Searching for the old name will find nothing and could easily
be misread as the pin having been dropped.

---

## Encoder Settings surface (ENC-8) — three things deliberately not built

**1. ~~`--signal-red-glow` is consumed and never declared.~~ RESOLVED by `UI-8` (2026-09-09) — and
the resolution is *delete*, not *declare*.** This entry asked whoever fixed it to "decide whether the
glow was ever wanted." The owner decided, at the panel, in daylight, against a blur ladder
(`none · 16 · 20 · 24 · 32`): **no glow.** `UI-8` therefore deleted the three dead references —
`--signal-green-glow` had two, `--signal-red-glow` one — and **declared neither token.** Both now
have **zero consumers in `design-system.css`** and must not be reintroduced. (The non-shipped mockup
under `archive/design-handoffs/design_handoff_phone_page/` still references them; that is the source the
port came from and is deliberately left alone.) **Pre-existing and untouched by `ENC-8`**, which was
forbidden from adding design tokens, and neither `ENC-8` nor `ENC-12` ever referenced it — which is
why the entry is filed here. The edit was a literal zero-visual-change cleanup:
an undefined `var()` is invalid at computed-value time, so every one of those `box-shadow`s already
computed to `none`. See `archive/queue/UI-8.md` § *OWNER DECISION 2026-09-09*.

**2. `Restore designed defaults` is not on the Settings page, and the reason is not oversight.** The
punch list's `ENC-12` row listed it; handoff Rev 3's action table does not. In Rev 2 the page held 24
editable numerics and the button meant *discard my edits*. Rev 3 made everything read-only except the
four `reverse` toggles — and the undo for a toggle is the toggle. If the owner still wants it, it is a
fifth action that clears the four persisted `RotaryEncoder:Reverse:{n}` overrides and re-pushes: about
half a day. ⚠ **It needs a label that does not contain the word "defaults".** A button reading
"defaults" on this page is one misread away from the device factory reset
(`RotaryEncoderCommand.ResetDefaults`), which is deliberately absent because factory tiers were
measured on this hardware as one volume detent from silence to full. A test pins that command unsent.

**3. `Reset counters` has no visible effect until `ENC-14`.** Handoff §7.8 puts the button in
`ENC-8`'s action card, but the movement counters it zeroes are rendered on the Diagnostics card, which
is `ENC-14` and does not exist. The button works and the command reaches the device; its confirmation
copy is deliberately limited to *"Movement counters zeroed on the device."* and its hint says nothing
is shown for them yet. ⚠ **There is no acknowledgement for `0x03/0x05` in the protocol and no
diagnostics decoder in this build**, so the API returns *"the command was sent"*, not *"the counters
are zero"* — `ENC-14` should not upgrade that claim without a report `0x04` decoder to check it
against.

**4. The configuration read-back channel has no correlation id.** `_pendingConfigRead` in
`HidRotaryEncoderService` is a single slot and the `0x03/0x04` request carries no nonce, so a reply is
matched to whoever is waiting rather than to the request that produced it. `_maintenanceLock` serialises
whole operations and every retry inside one push re-sends the same bytes, so the only residual window is
a reply arriving after its own 2 s timeout **and** after a different operation has armed a new waiter,
which would then compare it against the wrong `desired`. Not reachable in practice on a directly
attached USB HID device with single-digit-millisecond round-trips, and self-correcting on the next
operation. Closing it properly means adding a nonce to the request and echoing it in report `0x02` —
a firmware protocol change, so it belongs in a future protocol revision rather than on its own.

**Also not extracted: a shared `NotificationService` wrapper.** `ENC-8` adds several toasts and
`ENC-12` adds one more, which makes a helper tempting. `RadioControlPanel.razor:1366` is the only
`new NotificationMessage` in the tree; every other site uses the three-argument overload. Extracting a
wrapper now would touch a dozen files across two rows for no behavioural gain.

---

## Tuning acceleration meets a 52 ms tuner — measured in `ENC-5` UAT, deliberately not changed there

**What was measured**, on the appliance at `80fcacf`, radio active on FM (SDR / RTL-SDR):

- **One `StepFrequencyUpAsync` costs ~52 ms.** Five consecutive `POST /api/radio/frequency/up` calls
  measured 51.8-54.4 ms each; a `GET /api/health/version` on the same connection is 1.1-1.5 ms, so
  essentially all of it is the hardware call, not HTTP.
- **The tuner serializes.** Three parallel step requests completed in 158 ms — the same as three
  sequential (201 ms) within noise — so overlapping `StepRadioFrequencyAsync` batches queue at the
  device rather than racing. There is no state-corruption hazard here.
- **No audio distortion.** 1,664 tuner calls over ~94 s of continuous stepping produced **zero new
  PipeWire xruns** (output sink `ERR` 2 → 2, `Radio.API` 0 → 0) and one "missed callback deadline"
  warning attributed to a GC burst, during the *lighter* of the two runs. That was UAT check H2 and
  it passed.

**The consequence, which is a UX issue rather than a correctness one.** `ENC-5`'s remap put the
tuning tiers `(150 x2 / 80 x4 / 40 x8)` on the knob that actually tunes, so `TuningClamp = 8` became
reachable for the first time. A full 8-step detent therefore costs **~416 ms of sequential awaits**,
and `HandleTuningTurn` launches it fire-and-forget (`_ = StepRadioFrequencyAsync(...)`). Detents
arriving faster than 416 ms queue at the tuner, so **the dial keeps moving after the hand stops**.
Handoff §5.5's design target — "a hard flick crosses the FM band in ~0.6 revolutions" — is ~14
detents x 8 steps = ~112 steps = **~6 seconds** of tuning after the flick ends.

**Why `ENC-5` did not change it.** Nothing here is a defect in `ENC-5`'s code: this is the designed
acceleration meeting a slow tuner, and the row's job was to make the knob reachable, which it did.
Every available fix — coalescing overlapping batches, dropping queued steps when a newer detent
arrives, lowering `TuningClamp`, or making the step call cheaper — changes how tuning *feels* and
needs design input rather than a Builder's judgement inside a P0 row about a different knob.

**What a follow-up should consider**, in rough order of cost:
1. **Coalesce, don't queue.** If a step batch is in flight, fold a newly arrived delta into it rather
   than starting a second batch. Bounds the overshoot to one batch (~416 ms) regardless of spin speed.
2. **Ask why a step costs 52 ms.** For an SDR this is a retune of a software front end; 52 ms is
   suspicious for something that should be a register write plus a resample-chain flush. If it can be
   brought to single-digit ms the problem evaporates without any behaviour change.
3. **Only then** reconsider the tier values. They came from the handoff and match the cabinet's feel;
   they are the last thing to change, not the first.

## Two `RadioApiService` client/server contract bugs (found by `ENC-5`, deliberately not fixed there)

Both were found while mapping the radio surface for the SOURCE overlay. Neither is in `ENC-5`'s path, and
folding unrelated fixes into a P0 encoder row is how a reviewable PR stops being one. Both were confirmed
against **both halves** of the call, not inferred from one side.

**1. `GetPowerStateAsync` deserializes a DTO against an endpoint that returns a bare `bool`.**
`src/Radio.Web/Services/ApiClients/RadioApiService.cs:215` calls
`GetFromJsonAsync<RadioPowerStateDto>("/api/radio/power")`. The server
(`src/Radio.API/Controllers/RadioController.cs:449`) is `Task<ActionResult<bool>>` returning
`Ok(powerState)` — the body is the JSON scalar `true`/`false`, not an object. Deserializing a scalar into
`RadioPowerStateDto` throws, the method's `catch` swallows it and returns `null`, so **the call never
yields a power state and never reports why**. Fix is a one-line decision: return the DTO server-side, or
read a `bool` client-side. Pick one and delete the other shape.

**2. `SetEqualizerAsync` posts `{ preset }` against a server binding `Mode`.**
`RadioApiService.cs:187` posts `new { preset }`. The server (`RadioController.cs:310-318`) binds
`SetEqualizerModeRequest` and reads `request.Mode`, so the bound value is null, `Enum.TryParse` fails, and
the endpoint returns **400 with a "valid values are…" message the client discards** — `SetEqualizerAsync`
reads only `IsSuccessStatusCode` and returns `false`. The radio equalizer cannot be set from the Web client
at all, and the failure is silent to the user. Fix: rename the anonymous property to `Mode` (or add a
`[JsonPropertyName]`), plus a test that posts the client's real payload shape.

**Why they are grouped:** both are the same defect class — a hand-written payload on one side of an HTTP
boundary that nothing checks against the other side. A contract test over `RadioApiService`'s payloads
would have caught both.

---

## Encoder fault surfacing (ENC-12) — two things left open

**1. `SystemConfigPage` has no tab deep-linking, so the fault toast lands one tap short.** The
notification's `Click` navigates to `/system`, but the encoder card lives under **Integrations →
Rotary Encoders** and the page's tabs are `RadzenTabs` with no route parameter — so the owner arrives
on the page and still has to pick the tab. Fixing it means giving `SystemConfigPage` a route parameter
or query string (`/system?tab=integrations`) and seeding `SelectedIndex` from it, which is a change to
a page `ENC-8` had just rewritten and which nothing else needed, so it was left out rather than
smuggled in. The toast copy deliberately does not promise more than it delivers. Roughly an hour,
including the two other places that would then want to link straight to a tab.

**2. `MainLayout` has no bUnit coverage at all, and that is now load-bearing for three indicators.**
`tests/Radio.Web.Tests/Components/Layout/MainLayoutTests.cs` is a documented stub that renders nothing
— its own XML doc says Radzen plus JSInterop make the layout impractical to render — so **nothing under
`tests/` asserts `.topbar-mute-chip` (ENC-4a), `.phone-nav-fault` (bell surfacing) or
`.encoder-nav-fault` (ENC-12) in rendered markup.** *(Since 2026-10-06 the first is covered: `MainLayoutMuteChipTests` renders the layout and asserts `.topbar-mute-chip` per route. `GainPopoverService` was removed the same day.)* Each of those is a fault indicator whose whole job
is to be correct when nobody is looking at it.

The workaround so far has been to push every decision into a pure, unit-testable class
(`BellHealthRules`, now `EncoderFaultRules`) and leave the layout with branches that contain no logic.
That is worth keeping regardless, but it does not cover the wiring: a badge bound to the wrong property,
a missing `@if`, or a subscription that is never made would pass every test in the suite.

Making the layout renderable needs: a bUnit `TestContext` with `Services.AddRadzenComponents()`,
`JSInterop.Mode = JSRuntimeMode.Loose` (the pattern `EncoderHudTests` already uses), and test doubles
for the ~15 injected services — `SystemApiService`, `SourcesApiService`, `DevicesApiService`,
`AudioApiService`, `QueueApiService`, `AudioStateHubService`, `AudioStateStore`, `BellHealthService`,
`PhoneUnreadState`, `EncoderHudService`, `EncoderFaultAnnouncer`,
`DeviceDisplayStateService`, `RadioPanelToggleService`, and two `IOptionsMonitor<>`s. Most are concrete
classes rather than interfaces, so this needs either extracted interfaces or a real
`IServiceCollection` wired to stubs. Realistically a day, and it pays for itself the first time one of
the three indicators regresses silently.

**3. ~~The handoff's tier table puts the volume clamp in the hard-fault row only, and the code does
not.~~ RESOLVED 2026-09-03 by `ENC-16` — kept as the record of which side was wrong and why.**
The defect: `RotaryEncoderConfigVerifier.VolumeClampFor` returned the loose 6-unit clamp for
`Configured` and nothing else, so a *Degraded* console had volume-knob behaviour identical to one in
hard fault while ENC-12's Degraded toast told the owner only that the knobs *"may feel wrong"*.
ENC-12 correctly refused to reword spec-verbatim copy to match code and logged it here instead.

**The owner's decision was to relax the clamp**, on the reasoning that acceleration disagreeing is a
*feel* fault and tightening volume for it is the actual bug. `Degraded` and `Configured` now run the
normal ±6 clamp; `Unknown`, `Transient` and `HardFault` keep the tight ±2, which is exactly the set
where `wrap`/`reverse` are unverified or disagreeing. **No owner-facing copy changed** — both toasts
were written for this behaviour and are true of it for the first time. Encoder handoff §7.6 Rev 6
carries the clamp column the table never had.

⚠ **The non-obvious half, worth keeping:** this entry's own closing argument was that the loose clamp
*"almost certainly should not"* apply to Degraded, since a feel-field mismatch still means read-back
did not confirm the device's tiers. That is true, and the owner accepted it as a feel trade — but it
concealed a second case that is **not** a feel trade. `Classify(null, 3)` — the device never answered
at all — also returned `Degraded`, and that state confirms *nothing*, `wrap` and `reverse` included.
Relaxing the tier without moving that case would have handed the normal clamp to a device possibly
still on factory tiers. `ENC-16` moved it to `HardFault`, which is also the only tier whose copy tells
the owner volume is limited. **A tier used as a safety predicate has to mean one thing.**

**4. `AudioStateStore.NotifyAsync` awaits only the last subscriber of a multicast `Func<Task>`.**
`await handler.Invoke()` on a multicast delegate returns the task of the **final** subscriber only.
Every earlier subscriber's task is started and then dropped: it runs unobserved, its exceptions escape
the `try`/`catch` written to contain them, and the ordering the store appears to give — each broadcast
fully handled before the next is processed — holds for one subscriber and silently stops holding for
two. Pre-existing and long-standing, but **ENC-12 is the first code to give that singleton real
per-circuit subscribers**, so it is newly load-bearing: with two browsers open, two encoder broadcasts
arriving back to back can be handled concurrently by the first circuit. Fix:
`await Task.WhenAll(handler.GetInvocationList().Cast<Func<Task>>().Select(h => h()))` with per-handler
exception capture. It applies to the eight `Func<Task>` events routed through `NotifyAsync`, and the
same flaw is in the two typed events (`RadioStateChanged`, `SleepStateChanged`) that invoke themselves
directly. An hour, plus a test that subscribes twice and asserts both tasks were awaited.

---

## TTS seam — five deferrals that existed only in prose until 2026-09-03

**Status:** filed here for the first time. **Nothing below was fixed by the act of filing it.**
⚠ **Item 5 was added on 2026-09-04**, during `PHN-1c`'s pre-merge review, and was never in prose
anywhere — it was found by falsifying a test comment that claimed to have captured every logger in
the speech chain. Items 1-4 are as filed on 2026-09-03.
**Verified against the tree at `5e571b88`, i.e. after `TTS-9` (#548) removed eSpeak** — which closed
half of item 1 and left the rest standing. Line numbers below are post-`TTS-9`.

> ⚠ **Why this section exists.** `archive/design/plans/PHN-1c-event-playback-service-and-route.md` §4 item 5
> stated that items **1** and **2** below were already *"recorded in `docs/known-issues-and-future-work.md` with
> reproductions."* They were not — `git show --stat 34f73c7` touched only that plan and
> `docs/BUILDER_QUEUE.md`. That single sentence is what made two untracked deferrals look tracked. The
> plan has been corrected; this section is what makes the sentence true.

### 1. `TTSParameters` — a four-field default trap, of which `TTS-9` closed two

⚠ **Half of this was fixed while it was being filed, and the surviving half is the quieter half.**
As audited (at `01220d0c`) all four fields of `TTSParameters` were **non-nullable with type
initializers**, so `TTSFactory.CreateAsync`'s fallback chain could never fire for a caller who passed
any instance at all. **`TTS-9` (#548) made `Engine` and `Voice` nullable**, which fixes those two by
construction. **`Speed` and `Pitch` were left as `float` with `= 1.0f`, so the trap survives on them.**

Current state, `src/Radio.Core/Interfaces/Audio/ITTSFactory.cs:84-107`:

```csharp
public TTSEngine? Engine { get; init; }          // fixed by TTS-9
public string? Voice { get; init; }              // fixed by TTS-9
public float Speed { get; init; } = 1.0f;        // still traps
public float Pitch { get; init; } = 1.0f;        // still traps
```

`TTSFactory.CreateAsync` resolves them at
`src/Radio.Infrastructure/Audio/Services/TTSFactory.cs:77-80`:

```csharp
var engine = parameters?.Engine ?? ParseEngine(opts.DefaultEngine);
var voice  = parameters?.Voice  ?? opts.DefaultVoice;
var speed  = parameters?.Speed  ?? opts.DefaultSpeed;   // ?? unreachable
var pitch  = parameters?.Pitch  ?? opts.DefaultPitch;   // ?? unreachable
```

**On the last two lines the `??` can only fire when `parameters` itself is null**, because `float` is a
non-nullable member of a non-null instance. So a caller who passes *any* instance silently overrides the
configured `TTS:DefaultSpeed` and `TTS:DefaultPitch` with `1.0f` — even when the owner set them to
something else.

**Reproduction:** set `TTS:DefaultSpeed` to `1.4` in configuration, then call
`ITTSFactory.CreateAsync("hello", new TTSParameters { Voice = "en-US-News-K" })`. The synthesis runs at
speed `1.0`, not `1.4`, and nothing logs a discrepancy.

**Why this is smaller than it was, and still worth a row:** the pre-`TTS-9` version of this defect
swapped the *engine and voice*, which is audible immediately. Speed and pitch drift is subtle — it
sounds like the configured value never took, which is precisely the failure mode that gets misdiagnosed
as a broken settings page. It is also the same defect class `ENC-8a` and `TTS-10` exist for.

**Fix:** make `Speed` and `Pitch` nullable too, so "unset" is expressible for all four. ADR-029 §9.3 and
`PHN-1a` §4 flagged the whole record; `PHN-1c` declined it deliberately, because a nullable `Engine`
alone *looks* like a complete fix while being a quarter of one — an argument that now applies to the
remaining half.

⚠ **The new `/api/audio/events` route is NOT a way to reach this, and that is deliberate rather than
lucky.** `PHN-1c` shipped the first user-reachable caller that passes a non-null `TTSParameters`, and
`EventPlaybackService.AcquireSpeechAsync` fills **all four** fields explicitly from
`IOptionsMonitor<TTSOptions>` for exactly this reason — pinned by
`SpeechFillsAllFourTtsParametersFromConfiguration`, which was falsified during that PR (omitting
`Speed`/`Pitch` makes it fail with `Expected 1.14999998, Actual 1`). ⚠ That test only has teeth because its
fixture configures **non-default** speed and pitch; the shipped `1.0f` defaults are identical to the type's
own initializers, so a fixture using them would pass against a partially-filled instance and prove nothing.
Keep the non-default values if this test is ever rewritten. The live callers that *can* still hit the trap
are `SourcesController.PlayTTSEvent` and anything else constructing a partial `TTSParameters`.

### 2. `TTSFactory._cachedEngines` is never invalidated, so a key added in the UI needs a restart

`src/Radio.Infrastructure/Audio/Services/TTSFactory.cs:32,60-61`. `_cachedEngines ??=
DetectAvailableEngines()` is the **only** write to the field, and `TTSFactory` is registered **singleton**
(`AudioServiceExtensions.cs:334-335`), so the cache lives for the life of the process. **Unaffected by
`TTS-9`** — verified at `5e571b88`, which leaves lines 32 and 60-61 exactly as they were. With eSpeak
gone, both remaining engines are key-gated, so this is now the *only* thing standing between pasting a
key and the engine becoming usable.

⚠ **Be precise about what is stale, because the obvious phrasing is wrong.** Engine and voice
*selection* is **not** affected — `CreateAsync` reads `_options.CurrentValue` on every call. What is
frozen is **availability detection**: `DetectAvailableEngines` (`:259`) snapshots `_secrets.CurrentValue`
once (`:262`) and derives each `IsAvailable` from whether `GoogleAPIKey` (`:265`) / `AzureAPIKey` +
`AzureRegion` (`:276-277`) are non-empty. So an owner who pastes a Google or Azure key into the Secrets
page sees
`GET /api/sources/events/tts/engines` (`SourcesController.cs:17` + `:339`, reading at `:350`) keep
reporting that engine **unavailable**
until `radio-api` restarts — on an appliance that runs for weeks.

**Reproduction:** with no Google key configured, `GET /api/sources/events/tts/engines` reports Google
`isAvailable: false`. Paste a valid key into the Secrets page and save. Call the endpoint again — it still
reports `false`. Restart `radio-api` and it reports `true`, with no other change.

**Fix:** subscribe to `IOptionsMonitor<TTSSecrets>.OnChange` and clear the field, or drop the cache
entirely. `PHN-1c` §4 item 4 notes this is **one change** with that plan's §9.4 defect (a).

### 3. `TTSEventSource.Position` is never overridden, so every speech snapshot reports zero

`EventAudioSourceBase.Position` is `public virtual TimeSpan Position => TimeSpan.Zero`
(`src/Radio.Infrastructure/Audio/Sources/Events/EventAudioSourceBase.cs:31`). `AudioFileEventSource`
overrides it (`:93`); **`TTSEventSource` does not** — it overrides `Name`, `Type`, `Duration` and the
lifecycle methods only.

⚠ **This is deliberately pinned, and the pin is the hazard.** `PHN-1c`'s plan ships
`ASpeechSnapshotReportsPositionZeroForItsWholeLife`, which asserts the real behaviour rather than the
desirable one, and its "do not do this here" list names *"Override `TTSEventSource.Position`"* first. Once
that PR lands, **a scrubber rendered from `PositionAtBroadcast` sits at zero for the life of every spoken
message, with a green test saying that is intended.** Pinning is the right call for that PR; leaving the
consequence undiscoverable is not.

**Fix (belongs to the arc's PR 5, per the plan):** mirror `AudioFileEventSource` —
`_playbackService.GetPosition(Id) ?? TimeSpan.Zero`. Update the pin's name and reason in the same commit;
never delete it.

### 4. `TTSOptions.GenerationTimeoutSeconds` has never had a reader

Filed as punch-list **`TTS-10`** (P1, §4.4) rather than here, because the owner can edit it in the UI —
which makes it a settings-field-that-lies rather than a private code defect. Cross-referenced here so all
five TTS deferrals are findable in one place.

### 5. ✅ CLOSED by `TTS-11` (2026-09-05) — the TTS chain logged the utterance in full

**Status:** ✅ **fixed, shipped as `TTS-11`.** Filed 2026-09-04 as three log sites; the row shipped
**twelve**. Kept here rather than deleted, because the count is the lesson.

**What it was.** Since `LOG-11` the API's console sink carries Warning and above, and under systemd
the console *is* the journal — so `Information` lines go to the **file sink** instead
(`/opt/radio-console/logs/radio-*.txt`; `src/Radio.API/appsettings.json:17-18` sets
`"Override": { "Radio": "Information" }`). Every log line carrying spoken text therefore left a
plaintext copy at rest on an appliance in a family home, with `GET /api/system/logs` rendering it in
Settings → Logs one dropdown away.

⭐ **The row was filed for three sites. There were twelve, and the three worst were not among the
three filed.**

- `AnnouncementService.cs:40` logged the message **untruncated** — every other site clipped to 47 or
  50 characters — and it is the shared entry point for `NotificationsController` and for phone-call
  announcements.
- `SoundFlowMasterMixer.cs:101/117` logged `source.Name` from **generic mixer bookkeeping that has no
  idea it is holding speech**.
- `AudioController.cs:413` logged `GetActiveSources().Select(s => s.Name)` **at `Warning`** — found by
  an adversarial reviewer *during* the fix, and a strictly larger exposure than any of the other
  eleven, because Warning reaches journald **as well as** the file sink. It is reachable because
  `SourcesController.cs:655` adds a TTS source to the mixer and **nothing ever removes it**.

**The reframing, which is the durable part.** This was never three lines that each decided to log
text. It is **one property — `TTSEventSource.Name` is user content wearing a display name's clothes
— meeting a habit of logging payloads.** Any code that logs an `IAudioSource`'s `Name` is a leak,
present or future. The twelfth site proved exactly that, in the same cycle that fixed the first
eleven.

**The fix.** Two shapes, two remedies:

- **String-argument sites** take `Radio.Core.Utilities.LogSafeText.For(text)` → `txt:9f2ab41c/142`,
  the shape `GvMediaCache.MaskFor` already established (a literal prefix, 8 hex of SHA-256, a length).
- **`.Name` sites** drop the name and log `Type` + `Id`.

⚠ **`LogSafeText` is a correlation token, NOT a confidentiality boundary** — announcement text has a
small candidate space, so a short utterance's hash is recoverable by enumeration. Its XML doc says so
at length. **Do not "improve" that wording into a security claim.**

**What it bought.** Three sites used to truncate the same utterance at 50, 47 and not-at-all, so an
operator could not tell they were one event. A stable token makes that chain traceable for the first
time — the privacy fix made diagnosis *better*, not worse.

**Pinned by** `TTSEventSourceLogSafetyTests`, `TTSFactoryLogSafetyTests`,
`SoundFlowMasterMixerLogSafetyTests`, `AudioManagerDuckingLogTests`, the two API-side
`…LogSafetyTests`, and `LogSafetyLintTests` — the last being a regression lint over the known shapes,
which is explicitly **not** a proof of the property and says so in its own file.

⛔ **`NeitherTheTextNorTheRawMediaIdReachesAnyLogLineThisSeamWrites` was deliberately NOT widened.**
`TTSFactory` still constructs its own `HttpClient`, so a real factory cannot run offline and that
harness still cannot observe the wider property. The honest name stays; the property is delivered
instead by the tests above, which drive the real types. **When a harness cannot observe a property,
the fix is a harness that can, not a name that sounds like one.**

---

## Phone-number logging — CLOSED by PHN-5 (the heading's "seven sites" figure is corrected below)

**Status:** ✅ **CLOSED by `PHN-5`, 2026-09-05.** Every site below is masked with
`LogSafeText.ForPhone`, every contact name is deleted from its log line, and
`LogSafetyLintTests` now enforces `phoneNumber` **globally with no per-file exemption** — which is
possible only because there is nothing left to exempt. The heading, the table and the tier argument
are **preserved verbatim below** rather than rewritten, in this section's own house style: a reader
arriving from the `TTS-11` PR should land on the correction, not on a figure that quietly moved.
Found by the `TTS-11` sweep, 2026-09-04/05, and deliberately not folded into it; recommended tier at
the time was **P2 with a hard gate**.

⚠ **THE COUNT WAS WRONG TWICE, AND BOTH ERRORS ARE THE SAME ERROR.** The heading says *seven sites*
and the last bullet corrects it to *nine*. **The real figure is eleven, across seven files and three
assemblies.** The arithmetic, done against the table as it stands:

- The table has **seven rows but names eight sites** — row three is `PhoneContactLookupService.cs:78,
  96`, which is two lines in one cell. So *"seven"* counted rows, not sites.
- The *"nine"* correction then added the two later finds (`GvTrunkApiService.cs:94`,
  `ContactResolutionService.cs:173`) to the **row** count rather than the site count. 8 + 2 = **ten**,
  not nine — the correction inherited the very miscount it was correcting.
- The eleventh is **`PhoneContactLookupService.cs:90`**, which this section discusses in prose (point
  2 below: *"`:87-90` already masks"*) and never counts. That line masked the **number** and printed
  `contact.Name` **in clear**, so calling it "already masks" is what kept it out of the inventory. It
  was a leak, and it is the one a test checking only the number would have passed straight over.
- ⚠ **`PhoneCallIntegrationService.cs:127` was NOT missing** — it is row four. It is named here only
  because a later hand-off listed it as one of the two uncounted sites; the table is right and that
  claim was wrong.
- **Seven files, not six**: `PhoneContactLookupService.cs`, `PhoneCallClient.cs`,
  `PhoneCallIntegrationService.cs`, `PhoneHubService.cs`, `GvTrunkApiService.cs`,
  `PbapApiService.cs`, `ContactResolutionService.cs`. The `PHN-5` plan says *"six files"* throughout
  and that figure is wrong in the same direction as the two above. The section's own *"seven files"*
  at the last bullet was correct; only its site count was not.

⚠ **The `Radio.Web` question this section could not settle is now settled, and the answer is worse
than its cautious reading.** The tier argument says of `PhoneHubService.cs:82` that *"whether it
pushes one is NOT VERIFIABLE FROM THIS REPO"*, and proposes checking
`/opt/radio-console/logs/radio-*.txt`. **That path could never have found it**: `radio-*.txt` is
`Radio.API`'s file sink, and `:82` is a `Radio.Web` line, which writes to `logs/web-*.txt`. The
sink that actually mattered was neither — `src/Radio.Web/appsettings.json`'s Console sink carries
**no `restrictedToMinimumLevel`** while `Radio.API`'s is restricted to Warning in code
(`Radio.API/Program.cs:48-53`), so under systemd every `Information` line in `Radio.Web` reaches
`journalctl -u radio-web`. `CLAUDE.md`'s *"the journal carries Warning and above"* is a statement
about `Radio.API` only. The note now lives beside the sink it describes, in
`src/Radio.Web/appsettings.json`'s `Serilog` comment.

**Two things `PHN-5` deliberately did NOT fix, filed here with their evidence:**

1. **The `PhoneIntegration:Enabled` asymmetry — verified, and worse than previously claimed.**
   `PhoneIntegrationOptions.Enabled` (`src/Radio.Core/Configuration/PhoneIntegrationOptions.cs`,
   default `false`) has **exactly one reader in all of `src/`**: `PhoneCallIntegrationService`'s
   `ExecuteAsync`, which returns early on `if (!opts.Enabled)`. `PhoneContactLookupService` and
   `PhoneCallClient` both inject `IOptionsMonitor<PhoneIntegrationOptions>` and read only
   `ContactsApiBaseUrl` / `HubUrl` and the reconnect delays. **`Radio.Web` never binds the section at
   all** — the only `PhoneIntegration*` symbols in that project are its own `…StatusDto` /
   `…ConfigDto` API models — and `PhoneHubService.StartAsync()` is called unconditionally from
   `Radio.Web/Program.cs` as a top-level statement inside no `if`. Fixing it means choosing between
   binding a second options section into `Radio.Web`, minting a `RotaryPhone:Enabled`, or gating that
   unconditional hub start. All three are **behavioural** — they change whether `radio-web` connects
   to the RotaryPhone hub at boot — and the choice is a config-surface decision belonging to the
   owner, not to a logging fix. ⭐ The order is right this way round: once nothing leaks, whether an
   ungated path runs is a *functionality* question rather than a *privacy* one.
2. **`src/Radio.API/Controllers/IntegrationsController.cs:215-223` reports `Enabled = true`
   unconditionally.** Verified: the `Ok(new { Enabled = true, … })` fires whenever
   `IPhoneIntegrationService` resolves from DI, which it always does — `AddPhoneIntegration` is
   registered unconditionally at `AudioServiceExtensions.cs:257`. The method already holds
   `IOptions<PhoneIntegrationOptions>` two lines above (`:212-213`) and uses it **only** for
   `HubUrl`, so reading `.Enabled` from it is a one-word fix. Not done here: a wrong answer in a
   status endpoint is its own defect class, not a PII leak.

---

**⬇ Everything below this line is the original filing, preserved as written.**

| Site | Level | Leaks |
|---|---|---|
| `src/Radio.Infrastructure/External/PhoneContactLookupService.cs:62` | **Info** | full number **and** the contact's display name |
| `src/Radio.Infrastructure/External/PhoneContactLookupService.cs:102` | ⚠ **Warning** | full number — survives every log-level tightening, `LOG-11`'s included |
| `src/Radio.Infrastructure/External/PhoneContactLookupService.cs:78, 96` | Debug | full number |
| `src/Radio.API/Services/PhoneCallIntegrationService.cs:127` | Info | `"Incoming call from {callerName}"`, where `callerName` falls back to the **raw number** |
| `src/Radio.Infrastructure/External/PhoneCallClient.cs:128-129` | Info | full number **and** caller name |
| `src/Radio.Web/Services/Hub/PhoneHubService.cs:82` | Info | full number |
| `src/Radio.Web/Services/ApiClients/PbapApiService.cs:104` | Debug | full number |

⚠ **The last three were missed by the original sweep**, which was scoped to `Radio.API`'s logging
config. **`Radio.Web` is a separate service with its own sink and was outside it entirely.** Scope any
row at **seven sites across five files**, not the four across two that `TTS-11` plan §6.1 recorded.

**Why this is a different row rather than a bigger `TTS-11`:**

1. **Different data class.** Phone numbers and contact names are PII about *third parties*; utterance
   text is content the household authored.
2. **Different idiom — this is the load-bearing one.** `PhoneContactLookupService.cs:87-90`
   **already masks**, as `$"***{phoneNumber[^4..]}"`, three lines below `:78` which does not. So the
   remedy here is *"apply the local idiom the file already contains, consistently"* — **not** *"adopt
   `LogSafeText`"*. Folding it in would have put two competing masking schemes in one PR.
3. **Different exposure profile**, because of the Warning-level line.

**Tier argument, against `archive/handoffs/HANDOFF-GA-PUNCH-LIST.md` §1:**

- **Not P0.** None of (a) wrong or dangerous on day one, (b) embarrassing in front of people,
  (c) unrecoverable without a laptop, (d) the substrate other verification rests on, (e) permanent at
  install.
- **Not P1.** ⚠ **THE ARGUMENT THAT STOOD HERE WAS TRUE OF FOUR ROWS AND WAS APPLIED TO ALL SEVEN.
  Corrected 2026-09-05; the row may still be P2, but not for the reason written.** *Preserved
  verbatim, because the half that holds is still the argument for those four rows:* **"Verified dead
  on a stock box:** `src/Radio.API/appsettings.json` ships `"PhoneIntegration": { "Enabled": false }`,
  and the only consumer of `PhoneContactLookupService` is `PhoneCallIntegrationService` — a
  `BackgroundService` that returns at `:44` when `!opts.Enabled`. **Nobody hits it today."**
  **What is wrong with it is its scope, not its content.** That chain retires exactly the rows in
  `Radio.Infrastructure` and `Radio.API` — `PhoneContactLookupService.cs:62`/`:78`/`:96`/`:102`,
  `PhoneCallClient.cs:128-129` and `PhoneCallIntegrationService.cs:127`. **It cannot reach
  `PhoneHubService.cs:82`, and that row is the reason this correction exists.** That site is in
  **`Radio.Web`, a separate process with its own configuration and its own sink**:
  `StartAsync` (`:51`) reads **one** config key — `RotaryPhone:HubUrl` at `:66`, with a hardcoded
  `http://radio:5004/hub` fallback — and the word `Enabled` appears **nowhere in the file**. Its only
  two guards are re-entrancy (`:53` the connection lock, `:61` the null check), neither config-driven.
  `Program.cs:652-653` does `_ = phoneHub.StartAsync()` as a top-level statement inside no `if`, and a
  failure to connect starts a retry loop that never gives up. **So there is no flag anywhere in this
  repo that switches `:82` off**, and it fires at **Information with an unredacted number** the moment
  RotaryPhone pushes an `IncomingCall`. ⚠ **Whether it pushes one is NOT VERIFIABLE FROM THIS REPO** —
  it depends on the service at `radio:5004` — so the honest statement is *"we do not know that this
  line is dead,"* not *"it is live."* **The same objection applies to `PbapApiService.cs:104`**, also
  `Radio.Web`, also outside the flag.
  ⭐ **The reusable half: this document already knew, four paragraphs above, that `Radio.Web` is a
  separate service outside the API's config** — that is exactly what the ⚠ note at the top of this
  section says, and it was written in the same pass. The tier argument was then reasoned as though one
  flag governed all seven rows. **A premise can be correctly recorded and still not be carried three
  paragraphs down**, which is why the test this project applies is *does the claim name a file someone
  opened* rather than *is the claim written down somewhere near*.
- **P2 with a hard gate — the tier survives, on a narrower and differently-shaped argument.** The four
  API-side rows are latent behind `PhoneIntegration:Enabled` and are P2 on the preserved reasoning
  above. The three `Radio.Web` rows are **not gated at all**; they are P2 on a *different* ground —
  the exposure is a log line on a box the owner alone administers, which fails every P0 test and does
  not meet P1's *"a real defect a user will hit"* either, since no user encounters a log file. ⚠ **But
  the gate can no longer be stated as one sentence, and stating it as one was the defect.** It must
  close before `PhoneIntegration:Enabled` ever ships `true` — that part stands, and `:102` at Warning
  is still its strongest argument. **It must ALSO close, independently, if the `Radio.Web` half is
  ever confirmed live**, and nothing in this repo can confirm it. ⬆ **Moves to P1 the moment anyone
  observes an `Incoming call from` line in `/opt/radio-console/logs/radio-*.txt` on the appliance** —
  that is a one-command check (`grep -c 'Incoming call from' /opt/radio-console/logs/radio-*.txt`) and
  it is named here so the next person settles it rather than re-deriving the argument.
- ⚠ **The inventory is also short by two, both found 2026-09-05 and both in `Radio.Web`.**
  **`src/Radio.Web/Services/ApiClients/GvTrunkApiService.cs:94`** logs a raw dialled number at
  **`LogError`** — `_logger.LogError(ex, "Failed to dial {Number} via GV Trunk", number)` — which is
  the **highest level of any site in this section**, above the `:102` Warning line the gate argument
  leans on, and therefore reaches journald as well as the file sink. **`src/Radio.Web/Services/ContactResolutionService.cs:173`**
  logs a raw number at Debug and is injected into the live `/phone` texts surface. So the heading's
  *"seven sites"* is **nine sites across seven files**; the heading is left as written and corrected
  here rather than silently re-titled, because "seven" is the figure the `TTS-11` cycle recorded and a
  reader arriving from that PR should land on the correction rather than on a number that quietly moved.
- ⚠ **This section overlaps `## 15` (2026-09-02, *Priority: Medium*), which covers the same
  `PhoneContactLookupService` lines from the `PHN-1b` pass and is not cross-referenced from here.**
  Two independent filings of one defect is the shape `TTS-11` was promoted to a row for. Reconciling
  them is a Planner pass, not an edit to make in passing.

---

## `GvMediaClient.BuildVoicemailUri` — an accepted security residual

**Status:** accepted; honest in the method's own comment; filed for completeness.

`src/Radio.Infrastructure/External/GvMediaClient.cs:154-168`. The method defends against an id that walks
**out** of the media prefix: `Uri` compresses dot segments, so an id of `".."` turns
`/api/gvbridge/voicemail/../audio` into `/api/gvbridge/audio` — same host, different route — and
`Uri.EscapeDataString` leaves `".."` untouched because both characters are unreserved. The
`AbsolutePath.StartsWith(VoicemailPathPrefix)` check refuses that, pinned by
`ADotDotIdIsRefused_BecauseUriCompressionWalksItOffTheRoute`.

**The residual:** a **single** `"."` collapses to `/api/gvbridge/voicemail/audio` — a different route, but
still *under* the prefix, so the prefix check passes. **Only `EventPlaybackRequest.ValidateMediaId`
refuses it**, and `BuildVoicemailUri` deliberately does not rely on that validator, which is the whole
reason it compares rather than asserts.

**Impact is low and should not be overstated — and the honest reason is narrower than "callers validate".**
`BuildVoicemailUri` has exactly one caller (`GvMediaClient.cs:81`, inside `FetchAsync`), and `FetchAsync`
has **no production caller at all** at `194fce01` — the route that will reach it is `PHN-1c`, unshipped. When
it lands, `EventPlaybackRequest.ValidateMediaId` allow-lists the id to `[A-Za-z0-9._~-]` with `"."` and
`".."` explicitly rejected, in front of it. So this is a defence-in-depth gap in a method deliberately
written to hold *without* that validator — not a live hole, and not yet an exercised path either.

**Fix, if taken:** reject any path segment equal to `"."` or `".."` inside `BuildVoicemailUri` itself, or
compare against the full expected path rather than its prefix.

---

## `RotaryEncoderOptions` — a stated hand-off that evaporated, recorded so it is not later read as lost work

**Status:** ✅ **no work is owed.** This entry exists only to close a dangling plan reference.

`ENC-2` (#504) deliberately did **not** replace `RotaryEncoderOptions`' flat fields with the per-encoder
shape its punch-list row asks for. Its commit message says so plainly:

> *DELIBERATELY NOT DONE: replacing RotaryEncoderOptions' eight flat fields with the per-encoder shape,
> which the row also lists. ... **The swap belongs with ENC-11**, where the values start meaning something.*

**`ENC-11` shipped (#508 / #509 / #510) without it, and nothing recorded that.** What happened instead is
that `ENC-8` introduced **`RotaryEncoderDesignedConfig`**
(`src/Radio.Infrastructure/Platform/Input/RotaryEncoderDesignedConfig.cs`, #527) as the single source of
truth for the designed table plus the owner's per-knob overrides — *"one object, three consumers ... the
bytes pushed, the bytes flashed, and the rows the Settings page renders."* That is a **better** answer than
widening `RotaryEncoderOptions`, and it is why the swap is no longer wanted.

`RotaryEncoderOptions` therefore still holds its **seven** settable fields (`Enabled`, `VendorId`,
`ProductId`, `DevicePath`, `PollIntervalMs`, `VolumeStepPercent`, `ReconnectDelayMs`) plus the
`SectionName` const — the "eight" in `ENC-2`'s message counts the const. All seven have readers; none is
a settings-field-that-lies. **Functionally fine. Do not "finish" the swap.**

---

## BT capture follow/refuse (`AUD-10` + `AUD-11`) — seven things deliberately not done

**Status:** filed 2026-09-25 by the Builder shipping `AUD-10` + `AUD-11` as one PR
(`fix/aud-10-follow-the-bt-node`). None is a stub; each is a decision not to widen that PR.

1. **USB capture falls back to the first enumerated device** (`USBAudioSourceBase.cs`, AUD-11 plan
   `C-167`). ✅ **Already a queue row — `AUD-13`.** Listed here only so the AUD-11 plan's §6.1 pointer
   resolves.
2. **`capture-{i}` device ids are enumeration indices** (`SoundFlowDeviceManager`, persisted as
   `AudioPreferences:CurrentInput`). **Latent** — no capture-open path reads the persisted id; the only
   consumer is `DevicesController`. A note, not a defect; recorded so it is not "discovered" again.
3. **Dropping `node.autoconnect` in favour of explicit `pw-link` links** (AUD-11 plan §6.2). Held in
   reserve, **not rejected**: it is the next move only if the box session shows WirePlumber 0.4.17
   ignoring `node.dont-reconnect` (the stream still lands on `alsa_input…analog-stereo` after a pause).
4. **A periodic peer audit** (AUD-11 plan §6.3). The audit runs once per bind (initial acquisition and
   every AUD-10 re-bind). A timer would mean a `pw-link` subprocess on a schedule on a box where
   subprocess churn correlates with audible distortion. **Justified only by a wrong binding observed
   WITHOUT a preceding node removal** — that would be a new row.
5. **An explicit BlueZ transport `Acquire` over D-Bus** (AUD-10 plan §7). The shipped re-bind rests on
   PipeWire re-acquiring the transport when something links the recreated node (read from source,
   `media-source.c`, not measured). **If the box session shows the stream linked to the new serial but
   the transport stuck at `pending`, this is the next candidate.**
6. **The phantom disconnect and phantom eviction** seen in the same 2026-09-25 window (AUD-10 plan §6)
   and the open-loop resampler ratio (`AUD-15`). Not touched. The two phantoms are filed as
   **`AUD-30`** and **`AUD-31`** (PR #662).
7. **The registry listener does not notice a PipeWire daemon restart** (review of `97b6b4e`, MEDIUM).
   It registers no core `error`/disconnect listener, so after `systemctl --user restart pipewire`
   without a radio-api restart, `IsHealthy` stays `true`, the Plan B scrape stays off, and no registry
   event arrives again. The 30 s parked probe (`LinuxBluetoothService`) is the only re-bind left — too
   slow for the ~4 s life of a recreated node. **Not new** (the listener was dead before this PR), but it
   matters now that the listener is the primary path.
   - **What's needed:** a `pw_core_events` listener on `_core` via the same
     `pw_proxy_add_object_listener` (`pw_core_add_listener` is a macro, like `pw_registry_add_listener`);
     on the core `error` event that signals disconnection (⚠ believed to be `id == PW_ID_CORE`,
     `res == -EPIPE` — **unverified**, check `src/pipewire/core.c` before relying on it), set
     `IsHealthy = false`, restart the chain,
     and let `EnsureRescanLoopRunning` fall back meanwhile. Must be proven on the box by restarting
     PipeWire with nothing playing.
   - **Mitigation today:** the standing BT recovery procedure already restarts radio-api after any
     PipeWire/WirePlumber restart (memory `feedback_bt_audio_recovery_sequence`), which rebuilds the
     listener. The gap is an *unplanned* daemon restart.
   - **Priority:** P2 — file as a row if a PipeWire restart is ever seen without a radio-api restart.

---

## 1. Bluetooth AVRCP Volume Sync — Windows

**Status:** Linux fully implemented; Windows still stubbed
**Added:** 2026-02-11 (Phase 3 of audio-latency-research-and-fixes)
**Updated:** 2026-02-12 — Linux implementation complete
**Priority:** Low — Linux (Pi target) is done; Windows is dev-only

### What's Implemented (Linux)

Bidirectional AVRCP volume sync via BlueZ `MediaTransport1` D-Bus interface:
- `LinuxBluetoothService.AttachMediaTransportAsync()` — attaches to `MediaTransport1` when A2DP transport appears
- `OnTransportPropertiesChanged()` — fires `VolumeChanged` event when phone volume changes
- `SetDeviceVolumeAsync()` — sets BlueZ volume (0-127) via D-Bus property
- `AudioStateUpdateService` — subscribes to `VolumeChanged`, syncs to `MasterVolume`, and pushes console volume changes back to the BT device

### What's Needed — Windows

Windows stub (`WindowsBluetoothService`) still needs implementation using NAudio CoreAudioApi:

```csharp
// NAudio CoreAudioApi — find the BT audio endpoint
using NAudio.CoreAudioApi;
var enumerator = new MMDeviceEnumerator();
var btEndpoint = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
    .FirstOrDefault(d => d.FriendlyName.Contains(btDeviceName));
float volume = btEndpoint.AudioEndpointVolume.MasterVolumeLevelScalar; // 0.0-1.0
```

**Gotchas:**
- Must live in `src/Radio.Bluetooth.Windows` (the Windows-TFM project since `ARCH-2`) — NAudio.CoreAudioApi requires Windows
- The BT endpoint may not appear immediately after `AudioPlaybackConnection.Open()`
- `MMDeviceEnumerator` is COM — must be created on an STA thread
- The endpoint may change if the user switches BT codecs (SBC→AAC)

---

## 2. Radio Device Switching (API)

**Status:** Validates request, returns device info, does not switch
**Added:** 2026-02-11 · **Revised:** 2026-09-30 (`AUD-16`)
**Priority:** None today — `RTLSDRCore` is the only radio device type, so there is nothing to switch to

### What Exists

| File | What's There |
|------|-------------|
| `Radio.API/Controllers/RadioController.cs` | `POST /api/radio/devices/select` — validates device type, checks availability via `_radioFactory.IsDeviceAvailable()`, returns `RadioDeviceInfoDto` with `IsActive = false`. Any type other than `RTLSDRCore` (including the removed `RF320`) is unavailable and returns 400. |

### What's Needed

Nothing while the RTL-SDR is the only tuner. This becomes work only if a second radio device type is
added: the controller would then need `AudioManager.GetOrCreateSourceAsync(AudioSourceType.Radio)` to
build the selected type via `IRadioFactory.CreateRadioSource(deviceType)`.

**Gotchas (for that future second type):**
- `AudioManager`'s `_sourceCache` is keyed by `AudioSourceType`, and every tuner reports `AudioSourceType.Radio`. Switching device type requires evicting and disposing the cached source.

---

## 3. RF320 Radio Software Control — removed

**Status:** Closed 2026-09-30 by `AUD-16` (owner ruling D-D). The Raddy RF320 USB radio source
(`RadioAudioSource`), its config surface and the `external/RaddyRF320BT` submodule were deleted, so there
is no RF320 stub left in the code. The section number is kept so references to later sections stay valid.

---

## 4. TTS Audio Cache

**Status:** Cache key computed, lookup not implemented
**Added:** 2026-02-11
**Priority:** Low — TTS is used infrequently (announcements, alerts)

### What Exists

| File | What's There |
|------|-------------|
| `Radio.Infrastructure/Audio/Services/TTSFactory.cs:91-102` | Computes `cacheKey = $"{engine}_{voice}_{text.GetHashCode()}"`, sets `isCached = false` always, increments cache hit/miss metrics |

### What's Needed

1. Define a cache directory (e.g., `./data/tts-cache/`)
2. On synthesis, save the audio stream to `{cacheDirectory}/{cacheKey}.wav` (or `.mp3`)
3. On lookup, check if `{cacheDirectory}/{cacheKey}.wav` exists and return it
4. Add TTL-based cleanup (similar to `AlbumArtCacheService` pattern — SHA256 content-addressed, 7-day TTL)
5. Consider cache invalidation when voice settings change

**Gotchas:**
- `text.GetHashCode()` is not deterministic across .NET processes/versions — use SHA256 of the text instead
- Cache should include voice parameters (speed, pitch) in the key, not just engine+voice+text
- Audio format should match what the TTS source expects (PCM WAV at engine sample rate)

---

## 5. Kiosk Mode (Fullscreen Browser)

**Status:** COMPLETE — running on the Ubuntu x64 appliance's 1920x720 touch panel
**Added:** 2026-02-13

The kiosk is a Chrome window on a dedicated profile, launched by the single definition in
`deploy/debian-x64/kiosk/bin/radio-kiosk-launch` and installed by `deploy/debian-x64/kiosk/setup-kiosk.sh`.
See [deployment.md](deployment.md) and `CLAUDE.md` § Deployment for how it runs, how the deploy relaunches
it, and its gotchas (`--password-store=basic`, never `pkill -f chrome`). The original Raspberry Pi /
Chromium / 1920x576 plan that stood here is obsolete and was removed.

---

## 6. Google Cast Custom Web Receiver — Low-Latency Streaming

**Status:** COMPLETE — registered, deployed, and tested with DirectChannel streaming
**Added:** 2026-02-16 (Phase 11.2 Cast latency reduction)
**Priority:** Medium — eliminates 10-15s Cast buffering delay; code-side changes already reduce ceremony from ~15s to ~8s

### What Exists

| File | What's There |
|------|-------------|
| `docs/receiver.html` | Complete CAF Custom Web Receiver with low-latency buffer config (deployed via GitHub Pages) |
| `Radio.Core/Configuration/AudioOutputOptions.cs` | `GoogleCastOutputOptions.ApplicationId` — configurable app ID (default: `CC1AD845`) |
| `Radio.Infrastructure/Audio/Outputs/GoogleCastOutput.cs` | Uses `_options.ApplicationId` for all `LaunchApplicationAsync()` calls |
| `Radio.API/appsettings.json` | `AudioOutput.GoogleCast.ApplicationId` setting |

### How the Custom Receiver Reduces Latency

The Default Media Receiver (CC1AD845) has a hardcoded 10-15 second audio prefill buffer. For live radio streams, this creates unacceptable delay. The custom receiver uses CAF (Cast Application Framework) with:

- `initialPlaybackWatermark = 0.2` — start playback after just 200ms of buffered audio (vs 10-15s default)
- `resumePlaybackWatermark = 0.5` — resume after rebuffer with only 500ms
- `disableIdleTimeout: true` — keeps receiver alive for continuous streams
- `StreamType.LIVE` already enforced by our sender code

### Step-by-Step Setup

#### Step 1: Host `receiver.html` on HTTPS

Google Cast requires the receiver URL to be served over HTTPS. The simplest free option is GitHub Pages:

1. In your GitHub repo, go to **Settings → Pages**
2. Under "Source", select **Deploy from a branch**
3. Choose the `main` branch and `/deploy/cast-receiver` folder (or push `receiver.html` to a `docs/` folder on `main` if your repo structure requires it)
4. Click **Save** — GitHub will deploy to `https://<username>.github.io/<repo>/receiver.html`
5. Verify the URL loads in a browser — you should see a dark page with "Radio Console" text

Alternative: If GitHub Pages doesn't suit your setup, any static HTTPS host works (Firebase Hosting free tier, Netlify, Cloudflare Pages, etc.).

#### Step 2: Create a Google Cast Developer Account

1. Go to the [Google Cast SDK Developer Console](https://cast.google.com/publish/)
2. Sign in with your Google account
3. Pay the **one-time $5 registration fee** (non-refundable)
4. **Important**: The email address cannot be changed after account creation — use the account you want to own this long-term

#### Step 3: Register the Custom Receiver Application

1. From the Developer Console, click **Add New Application**
2. Select **Custom Receiver**
3. Fill in the form:
   - **Name**: `Radio Console` (displayed briefly while the receiver loads on Cast devices)
   - **URL**: Your HTTPS receiver URL from Step 1 (e.g., `https://yourname.github.io/RTest/receiver.html`)
   - **Relay casting**: Leave **disabled** (not needed for local network streaming)
   - **Audio-only devices**: **Enable** — this allows Cast to audio-only devices like speakers and smart displays in audio mode
4. Click **Save**
5. **Copy the Application ID** shown (e.g., `A1B2C3D4`) — you'll need this for configuration

#### Step 4: Register Your Cast Device for Testing

Unpublished apps only work on devices whose serial numbers are registered in the console.

1. In the Developer Console, click **Add New Device**
2. Find your Chromecast's serial number:
   - **Chromecast/Chromecast Audio**: Printed on the back of the device, or:
     - Open the Google Home app → tap your device → tap the gear icon → scroll to "Cast firmware version" area where serial is shown
   - **Android TV / Google TV**: Settings → System → About → Status → Serial number (use the **Cast serial number**, not hardware serial)
   - **Smart speakers/displays**: Open the Google Home app → tap your device → gear icon → scroll to serial number
3. Enter the **serial number** and a **description** (e.g., "Living Room Chromecast")
4. Click **OK**
5. **Wait 15 minutes** for registration to propagate
6. **Reboot your Cast device** — unplug power, wait 10 seconds, plug back in
7. The device status in the console should change to **"Ready for Testing"**

#### Step 5: Configure Radio Console to Use the Custom Receiver

Update `appsettings.json` (or the Pi's deployed config) with your new Application ID:

```json
"AudioOutput": {
  "GoogleCast": {
    "ApplicationId": "A1B2C3D4"
  }
}
```

Replace `A1B2C3D4` with the actual ID from Step 3. Then restart the Radio.API service.

#### Step 6: Verify It Works

1. Start Radio.API and Radio.Web
2. Open the Web UI → go to the Cast/Output section
3. Select your Cast device and connect
4. Play any audio source — audio should start on the Cast device within **1-3 seconds** instead of the 10-15 second delay with the default receiver
5. If something goes wrong, revert `ApplicationId` to `"CC1AD845"` to fall back to the default media receiver

#### Step 7: Publish (Optional)

Once tested and working, you can publish so the app works on **all** Cast devices without serial number registration:

1. In the Developer Console, click **Edit** on your application
2. Fill in the required listing details:
   - **Category**: Music & Audio
   - **Title**: `Radio Console` (≤50 chars)
   - **Description**: `Low-latency audio streaming for Radio Console` (≤80 chars)
   - **Icon**: Upload a 512×512 PNG icon
3. Click **Save**, then **Publish**
4. The app becomes available to all Cast devices worldwide (takes a few minutes to propagate)

### Gotchas

- **HTTPS required**: Cast receivers must be served over HTTPS. `http://` URLs are rejected by the Cast SDK.
- **Test device registration**: Unpublished custom receivers only work on devices registered in the Cast SDK Console. After registering, **reboot the Chromecast** for the change to take effect.
- **Registration propagation**: New app IDs can take 5-15 minutes to propagate to Cast devices after registration.
- **CAF v3 only**: The receiver uses CAF v3 (`cast_receiver_framework.js`). Do not use the deprecated v2 receiver SDK.
- **Fallback**: If the custom receiver has issues, revert `ApplicationId` to `"CC1AD845"` to use the default media receiver (with higher latency).

---

## 7. Google Cast — WebSocket + Web Audio API (Sub-500ms Latency)

**Status:** Researched & tested — blocked by mixed content policy
**Added:** 2026-02-19
**Priority:** Low — current MP3 approach (~3-10s latency) is acceptable for music; this only matters for intercom/doorbell use cases

### Concept

Replace the standard CAF media pipeline (`<audio>` element) with a fully custom receiver that:
1. Connects back to the C# app via WebSocket
2. Receives PCM audio chunks wrapped in 44-byte WAV headers
3. Decodes via `AudioContext.decodeAudioData()`
4. Schedules playback via `BufferSource.start()` with a tiny jitter buffer (~100ms)

This bypasses Chrome's 10-20s buffering entirely, achieving sub-500ms theoretical latency.

### What Would Be Needed

**C# Server Side:**
- WebSocket server (e.g., Fleck or `System.Net.WebSockets`) on a LAN port
- Audio capture in small chunks (50-100ms) from the existing `TappedOutputStream`
- Each chunk wrapped in a 44-byte WAV header (RIFF + fmt + data)
- Custom Cast namespace messages to send the WebSocket URL to the receiver

**Custom Receiver (JavaScript):**
- `AudioContext` + `decodeAudioData()` for chunk decoding
- Jitter buffer with scheduled playback via `BufferSource.start()`
- WebSocket reconnection logic
- No CAF media player — fully custom audio pipeline

### Why It's Blocked

**Mixed content policy** prevents the HTTPS-served receiver from connecting to local LAN servers:

| Protocol | Result | Notes |
|----------|--------|-------|
| `ws://` (plain WebSocket) | **BLOCKED** | Chrome 92 on Cast devices enforces mixed content. No TCP connection attempted. |
| `wss://` (self-signed cert) | **BLOCKED** | Chrome rejects self-signed certs from HTTPS context. No TLS handshake attempted. |

Both were tested on 2026-02-19 with a TCP/TLS listener on the Pi (port 9999) — zero connections received in 120s for each test.

### Possible Workarounds

1. **Trusted CA certificate** — Use Let's Encrypt with a real domain (e.g., via DuckDNS) pointing to the LAN IP. The receiver would connect to `wss://radio.duckdns.org:8080/audio`. Requires: domain registration, cert renewal automation, DNS configuration.

2. **Cast custom message channel** — Route audio data through the Cast SDK's custom namespace messaging (`urn:x-cast:com.radioconsole.audio`). This stays within the Cast protocol and avoids mixed content entirely. Downsides: message size limits, higher overhead, unknown latency characteristics for binary audio data.

3. **HTTP-served receiver** — Google Cast technically requires HTTPS for registered receivers, but some older Chromecast firmware may accept HTTP. Not reliable and not future-proof.

### Current Approach (For Reference)

The existing HTTP MP3 streaming approach achieves ~3-10s latency:
- Server delivers MP3 at ~1.1x real-time via throttled HTTP progressive download
- Custom receiver (`docs/receiver.html`) forces `play()` after 3s buffer
- `maxAheadSeconds=10` provides deep buffer for stable playback
- `lagSeconds=5` gives initial burst on connection

This is adequate for music playback and significantly simpler than the WebSocket approach.

---

## 8. Google Cast — Pre-loaded Event Sounds (Zero-Latency Alerts)

**Status:** Not implemented — documented for future use
**Added:** 2026-02-19
**Priority:** Low — only relevant if TTS/alert sounds need instant Cast playback

### Concept

Pre-load static audio files (doorbell, phone ring, TTS announcements) on the Cast receiver at startup. When the C# app needs to play an alert, it sends a lightweight JSON message via the Cast custom namespace — the receiver plays the pre-loaded audio instantly (no buffering, no streaming).

### What Would Be Needed

**Custom Receiver Changes:**
```javascript
// Pre-load sounds into browser memory
const sounds = {
  doorbell: new Audio('https://your-server.com/sounds/doorbell.mp3'),
  alert: new Audio('https://your-server.com/sounds/alert.mp3')
};
Object.values(sounds).forEach(s => s.load());

// Listen for custom namespace messages
const NAMESPACE = 'urn:x-cast:com.radioconsole.alerts';
context.addCustomMessageListener(NAMESPACE, (event) => {
  const msg = JSON.parse(event.data);
  if (sounds[msg.sound]) {
    sounds[msg.sound].currentTime = 0;
    sounds[msg.sound].play();
  }
});
```

**C# Sender Changes:**
- Add a custom namespace channel to the Cast connection
- Send JSON trigger messages: `{"sound": "doorbell"}`
- Sound files must be hosted on HTTPS (same server as receiver, or any HTTPS CDN)

### Gotchas

- Sound files must be served over HTTPS (same mixed content restriction)
- Pre-loading too many large files increases receiver startup time
- `new Audio()` + `.load()` may not work on all Cast device types (smart speakers vs Chromecast)
- The existing `AudioFileEventSource` in our pipeline handles event sounds locally — this would be an additional output path specifically for Cast devices

---

## 9. Queue UI — Deferred Features from /queue Page Removal

**Status:** Partially implemented — drive selector and path entry added; drag-reorder still deferred
**Added:** 2026-03-02
**Updated:** 2026-03-02 — Drive selector + path entry implemented in `FileBrowserDialog`
**Priority:** Low — current home-page `QueueHistoryPanel` + `FileBrowserDialog` covers primary use cases

### What Was Removed

The dedicated `/queue` page had several features not carried over:

1. **Drag-reorder queue items** — The QueuePage had a toggle for drag-and-drop reordering using `MudDropContainer`. The `QueueHistoryPanel` does not support drag reorder. The API endpoint `POST /api/queue/move` exists and works.

2. ~~**Drive selector**~~ — **IMPLEMENTED** in `FileBrowserDialog` location dropdown. Loads drives via `GET /api/files/drives`, supports browsing absolute paths via `GET /api/files?absolutePath=X`.

3. ~~**Custom path entry + virtual keyboard**~~ — **IMPLEMENTED** as editable path bar in `FileBrowserDialog`. Click the edit icon to enter an absolute path, press Enter to navigate.

### What's Still Needed

- **Drag-reorder**: Add `MudDropContainer` to `QueueHistoryPanel` queue list, wire up `QueueApiService.MoveItemAsync(fromIndex, toIndex)`. CSS for `.queue-item-draggable` / `.queue-item-dragging` already exists in `design-system.css`.

### Gotchas

- Drag-and-drop in MudBlazor requires `MudDropContainer` + `MudDropZone` with explicit item tracking — the queue index changes after each move, so refresh from API after each reorder
- Touch drag on the kiosk needs `touch-action: none` on draggable items

---

## 10. Rotary Encoders — Pico HID Report Format Verification

**Status:** ✅ **RESOLVED by `ENC-1` (2026-09-02) and verified on the live device. Kept as the record of what was
assumed, because the assumption was wrong in every particular.**
**Added:** 2026-03-03 · **Closed:** 2026-09-03

> ⚠ **Everything in "What Needs Verification" below is the 2026-03-03 *guess*, and it is superseded.** It is struck
> through rather than deleted so that a reader who finds the old 8-byte layout quoted somewhere else can see it was
> retired deliberately. **The real format:** Input Report **`0x01`** carries a **36-byte payload** (37 bytes on the
> wire including the report id), not 8 — `RotaryEncoderDecoder.PositionPayloadSize = 36`,
> `src/Radio.Infrastructure/Platform/Input/RotaryEncoderDecoder.cs:23`. Pre-accumulator firmware sends a **21-byte**
> payload (`LegacyPositionPayloadSize`, `:26`) and positions/buttons parse identically in both. The device reports
> **free-running movement accumulators**, not per-report deltas, so the decoder differences successive samples — and
> **the first report after any connect is a baseline, not an input** (`:53-60`), or an outage's worth of accumulated
> movement arrives as one delta on the volume knob. VID/PID `0xCAFE`/`0x4005` were confirmed correct. Two further
> reports exist that this section never anticipated: `0x02` (config — **106-byte payload, 107 on the wire**,
> `ENC-2`) and `0x04` (diagnostics). ⚠ **This tree has no `0x04` decoder** — `HidRotaryEncoderService.cs:962`
> says so explicitly — so any claim about that report's field layout has to be sourced to the RotaryUsb repo
> rather than to anything here.
>
> **Also worth correcting in the table below, precisely:** the flag **still gates** the hosted service —
> `RotaryEncoderHostedService.cs:39-46` returns early when `RotaryEncoder:Enabled` is false — so *"gated by
> `RotaryEncoder:Enabled`"* is still literally true. What `ENC-0` changed is its **default and meaning**: it
> defaults to `true` and is an escape hatch for switching off a misbehaving encoder, so **presence, not
> configuration, decides** whether the knobs do anything. And the udev rule is no longer something to add by
> hand: it ships as `deploy/common/99-rotaryusb-encoder.rules`.

### What Exists

| File | What's There |
|------|-------------|
| `Radio.Infrastructure/Platform/Input/HidRotaryEncoderService.cs` | HID reader, report parsing, event firing |
| `Radio.Infrastructure/Platform/Input/RotaryEncoderActionRouter.cs` | Maps encoder events → volume/tune/source/viz |
| `Radio.API/Services/RotaryEncoderHostedService.cs` | BackgroundService, gated by `RotaryEncoder:Enabled` |
| `Radio.Core/Configuration/RotaryEncoderOptions.cs` | VID=0xCAFE, PID=0x4005, step sizes |

### What Needs Verification

~~The HID report format is **assumed** based on typical KY-040 Pico implementations:~~ **(all three lines below
are the retired guess — see the banner above for the measured format)**
- ~~**Bytes 1-4**: signed encoder deltas (`sbyte` per encoder)~~ — actually free-running **accumulators**, differenced
  by the host
- ~~**Byte 5**: button bitmask (bit N = encoder N)~~
- ~~**Report size**: 8 bytes~~ — actually **36-byte payload / 37-byte report** (21-byte payload on legacy firmware)

**On first hardware connection:**
1. Enable logging, connect Pico, verify report bytes match assumed format
2. Adjust `ParseReport()` if the actual Pico firmware uses different byte offsets
3. Verify VID/PID match (`0xCAFE`/`0x4005` are TinyUSB defaults — may differ)
4. Linux: add udev rule `SUBSYSTEM=="hidraw", ATTRS{idVendor}=="cafe", ATTRS{idProduct}=="4005", MODE="0666"` for hidraw access

### Gotchas

- The Pico firmware is a separate project — both sides may need adjustments
- HidSharp on Linux needs hidraw permissions (udev rule or running as root)
- Encoder direction (CW = positive/negative) depends on wiring — may need to negate delta

---

## 11. Phone Call Integration — RotaryPhone Hub Protocol Verification

**Status:** Code implemented, hub protocol assumed
**Added:** 2026-03-03
**Priority:** High — must verify when RotaryPhone server is first available

### What Exists

| File | What's There |
|------|-------------|
| `Radio.Infrastructure/External/PhoneCallClient.cs` | SignalR client connecting to RotaryPhone hub |
| `Radio.Infrastructure/External/PhoneContactLookupService.cs` | REST client for contacts API |
| `Radio.API/Services/PhoneCallIntegrationService.cs` | BackgroundService orchestrating ring + TTS |
| `Radio.Core/Configuration/PhoneIntegrationOptions.cs` | Hub URL, ring sound path, priorities |

### What Needs Verification

**SignalR hub contract** (assumed):
- Hub URL: `http://radio:5004/hub`
- Server method: `CallStateChanged(string state, string phoneNumber)` — may also send caller name as 3rd param
- State values: `"Ringing"`, `"InCall"`, `"Ended"`, `"Idle"` — lenient parser handles variants

**Contacts REST API** (assumed — ⚠ **the assumption was wrong**, found by `PHN-14`, 2026-10-03):
- ~~Endpoint: `GET {baseUrl}/api/contacts/lookup?phone={number}`~~ — RotaryPhone never had it. Its
  `ContactsController` maps `GET /api/contacts/{id}`, so `lookup` was read as an id and every lookup 404'd: the
  announcement's RotaryPhone fallback never answered. `PhoneContactLookupService` now reads the list,
  `GET {baseUrl}/api/contacts` (`[{ "id", "name", "phoneNumber", … }]`), and matches it locally.

**On first integration:**
1. Start RotaryPhone server, check actual hub URL path
2. Verify `CallStateChanged` method signature matches (param count, types)
3. Verify contacts API response shape
4. Test ring sound file exists at configured path (`media/sounds/phone-ring.wav`)
5. Provide a placeholder ring sound WAV

### Gotchas

- PhoneCallClient registers two `CallStateChanged` overloads (2 and 3 params) for resilience
- The call state parser is lenient (`"ringing"`, `"ring"`, `"incoming"` all map to Ringing)
- If RotaryPhone server isn't running, the client logs a warning and retries with backoff — no crash

---

## 7. Sleep Mode — Rotary Encoder Wake/Sleep Button

> ⭐ **2026-09-28 — `ENC-22` ships a knob-only panel power-off, off by default.** The blocker below still
> stands for *touch* and for GNOME's own blanking; what changed is that the knob path it describes as
> "a single point of failure in the only remaining wake path" was built deliberately, with safety rules in
> place of the missing second path (never dark without a connected encoder; power on when the encoder is
> lost, at start-up, and in `ExecStopPost=`). It drives Mutter `PowerSaveMode` from a separate
> `PanelPowerService`, not the ScreenSaver-route `SetDisplayPowerAsync` the sections below refer to —
> that method was removed. Current behaviour: `docs/integrations.md` §1, *Panel power-off in sleep*.
> The rest of this section is the historical record.

**Status:** ⚠ **CORRECTED 2026-09-02 by the `ENC-15` gate result — the previous status overclaimed in two
ways.** (1) It said *"Display DPMS control implemented … in `SleepService`"*; the display-power calls at
`SleepService.cs:164-168` and `:198-199` are **commented out**, so nothing in the running service turns the
panel off today. (2) It named `org.gnome.ScreenSaver SetActive` as the DPMS control; that route **does not
reach DPMS-off** — see the recovery section in `docs/integrations.md` §1 and the full write-up at
[`archive/uat/2026-09-02-enc15-touch-wake-gate/REPORT.md`](../archive/uat/2026-09-02-enc15-touch-wake-gate/REPORT.md).
Sleep/wake as a *UI state* works; **panel blanking does not ship** and this section is the record of why.
**Added:** 2026-03-16
**Priority:** Medium for the encoder wake integration. ⛔ **Blanking itself: do not implement** — see the
blocker below.

### ⛔ Blocker — the panel has no usable wake path, measured on the box

`ENC-15` set out to confirm that touch could wake a blanked panel. It cannot, and the reason is
structural rather than a configuration problem:

- **The touchscreen is powered by the panel.** When the panel powers down the touch controller leaves the
  USB bus (`usb 3-1: USB disconnect` about a second after the blank, re-enumerating about a second after
  the unblank). There is no input device left to generate a touch event, at any layer.
- **The rotary encoder is not a compositor input device.** `cafe:4005` exposes `/dev/hidraw3` and **zero
  evdev nodes**, so it cannot reset the GNOME idle timer or wake a blank by itself. A knob wake works only
  if `radio-api` reads hidraw and *itself* issues the unblank — **making that service a single point of
  failure in the only remaining wake path**, which is precisely the condition under which somebody most
  wants the screen back.

That is one application-mediated wake path, not the two the design assumed. Blanking therefore stays off.
**What has not been tested is panel-firmware wake-on-touch** — a panel that watches its own digitizer while
powered down. If that exists on this hardware the conclusion changes; a confirmatory script was staged at
`/tmp/enc15-touchtest.sh` (note `/tmp` does not survive a reboot).

### What's Implemented

- `SleepService` (Radio.API) pauses audio, mutes, and broadcasts via SignalR. ⚠ **The display-power half is
  commented out** — the service does not blank the panel.
- Web UI power button (`power_settings_new` icon in MainLayout topbar) triggers sleep
- Wake via API call (`POST /api/system/sleep { sleep: false }`), or by touching the screen while it is still
  **lit** (the JS idle-dimmer dims in-page; it does not blank the panel). Touch on a *blanked* panel is a
  different case and does not work — see the blocker.

### What's Needed — Rotary Encoder

When rotary encoders are integrated via `RotaryEncoderActionRouter`:
1. **Sleep trigger:** Long-press (or dedicated button press) on a rotary encoder should call `ISleepService.EnterSleepAsync()`
2. **Wake trigger:** Any rotary encoder event (press or turn) while sleeping should call `ISleepService.WakeAsync("rotary-encoder")` BEFORE processing the encoder action. ⚠ This is an **application-mediated** wake, not a hardware one — it only functions while `radio-api` is running and reading hidraw.
3. **Implementation:** In `RotaryEncoderActionRouter`, check `ISleepService.IsSleeping` at the top of each event handler. If sleeping, call `WakeAsync` and consume the event (don't pass it through as a source change or volume adjustment)
4. ✅ **The wake latch was a real defect here, and `ENC-6` fixed it.** `TryWakeFromSleep` called `WakeAsync` fire-and-forget and returned true, so with a 10 ms poll several more events arrived and were silently discarded before `IsSleeping` flipped. It is replaced by a sleep gate that consults `ISleepService.WakeState` and takes a synchronous claim through `TryClaimWake()`; a fast spin now loses one detent rather than every detent that arrives before the browser leaves `/sleep`.

### Code Pointers

- `src/Radio.API/Services/SleepService.cs` — sleep/wake logic; display-power calls present but commented out
- `src/Radio.Infrastructure/Platform/Input/RotaryEncoderActionRouter.cs` — encoder event routing
- `src/Radio.Core/Interfaces/ISleepService.cs` — interface

### Gotchas

- GNOME ScreenSaver D-Bus requires the desktop session user (`mmack`) and session bus address — Radio.API runs `sudo -u mmack DBUS_SESSION_BUS_ADDRESS=... gdbus call`
- ⚠ **`org.gnome.ScreenSaver SetActive false` is a no-op when the panel is held down by DPMS rather than by the screensaver** — a state observed on this box, with `GetActive=(false,)` while `dpms=Off`. The control that works in both states is `org.gnome.Mutter.DisplayConfig PowerSaveMode`, set to `0`. The recovery commands, in the order to try them, are in `docs/integrations.md` §1.
- An earlier revision of this section warned that *"`SetActive(true)` may not reliably wake the display"*. `SetActive(true)` **blanks**; `SetActive(false)` wakes. The real unreliability is the DPMS/screensaver split above.

⚠ **There are two sections numbered 7 in this file** — *Google Cast — WebSocket + Web Audio API* and
this one. `SleepService`'s class remarks point at **this** one. Renumbering is deliberately not done
here: it would churn every cross-reference in the file for a cosmetic gain, and the ambiguity is now
recorded rather than latent.

**`ENC-6` (2026-09-02) shipped the sleep/wake half and left the blanking half withdrawn.** Sleep is
now a three-state model — `Awake` / `Ambient` / `Standby`, in `Radio.Core.Interfaces.ConsoleWakeState`
— derived from `IsSleeping` plus a new `IsSleepScreenVisible` that the `/sleep` page reports about
itself. Nothing in that work turns the panel off, and nothing should: the two dark states in
Designer Rev 5 §8.2 are withdrawn with the blanking half.

### ⚠ `IsSleepScreenVisible` does not survive an API restart — open follow-up from `ENC-6`

**Deliberately not fixed on `ENC-6`; recorded here so it is not rediscovered as a new bug.**
`_isSleepScreenVisible` and the wake claim are in-memory fields on `SleepService`. If `radio-api`
restarts while the kiosk is parked on `/sleep`, the new process boots with the flag `false`, so
`WakeState` reads `Awake` while the browser is still showing the clock — which silently reinstates
exactly the defect `ENC-6` fixed, until something re-reports.

**Nothing re-reports on its own.** `Sleep.razor.OnAfterRenderAsync` fires once per component
lifetime, and `Radio.Web` is a separate process whose circuit survives an API restart untouched, so
the page has no reason to render again. `MainLayout` only corrects the flag when the user navigates
back through it. **This matters because every deploy restarts `radio-api`**, and the deploy relaunches
the kiosk onto Home rather than `/sleep`, so the common case self-corrects — but an API crash or a
manual `systemctl restart radio-api` overnight does not.

A second, related exposure: the claim taken by `TryClaimWake()` is released by the browser confirming
it left the route. If the `SleepStateChanged(false)` broadcast that drives that navigation is ever
lost — this box is WiFi-only — the claim stays set, `WakeState` reads `Awake`, and further knob
turns dispatch for real against overlays that live in `MainLayout` and are therefore not on screen
under `/sleep`'s `EmptyLayout`. A screen tap self-heals it; a knob-only interaction does not.

**Both are closed by the same mechanism:** a periodic re-report from `Sleep.razor` (the page already
runs a 60 s drift timer that could carry it), or a `Reconnected` hook on `AudioStateHubService`
re-asserting visibility. `SleepService.SetSleepScreenVisible` was made **edge-triggered** on `ENC-6`
specifically so that such a heartbeat can be added without wiping an in-flight wake claim.

## 12. GV (Google Voice) Messages — Durable Read-State, Send & Auth Seams

**Status:** PR1 foundation + PR2 voicemail surface + PR3 texts surface + PR4 durable mark-read shipped (DTOs, read client, status poll, `/phone` unified Messages feed with call rows + voicemail rows + inline player + new-arrival path + **text thread rows interleaved into the feed** + master-detail conversation + bubbles + ~~compose/new-recipient composer~~ + **durable read-state via GV write-through**). ⛔ **SMS send is not flagged off — it is DELETED** (`PHN-4` / `D31`, 2026-09-05). The `RotaryPhone:Gv:SendEnabled` key no longer has a reader in this repo. **Mark-read is now durable (GV write-through, ADR-024)** behind `RotaryPhone:Gv:MarkReadEnabled=false`. RotaryPhone's routes are **shipped** and dark behind their own `GVBridge:EnableMarkRead=false`, so lighting it up is a **two-side config flip** (theirs first), not a build wait. The inter-service auth gate remains deferred.
**Added:** 2026-06-20 (GV Messages PR1 — Foundation + IA shell); updated 2026-06-20 (PR2 — Voicemail surface).
**Updated:** 2026-06-21 (GV Messages PR3 — Texts surface reconciled onto PR2; texts wired into the `FeedItem` projection as `FeedKind.Text`, send + new-recipient composer flag-gated, on-screen entry reuses the existing global virtual keyboard); 2026-06-21 (PR4 — durable read-state: GV mark-read routes wired, unified `ReadStateChanged` event, idempotent reconciler).
**Priority:** Medium — read experience (incl. durable read-state) ships today behind flags.

> ⛔ **SEND IS NOT DEFERRED WORK. IT IS REFUSED WORK — owner decision `D31` (2026-09-05), punch list §7.**
> Read this before anything below that describes send as pending. `/phone` is a **read surface**; SMS sending is
> never turned on. **`PHN-4` (2026-09-05) deleted the send path outright** — the composer, the new-recipient mode,
> `GvBridgeSendService`, its four exception types, its DI registration, and the `SendSmsRequest`/`SendSmsResponse`
> DTOs listed under *What's Implemented* below. The conversation pane now renders the amber
> **`Replies are turned off.`** pill in the compose slot. **`GV-5` is PARKED 🚫.**
> **This section's phrase *"one config flip + the endpoint" is now false*** and is kept only so the correction is
> legible. [ADR-028](decisions/2026-07-30-gv-sms-send-contract.md) is the surviving record of the wire contract and
> is the reconstruction path if `D31` is ever reversed.
> ⚠ **What is NOT affected:** mark-read (`GV-6`) is a different flag on different routes, and the `Text back`
> quick action below is a *read-surface* entry point that D31 does not settle either way.

### What's Implemented (PR1)

- DTOs: `VoicemailItemDto`/`VoicemailListDto`, `SmsMessageDto`/`SmsThreadDto`/`SmsThreadListDto`/`SmsThreadMessagesDto`, `GvDirection` helper (`src/Radio.Web/Models/ApiModels.cs`). ⚠ `SendSmsRequest`/`SendSmsResponse` were here and are **deleted by `PHN-4`** (`D31`).
- `GvBridgeApiService` read methods: voicemail list/item, SMS threads/messages (`src/Radio.Web/Services/ApiClients/GvBridgeApiService.cs`). ⚠ The **absolute audio-URL builder** that was here is **deleted by `PHN-2`** — Radio.API fetches the recording itself now (ADR-029 D3).
- `PhoneHubService.GvSmsReceived` / `GvVoicemailReceived` push events on the existing `/hub` connection.
- `GvBridgeStatusService` — single ~10s `/api/gvbridge/status` poll → reconnecting banner + (future) Send gate.
- `RotaryPhoneAuthHandler` — header seam, OFF.
- `PhoneUnreadState` — UI-local unread sum surfaced to the topbar `/phone` pill.
- `PhoneMessagesPanel` — unified feed shell (segmented filter + call rows + detail pane + reconnecting banner).

### What's Implemented (PR2)

- `VoicemailRow` + `VoicemailPlayer` components (`src/Radio.Web/Components/Pages/`) — row (chip + unread dot + caller + transcript-preview + duration) and inline accordion player. ⚠ **`PHN-2` rewrote the player.** As shipped in PR2 it was an HTML5 `<audio>` element bound to the absolute `radio:5004` URL, with a Range-backed scrubber driven from `wwwroot/js/voicemail-player.js` and a 502 audio-error state. It is now a **remote control** for `POST /api/audio/events`: no `<audio>` element, the console fetches and plays the recording on the audio engine, and the transport renders the server's snapshot. Only `fractionFromEvent` survives in the JS, because tap-to-seek needs the scrubber's rendered geometry.
- Unified-feed `FeedItem`/`FeedKind` projection in `PhoneMessagesPanel` — interleaves calls + voicemail by timestamp under **All**; single-stream under **Voicemail**. **PR3 (texts) extends this projection** (add `FeedKind.Text` + project threads; the shape is intentionally trivial to extend).
- `GvVoicemailReceived` new-arrival path in `PhonePage` — prepend + animate row, calm `NotificationSeverity.Info` toast only (never modal, never pauses audio per the hard rule), badge ++.
- Mark-heard on the voicemail-open path — opening a voicemail flips it heard (optimistic) + decrements the badge. **PR4 made this durable** (see below): the optimistic flip is now a presentation-only bridge to the authoritative GV write-through.

### What's Implemented (PR4 — durable read-state, ADR-024)

- **GV mark-read routes wired** (`GvBridgeApiService`): `MarkVoicemailReadAsync` → `POST /api/gvbridge/voicemail/{id}/read`, `MarkSmsThreadReadAsync` → `POST /api/gvbridge/sms/threads/{threadId}/read`. Body `{ "isRead": true }`; both return the updated DTO (`VoicemailItemDto?` / `SmsThreadDto?`). `200`→DTO, `404`→null (item gone), `502`/non-2xx→null but the caller keeps the optimistic flip. **No client-side auto-retry** — one attempt per user action. Gated on `RotaryPhone:Gv:MarkReadEnabled=false`.
- **Unified `ReadStateChanged` event** on the existing `/hub` (`PhoneHubService.ReadStateChanged`, payload `ReadStateChangedDto { Kind, Id, ThreadId, IsRead, ChangedAtUtc }`). Defensive: unknown `Kind` ignored at Debug. RotaryPhone broadcasts **unconditionally, including back to the originator**.
- **Idempotent reconciler** (`ReadStateReconciler`, plain unit-tested class) keyed by `(id-or-threadId + isRead)` — the mark route's returned DTO, the echoed broadcast, and the 502-deferred reconcile all collapse to one badge state with no flicker (no-op when already in state).
- **No local read-state store** — list endpoints' `isRead`/`hasUnread` are source-of-truth on (re)load. The GV-2 `_locallyHeard` / GV-3 `_locallyReadThreads` seeding was removed; the per-circuit optimistic flip is presentation-only and is never replayed onto fresh list data.
- **Single write path** for voicemail mark-read: `PhonePage.OnVoicemailHeard` (the player bubbles via `OnHeard`; it no longer calls the route directly). **No unread toggle** (ADR-024 §6).

### What's Needed / Deferred

1. **Durable read-state — SHIPPED behind `MarkReadEnabled` (PR4 / ADR-024).** "heard"/"read" now persists to Google Voice via GV write-through; Google is the single source of truth and RadioConsole keeps no local read-state store. **RotaryPhone's side is shipped too** (no longer owner-HELD): `GvVoicemailController.MarkRead`, `GvSmsController.MarkThreadRead`, and the unconditional `ReadStateChanged` broadcast all exist, with route templates matching our call sites verbatim. **Both sides are dark by config only** — theirs `GVBridge:EnableMarkRead=false`, ours `RotaryPhone:Gv:MarkReadEnabled=false` — so lighting up is a **two-side config flip, not a build wait**: flip theirs first, confirm the routes stop returning the dark rejection, then set `RotaryPhone:Gv:MarkReadEnabled=true` in `appsettings.Production.json` (deploy overwrites `appsettings.json`). Until both are flipped the routes are never called and read-state is per-circuit optimistic only (re-derived from `isRead`/`hasUnread` on the next list load). Missed-call badging remains UI-local (owner decision 2).
   - **Behavior while our flag is off:** the optimistic flip is no longer replayed onto refetched lists (the GV-2/GV-3 `_locallyHeard`/`_locallyReadThreads` seeding is gone by design — ADR-024 §2). So hearing a voicemail and then pressing **Refresh** in the same session restores the unread marker, because we never wrote the read through. Lists reload only on initial load, the explicit Refresh button, and error-retry — no background poll refetches them — so this is the full extent of the difference. It resolves the moment both flags are on.
   - **Deferred (informational, not blocking) — unread support:** their `GVBridge:AllowMarkUnread` is `false`, so `isRead:false` returns `400 unread_unsupported`; our UI never sends `false` and the toggle stays hidden (ADR-024 §6). One UI change if unread is ever wanted, no contract change.
   - **Deferred (informational, not blocking) — path (b), phone→kiosk LIVE push:** RotaryPhone's poller-flip fast-follow. Until it ships, externally-originated reads (phone/GV-web) reconcile on our **next list refresh / poll**, not as an instant push. The SAME `ReadStateChanged` handler covers both — no GV-4-side change when it lands.
   - ~~**Constraint to hold:** keep the voicemail audio endpoint **unauthenticated** (ADR-022 §8.1) — the native `<audio src>` cannot send the auth header.~~ ✅ **DISSOLVED by `PHN-1b`, and finished by `PHN-2`.** The constraint existed only because the BROWSER fetched the recording. Radio.API fetches it server-side through `GvMediaClient`, which attaches `X-RotaryPhone-Auth` itself, and `PHN-2` removed the `<audio>` element entirely — so the endpoint is free to require the header and there is nothing to ask RotaryPhone for ([`CROSS-REPO-HANDOFFS.md`](queue/CROSS-REPO-HANDOFFS.md) § Cross-repo handoffs #3).
2. **GV SMS send** — **built in PR3, flagged off** via `RotaryPhone:Gv:SendEnabled=false`. The whole compose/reply + new-recipient write path (optimistic → sending → sent → failed-with-preserved-text, 429/in-flight/degraded guardrails) is implemented behind `GvBridgeSendService` (`src/Radio.Web/Services/ApiClients/GvBridgeSendService.cs`); `SendAsync` throws `SendNotAvailableException` until the flag flips. **`POST /api/gvbridge/sms/send` has now SHIPPED on RotaryPhone** (dark behind their `GVBridge:EnableSmsSend=false`), so the endpoint is no longer the blocker — but **do not flip `RotaryPhone:Gv:SendEnabled` until the response shape is reconciled.** The shapes have diverged: ours is `SendSmsResponse(SmsMessageDto? Message, string? Error)` (still marked **provisional**); theirs is `SendSmsResponse(bool Queued, string Code, string? ThreadId, string? Error, SmsMessageDto? Message)`. `Message`/`Error` still bind by name, so this fails *quietly* rather than loudly — we silently drop **`Queued`** and the **`Code`** taxonomy (`queued` | `invalid_number` | `rate_limited` | `auth_unavailable` | `upstream_error` | `timeout` | `send_disabled` | `error`) that `GvBridgeSendService`'s 429/degraded guardrails need to distinguish a retryable rate-limit from a hard failure. Their dark response is `409` + `Code:"send_disabled"`. Needs its own queue row.
3. ~~**On-screen text entry — reuses the EXISTING global virtual keyboard.**~~ **OBSOLETE — `PHN-4` deleted both fields.** The compose message field and the new-recipient field were ordinary `<input>`s that the app-wide keyboard (`wwwroot/js/virtual-keyboard.js`, loaded in `App.razor`) auto-showed on focus, with the recipient field opting into the numeric layout via `data-keyboard="numeric"`. **`/phone` now has no text input at all, so the keyboard never appears there.** It still serves its other surfaces, and `window.virtualKeyboardInterop.show(element)` / `.hide()` is unchanged.
   ⚠ **The `data-keyboard` attribute has zero consumers in `src/` as of `PHN-4`, and `virtual-keyboard.js` was deliberately NOT changed.** `detectInputMode` (`:326-347`) reaches the numeric layout by **four** routes, and `data-keyboard` is only the first: `type="number"`, `inputmode="numeric"`, `inputmode="decimal"`, and a RadzenNumeric `.rz-spinner` wrapper all still resolve to it, with ~60 live call sites in `SystemConfigPage.razor` alone plus `RadioPage.razor` and `RadioControlPanel.razor`. **So the numeric layout is NOT orphaned — only the two-line `data-keyboard` opt-in branch is currently uncalled**, and it is a generic seam of a shared component rather than phone-specific machinery. Earlier notes (including [ADR-029's §11.5 aside](decisions/2026-08-03-gv-audio-through-engine.md)) say the numeric layout's *caller count* drops to zero; that is true only of the attribute, not of the layout.
4. **`RotaryPhoneAuthHandler`** — header (`X-RotaryPhone-Auth`) injected only when `RotaryPhone:Gv:AuthKey` is non-empty; empty today (LAN-only no-auth posture). One place to flip on when the inter-service auth gate ships (ADR-022 §8.1). The `GvBridgeSendService` typed client carries this handler too, so send authenticates the moment the gate flips. **GV-4 mark-read routes ride the same `RotaryPhone:Gv:AuthKey` seam** — the `/api/gvbridge/*` prefix gate auto-covers the two POST routes; no new auth key (ADR-024 §7).
   - ~~**Gotcha:** a native `<audio>` element CANNOT send the auth header…~~ ✅ **Moot since `PHN-2`: there is no `<audio>` element.** The remaining live concern is the opposite one and it is an operational hazard rather than a design constraint — `GvMedia:AuthKey` and RotaryPhone's `InterServiceAuthKey` are two halves of one secret in two `appsettings.Production.json` files the deploy does not re-seed, and a divergence surfaces only as `MediaUnauthorized` on the panel. Runbook in `docs/integrations.md`.
5. **Voicemail player Call back / Text back quick actions** — deferred (owner decision 3). The `VoicemailPlayer` carries a `@* fast-follow … *@` marker where these belong. Call back routes through the existing phone dial path; Text back opens/creates the GV text thread for the caller (the PR3 texts surface is now in place to host it). No UI shipped yet.

### Code Pointers

- `src/Radio.Web/Services/ApiClients/GvBridgeApiService.cs` — read methods + audio-URL builder + **PR4 durable mark-read** (`MarkVoicemailReadAsync` / `MarkSmsThreadReadAsync` → the two `POST .../read` routes; 200→DTO, 404→null, 502→null-keep-optimistic, no retry; flag-gated). **GV-8:** `GetSmsThreadMessagesAsync` is the one read method that returns `GvResult<T>` rather than `T?`; the others still return `T?` because their callers already handle `null` correctly (the thread list keeps its last good list and toasts).
- `src/Radio.Web/Services/ApiClients/GvResult.cs` — **GV-8** outcome type (`Success` / `HttpError` / `Timeout` / `Transport` / `Malformed`, plus `StatusCode` and RotaryPhone's `error`/`code` discriminator). Exists because collapsing every failure to `null` let a 502 render as an empty conversation (UAT F-1). **GV-6 adopts this same type** for the two mark-read methods — the two rows share the idiom, not the PR (see [`ORDERING-NOTES.md`](queue/ORDERING-NOTES.md) § Dependency / ordering notes).
- `src/Radio.Web/Services/ReadStateReconciler.cs` — **PR4** idempotent `(id-or-threadId + isRead)` reconciler (the ADR-024 §9 invariant; plain unit-tested class, no Blazor dep).
- `src/Radio.Web/Services/Hub/PhoneHubService.cs` — **PR4** `ReadStateChanged` event on the existing `/hub` (defensive Kind guard), alongside `GvVoicemailReceived` / `GvSmsReceived`.
- `src/Radio.Web/Services/ApiClients/GvBridgeSendService.cs` — **PR3 flagged send seam** (the only write path; 4 typed exceptions + in-flight/429/degraded guardrails).
- `src/Radio.Web/Components/Pages/PhoneTextsPanel.razor` — **PR3** thread list + conversation. ⚠ **The compose bar and new-recipient composer were deleted by `PHN-4`**; the compose slot now holds the `Replies are turned off.` pill. There is no `GvBridgeSendService` any more.
- `src/Radio.Web/Components/Pages/MessageBubble.razor` — **PR3** inbound/outbound bubble + status glyph.
- `src/Radio.Web/wwwroot/js/phone-texts.js` — **PR3** auto-scroll-to-bottom helper for the conversation pane.
- `src/Radio.Web/Components/Pages/VoicemailRow.razor` / `VoicemailPlayer.razor` — voicemail row + inline player (PR2).
- `src/Radio.Web/wwwroot/js/voicemail-player.js` — **reduced by `PHN-2` to `fractionFromEvent` alone.** The HTML5 `<audio>` attach/play/pause/seek/event bridge is gone; what survives converts a tap's `clientX` to a fraction of the scrubber's box, which is the one thing on this path with no server-side equivalent.
- `src/Radio.Web/Services/Http/RotaryPhoneAuthHandler.cs` — the auth seam.
- `src/Radio.Web/Components/Pages/PhoneMessagesPanel.razor` — unified feed with the `FeedItem`/`FeedKind` projection: **PR2 added `Call`/`Voicemail`, PR3 added the `Text` case** + renders text thread rows interleaved newest-first + hosts the conversation in the detail pane.
- `docs/decisions/2026-06-20-gvbridge-voicemail-sms-integration.md` — ADR-022 (decisions + risks).
- `docs/decisions/2026-06-20-gv-mark-read-durable-readstate.md` — ADR-024 (durable read-state contract + the de-dupe invariant).
- Config: `RotaryPhone:Gv:{SendEnabled,MarkReadEnabled,StatusPollSeconds,AuthKey}` in `appsettings.json` (+ `appsettings.Production.json` for per-machine `AuthKey`). `MarkReadEnabled` is the **consumer** flag (gates whether our seam calls the route); distinct from RotaryPhone's server-side `GVBridge:EnableMarkRead` config flag (gates whether their already-shipped route acts or returns the dark rejection). Flip theirs first.

---

## 13. Bell-Failure Surfacing — Live-Call States (blocked on RotaryPhone)

**Status:** Persistent signals shipped; the live-call + sticky-note states are stubbed pending a backend contract
**Added:** 2026-07-29 (PR "surface bell failures")
**Priority:** Medium — the shipped half already covers the "notice it at all" case; this half closes the 60-second window

### Why this exists

A call arrived, `/phone` showed RINGING in 96px amber with the pulse running, and the physical
rotary phone stayed silent for the full 60-second timeout. Nothing on screen indicated a
problem — the screen was not merely unhelpful, it was confidently wrong. Root cause was a
stale ring-INVITE target inside RotaryPhone (fixed there). Full spec, including the ASCII
mockups, copy deck and edge-case table, is in
`archive/design-handoffs/HANDOFF-bell-failure-surfacing.md`.

### What Exists

- `Radio.Web/Models/BellHealth.cs` — the `Ok` / `Suspect` / `Failed` / `Unknown` enum plus
  `BellHealthRules` (derivation, pill mapping, nav-pill accessible names).
- `Radio.Web/Services/BellHealthService.cs` — singleton `IHostedService` polling
  `GET /api/phone/system-status` app-wide (default 15s, `RotaryPhone:BellHealthPollSeconds`)
  so the topbar badge works from any route. `PhonePage` also `Publish()`es into it.
- Tri-state BELL pill in the System Status card, the `HT801 ATA` -> `BELL` relabel, the
  degraded idle hero (State C), and the crossed-bell nav-pill badge.

### What's Stubbed

**`BellHealth.Failed` has no producer.** It is modelled and handled everywhere a value is
consumed, but nothing ever sets it. Three UI states therefore do not exist yet:

1. **State B (§3.2)** — the live `.phone-hero-alert` strip during `Ringing`, the
   `· BELL SILENT` label suffix, and withdrawal of `.ring-pulse`.
2. **The predictive-degrade rule (§2)** — render the strip immediately at `Ringing` onset when
   health is already `Suspect`, because `BellInviteFailed` lands ~5s *after* `Ringing` and the
   hero would otherwise lie for that whole window.
3. **State D (§3.4)** — the sticky amber "A call at 2:14 PM didn't ring the phone." note that
   survives the call ending, plus its dismissal.

### What's Needed — from RotaryPhone (handoff §6)

| Item | Status | Needed for |
|---|---|---|
| `BellInviteFailed` hub event (§6.1, single-DTO shape) | REQUIRED | States B + D |
| `lastBellFailure` on `GET /api/phone/status` (§6.4) | REQUIRED | State D surviving a reload |
| `Ht801LastCheckedUtc` on `PhoneSystemStatusDto` (§6.3) | REQUIRED | The `last checked 14:32` sub-line, currently omitted |
| Recovery signal (§6.2) | REQUIRED | Clearing a fault without waiting for the next call |
| `PhoneCallStateDto.CallId` (§6.5) | Strongly requested | Correlating a failure to a specific call |
| `POST /api/phone/bell-failure/ack` (§6.6) | Requested | Durable dismissal across restarts |
| `POST /api/phone/bell/probe` (§6.7) | Requested | Making "Check again" a real probe rather than a status re-read |

File the request at `D:\prj\RotaryPhone\docs\prompts\radioconsole-bell-failure-request.md`,
following the convention set by `radioconsole-gv-markread-readstate-request.md`.

### Gotchas

- **Radio.Web is UI-only for phone functionality.** Consume RotaryPhone.API over REST/SignalR;
  never register RotaryPhone backend services here.
- **`Ht801Reachable == null` must never alarm** (§7m). It means "not probed / cannot
  determine". The original bug was rendering it as a red **Offline** on every cold load;
  `PhoneDashboardPanelTests.BellPill_NullReachable_RendersUnknown_NotOffline` pins this.
- **Non-obvious edge cases** the naive implementation gets wrong — handoff §7 (f), (h), (i),
  (m): a failure arriving after the call ended must NOT show a live strip; a later successful
  ring is the strongest recovery evidence; `[ Dismiss ]` must not silence a live fault; and
  absence of evidence is not a fault.
- **Reduced motion makes the glyph load-bearing.** `design-system.css:1675` zeroes all
  animation globally, so withdrawing `.ring-pulse` communicates nothing to those users. The
  crossed-bell glyph and text are mandatory channels, not redundancy (§4, §8.3).
- **`role="alert"` for the live strip only** (§8.1). It must be keyed stably or it re-announces
  on every hero re-render — the hero re-renders on each `InCall` duration tick.
- Remaining CSS for those states is specified verbatim in handoff §10:
  `.phone-hero-alert.is-warn` and `.phone-hero-state-label-fault`. Both were deliberately left
  out of the first PR rather than shipped unused.

---

## 14. Event-Playback Seam — Two Defects `PHN-1a` Deliberately Did Not Fix

**Status:** Both found while planning `PHN-1a` (ADR-029 PR 1); one fixed there, one logged here
**Added:** 2026-09-02
**Priority:** Medium — a capability the UI advertises does not work, but nothing that worked is broken

### 14a. `FilePlayerAudioSource.IsSeekable` claimed a seek that did not move any audio — ✅ FIXED by `AUD-24` (2026-09-10)

✅ **Fixed by `AUD-24`** — `SeekCoreAsync` now calls `SoundFlowPlaybackService.Seek` and advances
`_position` only when the player reports it moved. ⭐ **This entry predated the owner's sighting by a
week and was never connected to it**: the row was filed on 2026-09-09 as a fresh unknown with three
open scope questions, all three of which are answered below. **A defect logged here is only worth the
grep that finds it again** — cite this section from any row that touches seek.

⚠ **The diagnosis below is preserved deliberately** — it is the best account of the mechanism anyone
wrote, and it is what the row should have found. Read it as history, not as an open item.

⚠ **Two things this entry proposed that `AUD-24` deliberately did NOT do**, so the next reader does
not take them as shipped:

- **`Position` still does not read through to `SoundFlowPlaybackService.GetPosition`.** It remains
  the wall-clock accumulator `MonitorPlaybackAsync` advances. That is a second change with a
  different blast radius — `_position` is also the persisted resume position and the completion
  deadline — and it is carried forward in the plan's § 6.
- **Resume-where-you-left-off is still off, by the owner's ruling.** Repairing the seek would have
  enabled it for free, because `PlayCoreAsync` seeks to the persisted position on the first play
  after a queue restore. The owner declined that startup behaviour change for this PR, so
  `InitializeAsync` no longer assigns `_pendingSeekMs`. ⛔ **Which means this entry's own UAT
  requirement is only half-dischargeable**: the seek half is owner-testable, the resume half is
  deliberately unreachable until someone restores one line. ⚠ **The latent consequence, unchanged
  from before the fix:** a restored queue sets `_position` to the saved offset while audio starts at
  zero, so `MonitorPlaybackAsync` still counts from the wrong place and ends such a track early.
  Pre-existing, not a regression — on `main` the restore seek was itself a silent no-op, so the
  outcome was identical. ⚠ Un-guarding the resume would fix it **only on the success path**: if the
  player refuses the restore seek, `_position` is still the saved offset from `InitializeAsync` and
  the track still ends early.

#### What Existed (the 2026-09-02 diagnosis, kept verbatim)

`FilePlayerAudioSource.cs:119` declares `public override bool IsSeekable => true;`.
`SeekCoreAsync` (`:910-922`) range-checks its argument and then executes `_position = position;`.
**It assigns a field.** No audio is repositioned — and `_position` is the very field `Position`
(`:116`) reads back, so a seek reports success, moves the readout, and changes nothing audible.
`/api/audio` and the UI therefore report a new position while the audio keeps playing from where
it was.

Found while planning `PHN-1a`. **ADR-029 §8.3 asserts the opposite** — that this source "already
implements seeking over a local file through `SoundFlowPlaybackService`" — and is wrong on both
halves: the seek does not work, and `SoundFlowPlaybackService` had no seek method at all until
`PHN-1a` Task 4 added one.

#### What's Needed

`SoundFlowPlaybackService.Seek(sourceId, position)` — **added by `PHN-1a` Task 4** — called from
`SeekCoreAsync`, with `_position` becoming a read-through to `SoundFlowPlaybackService.GetPosition`
rather than an independently tracked field. Roughly ten lines.

#### Gotchas

- This is a **live primary-source path**, not a dormant one. The `/queue` scrubber and the
  persisted resume position both read that field — `StopCoreAsync` writes
  `_preferences.CurrentValue.SongPositionMs` from `_position` at `:903`, and `:987` does the same
  on the track-change path. Turning `_position` into a read-through changes what gets persisted.
- It therefore needs **its own UAT on the box** — play a file, scrub, stop, restart, confirm the
  resume position is still right — rather than riding along with an unrelated change. That is why
  `PHN-1a` logged it instead of smuggling it in.
- `SoundPlayerBase.Seek` returns `bool`. Propagate it; do not report an unconditional success,
  which is the same failure this entry is about.

### 14b. `SoundFlowPlaybackService.GetPosition` was a stub behind a false comment (fixed in `PHN-1a`)

`GetPosition` returned `TimeSpan.Zero` behind the comment
*"Position tracking not available in current SoundFlow API"*. The comment was **false** for the
referenced package: `SoundPlayerBase.Time` exists in SoundFlow 1.4.x (`<PackageReference
Include="SoundFlow" Version="1.*" />`, restored 1.4.1) and reports the current playback time in
seconds. `PHN-1a` Task 4 corrected the method and deleted the comment; the method had zero callers
repo-wide, so the correction had no behavioural blast radius.

Recorded here because the **pattern** is the point, not the fix: this is the fifth known instance of
the `CLAUDE.md` § Pre-Merge Review failure class — a comment asserting more than the code does.
**Three** are catalogued in `CLAUDE.md` itself: `SoundFlowMasterMixer`'s "Removed audio source" log,
`BluetoothAudioSource`'s unreachable `Playing` branch, and `GoogleCastOutput._lifecycleLock`'s
over-claimed guard. The fourth is 14a above, found in the same `PHN-1a` planning pass and recorded
here rather than there. A wrong comment survives the code it described, and the next
engineer debugs the description instead of the behaviour: in this case it kept a working API
looking unavailable for as long as anyone read the comment instead of the package.

---

## 15. `PhoneContactLookupService` logs raw phone numbers on four lines, and the contact's full name on the masked one

**Status:** Found while planning `PHN-1b` (ADR-029 PR 2); deliberately not fixed there
**Added:** 2026-09-02
**Priority:** Medium — not a live leak today, but it becomes one the moment `PhoneIntegration:Enabled` flips

### What Exists

ADR-029 §5.1 points at this file as the **example** of "log-masking discipline (it masks numbers to
`***1234`)". Re-verified against the current tree, it masks on one line and logs raw on four:

| `src/Radio.Infrastructure/External/PhoneContactLookupService.cs` | What it logs |
|---|---|
| `:62` | `LogInformation("PBAP contact found: {Number} → {Name}", phoneNumber, contact.DisplayName)` — **raw number *and* the contact's real name** |
| `:78` | `LogDebug("Looking up contact for {PhoneNumber}", phoneNumber)` — raw |
| `:87-90` | the one masked line — but it still logs `contact.Name` **in full**, and ADR-029 §5.1 asks for voicemail ids **and caller identity** to be masked |
| `:96-97` | `LogDebug("Contact lookup returned {StatusCode} for {PhoneNumber}", ..., phoneNumber)` — raw |
| `:102` | `LogWarning(ex, "Contact lookup failed for {PhoneNumber}", phoneNumber)` — raw, **and at Warning**, so since `LOG-11` this is one of the few that still reaches `journalctl` |

A fifth leak the "mask every line" rule does not by itself cover: `:102` logs `ex`, so any exception
whose `Message` carries a raw identifier leaks through **every** caller's catch block.

### What's Needed

Compute the masked form **once at method entry** and use only it thereafter; mask `contact.Name` the
same way; make sure no raw identifier can reach an exception message either. Roughly fifteen lines.
`GvMediaClient` is the worked example of the stronger rule — a raw id reaches no log message, no log
argument and no exception message — and `GvMediaClientTests.TheRawMediaIdNeverReachesALogLineOrAnExceptionMessage`
is the shape of test that pins it.

### Gotchas

- **The mask shape is not one-size-fits-all.** `***1234` is right for a phone number because a human
  recognises one by its last four digits. It is wrong for an opaque identifier, where a suffix leaks
  four characters for zero operator benefit — `GvMediaCache.MaskFor` uses a SHA-256 hash prefix
  (`gvm:1a2b3c4d`) instead, which still correlates log lines with each other and with the file on
  disk.
- **ADR-029 §5.1 cites this file as the example to follow, so the defect is actively propagating.**
  Any new code told to "follow `PhoneContactLookupService`'s masking" will copy the wrong half.
- `PHN-1b` deliberately did **not** fix it: it is a live path with its own callers and its own arm of
  the phone integration, and `PhoneIntegration:Enabled` is `false` and has never been true — so this
  is not leaking today, and widening a voicemail-cache PR into a phone-integration one is how a
  Medium change becomes a risky one.
## 16. Radio presets (found by `ENC-7`, deliberately not fixed there)

`ENC-7` put the preset bank behind a knob and read the stack end to end doing it. Four things it found and
left alone, because each is a change to a shipped surface with existing callers rather than an encoder change.

### 1. `RadioPresetService` signals "bank full" and "duplicate" through exception **message text**

`AddPresetAsync` throws `InvalidOperationException` for both, and the only thing distinguishing them is the
wording: `"Maximum of 50 presets reached. Please delete an existing preset first."` and
`"A preset already exists for {band} - {frequency}: {name}"`.

**Two call sites now match on those strings.** `RadioController` routes them to 409 / 400
(`ex.Message.Contains("already exists")` / `.Contains("Maximum")`), and `ENC-7`'s
`PresetSelectorService.SaveAsync` uses a `when (ex.Message.Contains("Maximum", StringComparison.Ordinal))`
filter to reach its `PRESETS FULL` notice. Both are commented as debt rather than defended.

#### What's Needed

A typed exception pair (`PresetLimitReachedException` / `DuplicatePresetException`) or a result object, and
the two call sites moved onto it. **Gotcha:** it is a breaking change to a shipped service, and the
controller's status-code mapping has to move with it or the API starts returning 500s for a full bank. Both
callers must change in the same PR; a half-migration leaves one of them matching text that no longer exists.

### 2. `RadioApiService`'s preset mutations return `bool` and discard the server's DTO

`SavePresetAsync`, `LoadPresetAsync` and `RenamePresetAsync` all return `bool`, throwing away the
`RadioPresetDto` the server sent back — so every touchscreen mutation is followed by a full refetch of the
whole bank to learn what it already knew.

`RenamePresetAsync`'s XML doc is also **wrong**: it promises *"the new name on success"* and returns a
`bool`. That is the `CLAUDE.md` § Pre-Merge Review failure class — a comment asserting more than the code
does — in a doc comment on a shipped method.

#### What's Needed

Return the DTO (nullable for the failure case) and have the callers apply it locally. Fix the doc comment
with it, or independently and immediately — it costs nothing and it is actively misleading today.

### 3. `RadioPreset` ordering is derived three different ways in one stack

- the repository sorts by `Name`;
- `RadioControlPanel` re-sorts by band, then per-band slot, then creation time;
- `RadioPage` sorts by `CreatedAt`.

`ENC-7`'s knob follows `RadioControlPanel`, because that is the bank it is a remote control for, which makes
**four** derivations of one order. There is no stored slot number — neither `RadioPreset` nor the
`RadioPresets` table has one, and `RadioController.GetPresets` recomputes the per-band ordinal on every
request — so this is a presentation decision repeated in four places rather than a data problem.

#### What's Needed

One ordering helper the repository, both pages and the selector share. **Gotcha:** do not "fix" it by adding
`SlotNumber` to the persisted model. Deleting a preset renumbers the ones after it within its band, so a
stored ordinal becomes state that every delete has to maintain, in exchange for saving a projection.

### 4. ✅ CLOSED by `AUD-102` (2026-10-12) — `RadioPreset.GetDefaultName` formatted hertz as display units

`GetDefaultName(band, frequencyHz)` now takes hertz and names in the band's unit (`AM - 1010`, `SW - 5905`,
`FM - 101.5`). Every caller already passed hertz: `RadioPresetService.AddPresetAsync` (from
`POST /api/radio/presets`, whose Web callers send `RadioStateDto.Frequency` in Hz) and the encoder, which now
uses it for its fallback name instead of spelling out `{band} {ToDisplayString()}`. Stored presets keep their
names; nothing is renamed. The original entry follows.


`RadioPreset.Frequency` holds **hertz** (a `double`). `GetDefaultName(band, frequency)` formats it as though
it were display units — `RadioBand.FM => $"FM - {frequency:F1}"` — so a real frequency produces
**`FM - 101500000.0`**, not `FM - 101.5`.

It is reachable: `RadioPresetService.AddPresetAsync` calls it whenever a caller passes a null or blank name.
`ENC-7`'s save path deliberately routes around it by always passing an explicit non-blank name built from
`new Frequency((long)hz).ToDisplayString()`, matching `RadioControlPanel.OpenSavePresetDialog`'s own
fallback, and its tests pin that the generated name contains no raw hertz.

#### What's Needed

Either take a `Frequency` rather than a `double`, or convert inside the method. **Gotcha:** it is a shipped
`public static` with other callers, and any fix changes the names those callers generate — so it needs a
look at every call site and at whatever is already stored in the database, rather than a one-line edit.

---

## 17. ~~Visualisation mode has no writer, and its broadcast chain is unreachable~~ — RESOLVED 2026-09-03 by `ENC-9`: the chain is deleted

> **Owner's decision: delete. Visualiser mode is now single-surface and local-only.**
>
> **What was removed**, so anyone wanting a second surface knows exactly what they have to rebuild:
> `VisualizationModeService` (with `CycleMode`, `ToggleEnabled`, `ModeChanged` and
> `VisualizationModeChangedEventArgs`), its DI registration in `AudioServiceExtensions`,
> `AudioStateUpdateService`'s field / resolve / subscribe / unsubscribe / `OnVisualizationModeChanged`
> broadcast, `AudioStateHubService`'s `VisualizationModeChanged` event and its `_hubConnection.On`
> handler, `VisualizationModeDto`, and `VisualizerPanel`'s `AudioStateHubService` injection, its
> subscription, `HandleModeChangedRemotely`, and the dispose-time unsubscribe.
>
> **What is lost: cross-client sync.** Change the visualiser mode on the kiosk and a phone browsing
> the same console will not follow. ⚠ **State that precisely rather than as a regression** — per the
> analysis below, *the picker never produced that sync either*. The knob was the only writer, so no
> user ever had cross-client sync from the picker; what is gone is the **mechanism** that would have
> carried it, not a behaviour anyone was using. **Rebuilding it means writing a writer, not just
> re-adding a listener** — which is precisely the mistake `ENC-9a` made, subscribing to a broadcast
> that could already never be sent.
>
> **What survives, verified on the appliance rather than reasoned about:** the six-segment picker. It
> mutates `VisualizerPanel`'s own private enum and never went through the service.
>
> The original analysis is kept below, unedited apart from this banner, because it is the record of
> how three layers of unreachable code came to ship.

`ENC-7` removed `VisualizationModeService` from `RotaryEncoderActionRouter`. The encoder was that service's
**only** writer, so the removal left a whole chain shipping with nothing to drive it.

### What is dead, precisely

- `VisualizationModeService.CycleMode` and `VisualizationModeService.ToggleEnabled` have **no callers** anywhere
  in `src/`.
- Therefore `VisualizationModeService.ModeChanged` **cannot fire**.
- Therefore `AudioStateUpdateService.OnVisualizationModeChanged` never runs, and the
  `VisualizationModeChanged` SignalR broadcast it makes is unreachable.
- Therefore `VisualizerPanel.HandleModeChangedRemotely` and its `StateHub.VisualizationModeChanged`
  subscription are dead, as is `VisualizationModeDto` on that path.

`VisualizerPanel`'s own comment on that subscription still describes the mode changing via "the encoder's
visualizer knob, another browser, or an API call" — none of those is true today. It is left in place only
because deleting the chain, not editing the comment, is the resolution.

### What is *not* lost

**The capability.** Home's six-segment picker calls `VisualizerPanel.SelectMode`, which mutates the panel's own
`_currentMode` and persists a preference; it never touched `VisualizationModeService`. The System Config
"Visualizer" tab is FFT size / smoothing / peak-hold and has no mode control at all. So a user can still choose
a visualisation exactly as before.

What *is* lost is **cross-circuit sync** — a mode change in one browser no longer reaches another. Note honestly
that the picker never produced that sync either: the knob was the only writer, so what stopped happening is
exactly the input `ENC-7` deliberately removed.

### What's Needed — `ENC-9`'s to resolve

Either **wire the picker through the service** (`SelectMode` → `VisualizationModeService`, so the broadcast fires
and the sync becomes real for the first time), or **delete the chain** (`CycleMode`/`ToggleEnabled`,
`ModeChanged`, the `AudioStateUpdateService` subscription and broadcast, the `VisualizerPanel` subscription and
`HandleModeChangedRemotely`). `ENC-7` did neither on purpose: the registration is kept because
`AudioStateUpdateService` still resolves the type, and a deletion spanning API, Infrastructure and Web is a
different row's change. **Gotcha:** `VisualizerPanelTests` asserts the panel *has* subscribed to
`VisualizationModeChanged`, so the delete option has to take that test with it.

---

## 18. `FingerprintDbContext` is a singleton over one unsynchronised `SqliteConnection`

**Pre-existing and widened by `ENC-7`, not introduced by it.**

`FingerprintDbContext` is registered `AddSingleton` (`FingerprintingServiceExtensions`) and
`GetConnectionAsync` returns the **same** `SqliteConnection` instance to every caller. Its only lock,
`_initLock`, guards *initialisation* — it is released before the connection is handed out and does not
serialise use of it. `Microsoft.Data.Sqlite` connections are **not** thread-safe.

The scoped registrations above it (`IRadioPresetRepository`, `IRadioPresetService`) do not change this: a scope
yields a fresh repository object over the same singleton connection, so scoping buys **lifetime legality, not
isolation**. Both `PresetSelectorService` and `AddRotaryEncoders` are commented to say exactly that, so the
comments do not imply an isolation that does not exist.

### Why `ENC-7` widened it

Before this row the callers were HTTP request threads and `BackgroundIdentificationService`. `ENC-7` adds
another non-request-thread caller: the HID read loop and the fire-and-forget continuations it starts
(`PresetSelectorService.RefreshAsync` / `RecallAsync` / `SaveAsync`). A knob turn and an HTTP request can now
touch the same connection concurrently.

### What's Needed

Either serialise access (a `SemaphoreSlim` taken for the whole of each repository method) or stop sharing one
connection (open per-operation connections against the same file and let SQLite's own locking do the work).

**Gotcha 1:** the lock has to span the whole method, not the `ExecuteReaderAsync` call. Every repository here
drains its reader after the command returns, so a lock released at the command boundary would let a second
caller issue against the same connection while the first is still reading.

**Gotcha 2:** serialising individual commands does not make the *service* atomic. `RadioPresetService.
AddPresetAsync` is three separate repository calls — count, existence check, insert — so its own
check-then-write window survives any per-command lock. That window is what `PresetSelectorService`'s duplicate
catch arm exists to report.

Whichever way it goes, it is a change to the whole fingerprinting data layer, not to the encoder row that
noticed it.

---

## 19. `AudioStateStore` does not re-seed after a hub reconnect

**Found and deliberately not fixed by `PHN-1e`.** Priority: **low**.

### What Exists

`AudioStateStore.EnsureEventPlaybackSeededAsync` pulls `GET /api/audio/events/current` **once per
process**, driven by the first Blazor circuit opening
(`AttendedPlaybackCircuitHandler.OnCircuitOpenedAsync`). It exists because
`EventPlaybackChanged` fires on **transitions**, so a client that connects between two of them would
render "nothing is playing" over a room that is talking (ADR-029 §8.1 ⟨A1·4⟩).

### What's Needed

`HubConnection.Reconnected` does not re-run the seed. A hub connection that drops and comes back can
therefore miss every transition that happened while it was away, and the cache stays stale until the
next one. The fix is to hang a re-seed off `AudioStateHubService`'s reconnect path and reset
`_eventPlaybackSeedStarted` — but note the ordering guard has to survive it, because a re-seed races
broadcasts exactly the way the first one does.

### Gotchas

- **This is not specific to attended playback.** Every cached broadcast in that store has the same
  hole — `EncoderConnection` and `EncoderConfigStatus` are stale after a reconnect too. Fixing it for
  one field would be the inconsistency it looks like a fix for, which is why `PHN-1e` filed it rather
  than patching its own field.
- **What bounds the damage:** the next transition corrects the cache, and
  `GvMedia:MaxPlaybackSeconds` (300 s) bounds how long a missed one can matter.

---

## 20. A user stop, a preemption and the duration cap are indistinguishable on the wire

**Deliberately not added by `PHN-1e`. ✅ ASKED AND DECLINED by `PHN-2`.** Priority: **low — do it
only if a renderer asks.**

⚠ **The condition is answered, not still open.** `PHN-1d` set it as *"if the chip needs to
distinguish"*, and PR 6 built the chip. It does **not** need to: per ADR-029 §12 item 4 the chip
returns to an idle, replayable state for all four end causes, and the transport row does the same.
Recorded here rather than left implicit, because an open condition nobody closes gets re-asked every
cycle — this is the third row that could have asked and the first that actually could have answered.

### What Exists

Four things end an attended playback early and all four publish
`EventPlaybackState.Stopped`: a user stop, a new playback taking the single slot, a source starting at
or above `GvMedia:PreemptAtPriority` (`PHN-1d`), and the `GvMedia:MaxPlaybackSeconds` cap (`PHN-1e`).
The snapshot does not say which. **The log distinguishes three of the four, not all four** — a
replacement logs `"replaces"`, the preemption warning names the preempting source, and the cap logs
its own line naming the id and the configured seconds, but `StopAsync` logs nothing at all, so a
plain user stop is indistinguishable from an unexplained one on the box.

### What's Needed

One nullable string — `EndReason` — on `EventPlaybackSnapshot`, set at the three call sites, plus the
matching field on `Radio.Web`'s `EventPlaybackSnapshotDto`.

### Gotchas

- **Do not add it speculatively.** `PHN-1d` offered to add it and set the right condition: *"if the
  chip needs to distinguish."* Per ADR-029 §12 item 4, PR 6's chip returns the UI to an idle,
  replayable state in all four cases — so today no renderer branches on it, and a wire field nothing
  reads is a commitment bought with nothing.
- If it is added, it is a **new nullable field**, not a renumbering of `EventPlaybackState`. The
  states already on the wire are strings for exactly this reason (`PHN-1e` C-47).

---

## 21. `AudioStateStore`'s attended-playback seed has two accepted races

**Found and deliberately not fixed by `PHN-1e`.** Priority: **low for the first, medium for the
second.** Sibling of §19, and the two would most likely be fixed in one pass.

### What Exists

`AudioStateStore.EnsureEventPlaybackSeededAsync` pulls `GET /api/audio/events/current` once per
process and applies the response only if no broadcast has landed meanwhile — the ENC-12
"broadcast wins" rule, because a broadcast describes a later moment than a response already in
flight.

### What's Needed

Two windows, both stated in that method's own remark rather than left for a reader to find:

1. **The ordering guard is not atomic.** It is an unlocked `Volatile.Read` of
   `_eventPlaybackBroadcastSeen` followed by an assignment to `EventPlayback`, with no lock spanning
   the two. A broadcast landing between them is overwritten by the older seed response — the exact
   inversion the guard exists to prevent. The window is a few instructions wide.

2. **The one shot is burned before the HTTP call.** `Interlocked.Exchange(ref
   _eventPlaybackSeedStarted, 1)` runs at the top of the method, before `GetCurrentAsync`. If that
   call throws, the catch logs a warning and the flag stays set, so **no later circuit can ever
   seed** and the store stays unseeded for the life of the process.

### Gotchas

- **The second one fires on exactly the boot the seed exists for.** A deploy restarts `radio-api` and
  `radio-web` together, so a circuit can open while the API is still booting and the pull fails. That
  is the co-restart case §19 and the seed were both written for — which is what makes this the
  sharper of the two despite being the simpler bug.
- **Moving the claim after a successful response is not a free fix.** It lets N circuits opening at
  once issue N concurrent pulls, which is what the eager claim was avoiding. A retry, or claiming
  eagerly and resetting the flag in the `catch`, are both better shapes than a straight move — the
  choice is a design call, which is why `PHN-1e` filed it rather than picking one.
- **The first window self-corrects**; the next transition overwrites the stale value. It is worth
  fixing only alongside something else that touches this method.

---

## 22. A playback *started* while the console is already on `/sleep` is unowned

**Found and deliberately declined by `PHN-1f`.** Priority: **low**, and it is a design question
rather than a defect — **no queue row is proposed for it.**

### What Exists

ADR-029 §7.5's rule is *"attended playback may not exist on a surface that offers no way to stop
it"*, and `SleepService` enforces it on two edges: `EnterSleepAsync` (the room is being parked) and
`SetSleepScreenVisibleAsync(true)` (a client has the no-transport surface on screen). `PHN-1f` added
`EventPlaybackState.Waiting` to the allow-list both edges share, so a queued playback is stopped by
either.

Neither edge covers the mirror case: a playback **started** while the console is *already* on
`/sleep`. No report and no sleep entry follows it, so nothing stops it.

### What's Needed

⚠ **A design decision, not an implementation.** A merged `SleepService` comment used to assign this
case to `PHN-1f` with `D28`'s queue; `PHN-1f` examined it and declined it, **on the dependency
direction rather than on appetite**, and rewrote that comment to say so.

`SleepService` lives in `Radio.API` and holds `IEventPlaybackService`. `EventPlaybackService` lives
in `Radio.Infrastructure` and knows nothing about sleep. Making `StartAsync` consult the sleep state
**inverts that dependency**. The alternatives are:

1. **Refuse the start** — the shape owner decision `D28` explicitly rejected (*"press play, get an
   error, nothing happens"*).
2. **A new `Radio.Core` seam** for *"does any surface offer a transport"* — which is ADR-029 §14
   **Q12**'s multi-client question, and belongs to the sleep arc with the Designer.

### Gotchas

- **It is narrow today.** `GvMedia:Enabled` ships `false` until PR 6, and reaching the case needs a
  **second client** on `/phone` while the kiosk sits on `/sleep` — which is Q12 exactly.
- **Do not "fix" it inside `EventPlaybackService`.** Any version of that reads as a layering
  violation to the next reviewer, and the reason it was declined is recorded in
  `SleepService.SetSleepScreenVisibleAsync`'s remark rather than only here.

---

## 23. The blocker's identity is not on the wire for a `Waiting` playback

**Found and deliberately not added by `PHN-1f`. ✅ ASKED AND DECLINED by `PHN-2`.** Priority:
**low.** It is a request path rather than a gap.

⚠ **`PHN-1f` §0.6 item 3 set the condition *"if the chip wants it, ask"*, and `PHN-2` built the chip
and the transport. Neither asks.** *"Waiting for the announcement to finish…"* is accurate without
the field, because one-voice-at-a-time means there is exactly one thing it could be waiting for. The
shape below stands unchanged for whoever does want it.

### What Exists

`EventPlaybackSnapshot` carries `state: "Waiting"` and nothing about **what** it is waiting for.
`PHN-1f` §0.6 item 3 requires the chip to say *why* rather than showing a bare spinner — *"Waiting
for the announcement to finish"* — but that copy is generic and needs no field.

### What's Needed

Nothing, until a renderer branches on it. A field no renderer reads is a wire commitment bought
with nothing, and *one voice at a time* is the invariant that makes the blocker's identity
uninteresting: there is only ever one.

If a renderer ever wants to name the blocker — *"Waiting for the doorbell announcement"* — the shape
would be a nullable label on the snapshot, populated from `IDuckingService.GetActiveEventsByPriority()`
at the moment `Waiting` is published. (`PHN-2`'s chip and transport were the first renderers able to
want it, and did not.)

### Gotchas

- ⚠ **It would be a snapshot of one instant, not a subscription.** The snapshot is an ANCHOR
  (ADR-029 §8.2), so a blocker that ends and is replaced by another would leave the chip naming the
  wrong one until the next transition. That is a reason to want the request stated before it is
  built, not a reason it cannot be.
- The source's `Name` is *"fake"*-grade in places and is not a user-facing string anywhere today;
  it would need a label of its own.

---

## 24. Collapsing and re-expanding a voicemail row loses its transport, and re-tapping play restarts the message

**Found by `PHN-2`'s pre-merge review and deliberately not fixed there.** Priority: **low-medium.**
It is a *consequence* of a correct decision, not a regression — and the one control that always
works is the one the arc added.

⚠ **This is the price of `C-77`, paid knowingly.** ADR-029 §7.2 — *"component disposal is a
rendering event, not a user intent"* — is why `VoicemailPlayer.Dispose()` no longer stops playback,
and that is what makes navigation-survival real. The cost is that the row's `_playbackId`
(`VoicemailPlayer.razor`, instance state) dies with the component while the playback does not.
**Do not "fix" this by stopping playback on disposal.** That reintroduces exactly the defect the row
was built to remove.

### What Exists

A voicemail row that is collapsed and re-expanded mounts a **new** `VoicemailPlayer` with
`_playbackId == null`. Every state predicate in that component is gated on the snapshot's `Id`
matching the handle *this instance* started (the `Mine` property), so the reopened row renders the
idle transport — play glyph, Stop disabled, scrubber pinned at `0:00`, no elapsed time — for a
voicemail that is audibly playing in the room two feet away.

Tapping play then **restarts the message from the beginning**: `EventPlaybackService.StartAsync`'s
replacement arm tears down the current playback and starts a new one
(`EventPlaybackService.cs`, *"Attended playback {NewId} replaces {OldId}"*).

**Why this is not critical:** the topbar console-playback chip is global, is gated on `IsLive`
rather than on any row's id, and stops the real playback from any route. The user is never stranded
with unstoppable audio — the affordance they lose is the *scrubber and the elapsed time*, and the
recovery is one tap on a control that is already on screen.

### What's Needed

**Not a one-line change, and that is the reason this is a deferral rather than a follow-up commit.**
A re-created row cannot prove that the live playback is *its* voicemail:

`EventPlaybackSnapshotDto` carries `Id`, `Kind`, `Label`, `State`, `Duration`,
`PositionAtBroadcast`, `BroadcastAtUtc` and `FailureReason` — and **no `MediaId`**. `MediaId` exists
only on the *request* (`EventPlaybackModels.cs:36`). So adopting a live playback on mount requires
one of:

1. **A new wire field.** Put the request's `MediaId` on the snapshot, and have a mounting row adopt
   the live playback when `snapshot.MediaId == Item.Id`. Correct and unambiguous; costs an API
   change plus the Web DTO, and commits the seam to exposing what is playing by identity.
2. **Label matching.** Compare `snapshot.Label` against `$"Voicemail from {Item.FromName ?? Item.FromNumber}"`.
   ⛔ **Ambiguous by construction** — two voicemails from the same caller produce the same label, so
   the wrong row would adopt the playback and its scrubber would drive a seek into a different
   message. Recorded so it is rejected once rather than re-proposed.
3. **Lift the id out of the component.** Hold the started `_playbackId` in a scoped service keyed by
   voicemail id, so it outlives the row. Avoids the wire change; adds a per-circuit cache that has
   to be invalidated on every terminal snapshot, which is the fourth thing to keep in step that
   `ConsolePlaybackState`'s remarks argue against.

**Option 1 is the shape to build if anyone asks for this.** Nobody has.

### Gotchas

- ⚠ **The row is not the only thing that re-mounts.** A page navigation away from `/phone` and back
  produces the same state, and so does a Blazor circuit reconnect. Any fix must key off something
  durable, which is the whole argument for the wire field.
- ⚠ **`_mutedAtPlay` and `_heardSent` die with the row too**, and neither is worth restoring: the
  first is a snapshot taken at play time by definition, and the second is idempotent downstream
  (`PhonePage.OnVoicemailHeard` → GV write-through + reconcile, GV-4 / ADR-024).
- ⚠ **Do not close this by disabling the play button on a reopened row.** A row that can neither
  show nor start playback is worse than one that can restart it; the restart is at least a
  recoverable mistake the user understands.

---

## 25. `deploy-to-pi.sh` destroys BOTH Production overlays on every run, and has no seed to restore them

> ✅ **FIXED by `OPS-8`.** Both `sudo rsync --delete` invocations now carry
> `--exclude='appsettings.Production.json'`, and a per-destination seed block fills the file in
> from `deploy/raspberry-pi/` on a box that has none. The defect was observed before it was
> fixed: with `ssh`/`scp` shimmed and **real rsync 3.2.7** doing the transfer, the pre-change
> region deleted the `api/` overlay outright and replaced the `web/` overlay with the 181-byte
> tracked stub; the post-change region leaves both byte-identical.
>
> ⚠ **Two things the fix does that this section did not ask for, both from pre-merge review.**
> The probe requires an explicit `PRESENT:<dir>` / `ABSENT:<dir>` verdict per destination rather
> than inferring absence from a missing line — a remote answering with an unterminated shell
> banner, CRLF endings, or a masked remote-side error was measured to read as "absent" and
> would have seeded **over** a present overlay. And every abort in the seed block now tells the
> operator the services are stopped, because by then Step 2 has stopped both and Step 3 has
> already replaced the binaries.
>
> ⚠ **`Deploy-ToLinux.ps1` still has the weaker probe** (`:316`, `:321`, `:325`) — it infers
> absence from a name not appearing. Not queued.
>
> ⚠ **The `chown radio:radio` on the seeded file is unverified.** The harness shims `chown` to a
> no-op, so ownership is asserted by inspection, not measured. No ARM target was available and
> `OPS-7`'s real-`ssh`-at-a-scratch-path route was **not** taken — the transport is shimmed
> entirely, which is a weaker claim than the queue row asked for.

**Found by `OPS-7`'s sweep, deliberately not fixed there.** `OPS-7` corrected the Production-config
seed in `Deploy-ToLinux.ps1`, whose defect only bit a box in a divergent state (api overlay absent,
web overlay present). Its sibling `deploy/deploy-to-pi.sh` carries the same outcome by a different
mechanism, and it bites **every run, on every box**.

### What exists

`deploy/deploy-to-pi.sh:112-119`:

```bash
sudo rsync -a --delete /tmp/radio-deploy-api/ $PI_PATH/api/ &&
sudo rsync -a --delete /tmp/radio-deploy-web/ $PI_PATH/web/ &&
```

Compare the twin at `deploy/Deploy-ToLinux.ps1:217`, which applies
`--exclude='appsettings.Production.json'` to **both** invocations. `deploy-to-pi.sh` applies it to
**neither**, and it has no Production-config seed block at all.

Two distinct consequences, both verified by reading the tree:

1. **`web/`'s overlay is overwritten, not merely deleted.** `src/Radio.Web/appsettings.Production.json`
   is tracked and `Microsoft.NET.Sdk.Web` auto-includes `appsettings*.json`, so it lands in the
   publish output and rsync copies it over the operator's file. It carries
   `"RotaryPhone": { ... "Gv": { "AuthKey": "" } }` — an **empty** key. That is the identical failure
   mode `OPS-7` fixed: the service comes up with inter-service auth silently off.
2. **`api/`'s overlay is deleted outright.** `src/Radio.API/` has no `appsettings.Production.json`,
   so `--delete` removes the operator's file with nothing to replace it.

Neither `deploy/debian-x64/appsettings.Production.json` nor `deploy/raspberry-pi/appsettings.Production.json`
contains a `RotaryPhone` section (`grep -c RotaryPhone` → 0 on both), so no seed path restores the key
even if one ran. `set -euo pipefail` does not help — rsync succeeds at doing the wrong thing.

It is a documented, supported path, not dead code: `deploy/DEPLOYMENT.md:160` calls it one of
"Both deploy scripts".

### What is needed

**Not just the two `--exclude` flags.** Adding the exclude alone would leave a freshly provisioned Pi
with no web overlay at all, because `deploy-to-pi.sh` has no seed block — the exclude and the seed are
a matched pair in `Deploy-ToLinux.ps1` and have to stay one here. The work is:

1. `--exclude='appsettings.Production.json'` on both `sudo rsync` invocations at `:114-115`.
2. A per-destination seed block ported from the post-`OPS-7` block in `Deploy-ToLinux.ps1` —
   the one introduced by the comment `GUARDED PER DESTINATION, NOT ONCE FOR BOTH`, ending at the
   `if ($seedStaged) { ... rm -f ... }` cleanup. Guard **per destination**, not once for both, or
   this reintroduces the bug `OPS-7` just closed. (Quoted by anchor rather than line range: that
   region moved twice during `OPS-7` itself.)

### Gotchas

- ⚠ **Port the fixed shape, not the shape that was there before `OPS-7`.** A naive port of the
  original block recreates the exact defect.
- ⚠ **This targets `piradio` (ARM64) and could not be exercised.** `OPS-7`'s verification was run
  off-box against a simulated remote filesystem; the same approach works here and is the honest
  route, since a live Pi run risks the very overlay under discussion.
- The api overlay's deletion is the more damaging half operationally, since nothing restores it, but
  the web overlay's *silent* replacement with an empty `AuthKey` is the harder one to notice.

**Priority: high.** It destroys operator-authored config on every Pi deploy.

---

## 26. A failed `scp` is masked by the `ssh` on the next line, twice, in `Deploy-ToLinux.ps1`

> ✅ **FIXED by `OPS-9`.** Both sync blocks now capture each native call's exit code on the line
> after the call and test the first non-zero one. The defect was observed before it was fixed: with
> `ssh`/`scp` shimmed and the fallback forced, `main` exited **0** on a failed transfer and printed
> no error at all, while the fixed script exits **1** with `API sync failed!` / `Web sync failed!`.
> ⚠ **"Only the scp" undersold it — there were TWO masked failures on this path, and the row
> described one.** Measured per-call rather than by failing everything at once:
>
> | case | before | after |
> |---|---|---|
> | `scp` fails | **exit 0, no message** | exit 1, `API sync failed!` |
> | prep `ssh` fails, tidy-up succeeds | **exit 0, no message** | exit 1, `API sync failed!` |
> | tidy-up `ssh` fails | exit 1 | exit 1 — unchanged |
> | rsync arm, either direction | 1 / 0 | 1 / 0 — unchanged |
> | everything succeeds | exit 0 | exit 0 — unchanged |
>
> The prep `ssh` (`rm -rf … && mkdir -p …`) was masked by exactly the same mechanism and is **not
> mentioned in the row**: its failure was overwritten first by `scp`'s exit code and then by the
> tidy-up's. Because `scp -r` creates its own `-tmp` destination, the transfer proceeded, the `mv`
> into the never-created staging dir failed into `/dev/null`, and the block reported success with
> the staging directory absent. Making it fatal is intentional; it is a promotion of a
> previously-ignored exit code of the kind this section's own "verify before tightening" gotcha
> warns about, so it is called out rather than left for someone to discover.
>
> **The `mv` masking this section describes in passing is NOT fixed; it is section 27 below.**
>
> ⚠ **CORRECTION — "a path that is rarely taken" is false of the machine this deploy runs from.**
> This section, and the `OPS-9` row that quoted it, called the fallback latent *because* `rsync` is
> usually present. Measured 2026-09-05 on the Windows dev box that hosts this repo, three
> independent ways: `Get-Command rsync` fails in PowerShell 7.6.5 **with and without** the profile
> loaded, `where.exe rsync` finds nothing, and no `rsync` binary exists in the Git-for-Windows tree.
> **`rsync` is not installed here at all**, so `$useRsync` is `$false` and *every* deploy launched
> from this machine takes the scp fallback. The unguarded gate was not a rare path; it was the only
> path.
>
> Note what this does and does not change. **"Rarely taken" was wrong.** *"It has not bitten"* may
> still be right — masking only costs something when a transfer actually fails, and no such failure
> is on record. The accurate description is **live but unfired**, not latent — which also means a
> transfer that did fail would have been reported as a successful deploy, and that is the shape of
> failure nobody notices. Measured on one machine; other machines are not claimed either way.

**Found by `OPS-7`'s sweep.** The same class as `OPS-7`'s `C-88` (a `$LASTEXITCODE` read further from
its command than the next line), in the same file, but on the **scp fallback path** rather than the
config seed — which is why `OPS-7` fixed `C-88` and left these.

`deploy/Deploy-ToLinux.ps1:194-198` (and identically `:205-212` for Web):

```powershell
scp -r $ApiPublishDir "${SshTarget}:/tmp/radio-deploy-api-tmp"
ssh $SshTarget "mv /tmp/radio-deploy-api-tmp/* /tmp/radio-deploy-api/ 2>/dev/null; ... ; rm -rf /tmp/radio-deploy-api-tmp"

if ($LASTEXITCODE -ne 0) {
  Write-Host "API sync failed!" -ForegroundColor Red
```

The check names the **transfer**, but reads the exit code of the `ssh` that follows it. That `ssh`'s
remote compound ends in `rm -rf`, which returns 0 whether or not the directory exists, and both `mv`s
send their errors to `/dev/null` — so it returns 0 even when the `scp` transferred nothing.
`$ErrorActionPreference = "Stop"` does not rescue this by default: whether a native command's
non-zero exit throws is governed by `$PSNativeCommandUseErrorActionPreference`, which is `$false`
on this box (measured, PowerShell 7.6.5). Setting it `$true` would make native failures throw — and
would also change the behaviour of every other `$LASTEXITCODE` check in the file, so it is not a
local fix.

**Reached only when `rsync` is not on PATH** (`$useRsync` false), which is why it has not bitten. On the
rsync path the last native call before the check is the rsync itself and the check is correct.

### What is needed

Capture the transfer's exit code immediately, as `OPS-7` did for the file move:

```powershell
scp -r $ApiPublishDir "${SshTarget}:/tmp/radio-deploy-api-tmp"
$xferExit = $LASTEXITCODE
```

…and test `$xferExit`, keeping the `ssh` tidy-up's own result separate.

### Gotchas

- ⚠ **Verify before tightening.** Making a previously-ignored exit code fatal can start failing
  deploys that currently succeed. Confirm the fallback path's `scp` genuinely returns 0 on success in
  this environment before promoting its result to an `exit 1`.
- The fallback path is untested in practice; anyone touching it should exercise it by making `rsync`
  temporarily unavailable rather than assuming.

**Priority: medium.** Latent — masks a real failure, but only on a path that is rarely taken.

---

## 27. The staging `mv` in the scp fallback cannot report failure, so an empty staging dir looks like a good transfer

**Found by `OPS-9`, which fixed the layer above it and deliberately stopped there.**

`OPS-9` made the sync gate read the `scp`'s own exit code, so a transfer that fails is now caught.
It did **not** change what the `ssh` after the transfer can report, and that command still cannot
fail:

```powershell
ssh $SshTarget "mv /tmp/radio-deploy-api-tmp/* /tmp/radio-deploy-api/ 2>/dev/null; mv /tmp/radio-deploy-api-tmp/.[!.]* /tmp/radio-deploy-api/ 2>/dev/null; rm -rf /tmp/radio-deploy-api-tmp"
```

Both `mv`s send stderr to `/dev/null` and are chained with `;` rather than `&&`, and the compound
ends in `rm -rf`, which returns 0 whether or not the directory was there. So the exit code
`OPS-9` now captures for this step is `rm -rf`'s, and a `mv` that relocated **nothing** still
reports success.

**Why this is not simply "add `&&`".** The second `mv` is expected to fail on most deploys: it moves
dotfiles, and `.[!.]*` stays unexpanded when there are none, so the `2>/dev/null` and the `;` are
both load-bearing for the ordinary case. A correct fix has to distinguish "no dotfiles to move" from
"the move failed", which means changing the remote script rather than the operator.

**What it would cost if it bit.** The staging dir feeds
`sudo rsync -a --delete /tmp/radio-deploy-api/ $TargetPath/api/`. An empty staging dir plus
`--delete` is an emptied install directory.

⚠ **How bad that actually is was NOT measured, and the difference matters.** If `rsync` errors on a
missing source directory, `OPS-7`'s `$moveExit` check catches it and the exposure is only the
narrower case — staging exists but is short of files. If it treats an empty or missing source as
"nothing to send" and succeeds, the exposure is a wiped install directory. `rsync` is not installed
on the dev box, so this was not tested either way; **assume the worse case until someone checks it
on a target that has `rsync`.** Note the prep `ssh` does `mkdir -p` the staging dir, so "exists but
empty" is the more likely shape than "missing".

### What is needed

Replace the remote compound with one that reports a real result — e.g. enable `dotglob` and use a
single `mv` whose failure is fatal, or move and then assert the staging directory is non-empty
before returning. Either way the remote script should `exit` on a genuine failure and `exit 0` on
the legitimate no-dotfiles case, the way `OPS-7`'s config probe fails closed on purpose.

### Gotchas

- ⚠ **The code path is NOT rare — read section 26's correction before repeating that.** It is
  reached whenever `rsync` is absent from PATH, which on the dev box measured there means **every
  deploy**. What is rare is the *triggering failure*: a genuine `mv` error, as distinct from the
  ordinary no-dotfiles case that fails on every single run by design. So this line executes
  constantly and has simply never had anything to hide.
- ⚠ **`OPS-9` did not exercise this against a real target.** Its verification shimmed `ssh`/`scp` to
  prove the PowerShell exit-code sequencing, which says nothing about remote `mv` semantics. Anyone
  fixing this needs the fallback driven against an actual box.

**Priority: low** — but on frequency of *failure*, not of the code path, which runs on every deploy
from a machine without `rsync`. The worst outcome may also be partly covered by `OPS-7`'s
`$moveExit` check, depending on the unmeasured rsync question above.

---

## 28. `Deploy-ToLinux.ps1`'s overlay probe still seeds on silence, and the bash twin no longer does

**Found by `OPS-8`'s pre-merge review, deliberately not fixed there.** `OPS-8` hardened the probe in
`deploy/deploy-to-pi.sh`. The PowerShell twin was left as it is, so the two scripts now differ, and
the *weaker* one is the script that deploys the cabinet.

### What exists

`deploy/Deploy-ToLinux.ps1:316,321,325`:

```powershell
$probe = ssh $SshTarget "for d in api web; do if [ -f $TargetPath/`$d/appsettings.Production.json ]; then echo `$d; fi; done; exit 0"
...
$present = @($probe | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
foreach ($dest in @('api', 'web')) {
  if ($present -contains $dest) { ...left alone... ; continue }
```

**Presence is a line; absence is that line's omission.** So anything that empties or corrupts the
probe's stdout reads as *"absent"* and seeds **over** a present overlay — the exact outcome `OPS-7`
and `OPS-8` both exist to prevent. The trailing `exit 0` that makes the transport check work also
erases the remote's ability to say *"I could not look"*.

Three ways in, all **measured** during `OPS-8`'s review against the equivalent bash form:

1. **An unterminated banner from a remote login profile.** `ssh host cmd` still sources `~/.bashrc`.
   A `printf "Welcome to piradio"` with no newline yields `Welcome to piradioapi`, the `api` line no
   longer matches, and the api overlay is seeded over. A newline-terminated banner is harmless.
2. **CRLF on the wire** — `api\r\nweb\r\n`. `.Trim()` happens to save the PowerShell here where it
   did not save the bash form; this one is the least likely of the three to bite.
3. **A remote-side shell error that empties stdout**, masked by `exit 0`. Reproduced with a
   `TargetPath` containing a space, where the unquoted remote `[` fails with *"binary operator
   expected"* on stderr and prints nothing on stdout — read as *"both overlays absent"*.

⚠ **This is not theoretical, and `OPS-8` has the receipt.** The identical omission-form probe in the
bash script was measured destroying a live overlay: harness case F, variant `head`, api went
`3a49d9f5388e → 68ba7537fa82` with **exit 0 and no complaint**.

### What is needed

Port `deploy-to-pi.sh`'s shape back. The remote emits exactly one of `PRESENT:<dest>` /
`ABSENT:<dest>` per destination; seed only on a matched `ABSENT:`; abort when a destination yields
neither, because that is *"the answer was not intelligible"* rather than *"the file is absent"*.
Strip `\r` before matching so CRLF is understood rather than rejected. Quote the remote path inside
the remote `[`.

### Gotchas

- ⚠ **The residual is worth stating rather than papering over.** No probe can distinguish a true
  `ABSENT:api` about the *wrong* directory (a typo'd `TargetPath`, a `TargetUser` landing in another
  home) from a true one about the right box. `deploy-to-pi.sh` says so in a comment; say it here too
  rather than implying the verdict form closes it.
- The two scripts also disagree on the seeded file's owner — `radio:radio` in the bash script,
  `${TargetUser}:${TargetUser}` (default `mmack`) in the PowerShell, aimed at the same Pi. Pre-dates
  both rows; worth settling in the same pass.
- `deploy/DEPLOYMENT.md` § *appsettings.Production.json* already documents the asymmetry, so that
  note must be revised when this is fixed — not left describing a difference that no longer exists.

**Priority: medium.** It is latent rather than firing, and the failure needs a contaminated or broken
probe answer. But the blast radius is an unreconstructible operator file on the box the whole punch
list's claims rest on, and the fix is a dozen lines already written and measured next door.

---

## 29. `NowPlayingPanel._nowPlayingPollTimer` still arms against the system clock

**Found by `TEST-7`, deliberately not converted there.** `TEST-7` gave `NowPlayingPanel` an
`internal TimeProvider Clock` seam and routed its two *debounce* timers through it. The panel's
third timer was left on `new System.Threading.Timer(...)` on purpose.

### What exists

`src/Radio.Web/Components/Shared/NowPlayingPanel.razor:539` declares
`private System.Threading.Timer? _nowPlayingPollTimer;`, created at `:574-578` with a 60 s due time
*and* a 60 s period — a repeating fallback poll for missed `NowPlayingChanged` SignalR events, not
a trailing-edge debounce.

The seam it would need is already in the file: `Clock` sits at `:414` and defaults to
`TimeProvider.System`.

### What is needed

Three lines. Change the field's type to `ITimer?` and the construction to `Clock.CreateTimer(...)`.
`ITimer` implements `IDisposable`, so the existing `DisposeAsync` (`:1162`) needs no change — the
same property `TEST-7` already relied on for the other two timers.

### Gotchas

- ⚠ **The reason to wait is blast radius, not difficulty.** Unlike the two debounce timers — armed
  only when a user drags a slider — this one is armed inside `OnInitializedAsync`, the single path
  that **all 45** bUnit renders of `NowPlayingPanel` (33, `NowPlayingPanelTests.cs`) and of `Home`
  (12, `HomePageTests.cs`) traverse. Changing an initialization path every render touches, for no
  test-determinism gain, is a worse trade than leaving it.
- It is a **repeating** timer, where both converted timers are one-shot
  (`Timeout.InfiniteTimeSpan` period). A `FakeTimeProvider` advanced past several periods fires it
  more than once, so a future test driving it must expect that rather than assume a single tick.
- Its callback is `async _ => await OnNowPlayingPollAsync()` — an `async void` lambda over awaited
  HTTP, so a test would need the same completion rendezvous `TEST-7` added
  (`RecordingHandler.WaitForAsync`), not merely a clock advance.
- Do it when a test actually wants to drive the fallback poll. Converting it speculatively buys
  nothing and puts the 45-render path at risk for no assertion.

**Priority: low.** No defect and no flake — only an unconverted seam, and the seam it depends on
already exists.

---

## 30. `AudioApiService` builds two URLs with current-culture number formatting

**Found by `TEST-7` while writing the source-gain tests, and deliberately not fixed there** — it is
an API-client correctness bug with its own blast radius, not a timer bug, and it should not ride in
on a test-determinism PR.

### What exists

Two `float` values are interpolated straight into a route, so both format with
`CultureInfo.CurrentCulture`:

```csharp
// src/Radio.Web/Services/ApiClients/AudioApiService.cs:96  — SetVolumeAsync(float volume, ...)
var response = await _httpClient.PostAsync($"/api/audio/volume/{volume}", null, cancellationToken);

// src/Radio.Web/Services/ApiClients/AudioApiService.cs:236 — SetSourceGainAsync(string sourceType, float gain, ...)
var response = await _httpClient.PostAsync($"/api/audio/sourcegain/{sourceType}/{gain:F2}", null, cancellationToken);
```

On any comma-decimal locale those emit `/api/audio/volume/0,5` and
`/api/audio/sourcegain/FilePlayer/0,25`, which will not bind to a `float` route parameter.
**Latent today only because the box's locale is dot-decimal** — nothing in the code prevents it.

### What is needed

`CultureInfo.InvariantCulture` on both interpolations, plus a test that runs under a comma-decimal
culture so the fix is pinned rather than asserted.

### Gotchas

- ⚠ **The sweep this fix wants has already been done — keep the result rather than re-deriving it.**
  Confirmed 2026-09-07: every *other* interpolated route parameter under
  `src/Radio.Web/Services/ApiClients/` is an `int`, a `string` or a `Guid` (`index`, `id`,
  `section`, `property`), none of which carry a decimal separator. **These two `float` sites are the
  only culture-sensitive ones in the directory.** `CultureInfo` and `InvariantCulture` appear
  nowhere in that directory at all, so there is no existing convention to follow — which is the
  argument for the fix establishing one.
- **Do not pin this with an assertion on the request path.** `TEST-7`'s
  `NowPlayingPanelGainDebounceTests.GainDrag_WritesTheFinalValue` deliberately asserts on the
  panel's `_pendingGainValue` rather than on the recorded URL, precisely so the suite does not bake
  the runner's locale into a passing test. A path assertion added before this is fixed would pass
  here and fail on a German machine.
- The **server** side of the contract was not audited. Fixing only the client leaves the pair
  self-consistent, but whether the `Radio.API` route binds invariantly under a non-invariant culture
  is unverified — check it in the same pass rather than assuming the client is the whole bug.

**Priority: medium.** It is a correctness bug rather than a style one, and it surfaces as a failed
route bind on a user's locale rather than as anything diagnosable from the UI.

---

## 31. The §Ph speak button has no progress bar, and the chip's verb is a two-arm switch

Both deferred deliberately by `PHN-3` (2026-09-07). Recorded together because they are the row's two
"deliberately not done" items that are genuine *deferrals* rather than refusals — the rest of that
plan's §7 list (no reply path, no `GV-10` workaround, no `UI-6` fix, no seek/pause/restart) are
positions, not backlog.

### What exists

**(a) No progress affordance on a spoken message.** The design handoff makes a 3px hairline bar under
the bubble explicitly **optional** (`archive/design-handoffs/HANDOFF-phone-console-audio-and-canned-replies.md:311`,
Q2) and recommends skipping it unless the owner wants maximum fidelity with the voicemail transport.
`PHN-3` skipped it. So a spoken message shows a spinner while `Preparing`/`Waiting`, then a cyan
`stop` button, and nothing about how far through it is.

**(b) `MainLayout`'s chip verb is a two-arm switch, not a property of the kind.**
`MainLayout.razor`'s `ConsolePlaybackTitle` / `ConsolePlaybackAriaLabel` each carry a
`{ Kind: "Speech", … }` arm and a fall-through, because handoff §Cross-3 (`:145`, `:147`) specifies
"Reading a message …" for speech and "Playing …" for a voicemail, and one kind-agnostic format string
cannot produce both. `ConsolePlaybackState.KindLabel` already maps the *noun* (`"Speech" => "Message"`)
in one place; the *verb* is duplicated across two switches in the layout.

### What is needed

**(a)** `TTSEventSource` is constructed with a known `TimeSpan`, so the length **is** knowable once
synthesis finishes — the bar is renderable, just not until `Preparing` completes. Reuse
`.now-playing-dock-progress` at 3px, full bubble width, directly under the bubble.

**(b)** A `KindVerb` (or a `(Verb, Noun)` pair) on `ConsolePlaybackState` beside `KindLabel`, leaving
`MainLayout` with one format string per surface instead of a switch per string.

### Gotchas

- ⛔ **(a) is what keeps `PHN-3` free of any clock, and that is the expensive property to give up.**
  `VoicemailPlayer.razor:196-205` records that it deliberately has **no timer** — its position moves
  because `MainLayout`'s 1 Hz tick re-renders through `@Body` — and warns *"⛔ Do NOT answer that by
  adding a timer here… every expanded row would carry one."* A conversation renders **forty bubbles**.
  A per-bubble clock is forty timers on an N100 where render churn is audible. If the bar ships, it
  must ride the existing layout tick, never its own timer.
- ⚠ **(a) also has an honest-copy problem the voicemail transport does not.** A synthesized utterance
  has **no duration known before it starts**, which is the same reason the handoff drops the
  `0:14 / 0:42` readout (`:302-307`). A bar that appears *after* the spinner is its own small jolt —
  the handoff says so at `:311`, and it is the reason it is optional rather than specified.
- ⚠ **(b) is not worth doing for two kinds.** `PHN-3` §7 says so explicitly: *"A third kind would be
  the moment to generalise; two arms in a switch is not."* Do this when a third `EventPlaybackKind`
  arrives, not before — generalising early would move the verb away from the copy it has to agree
  with.
- ⛔ **Do not touch the chip's VISIBLE label while doing (b).** It renders `KindLabel`, and the queue
  records a `PHN-2` review defect about exactly that label; it is guarded by a test
  (`ConsolePlaybackChipTests`).

**Priority: low.** (a) is a design nicety the handoff itself recommends skipping; (b) is a
refactor with no user-visible effect. Neither is a correctness gap.

---

## 32. `PhoneMessagesPanel`'s "All" tab renders a total GV outage as "No messages yet."

**Found by `GV-12`'s browser UAT, 2026-09-08.** Not introduced by that row and not fixed there —
it is `PhoneMessagesPanel`'s pre-existing feed logic, and it is the same failure-looks-like-empty
class as `GV-8` / UAT F-1.

### What exists

`src/Radio.Web/Components/Pages/PhoneMessagesPanel.razor:390-392`:

```csharp
private bool FeedError =>
  CallHistory == null && Voicemails == null && Threads == null
  && (VoicemailError || ThreadsError);
```

The error branch for the unified feed requires **all three** sources to be null. Call history comes
from `radio-api`, not from RotaryPhone, so during a GV outage it is typically non-null — often an
empty list. `FeedError` is then false, `_feed` is empty, and the panel falls through to the
`_feed is { Count: 0 }` branch at `:151-156`: **"No messages yet."**

Observed live in the `GV-12` UAT: with the GV bridge returning 502 on both list routes and the
banner correctly shown, the default "All" tab read *"No messages yet."* The honest error copy
(*"Couldn't load conversations."*) was only reachable after switching to the **Texts** segment.

### What is needed

Decide what "All" should say when some sources failed and others returned genuinely empty. The
current rule collapses "we could not ask" into "there is nothing", which is exactly what F-1 was
filed about. A likely shape: keep the feed rendering whatever it has, but surface a non-blocking
per-source failure affordance rather than choosing between a full error state and a bare empty
state.

### Gotchas

- ⚠ **The three-way-null condition is deliberate, not an oversight** — the comment above it says
  *"once any has data we render what we have."* That is the right instinct for a unified feed; the
  bug is that "no data" and "no answer" are not distinguished.
- ⚠ **`RetryFeed` re-fetches both GV sources** (`:394-396`) and the comment explains why. Any fix
  must keep that.
- ⚠ **This is user-visible copy on the kiosk's default tab.** It wants a Designer answer before a
  Builder one.

**Priority: medium.** Not a data-loss bug, but it tells the owner "no messages" when the truth is
"we could not reach Google" — and the whole GV honest-status arc exists to stop doing that.

---

## 33. ✅ CLOSED by `TEST-10` (2026-11-05) — `BluetoothAutoSwitchServiceTests.NodeArrivesAfterProbe_SwitchesViaEvent` raced a wall clock

**Found by `GV-12`'s full-suite run, 2026-09-08.** Unrelated to that row — `Radio.Infrastructure.Tests`
has no project reference to `Radio.Web`, so the diff could not reach it. Failed once under load,
passed 10/10 on immediate re-run. **It is not on the known-failing list in `CLAUDE.md`.**

### What exists

`tests/Radio.Infrastructure.Tests/Audio/Services/BluetoothAutoSwitchServiceTests.cs:248-262`:

```csharp
using var svc = CreateService(bt, audioMock, probeMs: 200, maxWaitMs: 5000);
bt.SimulateDeviceConnected("AA:BB:CC:DD:EE:FF");
// Wait long enough for the probe window to expire and the event subscription to be active.
await Task.Delay(500);
Assert.False(counters.SwitchedToBluetooth);
Assert.True(bt.CaptureNodeAvailableSubscriberCount >= 1, "Expected event subscription active");
```

The observed failure was exactly that assertion: `Expected event subscription active`.

### What is needed

The house fix from `CLAUDE.md` § Test Timing: **synchronize on the observation, not on elapsed
time.** Either park the service on entry to its probe loop until the test grants it (the
`BluetoothCaptureWatchdogTests` idiom, `TEST-4`), or expose a completion signal the test can await
instead of a 500 ms sleep against a 200 ms probe.

### Gotchas

- ⚠ **This fails in the dangerous direction.** Starvation flips the assertion to *fail*, which is
  the case `CLAUDE.md` says must never be left timed. It is not the safe bounded-negative shape.
- ⚠ **It reproduces under load, not idle** — it fell during a full 1,546-test `Radio.Infrastructure`
  run with a review agent running concurrently. A quiet re-run passes and proves nothing.
- ⚠ **Raising the delay is not the fix** — that converts a flaky test into a slow flaky test, which
  `CLAUDE.md` explicitly rejects.

**Priority: medium.** A flake nobody has attributed will eventually be waved through on a day when
it is masking something real.

---

## 34. `PhonePage`'s 5 s poll timer has no `TimeProvider` seam, so `BackstopRefetchAsync` is untested

**Found by `GV-12`, 2026-09-08.** The row shipped its recovery edge with two regression tests and
its backstop with none.

### What exists

`src/Radio.Web/Components/Pages/PhonePage.razor` creates `_pollTimer` as a raw
`new System.Timers.Timer(5000)` in `OnInitializedAsync`. `BackstopRefetchAsync` fires from that
timer's 6th tick (30 s), so a bUnit test would have to wait 30 wall-clock seconds to observe it —
which is exactly the shape `CLAUDE.md` § Test Timing forbids.

The backstop's gate — `(_threadsError && _threads == null) || (_voicemailError && _voicemails == null)`
— was therefore verified **by reading, and by observing it live in the `GV-12` browser UAT**, not by
an automated test.

### What is needed

The house idiom: an injectable `TimeProvider` defaulting to `TimeProvider.System`, with
`FakeTimeProvider` in the test — `EncoderHudService` is the worked example, and
`GvBridgeStatusService` gained exactly this seam in `GV-12`. Then advance the fake clock 30 s and
assert the backstop fires once when a surface is showing an error and **not at all** when it has
content.

### Gotchas

- ⚠ **The gate is the subtle part, not the firing.** An earlier version gated on `_threadsError`
  alone; because a SignalR push does `_threads ??= new()`, an inbound SMS during an outage produced
  a non-null list with the flag still set — the panel showed content while the backstop called it
  stuck, fired an unrequested toast on an unattended kiosk, and then permanently disarmed itself.
  A test that only proves "it fires" would not have caught that.
- ⚠ **`PhonePage` is a large component with many timers and subscriptions.** Adding the seam is
  mechanical; the blast radius is every existing `PhonePage` bUnit fixture.

**Priority: low.** The behaviour is verified live and by inspection; this buys regression safety,
not a fix.

---

## 35. `TTSEventSource.DisposeAsyncCore` gates its stop on `IsPlaying`, so a **paused** source is never detached

**Found by `PHN-10`, 2026-09-09.** Deliberately left out of that PR: it is the narrower twin of the
defect on the arm the owner had just confirmed works, and widening the diff into `TTSEventSource`
would have put the one behaviour he endorsed at risk for a bug nobody has hit.

### What exists

`src/Radio.Infrastructure/Audio/Sources/Events/TTSEventSource.cs`'s `DisposeAsyncCore` reads
`if (_playbackService != null && _playbackService.IsPlaying(Id))`. `SoundFlowPlaybackService.IsPlaying`
answers `player.State == PlaybackState.Playing`, so a **paused** player answers `false` and the source
is left registered in `_activePlayers` and still attached to the SoundFlow mixer.

### What is needed

The same change `PHN-10` made to `AudioFileEventSource.DisposeAsyncCore`: call
`_playbackService.StopAsync(Id)` unconditionally inside the existing `try`/`catch`. `StopAsync` is a
safe no-op on an unregistered id (`TryGetValue` on both dictionaries, all work behind
`if (player != null)`), so the unconditional form costs a dictionary miss and has no hole.

### Gotchas

- ⚠ **Much narrower than `PHN-10`, and the reason is worth keeping.** `TTSEventSource.StopCoreAsync`
  is already unconditional, so this only bites on a **dispose that no stop preceded**. On the normal
  path `EventPlaybackService.ReleaseSourceAsync` calls `source.StopAsync()` immediately before
  `source.DisposeAsync()`, and that first call clears the registration — so the dispose guard is
  reached with nothing left to do anyway.
- ⛔ **Do not "harmonise" the two sources by copying the `IsPlaying` form the other way.** That is the
  direction `PHN-10` explicitly rejected: it would reintroduce the paused-source hole in
  `AudioFileEventSource`, which is the file that had the P0.
- ⚠ `EventSourceStopIsNotActivityGuardedLintTests` does **not** catch this shape and is not supposed
  to — `IsPlaying(Id)` is a live query on the service, not a cached private `bool`. The lint forbids
  the stale-mirror shape specifically, and this is a different (much milder) mistake.

**Priority: low.** Unreached on the normal path; worth a row rather than a hotfix.

---

## 36. `SoundFlowMasterMixer.RemoveSource` logs a removal it does not perform

**Re-confirmed by `PHN-10`, 2026-09-09**, and deliberately not swept into that diff. `CLAUDE.md`
§ Pre-Merge Review already records it as instance 1 of this repository's signature failure class; this
entry exists so the code side has a home for it too.

### What exists

`src/Radio.Infrastructure/Audio/SoundFlow/SoundFlowMasterMixer.cs`'s `RemoveSource` logs
*"Removed audio source … from mixer"* while only mutating a `List<IAudioSource>`. The real detach is
`AudioPlaybackDevice.MasterMixer.RemoveComponent` — SoundFlow's own mixer, **a different object**.

### What is needed

Either make the log line describe what the method actually does (bookkeeping, not detaching), or move
the detach into it. The first is the smaller change and probably the right one — every real caller
already performs the detach through `SoundFlowPlaybackService`.

### Gotchas

- ⚠ **It has already cost one wrong fix.** Commit `03a6fea` trusted the wording, landed one layer too
  high, and silently did nothing for months.
- ⛔ **It is NOT related to `PHN-10`**, and that was checked rather than assumed: the event-source path
  never touches `IMasterMixer` at all, and `EventPlaybackService`'s own class doc says it never calls
  `AddSource` — accurately.

**Priority: low.** A wrong comment on a live audio class, with a demonstrated history of misleading a
fix. Cheap to correct; not urgent.

---

## 37. A stop landing mid-`PlayFileAsync` leaves a player in the mixer that nothing will detach

**Found in `PHN-10`'s pre-merge review, 2026-09-09**, and it is also a **correction to that row's
plan**: `PHN-10` §`C-911` claims *"Task 1 closes this window as a by-product, because the stop paths
stop consulting the flag at all."* ⛔ **It does not.** The window is an ordering problem in
`SoundFlowPlaybackService`, not a flag problem, and removing the flag from the stop paths changes
nothing about the interleaving.

### What exists

`SoundFlowPlaybackService.PlayFileAsync` (and `PlayStreamAsync`, `PlayDataProviderAsync`,
`PlayComponentAsync`) attaches the player to the mixer and starts it — `MasterMixer.AddComponent`,
then `soundPlayer.Play()` — and only **afterwards** registers it: `lock (_playersLock) {
_activePlayers[sourceId] = soundPlayer; }`.

Between those two points the player is **audible and unregistered**. `StopAsync` resolves purely by
dictionary lookup, so a stop arriving in that window finds nothing, no-ops, and returns; the
registration then completes *behind* the stop, leaving a player that is in the mixer, in
`_activePlayers`, and that nothing will ever come back to detach.

⭐ **`PHN-10` did not create this and does not widen it.** It is the same hazard that made
`_isPlaybackActive` a bad proxy in the first place, one layer lower.

### What is needed

Register before starting, or make registration and start atomic under `_playersLock` — then a stop is
either strictly before (nothing to remove, and `Play` must not proceed) or strictly after (found and
removed). ⚠ The "nothing to remove, and `Play` must not proceed" half is the real work: a claim/cancel
token per `sourceId` rather than a bare dictionary write.

### Gotchas

- ⚠ **Reachability is unquantified.** Nobody has established whether a real stop can land inside that
  window — it needs a `StopAsync` concurrent with an in-flight `PlayFileAsync` on the *same*
  `sourceId`, and `PlayFileAsync` itself opens with `await StopAsync(sourceId)`. **Measure before
  building.** ⛔ Do not cite this entry as a known live defect; it is a hole in an argument, not an
  observed failure.
- ⛔ **It touches `SoundFlowPlaybackService`, a live shared audio class**, which is why `PHN-10`
  deliberately did not go near it.

**Priority: low.** Records a plan claim that does not hold, so nobody re-derives closure from it.

---

## 38. House Audio cannot detect a command the amp ignored

**Deliberate, recorded by the `UI-37` design.** The controller's routes answer without an acknowledgement from
the amp.

### What exists

`HouseAudioApiService` treats a 2xx as accepted. So a failed command means a failed HTTP call: the card then
returns to the true state and says so. A command the controller accepted and the amp lost shows as a success.
`HouseAudioCommandLedger` keeps the commanded value until the first non-stale snapshot after the command, and
from then on the card shows what the controller reports. A muted room is the one exception: the controller
reports volume 0 and not the volume it will return to, so the card shows the last volume reported while the room
was unmuted, held by the ledger. That memory lasts as long as the panel, so reopening the tab on a muted room shows 0.

### What is needed

An acknowledgement from the amp, or a re-read of the zone after a command, in `rnet-pi`, and a way to report a
mismatch through `HouseAudioResult`. That is controller work first; the console has nothing to read today.

### Gotchas

- ⚠ **The next poll is not a check.** It reports the controller's cache, so it shows only what the controller
  believes. Do not cite a card returning the commanded value as proof the amp acted.
- The owner has no wall keypads, so every change passes through `rnet-pi` and its cache has no other writer. That
  narrows this, and does not close it.

**Priority: low.** The phone app has the same limit, and a person standing at the panel hears the result.

---

## 39. A commanded value is not carried across leaving the House Audio tab

**Deliberate, from `UI-37`.** The ledger belongs to the panel, and the panel exists only while its tab shows.

### What exists

`HouseAudioPanel` owns one `HouseAudioCommandLedger` and one poller, and leaving the tab disposes both. A command
in flight is not cancelled, as it may already have reached the amp, and it ends on the client's own timeout
(`HouseAudioPanel.RunAsync`). Returning to the tab builds a new panel, which knows nothing of that command.

### What is needed

Nothing unless it is noticed. A fix would move the ledger to a scoped service that outlives the tab, with the
poller's hold contract extended across the two panels' lifetimes.

### Gotchas

- The visible effect is a card that shows the pre-command value after a quick leave and return, until the next
  poll after the command lands. The command itself is not lost.
- ⚠ **A wider ledger lifetime is not free.** `HouseAudioCommandLedger` is render-thread only, and its release
  counting assumes the poller it pairs with. Read `HouseAudioPoller.HoldZone`'s remarks first.

**Priority: low.** Self-corrects within one poll interval or so.

---

## 40. Two rooms with the same name: commands, holds and Delete Zone all go by name

**Found while building `UI-37`; read from code, not observed.** No duplicate exists on the owner's controller.

### What exists

Every zone route takes a name, and `rNet.findZoneByName` (`ts_src/rnet/rnet.ts:351`) returns the **first** match,
compared **case-insensitively**. So with rooms `Den` and `den`, a command from the second card acts on the first
room. `HouseAudioPoller` and `HouseAudioCommandLedger` key their holds and commands by name too, so both cards
show a command made on either.

### What is needed

Id-based zone routes in `rnet-pi` (controller and zone id), used by `HouseAudioApiService`. Failing that, refuse
a duplicate name when a room is named.

### Gotchas

- ⛔ **Delete Zone is the case that matters.** It would delete the first match, not the room whose card was tapped,
  and this panel cannot add a room back.
- The panel's own tracking is by id (`_tunedZone`, `@key`), so the settings popover opens on the right room and
  still sends by name. Correct ids in the UI do not make the route correct.
- Zones the controller reports with no name are dropped by `GetZonesAsync`, because every zone route needs one.

**Priority: low.** Needs a duplicate that does not exist today; high consequence if it ever does.

---

## 41. Eleven more `DisposeComponents()` calls in `Radio.Web.Tests` have the shape of a House Audio flake

**Found by `UI-37`.** `Panel_WhenDisposed_StopsPolling` timed out once in 200 runs under load, and was changed to
`await cut.InvokeAsync(DisposeComponents)`. The explanation is the review's reading of bUnit: `DisposeComponents`
queues its detach on the dispatcher unawaited and then clears its roots, so with the dispatcher busy nothing
is disposed.

### What exists

Bare calls remain, unchanged, in nine files under `tests/Radio.Web.Tests/Components/`:

| File | Line |
|---|---|
| `Pages/SystemConfigPageTests.cs` | 593, 630, 636 |
| `Shared/DiagnosticsPanelTests.cs` | 145 |
| `Shared/PresetBarKnobMirrorTests.cs` | 417 |
| `Shared/PresetBarModuleLoadTests.cs` | 74 |
| `Shared/PresetBarTests.cs` | 515 |
| `Shared/RadioControlPanelTests.cs` | 861 |
| `Shared/RdsScrollMarqueeTests.cs` | 462 |
| `Shared/VisualizerPanelBandTests.cs` | 1042 |
| `Shared/VisualizerPanelConnectionTests.cs` | 189 |

### What is needed

The same one-line change wherever the test then depends on disposal having happened, which matters most where
a background loop can have the dispatcher busy. Then the file's next load run.

### Gotchas

- ⚠ **The mechanism was never demonstrated.** A probe that held the render thread was stopped for low memory
  before it produced a result, and the original failure did not recur in 408 runs of its own class. So the
  one-line change is reasoned, not proven, and it is not evidence the flake is gone. If
  `Panel_WhenDisposed_StopsPolling` fails again, the panel's own disposal is the next suspect.
- ⚠ **A test can pass while disposing nothing,** if what it asserts does not depend on disposal. Read each one.

**Priority: low.** Tests only. No failure has been seen in any of these eleven.
