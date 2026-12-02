using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.Core.Configuration;
using Radio.Core.Exceptions;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.Audio.Sources.Primary;
using RTLSDRCore;
using RTLSDRCore.Bands;
using RTLSDRCore.Enums;
using RTLSDRCore.Hardware;
using Xunit;

namespace Radio.Infrastructure.Tests.Audio.Sources.Primary;

/// <summary>
/// AUD-95: a frequency-only tune (<see cref="SDRRadioAudioSource.SetFrequencyAsync"/>) lets the
/// receiver infer the band from the frequency. When that changes the band, the step becomes the new
/// band's default; inside the band, a step the user chose is kept. Over the real
/// <see cref="RadioReceiver"/> on a mocked device, so the band inference is the real one.
/// </summary>
public class SDRRadioAudioSourceFrequencyTuneStepTests
{
  private readonly Mock<ISdrDevice> _device = new();
  private readonly RadioReceiver _receiver;
  private readonly SDRRadioAudioSource _source;

  public SDRRadioAudioSourceFrequencyTuneStepTests()
  {
    _device.Setup(d => d.DeviceInfo).Returns(new RTLSDRCore.Models.DeviceInfo
    {
      Name = "Mock RTL-SDR Device",
      Type = DeviceType.Mock,
      IsAvailable = true,
      MinFrequencyHz = 24_000_000,
      MaxFrequencyHz = 1_766_000_000,
    });
    _device.Setup(d => d.IsOpen).Returns(true);
    _device.Setup(d => d.SetFrequency(It.IsAny<long>())).Returns(true);
    _device.Setup(d => d.SetSampleRate(It.IsAny<int>())).Returns(true);
    _receiver = new RadioReceiver(_device.Object);

    Mock<IOptionsMonitor<RadioOptions>> options = new();
    options.Setup(o => o.CurrentValue).Returns(new RadioOptions());
    _source = new SDRRadioAudioSource(NullLogger<SDRRadioAudioSource>.Instance, _receiver, options.Object, null, null, null);
  }

  private static long DefaultStep(BandType band) => BandPresets.GetBand(band).DefaultStepHz;

