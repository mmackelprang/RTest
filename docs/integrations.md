# Integrations Setup Guide

This guide covers step-by-step setup for the external integration systems: **Rotary Encoders**, **Phone Call Notifications**, the **Announcement API**, and **House Audio**.

The Radio Console operates fully without any of these. **They do not all default the same way, and the
difference matters:** the **phone notification** and **announcement** integrations are opt-in and stay off until
configured, but the **rotary encoders default to on and are decided by presence** — `ENC-0` replaced the old gate
with detection, so plugging the device in is what enables it. `RotaryEncoder:Enabled` remains as an escape hatch
for turning a working device off, not as a switch you must find before the knobs will work.

---

## 1. Rotary Encoders (USB HID)

Physical rotary encoders connected via a Raspberry Pi Pico running custom firmware, exposed as a USB HID device. The cabinet engraves the four knobs, top to bottom, **VOLUME / SOURCE / PRESETS / TUNING**, and since `ENC-7` **all four are wired to that engraving**.

### Hardware Requirements

- **Raspberry Pi Pico** (or Pico W) with CircuitPython/C firmware
- **4x KY-040 rotary encoders** (with push buttons) wired to the Pico
- USB cable connecting the Pico to the Radio Console host

The Pico firmware must present itself as a USB HID device with:
- **Vendor ID:** `0xCAFE` (51966)
- **Product ID:** `0x4005` (16389)
**Report format** (rewritten by `ENC-1` against the live device's HID report descriptor; the source of truth is
`RotaryEncoderDecoder.cs` and `RotaryEncoderConfigCodec.cs`). All values are little-endian. Offsets below are
**payload** offsets — the buffer index is offset + 1, because byte 0 is the report ID.

- **Report `0x01` — positions, device to host.** 36-byte payload (37 bytes on the wire).
  - Payload 0-15: four `int32` clamped positions, one per encoder.
  - Payload 16: button bitmask, bit N = encoder N (1 = pressed).
  - Payload 17-19: reserved.
  - Payload 20-35: four `int32` **free-running movement accumulators**. The host takes the difference
    between consecutive reports; the accumulator wraps at 32 bits by design and two's-complement
    subtraction reads straight across the wrap.
  - Pre-accumulator firmware sends a 21-byte payload instead. Positions and buttons parse identically;
    movement is simply absent, and the host detects which form it has from the report length.
  - ⚠ **The first `0x01` report after every connect is a baseline and is discarded.** Accumulators are
    free-running, so without this a replug would deliver every detent turned since power-on to the
    volume knob at once.
- **Report `0x02` — configuration, both directions.** 106-byte payload: a 2-byte global header (format
  version, then a flags byte whose bit 0 selects 4 steps/detent when clear and 2 when set), followed by
  four 26-byte encoder blocks. The host pushes this on connect and reads it back to verify (`ENC-11`).
- **Report `0x03` — commands, host to device.** 2-byte payload.

### Encoder Mapping

> **The app serves this table from the router itself** (`ENC-8`), so the live version is always correct:
> **System Config → Integrations → Rotary Encoders → Encoder Mapping**. The copy below is a convenience
> snapshot and is the one that can go stale — prefer the UI. There is deliberately only one source of
> truth in code: `RotaryEncoderActionRouter.Mapping`, which is the same array dispatch runs through.

The knobs are a vertical column to the **left of the LCD**, so index 0 is the **topmost** and index 3 the
**bottommost**.

| Encoder | Engraved | Turn Action | Button Press | Long-press (600 ms) |
|---------|----------|-------------|--------------|---------------------|
| 0 | **VOLUME** | Volume up/down (configurable step %); a turn while muted **unmutes and applies the delta in the same frame** | Mute toggle | **Enter standby** |
| 1 | **SOURCE** | Opens the SOURCE overlay and moves the highlight one entry per detent. **Nothing switches** — preview only | Commits the highlighted entry. With the overlay closed it opens on the current entry, so a press commits what is already playing | *none* |
| 2 | **PRESETS** | Opens the PRESETS overlay and moves the highlight one entry per detent. **Nothing plays** — preview only | Recalls the highlighted station: switches source and band if needed, tunes, and plays. With the overlay closed it opens instead | **Save what is playing** |
| 3 | **TUNING** | Frequency step up/down when Radio is active (accelerated ×2/×4/×8, host-clamped to 8 steps per event); publishes a "no track control on this source" card otherwise | Start/stop frequency scan | *none* |

