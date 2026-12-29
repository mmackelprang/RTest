# Phone Remote Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Phone-shaped screens at `/remote` on `Radio.Web` that control the console's music from the couch.

**Architecture:** One Blazor Server page with its own layout, styles and start-up script, chosen in `App.razor` by request path. It reads the existing singletons (`AudioStateHubService`, `AudioStateStore`) and API clients through one scoped `RemoteConsole` service. Three small API additions: one station jump, playing a folder or playlist from a given song, and announcing which Cast speaker is in use.

**Tech Stack:** .NET 10, Blazor Server, Radzen (dialogs and notifications only), SignalR, xUnit, bUnit, Moq, FluentAssertions.

**Spec:** `docs/superpowers/specs/2026-12-29-phone-remote-design.md` (approved 2026-12-29). Read it first; the picture beside it is the layout.

## Global Constraints

- Work on branch `feat/phone-remote`, cut from `docs/phone-remote-design`, in a worktree outside the repository. Never commit to `main`. Queue row `UI-40`.
- 2-space indent, file-scoped namespaces, nullable on. Release build stays at **32 warnings, 0 errors**, measured with `--no-incremental`.
- Touch targets at least 48 px. Colours, fonts and source accents come from `design-system.css` variables.
- Current Chrome on Android first; current Safari on iPhone should work. Any phone on the WiFi, no sign-in.
- No song, search or phone data logged at Information in `Radio.Web`.
- The console's own screens look and behave exactly as before, except: the right Cast speaker name, and a playlist with no files left no longer stopping the music.
- Spotify's logo and links back to Spotify appear wherever its content does (`docs/SPOTIFY.md`). Spotify data is not stored.
- The repository is public: no real speaker, room or person names in code, tests or pictures.
- Tests never wait on a wall clock for production timers: use `TimeProvider` / `FakeTimeProvider`. No sockets: use `RoutedApiHandler`, `OfflineHubTransport`.
- Never pipe `dotnet test`; redirect to a file outside the repository and print `$?`.
- Deploying to the console needs the owner's approval each time, and `callState` must be `Idle` first.

Test command used below, with `<P>` the project and `<F>` the filter:
`dotnet test tests/<P> -c Release --filter "FullyQualifiedName~<F>" > "$LOG" 2>&1; echo "exit=$?"`. Pass means `exit=0` and a `Passed!` line with a non-zero count.

## Review Focus

1. The phone wakes with a connection that looks alive but is dead: the first tap must not vanish silently (Task 1).
2. A knob is turned on the console while a finger drags the volume: the bar must not jump, and must settle on the console's value afterwards (Task 3).
3. The radio stops being the input while the phone still shows radio buttons: a tap says so and the screen corrects itself (Task 7).
4. Folder and playlist names containing `'`, `&`, `#`, `%` or accents: they must open and play (Tasks 10, 11).
5. Several quick taps on an album, a speaker or "next station": one action, not several (Tasks 7, 9, 11).

## File Structure

| File | Responsibility |
|---|---|
| `src/Radio.Web/Components/App.razor` | Picks the console or phone page shell by path |
| `src/Radio.Web/Components/ConsoleHead.razor`, `ConsoleScripts.razor` | The present head and scripts, moved unchanged |
| `src/Radio.Web/Components/Remote/RemoteHead.razor`, `RemoteScripts.razor` | The phone's head and scripts |
| `src/Radio.Web/Components/Layout/RemoteLayout.razor` | Radzen hosts, circuit marking; no console behaviour |
| `src/Radio.Web/Components/Pages/RemotePage.razor` | `@page "/remote"`: tabs, volume bar, banners |
| `src/Radio.Web/Components/Remote/*.razor` | One component per screen or sheet |
| `src/Radio.Web/Services/Remote/RemoteConsole.cs` | What the console is doing, for one phone |
| `src/Radio.Web/Services/Remote/RemoteCircuitMarker.cs` | Leaves phones out of the voicemail count |
| `src/Radio.Web/wwwroot/css/remote.css`, `js/remote.js`, `remote.webmanifest`, `images/remote-icon-192.png`, `-512.png` | Phone look, start-up, home-screen icon |
| `src/Radio.API/Services/FileListPlayer.cs` | Replaces the file queue and plays, or changes nothing |

