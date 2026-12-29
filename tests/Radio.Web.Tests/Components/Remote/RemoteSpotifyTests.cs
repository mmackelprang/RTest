using System.Net;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using Radio.Core.Interfaces;
using Radio.Core.Models.Audio;
using Radio.Web.Components.Pages;
using Radio.Web.Components.Shared.Spotify;
using Radio.Web.Models;
using Radio.Web.Tests.Services.Remote;
using Radio.Web.Tests.TestHelpers;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>UI-40: choosing Spotify music on the phone, through the whole page.</summary>
public class RemoteSpotifyTests : TestContext
{
  private readonly RemoteConsoleRig _rig = new();

  public RemoteSpotifyTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    _rig.AddTo(Services);
    _rig.SpotifyStatus();
    _rig.Api.Post("/api/spotify/play", HttpStatusCode.NoContent);
    List(SpotifyList.Recent, null, Song("r", "Faith"));
  }

  [Fact]
  public void Home_HasSearch_SixTiles_AndRecentlyPlayed()
  {
    var page = Spotify();

    page.WaitForAssertion(() => Rows(page).Should().Equal("Faith"));
    page.FindAll("input[type=search]").Should().ContainSingle();
    page.FindAll(".rm-tiles button > span").Select(t => t.TextContent).Should()
      .Equal("Playlists", "Albums", "Artists", "Liked songs", "Stations", "Top songs");
  }

  [Fact]
  public void Typing_SearchesOnce_600msAfterTheLastKey()
  {
    _rig.Api.Get("/api/spotify/search", new SpotifySearchResults(null, [Song("a", "Gold")], [], [], []));
    var page = Spotify();
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());

    page.Find("input[type=search]").Input("gol");
    _rig.Time.Advance(SpotifyBrowser.SearchDelay - TimeSpan.FromMilliseconds(1));
    page.Find("input[type=search]").Input("gold");
    _rig.Time.Advance(SpotifyBrowser.SearchDelay - TimeSpan.FromMilliseconds(1));
    _rig.Count(HttpMethod.Get, "/api/spotify/search").Should().Be(0);
    _rig.Time.Advance(TimeSpan.FromMilliseconds(1));

    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold"));
    _rig.Api.Requests.Where(r => r.Path == "/api/spotify/search").Should().ContainSingle().Which.Query.Should().Be("?q=gold");
  }

  [Fact]
  public void ClearingTheSearch_BringsTheTilesBack()
  {
    _rig.Api.Get("/api/spotify/search", new SpotifySearchResults(null, [], [], [], []));
    var page = Spotify();
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());
    page.Find("input[type=search]").Input("zzz");
    _rig.Time.Advance(SpotifyBrowser.SearchDelay);
    page.WaitForAssertion(() => page.Markup.Should().Contain("No results for “zzz”."));

    page.Find("input[type=search]").Input("");

    page.FindAll(".rm-tiles button").Should().HaveCount(6);
  }

  [Fact]
  public void ScrollingToTheEnd_LoadsTheNextPage()
  {
    var list = $"/api/spotify/library/{SpotifyList.Playlists}";
    List(SpotifyList.Playlists, 20, Item("playlist", "p1", "One"));
    _rig.Api.OnRequest(HttpMethod.Get, list, () =>
    {
      if (_rig.Count(HttpMethod.Get, list) > 1)
      {
        List(SpotifyList.Playlists, null, Item("playlist", "p2", "Two"));
      }
    });
    var second = _rig.Api.Hold(HttpMethod.Get, list);
    second.SetResult();
    var page = Spotify();

    Tile(page, "Playlists").Click();

    page.WaitForAssertion(() => Rows(page).Should().Contain("Two"));
    _rig.Api.Requests.Where(r => r.Path == list).Select(r => r.Query).Should().Equal("?offset=0", "?offset=20");
  }

  [Fact]
  public void AnAlbumsSong_PlaysInTheAlbum()
  {
    List(SpotifyList.Albums, null, Item("album", "al", "True"));
    Contents(Song("1", "Gold"), Song("2", "Lifeline"));
    var page = Spotify();
    Tile(page, "Albums").Click();
    page.WaitForAssertion(() => Rows(page).Should().Equal("True"));
    Row(page, "True").Click();
    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold", "Lifeline"));

    Row(page, "Lifeline").Click();

    page.WaitForAssertion(() => Said().Should().Equal("Playing Lifeline."));
    Played().Should().Be(new SpotifyPlayRequest("spotify:track:2", ContextUri: "spotify:album:al", Shuffle: false));
  }

  [Theory]
  [InlineData("Play", false)]
  [InlineData("Shuffle", true)]
  public void AnAlbum_CanBePlayedWhole(string button, bool shuffle)
  {
    List(SpotifyList.Albums, null, Item("album", "al", "True"));
    Contents(Song("1", "Gold"));
    var page = Spotify();
    Tile(page, "Albums").Click();
    page.WaitForAssertion(() => Rows(page).Should().Equal("True"));
    Row(page, "True").Click();
    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold"));

    Start(page, button).Click();

    page.WaitForAssertion(() => Said().Should().ContainSingle());
    Played().Should().Be(new SpotifyPlayRequest("spotify:album:al", Shuffle: shuffle));
  }

  [Fact]
  public void ALikedSong_CarriesOnThroughTheLikedSongs()
  {
    List(SpotifyList.LikedSongs, null, Song("1", "Gold"), Song("2", "Faith"));
    var page = Spotify();
    Tile(page, "Liked songs").Click();
    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold", "Faith"));

    Row(page, "Faith").Click();

    page.WaitForAssertion(() => Said().Should().Equal("Playing Faith."));
    Played().Should().Be(new SpotifyPlayRequest("spotify:track:2", List: "LikedSongs", Offset: 1, Shuffle: false));
  }

  /// <summary>Only the newest 50 are played, so the button may not promise all of them. The console says the same.</summary>
  [Fact]
  public void LikedSongs_ShuffleSaysItIsOnlyTheLatest()
  {
    List(SpotifyList.LikedSongs, null, Song("1", "Gold"));
    var page = Spotify();
    Tile(page, "Liked songs").Click();
    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold"));

    Start(page, "Shuffle latest").Click();

    page.WaitForAssertion(() => Said().Should().ContainSingle());
    Played().Should().Be(new SpotifyPlayRequest("spotify:track:1", List: "LikedSongs", Shuffle: true));
  }

  [Fact]
  public async Task PlayAndShuffle_AreOff_WhileTheConsoleSleeps()
  {
    List(SpotifyList.LikedSongs, null, Song("1", "Gold"));
    var page = Spotify();
    Tile(page, "Liked songs").Click();
    page.WaitForAssertion(() => Start(page, "Play").HasAttribute("disabled").Should().BeFalse());

    await HubEventFire.FireAsync(_rig.Hub, "SleepStateChanged", true);

    page.WaitForAssertion(() => Start(page, "Play").HasAttribute("disabled").Should().BeTrue());
  }

  [Fact]
  public void AnArtist_OpensTheirAlbums()
  {
    List(SpotifyList.Artists, null, Item("artist", "ar", "Spandau Ballet"));
    Contents(Item("album", "al", "True"));
    var page = Spotify();
    Tile(page, "Artists").Click();
    page.WaitForAssertion(() => Rows(page).Should().Equal("Spandau Ballet"));

    Row(page, "Spandau Ballet").Click();

    page.WaitForAssertion(() => Rows(page).Should().Equal("True"));
    page.Find(".rm-level:not([hidden]) .rm-top h1").TextContent.Should().Be("Spandau Ballet");
    page.FindAll(".rm-level:not([hidden]) .rm-start button").Should().ContainSingle("an artist has no order to shuffle");
  }

  [Fact]
  public void AStation_StartsFromItsSong()
  {
    _rig.Api.Get("/api/spotify/stations", new[] { Song("s", "Faith") });
    var page = Spotify();
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());
    Tile(page, "Stations").Click();
    page.WaitForAssertion(() => page.Find(".rm-level:not([hidden]) .rm-top h1").TextContent.Should().Be("Stations"));
    page.WaitForAssertion(() => Rows(page).Should().Equal("Faith"));

    Row(page, "Faith").Click();

    page.WaitForAssertion(() => Said().Should().ContainSingle());
    Played().Should().Be(new SpotifyPlayRequest("spotify:track:s"));
  }

  [Theory]
  [InlineData(false, false, "Spotify is turned off on the console.")]
  [InlineData(true, false, "Sign in to Spotify on the console first.")]
  public void TurnedOffOrSignedOut_SaysSo_WithNoLinkToSetup(bool enabled, bool signedIn, string said)
  {
    _rig.SpotifyStatus(enabled, signedIn);

    var page = Spotify();

    page.WaitForAssertion(() => page.Markup.Should().Contain(said));
    page.Markup.Should().NotContain("href=\"/spotify\"");
    page.FindAll("input[type=search]").Should().BeEmpty();
  }

  [Fact]
  public void SignedOutWhileLooking_SaysSo_WithNoLinkToSetup()
  {
    _rig.Api.Route(HttpMethod.Get, $"/api/spotify/library/{SpotifyList.Albums}", HttpStatusCode.Conflict, "{\"error\":\"Sign in again.\",\"signInNeeded\":true}");
    var page = Spotify();

    Tile(page, "Albums").Click();

    page.WaitForAssertion(() => page.Markup.Should().Contain("Sign in to Spotify on the console first."));
    page.Markup.Should().NotContain("href=\"/spotify\"");
  }

  [Fact]
  public void TheLogoIsShown_OnTheStart_AndOnEveryListBelowIt()
  {
    List(SpotifyList.Albums, null, Item("album", "al", "True"));
    var page = Spotify();
    page.WaitForAssertion(() => page.FindAll(".rm-level:not([hidden]) img[alt=Spotify]").Should().ContainSingle());

    Tile(page, "Albums").Click();

    page.WaitForAssertion(() => page.FindAll(".rm-level:not([hidden]) img[alt=Spotify]").Should().ContainSingle());
  }

  [Fact]
  public void WhileTheConsoleSleeps_ATapSaysSo_AndPlaysNothing()
  {
    var page = Spotify();
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());
    _rig.Sleeping(true);
    page.InvokeAsync(_rig.Console.RefreshAsync);
    page.WaitForAssertion(() => _rig.Console.IsAsleep.Should().BeTrue());

    Row(page, "Faith").Click();

    page.WaitForAssertion(() => Said().Should().Equal("The console is asleep. Wake it on the Playing tab."));
    _rig.Count(HttpMethod.Post, "/api/spotify/play").Should().Be(0);
  }

  private static SpotifyItem Song(string id, string title) => Item("track", id, title);
  private static SpotifyItem Item(string type, string id, string title) => new() { Uri = $"spotify:{type}:{id}", Type = type, Title = title, Subtitle = "Someone" };

  private void List(SpotifyList list, int? next, params SpotifyItem[] items) =>
    _rig.Api.Get($"/api/spotify/library/{list}", new SpotifyItemPage(items, null, next));

  private void Contents(params SpotifyItem[] items) => _rig.Api.Get("/api/spotify/contents", new SpotifyItemPage(items, null, null));

  private SpotifyPlayRequest? Played() => JsonSerializer.Deserialize<SpotifyPlayRequest>(
    _rig.Api.Requests.Last(r => r.Path == "/api/spotify/play").Body!, JsonSerializerOptions.Web);

  private IEnumerable<string> Said() => _rig.Notifications.Messages.Select(m => m.Detail);

  private IRenderedComponent<RemotePage> Spotify()
  {
    var page = RenderComponent<RemotePage>();
    page.WaitForAssertion(() => _rig.Console.CanControl.Should().BeTrue());
    page.FindAll("nav.rm-tabs button")[1].Click();
    return page;
  }

  private static AngleSharp.Dom.IElement Tile(IRenderedFragment page, string name)
  {
    page.WaitForAssertion(() => page.FindAll(".rm-tiles button").Should().HaveCount(6));
    return page.FindAll(".rm-tiles button").Single(b => b.QuerySelector("span")!.TextContent == name);
  }

  private static AngleSharp.Dom.IElement Start(IRenderedFragment page, string name) =>
    page.FindAll(".rm-level:not([hidden]) .rm-start button").Single(b => b.TextContent.EndsWith(name));

  private static IEnumerable<string> Rows(IRenderedFragment page) =>
    page.FindAll(".rm-level:not([hidden]) .sp-row .sp-row-title").Select(r => r.TextContent);

  private static AngleSharp.Dom.IElement Row(IRenderedFragment page, string name) =>
    page.FindAll(".rm-level:not([hidden]) .sp-row").Single(r => r.QuerySelector(".sp-row-title")!.TextContent == name).QuerySelector("button")!;
}
