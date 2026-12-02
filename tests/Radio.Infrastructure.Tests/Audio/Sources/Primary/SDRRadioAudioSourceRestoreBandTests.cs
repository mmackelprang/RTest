using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Radio.Configuration.Abstractions;
using Radio.Configuration.Models;
using Radio.Core.Configuration;
using Radio.Infrastructure.Audio.Sources.Primary;
using RTLSDRCore;
using RTLSDRCore.Enums;
using Xunit;

namespace Radio.Infrastructure.Tests.Audio.Sources.Primary;

/// <summary>
/// AUD-108: the start-up restore comes back on the saved band, not the first band containing the
/// saved frequency. It used to set the band and then the frequency, and the second call infers the
/// band from the frequency (edges included), so a box saved on AIR at 108 MHz (FM's top edge) or on
/// VHF at 101.1 MHz came back on FM. Over a real <see cref="SDRRadioAudioSource"/> and
/// <see cref="RadioReceiver"/> on the mock device, never started, so nothing streams.
/// </summary>
public sealed class SDRRadioAudioSourceRestoreBandTests : IDisposable
{
  private readonly RadioReceiver _receiver = RadioReceiver.CreateWithMockDevice();
  private readonly Mock<ILogger<SDRRadioAudioSource>> _logger = new();

  public void Dispose() => _receiver.Dispose();

  private SDRRadioAudioSource CreateSource(Dictionary<string, string> saved)
  {
    _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
    Mock<IOptionsMonitor<RadioOptions>> options = new();
    options.Setup(o => o.CurrentValue).Returns(new RadioOptions());

    Mock<IConfigurationStore> store = new();
    store
      .Setup(s => s.GetEntryAsync(It.IsAny<string>(), It.IsAny<ConfigurationReadMode>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync((string key, ConfigurationReadMode _, CancellationToken _) =>
        saved.TryGetValue(key, out string? v) ? new ConfigurationEntry { Key = key, Value = v } : null);
    Mock<IConfigurationManager> manager = new();
    manager.Setup(m => m.CurrentStoreType).Returns(ConfigurationStoreType.Sqlite);
    manager.Setup(m => m.GetStoreAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(store.Object);

    return new SDRRadioAudioSource(_logger.Object, _receiver, options.Object, configurationManager: manager.Object);
  }

  private static Dictionary<string, string> Saved(string? band, long frequencyHz, long? stepHz)
  {
    Dictionary<string, string> values = new()
    {
      ["Radio:LastFrequency"] = frequencyHz.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
    if (band is not null)
    {
      values["Radio:LastBand"] = band;
    }
    if (stepHz is { } step)
    {
      values["Radio:LastFrequencyStep"] = step.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    return values;
  }

  // The restore is private and runs on the source's first play, which needs an audio engine; it is
  // invoked directly here, as SDRRadioAudioSourceStepValidationTests does.
  private static Task RestoreAsync(SDRRadioAudioSource source) =>
    (Task)typeof(SDRRadioAudioSource)
      .GetMethod("RestorePersistedRadioPreferencesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
      .Invoke(source, new object[] { CancellationToken.None })!;

  private int Warnings() => _logger.Invocations.Count(i =>
    i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] == LogLevel.Warning);

  [Theory]
  [InlineData("AIR", BandType.Aircraft, 108_000_000L)]  // the dossier's case: FM's top edge
  [InlineData("VHF", BandType.VHF, 101_100_000L)]       // the dossier's case: inside FM
  [InlineData("VHF", BandType.VHF, 121_500_000L)]       // inside AIR
  [InlineData("VHF", BandType.VHF, 162_550_000L)]       // inside WB
  [InlineData("VHF", BandType.VHF, 30_000_000L)]        // VHF's bottom edge is SW's top edge
  [InlineData("WB", BandType.Weather, 162_550_000L)]
  [InlineData("FM", BandType.FM, 101_100_000L)]
  public async Task Restore_ComesBackOnTheSavedBand_NotTheFirstBandContainingTheFrequency(
    string band, BandType expected, long hz)
  {
    SDRRadioAudioSource source = CreateSource(Saved(band, hz, stepHz: null));

    await RestoreAsync(source);

    Assert.Equal(expected, _receiver.CurrentBand.Type);
    Assert.Equal(hz, _receiver.CurrentFrequency);
    Assert.Equal(0, Warnings());
  }

  [Theory]
  [InlineData("AIR", 108_000_000L, 8_333L)]    // not one of FM's steps: the old restore warned and reset it
  [InlineData("VHF", 101_100_000L, 12_500L)]
  public async Task Restore_ASavedStepTheRestoredBandAllows_IsRestored(string band, long hz, long stepHz)
  {
    // The step restore (IsAllowedStep) checks the band the receiver is on after the tune, so it now
    // checks the saved band, not FM.
    SDRRadioAudioSource source = CreateSource(Saved(band, hz, stepHz));

    await RestoreAsync(source);

    Assert.Equal(stepHz, source.FrequencyStep.Hertz);
    Assert.Equal(0, Warnings());
  }

  [Fact]
  public async Task Restore_ASavedStepTheRestoredBandDoesNotAllow_StillFallsBackToItsDefault()
  {
    SDRRadioAudioSource source = CreateSource(Saved("AIR", 108_000_000, 100_000));  // FM's step on AIR

    await RestoreAsync(source);

    Assert.Equal(BandType.Aircraft, _receiver.CurrentBand.Type);
    Assert.Equal(25_000, source.FrequencyStep.Hertz);
    Assert.Equal(1, Warnings());
  }

  [Fact]
  public async Task Restore_AFrequencyOutsideTheSavedBand_StillTunesTheFrequency()
  {
    // A custom band reports as FM, so the preferences loop can save FM with a frequency outside FM.
    // The restore tunes the frequency, as it did before AUD-108, and warns once.
    SDRRadioAudioSource source = CreateSource(Saved("FM", 145_000_000, 12_500));

    await RestoreAsync(source);

    Assert.Equal(145_000_000, _receiver.CurrentFrequency);
    Assert.Equal(BandType.VHF, _receiver.CurrentBand.Type);
    Assert.Equal(12_500, source.FrequencyStep.Hertz);
    Assert.Equal(1, Warnings());
  }

  [Fact]
  public async Task Restore_WithNoSavedBand_TunesTheFrequencyAlone()
  {
    SDRRadioAudioSource source = CreateSource(Saved(band: null, 121_500_000, stepHz: null));

    await RestoreAsync(source);

    Assert.Equal(BandType.Aircraft, _receiver.CurrentBand.Type);
    Assert.Equal(121_500_000, _receiver.CurrentFrequency);
  }
}
