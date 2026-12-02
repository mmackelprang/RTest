using RTLSDRCore.Enums;
using RTLSDRCore.Tests.AmChain;

namespace RTLSDRCore.Tests.FmWatchdog;

/// <summary>
/// AUD-109 through the whole <see cref="RadioReceiver"/>: synthetic RF from a fake device, one block at a
/// time (<see cref="ReceiverHarness"/>), with <see cref="RadioReceiver.StereoDetected"/> (what
/// <c>isStereo</c> reports) read after every block. Counted, not timed.
/// </summary>
public class StereoLockReceiverTests
{
  private const long FmHz = 99_500_000;
  private const long EmptyHz = 101_100_000;   // 1.6 MHz away: outside the 240 kHz capture, so noise only
  private const int BlocksRead = 20;

  private static Transmitter StereoStation => new(FmHz, 0.5f, ToneHz: 1_000, FmDeviationHz: 50_000, PilotDeviationHz: 7_500);

  private static Transmitter MonoStation => new(FmHz, 0.5f, ToneHz: 1_000, FmDeviationHz: 50_000);

  /// <summary>Starts a receiver on <paramref name="frequencyHz"/>, runs <see cref="BlocksRead"/> blocks, and returns the verdict after each.</summary>
  private static bool[] Run(SyntheticRf rf, long frequencyHz, out float signal)
  {
    using ReceiverHarness harness = new(rf, BandType.FM, frequencyHz);
    bool[] verdicts = new bool[BlocksRead];
    for (int b = 0; b < BlocksRead; b++)
    {
      harness.Run(1);
      verdicts[b] = harness.Receiver.StereoDetected;
    }
    signal = harness.Receiver.SignalStrength;
    return verdicts;
  }

  [Theory]
  [InlineData(0.3f)]
  [InlineData(0.5f)]
  [InlineData(1.0f)]
  public void AnEmptyChannel_IsNeverStereo(float noiseRms)
  {
    SyntheticRf rf = new() { NoiseRms = noiseRms };

    bool[] verdicts = Run(rf, FmHz, out float signal);

    // Above the default squelch (0.1), so every block is demodulated and judged, as on the box.
    Assert.True(signal > 0.1f, $"signal {signal:F2} is squelched; the test would judge nothing");
    Assert.All(verdicts, Assert.False);
  }

  [Theory]
  [InlineData(0f)]
  [InlineData(0.3f)]
  public void AMonoStation_IsNeverStereo(float noiseRms)
  {
    SyntheticRf rf = new() { NoiseRms = noiseRms };
    rf.Transmitters.Add(MonoStation);

    Assert.All(Run(rf, FmHz, out _), Assert.False);
  }

  [Theory]
  [InlineData(0f)]
  [InlineData(0.3f)]   // weaker: carrier 0.5 under noise 0.3
  public void AStereoStation_IsStereoFromTheFirstBlock(float noiseRms)
  {
    // SyntheticRf's pilot starts nearly in phase with a new decoder's PLL, its fastest case; pilots
    // that start out of phase take up to six blocks (PilotLockTests).
    SyntheticRf rf = new() { NoiseRms = noiseRms };
    rf.Transmitters.Add(StereoStation);

    Assert.All(Run(rf, FmHz, out _), Assert.True);
  }

  [Fact]
  public void RetuningFromAStereoStationToAnEmptyChannel_DropsStereoWithinOneBlock()
  {
    SyntheticRf rf = new() { NoiseRms = 0.3f };
    rf.Transmitters.Add(StereoStation);
    using ReceiverHarness harness = new(rf, BandType.FM, FmHz);
    harness.Run(4);
    Assert.True(harness.Receiver.StereoDetected);

    Assert.True(harness.Receiver.SetFrequency(EmptyHz));
    for (int b = 0; b < 10; b++)
    {
      harness.Run(1);
      Assert.False(harness.Receiver.StereoDetected, $"still stereo {b + 1} block(s) after the retune");
    }
  }
}
