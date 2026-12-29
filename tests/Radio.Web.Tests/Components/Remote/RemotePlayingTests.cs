using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Radio.Web.Components.Remote;
using Radio.Web.Models;
using Radio.Web.Services.ApiClients;
using Radio.Web.Tests.Services.Remote;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>The Playing tab for each input but the radio.</summary>
public class RemotePlayingTests : TestContext
{
  private readonly RemoteConsoleRig _rig = new();

  public RemotePlayingTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    _rig.AddTo(Services);
    Services.AddSingleton<NavigationManager>(new PhoneNavigation());
  }

  private async Task<IRenderedComponent<RemotePlaying>> PlayingAsync(NowPlayingDto song)
  {
    _rig.Source(song.SourceType);
    _rig.Playing(song);
    await _rig.Console.StartAsync();
    return RenderComponent<RemotePlaying>();
  }

  /// <summary>A phone opens the page by the console's name; by loopback it would be taken for the console's own screen.</summary>
  private sealed class PhoneNavigation : NavigationManager
  {
    public PhoneNavigation() => Initialize("http://console.test.invalid:5002/", "http://console.test.invalid:5002/remote");
  }

  private static string[] Labels(IRenderedFragment tab) =>
    tab.FindAll(".rm-transport button").Select(b => b.GetAttribute("aria-label")!).ToArray();

  [Fact]
  public async Task Spotify_ShowsCoverTitleArtist_LogoAndLink_AndThreeButtons()
  {
    var tab = await PlayingAsync(new()
    {
      SourceType = "Spotify", Title = "Gold", Artist = "Spandau Ballet", AlbumArtUrl = "https://i.scdn.co/image/x",
      ExtendedMetadata = new() { ["SpotifyUrl"] = "https://open.spotify.com/track/x" }
    });

    tab.Find(".rm-art img").GetAttribute("src").Should().Be("https://i.scdn.co/image/x");
    tab.Find(".rm-title").TextContent.Trim().Should().Be("Gold");
    tab.Find(".rm-artist").TextContent.Trim().Should().Be("Spandau Ballet");
    tab.FindAll(".sp-logo img").Should().ContainSingle();
    tab.FindAll("[href='https://open.spotify.com/track/x']").Should().NotBeEmpty();
    Labels(tab).Should().Equal("Previous", "Pause", "Next");
  }

  [Fact]
  public async Task FilePlayer_HasNoSpotifyLogo()
  {
    var tab = await PlayingAsync(new() { SourceType = "FilePlayer", Title = "Gold", AlbumArtUrl = "/api/albumart/a.jpg" });

    tab.Markup.Should().Contain("File player");
    tab.FindAll(".sp-logo").Should().BeEmpty();
    Labels(tab).Should().Equal("Previous", "Pause", "Next");
  }

  [Fact]
  public async Task Buttons_FollowWhatTheSourceSupports()
  {
    _rig.State(canNext: false, canPrevious: false);

    Labels(await PlayingAsync(new() { SourceType = "Bluetooth", Title = "Gold" })).Should().Equal("Pause");
  }

  [Fact]
  public async Task TheButtons_FollowTheConsole_AfterTheyAreShown()
  {
    _rig.State(canNext: false, canPrevious: false);
    var tab = await PlayingAsync(new() { SourceType = "Bluetooth", Title = "Gold" });
    Labels(tab).Should().Equal("Pause");

    _rig.State(isPlaying: false);
    await _rig.Console.RefreshAsync();

    tab.WaitForAssertion(() => Labels(tab).Should().Equal("Previous", "Play", "Next"));

    _rig.Silent();
    await _rig.Console.RefreshAsync();

    tab.WaitForAssertion(() => tab.FindAll(".rm-transport button").Should().OnlyContain(b => b.HasAttribute("disabled")));
  }

  [Fact]
  public async Task Vinyl_ShowsTheWordVinyl_AndNoTransport()
  {
    var tab = await PlayingAsync(new() { SourceType = "Vinyl", Title = "No Track", Artist = "--" });

    tab.Find(".rm-title").TextContent.Trim().Should().Be("Vinyl");
    Labels(tab).Should().BeEmpty();
  }

  [Fact]
  public async Task Vinyl_ShowsTheRecognisedSong()
  {
    var tab = await PlayingAsync(new() { SourceType = "Vinyl", Title = "Gold", Artist = "Spandau Ballet" });

    tab.Markup.Should().Contain("Vinyl");
    tab.Find(".rm-title").TextContent.Trim().Should().Be("Gold");
  }

  [Fact]
  public async Task PlaceholderTitles_AreNotShown()
  {
    var tab = await PlayingAsync(new() { SourceType = "Spotify" });

    tab.Find(".rm-title").TextContent.Trim().Should().Be("Nothing playing");
    tab.Markup.Should().NotContain("No Track").And.NotContain("--<").And.NotContain("default-album-art");
  }

  [Theory]
  [InlineData("Spotify", "Gold", true, "")]
  [InlineData("Spotify", "Gold", false, "Paused")]
  [InlineData("Bluetooth", null, false, "Paused")]
  [InlineData("Spotify", null, false, "")] // nothing chosen yet: "Nothing playing" says it already
  public async Task Paused_IsSaidInWords_WhenThereIsSomethingToResume(string source, string? title, bool isPlaying, string expected)
  {
    _rig.State(isPlaying: isPlaying);

    var tab = await PlayingAsync(new() { SourceType = source, Title = title! });

    var line = tab.Find(".rm-paused");
    line.GetAttribute("role").Should().Be("status");
    line.TextContent.Replace("pause", "").Trim().Should().Be(expected);
    line.QuerySelectorAll(".rzi").Length.Should().Be(expected == "" ? 0 : 1);
  }

  [Fact]
  public async Task Paused_GoesAway_WhenTheMusicResumes()
  {
    _rig.State(isPlaying: false);
    var tab = await PlayingAsync(new() { SourceType = "Spotify", Title = "Gold" });
    tab.Find(".rm-paused").TextContent.Should().Contain("Paused");

    _rig.State(isPlaying: true);
    await _rig.Console.RefreshAsync();

    tab.WaitForAssertion(() => tab.Find(".rm-paused").TextContent.Should().NotContain("Paused"));
  }

  [Theory]
  [InlineData(true, "Pause", "Pause")]
  [InlineData(false, "Play", "Play")]
  public async Task PlayPause_FollowsIsPlaying(bool isPlaying, string label, string action)
  {
    _rig.State(isPlaying: isPlaying);
    var tab = await PlayingAsync(new() { SourceType = "Spotify", Title = "Gold" });

    tab.Find(".rm-transport .is-main").GetAttribute("aria-label").Should().Be(label);
    tab.Find(".rm-transport .is-main").Click();

    _rig.Api.Requests.Last(r => r.Method == HttpMethod.Post).Body.Should().Contain($"\"{action}\"");
  }

  [Fact]
  public async Task ASkipThatFails_SaysSo()
  {
    var tab = await PlayingAsync(new() { SourceType = "Spotify", Title = "Gold" });
    _rig.Api.Post("/api/audio/next", HttpStatusCode.InternalServerError);

    tab.FindAll(".rm-transport button")[2].Click();

    tab.WaitForAssertion(() => _rig.Notifications.Messages.Single().Detail.Should().Be("Couldn't skip."));
  }

  [Fact]
  public async Task AVeryLongTitle_IsKeptToTwoLines() =>
    (await PlayingAsync(new() { SourceType = "Spotify", Title = new string('a', 300) }))
      .Find(".rm-title").ClassList.Should().Contain("rm-clamp-2");

  [Fact]
  public async Task ACoverThatWontLoad_IsReplaced_AndTheNextOneIsTried()
  {
    var tab = await PlayingAsync(new() { SourceType = "FilePlayer", Title = "Gold", AlbumArtUrl = "/api/albumart/gone.jpg" });

    tab.Find(".rm-art img").Error();

    tab.FindAll(".rm-art img").Should().BeEmpty();
    _rig.Playing(new() { SourceType = "FilePlayer", Title = "True", AlbumArtUrl = "/api/albumart/b.jpg" });
    await _rig.Console.RefreshAsync();
    tab.WaitForAssertion(() => tab.Find(".rm-art img").GetAttribute("src").Should().Be("/api/albumart/b.jpg"));
  }
}
