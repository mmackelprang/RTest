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

/// <summary>A Spotify station from a song in the console's own history, and Spotify's own list beside it.</summary>
public class SongRadioTests : TestContext
{
  private readonly RoutedApiHandler _api = new();
  private readonly List<Dictionary<string, object>> _choosers = [];

  public SongRadioTests()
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
    Finds(Song("a", "Faith", "George Michael"), Song("b", "Faith - Live", "George Michael"));
  }

  private static SpotifyStatusDto Ready => new()
  {
    Enabled = true, SignedIn = true, PlayerConnected = true, PlayerLoggedIn = true, DeviceName = "Radio Console"
  };

  private DialogService Dialogs => Services.GetRequiredService<DialogService>();
  private IList<NotificationMessage> Messages => Services.GetRequiredService<NotificationService>().Messages;
  private int Count(string path) => _api.Requests.Count(r => r.Path == path);
  private string? LastPlayed => _api.Requests.LastOrDefault(r => r.Path == "/api/spotify/play")?.Body;

  private static SpotifyItem Song(string id, string title, string artist) =>
    new() { Uri = $"spotify:track:{id}", Type = "track", Title = title, Subtitle = artist };

  private void Status(SpotifyStatusDto status) => _api.Get("/api/spotify/status", status);
  private void Finds(params SpotifyItem[] songs) => _api.Get("/api/spotify/search", new SpotifySearchResults(null, songs, [], [], []));

  /// <summary>Answers the chooser as a person would: with a song, or null to cancel.</summary>
  private void WhenAsked(Func<IReadOnlyList<SpotifyItem>, SpotifyItem?> choose) => Dialogs.OnOpen += (_, _, parameters, _) =>
  {
    _choosers.Add(parameters);
    var songs = (IReadOnlyList<SpotifyItem>)parameters[nameof(SongRadioChooser.Songs)];
    _ = Task.Run(() => Dialogs.Close(choose(songs)));
  };

  private IRenderedComponent<SongRadioButton> Button(string? title = "Faith", string? artist = "George Michael") =>
    RenderComponent<SongRadioButton>(p => p.Add(b => b.Title, title).Add(b => b.Artist, artist));

  [Fact]
  public void AClearMatch_StartsAtOnce_AsASongOnItsOwn_AndSaysWhatStarted()
  {
    Button().Find("button").Click();

    var message = WaitForMessage();
    LastPlayed.Should().Contain("spotify:track:a").And.Contain("\"list\":null");
    _choosers.Should().BeEmpty();
    message.Severity.Should().Be(NotificationSeverity.Success);
    message.Detail.Should().Be("Song radio from “Faith” by George Michael. Wrong song? Tap to choose another.");
  }

  [Fact]
  public void TappingTheMessage_OffersTheOtherResults_AndPlaysTheOneChosen()
  {
    Finds(Song("a", "Faith", "George Michael"), Song("a2", "Faith", "George Michael"), Song("b", "Faith - Live", "George Michael"));
    WhenAsked(songs => songs.Single());
    Button().Find("button").Click();

    WaitForMessage().Click!(Messages[0]);

    Eventually(() => Count("/api/spotify/play") == 2);
    LastPlayed.Should().Contain("spotify:track:b");
    Count("/api/spotify/search").Should().Be(1, "the results are still in memory");
  }

  [Fact]
  public void TappingAnOldMessage_WhileAnotherStationStarts_DoesNothing()
  {
    WhenAsked(songs => songs[0]);
    Button().Find("button").Click();
    var old = WaitForMessage();
    var release = _api.Hold(HttpMethod.Get, "/api/spotify/search");
    Button().Find("button").Click();
    Eventually(() => Count("/api/spotify/search") == 2);

    old.Click!(old);

    _choosers.Should().BeEmpty();
    release.SetResult();
    Eventually(() => Count("/api/spotify/play") == 2);
  }

  [Fact]
  public async Task WhetherItIsOffered_IsUnknown_WhenTheApiFails()
  {
    var radio = Services.GetRequiredService<SpotifySongRadio>();
    (await radio.IsOfferedAsync()).Should().BeTrue();
    _api.Route(HttpMethod.Get, "/api/spotify/status", HttpStatusCode.InternalServerError, null);
    (await radio.IsOfferedAsync()).Should().BeNull("the buttons on screen stay, and a search under way goes on");
  }

  [Fact]
  public void WithoutAClearMatch_ItAsks_AndPlaysNothingUntilAnswered()
  {
    Finds(Enumerable.Range(0, 8).Select(i => Song($"x{i}", "Faith", $"Someone {i}")).ToArray());
    var played = -1;
    WhenAsked(songs =>
    {
      played = Count("/api/spotify/play");
      songs.Should().HaveCount(5);
      return songs[1];
    });

    Button().Find("button").Click();

    WaitForMessage();
    played.Should().Be(0);
    LastPlayed.Should().Contain("spotify:track:x1");
  }

  [Fact]
  public void Cancelling_PlaysNothing_AndFreesTheButtons()
  {
    Finds(Song("x", "Faith", "Someone Else"));
    WhenAsked(_ => null);
    var button = Button();

    button.Find("button").Click();

    button.WaitForAssertion(() => _choosers.Should().HaveCount(1));
    button.WaitForAssertion(() => button.Find("button").HasAttribute("aria-disabled").Should().BeFalse());
    Count("/api/spotify/play").Should().Be(0);
    Messages.Should().BeEmpty();
  }

  [Fact]
  public void NothingFound_SaysSo()
  {
    Finds();
    Button().Find("button").Click();
    WaitForMessage().Detail.Should().Be("Couldn't find “Faith” by George Michael on Spotify.");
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

    Button().Find("button").Click();

    var message = WaitForMessage();
    message.Severity.Should().Be(NotificationSeverity.Warning);
    message.Detail.Should().Be(text);
    (message.Click is not null).Should().Be(problem == "signin");
    Count("/api/spotify/search").Should().Be(0);
  }

  [Fact]
  public void WhileOneStarts_EveryButtonIgnoresTaps()
  {
    var release = _api.Hold(HttpMethod.Get, "/api/spotify/search");
    var first = Button();
    var second = Button("Shattered", "The Rolling Stones");

    first.Find("button").Click();
    second.WaitForAssertion(() => second.Find("button").GetAttribute("aria-disabled").Should().Be("true"));
    first.Find("button").GetAttribute("aria-busy").Should().Be("true");
    second.Find("button").HasAttribute("aria-busy").Should().BeFalse();
    second.Find("button").Click();
    first.Find("button").Click();
    release.SetResult();

    WaitForMessage();
    Count("/api/spotify/search").Should().Be(1);
    Count("/api/spotify/play").Should().Be(1);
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
    var cut = Button("101.5 MHz", "Radio");
    cut.FindAll("button").Should().BeEmpty();
    cut.FindAll(".sp-icon-slot").Should().HaveCount(1);
  }

  [Theory]
  [InlineData(true, "208px")]
  [InlineData(false, "108px")]
  public void TheHistoryPage_OffersIt_AndMakesRoomForIt(bool spotifyOn, string width)
  {
    HttpClient Client() => new(_api, disposeHandler: false) { BaseAddress = new Uri(HermeticTestRig.ApiBaseUrl) };
    Services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
    Services.AddSingleton(_ => new PlayHistoryApiService(Client(), NullLogger<PlayHistoryApiService>.Instance));
    Services.AddSingleton(_ => new ConfigurationApiService(Client(), NullLogger<ConfigurationApiService>.Instance));
    Status(Ready with { Enabled = spotifyOn });
    _api.Get("/api/playhistory", new
    {
      items = new[] { new { id = "1", playedAt = DateTime.UtcNow, source = "Radio", wasIdentified = true, track = new { title = "Faith", artist = "George Michael" } } },
      totalCount = 1
    });

    var cut = RenderComponent<Radio.Web.Components.Pages.PlayHistoryPage>();

    cut.WaitForElement("[aria-label='Delete Faith from history']");
    cut.FindAll(".sp-song-radio").Should().HaveCount(spotifyOn ? 1 : 0);
    cut.FindAll(".sp-song-album").Should().HaveCount(spotifyOn ? 1 : 0);
    cut.Markup.Should().Contain($"width:{width}");

    var switches = cut.FindAll(".sp-history-switch button");
    switches.Should().HaveCount(spotifyOn ? 2 : 0);
    if (spotifyOn)
    {
      _api.Get("/api/spotify/library/History", new SpotifyItemPage([Song("a", "Shattered", "The Rolling Stones")], 1, null));
      switches[0].Click();
      cut.WaitForElement(".sp-row").TextContent.Should().Contain("Shattered");
      cut.Markup.Should().NotContain("Clear All", "it would seem to clear Spotify's list").And.NotContain("Filter by Date");
      cut.FindAll(".sp-history-switch button")[1].Click();
      cut.WaitForElement("[aria-label='Delete Faith from history']");
    }
  }

  [Fact]
  public async Task TheChooser_ShowsWhy_TheSongs_AndTheLogo_AndClosesWithTheOneTapped()
  {
    var songs = new[] { Song("a", "Faith", "Someone"), Song("b", "Faith", "Another") };
    var answer = Dialogs.OpenAsync<SongRadioChooser>("Which?");
    var cut = RenderComponent<SongRadioChooser>(p => p.Add(c => c.Why, "No exact match.").Add(c => c.Songs, songs));

    cut.Markup.Should().Contain("No exact match.");
    cut.FindAll(".sp-logo").Should().HaveCount(1);
    cut.FindAll(".sp-row-main")[1].Click();

    ((object?)await answer.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(songs[1]);
  }

  [Fact]
  public void SpotifysOwnList_ShowsEveryPlay_WithItsTime_AndPlaysTheSongTapped()
  {
    var at = DateTimeOffset.Now.AddDays(-3);
    var song = Song("a", "Faith", "George Michael");
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([song with { PlayedAt = at }, song with { PlayedAt = at.AddHours(-1) }], 2, null));

    var cut = RenderComponent<SpotifyHistory>();

    cut.WaitForAssertion(() => cut.FindAll(".sp-row").Should().HaveCount(2));
    cut.Find(".sp-row-sub").TextContent.Should().Contain(Radio.Web.Formatting.Timestamps.FormatRelative(at.LocalDateTime));
    cut.FindAll(".sp-logo").Should().HaveCount(1);
    cut.Find(".sp-row-main").Click();
    Eventually(() => LastPlayed is not null);
    LastPlayed.Should().Contain("spotify:track:a");
    _api.Requests.Should().OnlyContain(r => r.Path.StartsWith("/api/spotify/"));
  }

  private void Player(SpotifyItem track, string status = "Playing") => _api.Route(HttpMethod.Get, "/api/spotify/player", HttpStatusCode.OK,
    System.Text.Json.JsonSerializer.Serialize(new { isConnected = true, isLoggedIn = true, status, track }));

  [Fact]
  public async Task SpotifysOwnList_StartsWithTheSongInThePlayer_AndIsReadAgainWhenItChanges()
  {
    SpotifyItem first = Song("a", "Faith", "George Michael"), second = Song("b", "Shattered", "The Rolling Stones");
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([], 0, null));
    Player(first);
    var hub = Services.GetRequiredService<AudioStateHubService>();
    var cut = RenderComponent<SpotifyHistory>();
    cut.WaitForAssertion(() => cut.FindAll(".sp-row").Should().HaveCount(1));
    cut.Find(".sp-row").TextContent.Should().Contain("Faith").And.Contain("Playing now");
    cut.Find(".sp-history-note").TextContent.Should().Contain("once it has played to the end");

    // Spotify lists a song when it ends, which is when the next one starts.
    Player(second);
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([first with { PlayedAt = DateTimeOffset.Now }], 1, null));
    await cut.InvokeAsync(() => HubEventFire.FireAsync<NowPlayingDto?>(hub, "NowPlayingChanged", null));

    cut.WaitForAssertion(() => cut.FindAll(".sp-row-title").Select(t => t.TextContent).Should().Equal("Shattered", "Faith"));

    var reads = Count("/api/spotify/library/History");
    Player(second, "Paused");
    await cut.InvokeAsync(() => HubEventFire.FireAsync(hub, "PlaybackStateChanged"));
    cut.WaitForAssertion(() => cut.Find(".sp-row").TextContent.Should().Contain("Paused"));
    Count("/api/spotify/library/History").Should().Be(reads, "the same song is still in the player");
  }

  [Fact]
  public async Task ASlowAnswerFromSpotify_HoldsUpNeitherTheHub_NorTheSongInThePlayer()
  {
    SpotifyItem first = Song("a", "Faith", "George Michael"), second = Song("b", "Shattered", "The Rolling Stones");
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([], 0, null));
    Player(first);
    var hub = Services.GetRequiredService<AudioStateHubService>();
    var cut = RenderComponent<SpotifyHistory>();
    cut.WaitForAssertion(() => cut.FindAll(".sp-row").Should().HaveCount(1));

    var release = _api.Hold(HttpMethod.Get, "/api/spotify/library/History");
    var reads = Count("/api/spotify/library/History");
    Player(second);
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([first], 1, null));
    try
    {
      // The hub awaits its subscribers in turn, so a handler that waited here would delay every other page's events.
      await HubEventFire.FireAsync<NowPlayingDto?>(hub, "NowPlayingChanged", null).WaitAsync(TimeSpan.FromSeconds(5));

      Eventually(() => Count("/api/spotify/library/History") == reads + 1);
      cut.FindAll(".sp-row-title").Select(t => t.TextContent).Should().Equal("Shattered");
      cut.Find("[aria-label='Song radio from Shattered']").Click();
      Eventually(() => LastPlayed is not null);
      LastPlayed.Should().Contain("spotify:track:b");
    }
    finally
    {
      release.SetResult();
    }

    cut.WaitForAssertion(() => cut.FindAll(".sp-row-title").Select(t => t.TextContent).Should().Equal("Shattered", "Faith"));
  }

  [Fact]
  public void SpotifysOwnList_SaysWhyItIsEmpty()
  {
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([], 0, null));
    RenderComponent<SpotifyHistory>().WaitForElement(".sp-empty").TextContent.Should().Contain("nothing played lately");

    _api.Route(HttpMethod.Get, "/api/spotify/library/History", HttpStatusCode.Conflict, """{"error":"Sign in to Spotify first.","signInNeeded":true}""");
    RenderComponent<SpotifyHistory>().WaitForElement(".sp-empty a").GetAttribute("href").Should().Be("/spotify");

    _api.Route(HttpMethod.Get, "/api/spotify/library/History", HttpStatusCode.Conflict, """{"error":"Slow down.","signInNeeded":false}""");
    var failed = RenderComponent<SpotifyHistory>();
    failed.WaitForElement(".sp-empty button");
    _api.Get("/api/spotify/library/History", new SpotifyItemPage([Song("a", "Faith", "George Michael")], 1, null));
    failed.Find(".sp-empty button").Click();
    failed.WaitForElement(".sp-row");
  }

  private NotificationMessage WaitForMessage()
  {
    Eventually(() => Messages.Count > 0);
    return Messages[^1];
  }

  private static void Eventually(Func<bool> condition) =>
    SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)).Should().BeTrue();
}
