# Radio.Fingerprinting

Audio fingerprinting and recognition library providing:

- **SongRec (Shazam) integration** — wraps the SongRec binary for audio recognition
- **MusicBrainz metadata lookup** — artist, album, cover art via MusicBrainz + Cover Art Archive APIs
- **Background identification service** — hosted service with duplicate suppression and song change detection
- **SQLite persistence** — fingerprint cache, track metadata, and play history repositories

It carries its own domain types: models (`Radio.Fingerprinting.Models`: `TrackMetadata`, `PlayHistoryEntry`,
`PlaySource`, …), contracts (`Radio.Fingerprinting.Abstractions`: the repositories, `IAudioSampleProvider`,
`ISongRecRecognitionService`, …) and events (`Radio.Fingerprinting.Events`: `TrackIdentifiedEventArgs`,
`SongChangedEventArgs`).

## Dependencies

- `Radio.Metrics` — optional metrics collection
- `Microsoft.Data.Sqlite` — database access
- `Microsoft.Extensions.Hosting.Abstractions` — hosted service support

No `Radio.Core` (since `ARCH-4`).

## Usage

Register services via DI in the consuming application. The host provides:

- `IFingerprintDataConnection` — a SQLite connection whose database already has the `FingerprintCache`,
  `TrackMetadata` and `PlayHistory` tables; the package does not create them. The console's is `FingerprintDbContext`
  in `Radio.Infrastructure`.
- `IAudioSampleProvider` — captures the audio to identify. The console's is `SoundFlowAudioTap`.
- `ICoverArtCache` — optional; stores a match's cover art locally. Without it the recogniser's URL is kept. A match
  whose reply has no art reuses art stored earlier for the same song only through it (`TryReuse`, AUD-115).
