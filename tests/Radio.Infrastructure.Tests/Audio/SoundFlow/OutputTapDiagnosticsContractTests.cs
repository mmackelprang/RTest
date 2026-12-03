using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.SoundFlow;

namespace Radio.Infrastructure.Tests.Audio.SoundFlow;

/// <summary>
/// ARCH-3c: <c>DirectCastStreamingService</c> logs the output tap's state when a stream starts, and each
/// reader's cursor for the first reads, by testing the engine and its reader for these two interfaces. It
/// used to test for the concrete <see cref="SoundFlowAudioEngine"/> and <c>TappedOutputStreamReader</c>.
/// Nothing else would notice if either type stopped implementing its interface: the lines would just stop
/// appearing. These pin that the production engine and the readers it hands out still qualify.
/// </summary>
public class OutputTapDiagnosticsContractTests
{
  [Fact]
  public void TheEngine_IsAnOutputTapDiagnosticsSource()
  {
    Assert.True(typeof(IOutputTapDiagnosticsSource).IsAssignableFrom(typeof(SoundFlowAudioEngine)));
  }

  [Fact]
  public void ATapReader_ReportsItsIdAndAvailableBytes()
  {
    using var tap = new TappedOutputStream(48000, 2, 5);

    using Stream reader = tap.CreateReader("direct-cast");

    var diagnostics = Assert.IsAssignableFrom<IOutputTapReaderDiagnostics>(reader);
    Assert.Equal("direct-cast", diagnostics.ReaderId);
    Assert.Equal(tap.GetAvailableForReader("direct-cast"), diagnostics.Available);
  }
}