Web tests go in `tests/Radio.Web.Tests/Components/Remote/` and `Services/Remote/`; API tests in `tests/Radio.API.Tests/`.

---

## Part 1: up to the wake-up check

The spec puts the wake-up check first. To reach it soonest, Part 1 has the frame, volume and play controls. The radio controls and the Input and Output sheets follow in Part 2; until then those two buttons only show names.

### Task 1: The phone page shell

**Files:** Create `ConsoleHead.razor`, `ConsoleScripts.razor`, `Remote/RemoteHead.razor`, `Remote/RemoteScripts.razor`, `Layout/RemoteLayout.razor`, `Pages/RemotePage.razor`, `remote.css`, `remote.js`, `remote.webmanifest`, two icons. Modify `App.razor`. Test `tests/Radio.Web.Tests/Configuration/RemoteShellPipelineTests.cs`.

**Interfaces — Produces:**
- `App.razor`: `internal static bool IsRemote(PathString path) => path.StartsWithSegments("/remote");`, fed by `[CascadingParameter] HttpContext`.
- `RemotePage` with `internal enum Tab { Playing, Music, History }`; bottom bar `nav.rm-tabs` with three buttons; opens on Playing; empty tab bodies for now.
- `window.radioRemote`: `register(dotNetRef)`, `getPreference(key)`, `setPreference(key, value)` (localStorage).
- `RemotePage`: `[JSInvokable] public bool Ping() => true;`
- CSS prefix `rm-`; `<html class="rm">` on the phone shell only.

- [ ] **Step 1: Write the failing tests** (class fixture `RadioWebFactory`, real pipeline)

```csharp
[Fact] public async Task Remote_IsAPhonePage()
{
  var html = await Client.GetStringAsync("/remote");
  html.Should().Contain("width=device-width, initial-scale=1").And.Contain("css/remote.css").And.Contain("remote.webmanifest").And.Contain("js/remote.js");
  html.Should().NotContain("width=1920").And.NotContain("user-scalable=no").And.NotContain("idle-dimmer.js").And.NotContain("virtual-keyboard");
}

[Theory, InlineData("/"), InlineData("/history"), InlineData("/sleep")]
public async Task ConsolePages_KeepTheirShell(string path)
{
  var html = await Client.GetStringAsync(path);
  html.Should().Contain("width=1920, height=720").And.Contain("idle-dimmer.js").And.Contain("virtual-keyboard.js").And.NotContain("remote.css");
}

[Fact] public async Task Manifest_OpensTheRemote() // name "Console Remote", start_url "/remote", scope "/remote", display "standalone"
```

- [ ] **Step 2: Run; expect FAIL** (`Radio.Web.Tests`, `RemoteShellPipelineTests`; `/remote` is 404).
- [ ] **Step 3: Split the shell.** Move the console's head links and scripts verbatim into `ConsoleHead` and `ConsoleScripts`; `App.razor` keeps `<html>`, `<body>`, `Routes` and `HeadOutlet`. `RemoteHead` loads the Radzen theme, `design-system.css`, `spotify.css`, `remote.css` and the icon font.
- [ ] **Step 4: Undo the panel size in `remote.css`:** `html.rm, html.rm body { width: 100%; height: 100dvh; overflow: hidden; }`, with `env(safe-area-inset-*)` padding. Each tab body scrolls by itself; the volume bar and tabs do not move.
- [ ] **Step 5: Write `remote.js`.** It starts Blazor with 500 ms between the first 20 retries, then 2 s, without end. The overlay reads "Can't reach the console. Trying again…". When the page becomes visible: if disconnected, call `Blazor.reconnect()`, and reload when it returns `false`; if it seems connected, call `Ping` and reload when no answer comes within 1000 ms. The same reload applies when the framework marks the overlay `components-reconnect-rejected` or `-failed`.
- [ ] **Step 6: Write `RemoteLayout` and `RemotePage`.** The layout has `<RadzenComponents />` and `@Body`, and calls neither `SetSleepScreenVisibleAsync` nor `radioSleepManager`.
- [ ] **Step 7: Run; expect PASS.** Then run the whole of `Radio.Web.Tests`; expect no new failures.
- [ ] **Step 8: Check in a browser** at 390 × 844 and 844 × 390 against a local `Radio.Web`. Stop and restart the web process; the page recovers untouched. Block the socket while it still looks connected, hide and show the page; it reloads within 2 seconds (Review Focus 1).
- [ ] **Step 9: Commit** `UI-40: a phone page shell at /remote`.

