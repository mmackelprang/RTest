using System.Net;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Radio.Core.Interfaces;
using Radio.Core.Models.Audio;
using Radio.Web.Components.Shared.Spotify;
using Radio.Web.Models;
using Radio.Web.Services;
using Radio.Web.Services.ApiClients;
using Radio.Web.Services.Hub;
using Radio.Web.Tests.TestHelpers;
using Radzen;

namespace Radio.Web.Tests.Components.Shared;

/// <summary>The album a song is on, played on Spotify from a song the console names (UI-42).</summary>
public class SongAlbumTests : TestContext
{
  private readonly RoutedApiHandler _api = new();
  private readonly List<Dictionary<string, object>> _choosers = [];

  public SongAlbumTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddRadzenComponents();
    Services.AddSingleton(_ => new SpotifyApiService(
      new HttpClient(_api, disposeHandler: false) { BaseAddress = new Uri(HermeticTestRig.ApiBaseUrl) },
      NullLogger<SpotifyApiService>.Instance));
    Services.AddScoped<SpotifySongRadio>();
    Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
      new Dictionary<string, string?> { ["ApiBaseUrl"] = HermeticTestRig.ApiBaseUrl }).Build());
    Services.AddSingleton(sp => new AudioStateHubService(
      NullLogger<AudioStateHubService>.Instance, sp.GetRequiredService<IConfiguration>(), transport: new OfflineHubTransport()));
    _api.Get("/api/spotify/player", SpotifyPlayerState.Disconnected);
    _api.Post("/api/spotify/play", HttpStatusCode.NoContent);
    Status(Ready);
    Finds(Song("Faith", "Faith", "a"));
  }

  private static SpotifyStatusDto Ready => new()
  {
    Enabled = true, SignedIn = true, PlayerConnected = true, PlayerLoggedIn = true, DeviceName = "Radio Console"
  };

  private DialogService Dialogs => Services.GetRequiredService<DialogService>();
  private IList<NotificationMessage> Messages => Services.GetRequiredService<NotificationService>().Messages;
  private int Count(string path) => _api.Requests.Count(r => r.Path == path);
  private string? LastPlayed => _api.Requests.LastOrDefault(r => r.Path == "/api/spotify/play")?.Body;

  private static SpotifyItem Song(string title, string? album, string? albumId, string? type = "album", int? tracks = 10) => new()
  {
    Uri = $"spotify:track:{title}-{albumId}",
    Type = "track",
    Title = title,
    Subtitle = "George Michael",
    Album = album,
    AlbumUri = albumId is null ? null : $"spotify:album:{albumId}",
    AlbumType = type,
    AlbumTrackCount = tracks
  };

  private void Status(SpotifyStatusDto status) => _api.Get("/api/spotify/status", status);
  private void Finds(params SpotifyItem[] songs) => _api.Get("/api/spotify/search", new SpotifySearchResults(null, songs, [], [], []));

  private void Player(SpotifyItem track) => _api.Route(HttpMethod.Get, "/api/spotify/player", HttpStatusCode.OK,
    System.Text.Json.JsonSerializer.Serialize(new { isConnected = true, isLoggedIn = true, status = "Playing", track }));

  /// <summary>Answers the chooser as a person would: with an album, or null to cancel.</summary>
  private void WhenAsked(Func<IReadOnlyList<SpotifyItem>, SpotifyItem?> choose) => Dialogs.OnOpen += (_, _, parameters, _) =>
  {
    _choosers.Add(parameters);
    var albums = (IReadOnlyList<SpotifyItem>)parameters[nameof(SongRadioChooser.Songs)];
    _ = Task.Run(() => Dialogs.Close(choose(albums)));
  };

  private IRenderedComponent<SongAlbumButton> Button(string? album = null, bool inPlayer = false, string? title = "Faith", string? artist = "George Michael") =>
    RenderComponent<SongAlbumButton>(p => p.Add(b => b.Title, title).Add(b => b.Artist, artist).Add(b => b.Album, album).Add(b => b.IsInPlayer, inPlayer));

  [Fact]
  public void AClearAlbum_StartsAtOnce_FromItsFirstSongAndInOrder_AndSaysWhichAlbum()
  {
    Button().Find("button").Click();

    var message = WaitForMessage();
    LastPlayed.Should().Contain("\"uri\":\"spotify:album:a\"").And.Contain("\"shuffle\":false")
      .And.Contain("\"contextUri\":null", "an album on its own starts at its first song").And.Contain("\"offset\":0");
    _choosers.Should().BeEmpty();
    message.Severity.Should().Be(NotificationSeverity.Success);
    message.Detail.Should().Be("Playing the album “Faith” from the start.");
    message.Click.Should().BeNull("there is no other album to choose");
    Count("/api/spotify/search").Should().Be(1);
    Count("/api/spotify/player").Should().Be(0, "only a song that may be in the player asks it");
  }

  [Fact]
  public void TheButton_SaysItPlaysOnSpotify()
  {
    var button = Button().Find("button");
    button.GetAttribute("aria-label").Should().Be("Play the album with Faith by George Michael on Spotify");
    button.GetAttribute("title").Should().Contain("on Spotify");
  }

  [Fact]
  public void OnMoreThanOneAlbum_ItAsks_AndPlaysNothingUntilAnswered()
  {
    Finds(Song("Faith", "Faith", "a"), Song("Faith", "Ladies & Gentlemen", "b"), Song("Faith", "Now 10", "now", "compilation", 40));
    var played = -1;
    WhenAsked(albums =>
    {
      played = Count("/api/spotify/play");
      albums.Select(a => a.Uri).Should().Equal("spotify:album:a", "spotify:album:b", "spotify:album:now");
      return albums[1];
    });

    Button().Find("button").Click();

    WaitForMessage().Detail.Should().Be("Playing the album “Ladies & Gentlemen” from the start. Wrong album? Tap to choose another.");
    played.Should().Be(0);
    LastPlayed.Should().Contain("spotify:album:b");
    _choosers.Single()[nameof(SongRadioChooser.Why)].Should().Be("“Faith” by George Michael is on more than one.");
    _choosers.Single()[nameof(SongRadioChooser.AreAlbums)].Should().Be(true);
  }

  [Fact]
  public void TheConsolesNameForTheAlbum_Decides_AndTheMessageStillOffersTheOthers()
  {
    Finds(Song("Faith", "Faith", "a"), Song("Faith", "Ladies & Gentlemen", "b"));
    WhenAsked(albums => albums.Single());

    Button(album: "Ladies and Gentlemen").Find("button").Click();

    var message = WaitForMessage();
    LastPlayed.Should().Contain("spotify:album:b");
    _choosers.Should().BeEmpty();

    message.Click!(message);

    Eventually(() => Count("/api/spotify/play") == 2);
    LastPlayed.Should().Contain("spotify:album:a");
    Count("/api/spotify/search").Should().Be(1, "the results are still in memory");
  }

  [Fact]
  public void WithoutTheSong_ItAsks_AmongTheAlbumsOfSongsLikeIt()
  {
    Finds(Song("Faith - Live", "Live in London", "live"));
    WhenAsked(_ => null);
    var button = Button();

    button.Find("button").Click();

    button.WaitForAssertion(() => _choosers.Should().HaveCount(1));
    _choosers[0][nameof(SongRadioChooser.Why)].Should().Be("No exact match for “Faith” by George Michael. These have songs like it.");
    button.WaitForAssertion(() => button.Find("button").HasAttribute("aria-disabled").Should().BeFalse());
    Count("/api/spotify/play").Should().Be(0);
    Messages.Should().BeEmpty();
  }

  [Fact]
  public void ASingleOfOneSong_Plays_AndSaysThatIsAllThereIs()
  {
    Finds(Song("Faith", "Faith", "single", "single", 1));
    Button().Find("button").Click();

    WaitForMessage().Detail.Should().Be("“Faith” is a single with one song on Spotify. Playing it.");
    LastPlayed.Should().Contain("spotify:album:single");
  }

  [Fact]
  public void WhenSpotifyRefusesTheStart_OrTheSearch_TheReasonIsSaid_AndTheButtonsAreFree()
  {
    _api.Route(HttpMethod.Post, "/api/spotify/play", HttpStatusCode.Conflict, """{"error":"Slow down.","signInNeeded":false}""");
    var button = Button();
    button.Find("button").Click();
    var refused = WaitForMessage();
    (refused.Severity, refused.Detail).Should().Be((NotificationSeverity.Warning, "Slow down."));
    button.WaitForAssertion(() => button.Find("button").HasAttribute("aria-disabled").Should().BeFalse());

    _api.Route(HttpMethod.Get, "/api/spotify/search", HttpStatusCode.Conflict, """{"error":"No search today.","signInNeeded":false}""");
    button.Find("button").Click();
    Eventually(() => Messages.Count == 2);
    Messages[1].Detail.Should().Be("No search today.");
    Count("/api/spotify/play").Should().Be(1);
  }

  [Fact]
  public void NoAlbumFound_SaysSo()
  {
    Finds(Song("Faith", null, null));
    Button().Find("button").Click();

    var message = WaitForMessage();
    message.Severity.Should().Be(NotificationSeverity.Warning);
    message.Detail.Should().Be("Couldn't find an album with “Faith” by George Michael on Spotify.");
    Count("/api/spotify/play").Should().Be(0);
  }

  [Fact]
  public void TheSongInTheSpotifyPlayer_SaysItsAlbumItself_SoNothingIsSearched()
  {
    Player(Song("Faith", "Faith", "playing"));
    Button(inPlayer: true).Find("button").Click();

    WaitForMessage().Detail.Should().Be("Playing the album “Faith” from the start.");
    LastPlayed.Should().Contain("spotify:album:playing");
    Count("/api/spotify/search").Should().Be(0);
  }

  [Theory]
  [InlineData("Another Song", "other")]
  [InlineData("Faith", null)]
  public void WhenThePlayerHasAnotherSong_OrDoesNotSayTheAlbum_ItSearches(string playing, string? albumId)
  {
    Player(Song(playing, albumId is null ? null : "Other", albumId));
    Button(inPlayer: true).Find("button").Click();

    WaitForMessage();
    LastPlayed.Should().Contain("spotify:album:a");
    Count("/api/spotify/search").Should().Be(1);
  }

  [Fact]
  public void ASongOfSpotifysOwn_IsPlayedFromItsAlbum_WithoutASearch_AndWithoutOneWhenItSaysNoAlbum()
  {
    var track = Song("Faith", "Faith", "own");
    RenderComponent<SongAlbumButton>(p => p.Add(b => b.Track, track)).Find("button").Click();
    WaitForMessage();
    LastPlayed.Should().Contain("spotify:album:own");
    Count("/api/spotify/search").Should().Be(0);

    RenderComponent<SongAlbumButton>(p => p.Add(b => b.Track, track with { AlbumUri = null })).Find("button").Click();
    Eventually(() => Count("/api/spotify/play") == 2);
    LastPlayed.Should().Contain("spotify:album:a");
    Count("/api/spotify/search").Should().Be(1);
  }

  [Theory]
  [InlineData("off", "Spotify is turned off.")]
  [InlineData("signin", "Sign in to Spotify first. Tap to set up.")]
  [InlineData("player", "The Spotify player isn't running.")]
  [InlineData("link", "Open Spotify on a phone or computer and choose “Radio Console” from the device list first.")]
  public void AProblemKnownBeforehand_IsSaid_WithoutSpendingASearch(string problem, string text)
  {
    Status(problem switch
    {
      "off" => Ready with { Enabled = false },
      "signin" => Ready with { SignedIn = false },
      "player" => Ready with { PlayerConnected = false },
      _ => Ready with { PlayerLoggedIn = false }
    });

    Button(inPlayer: true).Find("button").Click();

    var message = WaitForMessage();
    message.Severity.Should().Be(NotificationSeverity.Warning);
    message.Detail.Should().Be(text);
    Count("/api/spotify/search").Should().Be(0);
    Count("/api/spotify/player").Should().Be(0);
  }

  [Fact]
  public void WhileAnAlbumStarts_SongRadioIgnoresTaps_AndTheOtherWayRound()
  {
    var release = _api.Hold(HttpMethod.Get, "/api/spotify/search");
    var album = Button();
    var radio = RenderComponent<SongRadioButton>(p => p.Add(b => b.Title, "Faith").Add(b => b.Artist, "George Michael"));

    album.Find("button").Click();
    radio.WaitForAssertion(() => radio.Find("button").GetAttribute("aria-disabled").Should().Be("true"));
    album.Find("button").GetAttribute("aria-busy").Should().Be("true");
    radio.Find("button").Click();
    release.SetResult();

    WaitForMessage();
    Count("/api/spotify/search").Should().Be(1);
    Count("/api/spotify/play").Should().Be(1);
    LastPlayed.Should().Contain("spotify:album:a");
  }

  [Fact]
  public void LeavingDuringTheSearch_DropsIt()
  {
    var release = _api.Hold(HttpMethod.Get, "/api/spotify/search");
    var radio = Services.GetRequiredService<SpotifySongRadio>();
    Button().Find("button").Click();
    Eventually(() => Count("/api/spotify/search") == 1);

    DisposeComponents();
    release.SetResult();

    Eventually(() => radio.Starting is null);
    Count("/api/spotify/play").Should().Be(0);
  }

  [Fact]
  public void ARowThatNamesNoSong_KeepsTheSpace_WithoutAButton()
  {
    var cut = Button(title: "101.5 MHz", artist: "Radio");
    cut.FindAll("button").Should().BeEmpty();
    cut.FindAll(".sp-icon-slot").Should().HaveCount(1);
  }

  [Fact]
  public void TheChooser_TellsAlbumsApart_ByKindAndLength()
  {
    var albums = new[]
    {
      new SpotifyItem { Uri = "spotify:album:a", Type = "album", Title = "Faith", Subtitle = "George Michael", AlbumType = "album", TrackCount = 10 },
      new SpotifyItem { Uri = "spotify:album:n", Type = "album", Title = "Now 10", Subtitle = "George Michael", AlbumType = "compilation", TrackCount = 40 }
    };
    var cut = RenderComponent<SongRadioChooser>(p => p.Add(c => c.Why, "Which?").Add(c => c.Songs, albums).Add(c => c.AreAlbums, true));

    cut.FindAll(".sp-row-sub").Select(s => string.Join(' ', s.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
      .Should().Equal("Album · George Michael · 10 songs", "Album · George Michael · Compilation · 40 songs");
  }

  [Fact]
  public void SpotifysOwnList_OffersTheAlbumOfEachSong_AndOfTheOneInThePlayer()
  {
    var listed = Song("Shattered", "Some Girls", "girls") with { Subtitle = "The Rolling Stones" };
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([listed with { PlayedAt = DateTimeOffset.Now }], 1, null));
    Player(Song("Faith", "Faith", "playing"));

    var cut = RenderComponent<SpotifyHistory>();

    cut.WaitForAssertion(() => cut.FindAll(".sp-song-album").Should().HaveCount(2));
    cut.Find("[aria-label='Play the album with Shattered by The Rolling Stones on Spotify']").Click();
    WaitForMessage().Detail.Should().Be("Playing the album “Some Girls” from the start.");
    LastPlayed.Should().Contain("spotify:album:girls");
    Count("/api/spotify/search").Should().Be(0);
  }

  [Fact]
  public void UpNext_OffersTheAlbumOfTheSongInThePlayer()
  {
    Player(Song("Faith", "Faith", "playing"));
    _api.Get("/api/spotify/stations", Array.Empty<SpotifyItem>());

    var cut = RenderComponent<SpotifyUpNext>();

    cut.WaitForAssertion(() => cut.FindAll(".queue-action > span").Select(b => b.TextContent.Trim()).Should().Equal("Song radio", "Album", "Save station"));
    cut.FindAll(".queue-action")[1].Click();
    WaitForMessage().Detail.Should().Be("Playing the album “Faith” from the start.");
    LastPlayed.Should().Contain("spotify:album:playing");
  }

  [Theory]
  [InlineData("Vinyl", "Faith", "George Michael", true, 2)]
  [InlineData("Radio", "SDR Radio", "RTL-SDR", true, 0)]
  [InlineData("Vinyl", "Vinyl", "--", true, 0)]
  [InlineData("Vinyl", "Faith", "George Michael", false, 0)]
  public void NowPlaying_OffersSongRadioAndAlbum_OnlyForARealSong_AndOnlyWhileSpotifyIsOn(
    string source, string title, string artist, bool spotifyOn, int buttons)
  {
    Status(Ready with { Enabled = spotifyOn });

    var cut = RenderComponent<NowPlayingSongActions>(p => p
      .Add(a => a.Title, title).Add(a => a.Artist, artist).Add(a => a.Album, "Faith").Add(a => a.SourceType, source));

    cut.WaitForAssertion(() => cut.FindAll("button").Should().HaveCount(buttons));
    if (buttons > 0)
    {
      cut.FindAll(".sp-icon-label").Select(l => l.TextContent).Should().Equal("Radio", "Album");
      cut.Find(".np-song-actions").GetAttribute("aria-label").Should().Contain("Spotify");
    }
    else
    {
      // Whether Spotify is on is asked only for a song that could have buttons.
      Eventually(() => Count("/api/spotify/status") == (spotifyOn ? 0 : 1));
      cut.FindAll("button").Should().BeEmpty();
    }
  }

  [Fact]
  public void NowPlaying_OnTheRadio_DoesNotTrustTheAlbumName_AndOnSpotify_AsksThePlayer()
  {
    Finds(Song("Faith", "Faith", "a"), Song("Faith", "FM", "fm"));
    WhenAsked(_ => null);
    var radio = RenderComponent<NowPlayingSongActions>(p => p
      .Add(a => a.Title, "Faith").Add(a => a.Artist, "George Michael").Add(a => a.Album, "FM").Add(a => a.SourceType, "Radio"));
    radio.WaitForElement(".sp-song-album").Click();
    radio.WaitForAssertion(() => _choosers.Should().HaveCount(1, "the band is not the album's name, so it decides nothing"));
    Count("/api/spotify/player").Should().Be(0);

    Player(Song("Faith", "Faith", "playing"));
    var spotify = RenderComponent<NowPlayingSongActions>(p => p
      .Add(a => a.Title, "Faith").Add(a => a.Artist, "George Michael").Add(a => a.Album, "Faith").Add(a => a.SourceType, "Spotify"));
    spotify.WaitForElement(".sp-song-album").Click();
    WaitForMessage();
    LastPlayed.Should().Contain("spotify:album:playing");
  }

  private NotificationMessage WaitForMessage()
  {
    Eventually(() => Messages.Count > 0);
    return Messages[^1];
  }

  private static void Eventually(Func<bool> condition) =>
    SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)).Should().BeTrue();
}
