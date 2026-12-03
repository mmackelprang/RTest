namespace Radio.Core.Interfaces.Audio;

/// <summary>
/// An audio engine that can report the state of its output tap, the ring buffer that
/// <see cref="IAudioEngine.CreateStreamReader"/> readers are cut from.
/// </summary>
/// <remarks>
/// ARCH-3c: <c>DirectCastStreamingService</c> logs this when it starts a stream. It used to test the
/// engine for the concrete <c>SoundFlowAudioEngine</c>, which kept the Cast outputs inside Infrastructure;
/// this is the one member of the engine that log line needs, and the engine implements it. Diagnostics
/// only: nothing on the audio path reads it. An <c>ARCH-5</c> move candidate, to
/// <c>Radio.Audio.Abstractions</c>.
/// </remarks>
public interface IOutputTapDiagnosticsSource
{
  /// <summary>
  /// Gets a snapshot of the output tap, or <see langword="null"/> when the engine has no tap (not yet
  /// initialized, or disposed).
  /// </summary>
  OutputTapDiagnostics? GetOutputTapDiagnostics();
}

/// <summary>
/// A stream returned by <see cref="IAudioEngine.CreateStreamReader"/> that can report its own read
/// cursor.
/// </summary>
/// <remarks>
/// ARCH-3c: the counterpart of <see cref="IOutputTapDiagnosticsSource"/> for one reader.
/// <c>DirectCastStreamingService</c> logs both when a stream starts, and <see cref="Available"/> (at Debug)
/// after each read within the first five chunks. It used to test the stream for Infrastructure's internal
/// <c>TappedOutputStreamReader</c>, which implements this. Diagnostics only. An <c>ARCH-5</c> move candidate, to
/// <c>Radio.Audio.Abstractions</c>.
/// </remarks>
public interface IOutputTapReaderDiagnostics
{
  /// <summary>Gets the identifier the reader was created with.</summary>
  string ReaderId { get; }

  /// <summary>Gets the number of bytes available to this reader.</summary>
  int Available { get; }
}
