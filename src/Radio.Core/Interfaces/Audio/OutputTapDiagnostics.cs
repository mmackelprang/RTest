namespace Radio.Core.Interfaces.Audio;

/// <summary>
/// Diagnostic snapshot of the output tap state.
/// </summary>
/// <remarks>
/// ARCH-3c: moved here unchanged from <c>Radio.Infrastructure.Audio.SoundFlow</c> (it was declared in
/// <c>TappedOutputStream.cs</c>), so that the Cast outputs can log it without referencing the engine. An
/// <c>ARCH-5</c> move candidate, with <see cref="IOutputTapDiagnosticsSource"/>, to
/// <c>Radio.Audio.Abstractions</c>.
/// </remarks>
public struct OutputTapDiagnostics
{
  public long TotalBytesWritten { get; set; }
  public long TotalWriteCalls { get; set; }
  public DateTime LastWriteTime { get; set; }
  public int ActiveReaderCount { get; set; }
  public int BufferSize { get; set; }
  public int WritePosition { get; set; }
}
