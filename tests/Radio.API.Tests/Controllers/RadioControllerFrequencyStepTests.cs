using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.API.Controllers;
using Radio.API.Models;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Sources.Primary;
using RTLSDRCore.Hardware;

namespace Radio.API.Tests.Controllers;

/// <summary>
/// AUD-95: <c>POST api/radio/frequency</c> without a band (the control panel's and Radio page's
/// direct entry) lets the receiver infer the band. Crossing into another band gives that band's
/// default step; inside the band the user's step is kept. Over a real
/// <see cref="SDRRadioAudioSource"/> and <c>RadioReceiver</c>, so the band inference is the real one.
/// </summary>
public class RadioControllerFrequencyStepTests
{
  private readonly RadioController _controller;

  public RadioControllerFrequencyStepTests()
  {
    Mock<ISdrDevice> device = new();
    device.Setup(d => d.DeviceInfo).Returns(new RTLSDRCore.Models.DeviceInfo
    {
      Name = "Mock RTL-SDR Device",
      Type = RTLSDRCore.Enums.DeviceType.Mock,
      IsAvailable = true,
      MinFrequencyHz = 24_000_000,
      MaxFrequencyHz = 1_766_000_000,
    });
    device.Setup(d => d.IsOpen).Returns(true);
    device.Setup(d => d.SetFrequency(It.IsAny<long>())).Returns(true);
    device.Setup(d => d.SetSampleRate(It.IsAny<int>())).Returns(true);

    Mock<IOptionsMonitor<RadioOptions>> options = new();
    options.Setup(o => o.CurrentValue).Returns(new RadioOptions());
    SDRRadioAudioSource source = new(
      NullLogger<SDRRadioAudioSource>.Instance, new RTLSDRCore.RadioReceiver(device.Object), options.Object);

    Mock<IMasterMixer> mixer = new();
    mixer.Setup(m => m.GetActiveSources()).Returns(new IAudioSource[] { source });
    Mock<IAudioEngine> engine = new();
    engine.Setup(e => e.GetMasterMixer()).Returns(mixer.Object);
    _controller = new RadioController(
      NullLogger<RadioController>.Instance, engine.Object, Mock.Of<IRadioPresetService>(), Mock.Of<IRadioFactory>(),
      Mock.Of<IRadioBandMemory>());
  }

  private static RadioStateDto Ok200(ActionResult<RadioStateDto> result) =>
    Assert.IsType<RadioStateDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

  private async Task<RadioStateDto> Tune(long hz, string? band = null) =>
    Ok200(await _controller.SetFrequency(new SetFrequencyRequest { Frequency = hz, Band = band }));

  private async Task<RadioStateDto> Step(long hz) =>
    Ok200(await _controller.SetFrequencyStep(new SetFrequencyStepRequest { Step = hz }));

  [Fact]
  public async Task WbThenAnFmFrequencyWithoutABand_ReportsFmsStep()
  {
    RadioStateDto wb = await Tune(162_400_000, "WB");
    Assert.Equal("WB", wb.Band);
    Assert.Equal(25_000, wb.Step);

    RadioStateDto fm = await Tune(101_500_000);

    Assert.Equal("FM", fm.Band);
    Assert.Equal(101_500_000, fm.Frequency);
    Assert.Equal(100_000, fm.Step);
  }

  [Fact]
  public async Task FmWithA200kHzStep_ThenAnotherFmFrequencyWithoutABand_Keeps200kHz()
  {
    await Tune(101_100_000, "FM");
    Assert.Equal(200_000, (await Step(200_000)).Step);

    RadioStateDto fm = await Tune(97_700_000);

    Assert.Equal("FM", fm.Band);
    Assert.Equal(97_700_000, fm.Frequency);
    Assert.Equal(200_000, fm.Step);
  }
}