### Task 2: Phones don't keep a voicemail playing

**Files:** Create `Services/Remote/RemoteCircuitMarker.cs`. Modify `Services/AttendedPlaybackCircuitHandler.cs`, `Program.cs:519-523`, `RemoteLayout.razor`. Test `Services/Remote/RemoteCircuitMarkerTests.cs`.

**Interfaces — Produces:**
- `AttendedPlaybackCircuitHandler`: `internal Task DiscountOneAsync()` (one fewer, applying the same reached-zero stop as a close) and `internal void CountOneAgain()`.
- `public sealed class RemoteCircuitMarker(AttendedPlaybackCircuitHandler attended) : CircuitHandler` with `public Task MarkAsync()` (once only) and `Order => -1`.
- Registered scoped, and again as `CircuitHandler` resolving that same scoped instance, so the page and the framework share it.

The attended handler deliberately never reads its `Circuit` argument (ADR-029 §7.4); keep that. On close the marker first counts its page again, so the handler's own decrement stays matched.

- [ ] **Step 1: Write the failing tests**, reusing the rig in `AttendedPlaybackCircuitHandlerTests` (extract it to a shared helper):

```csharp
[Fact] public async Task AKioskReload_StopsAVoicemail_WithAPhoneOpen()      // kiosk open, phone open + marked, kiosk closes => rig.Stops single "evp-live"
[Fact] public async Task APhoneClosing_StopsNothing_WhileTheKioskIsOpen()   // OpenCircuits == 1, Stops empty
[Fact] public async Task MarkingTwice_CountsOnce()                          // OpenCircuits == 1 with the kiosk open
[Fact] public async Task ThePageAndTheFramework_GetTheSameMarker()          // same scope: GetServices<CircuitHandler>() contains GetRequiredService<RemoteCircuitMarker>()
```

- [ ] **Step 2: Run; expect FAIL** to compile.
- [ ] **Step 3: Implement**, and call `MarkAsync` in `RemoteLayout.OnInitializedAsync`.
- [ ] **Step 4: Run these and `AttendedPlaybackCircuitHandlerTests`; expect PASS** with no existing test changed.
- [ ] **Step 5: Commit** `UI-40: a phone left open does not keep a voicemail playing`.

### Task 3: Console state and the volume bar

**Files:** Create `Services/Remote/RemoteConsole.cs`, `Components/Remote/RemoteVolume.razor`. Modify `SystemApiService.cs`, `RemotePage.razor`, `Program.cs`. Tests `RemoteConsoleTests.cs`, `RemoteVolumeTests.cs`.

**Interfaces — Produces:**

