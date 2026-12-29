using System.Net;
using Bunit;
using FluentAssertions;
using Radio.Web.Components.Remote;
using Radio.Web.Models;
using Radio.Web.Tests.Services.Remote;

namespace Radio.Web.Tests.Components.Remote;

public class RemoteInputSheetTests : TestContext
{
  private readonly RemoteConsoleRig _rig = new();

  public RemoteInputSheetTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    _rig.AddTo(Services);
    Inputs("Radio", "Vinyl", "FilePlayer", "Spotify", "Bluetooth");
    _rig.Api.Post("/api/sources");
  }

  private void Inputs(params string[] types) =>
    _rig.Api.Get("/api/sources", new AvailableSourcesDto { PrimarySources = [.. types], ActiveSourceType = "Spotify" });

  private async Task<IRenderedComponent<RemoteInputSheet>> OpenAsync()
  {
    await _rig.Console.StartAsync();
    var sheet = RenderComponent<RemoteInputSheet>();
    sheet.Find(".rm-chip").Click();
    sheet.WaitForAssertion(() => sheet.FindAll(".rm-choice").Should().NotBeEmpty());
    return sheet;
  }

  private static string[] Names(IRenderedFragment sheet) => sheet.FindAll(".rm-choice > span").Select(e => e.TextContent).ToArray();

  [Fact]
  public async Task ListsInputs_WithTheConsolesNames_AndMarksTheOneInUse()
  {
    var sheet = await OpenAsync();

    Names(sheet).Should().Equal("Radio", "Vinyl", "File player", "Spotify", "Bluetooth");
    sheet.Find(".rm-choice[aria-pressed=true] > span").TextContent.Should().Be("Spotify");
    sheet.Find(".rm-chip").TextContent.Should().Contain("Input").And.Contain("Spotify");
  }

  [Fact]
  public async Task SpotifyTurnedOff_IsNotListed()
  {
    Inputs("Radio", "Vinyl");

    Names(await OpenAsync()).Should().Equal("Radio", "Vinyl");
  }

  [Fact]
  public async Task Choosing_SwitchesOnce_AndCloses()
  {
    _rig.Api.OnRequest(HttpMethod.Post, "/api/sources", () => _rig.Source("Vinyl"));
    var release = _rig.Api.Hold(HttpMethod.Post, "/api/sources");
    var sheet = await OpenAsync();

    sheet.FindAll(".rm-choice")[1].Click();
    sheet.FindAll(".rm-choice")[1].Click();
    release.SetResult();

    sheet.WaitForAssertion(() => sheet.FindAll(".rm-choice").Should().BeEmpty());
    sheet.WaitForAssertion(() => sheet.Find(".rm-chip").TextContent.Should().Contain("Vinyl"));
    _rig.Api.Requests.Where(r => r.Method == HttpMethod.Post && r.Path == "/api/sources").Should().ContainSingle()
      .Which.Body.Should().Contain("Vinyl");
  }

  [Fact]
  public async Task ChoosingTheOneInUse_JustCloses()
  {
    var sheet = await OpenAsync();

    sheet.Find(".rm-choice[aria-pressed=true]").Click();

    sheet.WaitForAssertion(() => sheet.FindAll(".rm-choice").Should().BeEmpty());
    _rig.Count(HttpMethod.Post, "/api/sources").Should().Be(0);
  }

  [Fact]
  public async Task AFailedSwitch_KeepsTheOldInputMarked_AndSaysSo()
  {
    _rig.Api.Post("/api/sources", HttpStatusCode.InternalServerError);
    var sheet = await OpenAsync();

    sheet.FindAll(".rm-choice")[1].Click();

    sheet.WaitForAssertion(() => _rig.Notifications.Messages.Single().Detail.Should().Be("Couldn't switch to Vinyl."));
    sheet.Find(".rm-chip").TextContent.Should().Contain("Spotify");
  }
}
