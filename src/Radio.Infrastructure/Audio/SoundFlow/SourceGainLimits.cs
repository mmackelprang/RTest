namespace Radio.Infrastructure.Audio.SoundFlow;

/// <summary>
/// The range per-source gain is clamped to: a source's stored gain offset, its effective volume (base volume ×
/// gain offset × ducking multiplier), and, through the aliases below, the persisted per-source gain.
/// </summary>
/// <remarks>
/// It lives with the engine because <see cref="SoundFlowPlaybackService"/> applies it to every player and
/// component. <c>AudioPreferencePersistence.MinGain</c>/<c>MaxGain</c> in <c>Audio/Services</c> are aliases
/// of these constants, so the engine no longer reaches up into Services for them (ARCH-5a). Both are
/// <c>const</c>, so every use compiles to the same literal as before.
/// </remarks>
public static class SourceGainLimits
{
  /// <summary>Minimum gain multiplier (silence).</summary>
  public const float Min = 0.0f;

  /// <summary>
  /// Maximum gain multiplier: 5.0 (+14 dB), for sources that need significant boost. The
  /// <see cref="LimiterModifier"/> prevents clipping at the output stage.
  /// </summary>
  public const float Max = 5.0f;
}
