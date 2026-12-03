namespace Radio.Core.Interfaces.Audio;

/// <summary>
/// An audio output that holds a connection to a remote device and can close it, beyond what
/// <see cref="IAudioOutput.StopAsync"/> does.
/// </summary>
/// <remarks>
/// ARCH-5b: <c>SoundFlowAudioEngine.TearDownCastOutputAsync</c> calls this on its Cast output after stopping
/// it. It used to test the output for the concrete <c>GoogleCastOutput</c>, which made the engine reference
/// <c>Radio.Audio.Cast</c>; it tests for this interface instead, so the engine project does not. At ARCH-5b
/// only <c>GoogleCastOutput</c> implements it (with its existing public method), so the test matched exactly the
/// outputs it matched before. A second implementer attached as the Cast output would be disconnected too.
/// An <c>ARCH-5</c> move candidate, to <c>Radio.Audio.Abstractions</c>.
/// </remarks>
public interface IDisconnectableAudioOutput
{
  /// <summary>
  /// Closes this output's connection to its device.
  /// </summary>
  /// <param name="automaticAttempt">
  /// True when an automatic tear-down (the Cast reconnect watcher's, AUD-37) is the caller; the
  /// implementation may log a failure at a lower level. It still throws it.
  /// </param>
  /// <param name="cancellationToken">Cancellation token.</param>
  /// <returns>A task representing the async operation.</returns>
  Task DisconnectAsync(bool automaticAttempt, CancellationToken cancellationToken);
}
