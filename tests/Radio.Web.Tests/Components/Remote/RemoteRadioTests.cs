using System.Net;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Radio.Core.Models;
using Radio.Web.Components.Remote;
using Radio.Web.Models;
using Radio.Web.Services.ApiClients;
using Radio.Web.Tests.Services.Remote;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>The Playing tab while the radio is on.</summary>
public class RemoteRadioTests : TestContext
{
  private static readonly RadioStateDto Rock92 = new(92_300_000, "FM", 200_000, 50, false, null, 50, null, true, null, null);

  private readonly RemoteConsoleRig _rig = new();

  public RemoteRadioTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton(_rig.Console);
    Services.AddSingleton(_rig.Hub);
    Services.AddSingleton<TimeProvider>(_rig.Time);
    Services.AddSingleton(new RadioApiService(_rig.Client(), NullLogger<RadioApiService>.Instance));
    _rig.Source("Radio");
    _rig.Playing(new() { SourceType = "Radio" });
    Tuned(Rock92);
    Found(91_500_000, 92_300_000, 105_100_000);
    _rig.Api.Get("/api/radio/presets", Array.Empty<RadioPresetDto>());
    _rig.Api.Get("/api/RadioBands", new RadioBandModel[]
    {
      new() { Type = "FM", Name = "FM Broadcast", Range = "87.5–108 MHz" },
      new() { Type = "AM", Name = "AM Broadcast", Range = "530–1710 kHz", IsReceivable = false },
      new() { Type = "WB", Name = "Weather", Range = "162.4–162.55 MHz" }
    });
  }

  private void Tuned(RadioStateDto state) => _rig.Api.Get("/api/radio/state", state);

  private void Found(params long[] stations) =>
    _rig.Api.Get("/api/radio/bandmap", new BandMapResponseDto { Band = "FM", FoundStationsHz = stations });

  private void Presets(params RadioPresetDto[] presets) => _rig.Api.Get("/api/radio/presets", presets);

  private async Task<IRenderedComponent<RemoteRadio>> OpenAsync()
  {
    await _rig.Console.StartAsync();
    var radio = RenderComponent<RemoteRadio>();
    radio.WaitForAssertion(() => radio.FindAll(".rm-frequency").Should().NotBeEmpty());
    return radio;
  }

  private int Posts(string path) => _rig.Count(HttpMethod.Post, path);

  private string? Said => _rig.Notifications.Messages.LastOrDefault()?.Detail;

  [Fact]
  public async Task ItShowsTheFrequencyAndBand()
  {
    var radio = await OpenAsync();

    radio.Find(".rm-frequency").TextContent.Should().Contain("92.3").And.Contain("FM");
  }

  [Fact]
  public async Task StationButtons_Jump_AndDoNotStartAScan()
  {
    _rig.Api.Post("/api/radio/station/up").Post("/api/radio/station/down");
    var radio = await OpenAsync();

    radio.Find("[aria-label='Next station']").Click();
    radio.WaitForAssertion(() => Posts("/api/radio/station/up").Should().Be(1));
    radio.WaitForAssertion(() => radio.Find("[aria-label='Previous station']").HasAttribute("disabled").Should().BeFalse());
    radio.Find("[aria-label='Previous station']").Click();

    radio.WaitForAssertion(() => Posts("/api/radio/station/down").Should().Be(1));
    Posts("/api/radio/scan/start").Should().Be(0);
  }

  [Fact]
  public async Task AfterAJump_TheNewFrequencyShows()
  {
    _rig.Api.Post("/api/radio/station/up").OnRequest(HttpMethod.Post, "/api/radio/station/up",
      () => Tuned(Rock92 with { Frequency = 105_100_000 }));
    var radio = await OpenAsync();

    radio.Find("[aria-label='Next station']").Click();

    radio.WaitForAssertion(() => radio.Find(".rm-frequency").TextContent.Should().Contain("105.1"));
  }

  [Fact]
  public async Task QuickTaps_JumpOnce()
  {
    _rig.Api.Post("/api/radio/station/up");
    var release = _rig.Api.Hold(HttpMethod.Post, "/api/radio/station/up");
    var radio = await OpenAsync();

    radio.Find("[aria-label='Next station']").Click();
    radio.Find("[aria-label='Next station']").Click();
    release.SetResult();

    await RemoteConsoleRig.Until(() => !_rig.Console.IsBusy);
    Posts("/api/radio/station/up").Should().Be(1);
  }

  [Fact]
  public async Task NoFoundStations_OffersFindStations_WithTheWarning()
  {
    Found();
    _rig.Api.Post("/api/radio/bandmap/scan", HttpStatusCode.Accepted).OnRequest(HttpMethod.Post, "/api/radio/bandmap/scan",
      () => _rig.Api.Get("/api/radio/bandmap", new BandMapResponseDto { Sweep = new() { IsSweeping = true, Band = "FM", Progress = 0.4 } }));
    var radio = await OpenAsync();

    radio.FindAll("[aria-label='Next station']").Should().BeEmpty();
    radio.Markup.Should().Contain("The radio goes quiet for about 20 seconds.");
    Posts("/api/radio/bandmap/scan").Should().Be(0);

    radio.Find(".rm-find").Click();

    radio.WaitForAssertion(() => radio.Markup.Should().Contain("Finding stations… 40%"));
    Found(91_500_000, 92_300_000);
    await RemoteConsoleRig.Until(() =>
    {
      _rig.Time.Advance(TimeSpan.FromSeconds(1));
      return radio.FindAll("[aria-label='Next station']").Count == 1;
    });
  }

  [Fact]
  public async Task FindStationsThatCannotStart_SaysWhy()
  {
    Found();
    _rig.Api.Route(HttpMethod.Post, "/api/radio/bandmap/scan", HttpStatusCode.Conflict, "{\"error\":\"The SDR device is busy\"}");
    var radio = await OpenAsync();

    radio.Find(".rm-find").Click();

    radio.WaitForAssertion(() => Said.Should().Be("The SDR device is busy"));
  }

  [Fact]
  public async Task ABandThatCannotBeSwept_HasNoStationButtons()
  {
    _rig.Api.Get("/api/radio/bandmap", new BandMapResponseDto { Band = "VHF", Mappable = false, UnavailableReason = "Too wide" });

    var radio = await OpenAsync();

    radio.FindAll(".rm-find, [aria-label='Next station']").Should().BeEmpty();
    radio.FindAll(".rm-step").Should().HaveCount(2);
  }

  [Theory]
  [InlineData("FM", 92_300_000, 200_000, "0.2")]
  [InlineData("FM", 92_300_000, 100_000, "0.1")]
  [InlineData("AM", 1_010_000, 10_000, "10")]
  [InlineData("SW", 9_600_000, 5_000, "5")]
  public async Task StepButtons_ShowTheRadiosOwnStep(string band, double frequency, double step, string label)
  {
    Tuned(Rock92 with { Band = band, Frequency = frequency, Step = step });
    _rig.Api.Post("/api/radio/frequency/up");
    var radio = await OpenAsync();

    radio.FindAll(".rm-step").Select(b => b.TextContent.Trim()).Should().Equal("− " + label, "+ " + label);
    radio.FindAll(".rm-step")[1].Click();

    radio.WaitForAssertion(() => Posts("/api/radio/frequency/up").Should().Be(1));
  }

  [Fact]
  public async Task EveryPresetIsListed_AndTheCurrentOneMarked()
  {
    Presets(new("a", "FM - 105.10 MHz", 105_100_000, "FM"), new("b", "FM Rock 92 92.30 MHz", 92_310_000, "FM"),
      new("c", "Odd", 92_300_000, "VHF"));
    _rig.Api.Post("/api/radio/presets/a/load");
    var radio = await OpenAsync();

    radio.WaitForAssertion(() => radio.FindAll(".rm-preset").Should().HaveCount(3));
    radio.FindAll(".rm-preset").Select(b => b.TextContent.Trim()).Should().Equal("105.1", "Rock 92", "Odd");
    radio.Find(".rm-preset[aria-pressed=true]").TextContent.Trim().Should().Be("Rock 92");

    radio.FindAll(".rm-preset")[0].Click();
    radio.WaitForAssertion(() => Posts("/api/radio/presets/a/load").Should().Be(1));
  }

  [Theory]
  [InlineData("FM - 105.10 MHz", 105_100_000, "FM", "105.1")]
  [InlineData("FM Rock 92 92.30 MHz", 92_300_000, "FM", "Rock 92")]
  [InlineData("Rock 92", 92_300_000, "FM", "Rock 92")]
  [InlineData("WUNC", 91_500_000, "FM", "WUNC")]
  [InlineData("", 97_745_000, "FM", "97.745")]
  [InlineData("FM", 97_750_000, "FM", "97.75")]
  [InlineData("AM - 1010 kHz", 1_010_000, "AM", "1010")]
  [InlineData("AM Gold", 1_010_000, "AM", "AM Gold")]
  [InlineData("FM 100", 100_000_000, "FM", "FM 100")]
  public void APresetSavedWithoutAName_ShowsItsFrequency(string name, double frequency, string band, string label) =>
    RemoteRadio.PresetLabel(new("x", name, frequency, band)).Should().Be(label);

  [Fact]
  public async Task BandSheet_ListsOnlyBandsThatCanBeReceived()
  {
    _rig.Api.Post("/api/radio/band");
    var radio = await OpenAsync();
    radio.Find(".rm-frequency").Click();

    radio.WaitForAssertion(() => radio.FindAll(".rm-choice").Should().HaveCount(2));
    radio.FindAll(".rm-choice")[0].GetAttribute("aria-pressed").Should().Be("true");
    radio.FindAll(".rm-choice")[1].TextContent.Should().Contain("Weather");
    radio.FindAll(".rm-choice")[1].Click();

    radio.WaitForAssertion(() => _rig.Api.Requests.Single(r => r.Path == "/api/radio/band").Body.Should().Contain("WB"));
    radio.WaitForAssertion(() => radio.FindAll(".rm-choice").Should().BeEmpty());
  }

  [Fact]
  public async Task TheStationName_AndTheRecognisedSong_ShowWhenKnown()
  {
    Tuned(Rock92 with { RdsStationName = "ROCK", RdsStationNameStable = "WKRR" });
    _rig.Playing(new() { SourceType = "Radio", Title = "Push", Artist = "Matchbox Twenty" });

    var radio = await OpenAsync();

    radio.Markup.Should().Contain("WKRR").And.Contain("Push").And.Contain("Matchbox Twenty");
  }

  [Fact]
  public async Task WithNoStableName_TheBroadcastOneShows()
  {
    Tuned(Rock92 with { RdsStationName = "ROCK" });

    (await OpenAsync()).Markup.Should().Contain("ROCK");
  }

  [Fact]
  public async Task AKnobTurnedOnTheConsole_ShowsHere()
  {
    var radio = await OpenAsync();

    await _rig.Hub.OnRadioStateMessageAsync(Rock92 with { Frequency = 97_700_000 });

    radio.WaitForAssertion(() => radio.Find(".rm-frequency").TextContent.Should().Contain("97.7"));
  }

  [Fact]
  public async Task RadioNoLongerTheInput_SaysSo_AndRefreshes()
  {
    var radio = await OpenAsync();
    _rig.Api.Route(HttpMethod.Post, "/api/radio/station/up", HttpStatusCode.BadRequest, null);
    _rig.Api.Route(HttpMethod.Get, "/api/radio/state", HttpStatusCode.BadRequest, null);
    _rig.Source("Vinyl");

    radio.Find("[aria-label='Next station']").Click();

    radio.WaitForAssertion(() => Said.Should().Be("The console isn't on the radio any more."));
    await RemoteConsoleRig.Until(() => _rig.Console.Source?.Type == "Vinyl");
  }

  [Fact]
  public async Task AJumpThatFails_SaysSo()
  {
    _rig.Api.Post("/api/radio/station/up", HttpStatusCode.Conflict);
    var radio = await OpenAsync();

    radio.Find("[aria-label='Next station']").Click();

    radio.WaitForAssertion(() => Said.Should().Be("Couldn't find another station."));
  }
}
