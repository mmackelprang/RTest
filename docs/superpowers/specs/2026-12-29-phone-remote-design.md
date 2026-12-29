# Phone remote for the console: design

**Status:** draft, waiting for the owner's approval. Nothing is built.
**Date:** 2026-12-29. Code facts below were read at `0906798e`.

## What it is and why

A small set of phone-shaped screens, served by the console, that control the music from the couch.
In the owner's words: *"I'd like to design a phone app that will let me control grandpa's console from
my phone … a simple but usable app that will let me do this while I'm sitting on the couch rather than
having to get up and use the console."*

It is a remote. Sound keeps coming from the console and its speakers, never from the phone.

## Goals

The owner asked for:

- Volume, previous, next.
- Choosing the input and the output.
- Spotify and the file player: choosing songs, albums and playlists.
- Radio: stepping the frequency, jumping to the next station the console has already found (the ones on
  the visualizer's BAND view), and choosing a preset.
- Viewing history, and starting a Spotify station from a history song.

Proposed by the designer and accepted by the owner ("That sounds right", "These look good"):

- Play/pause and mute.
- The Playing screen changes with the input.
- Picking something plays it, switching input if needed.
- Phone and console always agree, whichever one was used.
- A plain message when the console can't be reached.

## Not included

Phone calls, voicemail and texts; Bluetooth pairing; settings; saving, renaming or deleting presets;
editing playlists or the queue; the visualizer; use away from home; sign-in; lock-screen controls and the
phone's own volume buttons. Vinyl gets volume, input and output only.

## What would make it a failure

- It is slower than getting up: a long wait after waking the phone.
- It changes how the console itself behaves, for instance dimming it, putting it to sleep or waking it.
- It shows something the console is not doing.

## Approaches considered

| | Trade-off | |
|---|---|---|
| **Phone screens inside `Radio.Web`** | Least work; reuses its state, API clients and song radio; any phone; updates with the console. Needs a live connection, so waking the phone may show a short reconnect. | **Owner's choice**, and the recommendation |
| Separate light web page | Faster after waking. More work, and a second app to keep in step. | Declined; the fallback if the wake-up check fails |
| Native Android app | Lock-screen controls and volume buttons. Most work, installed per phone, no iPhones. | Declined |

## Screens

![The eight screens](2026-12-29-phone-remote-screens.png)

The owner chose this layout from three ("I like A") and approved the other six screens. Names and volume
in the picture are examples. Colours, fonts and source accents come from `design-system.css`.

**Frame.** Three tabs at the bottom: Playing, Music, History. The volume bar sits above the tabs on every
tab. It opens on Playing. Portrait only needs to look right; landscape only needs to be usable.

**Volume.** Drag to set, 0–100. The speaker symbol mutes and unmutes, and shows which. Changes made on
the console move the bar, but never while a finger is dragging it. Dragging must not flood the API.

**Playing.** Input and Output buttons at the top, then:

| Input | Middle of the screen |
|---|---|
| Spotify, file player | Cover, title, artist, previous, play/pause, next |
| Radio | Frequency, band, station name when known, song when recognised; previous/next station; frequency down/up; presets |
| Bluetooth | Song if known; the buttons the source reports it supports |
| Vinyl | "Vinyl", and the recognised song if there is one |

**Radio.**

- *Previous/next station* makes **one jump and stays there**, to the nearest found station in that
  direction, going round at the ends of the band. Found stations are the ones Scan uses: the band map's
  peaks (`BandMapStations.Peaks`) plus the seek-observed stations. Unlike Scan, it uses the list however old
  it is.
  - It must not start the console's Scan (`POST /api/radio/scan/start`), which rests 2 seconds on each
    station and then moves on, all the way round (`RadioReceiver.ScanStations`). If a scan is already
    running, the jump stops it first.
  - With no found stations on the band, the two buttons are replaced by "Find stations", which starts the
    console's own sweep. It says first that the radio goes quiet meanwhile (about 20 seconds on FM).
- *Frequency* uses `frequency/up` and `frequency/down`. The label shows the current step from the radio
  state, not a fixed 0.1. The phone does not change the step.
- *Presets* lists every saved preset, scrolling when they don't fit, with the current one marked. Show the
  station name when the preset has a real one, otherwise the frequency. A preset may change the band.
- Tapping the band name opens the list of bands the console can receive.

**Music.** Two halves, Spotify and My music. It opens on the half used last on that phone.

- *Spotify:* search; Playlists, Albums, Artists, Liked songs, Stations, Top songs; then recently played.
  Lists load more as you scroll. An album or playlist opens with Play, Shuffle and its songs; tapping a
  song starts there and carries on. An artist opens to their albums.
- *My music:* the saved playlists, then artist folders with a box that filters the folder names already
  loaded. Artist opens to album, album to songs. Folders with other shapes are simply browsed as folders.
  An album has Play, Shuffle and its songs. A saved playlist opens the same way.
- Playing an album or playlist from My music **replaces the file player's queue**, as loading a playlist
  on the console does, and always ends with music playing. Tapping one song plays that album or playlist
  from that song. If no file can be found, say so and leave both the queue and whatever is playing alone.
  `POST /api/playlists/{id}/load` switches input before it checks the files, so the check has to move first.
- *Shuffle* turns the console's shuffle setting on, and *Play* turns it off, for files as for Spotify.
- After something starts, stay where you are and confirm briefly; the Playing tab shows it.
- If Spotify is off or signed out, say so in the Spotify half and point to the console for sign-in.

**History.** Two halves, Console and Spotify, grouped by day, newest first. Each Console song has the
song radio button. It behaves as on the console: starts at once on a sure match, asks which song
otherwise, and offers "Wrong song?" afterwards. Rows without a title and artist have no button. The
Spotify half shows Spotify's own list and offers the same button. Spotify's data is shown and not stored.

**Input and Output.** Each slides up from the bottom; one tap switches and closes it. The input list hides
Spotify when it is off. The output list shows the local outputs, then the Cast speakers already known by
name (the first few, then "More speakers", which also looks for new ones). The plain HTTP stream output is
not listed. Choosing a speaker shows it connecting. If it fails, a message says so and names where the
sound is now: when moving from one Cast speaker to another, the API falls back to the console's own output,
not the earlier speaker, and that stays as it is. As on the console, a chosen Cast speaker becomes the
saved default.

Today neither page is told when the sound moves from one Cast speaker to another (`OutputChanged` carries
only `google-cast`), so one could go on showing the old name. This work fixes that for the console's screen
as well as the phone.

**Every action** shows at once that it was pressed. If it fails, the control goes back to what the console
reports and a short message says what failed.

**When the console can't be reached,** controls are visibly disabled, with "Can't reach the console.
Trying again…". It recovers without being touched.

**When the console is in Sleep** (music paused and muted by the Sleep button), the Playing tab says "The
console is asleep" with one Wake button, and the other controls wait for it. The console's idle clock
screen is not Sleep: music continues and the remote works normally.

**Reaching it.** A page at `/remote` on `Radio.Web` (port 5002), opened by the console's name or address
and added to the phone's home screen with its own name and icon. The site is plain HTTP, so the browser's
address bar may still show. Proper https is a possible later step.

## Constraints

- Any phone on the home WiFi, no sign-in, as the console is today. The owner did not say who else will use
  it; this was stated to them as the assumption.
- Current Chrome on Android first; current Safari on iPhone should work. Touch targets at least 48 px.
- The console's own screens must look and behave exactly as before, except for the two fixes above: the
  right Cast speaker name, and a playlist with no files left no longer stopping the music.
- Spotify's logo and links back to Spotify appear wherever its content does, as `docs/SPOTIFY.md` requires.
  The pictures leave them out.
- `Radio.Web`'s console log is unrestricted, so new code must not log song, search or phone data at
  Information.

### Existing behaviour the remote must not trip over

1. `App.razor` fixes the page at 1920 × 720 for every route and blocks zoom. `/remote` needs a normal phone
   viewport, and the 1920 × 720 `body` size in `design-system.css` must not apply to it.
2. `App.razor` loads `idle-dimmer.js`, which dims the page after 5 minutes and goes to `/sleep` after 30.
   That must not happen on a phone. The console's on-screen keyboard must not appear on one either.
3. `MainLayout` reports "the sleep screen is not visible" to the API when it appears. The remote must not:
   it would misreport the console's own screen. The remote needs its own layout, not `MainLayout`.
4. `AttendedPlaybackCircuitHandler` stops a playing voicemail when the last open page closes, counting every
   page. A remote left open would keep that count above zero, so the remote must not be counted.
5. Reconnecting is tuned for the kiosk: a retry every 2 seconds, and pages kept for 10 minutes. The page
   reloads itself when reconnecting *failed*, but the script has no case for *rejected*, which is what a
   phone asleep for longer may get.
6. Many radio calls answer 400 unless the radio is the active input.
7. Song radio's "sign in" message, `SpotifyBrowser` and `SpotifyHistory` link to `/spotify`, a console-sized
   page; on the phone they must not send people there.

## First step: the wake-up check

Build only the frame and the Playing tab first, then test on the owner's phone: lock it for 1 minute, for
15 minutes, and overnight, and time from unlocking to a volume change that works.

- **2 seconds or less each time:** carry on.
- **Longer:** try to improve it, and if it still misses, go back to the owner with the numbers and the
  fallback (the separate light page) before building the rest.

The 2 seconds is the designer's figure, not the owner's.

## How we know it works

- Automated tests for the new screens and for each numbered item above.
- On the real console with the owner's phone: every item under *Goals*; a knob turned on the console moves
  the phone and the reverse; the WiFi dropping and returning; a phone left open for 40 minutes neither
  dims nor changes the console.
- Spotify and radio through a Cast speaker. Playing Spotify over Cast has not been tested before. If it
  fails, report it as its own problem rather than fixing it inside this work.
- The console's own screens unchanged, compared before and after.

## Calls made by the designer, for the owner to check

- One jump per tap for stations, using the list even when it is old.
- Playing your own album or playlist replaces the file player's queue.
- If moving between two Cast speakers fails, the sound comes back to the console.
- The two small fixes to the console itself.
- Wake button when the console is asleep, rather than waking it on any tap.
- 2 seconds as the limit in the wake-up check.
- Any phone on the WiFi, no sign-in.

## Left to the builder

Component and file structure; how the two page shells are separated; how remote pages are left out of the
voicemail count; how shared pieces (song radio, Spotify lists, output switching) are reused or split out;
whether the station jump and "play this album from this song" need new API calls; volume throttling; animation; icon artwork;
order of work after the wake-up check.