```csharp
public sealed class RemoteConsole : IAsyncDisposable   // scoped
{
  public PlaybackStateDto? Playback { get; }  public NowPlayingDto? NowPlaying { get; }  public AudioSourceDto? Source { get; }
  public bool IsReachable { get; }            // the API answered the last read, and the hub is connected
  public bool IsAsleep { get; }
  public bool CanControl => IsReachable && !IsAsleep;
  public event Action? Changed;
  public Task StartAsync();                   // starts the hub, subscribes, reads everything
  public Task RefreshAsync();
  public Task<bool> RunAsync(Func<CancellationToken, Task<bool>> action, string failed);
}
// SystemApiService
public Task<SleepStateDto?> GetSleepAsync(CancellationToken cancellationToken = default);   // GET /api/system/sleep
// RemoteVolume: [Parameter] int Value, bool IsMuted, bool Disabled; EventCallback<int> OnSet, EventCallback OnToggleMute
```

`RunAsync` allows one action at a time, ignoring a second tap while one runs. On failure it shows `failed` as a Radzen warning and refreshes. It never throws.

- [ ] **Step 1: Write the failing tests**

```csharp
// RemoteConsole
Start_ReadsPlaybackNowPlayingSourceAndSleep
ApiSilent_IsNotReachable_ThenRecoversOnTheNextGoodRead     // retry every 3 s through FakeTimeProvider
SleepStateChanged_True_SetsIsAsleep_AndCanControlFalse
SecondActionWhileOneRuns_IsIgnored                          // the inner function ran once
AFailedAction_SaysSo_AndRefreshes                           // notification Detail == failed; a second GET /api/audio
// RemoteVolume
Dragging_SendsAtMostOneVolumeEvery150ms_AndAlwaysTheLast    // FakeTimeProvider: 10 inputs in one window => first and last only
AConsoleChangeDuringADrag_DoesNotMoveTheBar                 // Value parameter changes; the shown value does not
AfterTheDrag_TheConsolesValueWins                           // Review Focus 2
SpeakerButton_TogglesMute_AndShowsIt                        // aria-label "Unmute" and icon volume_off when muted
```

- [ ] **Step 2: Run; expect FAIL** to compile.
- [ ] **Step 3: Implement.** Seed as `NowPlayingDock` does. The bar is `<input type="range" min="0" max="100" step="1">`; the API takes 0–1.
- [ ] **Step 4: Put the bar above the tabs.** `RemotePage` calls `StartAsync` and shows the unreachable banner with the spec's wording. When asleep, Playing shows "The console is asleep" and a Wake button (`SetSleepAsync(false)`), and every other control is disabled.
- [ ] **Step 5: Run; expect PASS. Step 6: Commit** `UI-40: volume, mute, sleep and connection state on the phone`.

### Task 4: Playing, for everything but the radio

**Files:** Create `Components/Remote/RemotePlaying.razor`, `RemoteTransport.razor`. Modify `RemotePage.razor`. Test `RemotePlayingTests.cs`.

**Interfaces — Consumes** `RemoteConsole`. **Produces** `RemotePlaying` with `[Parameter] EventCallback OnInput` and `OnOutput`.

- [ ] **Step 1: Write the failing tests**

