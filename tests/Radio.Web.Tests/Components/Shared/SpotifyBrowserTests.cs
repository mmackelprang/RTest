using System.Net;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Radio.Core.Models.Audio;
using Radio.Web.Components.Pages;
using Radio.Web.Components.Shared.Spotify;
using Radio.Web.Models;
using Radio.Web.Services.ApiClients;
using Radio.Web.Services.Hub;
using Radio.Web.Tests.TestHelpers;
using Radzen;

namespace Radio.Web.Tests.Components.Shared;

/// <summary>Spotify's Browse tab and settings page against a canned API.</summary>
public class SpotifyBrowserTests : TestContext
{
  private readonly RoutedApiHandler _api = new();

  public SpotifyBrowserTests()
  {
    Services.AddHermeticTestRig();
    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
      new Dictionary<string, string?> { ["ApiBaseUrl"] = HermeticTestRig.ApiBaseUrl }).Build());
    Services.AddRadzenComponents();
    Services.AddSingleton(_ => new SpotifyApiService(
      new HttpClient(_api, disposeHandler: false) { BaseAddress = new Uri(HermeticTestRig.ApiBaseUrl) },
      NullLogger<SpotifyApiService>.Instance));
    Services.AddSingleton(sp => new AudioStateHubService(
      NullLogger<AudioStateHubService>.Instance, sp.GetRequiredService<IConfiguration>(), transport: new OfflineHubTransport()));
    _api.Get("/api/spotify/player", SpotifyPlayerState.Disconnected);
    _api.Get("/api/spotify/stations", Array.Empty<SpotifyItem>());
    _api.Post("/api/spotify/play");
  }

  private static SpotifyItem Item(string type, string id, string title) =>
    new() { Uri = $"spotify:{type}:{id}", Type = type, Title = title };

  private void SignedIn() => _api.Get("/api/spotify/status", new SpotifyStatusDto { Enabled = true, SignedIn = true });

  private RoutedApiHandler.RecordedRequest Played(IRenderedComponent<SpotifyBrowser> page)
  {
    page.WaitForState(() => _api.Requests.Any(r => r.Path == "/api/spotify/play"));
    return _api.Requests.Last(r => r.Path == "/api/spotify/play");
  }

  [Fact]
  public void WithoutASignIn_BrowsePointsToSetUp_AndAsksNothingOfSpotify()
  {
    _api.Get("/api/spotify/status", new SpotifyStatusDto { Enabled = true });

    var page = RenderComponent<SpotifyBrowser>();

    page.WaitForElement(".sp-empty a").GetAttribute("href").Should().Be("/spotify");
    _api.Requests.Should().NotContain(r => r.Path.Contains("library"));
  }

  [Fact]
  public void SearchWithoutASignIn_KeepsThePrompt_AndShowsTheBoxOnceSignedIn()
  {
    _api.Get("/api/spotify/status", new SpotifyStatusDto { Enabled = true });
    var page = RenderComponent<SpotifyBrowser>();
    page.WaitForElement(".sp-empty a");

    void ChooseSearch() => page.FindAll(".centre-stats-chip").Single(b => b.TextContent == "Search").Click();
    ChooseSearch();
    page.WaitForAssertion(() => page.Find(".sp-empty a").GetAttribute("href").Should().Be("/spotify"));
    page.FindAll(".sp-search").Should().BeEmpty();

    SignedIn();
    ChooseSearch();
    page.WaitForElement(".sp-search input");
    page.FindAll(".sp-empty a").Should().BeEmpty();
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void TheSettingsPage_ShowsTheSteps(bool enabled)
  {
    _api.Get("/api/spotify/status", new SpotifyStatusDto { Enabled = enabled });
    RenderComponent<SpotifyPage>().WaitForElement(".sp-setup").TextContent.Should().Contain(enabled ? "Turn off" : "Turn on");
  }

  [Fact]
  public void APlaylistOpens_AndASongInItPlaysInThatPlaylist()
  {
    SignedIn();
    _api.Get("/api/spotify/library/Recent", new SpotifyItemPage([], null, null));
    _api.Get("/api/spotify/library/Playlists", new SpotifyItemPage([Item("playlist", "p1", "Sunday")], 1, null));
    _api.Get("/api/spotify/contents", new SpotifyItemPage([Item("track", "a", "One"), Item("track", "b", "Two")], 2, null));
    var page = RenderComponent<SpotifyBrowser>();

    page.WaitForElement(".sp-row-main").Click();
    page.WaitForState(() => page.FindAll(".sp-open").Count == 1 && page.FindAll(".sp-row").Count == 2);
    page.FindAll(".sp-row .sp-row-main")[1].Click();

    Played(page).Body.Should().Contain("spotify:track:b").And.Contain("spotify:playlist:p1");
  }

  [Fact]
  public void SongRadio_PlaysTheSongOnItsOwn_SoSpotifyCarriesOnWithSimilarOnes()
  {
    SignedIn();
    _api.Get("/api/spotify/library/LikedSongs", new SpotifyItemPage([Item("track", "a", "One")], 1, null));
    var page = RenderComponent<SpotifyBrowser>();
    page.WaitForElement(".centre-stats-chip");

    page.FindAll(".centre-stats-chip").Single(b => b.TextContent.Contains("Songs")).Click();
    page.WaitForElement(".sp-row [title='Song radio']").Click();

    Played(page).Body.Should().Contain("spotify:track:a").And.NotContain("LikedSongs").And.NotContain("playlist");
  }

  [Fact]
  public void WhenTheSignInHasLapsed_BrowseOffersSetUp()
  {
    SignedIn();
    _api.Route(HttpMethod.Get, "/api/spotify/library/Recent", HttpStatusCode.Conflict,
      """{"error":"Sign in to Spotify again.","signInNeeded":true}""");

    var page = RenderComponent<SpotifyBrowser>();

    page.WaitForElement(".sp-empty[role=alert]").TextContent.Should().Contain("Sign in to Spotify again.").And.Contain("Set up");
  }
}
