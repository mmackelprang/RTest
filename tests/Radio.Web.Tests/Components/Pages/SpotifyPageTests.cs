using System.Net;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Radio.Core.Models.Audio;
using Radio.Web.Components.Pages;
using Radio.Web.Models;
using Radio.Web.Services.ApiClients;
using Radio.Web.Services.Hub;
using Radio.Web.Tests.TestHelpers;
using Radzen;

namespace Radio.Web.Tests.Components.Pages;

/// <summary>The Spotify browse page against a canned API.</summary>
public class SpotifyPageTests : TestContext
{
  private readonly RoutedApiHandler _api = new();

  public SpotifyPageTests()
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

  private RoutedApiHandler.RecordedRequest Played(IRenderedComponent<SpotifyPage> page)
  {
    page.WaitForState(() => _api.Requests.Any(r => r.Path == "/api/spotify/play"));
    return _api.Requests.Last(r => r.Path == "/api/spotify/play");
  }

  [Theory]
  [InlineData(false, false)]
  [InlineData(true, false)]
  public void UntilItIsSetUp_TheSetUpStepsShow_AndNothingIsAskedOfSpotify(bool enabled, bool signedIn)
  {
    _api.Get("/api/spotify/status", new SpotifyStatusDto { Enabled = enabled, SignedIn = signedIn });

    var page = RenderComponent<SpotifyPage>();

    page.WaitForAssertion(() => page.Find(".sp-setup"));
    _api.Requests.Should().NotContain(r => r.Path.Contains("library"));
  }

  [Fact]
  public void APlaylistOpens_AndASongInItPlaysInThatPlaylist()
  {
    SignedIn();
    _api.Get("/api/spotify/library/Recent", new SpotifyItemPage([], null, null));
    _api.Get("/api/spotify/library/Playlists", new SpotifyItemPage([Item("playlist", "p1", "Sunday")], 1, null));
    _api.Get("/api/spotify/contents", new SpotifyItemPage([Item("track", "a", "One"), Item("track", "b", "Two")], 2, null));
    var page = RenderComponent<SpotifyPage>();

    page.WaitForElement(".sp-card").Click();
    page.WaitForState(() => page.FindAll(".sp-main .sp-row").Count == 2);
    page.FindAll(".sp-main .sp-row .sp-row-main")[1].Click();

    Played(page).Body.Should().Contain("spotify:track:b").And.Contain("spotify:playlist:p1");
  }

  [Fact]
  public void SongRadio_PlaysTheSongOnItsOwn_SoSpotifyCarriesOnWithSimilarOnes()
  {
    SignedIn();
    _api.Get("/api/spotify/library/LikedSongs", new SpotifyItemPage([Item("track", "a", "One")], 1, null));
    var page = RenderComponent<SpotifyPage>();
    page.WaitForElement(".sp-rail-item");

    page.FindAll(".sp-rail-item").Single(b => b.TextContent.Contains("Liked")).Click();
    page.WaitForElement(".sp-row [title='Song radio']").Click();

    Played(page).Body.Should().Contain("spotify:track:a").And.NotContain("LikedSongs").And.NotContain("playlist");
  }

  [Fact]
  public void WhenTheSignInHasLapsed_ThePageOffersSetUp()
  {
    SignedIn();
    _api.Route(HttpMethod.Get, "/api/spotify/library/Recent", HttpStatusCode.Conflict,
      """{"error":"Sign in to Spotify again.","signInNeeded":true}""");

    var page = RenderComponent<SpotifyPage>();

    page.WaitForElement(".sp-empty[role=alert]").TextContent.Should().Contain("Sign in to Spotify again.").And.Contain("Set up");
  }
}