```csharp
Spotify_ShowsCoverTitleArtist_LogoAndLink_AndThreeButtons
Buttons_FollowWhatTheSourceSupports          // CanNext false => no Next button (Bluetooth)
Vinyl_ShowsTheWordVinyl_AndNoTransport       // plus the recognised title when NowPlaying has one
PlaceholderTitles_AreNotShown                // "No Track" and "--" never render
PlayPause_FollowsIsPlaying                   // aria-label "Pause" while playing, "Play" otherwise
AVeryLongTitle_IsKeptToTwoLines              // class rm-clamp-2 on the title
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement**, reusing `SpotifyLogo`, `SpotifyLink` and `SourceTypeHelper`. Radio shows frequency and station name only, until Task 7.
- [ ] **Step 4: Run; expect PASS. Step 5: Commit** `UI-40: the Playing tab`.

### Task 5: The wake-up check — STOP HERE for the owner

- [ ] **Step 1:** `gate full` if available, otherwise the Release build (32/0) and every non-E2E test project. Record the result.
- [ ] **Step 2:** Ask the owner to approve a deploy. Deploy, then confirm both `/api/health/version` answers match the commit.
- [ ] **Step 3:** The owner opens `/remote`, adds it to the home screen, and locks the phone for 1 minute, 15 minutes and overnight. Each time, time from unlock to a volume change that works.
- [ ] **Step 4: Decide.** 2 seconds or less each time: go on to Part 2. Longer: improve `remote.js` once and repeat; if it still misses, take the numbers and the fallback (the separate light page) to the owner and build nothing more.

---

## Part 2: only after the check passes

### Task 6: API — jump to the next found station

**Files:** Modify `IScanStationMap.cs`, `BandMapService.cs:303-372`, `RadioController.cs`, `BandMapDtos.cs`, `BandMapController.cs`; web `ApiModels.cs`, `RadioApiService.cs`. Tests `BandMapServiceScanTests.cs`, new `RadioControllerStationJumpTests.cs`.

**Interfaces — Produces:**
- `IScanStationMap.GetFoundStations(string band, long frequencyHz, out string? whyNot)`: as `GetScanStations`, without the age and disabled checks. Both share one private method; `GetScanStations` behaves as before.
- `POST /api/radio/station/{direction}` (`up` | `down`) → 200 `RadioStateDto`; 400 when the radio isn't the input or the direction is wrong; 409 `{ "error": "No stations found on this band yet" }`.
- `BandMapResponseDto.FoundStationsHz` (`IReadOnlyList<long>`), API and web, from the same method.
- `RadioApiService.JumpStationAsync(bool up, CancellationToken cancellationToken = default) : Task<bool>`.

- [ ] **Step 1: Write the failing tests**, over a real `SDRRadioAudioSource` as in `RadioControllerPresetRecallTests`:

```csharp
Up_GoesToTheNextStation_AndStaysThere        // stations 91.5, 92.3, 105.1; at 91.5 => 92.3 MHz, IsScanning false
Down_FromTheLowest_GoesRoundToTheHighest     // at 91.5 => 105.1
AMapThreeDaysOld_IsStillUsed                 // GetScanStations null with "map-stale"; GetFoundStations is not
ARunningScan_IsStoppedFirst
NoMap_Is409_AndTheFrequencyIsUnchanged
RadioNotTheInput_Is400
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement** with `StationListScan.Next` and `RadioBandSwitch.TuneAsync` in the current band. The controller takes `IScanStationMap?` as an optional last constructor parameter, so existing tests compile unchanged.
- [ ] **Step 4: Run, with all `RadioController*` and `BandMap*` tests; expect PASS. Step 5: Commit** `UI-40: jump once to the next found station`.

### Task 7: The radio on the phone

**Files:** Create `Components/Remote/RemoteRadio.razor`, `RemoteSheet.razor`. Modify `RemotePlaying.razor`. Test `RemoteRadioTests.cs`.

**Interfaces — Produces** `RemoteSheet` (`Title`, `IsOpen`, `OnClose`, `ChildContent`): slides from the bottom, closes on the backdrop, a downward swipe, the phone's Back button and Escape; focus goes in and returns.

- [ ] **Step 1: Write the failing tests**

