# `ARCH-4` — make Recognition standalone

[← Builder Queue index](../../docs/BUILDER_QUEUE.md)

🔒 **Filed 2026-12-02** with [ADR-037](../../docs/decisions/DECISION-LOG.md). Depends on [`ARCH-3`](../../docs/queue/ARCH-3.md). No plan
yet; this dossier is the scope the owner approved.

✅ **Shipped and closed 2026-12-03:** merged by the owner as `7282211` ([#838](https://github.com/mmackelprang/RTest/pull/838)), deployed and verified the same day, box checks passed (§ Box check, at the end). *(The 🚧 line below is history.)*

🚧 **Built 2026-12-02** on `refactor/arch-4-recognition` ([#838](https://github.com/mmackelprang/RTest/pull/838); open, not merged, not deployed, the box not touched; becomes ✅🔬 on merge).
`Radio.Fingerprinting` no longer references `Radio.Core`, and its tests no longer reference `Radio.Infrastructure`.
Not renamed. See [Outcome](#outcome).

## Why

`Radio.Fingerprinting` is described and packed as a standalone package, but uses `Radio.Core` in 8 files
(2026-12-02, namespace matching). Its tests, `Radio.Fingerprinting.Tests`, reference `Radio.Infrastructure`
for **one type**: `FingerprintDbContext` (`src/Radio.Infrastructure/Audio/Fingerprinting/Data/`), the
`IFingerprintDataConnection` implementation the SQLite repository tests open, in 5 files. Five more files
import `Radio.Infrastructure.Audio.Fingerprinting`, whose only type is `SoundFlowAudioTap`, and use nothing
from it. The repositories and services under test already live in `Radio.Fingerprinting`
([`ARCH-1`](ARCH-1.md) § Test-project references, corrected by its pre-merge review). So the edge is small,
but the package still needs `Radio.Core` to build and the console's Infrastructure to be tested.

## Scope

1. Give `Radio.Fingerprinting` its own small contracts for what it takes from `Radio.Core` now.
2. Move the recognition pieces under `Audio/Fingerprinting` that are not tied to the audio engine into it
   (target name in ADR-037: `Radio.Recognition`; rename or not is the plan's call). The tap adapter
   (`SoundFlowAudioTap`) stays with the host or the engine.
3. The host adapts the package's contracts to `Radio.Core`.
4. `Radio.Fingerprinting.Tests` drops its `Radio.Infrastructure` reference (move `FingerprintDbContext`
   into the package or give the tests their own connection; delete the dead usings), and joins
   `Libraries.slnf`.

## Constraints

- ⛔ Do not rename `useShazamForAllSources` or any persisted config key (`AUD-1`: the SQLite store row would
  orphan and Bluetooth art dies).
- The SQLite schema and file (`fingerprints.db`) do not change.
- `Radio.Configuration.Tests` binds `Radio.Fingerprinting.FingerprintingOptions`; keep the type or move the
  test with it.
- Run `pack-local.ps1` for the package to prove it packs without `Radio.Core`. Publishing it is not in scope
  (ADR-037: a package is produced once a second app consumes it).

## Outcome

Built 2026-12-02 on `refactor/arch-4-recognition`, from `main` `e741a6f`. Code commits: `251c637` (the cover-art
contract), `108eaae` (the move), `d3ca97e` (the test project), `6841c3f` (pre-merge review fixes: dead `using`s and one
new test in the test project, one `InternalsVisibleTo` removed, comments). The measurements below were taken at
`d3ca97e` unless they say otherwise; `6841c3f` changes no runtime code, and the gates, the Linux registrations, schema
and publish diff were re-run on it (Gates, below). Commits after `6841c3f` change only `.md` files.

### The edge, measured by the compiler

`src/Radio.Fingerprinting` was copied to a scratch project with no `Radio.Core` reference (only `Radio.Metrics` and
its own packages), with XML docs on to catch `cref`s. Pass 1 failed on 20 `Radio.Core` types; the compiler stops
binding a body at a missing type, so the rest came from matching all 242 `Radio.Core` type names against the
package's source. **26 types in all**, and the package's final build without `Radio.Core` (0 warnings, 0 errors) is
the proof the list was complete. (`108eaae`'s message says 27; it is 26.)

| Kind | Types |
|---|---|
| Models (`Radio.Core.Models.Audio`) | `TrackMetadata`, `MetadataSource`, `PlayHistoryEntry`, `PlaySource`, `PlayStatistics`, `ArtistPlayCount`, `TrackPlayCount`, `CachedFingerprint`, `FingerprintData`, `FingerprintStatusSnapshot`, `FingerprintPhase`, `FingerprintEventRecord`, `SongRecRecognitionResult`, `SongRecOutcome`, `MetadataLookupResult`, `LookupSource`, `AudioSampleBuffer` |
| Contracts (`Radio.Core.Interfaces.Audio`) | `IFingerprintCacheRepository`, `ITrackMetadataRepository`, `IPlayHistoryRepository`, `IMetadataLookupService`, `ISongRecRecognitionService`, `IAudioSampleProvider` |
| Events (`Radio.Core.Events`, the namespace's only two types) | `TrackIdentifiedEventArgs`, `SongChangedEventArgs` |
| Host service (`Radio.Core.Interfaces`) | `IAlbumArtCacheService` (one call, `SaveFromUrlAsync`) |

**Large by count, but not entangled.** The 25 recognition types are a closed set: nothing that stays in `Radio.Core`
names any of them, once `SourceMetadataPrecedence` (which takes a `TrackMetadata`) leaves. None of the audio contracts
`ARCH-5` will move (`IAudioSource`, `IAudioEngine`, the mixer and source managers) uses them; `IAudioSource` mentions
`PlaySource.Radio` only as `<c>` text in a doc comment. So the stop condition in the Builder's brief for this row
(stop and recommend if the edge set is large or entangled with `ARCH-5`'s audio contracts) did not apply: large, but
not entangled. This dossier itself has no stop condition.

### Decisions

- **Move the recognition domain into the package, not mirror it.** ⚠ **This departs from the wording approved in
  ADR-037 step 4 and Scope items 1 and 3 above** ("its own small contracts", "the host adapts the package's contracts
  to `Radio.Core`"): it moves 25 public types out of `Radio.Core` and builds no adapter, and only `ICoverArtCache` is a
  new contract. The Builder's brief allowed it ("if a Radio.Core type is genuinely shared domain, prefer moving it into
  the package … or an adapter; say which and why"), but the owner has not ruled on it; **confirm before merging.**
  Why: the 25 types are the package's own vocabulary (what it recognises, stores and raises). Giving the package
  copies and having the host map them would have duplicated 17 models and put a mapper on every repository call and
  both events. Moved unchanged; namespaces follow
  the assembly, as in 3c: `Radio.Fingerprinting.Models`, `.Abstractions` (beside the existing
  `IFingerprintDataConnection`) and `.Events`. Each moved file differs from its original only in its `namespace` and
  `using` lines. `Radio.Core` does **not** reference the package.
- **One contract the host adapts: `ICoverArtCache`** (`Radio.Fingerprinting.Abstractions`), the one method
  `BackgroundIdentificationService` used from `IAlbumArtCacheService`. The album-art cache is a host service (the
  Bluetooth source and `/api/albumart` use it too), so it stays in Core and the package declares only what it needs.
  `AlbumArtCacheService` implements both; `AddSoundFlowAudio` forwards `ICoverArtCache` to the same singleton, right
  after the `IAlbumArtCacheService` forward. ⚠ The service resolves it with `GetService`, so a missing registration
  would keep the CDN URL silently. `CoverArtCacheRegistrationTests` pins the forward (fails with the line deleted);
  `BackgroundIdentificationServiceCoverArtTests` pins what a match raises with a cache, a cache that returns nothing, a cache that throws, and none
  (the first fails when the service ignores the cache's answer).
- **`SourceMetadataPrecedence` (with `MetadataFillResult`) moved to `Radio.Infrastructure.Audio.Sources`**, not into the
  package: it uses Core's `StandardMetadataKeys` and only Infrastructure uses it (`PlayHistoryTracker`, the Bluetooth
  and file sources). Its tests moved with it.
- **Nothing under `Audio/Fingerprinting` moved.** `SoundFlowAudioTap` is the engine adapter for `IAudioSampleProvider`
  (scope: it stays with the host). `FingerprintDbContext` creates the whole `fingerprints.db` schema, seven
  non-recognition tables included (presets, audio files, playlists, playlist items, TTS cache and favourites, the Cast
  device cache), and takes Core's `DatabasePathResolver`, so it is the host's. `SqliteAudioFileRepository`,
  `SqliteRadioPresetRepository` and `SqliteTTSVoiceRepository` sit there only because they share the database file;
  they are not recognition. `CastDeviceCacheRepository` (ARCH-3c) still uses the unchanged context.
- **Not renamed to `Radio.Recognition`.** The namespace is also the logger category prefix: `Radio.Fingerprinting` has
  its own override in `src/Radio.API/appsettings.json` (`:25`, Information) and so its own LOG-5 runtime switch. A
  rename would move every category, need a new override and switch, and change the package id, both pack lists
  (`pack-local.ps1`, `build.yml`) and the docs, for no change in behaviour. ADR-037 produces a package only once a
  second app consumes it; that is the time to choose its public name.
- **`Radio.API` and the AudioUAT tool reference the package directly** (their own code names the moved types);
  `Radio.Infrastructure` already did. The only other project-file changes are the package's (drops `Radio.Core`) and
  its test project's (below).

### Tests

`Radio.Fingerprinting.Tests` drops `Radio.Infrastructure`. It used one type from it, `FingerprintDbContext`, which it now
**compiles in by link** (`Shared\FingerprintDbContext.cs`), so the repository tests still run against the production
DDL instead of a copy that could drift. It keeps `Radio.Core` for `DatabasePathResolver` only. The five
`using Radio.Infrastructure.Audio.Fingerprinting;` lines were dead and are deleted. The project joined
`Libraries.slnf`, which builds with no Infrastructure project on Windows and Linux. `Radio.Configuration.Tests` binds
`Radio.Fingerprinting.FingerprintingOptions`, which did not change; its 115 tests pass.

### Test accounting (gate filter `Category!=Integration&FullyQualifiedName!~E2ETests`)

From TRX name lists, Windows (SDK 10.0.400) `main` `e741a6f` against `6841c3f`:

| Project | `main` | ARCH-4 | Moved |
|---|---|---|---|
| Radio.Core.Tests | 269 | **245** | −24: `TrackIdentifiedEventArgsTests` (4) and `SourceMetadataPrecedenceTests` (20) followed their types |
| Radio.Fingerprinting.Tests | 150 | **158** | +4 `TrackIdentifiedEventArgsTests` (now `…Fingerprinting.Tests.Events.`), +4 new `BackgroundIdentificationServiceCoverArtTests` (3 at `d3ca97e`, 1 from the review) |
| Radio.Infrastructure.Tests | 1,908 | **1,929** | +20 `SourceMetadataPrecedenceTests` (now `…Infrastructure.Tests.Audio.Sources.`), +1 new `CoverArtCacheRegistrationTests` |
| Every other project | unchanged | unchanged | — |

Every name on `main`, with the two class prefixes mapped, is in the branch's lists, and every branch name is a `main`
name or one of the five new tests. (Counted at `d3ca97e`, 157; at `6841c3f` the one name added is the review's `Match_WhenTheCacheThrows_StillRaisesTheMatch_WithTheCdnUrl`.) Linux (WSL, `~/dotnet10`, SDK 10.0.403) reports the same lists; the one textual
difference, in a project this PR does not touch, is how each platform prints `double.NegativeInfinity` in a
`LogSpectrumBandsTests` theory's display name (`-∞` / `-Infinity`).

### Registrations

The `arch4_dump` console app (scratch, not committed) calls `AddSoundFlowAudio` and `AddFingerprinting` on fresh
collections, then opens a temp database with the production `FingerprintDbContext` and lists `sqlite_master`.

- `AddSoundFlowAudio`: 136 descriptors on Windows, 137 on Linux at `main`; one more on each at `d3ca97e`, **`ICoverArtCache`,
  Singleton, factory**, immediately after `IAlbumArtCacheService`.
- `AddFingerprinting`: 49 on both. Six service types changed namespace only (`Radio.Core.Interfaces.Audio.X` →
  `Radio.Fingerprinting.Abstractions.X` for the three repositories, `IMetadataLookupService`, `IAudioSampleProvider`,
  `ISongRecRecognitionService`); same implementations and lifetimes.
- With the index column dropped, the two dumps are otherwise **identical on both platforms**: same services, order,
  lifetimes and implementation kinds, so hosted-service start order is unchanged.

### Schema

`sqlite_master` of a fresh database created by the context: **35 objects, identical** text and order at `main` and
`d3ca97e`, on Windows and Linux (`FingerprintDbContext.cs` is not in the diff). The UAT databases, written through the
API, are identical too (below).

### Logging

No logger category changed: the package keeps its namespace, and none of the moved types logs (none takes an
`ILogger`). `GET /api/system/logging/levels` is identical on both builds (`Radio.Fingerprinting`: Information,
configured Information), and the two file sinks are identical after normalising timestamps and ids.
`ShippedLogLevelsTests` gained nothing: 3c's case was a category crossing an override boundary, and none moved here.

### Package

`dotnet pack src/Radio.Fingerprinting/Radio.Fingerprinting.csproj -c Release` (what `pack-local.ps1` and `build.yml`
run, written to a scratch directory rather than the `./packages` feed; not published). The nuspec's dependency
group at `main` began with `Radio.Core 1.0.0`, a package nothing produces (`pack-local.ps1` lists it as "Future"), so
`main`'s package could not have been restored outside this repo. At `d3ca97e` it is `Radio.Metrics 2.0.0`, the
Microsoft packages and SQLitePCLRaw only.

### UAT (local, Windows)

The Release `Radio.API` (Windows TFM, `Development`, `127.0.0.1:5199`, Bluetooth start-up and auto-accept off) was
copied to a fresh directory, so it created its own `./data` (no real `fingerprints.db` was opened), started, driven,
and stopped by PID: `main` (`e741a6f`), then `d3ca97e`. No `Radio.API` process was left.

Each run wrote four plays through `POST /api/playhistory` (Radio/Shazam, Bluetooth/Avrcp, File/FileTag, an untitled
Vinyl), a bad source (400) and a duplicate (409), then read them back (the list, `today`,
`source/{Radio,Bluetooth,All,Cassette}`, `search`, `statistics`, by id, a missing id; not `range` or `date/{date}`),
read `/api/audio/fingerprint/status`, saved and re-read the System Config page's `fingerprinting` section
(`useShazamForAllSources: true`) in its own empty store, and read `logging/levels` and `/openapi/v1.json`.

**All 25 responses have the same status and, with ids, timestamps and the SHA normalised, the same body**, the
359 KB OpenAPI document included (schema ids unchanged). The databases match row for row: `Source` stored as `Radio`,
`Bluetooth`, `File`, `Vinyl`, `MetadataSource` as `Shazam`, `Avrcp`, `FileTag`. The stored configuration keys are the
same six, `fingerprinting:useShazamForAllSources` among them. File sinks: 112 lines each, 0 `[ERR]`/`[FTL]`.

Not exercised here: SongRec, a real identification and its cover-art download (the box; the moved and new tests cover
the cycle).

### Measurements

| | `main` | ARCH-4 |
|---|---|---|
| `RadioConsole.sln -c Release --no-incremental`, Windows | 32.9 s | 26.6 s |
| `Radio.Fingerprinting.Tests` (Duration), Windows / Linux | 27 s / not run | 26 s / 26 s |

`Radio.Fingerprinting` alone, `--no-incremental`, at `d3ca97e`: 0 warnings, 0 errors, building `Radio.Metrics` and
itself only, on Windows and Linux.

One sample each on a machine running other work: read the direction, not the decimals.

**Warnings: 32 / 0 on both platforms**, `--no-incremental`, at `main` and `d3ca97e`. The file:line lists match except
two lines shifted by the `using`s added above them: `BluetoothAudioSource.cs` 782 → 784 and `USBAudioSourceBase.cs`
478 → 479, the same statements (checked). Every `.slnf` builds on Linux: Web 8 warnings, Tuner 0, Libraries 3,
Leaves 3, all 0 errors; Libraries builds `Radio.Fingerprinting.Tests` and nothing from Infrastructure.

### Publish diff (deploy-shaped: `-f net10.0 -r linux-x64`, framework-dependent, on Linux)

`main` `e741a6f` against `d3ca97e`: **same 76 files, same 46 libraries in `deps.json`, `runtimeconfig.json` identical.**

- `Radio.Core.dll` 256,512 → 216,064 (and `.pdb`, `.xml`): it lost 175 documented members.
- `Radio.Fingerprinting.dll` 166,912 → 199,680 and `Radio.Infrastructure.dll` 1,084,416 → 1,087,488 (and their `.pdb`,
  `.xml`): every one of Core's 175 members reappears in one of them under its new namespace, and the only other
  documented changes are `ICoverArtCache` (2 members) and 37 members whose doc ids changed because a parameter's type
  changed namespace.
- `Radio.API.dll`/`.pdb`: `using` lines and the direct reference. `Radio.API.xml` +24 bytes: four doc ids that name a
  moved type.
- `Radio.API.deps.json` +10 bytes: `Radio.API` gains its `Radio.Fingerprinting` dependency and `Radio.Fingerprinting`
  loses `Radio.Core`.
- `Radio.Audio.Cast`, `Radio.Audio.Dsp`, `Radio.Display`, `Radio.Input`, `Radio.Weather` `.dll`/`.pdb`: same size, a few
  bytes differ: they reference `Radio.Core`, whose content changed (deterministic MVID), as in 3b and 3c.
- Everything else byte-identical, `appsettings.json` included.

Re-run at `6841c3f`: the same list, the same sizes, except `Radio.Infrastructure.pdb` 240,592 → 240,584 (the removed
`InternalsVisibleTo`). The Linux registration and schema dumps at `6841c3f` are identical to `d3ca97e`'s.

### Gates (final code commit `6841c3f`; later commits change only `.md` files)

| | Windows (SDK 10.0.400) | Linux (WSL, SDK 10.0.403) |
|---|---|---|
| `RadioConsole.sln -c Release --no-incremental` | 32 / 0, locations as above | 32 / 0, locations as above |
| Tests | all green but the six known `SrcVariableResamplerTests` (Infrastructure.Tests 1,921 passed, 6 failed, 2 skipped of 1,929; Fingerprinting.Tests 158/158) | all green (Infrastructure.Tests 1,928 passed, 1 skipped of 1,929; Fingerprinting.Tests 158/158) |
| Every `.slnf` | `Libraries.slnf` 3 / 0, no Infrastructure (at `d3ca97e`) | Web 8, Tuner 0, Libraries 3, Leaves 3; 0 errors; Libraries builds `Radio.Fingerprinting.Tests` and no Infrastructure |

### Pre-merge review

One reviewer (session model), briefed to falsify; read-only, no builds. **No HIGH.** It found true: the schema, every
stored enum's names and values, `FingerprintingOptions` and both `appsettings*.json` untouched (no `src` code reads
`useShazamForAllSources` before or after, so its effect is unchanged); `CastDeviceCacheRepository` and its forward
intact; `AddFingerprinting` unchanged but for the six namespaces, `AddSoundFlowAudio` one forward added; every host
that had the album-art cache now also has `ICoverArtCache` (`Radio.API`, the IntegrationTests factory; AudioUAT had
neither); no logger category moved; the package needs nothing from `Radio.Core` by any path; only the two test classes
moved, namespace and `using`s only; no reflection, JSON, SignalR or OpenAPI name depends on a moved namespace.

- **MEDIUM (open, for the owner):** the build moves the recognition types instead of adding "small contracts" that "the
  host adapts", the wording ADR-037 step 4 and this dossier's Scope approved; the owner has not ruled on that. Now
  stated under Decisions and in the ADR amendment; the "stop condition" sentence wrongly credited this dossier and is
  reworded.
- **LOW (fixed):** dead `using Radio.Core.*` lines in `Radio.Fingerprinting.Tests` (the five left are the files that
  open the linked context); no test of a cache that throws (added, and it fails when the service's catch rethrows);
  Infrastructure's `InternalsVisibleTo Radio.Fingerprinting.Tests` (removed); the CS0436 hazard of the linked file
  (recorded in the test csproj); `Radio.API.csproj`'s comment named three of the five files; `deploy/scripts/seed-test-history.sql`
  pointed at `PlayHistoryEntry`'s old path; `docs/fingerprinting.md`'s File Structure Summary (now covered by the note);
  the queue banner said the compiler found all 26 types; the `ARCH-3` row still said #837 was open; the `ARCH-4` row
  used ✅🔬 ("merged") while the PR is open (now 🚧).
- **LOW (left):** `108eaae`'s message says 27 types (it is 26; to be fixed in the squash message). `docs/testing.md`'s
  counts are the v1.0.0 snapshot its column header names, not current figures, so they were not changed.
  `CoverArtCacheRegistrationTests` resolves `AlbumArtCacheService`, whose constructor creates `./data/albumart` under
  the test's working directory (the `bin` output, ignored by git); `AlbumArtCacheServiceTests` already does the same,
  and the fixed path is in production code.

### For the owner after a deploy (none of this was exercised on the box)

1. `curl -s http://radio:5000/api/health/version` shows the merge SHA (and `:5002` the same).
2. On the radio, let a song play for a minute: it is identified, and `curl -s http://radio:5000/api/audio/fingerprint/status`
   shows the match.
3. `curl -s 'http://radio:5000/api/playhistory?limit=3'` lists that play as a new entry with its title and artist.
4. The identified song's cover art URL starts with `/api/albumart/` (the cache), not the Shazam CDN.
5. Bluetooth: a phone track shows its AVRCP title and artist (not SongRec's); art still fills from recognition where
   AVRCP has none (AUD-1, AUD-17).
6. `curl -s http://radio:5000/api/system/logging/levels` still lists `Radio.Fingerprinting` at its configured level.

### Box check (2026-12-03, box on `39c9b23`, which contains this row's `7282211`)

✅ **Passed; row archived.**

- **Owner, manually:** song recognition, file playback and casting work.
- **Read off the box after that** (items 2–6 above; the deploy's SHA verification covers item 1):
  - **Play history:** new entries for a local file (Cheap Trick: `FileTag` metadata, cover art
    `/api/albumart/…`) and Bluetooth plays.
  - **Bluetooth:** Def Leppard shows `metadataSource` `Avrcp` (the phone's title and artist kept),
    `identificationConfidence` 0.8 (SongRec matched it) and cover art from the cache (`/api/albumart/…`), so
    AUD-1's precedence holds and recognition still fills the art.
  - **Logging:** `GET /api/system/logging/levels` shows `Radio.Fingerprinting` at `Information`, as configured.
- **Owner, ARCH-5a's live UAT the same day:** Bluetooth track art appears.
