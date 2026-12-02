using Microsoft.Extensions.Logging;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;

namespace Radio.Infrastructure.Audio.Services;

/// <summary>
/// <see cref="IRadioBandSwitch"/> over <see cref="RadioBandSwitch"/> (ARCH-3b). Each member forwards its
/// arguments unchanged, so the behaviour, the exceptions and the logger are the static class's.
/// Stateless; registered as a singleton by <c>AddSoundFlowAudio</c>.
/// </summary>
public sealed class RadioBandSwitcher : IRadioBandSwitch
{
  /// <inheritdoc />
  public Task<bool> SwitchAsync(
    IRadioControl radio,
    IRadioBandMemory memory,
    RadioBand band,
    ILogger logger,
    CancellationToken cancellationToken = default) =>
    RadioBandSwitch.SwitchAsync(radio, memory, band, logger, cancellationToken);

  /// <inheritdoc />
  public Task TuneAsync(
    IRadioControl radio,
    RadioBand band,
    Frequency frequency,
    ILogger logger,
    CancellationToken cancellationToken = default) =>
    RadioBandSwitch.TuneAsync(radio, band, frequency, logger, cancellationToken);
}