```csharp
StationButtons_Jump_AndDoNotStartAScan           // POST /api/radio/station/up; nothing to /scan/start
QuickTaps_JumpOnce                               // two clicks while the first is pending => one request (Review Focus 5)
NoFoundStations_OffersFindStations_WithTheWarning // "The radio goes quiet for about 20 seconds" before POST bandmap/scan
StepButtons_ShowTheRadiosOwnStep                 // Step 200000 => "− 0.2" and "+ 0.2"
EveryPresetIsListed_AndTheCurrentOneMarked       // same band, and frequency within half a step
APresetSavedWithoutAName_ShowsItsFrequency       // "FM - 105.10 MHz" => "105.1"; "FM Rock 92 92.30 MHz" => "Rock 92"
BandSheet_ListsOnlyBandsThatCanBeReceived
TheStationName_AndTheRecognisedSong_ShowWhenKnown  // RdsStationNameStable, else RdsStationName
RadioNoLongerTheInput_SaysSo_AndRefreshes        // 400 => "The console isn't on the radio any more." (Review Focus 3)
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement.** Preset text is `internal static string PresetLabel(RadioPresetDto preset)`: remove a leading band code, separators, and a trailing frequency with "MHz" or "kHz"; if nothing is left, use `FrequencyFormatter`.
- [ ] **Step 4: Run; expect PASS. Step 5: Commit** `UI-40: tuning and presets on the phone`.

### Task 8: Choosing the input

**Files:** Create `Components/Remote/RemoteInputSheet.razor`. Modify `RemotePage.razor`. Test `RemoteInputSheetTests.cs`.

- [ ] **Step 1: Write the failing tests:** `ListsInputs_WithTheConsolesNames_AndMarksTheOneInUse` (labels Radio, Vinyl, File player, Spotify, Bluetooth), `SpotifyTurnedOff_IsNotListed`, `Choosing_SwitchesOnce_AndCloses`, `AFailedSwitch_KeepsTheOldInputMarked_AndSaysSo` ("Couldn't switch to Vinyl.").
- [ ] **Step 2: Run; expect FAIL. Step 3: Implement** from `SourcesApiService.GetSourcesAsync` and `SwitchSourceAsync`. **Step 4: Run; expect PASS. Step 5: Commit** `UI-40: choose the input from the phone`.

### Task 9: Choosing the output, and the right speaker name everywhere

**Files:** Modify `AudioStateUpdateService.cs`, `AudioStateHubService.cs`, `MainLayout.razor`; create `Components/Remote/RemoteOutputSheet.razor`, `Services/OutputList.cs`. Tests `AudioStateUpdateServiceCastDeviceTests.cs`, `MainLayoutCastPickTests.cs`, `AudioStateHubServiceEventDeclarationCensusTests.cs`, `RemoteOutputSheetTests.cs`.

**Interfaces — Produces:**
- Hub message `CastDeviceChanged` with a `CastDeviceDto`-shaped body or null, sent when the connected Cast device's id changes. `AudioStateHubService.CastDeviceChanged : Func<CastDeviceDto?, Task>`.
- `OutputList.LoadAsync(DevicesApiService devices, CancellationToken ct)`: visible outputs with friendly names, moved out of `MainLayout.LoadOutputDevicesAsync` and used by both.

- [ ] **Step 1: Write the failing tests**

```csharp
MovingFromOneSpeakerToAnother_IsAnnouncedOnce    // OutputChanged not sent, CastDeviceChanged sent once with the new name
TheConsolesChip_FollowsASpeakerChosenElsewhere   // MainLayout shows "Speaker B" after the message
LocalOutputsFirst_ThenSpeakers_AndNoHttpStream   // "http-stream" and "google-cast" are not rows themselves
MoreThanFourSpeakers_AreBehindMoreSpeakers       // which also runs discovery
ChoosingASpeaker_ShowsConnecting_AndSavesItAsDefault
AFailedSpeaker_SaysWhereTheSoundIs               // re-reads outputs: "Couldn't connect to Speaker B. Playing on Soundbar."
QuickTaps_ConnectOnce                            // Review Focus 5
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement**; connect through `CastDefaultPick.ConnectAsync`, then `SetDefaultCastDeviceAsync`, as the console does.
- [ ] **Step 4: Run, with every `MainLayout*`, `OutputPicker*` and `CastDeviceDropdown*` test; expect PASS. Step 5: Commit** `UI-40: choose the output from the phone; both screens name the right speaker`.

### Task 10: API — play a folder or playlist from a song

**Files:** Create `src/Radio.API/Services/FileListPlayer.cs`. Modify `FilesController.cs`, `PlaylistsController.cs:219-290`, `Program.cs`; web `FileApiService.cs`, `PlaylistApiService.cs`. Tests `FileListPlayerTests.cs`, `PlaylistsControllerLoadTests.cs`, `FilesControllerPlayFolderTests.cs`.

