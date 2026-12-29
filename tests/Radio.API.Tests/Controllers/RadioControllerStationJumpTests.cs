using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.API.Controllers;
using Radio.API.Models;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.Audio.Sources.Primary;
using RTLSDRCore.Hardware;

namespace Radio.API.Tests.Controllers;

/// <summary>
/// <c>POST api/radio/station/{direction}</c>, the phone remote's previous and next station: one jump to the
/// nearest found station, and stay there. Over a real <see cref="SDRRadioAudioSource"/> and receiver.
/// </summary>
public sealed class RadioControllerStationJumpTests : IAsyncDisposable
{
  private readonly RTLSDRCore.RadioReceiver _receiver = RTLSDRCore.RadioReceiver.CreateWithMockDevice();
  private readonly Mock<IRadioPresetService> _presets = new();
  private readonly Mock<IScanStationMap> _map = new();
  private readonly List<IAudioSource> _active = [];
  private readonly SDRRadioAudioSource _source;
  private readonly RadioController _controller;

  public RadioControllerStationJumpTests()
  {
    // Started: a scan needs a running receiver.
    Assert.True(_receiver.Startup());
    Mock<IOptionsMonitor<RadioOptions>> options = new();
    options.Setup(o => o.CurrentValue).Returns(new RadioOptions());
    _source = new(
      NullLogger<SDRRadioAudioSource>.Instance, _receiver, options.Object);

    Mock<IMasterMixer> mixer = new();
    mixer.Setup(m => m.GetActiveSources()).Returns(() => _active);
    Mock<IAudioEngine> engine = new();
    engine.Setup(e => e.GetMasterMixer()).Returns(mixer.Object);
    _controller = new RadioController(
      NullLogger<RadioController>.Instance, engine.Object, _presets.Object, Mock.Of<IRadioFactory>(),
      Mock.Of<IRadioBandMemory>(), _map.Object);
    _active.Add(_source);
    Found(91_500_000, 92_300_000, 105_100_000);
  }

  public async ValueTask DisposeAsync()
  {
    await _source.DisposeAsync();
    _receiver.Shutdown();
    _receiver.Dispose();
  }

  private static RadioStateDto Ok200(ActionResult<RadioStateDto> result) =>
    Assert.IsType<RadioStateDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

  private async Task Tune(long hz) =>
    Ok200(await _controller.SetFrequency(new SetFrequencyRequest { Frequency = hz }));

  private void Found(params long[] stations)
  {
    string? whyNot = stations.Length == 0 ? "no map" : null;
    _map.Setup(m => m.GetFoundStations("FM", It.IsAny<long>(), out whyNot))
      .Returns(stations.Length == 0 ? null : new ScanStationList(stations, 50_000, DateTimeOffset.UnixEpoch));
  }

  private async Task<int?> Status(string direction) =>
    ((await _controller.JumpStation(direction)).Result as ObjectResult)?.StatusCode;

  [Theory]
  [InlineData(91_500_000, "up", 92_300_000)]
  [InlineData(92_300_000, "down", 91_500_000)]
  [InlineData(98_000_000, "up", 105_100_000)]
  [InlineData(91_500_000, "down", 105_100_000)]
  [InlineData(105_100_000, "up", 91_500_000)]
  public async Task ItGoesToTheNearestStation_GoingRoundAtTheEnds_AndStaysThere(long from, string direction, long to)
  {
    await Tune(from);

    RadioStateDto state = Ok200(await _controller.JumpStation(direction));

    Assert.Equal(to, state.Frequency);
    Assert.Equal("FM", state.Band);
    Assert.False(state.IsScanning);
  }

  [Fact]
  public async Task ARunningScan_IsStoppedFirst()
  {
    await Tune(91_500_000);
    await _source.StartScanAsync(ScanDirection.Up);
    // The scan starts on another thread, and a stop before the receiver is scanning is lost.
    Assert.True(SpinWait.SpinUntil(() => _receiver.IsScanning, TimeSpan.FromSeconds(30)));

    RadioStateDto state = Ok200(await _controller.JumpStation("up"));

    Assert.False(state.IsScanning);
    Assert.False(_source.IsScanning);
    Assert.Contains(state.Frequency, new double[] { 91_500_000, 92_300_000, 105_100_000 });
  }

  [Fact]
  public async Task NoStations_Is409_AndTheFrequencyIsUnchanged()
  {
    await Tune(91_500_000);
    Found();

    Assert.Equal(409, await Status("up"));
    Assert.Equal(91_500_000, _source.CurrentFrequency.Hertz);
  }

  [Fact]
  public async Task RadioNotTheInput_Is400()
  {
    _active.Clear();

    Assert.Equal(400, await Status("up"));
  }

  [Fact]
  public async Task AnyOtherDirection_Is400() => Assert.Equal(400, await Status("sideways"));
}
