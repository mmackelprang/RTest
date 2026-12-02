using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.API.Controllers;
using Radio.API.Models;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Sources.Primary;
using RTLSDRCore.Hardware;

namespace Radio.API.Tests.Controllers;

/// <summary>
/// AUD-108: <c>POST api/radio/presets/{id}/load</c> recalls a preset onto the preset's own band.
/// It used to set the band and then the frequency, and the second call infers the band from the
/// frequency (the first band containing it, edges included), so a VHF preset at 101.1 MHz recalled
/// onto FM and an AIR preset at 108 MHz (FM's top edge) did too. Over a real
/// <see cref="SDRRadioAudioSource"/> and <c>RadioReceiver</c>, as <see cref="RadioControllerBandMemoryTests"/>.
/// </summary>
public class RadioControllerPresetRecallTests
{
  private readonly Mock<ISdrDevice> _device = new();
  private readonly Mock<IRadioPresetService> _presets = new();
  private readonly RadioController _controller;

  public RadioControllerPresetRecallTests()
  {
    _device.Setup(d => d.DeviceInfo).Returns(new RTLSDRCore.Models.DeviceInfo
    {
      Name = "NESDR SMArt v5",
      Type = RTLSDRCore.Enums.DeviceType.Mock,
      IsAvailable = true,
      MinFrequencyHz = 100_000,
      MaxFrequencyHz = 1_766_000_000,
    });
    _device.Setup(d => d.IsOpen).Returns(true);
    _device.Setup(d => d.SupportsHfDirectSampling).Returns(true);
    bool hfMode = false;
    _device.Setup(d => d.IsHfMode).Returns(() => hfMode);
    _device.Setup(d => d.SetHfMode(It.IsAny<bool>()))
      .Callback<bool>(on => hfMode = on)
      .Returns(true);
    _device.Setup(d => d.SetFrequency(It.IsAny<long>())).Returns(true);
    _device.Setup(d => d.SetSampleRate(It.IsAny<int>())).Returns(true);

    Mock<IOptionsMonitor<RadioOptions>> options = new();
    options.Setup(o => o.CurrentValue).Returns(new RadioOptions());
    SDRRadioAudioSource source = new(
      NullLogger<SDRRadioAudioSource>.Instance, new RTLSDRCore.RadioReceiver(_device.Object), options.Object);

    Mock<IMasterMixer> mixer = new();
    mixer.Setup(m => m.GetActiveSources()).Returns(new IAudioSource[] { source });
    Mock<IAudioEngine> engine = new();
    engine.Setup(e => e.GetMasterMixer()).Returns(mixer.Object);
    _controller = new RadioController(
      NullLogger<RadioController>.Instance, engine.Object, _presets.Object, Mock.Of<IRadioFactory>(),
      Mock.Of<IRadioBandMemory>());
  }

  private static RadioStateDto Ok200(ActionResult<RadioStateDto> result) =>
    Assert.IsType<RadioStateDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

  private async Task Tune(long hz) =>
    Ok200(await _controller.SetFrequency(new SetFrequencyRequest { Frequency = hz }));

  private async Task<RadioStateDto> Load(RadioBand band, long hz)
  {
    RadioPreset preset = new() { Id = "p1", Name = "Preset", Band = band, Frequency = hz };
    _presets.Setup(p => p.GetPresetByIdAsync("p1", It.IsAny<CancellationToken>())).ReturnsAsync(preset);
    return Ok200(await _controller.LoadPreset("p1"));
  }

  [Theory]
  [InlineData(RadioBand.VHF, 101_100_000L)]   // the dossier's case: inside FM
  [InlineData(RadioBand.AIR, 108_000_000L)]   // AIR's bottom edge is FM's top edge
  [InlineData(RadioBand.VHF, 121_500_000L)]   // inside AIR
  [InlineData(RadioBand.VHF, 162_550_000L)]   // inside WB
  [InlineData(RadioBand.VHF, 30_000_000L)]    // VHF's bottom edge is SW's top edge
  [InlineData(RadioBand.WB, 162_550_000L)]
  [InlineData(RadioBand.FM, 101_100_000L)]
  public async Task APresetWhoseFrequencyIsAlsoInAnotherBand_RecallsOntoItsOwnBand(RadioBand band, long hz)
  {
    await Tune(97_745_000);

    RadioStateDto state = await Load(band, hz);

    Assert.Equal(band.ToString(), state.Band);
    Assert.Equal(hz, state.Frequency);
  }

  [Fact]
  public async Task AVhfPresetRecalledFromFm_GetsVhfsDefaultStep()
  {
    await Tune(97_745_000);

    RadioStateDto state = await Load(RadioBand.VHF, 101_100_000);

    Assert.Equal(RTLSDRCore.Bands.BandPresets.GetBand(RTLSDRCore.Enums.BandType.VHF).DefaultStepHz, state.Step);
  }

  [Fact]
  public async Task APresetWhoseFrequencyIsOutsideItsBand_StillTunesTheFrequency()
  {
    // A custom band reports as FM, so a station saved there can carry FM with a frequency outside
    // FM. The recall tunes the frequency, as it did before AUD-108, rather than FM's clamp.
    await Tune(97_745_000);

    RadioStateDto state = await Load(RadioBand.FM, 145_000_000);

    Assert.Equal(145_000_000, state.Frequency);
    Assert.Equal("VHF", state.Band);
  }
}