**There are exactly two long-presses on the knobs, and there is deliberately no third:**
VOLUME → standby and PRESETS → save. SOURCE and TUNING have no long action at all, and they publish no
progress ring either — a ring that fills and then does nothing is a promise the code does not keep.
(The touchscreen's own holds — the Sleep pill, the band pill, a preset card — are separate.)

**Turning a knob while its button is held cancels the hold (`ENC-24`, 2026-10-02) — from two net detents.**
A press-and-turn is neither a click nor a hold: once the turns since press-down net to **2 or more** detents
either way (`EncoderLongPressGesture.TurnCancelDetents`), the ring collapses and the release that follows
does nothing — no Standby at 600 ms, no mute toggle on release. **One stray detent does not cancel**, and a
back-and-forth wobble nets to zero: the HID report raises the button edge before the turn, so a push that
also clicks the knob one detent off-axis would otherwise cancel every hold. Every turn still acts as a turn
(the volume moves). A turn after the long action has already fired changes nothing. If VOLUME → Standby or
mute ever feels unreliable at the cabinet, this threshold is the first place to look.

**These gestures are fixed, not configurable.** The `ENC-8` mapping surface is a read-only view of the
router's table; no press or hold action can be reassigned, so `ENC-23`/`ENC-24` add no settings.

**The engraving mismatch is closed.** `ENC-5` remapped indices 1 and 3 onto SOURCE and TUNING and parked the
visualiser on 2 as a seat-warmer; `ENC-7` replaced it with PRESETS. Leaving the *old source cycler* on index 2
was rejected along the way: index 1 opens the SOURCE overlay, so a cycler beside it would have given two
adjacent knobs two divergent copies of the source selection — the defect the encoder handoff §4.4 spends a
paragraph forbidding. **The Settings page computes its "does not match the cabinet" warning per knob**, by
keyword-matching each row's turn description against its engraved name, so it now names nothing. ⚠ That is a
live coupling: rewording an entry in `RotaryEncoderActionRouter._mapping` so it no longer contains its
engraving's keyword relights the banner on a knob that is correct.

**PRESETS saves; it never overwrites.** A hold appends to the existing bank — the same bank the touchscreen
shows — and reports the per-band slot the bank then derives. Replacement and deletion stay on the touchscreen
behind a long-press on the card in the preset bar (`UI-20` removed the kebab), where they have a confirmation and an undo. Three boundaries are reported rather than
swallowed: `Only radio stations can be saved` on a non-radio source, `ALREADY SAVED · slot NN` for a station
already in the bank, and `PRESETS FULL` at the 50-preset cap.

**The preset bar follows the PRESETS knob while its list is open (`UI-21`).** The radio panel's preset bar
marks the card the knob is pointing at (a 2 px amber bar along the card's bottom, over a `--surface-hover`
wash) and scrolls it into view on every detent; when the list leaves the screen — idle dismiss, another
card replacing it, or a commit/failure/notice line replacing the list — the mark clears and the strip
returns to the playing preset, unless the user swiped the strip in the last 10 s. No API change: the bar
reads the same `EncoderHudService` payload the overlay draws (every row plus `HighlightIndex`) and matches
**by preset id**, so the knob's row ids (`preset:{RadioPreset.Id}`, `PresetSelectorService.PresetIdPrefix`)
are a wire contract with `PresetBar.KnobPresetRowPrefix` — change one, change both. The two lists' order
(band name, then per-band slot) is pinned from both sides by tests with the same six presets.

**Visualization kept its capability and lost its only writer — both halves matter.** `ENC-7` removed
`VisualizationModeService` from the router. The **capability is unaffected**: Home's six-segment picker changes
the mode through `VisualizerPanel`'s own state and its saved preference, and never went through that service,
so choosing a visualisation is still something the touchscreen does (encoder handoff §11). (The System Config
"Visualizer" tab is FFT size / smoothing / peak-hold — it has never had a mode control.)

**The `VisualizationModeChanged` chain is gone — `ENC-9` deleted it (2026-09-03).** The encoder was the only
caller of `VisualizationModeService.CycleMode` / `ToggleEnabled`, so `ModeChanged` could no longer be raised,
the broadcast could never be sent, and the browser subscription behind it was inert. Removed together: the
service and its registration, `AudioStateUpdateService`'s subscription and broadcast, `AudioStateHubService`'s
client-side event and `_hubConnection.On` handler, `VisualizationModeDto`, and `VisualizerPanel`'s
subscription. **Visualiser mode is single-surface and local-only by decision.**

⚠ **What that costs, stated precisely:** there is no cross-circuit visualiser-mode sync — change the mode on
the kiosk and a phone browsing the same console will not follow. But *the picker never produced that sync
either*: the knob was the only writer, so no user ever had it from the picker. What is gone is the
**mechanism**, not a behaviour anyone was using, and rebuilding it means writing a **writer** rather than
re-adding a listener. `docs/known-issues-and-future-work.md` § 17 lists exactly what was removed.

**The device-side configuration table has always been in cabinet order** (`RotaryEncoderConfigDefaults.Create()`),
so acceleration-disabled lands on the two selector knobs and the tuning tiers `(150 ×2 / 80 ×4 / 40 ×8)` land on
TUNING. Before `ENC-5` those settings were applied to the wrong knobs; they are correct now — which is why tuning
acceleration became reachable for the first time in that row.

**A card always renders beside the knob that produced it**, because the HUD's geometry keys off the encoder index
the event arrived on rather than off this table, and handlers take that index as a parameter instead of
hard-coding it. A future remap moves the word without moving the card.

### On-screen feedback — the `EncoderHud` (ENC-4)

Every knob movement puts a transient card on screen **beside the knob that produced it, at the same height** —
anchored to the screen's left edge at `left: 24px`, banded down the 720 px axis at **90 / 270 / 450 / 630**.
Geometry keys off the encoder index; the words key off whatever the router's handler produced, so the card is in the
right place before it says the right word.

⚠ **`ENC-4` originally shipped this on the horizontal axis** — quarters of the 1920 px width, centres
240 / 720 / 1200 / 1680, bottom-anchored — which was correct for the knob row Rev 3 of the handoff described. The
as-built drawing puts the four knobs in a **vertical column to the LEFT of the LCD** on a uniform 29.63 mm pitch, so
the axis was wrong and all four constants with it. Rotated 90° in `ENC-4c`; the principle (the readout appears where
the knob is, so nobody has to be told which knob is which) is unchanged.

**The bands are facts about the panel, and they have one definition:** `Radio.Core.Configuration.FrontPanelGeometry`,
which also carries the engraved names, the index→knob mapping and the drawing's px→mm scale, citing
`docs/hardware/front-panel-layout_4.svg`. Four surfaces need them — this HUD, the diagnostics card, the encoder
Settings table and the two selector overlays — so **a recut moves one line, not five.** The component's inline style
carries only `--encoder-band-y`; the left offset, the vertical centring on the band and the ≥ 8 px viewport clamp
are all in the `.encoder-hud` rule. `90 / 270 / 450 / 630` are the measured projections (93.05 / 271.02 / 448.98 /
626.95) **deliberately rounded** — 3.05 px of worst-case deviation is 0.508 mm on the panel, against a nearest wrong
band 178 px away; do not "restore" the measured values.

**Transient occlusion is accepted on every band** and nothing about position, width or z-order changes for it. The
card is up `EncoderInteractionTimings.HudHoldMs` — 2500 ms since `ENC-20`, raised from 1500 — after the last
detent, carries `pointer-events: none`, and appears only while a hand is on a knob. That is a tail, not a lifetime:
the timer re-arms on every detent, so the card is really up for the turn plus the hold.
The VOLUME band lands on the fixed topbar and covers `ENC-4a`'s `MUTED` chip; that is safe **only because every card
in the VOLUME band carries the console's mute state**, which is an invariant rather than a coincidence — a future
card at index 0 that omitted `IsMuted` would hide the reason the room is silent while saying nothing about it.

**One entrance animation is a declared exception, not drift.** A left-anchored card cannot enter on
`snackbarSlideIn`'s `translateY(100%)`, so handoff §6.1 authorises a mirrored horizontal pair — same duration, same
easing, no new token — scoped to `.encoder-hud` in the Normal variant. **Do not "correct" `.encoder-hud-enter` back
to `.snackbar-enter`.** The Sleep variant is placed by the anti-burn-in drift wrapper rather than by an edge and
deliberately still uses the original.

One component, two hosts: `EncoderHud.razor` mounts in `MainLayout` for every normal route, and again inside
`Sleep.razor` with `Variant="Sleep"` (centred, dim amber, inside the anti-burn-in drift wrapper), because `/sleep` is
on `EmptyLayout` and `MainLayout` is not in that tree.

**Two behaviour changes worth knowing at the cabinet:**

- **The short button press now fires on RELEASE, not on press.** Firing on press would fire it on the way into every
  long-press hold.
- **A long press (600 ms) fires AT the threshold while the button is still held**, and the release afterwards does
  nothing. Only encoder 0 has a long action wired (→ Standby); a >600 ms hold on encoders 1–3 now performs **no
  action at all**, where it previously acted on press.

**Turning the volume knob while muted unmutes and applies the delta in the same frame** (`ENC-4b`).

The 600 ms threshold has **one definition**, `Radio.Core.Configuration.EncoderInteractionTimings`, shared by the
host-side synthesis in `Radio.Infrastructure` and by `RadioControlPanel` in `Radio.Web` — the two run in different
processes, so the value is promoted to Core rather than referenced across the boundary.

HUD broadcasts are coalesced to ≥ 50 ms (20 Hz), trailing-edge, always emitting the final value. **The audio action
is not throttled** — volume applies per event at full rate. The ear leads; the screen catches up.

### When something is wrong — what the owner sees (ENC-12)

The console pushes the encoder configuration to the device at every connection and verifies it by
read-back. When that does not fully succeed the response is **silent by design** in the audio path but
**visible** in the UI, and this is what to look for.

**A badge on the Settings pill, from any route.** Bottom-right of the topbar **Settings** pill, so it is
findable without already being on the page that explains it. Three states, three distinct glyphs — the
shape carries the state, not just the colour, so it survives for someone who cannot distinguish amber
from red:

| Glyph | Colour | Means | Accessible name |
|---|---|---|---|
| `warning` | amber | **Degraded** — read-back arrived and its safety fields were right; a non-safety field did not apply | *"Settings — knob settings not applied"* |
| `error` | red | **Hard fault** — a safety field did not read back, **or the device never answered at all** | *"Settings — knob safety settings not applied, volume limited"* |
| `link_off` | amber | the knobs are **not connected** | *"Settings — knobs not connected"* |

Nothing at all is shown when the configuration verified, when the device is merely retrying
(`Transient` — attempts 1-3 are silent on purpose), or when `RotaryEncoder:Enabled` is false. A healthy
boot is completely silent: no toast, no banner, no badge.

**⚠ The volume clamp tracks the *safety* fields, not "did everything apply" (`ENC-16`).**
`RotaryEncoderConfigVerifier.VolumeClampFor` returns the full **4 units** per event for `Configured`
**and for `Degraded`**, and the tight **2** for `Unknown`, `Transient` and `HardFault` — exactly the
tiers where `wrap` on VOLUME or `reverse` on any knob is unverified or disagreeing. A `Degraded`
console's volume knob behaves normally: read-back confirmed the safety fields and only a feel field
(an acceleration tier, `step_size`) disagreed, so the knob may accelerate differently from the design
but it is not limited.

**The clamp is counted in device units, and since `ENC-20` a unit is a point.** `VolumeStepPercent = 1`,
so 4 units per event is **4 volume points** and the tight 2 is 2 points — the same number read either
way. That is not how it used to be: at `VolumeStepPercent = 2` this paragraph's *"6 units"* meant
**12 points**, and reading the clamp as points understated what a single event could actually do by
half. `ENC-20` pinned `step_size` and `VolumeStepPercent` both to `1` precisely so the two quantities
coincide on VOLUME; the tightened value itself did not change, but it now bounds 2 points instead of 4
and so is strictly tighter than before. The derivation lives in encoder handoff §5.4 (Rev 8).

`Transient` keeps the tight clamp because it means *"not confirmed yet"*, not *"confirmed fine"*, and
the boot window is exactly when a fresh or factory-reset device is running acceleration at ×50. An
unplugged console gets it too, because a disconnect resets the tier to `Unknown`.

**A hard fault is the one tier that limits the volume knob, and it is also the one the owner is told
about** — its toast says so, *"Volume is limited until this is fixed."* It covers both ways the safety
fields end up unconfirmed: a read-back that disagreed on one, and a device that never answered within
the three attempts. In either case the knob feels sluggish until the configuration is re-applied from
**System Config → Integrations → Rotary Encoders**. Touch volume is unaffected.

*Until 2026-09-03 the tight clamp applied to every tier except `Configured`, so a `Degraded` console
was limited exactly as hard as a hard-faulted one while being told only that its knobs "may feel
wrong". That is the defect `ENC-16` closed; this paragraph used to describe it as shipped behaviour.*

**Two independent latches, and neither repeats or resets.** A fault also raises a Radzen toast that
navigates to `/system` when clicked. Presence and configuration are latched **separately**, because a
knob that is missing and a knob that is misconfigured are not the same news:

- **Configuration** — at most **one notification per severity, and only on escalation**. A tier that
  flaps between Degraded and Configured fifty times produces exactly one toast; a Degraded that later
  becomes a hard fault produces one more, because the situation got strictly worse. Every
  de-escalation and every repeat is silent.
- **Presence** — at most **one *"Knobs disconnected"*** and at most **one *"Knobs connected"*** per
  session. A lead that bounces inside the furniture ten times still says each of those exactly once.

The two never consult each other, so the worst a single session can produce is a small, bounded
handful — one disconnect, one reconnect, one Degraded, one hard fault — in any order, and never more.
Nothing is ever reset, so a fault that clears and returns an hour later is silent the second time. If
you dismissed a toast and want it back, **reload the page**: a reload is a new browser session, and a
fault that is still live is announced once to it. The badge needs no reload — it is stateless and
tracks the live state for as long as the fault exists, which is the half of the pair meant to still be
there when you come back.

Booting with the knobs **already** unplugged raises no toast at all — just the badge — on the
assumption that whoever unplugged them knows. Booting *into* a configuration fault does raise its
toast, once, as soon as a browser is there to receive it.

#### After any re-flash — the firmware output-report check (`ENC-19`)

**RotaryUsb [#11](https://github.com/mmackelprang/RotaryUsb/pull/11) must be in every build flashed to the
encoder.** Before it, the C++ firmware dropped every report arriving on its interrupt OUT endpoint: config
pushes, read-config requests, all accepted by the kernel and ignored by the device. Flashing an older build
reinstates that silently, and the device runs whatever is in its flash — on a factory-default Pico, volume
acceleration at ×50. Record: [`archive/design/research/ENC-11-firmware-drops-output-reports.md`](../archive/design/research/ENC-11-firmware-drops-output-reports.md).

**The console checks this at every connection**, before the configuration push: it sends command `0x04`
(read config) and waits for a full **107-byte Input Report `0x02`**. Up to three attempts (the push's own
retry budget). The outcome is in `GET /api/integrations/encoder/provisioning` as `firmwareCheck`
(`NotRun` / `Passed` / `Failed`) and on **System Config → Integrations → Rotary Encoders** as a
*Firmware:* line. A failure is surfaced through the hard-fault path above, not a channel of its own: the
push that follows cannot verify either, so the tier normally lands on `HardFault`, and the badge's
accessible name and the toast name the cause — *"Knob firmware is ignoring its settings — Volume is limited. The knob
controller needs re-flashing with a RotaryUsb build that includes #11."* It is also logged at **Error**,
so it reaches `journalctl -u radio-api` (the file sink has the `Passed` line at Information). Any later
read-back — a successful Re-apply — turns it back to `Passed`.

⚠ Two limits, both from riding on `ENC-12` rather than adding a channel. **The toast is subject to
`ENC-12`'s latch**: if a hard-fault toast already fired in that browser session, a firmware hard fault
raises no second one, and only the badge's accessible name and the Settings page carry the cause. And
**the kiosk learns the verdict only on a tier change**, so a verdict that flips without one can leave the
badge's wording stale until the next change; the Settings page reads the snapshot and is always current.

**By hand, after a flash**, if the console is not running (the command the fix was verified with):

```text
write 03 04 00        (report 0x03, command 0x04 = read config)
-> expect exactly one Input Report 0x02 of 107 bytes
-> a pre-#11 build answers with diagnostics (report 0x04) only
```

To see the failure path on the box without a bad flash, run the ENC-17 harness with
`--drop-output-reports`: it behaves like pre-#11 firmware.

### Setup Steps

**Step 1: Connect the Pico**

Plug the Pico into a USB port on the Radio Console host. Verify it appears as a HID device:

```bash
# Linux — check dmesg for the HID device
dmesg | tail -20

# List HID devices (look for VID:PID cafe:4005)
ls -la /dev/hidraw*
```

**Step 2: Set up HID permissions (Linux only)**

By default, `/dev/hidraw*` devices require root access. Create a udev rule so the `mmack` user (or whichever user runs `radio-api`) can access the device:

```bash
sudo tee /etc/udev/rules.d/99-radio-encoders.rules << 'EOF'
# Radio Console — Pico rotary encoder HID access
SUBSYSTEM=="hidraw", ATTRS{idVendor}=="cafe", ATTRS{idProduct}=="4005", MODE="0666"
EOF

sudo udevadm control --reload-rules
sudo udevadm trigger
```

Unplug and re-plug the Pico for the rule to take effect.

**Step 3: Enable in configuration**

Edit `appsettings.json` (or `appsettings.Production.json` for per-machine overrides):

```json
{
  "RotaryEncoder": {
    "Enabled": true,
    "VendorId": 51966,
    "ProductId": 16389,
    "DevicePath": "",
    "PollIntervalMs": 10,
    "VolumeStepPercent": 1,
    "ReconnectDelayMs": 2000
  }
}
```

Configuration fields:
| Field | Description | Default |
|-------|-------------|---------|
| `Enabled` | Escape hatch to force the encoder service off. Presence decides normally (`ENC-0`) | `true` |
| `VendorId` | USB HID Vendor ID (decimal) | `51966` (0xCAFE) |
| `ProductId` | USB HID Product ID (decimal) | `16389` (0x4005) |
| `DevicePath` | Explicit `/dev/hidrawN` path (empty = auto-detect by VID/PID) | `""` |
| `PollIntervalMs` | Delay between HID report reads in ms | `10` |
| `VolumeStepPercent` | Volume points applied per **device unit** of movement (0-100) — not per detent, which is `step_size × tier multiplier` units. Shown **read-only** on the Settings page as VOLUME's step size; the editable duplicate was removed by `ENC-8`. `ENC-20` set it to `1` alongside `step_size = 1`, so one unit is one point and one slow detent is one point | `1` |
| `ReconnectDelayMs` | Delay before retrying after device disconnect | `2000` |

You can also configure these from the Web UI: **System Config → Integrations → Rotary Encoders**.

**Step 4: Restart the API service**

```bash
sudo systemctl restart radio-api
```

**Step 5: Verify**

Check the service logs for connection status:

```bash
journalctl -u radio-api --no-pager --since "1 min ago" | grep -i encoder
```

You should see:
```
Rotary encoder service started
Encoder device connected: <device name>
```

Or open **System Config → Integrations → Rotary Encoders** in the Web UI and check the status chip shows "Connected".

### Troubleshooting

- **"Disconnected" in UI but Pico is plugged in:** Check udev permissions, verify VID/PID match with `lsusb | grep -i cafe`
- **Encoder turns in wrong direction:** open **System Config → Integrations → Rotary Encoders** and toggle **Direction** for that knob. It is sent to the device immediately and verified. ⛔ **Do not swap the A/B pins on the Pico or negate the delta in firmware** — that was the pre-`ENC-2` remedy, and doing it as well as setting `reverse` reverses the knob twice, leaving it exactly as wrong as before
- **No response on button press:** check the button bitmask at **payload offset 16** of report `0x01` (buffer index 17) in the Pico firmware. The service uses bit N for encoder N (bit 0 = encoder 0)
- **Service starts but can't find device:** Try setting `DevicePath` explicitly to `/dev/hidraw0` (or whichever device the Pico is)
- **Finding the encoder's log lines:** since `ARCH-3b` the encoder code lives in `src/Radio.Input`, so its logger categories are `Radio.Input.*` (e.g. `[Radio.Input.HidRotaryEncoderService]`), not `Radio.Infrastructure.Platform.Input.*`. Same level as before (Information, file sink only; journald gets Warning and above): `grep '\[Radio.Input\.' /opt/radio-console/logs/radio-*.txt`

### Sleep, wake, and the three states (`ENC-6`)

The console has **three** states, derived from two facts rather than stored as a state machine.
`ISleepService.WakeState` is the derivation and `Radio.Core.Interfaces.ConsoleWakeState` is the enum.

| State | `IsSleeping` | `/sleep` on screen | Audio | Reached by |
|---|---|---|---|---|
| **Awake** | false | no | playing | any wake |
| **Ambient** | false | yes | **playing** | 30 min idle (`idle-dimmer.js`), or navigating to `/sleep` |
| **Standby** | **true** | yes | **paused + muted** | the topbar Sleep pill (a tap; a hold also powers the panel off — `ENC-23`) · a VOLUME long-press · `POST /api/system/sleep` |

**Designer Rev 5 §8 describes five states. The two dark ones are not states of this model.** `ENC-15`
withdrew them with the blanking half; **`ENC-22` (2026-09-28) brings back a dark panel for the knob-only
design, as a separate layer** — see *Panel power-off in sleep* below. A dark panel leaves the console in
whichever of the three states it was in; the router asks the panel layer first.

**What each input does on a lit panel** (handoff §8.3, minus the two dark columns). On a **dark** panel
(`ENC-22`, off by default) every turn and every press is consumed and does one thing only — lights the
panel — and so does anything within `Sleep:WakeGraceMilliseconds` (2 s) after that. **One exception
(`ENC-23`):** on a panel darkened by *deep sleep* (the Sleep pill's hold), a **VOLUME press** lights it
**and** wakes the console to the full UI in the same press — still consumed, so mute is not toggled:

| Input | Awake | Ambient | Standby |
|---|---|---|---|
| VOLUME turn | acts | **acts in place** — the readout renders on the sleep screen's own HUD host | **resumes, then acts** (`ENC-25`) — see below |
| VOLUME press / hold | acts | **acts in place** | consumed; the press **resumes** |
| SOURCE / PRESETS / TUNING turn | acts | consumed, and **wakes** to the full UI | consumed; **does not resume audio** (D22) |
| SOURCE / PRESETS / TUNING press | acts | consumed, and **wakes** | **resumes** |
| Screen tap | acts | wakes | **resumes** |

**A VOLUME turn wakes the console from Standby (`ENC-25`, 2026-10-02).** Owner: *"In normal sleep, I expect
a volume change to wake the console, but it only shows the new volume without waking."* In Standby a VOLUME
turn now wakes the console **and then applies its volume change** — after the wake, because the wake restores
the pre-sleep mute state and the turn's first detent clears mute (`ENC-4b`); the other order would leave a
console that was muted before it slept still muted. The detents of a fast spin after the first act directly
(one wake). **The other three knobs keep D22:** their turns in Standby are still consumed and only show their
current value. Two guards keep the VOLUME hold that *enters* Standby from being undone by the same hand: a
VOLUME turn does **not** wake while the VOLUME button is still held (the hold fires at 600 ms with the finger
down), nor within **500 ms** of the button's last press or release (a stray detent on letting go). Such a
turn is consumed and shows the volume, as before. Ambient is unchanged (VOLUME acts in place without waking).
On a dark panel nothing changes: the turn that lights it is spent lighting it, as is anything inside the
2 s wake grace; a VOLUME turn **after** that, on the lit Standby screen, wakes like any other. The Standby
hint line (`tap anywhere, or press any knob, to turn on`) does not mention the turn and was left as designed.

**Two things that are easy to get wrong here, both of which shipped as bugs:**

- **The idle timer must NOT call `SetSleepAsync(true)`.** Ambient is defined by playback continuing.
  The server learns about Ambient from **`Sleep.razor` reporting itself** via
  `POST /api/system/sleep-screen`, on first render and on dispose — which is also what makes all
  three ways of reaching `/sleep` one state rather than two. `MainLayout` reports the opposite on its
  own first render, which is what corrects the flag after a hard browser navigation kills the page's
  circuit before its dispose can report. ⚠ **That correction happens on the next `MainLayout`
  render, not immediately, and it does not cover an API restart** — the flag lives in memory on
  `radio-api`, so a restart while the kiosk sits on `/sleep` leaves the server reading `Awake` until
  something re-reports. See `docs/known-issues-and-future-work.md` §7 for the open follow-up.
- **A wake spends exactly one input.** `ISleepService.TryClaimWake()` is a synchronous latch, and
  `WakeState` reads `Awake` from the instant a claim is taken — earlier than either `IsSleeping`
  flipping or the browser leaving the route. Without it a fast spin would lose every detent for the
  length of a page navigation instead of one. A consumed input still publishes that knob's current
  value, so the first detent answers *where am I* and the second one moves it.

### ⚠ The screen is dark and will not come back — recovery

Read this first if you are at the cabinet and the panel is black. **You need SSH; the panel itself cannot
help you.** `ssh mmack@radio` (never the bare IP — the SSH identity is hostname-bound).

**Primary — set the display power mode directly.** This is the one that works in both dark states and
holds:

```bash
gdbus call --session --dest org.gnome.Mutter.DisplayConfig \
  --object-path /org/gnome/Mutter/DisplayConfig \
  --method org.freedesktop.DBus.Properties.Set \
  org.gnome.Mutter.DisplayConfig PowerSaveMode "<0>"
```

**Secondary — deactivate the screensaver.** Only use this if the primary is unavailable:

```bash
gdbus call --session --dest org.gnome.ScreenSaver --object-path /org/gnome/ScreenSaver \
  --method org.gnome.ScreenSaver.SetActive false
```

**The order matters, and it was measured.** The screensaver route does **not** reach DPMS-off. On
2026-09-02 the panel was found dark with `dpms=Off` while the screensaver reported `GetActive=(false,)` —
`SetActive false` is a no-op there, because the screensaver is already inactive. `PowerSaveMode` read `3`
(DRM DPMS Off) at the same moment, and setting it to `0` is what actually restored the panel. Where the
screensaver cycle did work it bought about 13 seconds before the panel went down again.

Both commands need the graphical session environment. From a plain SSH shell, import it first or every
call fails in a way that looks like the interface is missing — the incantation is in `CLAUDE.md` under
"Remote UI driving".

Check state with `cat /sys/class/drm/card1-DP-1/dpms` and the `PowerSaveMode` property — `status`, `dpms`
and `enabled` are reported independently and do not always agree.

**Restarting `radio-api` also lights the panel** (`sudo systemctl restart radio-api`): since `ENC-22` the
service powers the panel on unconditionally at start-up, and `radio-api.service`'s `ExecStopPost=` does it
again whenever the service stops.

> **Why GNOME's own screen blanking is switched off, and must stay off.** `ENC-15` established on the box
> that **the touchscreen is powered by the panel and leaves the USB bus when the panel blanks** — so touch
> cannot wake it, because no input device exists to generate the event. The rotary encoder cannot wake a
> *compositor* blank either: it exposes a hidraw node and **no evdev node at all**, so it is invisible to
> the compositor and cannot even reset the idle timer. A knob wake works only through `radio-api` reading
> hidraw and calling the unblank itself — which is exactly what `ENC-22` does, with the safety rules below
> standing in for the second wake path that does not exist. GNOME's idle blanking stays off at all three
> layers regardless: it would dark the panel with no knob wake behind it.
> Full write-up: [`archive/uat/2026-09-02-enc15-touch-wake-gate/REPORT.md`](../archive/uat/2026-09-02-enc15-touch-wake-gate/REPORT.md).

### Panel power-off in sleep — `ENC-22`

**Off by default** (`Sleep:PanelOffAfterMinutes = 0`). When set to `N > 0`, `radio-api`'s
`PanelPowerService` powers the panel off after `N` minutes of **continuous sleep screen** — keyed on the
`/sleep` page being on screen (`ISleepService.IsSleepScreenVisible`), so the 30-minute idle path counts
as well as the Sleep pill. Any knob turn or press lights it again; the input is consumed, and the screen
that comes back is the one that went dark (the browser is not touched by a panel power cycle). The panel's
own firmware splash shows for about two seconds on power-up — accepted by the owner, not a defect.

| Key (`Sleep:`) | Default | |
|---|---|---|
| `PanelOffAfterMinutes` | `0` (off) | minutes on the sleep screen before power-off |
| `EncoderStableSeconds` | `30` | the encoder must have been connected this long |
| `WakeGraceMilliseconds` | `2000` | input consumed for this long after a knob wake (the splash) |
| `SessionBusAddress` | `unix:path=/run/user/1000/bus` | where Mutter is |

Read through `IOptionsMonitor`, so an edit to `/opt/radio-console/api/appsettings.Production.json`
(which a deploy never overwrites) takes effect without a restart. The mechanism is Mutter
`org.gnome.Mutter.DisplayConfig` `PowerSaveMode` (`3` off, `0` on) — **not** the ScreenSaver route,
which never reached DPMS-off.

⛔ **The safety rules, because touch cannot wake a dark panel and the knobs are the only way back:**

1. **Never powered off unless the encoder is connected** and has been for `EncoderStableSeconds`.
2. **Encoder disconnects while dark → panel on at once**, on the connection event.
3. **Panel on unconditionally at `radio-api` start-up and at a clean stop**, and `ExecStopPost=` on
   `radio-api.service` powers it on whenever the service stops — crash, `systemctl stop`, deploy. On a box
   whose unit predates `ENC-22` the same line is the drop-in
   `/etc/systemd/system/radio-api.service.d/panel-power-on.conf`, which `deploy/provision/provision.sh`
   installs. ⚠ **`Deploy-ToLinux.ps1` installs neither** — it only runs `daemon-reload` — so a box gets
   this backstop from provisioning (or by hand), not from a deploy. `radio` has the drop-in since
   2026-09-28. **Verify systemd actually parsed it before enabling the feature** — it silently drops an
   `Exec` line it cannot parse: `systemctl show radio-api -p ExecStopPost` must show the `gdbus` argv.
4. A power-off the compositor did not **confirm** is treated as possibly landed: the panel is assumed
   dark and a power-on is sent at once (gdbus reports failure on a reply timeout, so "not confirmed"
   is not "did not happen"). A power-on the compositor did not confirm is retried (5 s, doubling to
   5 min), and until one is confirmed a knob input keeps treating the panel as dark — consumed, and
   another power-on sent.
5. The sleep screen closing by any route (REST wake, incoming call, navigation) lights the panel.

Check state: `cat /sys/class/drm/card1-DP-1/dpms` (`On`/`Off`). Recovery is the Mutter command above.

#### Deep sleep — hold the Sleep pill (`ENC-23`)

**Holding the topbar Sleep pill for 600 ms** enters Standby **and** asks for the panel to be powered off at
once — `POST /api/system/sleep` with `{ "sleep": true, "panelOff": true }` → `EnterSleepAsync`, then
`PanelPowerService.PowerOffNow` (logged with source `api-panel-off`, whoever the caller). It does **not**
depend on `PanelOffAfterMinutes`: it works with the timer off, which is the shipped default and what `radio`
runs today (its start-up log line read `PanelOffAfterMinutes = 0` on 2026-10-02). A tap on the pill is
unchanged (Standby, panel on).

- **Feedback:** from 300 ms an accent fill (40 % mix, solid bottom edge) sweeps behind the label, the encoder
  ring's schedule; at 600 ms the label steps to **SCREEN OFF**. It commits **on lift** — the pill measures
  the hold between `pointerdown` and `pointerup` (on the `Radio.Web` server, as the band pill does). On touch
  Chrome captures the pointer, so a lift anywhere commits once armed; only a `pointercancel` (a pan)
  abandons it. Only the primary button arms it. The accessible name is unchanged ("Enter sleep mode"); the
  hold is in its `aria-describedby` description.

- **Wake:** a **VOLUME press** lights the panel and leaves sleep in the same press (audio and the
  pre-sleep mute state are restored by the ordinary wake). The press is consumed — mute is not toggled
  and its release does nothing. Any **other** input (a turn, or another knob's press) only lights the panel
  onto the Standby sleep screen, as on a timer-darkened panel; a press from there wakes as usual, and since
  `ENC-25` so does a VOLUME turn made after the 2 s wake grace.
- **While the panel is dark, the kiosk's Chrome renders no frame at all, but its scripts keep running**
  (measured `UI-36`, 2026-10-02, through the kiosk's own Long Animation Frame timeline on `:9223`): in the
  two deep sleeps measured, the rendering step of one animation frame did not start until 6.8 s and 6.6 s
  after the frame began — the whole dark period — ending within ~0.2 s of the panel coming back, while that
  frame's tasks (Blazor's websocket messages) ran with no blocking time. `document.visibilityState` stayed
  `visible` throughout, so the page is never told it is hidden and nothing visibility-based (hidden-page
  timer throttling, `visibilitychange`) is involved. Anything that waits for a *rendered frame*
  (`requestAnimationFrame`, observer callbacks) waits for the panel; JS interop does not.
- **Same safety rule 1, refused rather than deferred:** no encoder, or an encoder connected for less than
  `EncoderStableSeconds`, and the panel stays on — sleep is still entered. The response says why:
  `panelOffResult` is `PoweredOff`, `AlreadyOff`, `RefusedEncoderNotConnected`,
  `RefusedEncoderNotStable` or `Unavailable` (no panel service — any non-Linux host). The Web does not
  surface a refusal on screen; it is in the API's Information log.
- Every path that lights the panel (rules 2–5 above, a knob) ends the deep sleep; a later timer
  power-off is an ordinary `ENC-22` dark panel again, where a VOLUME press only lights it.
- ⚠ **Known limitation (deferred, `ENC-23` review L1):** the panel is lit on wake by the sleep screen
  *closing*. If the kiosk never reached `/sleep` (its SignalR link was down when a LAN client held the
  pill), a REST wake produces no such edge and the panel stays dark on an awake console. A knob still
  lights it — the encoder is guaranteed connected by rules 1 and 2 — so this is a dark-but-wakeable panel,
  not a stranded one.

⚠ **Known limitation — a stale sleep-screen flag can dark a panel someone is using by touch.** The
server learns the sleep screen is gone from `Sleep.razor`'s dispose report (best-effort, 2 s) and
`MainLayout`'s corrective first-render report (fire-and-forget). If both are lost — a WiFi blip during
a hard navigation — `IsSleepScreenVisible` stays `true` on an ordinary page, and `N` minutes later the
panel powers off mid-use, because touch input never reaches `radio-api` to restart the countdown.
Before `ENC-22` the same stale flag cost one consumed knob input. It is still knob-wakeable, so it is
an annoyance rather than a lock-out; closing it needs a periodic re-report from the page, which is the
same open follow-up `docs/known-issues-and-future-work.md` §7 records for the flag not surviving an API restart.

---

### Driving the knobs from software — the ENC-17 harness

**`tools/encoder-harness/virtual_encoder.py` turns "a human must turn each knob" into "a script
can."** It creates a real USB HID device carrying the RotaryUsb identity and report descriptor and
injects genuine Input Report `0x01` frames, so the shipped `HidRotaryEncoderService` opens it,
decodes it and acts on it exactly as it does the physical device — same udev rule, same HidSharp
enumeration, same decoder, same `ENC-1` accumulator semantics. It is not a mock, and nothing in the
console is modified, reconfigured or restarted to accommodate it.

```bash
scp tools/encoder-harness/virtual_encoder.py mmack@radio:/tmp/
ssh mmack@radio "sudo python3 /tmp/virtual_encoder.py -c 'turn 0 3' -c 'hold 0 900'"
```

`turn` / `offline-turn` / `press` / `release` / `tap` / `hold` / `idle` / `detach` / `attach`.
Encoders are `0 = VOLUME, 1 = SOURCE, 2 = PRESETS, 3 = TUNING`. Full command table, design
rationale and the recovery procedure: **`tools/encoder-harness/README.md`**.

**It takes the real device's identity (`cafe:4005`) and unbinds the real encoder for the duration**,
rebinding it on exit. A distinct VID/PID via `RotaryEncoder:VendorId`/`:ProductId` was rejected
because it moves UAT off the shipped configuration at exactly the layer under test, and because an
override left behind points the console at a device that does not exist — the real knobs then stay
dead across reboots with nothing on screen to say why.

**It cannot be left running by accident.** stdin EOF exits, `--max-seconds` (default 300) is a hard
watchdog, `SIGINT`/`SIGTERM`/`SIGHUP` exit cleanly, and teardown runs in a `finally:` on every exit
the process can observe. `usbipd` is a child with `PR_SET_PDEATHSIG=SIGKILL` so the kernel reaps it
even when the harness cannot clean up. There is no unit file and no autostart, deliberately.

⚠ **`SIGKILL` is the exception and leaks.** Measured 2026-09-03: usbipd died as designed, but the
configfs gadget and the vhci attachment both survived, leaving a virtual `cafe:4005` enumerated and
the real encoder unbound. What survives is **inert** — every report originates from a typed command,
so an undriven harness sends nothing and the `ENC-3` synthetic-volume hazard is not reachable from a
leak; the real cost is that the physical knobs stay dead. **Recover with
`sudo python3 /tmp/virtual_encoder.py --cleanup`** — or just start the harness again, which tears
down leftovers on the way in and rebinds the real encoder on the way out. A reboot also clears it.

⚠ **`/dev/uhid` does not work for this, despite being present on the appliance.** A uhid device is
parented to `/sys/devices/virtual/...` and so has no USB ancestor. The shipped udev rule matches
`ATTRS{idVendor}`, which resolves by walking up to a USB parent, so it never fires — workaroundable.
**HidSharp is not**: measured 2026-09-03, with a uhid `cafe:4005` device present and readable,
`DeviceList.Local.GetHidDevices()` did not list it at all, so `GetHidDevices(0xCAFE, 0x4005)`
returned 0 and even the `DevicePath` override could not select it. HidSharp's Linux backend resolves
vendor and product from the USB parent's sysfs attributes. Hence the usbip loopback gadget, which
needs `usbip-vudc`, `vhci-hcd`, `libcomposite`, `usb_f_hid` and the `usbip`/`usbipd` binaries —
**all already installed on this box**. `dummy_hcd`, the more usual virtual UDC, is *not* available
for this kernel.

**The harness answers the configuration handshake**, so the console reaches `Configured` rather than
sitting on the tightened clamp — otherwise a clamp measurement would silently measure the wrong
thing.

**What it proved on the appliance, 2026-09-03** (against `5e571b8`): the service reports
`Encoder report length 107 bytes (movement accumulators: true)` and verifies its configuration on
attempt 1; a turn moves volume at 2% per unit; the `ENC-3` per-event clamp holds at ±6 units
(±12 points) against single events of 20 and 50 detents — ⚠ **those two figures are pre-`ENC-20`
and are kept as dated history, not as current behaviour; the live values are 1% per unit and ±4
units, which is also ±4 points** — the `ENC-4` HUD renders left-anchored at
its band; a 900 ms hold on encoder 0 synthesises a long press with the progress ring while a 200 ms
hold does not; and **`ENC-1`'s re-baseline rule holds across a real USB disconnect — 50 detents
accrued while unplugged produced a 0-point jump on replug.**

⚠ **It does not replace the owner's hand on the panel.** Feel, acceleration and whether a spin
*sounds* right are still his. It also does not exercise the firmware: acceleration tiers,
`step_size` and detent density are the device's, and the harness asserts a movement value where the
real device would compute one.

## 2. Phone Call Integration (RotaryPhone)

Connects to an external **RotaryPhone** server via SignalR to receive incoming call notifications. When a call comes in, the Radio Console:
1. Ducks the current audio
2. Plays a ring sound (if configured)
3. Announces the caller name/number via TTS

### Prerequisites

- A running **RotaryPhone** server instance with:
  - A SignalR hub at `/hubs/phone`
  - (Optional) A contacts REST API for caller name lookup

### Setup Steps

**Step 1: Note the RotaryPhone server address**

The RotaryPhone server exposes two endpoints:
- **SignalR Hub:** `http://<phone-server>:5555/hubs/phone`
- **Contacts API:** `http://<phone-server>:5555`

Replace `<phone-server>` with the actual hostname or IP.

**Step 2: (Optional) Place a ring sound file**

If you want a ring sound before the TTS announcement, place a WAV or MP3 file on the Radio Console host:

```bash
# Example: copy a ring sound to the media directory
cp phone-ring.wav /opt/radio-console/media/sounds/phone-ring.wav
```

**Step 3: Enable in configuration**

Edit `appsettings.json` (or `appsettings.Production.json`):

```json
{
  "PhoneIntegration": {
    "Enabled": true,
    "HubUrl": "http://<phone-server>:5555/hubs/phone",
    "ContactsApiBaseUrl": "http://<phone-server>:5555",
    "RingSoundPath": "media/sounds/phone-ring.wav",
    "RingPriority": 9,
    "AnnouncementPriority": 9,
    "ReconnectBaseDelayMs": 2000,
    "ReconnectMaxDelayMs": 30000
  }
}
```

Configuration fields:
| Field | Description | Default |
|-------|-------------|---------|
| `Enabled` | Master switch for phone integration | `false` |
| `HubUrl` | RotaryPhone SignalR hub URL | `http://radio:5004/hub` |
| `ContactsApiBaseUrl` | RotaryPhone contacts REST API base URL | `http://radio:5004` |
| `PlayRingSound` | Play ring sound through radio speakers (disable when physical phone rings) | `false` |
| `RingSoundPath` | Path to ring sound file (relative to app root, or absolute) | `media/sounds/phone-ring.wav` |
| `RingPriority` | Audio ducking priority for the ring sound (1-10) | `9` |
| `AnnouncementPriority` | Audio ducking priority for TTS caller announcement (1-10). Since `AUD-87` (2026-10-02) one above a notification's default 8, so a doorbell plays alongside the caller's name instead of replacing it. ⚠ A row in the SQLite config store outranks this default — `radio`'s store holds `8` (read 2026-10-02) | `9` |
| `ReconnectBaseDelayMs` | Initial reconnection delay in ms (doubles on each retry) | `2000` |
| `ReconnectMaxDelayMs` | Maximum reconnection delay cap in ms | `30000` |

You can also configure these from the Web UI: **System Config → Integrations → Phone Integration**.

**Step 4: Restart the API service**

```bash
sudo systemctl restart radio-api
```

**Step 5: Verify connection**

```bash
journalctl -u radio-api --no-pager --since "1 min ago" | grep -i phone
```

Success:
```
Connecting to RotaryPhone hub at http://<phone-server>:5555/hubs/phone
Connected to RotaryPhone hub
```

If the RotaryPhone server isn't running yet:
```
Could not connect to RotaryPhone hub at http://... Will retry.
```

This is safe — the client retries with exponential backoff and will connect automatically when the server becomes available.

### SignalR Hub Protocol

**The contract, read from RotaryPhone's source (`SignalRNotifierService.OnStateChanged`), not assumed** —
corrected by `PHN-12` (2026-10-02):

```
CallStateChanged(string phoneId, string state)    // state: Idle | Dialing | Ringing | InCall
IncomingCall(string phoneId, string phoneNumber)   // sent right after Ringing, only when the number is known;
                                                    // the number may be the literal "Unknown"
```

A caller-ID update mid-ring (the real number replacing `"Unknown"`) re-sends both. No call id, contact name
or photo travels on the hub. Both clients bind exactly these:

- **Radio.API** (`PhoneCallClient`) raises **Ringing** from `IncomingCall`, with the number; a caller-ID update
  raises again and restarts the announcement with the better name. The bare `CallStateChanged(…, "Ringing")`
  raises nothing of its own, but resets the ring, so a missed `Idle` cannot silence the same caller's next
  call. `"Unknown"` is raised as **no number**, so the announcement says "Unknown caller" and nothing is
  looked up or reported back. Every other state is raised as it arrives and clears the caller.
- **Radio.Web** (`PhoneHubService`) feeds both events to the Phone page and the incoming-call banner.

⛔ **Until `PHN-12` Radio.API bound `CallStateChanged` as `(state, phoneNumber)`**, plus a three-argument
overload nobody sends, and never subscribed to `IncomingCall`. The phone id was parsed as the state, which
matches no arm below, so every event read as `Idle`: **the incoming-call announcement never ran on the box**
(its retained logs show `Phone call state:` lines, all `Idle`, never `Ringing`). `PhoneCallClientContractTests`
(Radio.API.Tests) now drives the real client over a real SignalR connection to a hub that sends exactly the
two calls above. Radio.Web's `PhoneHubService` always bound them correctly.

The API maps the `state` string leniently:

| State Values | Maps To |
|-------------|---------|
| `"ringing"`, `"ring"`, `"incoming"` | Ringing (raised from `IncomingCall`, see above) |
| `"incall"`, `"in_call"`, `"active"`, `"answered"` | InCall |
| `"ended"`, `"hangup"`, `"idle"` | Ended |
| Anything else (including `"Dialing"`) | Idle |

**Ringing** starts the caller-name announcement (ring sound first, if `PlayRingSound`). **Ended** and
**Idle** stop it — **only it** (`AUD-87`, 2026-10-02). Each ringing call's announcement runs under its own
cancellation token, and the hang-up cancels that token, so a doorbell or other notification playing
alongside the caller's name keeps playing. A new Ringing also cancels the previous call's announcement.
Before `AUD-87` the hang-up called `IAnnouncementService.StopAsync`, which stops every announcement.

### Caller names: two sources, one rule (`PHN-14`)

Every caller-name consumer — the API's spoken announcement (`PhoneContactLookupService`, called by
`PhoneCallIntegrationService` when the event carries no name) and the Web's incoming-call banner
(`IncomingCallBannerService`) — asks the same two sources in the same order (the banner asks the API's lookup
directly, not the Phone page's local contact index, so it names the caller as the announcement does):

1. **The stored synced phone books (PBAP)** — every phone ever synced, **whether or not one is connected**:
   the connected phone first, then the most recently synced, then the rest. The Web asks through
   `GET /api/bluetooth/pbap/lookup`; the API reads the repository directly.
2. **RotaryPhone's contacts** — `GET {ContactsApiBaseUrl}/api/contacts` (a list,
   `[{ "id", "name", "phoneNumber", … }]`), matched locally.

Matching is one rule everywhere (`PhoneNumberNormalizer.TryFindMatch`, and the same tiers in the PBAP
repository's SQL), in two tiers:

- **Exact** — the digits, with the North American country code dropped, so `+19195550123`, `19195550123` and
  `9195550123` are one number.
- **Local entry** — a stored number of exactly **seven** digits (no area code) equal to the caller's last seven.
  A stored 10- or 11-digit number matches **only** on the full number, never on its last seven, so a stranger in
  another area code who shares a contact's last seven digits is not named.

Ranking is **match quality first, then source**: synced-exact, then RotaryPhone-exact, then synced local entry,
then RotaryPhone local entry. Within the synced tiers, the connected phone first, then the most recently synced.
`pbap/lookup` reports `isExactMatch` so the banner can rank the same way. If nothing matches, the announcement
uses the raw number and the banner shows it formatted. (Owner rulings, 2026-10-03: *"You're suggestions are fine
for both"*.)

⚠ **Before `PHN-14` (2026-10-03) neither fallback worked as documented.** `pbap/lookup` answered
`404 "No device currently connected"` whenever no phone was connected — measured on the box for a number that was
in the stored phone books — and the API asked RotaryPhone for `/api/contacts/lookup?phone=`, a route it has
never had (`GET /api/contacts/{id}` read `lookup` as an id, so every request 404'd). The Web banner's RotaryPhone
fallback did work: it has always read the list.

Until those rulings the last-seven tier matched any stored number ending in the same seven digits, and the
synced phone book won on any match, so a lookalike in one phone book could outrank an exact RotaryPhone contact.

### PBAP Contact Sync

Radio.API can download contacts from the connected phone's phonebook via Bluetooth PBAP (Phone Book Access Profile). These contacts are used for caller ID resolution during incoming calls.

**How it works:**
1. A Python helper script (`pbap_download.py`) manages the D-Bus session bus connection to BlueZ's obexd
2. It creates an OBEX PBAP session, selects the internal phonebook, and downloads all contacts as a VCF file
3. The VCF is parsed (vCard 2.1/3.0 with quoted-printable decoding) and stored in SQLite
4. Phone number lookup uses an exact match first, then a stored 7-digit local entry against the caller's last seven digits — across every stored phone book, not only the connected phone's (`PHN-14`; see *Caller names* above)
5. After sync, the BT connection is automatically restored (OBEX teardown causes a temporary disconnect)

**Prerequisites:**
- `bluez-obexd` installed and enabled as a user service: `systemctl --user enable --now obex`
- `python3` with `dbus-python` and `PyGObject` packages (standard on Ubuntu)
- `DBUS_SESSION_BUS_ADDRESS` environment variable set in the radio-api systemd service
- Phone must be paired and have granted PBAP access (Android prompts on first access)

**Configuration** (`appsettings.json` → `Bluetooth:Pbap`):

| Field | Description | Default |
|-------|-------------|---------|
| `AutoSyncOnConnect` | Automatically sync contacts when a phone connects | `true` |
| `SyncStaleThresholdHours` | Hours before contacts are considered stale and re-synced | `24` |
| `TransferTimeoutSeconds` | Max seconds to wait for PBAP transfer to complete | `30` |

**REST API** (`/api/bluetooth/pbap`):

| Method | Path | Description |
|--------|------|-------------|
| `POST` | `/sync?deviceAddress=XX:XX:XX:XX:XX:XX` | Trigger manual sync (uses connected device if omitted) |
| `GET` | `/contacts?deviceAddress=XX:XX:XX:XX:XX:XX` | List synced contacts for a device |
| `GET` | `/lookup?phoneNumber=5551234567` | Look up a contact by phone number in every stored phone book (connected phone first, then most recently synced); `404 "No contact found"` when none has it. Works with no phone connected (`PHN-14`) |
| `GET` | `/status` | Sync status for all devices |

**Operational notes:**
- PBAP sync causes a brief BT audio interruption (~5 seconds) as OBEX uses a separate RFCOMM channel
- The service uses `PrivateTmp=true` in systemd, so temp files are written to `/opt/radio-console/data/` (not `/tmp`) to avoid mount namespace mismatch with obexd
- A `SemaphoreSlim` prevents concurrent sync attempts from auto-sync and manual API calls
- On first connect from a new phone, Android will prompt to allow phonebook access — the user must approve on the phone

### How It Works

When an incoming call is detected (`Ringing` state):

1. The `PhoneCallIntegrationService` looks up the caller name:
   - First checks the stored PBAP phone books (local SQLite) — every synced phone, connected or not
   - Falls back to RotaryPhone's contacts list (`GET /api/contacts`), matched locally
2. If a ring sound file exists at `RingSoundPath`, it plays the sound followed by a TTS announcement (e.g., "Incoming call from John Smith")
3. If no ring sound, just the TTS announcement plays
4. Audio ducking lowers the main audio during the announcement
5. The resolved caller name is reported back to RotaryPhone via SignalR (`ReportCallerResolved`)
6. When the call ends (`Ended` or `Idle`), the announcement stops and audio returns to normal
7. Call state changes are broadcast to the Web UI in real-time via SignalR

### The incoming-call banner (`PHN-11`)

A ringing call puts a large banner over the console: **"INCOMING CALL"**, the caller, and an **Ignore**
button. It shows on every page and on the sleep screen, alongside the announcement — it does not replace or
silence it. Design: [`archive/design-handoffs/2026-10-02-incoming-call-banner.md`](../archive/design-handoffs/2026-10-02-incoming-call-banner.md).

| | |
|---|---|
| **Where the state lives** | `Radio.Web/Services/IncomingCallBannerService.cs`, one per browser circuit, fed by `PhoneHubService`'s `CallStateChanged` and `IncomingCall`. Hosts: `MainLayout` and `/sleep` (`Components/Shared/IncomingCallBanner.razor`). |
| **Caller line** | Contact name (from the API's PBAP lookup across every stored phone book, then RotaryPhone's `/api/contacts`; see *Caller names*) with the number under it; the formatted number alone; or **Unknown caller / No caller ID**. A monogram for a contact, a glyph otherwise — no photo exists in any contract. A caller-ID update upgrades the line in place. |
| **Closes on** | A touch anywhere outside the Ignore column (the call keeps ringing; the announcement is untouched). The call being **answered** (`InCall`: a 600 ms **ANSWERED** beat, then a fade). The call **ending** (`Idle`: the caller hung up, the ring timed out, or Ignore worked — **CALL ENDED**, same beat). |
| **Safety net** | While a call is tracked, each ringing phone's `GET /api/phone/status?phoneId=` is re-read every 3 s, one read at a time: a hang-up lost to a hub reconnect still closes the banner, and RotaryPhone's `CallId` in that answer splits a new call off an old one whose `Idle` was lost. If nothing confirms the ring for 90 s (RotaryPhone unreachable), the banner closes on its own. |
| **Sleep** | On `/sleep` the banner covers the sleep screen and the page reports the screen hidden, which **lights a dark panel** (`ENC-22` off-timer or `ENC-23` deep sleep) **without waking the console** — parked music stays parked. When it closes the screen is reported visible again, and `ENC-22`'s timer restarts from its full period. ⚠ With `PanelOffAfterMinutes = 0` (the box), a call during deep sleep therefore leaves the panel lit on the sleep clock until someone sleeps it again; the Web cannot restore deep-dark without an API change (design Q3). A touch on the banner never wakes the console, and neither does a key on the covered sleep screen (Escape closes the banner). ⚠ In **Ambient** (the 30-minute idle clock, music playing) the server counts the console as Awake while the banner covers the screen, so a knob acts as on the awake console instead of waking it; Standby is unaffected. While covered, `/sleep` also hosts the fixed-position knob readout, above the banner. On normal pages a ring lifts the 5-minute idle dim and restarts the 30-minute idle-to-sleep timer. |
| **More than one call** | RotaryPhone refuses a second inbound call on a ringing phone, so a second `IncomingCall` is the same call with a better number. A ring on another phone id shows the newest; when it ends the banner falls back to the other. A touch-closed banner stays closed for that call; the next call shows again. |
| **Logging** | Nothing at Information (`Radio.Web`'s console sink is unrestricted — `PHN-5`). Numbers only through `LogSafeText.ForPhone`; names never. |

**Ignore** — on the banner, and on the Phone page hero (which said **Reject**, disabled, until `PHN-13`) —
asks RotaryPhone to decline the ringing call: `POST /api/phone/decline?phoneId=…` (RotaryPhone's
`PhoneController.Decline`, shipped 2026-10-03; it defaults to the phone id `default`). The answers
(`PhoneApiService.DeclineCallAsync`):

| RotaryPhone answers | Meaning | Banner / hero |
|---|---|---|
| `200 {"declined": true}` | Declined; the `Idle` broadcast follows synchronously | **ENDING CALL** / *Ending call…* until the call leaves Ringing; still ringing (or unanswered) 5 s after the tap → the error |
| `409 {"declined": false, "state": "InCall"}` | The handset was lifted first; the call goes on (the route never hangs up an answered call) | Closes quietly with the **ANSWERED** beat / resets. **No error** |
| `409 {"declined": false, "state": "Idle"}` (or any other `409`) | The caller gave up, or the ring timed out | Closes quietly with **CALL ENDED** / resets. **No error** |
| `404`, 5xx, transport failure, a 2xx without `"declined": true` | Failed | *"Couldn't end the call. Try again."*; Ignore works again |

**Both Ignores are switched off** — `RotaryPhone:DeclineSupported` ships `false`, and RotaryPhone asked that it
stay off until the owner's real-call test passes. Until then Ignore is shown disabled with *"Not available yet.
Answer and hang up on the phone, or let it ring."* To switch it on (the same with `false` switches it off):

```bash
curl -s -X POST http://radio:5000/api/configuration/RotaryPhone \
  -H 'Content-Type: application/json' -d '{"DeclineSupported": true}'
```

That writes `rotaryphone:DeclineSupported = true` to the shared config store; radio-web reads the store through
its bridge on top of the shipped `false`, reloads it on the API's `ConfigChanged` push, and both Ignores read the
flag on every use — so the next call has it (if the push was missed: `sudo systemctl restart radio-web`). Pinned
end to end by `RotaryPhoneDeclineEnableStepTests`.

`simulate/hook?offHook=false` reaches the same `CallManager.HangUp()` and is deliberately not used: it is
unconditional, so a tap landing just after the handset is lifted would cut off the answered call.

What the caller experiences, per RotaryPhone's reply (`RotaryPhone/docs/handoffs/radioconsole-decline-endpoint-reply.md`,
read from code, not yet observed): **Bluetooth/HFP** — the cell rejects the call; the carrier usually sends the
caller to voicemail (some play busy). **Google Voice** — the GV leg is answered at INVITE, so the caller hears the
call drop, with no voicemail. **SIP trunk** — probably keeps ringing on the caller's end until the provider's
no-answer timeout.

### Troubleshooting

- **"Disconnected" but server is running:** Check firewall rules, verify the hub URL is reachable from the Radio Console host with `curl http://<phone-server>:5555/hubs/phone/negotiate`
- **No announcement on ring:** Check TTS engine availability in **System Config → Event Sources**. Ensure a TTS engine (Google or Azure) is configured, with its API key present. Both engines are cloud services and there is no offline fallback, so announcements also go silent whenever the network is down - see the `TTS-9` note in [SYSTEMCONFIGURATION.md](configuration.md#text-to-speech-tts-setup)
- **Wrong caller name:** See *Caller names* above — an exact match beats a local-entry match, and the synced phone books beat RotaryPhone's contacts within a tier; a 7-digit local entry still matches any area code. `GET /api/bluetooth/pbap/lookup?phoneNumber=…` shows what the phone books answer (and `isExactMatch`)
- **Ring sound doesn't play:** Verify the file exists at the configured path and is a valid WAV or MP3

### Google Voice (gvbridge) Messages

The same RotaryPhone service exposes a Google Voice bridge that the Web UI consumes for the unified **Messages** feed on `/phone` (voicemail + texts). Like the rest of the phone integration, Radio Console consumes it over REST/SignalR **only** — no GV backend runs in-process.

**Base host:** `radio:5004` (same RotaryPhone service as the call integration above).

**REST (read), under `/api/gvbridge/*`:**

| Method | Route | Returns |
|--------|-------|---------|
| GET | `/api/gvbridge/status` | `{ available, activeMode, sipRegistered?, cookiesValid? }` — drives the reconnecting banner + Send gate |
| GET | `/api/gvbridge/voicemail?count=&pageToken=` | `VoicemailListDto` (paged) |
| GET | `/api/gvbridge/voicemail/{id}` | `VoicemailItemDto` |
| GET | `/api/gvbridge/voicemail/{id}/audio` | voicemail recording (bind an **absolute** URL — see gotcha) |
| GET | `/api/gvbridge/sms/threads?count=` | `SmsThreadListDto` |
| GET | `/api/gvbridge/sms/threads/{threadId}?count=` | `SmsThreadMessagesDto` |
| POST | `/api/gvbridge/sms/send` | `SendSmsResponse` — **shipped** on RotaryPhone, dark behind their `GVBridge:EnableSmsSend=false` (returns `409` + `Code:"send_disabled"`). Gated on our side by `RotaryPhone:Gv:SendEnabled` (PR3). **Response shapes have diverged — reconcile before flipping** (see FUTURE-WORK §12 item 2) |

**REST (mark-read / durable read-state, PR4 — ADR-024):** gated by `RotaryPhone:Gv:MarkReadEnabled` (consumer flag); body `{ "isRead": true }`; returns the updated DTO; `200`→DTO, `404`→gone (null), **`409 markread_disabled`→null and LATCHED** (their `GVBridge:EnableMarkRead` is off — GV-6 logs one Warning and stops POSTing until `radio-web` restarts), `502`/other non-2xx→null but the UI keeps its optimistic flip and reconciles on the next list/poll/push; **no client-side auto-retry**.

| Method | Route | Returns |
|--------|-------|---------|
| POST | `/api/gvbridge/voicemail/{id}/read` | updated `VoicemailItemDto` (`isRead` authoritative) |
| POST | `/api/gvbridge/sms/threads/{threadId}/read` | updated `SmsThreadDto` (`hasUnread` authoritative) |

**SignalR push:** rides the existing `/hub` RotaryHub connection (consumed by `PhoneHubService`):
- `SmsReceived` → `PhoneHubService.GvSmsReceived` (`SmsMessageDto`)
- `VoicemailReceived` → `PhoneHubService.GvVoicemailReceived` (`VoicemailItemDto`)
- `ReadStateChanged` → `PhoneHubService.ReadStateChanged` (`ReadStateChangedDto { Kind, Id, ThreadId, IsRead, ChangedAtUtc }`, PR4) — unified read-state change. RotaryPhone broadcasts **unconditionally, including back to the originator**, so consumers MUST de-dupe by `(id-or-threadId + isRead)` (see the `ReadStateReconciler` gotcha below). Unknown `Kind` is ignored defensively.

> **GV SMS is NOT the same product as VoIP.ms trunk SMS.** Trunk SMS rides `GvTrunkHubService.SmsReceived` on `/hubs/gvtrunk` with a different payload. The C# event for GV SMS is deliberately named `GvSmsReceived` so the two can't be confused. Do not merge or rename them. (ADR-022 §4.3.)

**Config keys** (`appsettings.json`; per-machine overrides in `appsettings.Production.json`):

```json
"RotaryPhone": {
  "ApiBaseUrl": "http://radio:5004",
  "HubUrl": "http://radio:5004/hub",
  "Gv": {
    "SendEnabled": false,        // flip true when POST /sms/send ships (PR3)
    "MarkReadEnabled": false,    // flip true when the two POST .../read routes ship (PR4)
    "StatusPollSeconds": 10,     // GvBridgeStatusService poll interval
    "AuthKey": ""                // set to enable X-RotaryPhone-Auth header (OFF today)
  }
}
```

**Gotchas:**
- **The browser no longer fetches voicemail audio at all (`PHN-2`).** `VoicemailItemDto.AudioUrl` is still RotaryPhone's contract field and is still server-relative, but nothing in `Radio.Web` binds it or rebuilds it: `GvBridgeApiService.GetVoicemailAudioUrl` is **deleted**, and so is the `<audio>` element it fed. `Radio.API` fetches the recording itself through `GvMedia` (ADR-029 D3) and plays it on the audio engine. ⚠ *Previously* this entry said to always rebuild the URL absolute against `http://radio:5004/...`; that advice is for a code path that no longer exists.
- **A failed conversation load is NOT an empty conversation (GV-8 / UAT F-1).** `GetSmsThreadMessagesAsync` returns `GvResult<SmsThreadMessagesDto>` — `Success` / `HttpError` (with `StatusCode` + RotaryPhone's `error`/`code` discriminator) / `Timeout` / `Transport` / `Malformed` — precisely because it used to map all of them to `null`, which `PhonePage` then coalesced with `?? new()` into an empty list. A 502 and a genuinely empty thread became byte-identical, and the pane rendered **"Start the conversation below."** with no error, no spinner and no retry. The conversation pane now branches **skeleton → error → empty → list** in that order, so the empty copy is reachable only for a real zero-message result. Two consequences worth holding: **(a)** a group thread (id containing `/`) returns a genuine **HTTP 200 with `messages: []`** because RotaryPhone never decodes the `%2F` — from our side that IS an empty, and rendering it as one is correct, not a bug (their fix is tracked as a cross-repo item); **(b)** the failure is **invisible to browser instrumentation** — Blazor Server fetches server-side over SignalR, so the UAT saw 0 console errors and 0 failed requests. The only probe is `journalctl -u radio-web --since '-30min' | grep 'Failed to get GV SMS thread'` — keep it bounded with `--since`, do not tail; the box is an Intel N100 and heavy journald reads compete with the audio pipeline. **`GvResult<T>` is the reusable shape** — GV-6 adopts it for the mark-read methods rather than inventing a second mechanism.
- ⛔⛔ **RETRACTED 2026-09-08 — `psidtsAgeSeconds` IS THE FIELD THAT LIES. Do not use it for health.** It is **not** a PSIDTS clock; it is an *age-of-last-**load*** clock. `GVApiAdapter.cs` stamps `_psidtsRefreshedAt = UtcNow` on **every reload** (`:728` `ReloadCookiesAsync`, `:397` `ActivateCoreAsync` — the restart path), so loading a two-day-old cookie off disk resets it to zero. **Captured live during the 83-minute outage of 2026-09-08, while the bridge was dead and returning us 502s on every call: `psidtsAgeSeconds: 608`** — inside the "healthy" band below. A second capture read `656`. **The rule below would have reported the surface healthy through the entire outage.**
  ⚠ **Why it looked honest for six weeks, which is the dangerous part:** in steady state a rotation mints a new PSIDTS *and* reloads it in the same instant, so load-time and mint-time coincide and the field is accurate **by coincidence**. Both confirmations below were taken during steady-state operation. It decorrelates on exactly the three occasions that matter — **after a restart, after a recovery, and after adopting a stale browser session.** So it is trustworthy precisely when you do not need it.
  ✅ **Use instead:** `unhealthy = !cookiesValid || !available || degraded || authBlackout || lastApiSuccessAt is null or older than ~2 min`. **`lastApiSuccessAt` is the field this doctrine should have named** — it cannot be faked by a reload, because it moves only when a real authenticated call actually succeeded. It was `null` throughout the outage. `cookiesValid` also held correctly in both failure states and is cheaper to read.
  ⚠ **Also retracted: "the sibling fields lie" is only half true.** They lie in one failure state (adapter active, auth failing) and are **honest** in the other (adapter inactive — everything reads `false`). That is why no single boolean works and the predicate above is a shape.
  ⚠ **RotaryPhone is fixing the field in place** to report true, persisted age. Two consequences: a restarted process may report a genuinely **large** value where it once reported a small one, and **unknown mint time becomes `null`**, which was previously impossible. We hold **zero code references** to this field, so nothing needs a parser change — but do not reintroduce one against the old semantics.
  _Superseded text, kept because the reasoning below about the ~11-minute lifetime is still correct and only the field choice was wrong:_ **`psidtsAgeSeconds` is the ONLY trustworthy field on `GET :5004/api/gvbridge/status` — and it is a live blackout clock.** Twice-confirmed (2026-07-31 root-cause pass and the GV-8 UAT). Google's PSIDTS cookie is good for ~11 minutes; RotaryPhone's CDP refresh only fires every ~20, with no reactive refresh on 401 — so GV auth is dead for roughly **9 minutes out of every 20**, on a wall clock that is independent of anything we do. Read it as: **`< 660` healthy · `660–1200` blackout (expect HTTP 502 on every GV read) · resets at ~1200.** The sibling fields **lie** — `{"available": true, "degraded": false, "cookiesValid": true, "psidtsAgeSeconds": 707}` was captured while both SMS endpoints were returning hard 502s, which is exactly why our "Google Voice is reconnecting" banner (`PhoneMessagesPanel.razor:14-20`) never fires in the window it exists for. **Practical consequence: any test of this surface that does not record `psidtsAgeSeconds` (or wall-clock time) produces results that look random.** That is how a previous pass came to hypothesise throttling — a hypothesis the logs then falsified three ways (401 never 429; failure tracks wall-clock not request volume; recovery lands on fixed boundaries). Prefer this one-shot probe over reading journals; the box is an Intel N100 and heavy journald reads compete with the audio pipeline. _Both the refresh interval and the dishonest health fields are RotaryPhone-side items, tracked in [`CROSS-REPO-HANDOFFS.md`](queue/CROSS-REPO-HANDOFFS.md) § Cross-repo handoffs #6._

  ```bash
  curl -s http://192.168.86.50:5004/api/gvbridge/status
  ```

- **Read-state is durable via GV write-through (PR4 / ADR-024), behind `RotaryPhone:Gv:MarkReadEnabled`.** When the flag is ON, heard/read persists to Google Voice (the single source of truth); RadioConsole keeps **no local read-state store** — list endpoints' `isRead`/`hasUnread` are authoritative on every (re)load. When the flag is OFF (today), read-state is per-circuit optimistic only and any list reload — hard reload, the Refresh button, or error-retry — re-derives from `isRead`/`hasUnread`. Missed calls count toward the topbar `/phone` badge (owner decision 2).
- **The de-dupe invariant (ADR-024 §9) — the one correctness rule.** Every mark yields ≥2 signals: the mark route's returned DTO **and** the echoed `ReadStateChanged` broadcast (RotaryPhone re-broadcasts unconditionally, including back to the originator); a 502 adds a third "keep optimistic, reconcile later" path. All collapse to one badge state via `ReadStateReconciler`, keyed by `(id-or-threadId + isRead)` — applying an already-applied mark is a no-op (no re-render, no flicker).
- **Two-flag distinction.** `RotaryPhone:Gv:MarkReadEnabled` is **our consumer flag** (gates whether our seam calls the route). RotaryPhone's server-side `GVBridge:EnableMarkRead` is **their config flag** (gates whether their already-shipped route acts or returns the dark rejection). Both default `false` and are independent — **flip theirs first**, confirm the route no longer rejects, then flip ours. Their `GVBridge:AllowMarkUnread` (also `false`) separately gates `isRead:false`, which we never send. **GV-6: the skew is now self-announcing, and un-latching needs a restart.** If ours is on while theirs is off, the first mark-read logs one Warning containing **`GV mark-read is dark`** and then suppresses every further mark-read POST for the life of the process. Probe with `ssh mmack@radio "journalctl -u radio-web --since '-2h' --no-pager | grep 'GV mark-read is dark'"` — **bounded, never tailed**, and **not** `journalctl -p warning`: `radio-web.service` sets no `SyslogLevelPrefix`, so every line it writes is journald priority `info` regardless of Serilog level. **After RotaryPhone enables their flag, `sudo systemctl restart radio-web`** — nothing in-process can clear the latch, because the status payload carries no mark-read capability field.
- **Mark-read auth is auto-covered.** The two `POST .../read` routes ride the `/api/gvbridge/*` prefix gate and reuse `RotaryPhone:Gv:AuthKey` via the existing `RotaryPhoneAuthHandler` — no new auth key (ADR-024 §7).
- **`RotaryPhoneAuthHandler` is OFF** until `Gv:AuthKey` is set. ~~A native `<audio>` element can't send that header, so an auth-gated audio endpoint would break the direct-`<audio>` approach (ADR-022 §8.1).~~ **Superseded by [ADR-029](decisions/2026-08-03-gv-audio-through-engine.md) (2026-08-03):** voicemail audio no longer goes to the browser at all — Radio.API fetches it server-side through `GvMediaClient`, which *can* attach the header. **The "keep the audio endpoint unauthenticated" constraint is dissolved and the standing cross-repo ask should be withdrawn** (`docs/BUILDER_QUEUE.md` § Carried risks #3). Note the closure depends on Radio.API holding its own `GvMedia:AuthKey` — it would *not* hold under an opaque-URL design (ADR-029 §10.1).

#### Second consumer: the kiosk desktop launcher (`radio-console-open`)

Since 2026-08-18 the Web UI is **not** the only thing in this repo that leans on the GV bridge.
`deploy/debian-x64/kiosk/bin/radio-console-open` — the "Radio Console" desktop icon, installed to
`/usr/local/bin` by `setup-kiosk.sh` — probes the bridge and, when it is down, **invokes**
`gv-bridge-ensure.sh` to bring it back.

- **`gv-bridge-ensure.sh` is RotaryPhone-owned, and this is invoke-and-probe only.** The launcher
  calls it and reads its exit code, and does nothing else with it: it never writes, installs,
  edits or owns bridge startup, never touches the watchdog or nightly timers, and never `pkill`s
  the bridge. **The entire contract is two things — a path and an exit code.** The path is
  resolved from a candidate list at runtime (`~/bin/` → `/usr/local/bin/` →
  `/opt/rotary-phone/bin/`) because RotaryPhone is bringing the script under version control and
  may relocate it; a relocation then degrades to a *reported* failure rather than a wrong one.
- **The launcher checks liveness, never auth**, and it reads `psidtsAgeSeconds` by exactly the
  rule above plus one thing this doc had not needed to spell out before: **`> 1200`, or the field
  absent or null, is the launcher's dead-session test.** The counter resets at ~1200 in every
  healthy cycle, so a value beyond it means the refresh cycle itself never fired — which is what
  makes a single stateless probe sufficient, with no timestamp file and no history.
- **The `660–1200` trough is deliberately never reported.** It is the appliance working as
  designed, it clears itself inside ten minutes, and the launcher can do nothing about it.
  Surfacing it would fire a dialog on roughly 45% of taps, and a status surface that cries wolf
  is worse than no status surface: by the time something is genuinely broken it is already being
  dismissed unread. The in-app `/phone` banner owns transient auth decay; the launcher does not.
- The bridge process is identified by its profile directory
  (`--user-data-dir=~/.config/gv-bridge-chrome`), never by matching `chrome`. **Never widen any
  kill or match to `chrome`** — that is what used to take the bridge down.

---

### Server-side GV media fetch and cache (`GvMedia`) — ADR-029 D3/D8

Since `PHN-1b` the API can fetch a voicemail recording **itself**, into a bounded on-disk cache,
rather than handing the browser an absolute URL to fetch. Since `PHN-1c` there is a route family that
uses it — `/api/audio/events`, below — so the fetch, the cache and the playback seam are all in place.
✅ **Voicemail plays through the audio engine as of `PHN-2`.** `GvMedia:Enabled` ships **`true`** in
`src/Radio.API/appsettings.json`, which the deploy overwrites, so it reaches every box. The browser no
longer fetches or decodes voicemail audio; mute, master volume, balance, ducking and output routing
(including Cast) all apply to it, because it is an ordinary source on the master mixer. A failed play is
diagnosed from the snapshot — `curl -s http://radio:5000/api/audio/events/current` — where a
`failureReason` of `MediaUnauthorized` means the two `AuthKey` halves have diverged (see the runbook
below), `MediaNotFound` most often means the GV auth blackout rather than a missing recording, and
`MediaAcquisitionFailed` is the one that needs the log line rather than the panel — most likely
`/opt/radio-console/data/gvmedia` unwritable.

**Why it exists, and why the cache is not an optimisation.** GV auth on the bridge is dead roughly
**9 minutes in every 20** (punch list `XR-3`), and `/api/gvbridge/status` reports
`available:true, degraded:false` *during* the blackout. A user who replays a voicemail thirty
seconds later therefore has roughly a **45% chance** the second fetch would 502 if it went back to
the network. A cache hit never touches the network, which is what makes replay reliable on a wall
clock nobody can see. The accepted cost: private voicemail audio now sits **at rest on disk**.

**Why the API fetches rather than the browser.** Two reasons, and `PHN-2` acted on both. The first is
authentication: the deleted `GvBridgeApiService.GetVoicemailAudioUrl` only ever *built* a string that
the `<audio>` element then fetched, so no `DelegatingHandler` could touch it, and browser-side playback
would have broken the moment RotaryPhone's `/api/gvbridge/*` auth gate flipped on.
`GvMediaAuthHandler` attaches `X-RotaryPhone-Auth` to the server-side fetch, which is the thing the
browser could never do. The second is the one the user can hear (owner decision `D17`): an `<audio>`
element is a **second audio path**, sharing no node with the SoundFlow playback device, so mute, master
volume, balance, ducking and Cast routing all bypassed it — press play while the radio was on and two
sounds ran in the room at full level each.

**Configuration — `GvMedia`, in `src/Radio.API/appsettings.json`:**

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | Master gate. `GvMediaClient` refuses to fetch when false, and `StartAsync` answers **409** synchronously for a `RemoteMedia` request — which reaches the panel as *"Voicemail playback is switched off on the console."* Shipped `false` through `PHN-1b`…`PHN-1f` while the seam was dark; `PHN-2` flipped it, because a dark P0 is worse than a loud one. |
| `BaseUrl` | `http://radio:5004` | The gvbridge host. Deliberately **not** `PhoneIntegration:ContactsApiBaseUrl` — same host today, different feature, independently disableable. |
| `AuthKey` | `""` | Value for `X-RotaryPhone-Auth`. Empty means **no header is sent**, which matches the current LAN-only posture. |
| `CacheDirectory` | `./data/gvmedia` | Resolves to `/opt/radio-console/data/gvmedia` on the appliance — `radio-api.service` sets `WorkingDirectory=/opt/radio-console` and runs as `mmack`, who owns `data/` (its sibling `albumart/` is already there). |
| `CacheMaxMegabytes` | `50` | Cap in MB. **`0` is a supported escape hatch and means NO CACHE** — see below. |
| `MaxPlaybackSeconds` | `300` | Bounds the download (≈9.6 MB at an assumed 32 000 B/s) and the no-cache sweep window. Also the hard cap on one attended playback (ADR-029 §7.1): `EventPlaybackService` arms a one-shot timer when audio starts and stops the playback when it fires, with no client cooperation and no poll. **There is no "off"** — a value below 1 clamps to 1. |
| `MaxSpeechChars` | `1000` | Cap on event-playback speech text. ⚠ The behaviour is **rejection, not truncation** — `Radio.Web` truncates visibly before posting. |
| `PreemptAtPriority` | `8` | Priority at or above which a starting event source stops attended playback (ADR-029 D5). ⚠ Since `PHN-1f` it is read by **two rules that are each other's mirror**: `EventPlaybackService.OnDuckingStateChanged` stops an in-flight playback when such a source starts, and `WaitForClearAirAsync` **defers** the start of one while such a source is already sounding — it publishes `Waiting`, waits, and then plays (owner decision `D28`). ⛔ It does *not* refuse: a refusal was put to the owner and rejected. Lowering or raising this therefore moves both. ⚠ **Safe to lower, a trap to raise — and the reason is not the one it looks like.** Every source that reaches this rule had its priority set explicitly: all four `StartDuckingAsync` call sites in the tree call `SetPriority` first, so `GetPriority`'s category default never answers a start raise. What makes `9` a trap is `NotificationsController.Announce`'s `request.Priority ?? 8` — **every external notification that does not name a priority arrives at exactly 8**, so raising this to `9` silently stops the doorbell preempting while the dormant `PhoneIntegration:RingPriority` (9) still would, leaving the feature looking intact after it has stopped happening for everything that can make a sound on this box. `7` widens it to the documented "high importance" band. Keep it at or below `DuckingService.DefaultEventPriority` — the number ADR-029 §6.1 anchored on. A test pins those two compile-time defaults; it can see neither a per-machine override nor the controller's `?? 8`, which is what this line is for. |
| `MaxQueuedWaitSeconds` | `30` | How long a playback will **wait** for a blocking source before giving up (owner decision `D28`, shipped by `PHN-1f`). Read by `EventPlaybackService.WaitForClearAirAsync`, which arms one `Task.WaitAsync` — a one-shot bound, not a poll. On expiry the playback becomes `Failed` with reason `"WaitExpired"`. ⚠ **There is no "off"** — a value below 1 clamps to 1, because a `0` meaning "never wait" would resolve to **mixing**, which is the option `D28` rejected. ⚠ Unrelated to `MaxPlaybackSeconds` and armed by a different timer: the cap is armed *after* `PlayAsync` returns, so a wait does not consume it and the worst case is one wait plus one full-length playback. |
| `FetchTimeoutSeconds` | `15` | HTTP timeout for one media fetch. |

**Cache behaviour.** Recency is `LastWriteTimeUtc`, touched on every hit — **not** access time,
because Linux mounts default to `relatime` and would silently degrade the LRU to something between
LRU and FIFO. Eviction really deletes, oldest first, until the directory fits the cap; the entry the
caller is about to play is exempt, so a cap smaller than one recording is left violated by exactly
that one file and corrected on the next write. With `CacheMaxMegabytes = 0` recordings are still
written — playback needs a local path — but **never served back**, and a short-TTL sweep
(`max(60s, MaxPlaybackSeconds × 2)`) reclaims them; at most one recording lingers until the next
fetch. Choosing `0` re-exposes replay to the blackout above.

**Failure taxonomy.** `GvMediaUnavailableException.Reason` distinguishes `Disabled`, `NotFound`
(404 — ⚠ **retryable, not permanent**; see the diagnosis table below), `Unauthorized` (401/403 —
most likely an `AuthKey` divergence), `Upstream` (5xx, usually the blackout, retryable), `Timeout`,
`Transport` and `TooLarge`. Collapsing these is the shared root of the open `GV-6` and `GV-8` rows;
do not. `IsPermanent` is true for **`Disabled` only** — it is the one reason that is permanent by
construction on this side, and no clock changes it.

**Logging.** A raw voicemail id reaches **no** log message, log argument or exception message. Ids
are masked as a hash prefix (`gvm:1a2b3c4d`) — the first 8 hex of the same SHA-256 that names the
cache file, so a log line and a file on disk correlate while leaking nothing. A `***1234` suffix
mask is right for a phone number and wrong here: nobody recognises a voicemail id by its last four
characters, so a suffix would leak for zero operator benefit.

#### The attended-playback route family (`PHN-1c`, ADR-029 §3.3)

```
POST   /api/audio/events             → 202 EventPlaybackSnapshot | 400 | 409
GET    /api/audio/events/current     → 200 EventPlaybackSnapshot | 204
DELETE /api/audio/events/{id}        → 204 | 404 | 409
POST   /api/audio/events/{id}/seek   → 200 | 400 | 404 | 409   { positionSeconds }
POST   /api/audio/events/{id}/pause  → 200 | 404 | 409
POST   /api/audio/events/{id}/resume → 200 | 404 | 409
```

⚠ **`404` and `409` mean different things and every route uses the same rule.** `404` is reserved for an
id `GET /current` has **never** described. An id that has just completed or failed is still an id
`/current` describes — it simply cannot pause, scrub or stop any more — so it gets `409` with a named
reason (`NotPlaying`, `NotPaused`, `NotSeekable`, `NotStoppable`). `seek` additionally answers `400`
(`BadPosition`) for a negative, NaN or infinite `positionSeconds`; a *finite* position past the end of
the content is a `409 NotSeekable`, not a `400` and not a `500`.

Two arms, one mechanism: `kind: "Speech"` carries the literal utterance, `kind: "RemoteMedia"` carries a
`(mediaKind, mediaId, durationSeconds)` **reference**. ⚠ **There is no URL field and there must never be
one** — the server builds the fetch URL from its own configuration, which is what keeps this from being an
SSRF primitive.

⚠ **`POST` answers `202`, not `200`, and that changes where failures appear.** Both arms have an
acquisition phase — an HTTP fetch, or a TTS synthesis — before any audio exists, so the response describes
an *accepted* playback in `Preparing`. **An acquisition failure is therefore not a status code**: it arrives
later as `state: "Failed"` with a named `failureReason` on the snapshot, and `GET /current` is where a
caller reads it. The one exception is `GvMedia:Enabled` being false, which is knowable without touching the
network and is answered synchronously as `409`.

⚠ **`GET /current` retains the last snapshot after a playback ends**, until a new one replaces it. `204`
means *nothing has been started since boot*, not *nothing is playing* — read `state` to tell those apart.
That is required by the `202` shape: an acquisition failure has no response left to carry it, so this is
the surface that carries it instead.

**State reaches the UI by push, and by one pull.** Every transition is broadcast on `/hubs/audio` as
**`EventPlaybackChanged`**, carrying the same snapshot `GET /api/audio/events/current` returns —
with `state` and `kind` as **strings** on both, so the same client field can be filled from either.
There is deliberately **no position tick**: the snapshot is an anchor
(`positionAtBroadcast` + `broadcastAtUtc` + `state`) and clients interpolate locally (ADR-029 §8.2).
`Radio.Web` seeds its cache from the REST call **once per process**, because broadcasts fire on
transitions and a client connecting between two of them would otherwise render silence over a
talking room.

**Three things stop an attended playback without anyone pressing Stop.** ⚠ They used to be listed
here "in descending order of trustworthiness", with the circuit rule last. **ADR-029 Amendment 2
reordered that**, and the ordering is now by *how much of the room's behaviour each one explains*
rather than by how much each is trusted:

1. **The last Blazor circuit closing** — on this appliance, the one that actually fires. Owner
   decision **`D30`** (2026-09-04): *"If the page reloads mid-voicemail, the audio should fail. If the
   user wants to hear it they can replay."* A graceful close (reload, navigate away, tab close)
   disposes the circuit at once — the 10-minute `DisconnectedCircuitRetentionPeriod` covers only
   *unexpected* disconnects. Measured on the box: reloading the only browser goes 1 → 0 → 1 and this
   path stops the playback at the zero, ~0.4 s before the replacement circuit arrives.
   ⚠ **That is intended behaviour, not a defect.** An earlier revision of this list marked it *"Known
   broken — do not rely on this"*; `D30` makes that wrong in the other direction, and there is to be
   no grace period, no circuit-identity matching and no survival mechanism. ⚠ **One acknowledged
   limit:** with a **second browser** open a reload is 2 → 1 → 2 and nothing stops, so the rule
   delivers `D30` only in the single-browser case — which is this box's resting state. Closing that
   gap needs to know which circuit started the playback, i.e. the ownership model ADR-029 ⟨A1·4⟩
   deleted. The divergence is benign: a second client still holds the transport.
2. **Entering `/sleep`**, because that route runs under `EmptyLayout` and offers no transport
   (ADR-029 §7.5 on §16.5's corrected trigger). ⚠ **TWO server-side edges, and the reason there are
   two is a real defect that shipped in the design and was caught on the box:**
   - `SleepService.SetSleepScreenVisibleAsync(true)` — the `/sleep` page reporting itself. It is the
     **only** stopper for the routes that reach `/sleep` *without parking audio first*: the
     **30-minute idle timer** and a **direct navigation**.
   - `SleepService.EnterSleepAsync` — the room being parked. Covers the Sleep pill, the server push
     (which originates there), and the entries with **no browser at all**: `POST /api/system/sleep`
     and the encoder long-press.

   ⚠ **An earlier revision of this list said the screen edge covers "the idle timer, the pill, the
   server push and a direct navigation".** It does not, and the distinction is the useful half: the
   pill and the push park audio *first*, so by the time the page reports itself there is nothing left
   to stop and the screen edge is a no-op. Every route is covered — but by *which* edge matters when
   reasoning about what happens if one of them is changed.

   ⚠ **This list used to say "Enforced server-side in `SleepService.EnterSleepAsync`, so all three
   client entry points … are covered by one rule."** That was false, and it was false for the exact
   case §7.5 was written about: `idle-dimmer.js`'s `navigateToSleep('idle')` reaches `/sleep` by
   `window.location.href` and deliberately calls nothing server-side, so `IsSleeping` stays **false**
   on the idle path and the rule never ran there.

   ⚠ **And the screen edge fires on the REPORT, not on a transition of `ConsoleWakeState`** — which is
   itself a correction, made during pre-merge review. A transition rule can be **suppressed** by a
   stale flag: `Sleep.razor`'s dispose report is best-effort behind a 2 s timeout and `MainLayout`'s
   corrective `false` is fire-and-forget, so losing both leaves the flag reading `true` while the
   console is awake. The next idle timeout is then not a *change*, and a transition rule does not
   fire — the failure §7.5 exists to prevent, arrived at by the rule meant to prevent it. Deciding on
   the report's own argument also removes a race with a concurrent opposite report. **Still never
   polled:** it is driven by a client's report, with no loop and no timer, and `WakeState` is
   deliberately not consulted at all — it reads `Awake` while a wake claim is outstanding (`ENC-6`'s
   fast spin). Repeat reports are free: the stop decides on the playback's *state*, so a second one
   finds a terminal snapshot and does nothing.

   It is a **stop**, not a mute: `WakeAsync` restores the pre-sleep mute state, so a merely-muted
   voicemail would become audible again mid-word on the next touch.
3. **The `GvMedia:MaxPlaybackSeconds` cap** — the only one with no client in the loop at all, and now
   the backstop behind the other two rather than the thing they back up. Ships at 300 s. Built as a
   one-shot `TimeProvider` timer whose callback *dispatches* a stop — ⚠ **not** `CancelAfter` on the
   playback's token, which would leave the audio sounding while suppressing the completion that would
   otherwise have ended it.
   ⚠ **The 300 is coupled to the 600 in one direction, and nothing enforces it.** A network drop that
   never reconnects evicts its circuit ~10 minutes in; that firing is harmless only *because* the cap
   has already stopped the audio five minutes earlier. Raise `MaxPlaybackSeconds` past ten minutes —
   plausible, for a long voicemail — and a behaviour nobody has ever seen appears silently. The cap
   has no maximum, and the retention period lives in `Radio.Web` where nothing in `Radio.API` can see
   it.

Navigating between routes does **not** stop playback (`NavigationManager.NavigateTo` without
`forceLoad` keeps the circuit), and closing one of two open browsers does not either.

**`failureReason` — the operator diagnosis table.** Nine reasons reach a snapshot, deliberately not
collapsed. ⚠ **Not all nine are acquisition failures**, and the last two are the ones that send an
operator to a different place entirely — `MediaAcquisitionFailed` is the generic arm on the media path,
and `PlaybackError` means the audio *was* acquired and the player failed:

| `failureReason` | Means | Retry? | What to do |
|---|---|---|---|
| `MediaNotFound` | gvbridge answered 404 | **Yes** | ⚠ **Does NOT mean the recording is gone.** RotaryPhone's `GetAudio` resolves through `FindNodeAsync`, which does not check its voicemail list's `Succeeded` flag — so a failed authenticated list returns an *empty* set and the route answers 404. That is what a **Google Voice auth blackout** looks like from here (~9 min in every 20). Wait a few minutes and retry before concluding anything. |
| `MediaUnauthorized` | gvbridge answered 401/403 | No | **`GvMedia:AuthKey` and RotaryPhone's `InterServiceAuthKey` differ.** There are **two** `appsettings.Production.json` files to edit — one under `api/`, one under `web/` — and **neither is re-seeded by the deploy**. See the runbook below. This is the only signal for that mismatch; the boot check cannot detect it. |
| `MediaUpstream` | any other non-2xx, 5xx included | Yes | Usually the GV auth blackout. Retry. |
| `MediaTimeout` | exceeded `GvMedia:FetchTimeoutSeconds` | Yes | Check the bridge is up and the LAN is healthy. |
| `MediaTransport` | DNS/connection/TLS failure below HTTP | Yes | `GvMedia:BaseUrl` wrong, or gvbridge down. |
| `MediaTooLarge` | body exceeded the size bound | No | Bound is `MaxPlaybackSeconds` × 32 000 B/s. A real voicemail should never hit it. |
| `SpeechSynthesisFailed` | TTS did not produce audio | Depends | No engine/voice configured (`TTS:DefaultEngine` and `DefaultVoice` ship **empty** since `TTS-9` and throw naming the valid set), a missing API key, or synthesis exceeded `TTS:GenerationTimeoutSeconds`. |
| `MediaAcquisitionFailed` | the RemoteMedia arm threw something that was **not** a `GvMediaUnavailableException` | Maybe | The generic arm, so the log line is the diagnosis: `journalctl -u radio-api` carries a Warning naming the `evp-` id. Most likely a local problem rather than a bridge one — `GvMedia:CacheDirectory` unwritable or not owned by `mmack`, a full disk, or the cached file failing to open. |
| `PlaybackError` | the source reported `PlaybackCompletionReason.Error` | Maybe | ⚠ **The audio was acquired — `GvMedia` is not where to look.** This is SoundFlow failing to start or continue playback, and it is what an operator sees when the output device is gone or `radio-api` has lost PipeWire (the service must run as `mmack` with `XDG_RUNTIME_DIR=/run/user/1000`). ⚠ It can also arrive **after minutes of audio**, so `state: "Failed"` does not imply nothing was heard. |

⚠ **A tenth string, `MediaDisabled`, exists and is normally unreachable** — doubly so since `PHN-2`
shipped `Enabled: true`. `GvMedia:Enabled` being false is knowable without the network and is answered
synchronously as a `409` on `POST`; the only way it reaches a *snapshot* is if the flag is turned off in
the window between accepting a playback and fetching its media. ⚠ The `409`'s own `reason` is the bare
`"Disabled"`, not `"MediaDisabled"`, and `VoicemailPlayer` matches **both** spellings for that reason.

⚠ **`GvMedia:Enabled` is now on by default, so this check is a PRE-FLIGHT for the first deploy of `PHN-2`
onto any box** rather than something to do before flipping a flag. Check whether RotaryPhone's
`InterServiceAuthKey` is set. Its gate ships **default-off**, and while it is off `GvMedia:AuthKey` may stay
empty — but if it *has* been set, every fetch returns 401 and surfaces as `MediaUnauthorized` until the two
match, across the two files below. ⚠ **The repository cannot answer this**: `GVBridgeConfig` instructs
storing the real value outside source, so a green repo says nothing. Verify on the live box.

#### ⚠ Runbook: setting `AuthKey` on a live box is a hand edit, twice

Nothing in the deploy will do this for you, and the two services do **not** share one file.

```bash
# Radio.API — the GvMedia key
ssh mmack@radio 'sudo nano /opt/radio-console/api/appsettings.Production.json'   # add GvMedia:AuthKey
ssh mmack@radio 'sudo systemctl restart radio-api'

# Radio.Web — its own RotaryPhone:Gv:AuthKey, the same secret under a different key
ssh mmack@radio 'sudo nano /opt/radio-console/web/appsettings.Production.json'
ssh mmack@radio 'sudo systemctl restart radio-web'
```

*Why the deploy cannot do it:* `Deploy-ToLinux.ps1` rsyncs with
`--exclude='appsettings.Production.json'` and seeds that file only when it is **absent**
(`test -f` guard), deliberately, so per-machine settings survive a deploy. Editing the repo's
`deploy/*/appsettings.Production.json` seed therefore never reaches a box that already has one.
And the two overlays are genuinely separate files that diverged months ago — measured on `radio`
on 2026-09-02, the API's is **1057 bytes, mtime 2026-03-05** (AudioOutput / Devices / FilePlayer /
Diagnostics / Fingerprinting) while the Web's is **75 bytes, mtime 2026-07-31** (only
`RotaryPhone:Gv:MarkReadEnabled`). Neither carries an auth key today.

`src/Radio.API/appsettings.json` **is** overwritten on every deploy, which is why the non-secret
`GvMedia` defaults live there and the secret does not.

`GvMediaStartupCheck` logs one Warning at boot when `Enabled` is true and `AuthKey` is empty. It
also has a narrower branch for when `RotaryPhone:Gv:AuthKey` is visible to Radio.API and `GvMedia`'s
is not — but note that Radio.API cannot normally see Radio.Web's overlay, for exactly the reason
above, so that branch fires only when the key has also been placed in Radio.API's own configuration
or environment (`RotaryPhone__Gv__AuthKey`).

### Reading a text message aloud — the Speech arm (`PHN-3`)

Every **inbound** SMS bubble on `/phone` carries a 44px play button in its gutter that speaks the
message through the console — the same speakers, the same ducking, the same topbar Stop chip as a
voicemail. Outbound bubbles have no button (design handoff §B2), and the button is **not** gated by
whether the thread can be replied to (§B5) — that is the point of it, since ~70% of live threads are
short codes nobody can reply to.

**What it calls.** `MessageBubble` → `EventPlaybackApiService.StartSpeechAsync` →
`POST /api/audio/events` with `{ kind: "Speech", text, label }` and **nothing else** — no
`mediaKind`, no `mediaId`, no `durationSeconds`, because `EventPlaybackRequest.Validate` rejects a
Speech request carrying any of them (`ArmMismatch` → 400). Stop is the same
`DELETE /api/audio/events/{id}` the voicemail transport uses. The server owns the state; the client
holds only the returned id.

⭐ **Feature B does not need `GvMedia:Enabled`.** `EventPlaybackService.cs:222`'s 409 gate reads
`request.Kind == EventPlaybackKind.RemoteMedia && !gv.Enabled`, so the `Kind` test is a conjunct and a
Speech playback runs with the flag off — unlike voicemail playback.

**Which engine resolves.** ⚠ **The currently-selected TTS engine, resolved server-side — not a
per-feature override.** `EventPlaybackService.AcquireSpeechAsync` calls
`ResolveEngine(request.Engine, tts.DefaultEngine)`, and `Radio.Web` deliberately sends **no engine and
no voice**. This follows ADR-029 §9's **amendment**
([`docs/decisions/2026-08-03-gv-audio-through-engine.md:491-511`](decisions/2026-08-03-gv-audio-through-engine.md)),
which reversed the original pin to local `espeak-ng` on the owner's instruction: *"the TTS engine in
the radio console supports both Google and Azure TTS, so make sure the text messaging uses the
currently selected TTS engine."* `GvMedia:SpeechEngine` was **deleted, not redefined**, and `TTS-9`
(#548) removed eSpeak from the codebase — so there is no on-box engine to fall back to. Deployed
value: `TTS:DefaultEngine = "Google"` (`src/Radio.API/appsettings.json`).

⚠ **PRIVACY, stated plainly because this is where it starts happening.** Every tap sends the message
body to the configured cloud TTS provider. ADR `:509` records the owner accepting that: *"private SMS
bodies reach Google's TTS API on each play."* Two operational consequences follow:

- **Latency is a network round trip**, and there is no cache — every play re-synthesizes. `Preparing`
  is the normal opening state, every time.
- **Offline means no speech at all.** The button fails with an amber toast
  (`The console isn't responding. Try again.`) and the message stays readable on screen.

⛔ **The body is never logged, on either side.** `StartSpeechAsync` logs a status and a reason code and
never the text; `EventPlaybackService` carries the same instruction server-side (`TTS-11`). The
failure toast carries the reason-derived copy only — never the body, the sender, or the number.

**What gets spoken is composed in `Radio.Web`, not the audio layer** (ADR-029 §4.2 — `Radio.API`
speaks a finished string). `Radio.Web/Models/GvSpeechText.cs` applies the handoff's eight content
rules in a fixed order: strip an MMS `+1XXXXXXXXXX - ` sender prefix, replace URLs with the words
`a link`, drop emoji, never add the timestamp, add `Message from {Name}. ` **only when a name actually
resolved**, and cap the whole utterance at 1000 characters.

- ⚠ **A leading digit run is NOT a prefix unless ` - ` follows it.** `77971 is your Facebook
  confirmation code` must survive intact — verification codes are the most valuable thing this feature
  reads.
- ⚠ **The name is never an identifier.** `PhoneMessagesPanel.OpenThreadName` falls back twice, and in
  this order: **first** to the raw GV thread id (`if (t == null) return _openThreadId ?? "";`, which
  fires when the open thread is absent from `Threads` at all), and **then**, further down the resolved
  chain, to the bare `CounterpartyNumber` when a thread resolved but no contact matched.
  `PhoneTextsPanel.SpeakableSenderName` passes `null` rather than either. Handoff `:386`: *"Do not read
  the identifier aloud."* ⚠ The number comparison is on **normalised digits**
  (`PhoneNumberNormalizer.Normalize`), not on strings — `"(555) 123-4567"` and `"+15551234567"` are the
  same identifier written two ways and a `==` test answers `false` on them.
- ⚠ **The cap is a client concern because the server REJECTS rather than truncates.**
  `GvMedia:MaxSpeechChars` (default 1000) answers `TextTooLong` + 400 for over-length text
  (`GvMediaOptions.cs:79-88`), so lowering it below the client's constant turns a long message into a
  toast instead of a shorter read.

---

## 3. Notification / Announcement API

A REST endpoint that any external service can call to trigger a TTS announcement with audio ducking. No setup required beyond having the Radio Console API running.

### Endpoint

```
POST http://<radio-console>:5000/api/notifications/announce
Content-Type: application/json

{
  "Message": "Dinner is ready!",
  "Priority": 8
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `Message` | string | Yes | Text to announce via TTS |
| `Priority` | int | No | Audio ducking priority 1-10 (default: 8). Higher = more important |

### Response

The request **waits until the announcement has finished** (or failed) before it answers.

**Played (200):**
```json
{ "message": "Announcement played", "outcome": "completed" }
```

**Stopped, or replaced by another announcement (200):**
```json
{ "message": "Announcement stopped or replaced before it finished", "outcome": "interrupted" }
```
Since `AUD-73` (2026-09-30) this includes an announcement that was replaced **before it spoke**: see
*How Audio Ducking Works* below for which announcement wins.

**Did not play (500)** — TTS synthesis, ducking or playback failed (e.g. a misconfigured TTS voice). Since TTS-2 (2026-09-28); before that this case returned 200 "Announcement played":
```json
{ "error": "Announcement did not play; see the radio-api log", "outcome": "failed" }
```

**Validation error (400):**
```json
{ "error": "Message is required" }
```

### Usage Examples

**curl:**
```bash
curl -X POST http://radio:5000/api/notifications/announce \
  -H "Content-Type: application/json" \
  -d '{"Message": "The washing machine is done", "Priority": 7}'
```

**Home Assistant automation:**
```yaml
action:
  - service: rest_command.radio_announce
    data:
      message: "Motion detected at the front door"
      priority: 9
```

With a REST command configured as:
```yaml
rest_command:
  radio_announce:
    url: "http://radio:5000/api/notifications/announce"
    method: POST
    content_type: "application/json"
    payload: '{"Message": "{{ message }}", "Priority": {{ priority | default(8) }}}'
```

**Python:**
```python
import requests

requests.post("http://radio:5000/api/notifications/announce", json={
    "Message": "Package delivered",
    "Priority": 6
})
```

### Testing from the Web UI

Open **System Config → Integrations → Notifications**, type a message, set the priority, and click **Send Test**. You'll hear the TTS announcement through the Radio Console speakers.

### How Audio Ducking Works

When an announcement is triggered:
1. The current audio (music, radio, etc.) is smoothly lowered in volume
2. The TTS announcement plays at the specified priority level
3. Once the announcement finishes, the original audio volume is restored
4. **Higher-priority events interrupt attended GV playback — and nothing else.** ⚠ Be precise about the scope, because the claim here was wrong in both directions before. Since `PHN-1d` (ADR-029 D5), an event source that starts at or above `GvMedia:PreemptAtPriority` (**8**) **stops** an in-flight voicemail or spoken message outright — it does not pause it, and the recording is replayable at zero cost. That is `EventPlaybackService.OnDuckingStateChanged`, and it is the first load-bearing read of `DuckingService.GetPriority` in this system's life. ⚠ **Only that direction.** Pressing play while such a source is *already* sounding still **mixes** today; the owner's decision of 2026-09-04 (punch list `D28`) is that it should **wait and then play**, and that queue ships with the console-playback chip that can show it is waiting. **Announcement-versus-announcement is arbitrated since `AUD-73` (2026-09-30)**, by `AnnouncementService` itself (`BecomeActive`): a **higher** priority replaces a lower one; of two **equal** priorities the one *requested* later replaces the earlier (so a long message that is slow to synthesise cannot cut off a shorter one sent after it); a **lower** priority never cuts off a higher one — it plays **alongside** it, which is what every overlap did before `AUD-73`. The replaced request returns `outcome: "interrupted"`. *(Before `AUD-73` the single-slot cancel was dead code and every overlap mixed — measured on the box: two announcements 1.5 s apart both returned `completed`. The Web UI's **Send Test** button hid this, because it stays disabled until its own request returns.)* ⚠ Ducking itself remains **binary and reference-counted**, not priority-weighted: the first event fades the primary source to the fixed global `Audio:DuckingPercentage` (20), every subsequent concurrent event leaves the *level* alone, and full volume returns only when the last event leaves; a replacing announcement ducks before the one it replaces lets go, so the duck is held across the handover. ⚠ Nothing **queues**: a lower priority mixes rather than waiting its turn, and ADR-029 §6.2 rule 3's queue remains separate work. **Owner ruling `AUD-87` (2026-10-02): keep the mixing.** The phone's `AnnouncementPriority` now defaults to **9**, above a notification's 8, so a doorbell posted after an incoming call plays alongside the caller's name rather than cutting it off (⚠ `radio`'s SQLite config store still holds `8`, read 2026-10-02, and outranks the default). The phone integration's hang-up now cancels **only its own call's announcement** — including one still being synthesised — by cancelling the token it passed to the announcement; `IAnnouncementService.StopAsync`, which stops every announcement, has no production caller left. `StopAllDuckingAsync` also still has **zero non-test callers**. ⚠ **The live consequence, which is intended (ADR-029 §6.1):** with `PhoneIntegration:Enabled` false *(⚠ read-only on 2026-10-02, `radio`'s SQLite config store sets it **true**, so a caller-name announcement — 8 there, 9 by default — would preempt too; but the box's logs show no `Ringing` call state ever arriving, see `archive/queue/AUD-87.md`)*, the only thing on this box that can preempt attended playback is a notification posted to `/api/notifications/announce` at its default priority 8 — **a doorbell will stop a voicemail mid-play.** Outside that one rule the `Priority` field below is still accepted, validated, stored and used for nothing else, so the guidance table remains intent rather than behavior.

Priority guidelines:
| Priority | Use Case |
|----------|----------|
| 1-3 | Low importance (informational, timers) |
| 4-6 | Medium importance (smart home events, reminders) |
| 7-8 | High importance (doorbell, notifications) |
| 9-10 | Critical (phone calls, alarms, security alerts) |

---

## 4. House Audio (RNET controller)

The **House Audio** tab on `/system`, second under System Stats, controls the whole-house Russound amp through the
`rnet-pi` controller, so a room can be changed from the panel instead of a phone. Rooms are cards with power,
mute, volume, source, and the adjustment icon for the room's settings. The power button's colour says whether a room
is on: amber on, grey off, with no word for it. **Controller settings** holds the controller's name, its password,
its sources (name, type, edit, add, delete), and About. Both settings panels slide in and out at the right edge. The
amp is a CAA66: six inputs, six zones.

Settings reopens on the left-nav tab last chosen, in each browser separately (`localStorage`, `radio.settings.tab`).
`/diagnostics` still opens Diagnostics, and doesn't count as a choice.

🚧 **`UI-37`: held for owner UAT, not merged and not deployed.**

### Prerequisites

⚠ **The controller must run the `feat/house-audio-routes` build of `rnet-pi`.** The console depends on what that
branch adds to the live code: `GET /system`, `PUT /system/name`, the source routes, and the `X-RNet-Password`
header. Against an older build, `GET /system` has no route and the tab cannot work.

### Configuration

Both keys live in `Radio.Web`'s configuration, not `Radio.API`'s.

| Key | Default | Meaning |
|---|---|---|
| `HouseAudio:BaseUrl` | `http://homeaudio.local:3001` | The controller's web hook port. Not a valid absolute URL: the default is used |
| `HouseAudio:PollSeconds` | `3` | How often an open tab polls. Unusable values fall back to the default |

**To override one on the box, add it to `/opt/radio-console/web/appsettings.Production.json`,** alongside what the
file already holds, and restart `radio-web`:

```json
"HouseAudio": { "BaseUrl": "http://192.168.86.49:3001" }
```

- **Not `appsettings.json`:** every deploy overwrites it. The deploy's `rsync` excludes the Production file, so an
  edit there survives.
- **Not `/opt/radio-console/`,** the service's working directory: the files load from its content root,
  `ASPNETCORE_CONTENTROOT=/opt/radio-console/web`.
- ⚠ **The SQLite configuration store outranks both files.** A `HouseAudio:BaseUrl` row there wins over this edit.

Polling runs only while the tab is open, one poller per open panel. **Live push does not exist on that port.** All
RNET traffic is server-side, in `Radio.Web`, off the audio path. The browser never talks to the controller.

### The password

Enter it once, in **Controller settings > Password**. The button stays available while the password is missing or
refused, because that is where it gets entered, and a saved password takes effect on the next poll with no reload.

- **Write-only.** The field is never pre-filled, and the row reports only state: `Not set`, `Refused. Enter it
  again.`, `Saved`. It is held in no component state: Save reads it from the browser's field.
- **Encrypted with `Radio.Web`'s own key ring**, purpose `HouseAudio.Password`, and stored in the shared
  configuration store as `HouseAudio:ProtectedPassword`. It is **not** in the Secrets tab: that tab belongs to
  `Radio.API`, whose key ring `Radio.Web` deliberately does not share.
- ⚠ **Losing `data/keys-web` means entering it again.** On the box that is `/opt/radio-console/data/keys-web`, which
  deploys preserve. With the ring gone the stored value cannot be decrypted, so the tab shows no password and a
  single warning is logged.
- **Travels in the `X-RNet-Password` header, never a URL.** The controller also accepts `?pass=`, which this
  client does not use, because `Radio.Web` logs at Information to the journal.
- **ASCII only.** It has to travel in a header: printable ASCII, with no control characters.
- ⚠ **The on-screen keyboard types less than that.** It has letters, digits, space and `- _ / \ : . @ $ #`, and Shift
  changes only the letters, so `! % & + = ' ( ) ,` and ASCII's other symbols cannot be typed on the panel. A password
  that uses them has to be entered from a browser on another device, at `http://radio:5002/system`.

### Routes used

| Route | Used for |
|---|---|
| `GET /system` | Name, address, `serialConnected`, version. Answers with the amp link down |
| `PUT /system/name` | Rename. Also answers with the amp link down |
| `GET /zones`, `GET /sources` | The poll |
| `PUT /on`, `/off`, `/mute`, `/unmute` | All Off, Mute All |
| `PUT /:zone/on`, `/off`, `/mute`, `/unmute`, `/volume/:volume`, `/source/:source` | A card's controls |
| `PUT /:zone/parameter/:paramID/:value`, `/maxvolume/:volume` | Room settings |
| `DELETE /:zone` | Delete Zone, which asks first |
| `POST /sources`, `PUT /sources/:id`, `DELETE /sources/:id` | Sources. `sourceID` is 0 to 5, shown as inputs 1 to 6 |

Routes answer without an acknowledgement from the amp, so a command the amp ignored is not detected
([known-issues § 38](known-issues-and-future-work.md)). A failed command means a failed HTTP call.

The controller refuses names that are blank, contain NUL, or are over 252 UTF-8 bytes, with a bare 400, so the
panel checks and words that rule itself. A delete refused with 409 means a powered room is using the source.

### Kiosk rules

- ⛔ **No text field in the panel.** The on-screen keyboard covers everything below y = 348 and does not resize the
  page ([`UI-24`](../archive/queue/UI-24.md)). The panel shows values, and a tap opens a `.kiosk-entry-overlay` card
  at the top of the screen with the field focused, which is what opens the keyboard.
- **Type and input are lists of 56 px options, not `RadzenDropDown`s**, whose inner input leaves the keyboard up.
- 1920×720 touch, no page scroll, nothing depends on hover, no browser dialogs. Delete Zone and Delete Source
  confirm in the app. The panel and popover overlay the dock, which needs `.page-transition`'s transform lifted
  while they are open (`design-system.css` § House Audio).
- A tap on a slider's track does nothing; only a drag moves it, and the value is sent once, on release.

### What the tab shows when something is wrong

| State | Shown |
|---|---|
| Controller unreachable | `Can't reach the controller. Retrying.` Nothing else on `/system` is affected |
| Controller up, amp link down | `The controller can't reach the amp. Retrying.` |
| Password missing or refused | Says so, and points at Controller settings |
| A poll fails | The last state, marked `Last known`, and polling continues |
| A command fails | The control returns to the true state, with the reason beside the health line |
| A save fails | The entry card stays open with the edit intact |

---

## Web UI Management

The rotary encoders, phone integration and notifications can be monitored and configured from the Web UI at:

**System Config → Integrations** (9th tab)

House Audio has its own tab, second on the same page ([§ 4](#4-house-audio-rnet-controller)).

The Integrations tab has three sub-tabs:

1. **Rotary Encoders** — Connection status, VID/PID, encoder mapping reference, full configuration editor
2. **Phone Integration** — Hub connection status, current call state, caller info, full configuration editor
3. **Notifications** — Test announcement form for sending TTS announcements

Status indicators update in real-time via SignalR — no page refresh needed.

> **Note:** Configuration changes made in the Web UI are saved to the configuration store but require a service restart to take effect (the `Enabled` flag and connection parameters are read at startup).

---

## Architecture Overview

```
┌─────────────────────────────────────────────────────────────────┐
│                        Radio.API                                │
│                                                                 │
│  RotaryEncoderHostedService ← IRotaryEncoderService (HID)       │
│    └→ RotaryEncoderActionRouter → IAudioManager                 │
│                                                                 │
│  PhoneCallIntegrationService ← IPhoneIntegrationService (SignalR)│
│    └→ PhoneContactLookupService (PBAP SQLite + REST fallback)   │
│                                                                 │
│  PbapSyncService ← IPbapSyncService (D-Bus OBEX via Python)     │
│    └→ PbapContactRepository (SQLite)                            │
│    └→ VCardParser                                               │
│    └→ IAnnouncementService → ITTSFactory + IDuckingService      │
│                                                                 │
│  NotificationsController                                        │
│    └→ IAnnouncementService → ITTSFactory + IDuckingService      │
│                                                                 │
│  IntegrationsController (status endpoints for Web UI)           │
│    └→ IRotaryEncoderService.IsConnected                         │
│    └→ IPhoneIntegrationService.IsConnected/CurrentState         │
│                                                                 │
│  AudioStateUpdateService                                        │
│    └→ Broadcasts EncoderConnectionChanged via SignalR            │
│    └→ Broadcasts PhoneCallStateChanged via SignalR               │
└─────────────────────────────────────────────────────────────────┘
         ↕ SignalR                    ↕ HTTP
┌─────────────────────────────────────────────────────────────────┐
│                        Radio.Web                                │
│                                                                 │
│  SystemConfigPage → Integrations tab (3 sub-tabs)               │
│    └→ IntegrationsApiService (status polling)                   │
│    └→ ConfigurationApiService (config load/save)                │
│    └→ AudioStateHubService (real-time events)                   │
└─────────────────────────────────────────────────────────────────┘
```

### Key Files

| Layer | File | Purpose |
|-------|------|---------|
| Core | `Interfaces/Input/IRotaryEncoderService.cs` | Encoder service contract |
| Core | `Interfaces/External/IPhoneIntegrationService.cs` | Phone service contract |
| Core | `Interfaces/Audio/IAnnouncementService.cs` | TTS announcement contract |
| Core | `Configuration/RotaryEncoderOptions.cs` | Encoder config options |
| Core | `Configuration/PhoneIntegrationOptions.cs` | Phone config options |
| Input | `HidRotaryEncoderService.cs` | USB HID reader + event firing (`src/Radio.Input` since `ARCH-3b`) |
| Input | `RotaryEncoderActionRouter.cs` | Maps encoder events → audio actions |
| Input | `SourceSelectorService.cs`, `PresetSelectorService.cs` | SOURCE and PRESETS overlays; band change and recall through `IRadioBandSwitch` |
| Input | `InputServiceExtensions.cs` | `AddRotaryEncoders`, called by Infrastructure's `AddSoundFlowAudio` |
| Infrastructure | `External/PhoneCallClient.cs` | SignalR client for RotaryPhone hub (contract corrected by `PHN-12`) |
| Web | `Services/IncomingCallBannerService.cs` | Incoming-call banner state, per circuit (`PHN-11`) |
| Web | `Components/Shared/IncomingCallBanner.razor` | The banner; hosted by `MainLayout` and `/sleep` |
| Infrastructure | `External/PhoneContactLookupService.cs` | PBAP + REST contact lookup |
| Infrastructure | `Bluetooth/PbapSyncService.cs` | PBAP sync service (D-Bus OBEX) |
| Infrastructure | `Bluetooth/PbapContactRepository.cs` | SQLite contact storage |
| Infrastructure | `Bluetooth/VCardParser.cs` | vCard 2.1/3.0 parser |
| Infrastructure | `Bluetooth/pbap_download.py` | Python D-Bus OBEX helper script |
| Infrastructure | `Audio/Services/AnnouncementService.cs` | TTS + ducking orchestration |
| API | `Controllers/NotificationsController.cs` | `POST /api/notifications/announce` |
| API | `Controllers/IntegrationsController.cs` | `GET /api/integrations/{encoder,phone}/status` |
| API | `Services/RotaryEncoderHostedService.cs` | Encoder lifecycle management |
| API | `Services/PhoneCallIntegrationService.cs` | Phone call event handling + caller ID |
| API | `Controllers/PbapController.cs` | PBAP sync/contacts/lookup REST endpoints |
| Web | `Services/ApiClients/IntegrationsApiService.cs` | HTTP client for status endpoints |
| Web | `Components/Pages/SystemConfigPage.razor` | Integrations tab UI |