**Interfaces — Produces:**

```csharp
public sealed record FileListPlayResult(int Playing, int Missing);
public interface IFileListPlayer
{
  // Missing files are left out. None left: returns Playing = 0 and changes nothing, not even the input.
  Task<FileListPlayResult> PlayAsync(IReadOnlyList<string> paths, int startIndex, bool shuffle, CancellationToken ct = default);
}
```

- `POST /api/files/play-folder` `{ "path", "startPath"?, "shuffle" }` and `POST /api/playlists/{id}/play` `{ "startIndex", "shuffle" }` → 200 with the result; 409 `{ "error": "None of these files can be found." }` when none are left; folder paths go through `IsPathAllowed` and `ListFolderTracksAsync`.
- Web: `PlayFolderAsync(string path, string? startPath, bool shuffle)` and `PlayAsync(string id, int startIndex, bool shuffle)`, each returning `Task<(bool Ok, string? Error)>`.

Order inside `PlayAsync`: check files; switch to the file player; `SetShuffleAsync(shuffle)`; `LoadPlaylistAsync`; then `JumpToFullPlaylistIndexAsync` when starting part-way, otherwise `PlayAsync`. A missing start file means the next one that exists.

- [ ] **Step 1: Write the failing tests**

```csharp
AllFilesMissing_DoesNotSwitchInput_OrTouchTheQueue
Load_AllFilesMissing_LeavesTheRadioPlaying        // PlaylistsController.Load: GetOrCreateSourceAsync never called
StartingAtTheThirdSong_PlaysIt_AndKeepsTheRest     // first missing: the index still means the same song
Play_TurnsShuffleOff_AndShuffle_TurnsItOn
ItEndsPlaying                                      // State == Playing
AFolderNamed_RockAndRoll_Hash1_IsPlayed            // "Rock & Roll #1 (100%) – Été" through the real route (Review Focus 4)
AFolderOutsideTheMusic_Is400
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement**; `Load` moves its file check above the input switch and is otherwise unchanged. **Step 4: Run, with all `Playlists*`, `Files*` and `FilePlayer*` tests; expect PASS. Step 5: Commit** `UI-40: play a folder or playlist from a song`.

### Task 11: Music — your own files

**Files:** Create `Components/Remote/RemoteMusic.razor`, `RemoteMyMusic.razor`, `RemoteList.razor`. Modify `RemotePage.razor`. Test `RemoteMyMusicTests.cs`.

**Interfaces — Produces** `RemoteMusic` (the two halves, last used kept under `radioRemote` key `music-half`) and `RemoteList<TItem>` (`Items`, `RowTemplate`, `OnMore`), built on `Virtualize`.

- [ ] **Step 1: Write the failing tests**

```csharp
OpensOnTheHalfUsedLast
PlaylistsFirst_ThenArtistFolders
FindAnArtist_FiltersTheLoadedNames_IgnoringCaseAndAccents   // "bjork" finds "Björk", with no request
TappingASong_PlaysItsAlbumFromThere               // play-folder with startPath; playlists use startIndex
PlayAndShuffle_SayWhatStarted_AndStayPut          // "Playing Gold."
QuickTaps_PlayOnce                                // Review Focus 5
AFolderWithSongsAndFolders_ShowsBoth
NoneFound_SaysSo
BackGoesUpOneFolder                               // the button and the phone's own Back
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement. Step 4: Run; expect PASS.** In a browser, scroll a list of 2,000 made-up folders smoothly. **Step 5: Commit** `UI-40: play your own music from the phone`.

### Task 12: Music — Spotify

**Files:** Create `Components/Remote/RemoteSpotify.razor`. Modify `SpotifySongRadio.cs`, `RemoteMusic.razor`. Test `RemoteSpotifyTests.cs`.

