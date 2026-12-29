# Phone remote

Open `http://radio:5002/remote` on a phone that is on the house WiFi. *Add to Home screen* in the phone's browser gives it an
icon and opens it without the browser's bars. Or press **RC** in the console's top bar and scan the code it shows; it closes after
30 seconds, or when you tap outside it. There is no app to install and no sign-in: anyone on the WiFi can use it.

| Tab | What it does |
|---|---|
| Playing | What is playing (it says *Paused* when a song is), previous / play / next, and the input and output. On the radio: frequency steps, the next or previous station already found, presets and band. |
| Music | Spotify, and the console's own music: playlists and artist folders. Tapping something plays it, switching the input if needed. |
| History | What the console heard and played, by day, with a button that starts a Spotify station from a song. Spotify's own list is beside it. |

Volume and mute are on every tab.

## What to know

- **It follows the console.** A knob turned on the console moves the phone within a moment, and the reverse.
- **It never changes how the console behaves.** It does not dim it, keep it awake or put it to sleep. When the console is
  asleep the phone shows a *Wake* button.
- **Playing an album or playlist of your own replaces the file player's queue.**
- **Find stations** makes the radio go quiet for about 20 seconds while it looks.
- **Vinyl** has volume, input and output only.
- Spotify is set up on the console, not the phone: see [SPOTIFY.md](SPOTIFY.md).

## When it says it can't reach the console

It keeps trying every few seconds and recovers without being touched. If it does not, check that the phone is on the house WiFi,
then that both services are running ([deployment.md](deployment.md)).

## For developers

Page and components: `src/Radio.Web/Components/Pages/RemotePage.razor`, `Components/Remote/`, `Services/Remote/`,
`wwwroot/css/remote.css`, `wwwroot/js/remote.js`. The approved design and the plan are
[the spec](superpowers/specs/2026-12-29-phone-remote-design.md) and
[the plan](superpowers/plans/2026-12-29-phone-remote.md).
