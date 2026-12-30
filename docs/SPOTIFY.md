# The Spotify source

Choose and play Spotify music on the console itself, or send it there from a phone. It uses only software and
interfaces that Spotify publishes, as Spotify documents them. It is **off by default**; until it is turned on, the
console behaves exactly as it did without it.

## Set-up

You need Spotify Premium. Steps 1 and 2 are done once at a terminal on the console, as the desktop user.

1. **Install the player.** From a copy of this repository on the console:

   ```bash
   deploy/provision/spotify/setup-spotify.sh --restart-audio
   sudo systemctl restart radio-api
   ```

   `--restart-audio` restarts PipeWire, which stops **all** sound for a few seconds, RotaryPhone calls included.
   Leave it out to have the new sound device appear at the next reboot instead.

2. **Give the player its key.** Create an API key as Spotify's
   [getting-started page](https://developer.spotify.com/documentation/soloist/tutorials/getting-started) describes,
   then:

   ```bash
   ~/.local/bin/soloist setup-api-key        # paste the key; it isn't shown
   systemctl --user enable --now soloist
   ```

3. **Turn it on.** On the console: Settings > Configuration > Spotify > Spotify settings, then *Turn on*. Spotify takes
   the USB input's place in the source list. Untick the box to list both.

4. **Link it.** On a phone on the same Wi-Fi, play something in Spotify, tap the devices icon and choose
   *Radio Console*. The console should start playing it.

5. **Sign in for search and your library.** Do this from a computer, at `http://<console>:5002/spotify`:

   - In the [Spotify dashboard](https://developer.spotify.com/dashboard), create an app with the Web API ticked and
     the redirect address `http://127.0.0.1:5000/api/spotify/auth/callback`. Copy its Client ID.
   - Paste the Client ID on the set-up page, sign in, and follow what the page says.

   Spotify ends this sign-in after about six months; the page then asks for it again.

Song radio needs **Autoplay** switched on in your Spotify settings. Without it, a station stops after its first song.

### Undoing it

*Turn off* on the set-up page puts the source list back. `setup-spotify.sh --remove` uninstalls the player.

## Using it

| To | Do this |
|---|---|
| Browse | Choose Spotify, then the *Browse* tab in the centre panel, or the arrow on the Spotify source button |
| Play a song and carry on in the playlist | Tap the song inside the playlist |
| Play similar songs | Tap the radio waves beside any song, or *Song radio* while it plays |
| Play the album a song is on | Tap the record beside the song, or *Album* while it plays. It starts at the album's first song, in order |
| Keep that as a station | *Save station* in *Up next* (up to 12) |
| Queue a song next | The list icon beside it |
| Pause, skip, seek, volume, shuffle, repeat | The console's usual controls and knobs |

## How it works

```
Console page ── search, playlists ──> Spotify Web API ── "play this on Radio Console" ─┐
     │                                                                                 v
     └── pause, skip, seek ──> radio-api ── ws://127.0.0.1:9090 ──────────────────> Soloist
                                  ^                                                    │ sound
                                  └── track, position, queue ──────────────────────────┤
                                                                                       v
          speakers, Cast, visualizers <── master mixer <── Spotify Capture <── spotify_sink
```

- **[Soloist](https://developer.spotify.com/documentation/soloist)** is Spotify's own headless player. It runs as
  the desktop user's `soloist` service.
- **`60-spotify-sink.conf`** makes a virtual PipeWire device. Soloist plays into one end; the console captures the
  other, as it captures any USB input.
- `SoloistClient` speaks to Soloist, `SpotifyLibraryClient` to the Web API, `SpotifyConsole` joins them to the
  source list, and `SpotifyAudioSource` is the source.

Settings are in the `Spotify` configuration section (`SpotifyOptions`). The sign-in token is in the encrypted
secret store. The Client ID isn't a secret.

## History, song radio and albums

- **Spotify's own list.** With Spotify playing, *Home > History* shows the account's last 50 plays from Spotify,
  repeats included. It covers every device on the account, not only the console. *Other sources* switches to the
  console's own history. `/history` has the same switch, and starts on the console's own.
- **What Spotify lists.** A song is added when it has played to its end, with that time. One that was skipped is not
  (seen on the console 2026-12-28, one of them after more than two minutes of playing). The song in the player is shown
  above the list, from the player itself.
- **Song radio from the console's history.** The button beside each song there, and on `/history`, searches Spotify for
  that title and artist and plays the song, with similar ones after it (Spotify's *Autoplay*, which is a setting of the
  account). It starts at once only if the title and an artist match; otherwise it asks which song was meant. Another
  version, such as a live one or a remix, isn't a match. The rule is `SpotifySongMatch`.
- **The album a song is on.** The record button beside the same songs, and beside songs in Spotify's own list, plays
  the song's album on Spotify from its first song, in order, whatever source the song was heard on. A song of
  Spotify's own says which album it is on. For any other, one search by title and artist lists the song once per
  release, and the album is taken without asking when the console's own name for it matches one of them (never on
  the radio, where that name may be the band), or when only one is an album: an album is taken before an EP, an EP
  before a compilation, and any of them before a single that holds only that song. Otherwise it asks which album.
  A single with one song is played when it is all there is, and the message says so. The rule is `SpotifyAlbumMatch`.
- **From the song that is playing.** On Home, *Radio* and *Album* buttons sit to the right of the cover while the
  source names a real song: a record or a radio song once it is recognised, a file with tags, a phone's song over
  Bluetooth, or Spotify itself. Both switch the console to Spotify; a record keeps turning unheard.

## What it must not do

Spotify's [developer policy](https://developer.spotify.com/policy) and
[terms](https://developer.spotify.com/terms) are why this source differs from the others. **Keep these when
changing the code**, since the account depends on them.

| Rule | How the console keeps it | Where |
|---|---|---|
| Never play it mixed with other audio | Pauses for announcements instead of fading under them; what is started during one waits for its end | `IPausesForAnnouncements`, `AudioManager`, `SpotifyAudioSource` |
| Don't analyze it | No song recognition | `SoundFlowAudioTap` |
| Don't copy it | Diagnostic recording refuses, and drops everything if Spotify becomes the source part-way | `DiagnosticCaptureService` |
| Don't pass the stream on | `/stream/audio` is silent, except to the Cast speaker in use | `SpotifyStreamGuard` |
| Don't keep Spotify's data | No play history: with Spotify playing, the History tab asks Spotify for its own list while it is on screen. Search results for *song radio* and for a song's album are shown and forgotten: no album address is kept. Stations store only a track address | `PlayHistoryTracker`, `SpotifyHistory`, `SpotifySongRadio`, `SpotifyOptions.Stations` |
| Show artwork whole and unaltered, with Spotify's logo | Own now-playing layout, no blurred background. The sleep screen and the strip at the foot of other pages leave the artwork out | `Components/Shared/Spotify`, `Sleep.razor`, `NowPlayingDock.razor` |
| Link names back to Spotify | On a computer. **Not on the console's own screen**, where a link would leave the kiosk with no way back | `SpotifyLink` |
| Don't copy Spotify's look | The console's own design | `spotify.css` |
| Don't redistribute the player | Downloaded from Spotify at set-up; never commit it | `soloist-update` |

Soloist's control socket has no password. It must stay on `127.0.0.1`; `radio-api` refuses any other address.

Two uses aren't clearly settled by the rules: drawing a visualizer from the sound, and casting to a *group* of
speakers. Spotify's own
[announcement](https://developer.spotify.com/blog/2026-08-13-introducing-spotify-soloist) suggests a visualizer and
a multi-room setup as projects, but it is a blog post, not a licence.

## When something is wrong

| What you see | Check |
|---|---|
| "The Spotify player isn't running" | `systemctl --user status soloist` and `journalctl --user -u soloist` |
| It stopped after about three months | Each build works for 90 days. `systemctl --user status soloist-update.timer`; run `~/.local/bin/soloist-update` |
| It plays but there is no sound | `pactl list short sinks` should list `spotify_sink`. If it doesn't, PipeWire hasn't restarted since set-up |
| It plays, but mute and volume do nothing | The player is linked straight to the speakers. `pw-link -l` should show `spotify:output_FL` going to `spotify_sink`. Restart it with `systemctl --user restart soloist`, and check that the installed `soloist.service` sets `node.dont-reconnect` |
| Quieter than other sources | Raise its gain in the now-playing panel (dB value at the lower right) |
| "Radio Console" isn't in the phone's device list | Same Wi-Fi? Is `soloist` running? |
| After a restart it asks for the phone again | `journalctl --user -u soloist -b` shows `login failed`. Usually the player started before the network was up; the unit waits up to five minutes for it. Once the network is up, `systemctl --user restart soloist`. If the installed `soloist.service` has no `ExecStartPre` wait, re-run `deploy/provision/spotify/setup-spotify.sh` |
| Song radio stops after one song | Autoplay is off in your Spotify settings |