**Interfaces — Produces** `SpotifySongRadio.CanOpenSetup { get; set; } = true`; `RemoteLayout` sets it to `false`. Then the sign-in warning has no link and reads "Sign in to Spotify on the console first."

`RemoteSpotify` is new markup over `SpotifyApiService`, reusing `SpotifyRow`, `SpotifyArt`, `SpotifyLogo` and `SpotifyLink`; `SpotifyBrowser` is shaped for the panel and stays as it is.

- [ ] **Step 1: Write the failing tests**

```csharp
Home_HasSearch_SixTiles_AndRecentlyPlayed       // Playlists, Albums, Artists, Liked songs, Stations, Top songs
Typing_SearchesOnce_600msAfterTheLastKey        // SpotifyBrowser.SearchDelay, FakeTimeProvider
ScrollingToTheEnd_LoadsTheNextPage              // offset from NextOffset; none after null
AnAlbumsSong_PlaysInTheAlbum                    // ContextUri = album, Shuffle false
AnArtist_OpensTheirAlbums
AStation_StartsFromItsSong
TurnedOffOrSignedOut_SaysSo_WithNoLinkToSetup   // no href="/spotify" anywhere
TheLogoIsShown
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement. Step 4: Run, with `SongRadioTests` and `SpotifyBrowserTests` unchanged; expect PASS. Step 5: Commit** `UI-40: choose Spotify music from the phone`.

### Task 13: History

**Files:** Create `Components/Remote/RemoteHistory.razor`. Modify `RemotePage.razor`. Test `RemoteHistoryTests.cs`.

- [ ] **Step 1: Write the failing tests**

```csharp
ConsoleSongs_GroupedByDay_NewestFirst           // headings "Today", "Yesterday", then e.g. "Friday, December 25"
EachSong_HasTheSongRadioButton_ThatStartsAStation // the shared SongRadioButton
ARowWithNoSong_HasNoButton
MoreLoadsAsYouScroll
SpotifyHalf_ShowsSpotifysList_WithTheCurrentSongOnTop
SpotifyTurnedOff_ShowsNoButtonsAndNoSpotifyHalf
SpotifySignedOut_SaysSo_WithNoLinkToSetup
```

- [ ] **Step 2: Run; expect FAIL. Step 3: Implement.** The Spotify half reads the list only while showing, and refreshes every 30 seconds as `SpotifyHistory` does. `SongRadioChooser` must fit a 360 px screen: change its fixed 600 px dialog width to `min(600px, calc(100vw - 24px))`, which is the same on the console.
- [ ] **Step 4: Run; expect PASS. Step 5: Commit** `UI-40: history and song radio on the phone`.

### Task 14: Finish and hand over

- [ ] **Step 1: Documents.** Add "Phone remote" to `docs/README.md`, `docs/architecture.md` (page and the three API additions) and `docs/api.md`; correct "twelve real @page routes" in `Routes.razor`; add and close `UI-40` in `docs/BUILDER_QUEUE.md`, and set the next free number to `UI-41`.
- [ ] **Step 2: Full check** as Task 5 Step 1, on the final commit.
- [ ] **Step 3: Compare the console's own pages** (`/`, `/radio`, `/history`, `/spotify`, `/sleep`) at 1920 × 720 before and after. Expected difference: none.
- [ ] **Step 4: Pull request** to `main`, one fresh review, fix what it finds.
- [ ] **Step 5: With the owner's approval, deploy** and confirm both versions. Then on the real console and phone:
  - every item under the spec's *Goals*;
  - a knob turned on the console moves the phone, and the reverse;
  - WiFi off and on again;
  - the phone page left open 40 minutes: neither it nor the console dims or sleeps because of it;
  - a voicemail stops on a console reload while the phone page is open;
  - radio and Spotify through a Cast speaker. If Spotify over Cast fails, file it separately.
- [ ] **Step 6: Report** what was checked, by whom, and what was not.
