using Microsoft.Extensions.Logging;
using Radio.Core.Models.Audio;

namespace Radio.Core.Interfaces.Audio;

/// <summary>
/// The band change and the saved-station tune, as a contract (ARCH-3b). Infrastructure's
/// <c>RadioBandSwitcher</c> implements it by calling <c>RadioBandSwitch</c>, which holds the logic and
/// documents it; this interface exists so the encoder selectors in <c>Radio.Input</c> can use that
/// logic without a reference to <c>Radio.Infrastructure</c>.
/// </summary>
/// <remarks>
/// The two members mirror <c>RadioBandSwitch.SwitchAsync</c> and <c>RadioBandSwitch.TuneAsync</c>
/// parameter for parameter, the caller's logger included, so a Warning they write keeps the caller's
/// category, as it did when the selectors called the static class directly. ⚠ An ARCH-5 move candidate:
/// band switching belongs to <c>Radio.Tuner</c> in ADR-037's target shape, and this contract with it.
/// </remarks>
public interface IRadioBandSwitch
{
  /// <summary>
  /// Changes <paramref name="radio"/> to <paramref name="band"/> at that band's frequency from
  /// <paramref name="memory"/> (AUD-105): stops a running seek, remembers the outgoing band's frequency,
  /// tunes in the new band, and falls back to the band's clamp when nothing usable is remembered. The
  /// full contract is <c>RadioBandSwitch.SwitchAsync</c>'s.
  /// </summary>
  /// <returns>True when the tuner reports <paramref name="band"/> afterwards.</returns>
  Task<bool> SwitchAsync(
    IRadioControl radio,
    IRadioBandMemory memory,
    RadioBand band,
    ILogger logger,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Tunes <paramref name="radio"/> to a saved band and frequency, in that band (AUD-108). A frequency
  /// outside the band falls back to tuning by frequency, which lets the receiver choose the band; other
  /// tuner exceptions propagate. The full contract is <c>RadioBandSwitch.TuneAsync</c>'s.
  /// </summary>
  Task TuneAsync(
    IRadioControl radio,
    RadioBand band,
    Frequency frequency,
    ILogger logger,
    CancellationToken cancellationToken = default);
}
