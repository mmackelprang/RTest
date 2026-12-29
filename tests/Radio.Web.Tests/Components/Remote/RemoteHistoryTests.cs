using System.Net;
using Bunit;
using FluentAssertions;
using Radio.Core.Interfaces;
using Radio.Core.Models.Audio;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Radio.Web.Components.Layout;
using Radio.Web.Components.Pages;
using Radio.Web.Models;
using Radio.Web.Services.Hub;
using Radio.Web.Services.Remote;
using Radio.Web.Tests.Services.Remote;
using Radio.Web.Tests.TestHelpers;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>UI-40: what has been played, on the phone, and a song radio station from any of it.</summary>
public class RemoteHistoryTests : TestContext
{
  private static readonly DateTimeOffset Now = new(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);
  private readonly RemoteConsoleRig _rig = new();

  public RemoteHistoryTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    _rig.Time.SetUtcNow(Now);
    _rig.AddTo(Services);
    _rig.SpotifyStatus();
    _rig.Api.Get("/api/spotify/player", SpotifyPlayerState.Disconnected);
    _rig.Api.Post("/api/spotify/play", HttpStatusCode.NoContent);
    Heard(1, Entry("1", "Gold", Now.AddHours(-1)));
  }

  [Fact]
  public void ConsoleSongs_GroupedByDay_NewestFirst()
  {
    Heard(4, Entry("1", "Gold", Now.AddHours(-1)), Entry("2", "True", Now.AddHours(-2)),
      Entry("3", "Faith", Now.AddDays(-1)), Entry("4", "Push", Now.AddDays(-4)));

    var page = History();

    page.WaitForAssertion(() => Lines(page).Should().Equal(
      "Today", "Gold", "True", "Yesterday", "Faith", "Friday, December 25", "Push"));
  }

  [Fact]
  public void EachSong_HasTheSongRadioButton_ThatStartsAStation()
  {
    _rig.Api.Get("/api/spotify/search", new SpotifySearchResults(null, [Song("g", "Gold", "Spandau Ballet")], [], [], []));
    var page = History();
    page.WaitForAssertion(() => page.FindAll(".sp-song-radio").Should().ContainSingle());

    page.Find(".sp-song-radio").Click();

    page.WaitForAssertion(() => _rig.Notifications.Messages.Should().ContainSingle()
      .Which.Detail.Should().StartWith("Song radio from “Gold” by Spandau Ballet."));
    _rig.Count(HttpMethod.Post, "/api/spotify/play").Should().Be(1);
  }

  [Fact]
  public void ARowWithNoSong_HasNoButton()
  {
    Heard(1, Entry("1", null, Now) with { SourceDetails = "FM 92.3 MHz" });

    var page = History();

    page.WaitForAssertion(() => Lines(page).Should().Equal("Today", "FM 92.3 MHz"));
    page.FindAll(".sp-song-radio").Should().BeEmpty();
  }

  [Fact]
  public void MoreLoadsAsYouScroll()
  {
    Heard(51, Entry("1", "Gold", Now));
    _rig.Api.OnRequest(HttpMethod.Get, "/api/playhistory", () =>
    {
      if (_rig.Count(HttpMethod.Get, "/api/playhistory") > 1)
      {
        // A song played since moved everything down one, so the last one read comes again.
        Heard(3, Entry("1", "Gold", Now), Entry("2", "True", Now));
      }
    });
    _rig.Api.Hold(HttpMethod.Get, "/api/playhistory").SetResult();

    var page = History();

    page.WaitForAssertion(() => Lines(page).Should().Equal("Today", "Gold", "True"));
  }

  [Fact]
  public void SpotifyHalf_ShowsSpotifysList_WithTheCurrentSongOnTop()
  {
    _rig.Api.Get("/api/spotify/player", SpotifyPlayerState.Disconnected with { IsConnected = true, Status = SpotifyPlaybackStatus.Playing, Track = Song("n", "Now", "Someone") });
    _rig.Api.Get($"/api/spotify/library/{SpotifyList.History}", new SpotifyItemPage([Song("h", "Faith", "George Michael") with { PlayedAt = Now.AddDays(-1) }], null, null));
    var page = History();

    Half(page, "Spotify").Click();

    page.WaitForAssertion(() => Lines(page).Should().Equal("Playing now", "Now", "Yesterday", "Faith"));
    page.FindAll("img[alt=Spotify]").Should().ContainSingle();
  }

  [Fact]
  public void SpotifysList_IsReadAgainEvery30Seconds_OnlyWhileItShows()
  {
    var list = $"/api/spotify/library/{SpotifyList.History}";
    _rig.Api.Get(list, new SpotifyItemPage([Song("h", "Faith", "George Michael") with { PlayedAt = Now.AddDays(-1) }], null, null));
    var page = History();
    Half(page, "Spotify").Click();
    page.WaitForAssertion(() => Lines(page).Should().Contain("Faith"));
    _rig.Api.Get(list, new SpotifyItemPage(
      [Song("g", "Gold", "Spandau Ballet") with { PlayedAt = Now }, Song("h", "Faith", "George Michael") with { PlayedAt = Now.AddDays(-1) }], null, null));

    _rig.Time.Advance(TimeSpan.FromSeconds(30));
    page.WaitForAssertion(() => Lines(page).Should().Equal("Today", "Gold", "Yesterday", "Faith"));

    Half(page, "Console").Click();
    var read = _rig.Count(HttpMethod.Get, list);
    _rig.Time.Advance(TimeSpan.FromMinutes(5));
    _rig.Count(HttpMethod.Get, list).Should().Be(read);
  }

  [Fact]
  public void SpotifyTurnedOff_ShowsNoButtonsAndNoSpotifyHalf()
  {
    _rig.SpotifyStatus(enabled: false);

    var page = History();

    page.WaitForAssertion(() => Lines(page).Should().Contain("Gold"));
    page.FindAll(".sp-song-radio").Should().BeEmpty();
    page.FindAll(".rm-halves").Should().BeEmpty();
  }

  [Fact]
  public void SpotifySignedOut_SaysSo_WithNoLinkToSetup()
  {
    _rig.Api.Route(HttpMethod.Get, $"/api/spotify/library/{SpotifyList.History}", HttpStatusCode.Conflict, "{\"error\":\"Sign in.\",\"signInNeeded\":true}");
    var page = History();

    Half(page, "Spotify").Click();

    page.WaitForAssertion(() => page.Markup.Should().Contain("Sign in to Spotify on the console first."));
    page.Markup.Should().NotContain("href=\"/spotify\"");
  }

  [Fact]
  public async Task WhileTheConsoleSleeps_TheButtonsAreOff_AndComeBackWhenItWakes()
  {
    var page = History();
    page.WaitForAssertion(() => page.FindAll(".rm-history:not([disabled]) .sp-song-radio").Should().ContainSingle());

    await HubEventFire.FireAsync(_rig.Hub, "SleepStateChanged", true);
    page.WaitForAssertion(() => page.FindAll(".rm-history[disabled] .sp-song-radio").Should().ContainSingle());

    await HubEventFire.FireAsync(_rig.Hub, "SleepStateChanged", false);
    page.WaitForAssertion(() => page.FindAll(".rm-history:not([disabled]) .sp-song-radio").Should().ContainSingle());
  }

  [Fact]
  public void SongRadioWhileSignedOut_PointsToTheConsole_NotToASetupPage()
  {
    _rig.SpotifyStatus(signedIn: false);
    Services.AddSingleton(sp => new Radio.Web.Services.AttendedPlaybackCircuitHandler(
      sp.GetRequiredService<IServiceScopeFactory>(),
      new Radio.Web.Services.AudioStateStore(NullLogger<Radio.Web.Services.AudioStateStore>.Instance, sp.GetRequiredService<AudioStateHubService>()),
      NullLogger<Radio.Web.Services.AttendedPlaybackCircuitHandler>.Instance));
    Services.AddScoped<RemoteCircuitMarker>();
    Services.AddScoped<Radzen.ContextMenuService>();
    Services.AddScoped<Radzen.TooltipService>();
    RenderComponent<RemoteLayout>();
    var page = History();
    page.WaitForAssertion(() => page.FindAll(".sp-song-radio").Should().ContainSingle());

    page.Find(".sp-song-radio").Click();

    page.WaitForAssertion(() => _rig.Notifications.Messages.Should().ContainSingle());
    var message = _rig.Notifications.Messages.Single();
    message.Detail.Should().Be("Sign in to Spotify on the console first.");
    message.Click.Should().BeNull();
  }

  private static PlayHistoryEntryDto Entry(string id, string? title, DateTimeOffset at) => new(
    id, at.UtcDateTime, null, "Radio", null, null, null, null, title is not null,
    title is null ? null : new PlayHistoryTrackDto(title, "Spandau Ballet", null, null, null));

  private static SpotifyItem Song(string id, string title, string artist) =>
    new() { Uri = $"spotify:track:{id}", Type = "track", Title = title, Subtitle = artist };

  private void Heard(int total, params PlayHistoryEntryDto[] entries) => _rig.Api.Get("/api/playhistory", new PlayHistoryListDto(total, [.. entries]));

  private IRenderedComponent<RemotePage> History()
  {
    var page = RenderComponent<RemotePage>();
    page.WaitForAssertion(() => _rig.Console.CanControl.Should().BeTrue());
    page.FindAll("nav.rm-tabs button")[2].Click();
    return page;
  }

  private static AngleSharp.Dom.IElement Half(IRenderedFragment page, string name)
  {
    page.WaitForAssertion(() => page.FindAll(".rm-halves button").Should().HaveCount(2));
    return page.FindAll(".rm-halves button").Single(b => b.TextContent == name);
  }

  private static IEnumerable<string> Lines(IRenderedFragment page) =>
    page.FindAll(".rm-day, .rm-row-name, .sp-row-title").Select(e => e.TextContent);
}
