using System.Net;
using Bunit;
using FluentAssertions;
using Radio.Web.Components.Remote;
using Radio.Web.Models;
using Radio.Web.Tests.Services.Remote;

namespace Radio.Web.Tests.Components.Remote;

public class RemoteOutputSheetTests : TestContext
{
  private const string Outputs = "/api/devices/output";
  private const string Connect = "/api/devices/cast/connect";

  private readonly RemoteConsoleRig _rig = new();

  public RemoteOutputSheetTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    _rig.AddTo(Services);
    PlayingOn("soundbar");
    _rig.Api.Get("/api/devices/cast/cached", "ABCDEF".Select(Speaker));
    _rig.Api.Get("/api/devices/cast", "ABCDEFG".Select(Speaker));
    _rig.Api.Post(Outputs).Post(Connect).Post("/api/devices/cast/default");
  }

  private static CastDeviceDto Speaker(char letter) => new($"id-{letter}", $"Speaker {letter}", "192.0.2.1", 8009, "Nest Audio");

  private void PlayingOn(string id) => _rig.Api.Get(Outputs, new AudioDeviceDto[]
  {
    new() { Id = "google-cast", Name = "Google Cast", IsActive = id == "google-cast" },
    new() { Id = "http-stream", Name = "HTTP stream" },
    new() { Id = "soundbar", Name = "alsa-soundbar", IsActive = id == "soundbar" },
    new() { Id = "hidden", Name = "alsa-hidden" }
  }).Get("/api/devices/display", new object[]
  {
    new { rawName = "alsa-soundbar", friendlyNameOverride = "Soundbar" }, new { rawName = "alsa-hidden", isHidden = true }
  });

  private async Task<IRenderedComponent<RemoteOutputSheet>> OpenAsync()
  {
    await _rig.Console.StartAsync();
    var sheet = RenderComponent<RemoteOutputSheet>();
    sheet.Find(".rm-chip").Click();
    sheet.WaitForAssertion(() => sheet.FindAll(".rm-choice").Count.Should().BeGreaterThan(1));
    return sheet;
  }

  private static string[] Names(IRenderedFragment sheet) => sheet.FindAll(".rm-choice > span").Select(e => e.TextContent).ToArray();

  private static void Choose(IRenderedFragment sheet, string name) =>
    sheet.FindAll(".rm-choice").Single(c => c.QuerySelector("span")!.TextContent == name).Click();

  [Fact]
  public async Task LocalOutputsFirst_ThenSpeakers_AndNoHttpStream()
  {
    var sheet = await OpenAsync();

    Names(sheet).Should().Equal("Soundbar", "Speaker A", "Speaker B", "Speaker C", "Speaker D", "More speakers");
    sheet.Find(".rm-choice[aria-pressed=true] > span").TextContent.Should().Be("Soundbar");
    sheet.Find(".rm-chip").TextContent.Should().Contain("Output").And.Contain("Soundbar");
  }

  [Fact]
  public async Task MoreThanFourSpeakers_AreBehindMoreSpeakers()
  {
    var sheet = await OpenAsync();
    _rig.Count(HttpMethod.Get, "/api/devices/cast").Should().Be(0);

    Choose(sheet, "More speakers");

    sheet.WaitForAssertion(() => Names(sheet).Should().EndWith(["Speaker F", "Speaker G"]));
    Names(sheet).Should().OnlyHaveUniqueItems().And.NotContain("More speakers");
  }

  [Fact]
  public async Task ASpeakerInUse_IsListedFirst_AndNamed()
  {
    PlayingOn("google-cast");
    _rig.Api.Get("/api/devices/cast/default", Speaker('F'));

    var sheet = await OpenAsync();

    Names(sheet).Take(3).Should().Equal("Soundbar", "Speaker F", "Speaker A");
    sheet.Find(".rm-choice[aria-pressed=true] > span").TextContent.Should().Be("Speaker F");
    sheet.Find(".rm-chip").TextContent.Should().Contain("Speaker F");
  }

  [Fact]
  public async Task ChoosingASpeaker_ShowsConnecting_AndSavesItAsDefault()
  {
    var release = _rig.Api.Hold(HttpMethod.Post, Connect);
    _rig.Api.OnRequest(HttpMethod.Post, Connect, () => PlayingOn("google-cast"));
    var sheet = await OpenAsync();

    Choose(sheet, "Speaker B");
    sheet.WaitForAssertion(() => sheet.Markup.Should().Contain("Connecting…"));
    _rig.Api.Get("/api/devices/cast/default", Speaker('B'));
    release.SetResult();

    sheet.WaitForAssertion(() => sheet.FindAll(".rm-choice").Should().BeEmpty());
    sheet.WaitForAssertion(() => sheet.Find(".rm-chip").TextContent.Should().Contain("Speaker B"));
    _rig.Api.Requests.Single(r => r.Method == HttpMethod.Post && r.Path == "/api/devices/cast/default").Body.Should().Contain("Speaker B");
    _rig.Count(HttpMethod.Post, Outputs).Should().Be(0);
  }

  [Fact]
  public async Task ChoosingTheSoundbar_Switches()
  {
    PlayingOn("google-cast");
    _rig.Api.OnRequest(HttpMethod.Post, Outputs, () => PlayingOn("soundbar"));
    var sheet = await OpenAsync();

    Choose(sheet, "Soundbar");

    sheet.WaitForAssertion(() => sheet.Find(".rm-chip").TextContent.Should().Contain("Soundbar"));
    _rig.Api.Requests.Single(r => r.Method == HttpMethod.Post).Body.Should().Contain("soundbar");
  }

  [Fact]
  public async Task AFailedSpeaker_SaysWhereTheSoundIs()
  {
    _rig.Api.Post(Connect, HttpStatusCode.BadGateway);
    var sheet = await OpenAsync();

    Choose(sheet, "Speaker B");

    sheet.WaitForAssertion(() => _rig.Notifications.Messages.Single().Detail
      .Should().Be("Couldn't connect to Speaker B. Playing on Soundbar."));
    _rig.Count(HttpMethod.Post, "/api/devices/cast/default").Should().Be(0);
  }

  [Fact]
  public async Task QuickTaps_ConnectOnce()
  {
    var release = _rig.Api.Hold(HttpMethod.Post, Connect);
    var sheet = await OpenAsync();

    Choose(sheet, "Speaker B");
    Choose(sheet, "Speaker C");
    release.SetResult();

    await RemoteConsoleRig.Until(() => !_rig.Console.IsBusy);
    _rig.Count(HttpMethod.Post, Connect).Should().Be(1);
  }

  [Fact]
  public async Task ChangedOnTheConsole_ShowsHere()
  {
    var sheet = await OpenAsync();
    PlayingOn("google-cast");
    _rig.Api.Get("/api/devices/cast/default", Speaker('A'));

    await _rig.Hub.OnOutputChangedMessageAsync("google-cast");
    sheet.WaitForAssertion(() => sheet.Find(".rm-chip").TextContent.Should().Contain("Speaker A"));

    await _rig.Hub.OnCastDeviceChangedMessageAsync(Speaker('C'));
    sheet.WaitForAssertion(() => sheet.Find(".rm-chip").TextContent.Should().Contain("Speaker C"));
  }
}