  /// <summary>Puts the source on WB at its own 25 kHz step, as tapping WB does.</summary>
  private async Task OnWeatherAsync()
  {
    await _source.TuneInBandAsync(RadioBand.WB, new Frequency(162_400_000));
    Assert.Equal(25_000, _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task WbThenAnFmFrequency_TakesFmsDefaultStep()
  {
    // The dossier's box measurement: band FM, step 25000.
    await OnWeatherAsync();

    await _source.SetFrequencyAsync(new Frequency(101_500_000));

    Assert.Equal(BandType.FM, _receiver.CurrentBand.Type);
    Assert.Equal(100_000, _source.FrequencyStep.Hertz);
    Assert.Equal(DefaultStep(BandType.FM), _source.FrequencyStep.Hertz);

    // Stepping now moves by FM's step, not WB's 25 kHz.
    await _source.StepFrequencyUpAsync();
    Assert.Equal(101_600_000, _receiver.CurrentFrequency);
  }

  [Fact]
  public async Task FmWithAUserStep_ThenAnotherFmFrequency_KeepsTheUsersStep()
  {
    await _source.TuneInBandAsync(RadioBand.FM, new Frequency(101_100_000));
    await _source.SetFrequencyStepAsync(new Frequency(200_000));

    await _source.SetFrequencyAsync(new Frequency(97_700_000));

    Assert.Equal(BandType.FM, _receiver.CurrentBand.Type);
    Assert.Equal(97_700_000, _receiver.CurrentFrequency);
    Assert.Equal(200_000, _source.FrequencyStep.Hertz);
  }

  [Theory]
  [InlineData(121_500_000L, BandType.Aircraft)]
  [InlineData(146_520_000L, BandType.VHF)]
  [InlineData(162_550_000L, BandType.Weather)]
  public async Task FmWithAUserStep_ThenAFrequencyInAnotherBand_TakesThatBandsDefault(long hz, BandType expected)
  {
    await _source.TuneInBandAsync(RadioBand.FM, new Frequency(101_100_000));
    await _source.SetFrequencyStepAsync(new Frequency(200_000));

    await _source.SetFrequencyAsync(new Frequency(hz));

    Assert.Equal(expected, _receiver.CurrentBand.Type);
    Assert.Equal(DefaultStep(expected), _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task AFrequencyInNoBandAndOutsideTheDevice_ThrowsAndKeepsTheStep()
  {
    await _source.TuneInBandAsync(RadioBand.FM, new Frequency(101_100_000));
    await _source.SetFrequencyStepAsync(new Frequency(200_000));

    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
      _source.SetFrequencyAsync(new Frequency(2_000_000_000)));

    Assert.Equal(BandType.FM, _receiver.CurrentBand.Type);
    Assert.Equal(200_000, _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task CustomBandToCustomBand_KeepsTheStep()
  {
    // Every frequency outside the presets gets a new custom band; the type is the same, so the
    // band has not changed for the step's purposes. Leaving FM for the first one has.
    await _source.TuneInBandAsync(RadioBand.FM, new Frequency(101_100_000));

    await _source.SetFrequencyAsync(new Frequency(446_000_000));
    Assert.Equal(BandType.Custom, _receiver.CurrentBand.Type);
    Assert.Equal(_receiver.CurrentBand.DefaultStepHz, _source.FrequencyStep.Hertz);

    await _source.SetFrequencyStepAsync(new Frequency(6_250)); // a custom band lists no steps
    await _source.SetFrequencyAsync(new Frequency(462_562_500));

    Assert.Equal(BandType.Custom, _receiver.CurrentBand.Type);
    Assert.Equal(6_250, _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task ARefusedTuneThatStillChangedTheBand_StillTakesTheNewBandsStep()
  {
    await OnWeatherAsync();
    // The receiver records the band, then fails to restart streaming: Refused, on the new band.
    _device.Setup(d => d.IsStreaming).Returns(true);
    _device.Setup(d => d.StartStreaming()).Returns(false);

    await Assert.ThrowsAsync<TunerRefusedException>(() =>
      _source.SetFrequencyAsync(new Frequency(101_500_000)));

    Assert.Equal(BandType.FM, _receiver.CurrentBand.Type);
    Assert.Equal(DefaultStep(BandType.FM), _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task SameBand_WithAStepTheBandDoesNotAllow_TakesTheBandsDefault()
  {
    // The AUD-105 review's clause: the constructor's step is FM's (RadioOptions.DefaultFMStepMHz)
    // whatever band the receiver is on, and 100 kHz is not one of WB's steps.
    _receiver.SetBand(BandType.Weather, 162_400_000);
    Assert.Equal(100_000, _source.FrequencyStep.Hertz);

    await _source.SetFrequencyAsync(new Frequency(162_475_000));

    Assert.Equal(BandType.Weather, _receiver.CurrentBand.Type);
    Assert.Equal(DefaultStep(BandType.Weather), _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task ARefusedInBandTuneThatStillChangedTheBand_StillTakesTheNewBandsStep()
  {
    await OnWeatherAsync();
    _device.Setup(d => d.IsStreaming).Returns(true);
    _device.Setup(d => d.StartStreaming()).Returns(false);

    await Assert.ThrowsAsync<TunerRefusedException>(() =>
      _source.TuneInBandAsync(RadioBand.FM, new Frequency(101_500_000)));

    Assert.Equal(BandType.FM, _receiver.CurrentBand.Type);
    Assert.Equal(DefaultStep(BandType.FM), _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task ARefusedBandSwitchThatStillChangedTheBand_StillTakesTheNewBandsStep()
  {
    await OnWeatherAsync();
    _device.Setup(d => d.IsStreaming).Returns(true);
    _device.Setup(d => d.StartStreaming()).Returns(false);

    await Assert.ThrowsAsync<TunerRefusedException>(() => _source.SetBandAsync(RadioBand.FM));

    Assert.Equal(BandType.FM, _receiver.CurrentBand.Type);
    Assert.Equal(DefaultStep(BandType.FM), _source.FrequencyStep.Hertz);
  }

  [Fact]
  public async Task Aud108Fallback_ASavedFrequencyOutsideItsBand_EndsOnTheTunedBandsStep()
  {
    // RadioBandSwitch.TuneAsync falls back to SetBandAsync + SetFrequencyAsync when the saved
    // frequency is outside the saved band. SetBandAsync gives FM's step; the frequency then lands
    // on AIR, whose step the source must end on.
    await OnWeatherAsync();

    await RadioBandSwitch.TuneAsync(_source, RadioBand.FM, new Frequency(121_500_000), NullLogger.Instance);

    Assert.Equal(BandType.Aircraft, _receiver.CurrentBand.Type);
    Assert.Equal(121_500_000, _receiver.CurrentFrequency);
    Assert.Equal(DefaultStep(BandType.Aircraft), _source.FrequencyStep.Hertz);
  }
}
