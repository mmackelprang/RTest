using RTLSDRCore.DSP;

namespace RTLSDRCore.Tests.FmWatchdog;

/// <summary>
/// AUD-109: <see cref="StereoFmDecoder.StereoDetected"/>, the pilot lock verdict that switches the stereo
/// matrix, reports <c>isStereo</c>, and feeds the FM acquisition watchdog (AUD-106). A synthetic composite
/// at 240 kHz is decoded in short chunks and the verdict is read after every chunk, over many seeds, not
/// at one instant. The same verdict through the whole receiver is in <see cref="StereoLockReceiverTests"/>.
/// </summary>
public class PilotLockTests
{
  private const int Rate = 240_000;
  private const int Block = 16_384;   // the receiver's IQ block (68 ms at 240 kS/s)
  private const int Blocks = 44;      // the watchdog's default 3 s window

  /// <summary>One reading of the verdict, taken after the chunk ending at sample <c>N</c>.</summary>
  private readonly record struct Reading(long N, bool Locked, float InPhase, float Strength, float Pll);

  /// <summary>Decodes <paramref name="samples"/> samples in chunks of <paramref name="chunk"/>, reading the verdict after each.</summary>
  private static List<Reading> Run(Func<long, float> composite, long samples = (long)Blocks * Block, int chunk = 1024,
    StereoFmDecoder? decoder = null, long start = 0)
  {
    decoder ??= new StereoFmDecoder(Rate);
    float[] input = new float[chunk];
    float[] output = new float[chunk * 2];
    List<Reading> readings = new();
    for (long n = start; n < start + samples; n += chunk)
    {
      for (int i = 0; i < chunk; i++)
      {
        input[i] = composite(n + i);
      }
      decoder.Decode(input, output);
      readings.Add(new Reading(n + chunk, decoder.StereoDetected, decoder.LockInPhase, decoder.LockStrength, decoder.PllFrequency));
    }
    return readings;
  }

  private static Func<long, float> Noise(double rms, int seed)
  {
    Random random = new(seed);
    return _ =>
    {
      double u1 = 1.0 - random.NextDouble();
      double u2 = random.NextDouble();
      return (float)(rms * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    };
  }

  /// <summary>A stereo composite: a pilot of <paramref name="pilot"/> (0.1 = 10 % deviation), a 1 kHz programme, and white noise.</summary>
  private static Func<long, float> Station(float pilot, double noiseRms = 0, int seed = 1)
  {
    Func<long, float> noise = noiseRms > 0 ? Noise(noiseRms, seed) : _ => 0f;
    return n => pilot * MathF.Sin(2 * MathF.PI * 19_000 * n / Rate) + 0.5f * MathF.Sin(2 * MathF.PI * 1_000 * n / Rate) + noise(n);
  }

  private static string Describe(Reading r) =>
    $"at {r.N} samples: in phase {r.InPhase:F4}, band energy {r.Strength:F4}, share {(r.Strength > 0 ? r.InPhase / r.Strength : 0):F3}, PLL {r.Pll:F1} Hz";

  [Theory]
  [InlineData(0.08f, 0.0)]   // 8 % pilot
  [InlineData(0.1f, 0.0)]    // 10 % pilot
  [InlineData(0.08f, 0.3)]   // 8 % pilot under composite noise
  public void ABroadcastPilot_IsLockedWithinTheFirstBlock_AndAtEveryReadingAfter(float pilot, double noiseRms)
  {
    var readings = Run(Station(pilot, noiseRms));

    Assert.All(readings.Where(r => r.N >= Block), r => Assert.True(r.Locked, Describe(r)));
  }

  [Theory]
  [InlineData(0.08f, 1.5708)]   // a quarter turn off the PLL's starting phase
  [InlineData(0.08f, 2.3562)]
  [InlineData(0.08f, 2.9416)]   // nearly opposite: the slowest pull-in
  [InlineData(0.08f, -1.5708)]
  [InlineData(0.1f, 2.9416)]
  public void ABroadcastPilot_AtAnyStartingPhase_LocksWithinSixBlocks_AndStaysLocked(float pilot, double phase)
  {
    // The test above starts the pilot nearly in phase with the PLL (its best case). The PLL's pull-in,
    // not the verdict's smoothing, sets how long a pilot that starts out of phase takes (AUD-109 review).
    Func<long, float> noise = Noise(0.3, 5);
    var readings = Run(n => pilot * MathF.Sin((float)(2 * Math.PI * 19_000 * n / Rate + phase))
      + 0.5f * MathF.Sin(2 * MathF.PI * 1_000 * n / Rate) + noise(n));

    int first = readings.FindIndex(r => r.Locked);
    Assert.True(first >= 0 && readings[first].N <= 6L * Block, first < 0 ? "never locked" : $"first locked at {readings[first].N} samples");
    Assert.All(readings.Skip(first), r => Assert.True(r.Locked, Describe(r)));
  }

  [Theory]
  [InlineData(0.5)]
  [InlineData(0.92)]   // an empty channel: phase steps uniform over ±π read ±1.6 on the WFM scale, RMS 0.92
  [InlineData(2.0)]
  [InlineData(4.0)]
  public void DiscriminatorNoise_IsNeverLocked_AtAnyReading_OverTenSeeds(double rms)
  {
    // Ten seeds of 3 s keep each case well under the 5 s test budget; the time constant was chosen on
    // a longer exploration (see StereoFmDecoder.LockTimeConstantSeconds).
    int locked = 0;
    float worstShare = 0;
    for (int seed = 1; seed <= 10; seed++)
    {
      var readings = Run(Noise(rms, seed));
      locked += readings.Count(r => r.Locked);
      worstShare = Math.Max(worstShare, readings.Where(r => r.Strength > 0).Max(r => r.InPhase / r.Strength));
      // The PLL's integrator barely moves on noise: it stays near 19 kHz, so its frequency cannot
      // tell noise from a pilot (the reason the verdict does not use it).
      Assert.All(readings, r => Assert.InRange(r.Pll, 18_990f, 19_010f));
    }

    Assert.True(locked == 0,
      $"{locked} readings locked at noise RMS {rms} (largest in-phase share {worstShare:F3}, acquire needs {StereoFmDecoder.AcquireCoherence})");
  }

  [Theory]
  [InlineData(0.5, 11)]
  [InlineData(0.55, 11)]
  [InlineData(0.55, 12)]
  public void AWeakStereoStation_LocksOnce_AndDoesNotFlap(double noiseRms, int seed)
  {
    // An 8 % pilot under enough noise that its in-phase share dips below the acquire value while
    // locked: the hysteresis keeps it locked. Read every 256 samples (~1 ms).
    var readings = Run(Station(0.08f, noiseRms, seed), chunk: 256);

    int acquisitions = 0;
    int releases = 0;
    for (int i = 0; i < readings.Count; i++)
    {
      bool before = i > 0 && readings[i - 1].Locked;
      if (readings[i].Locked && !before)
      {
        acquisitions++;
      }
      else if (!readings[i].Locked && before)
      {
        releases++;
      }
    }

    Assert.True(acquisitions == 1 && releases == 0,
      $"{acquisitions} acquisitions, {releases} releases in 3 s; lowest share while locked " +
      $"{readings.Where(r => r.Locked).Select(r => r.InPhase / r.Strength).DefaultIfEmpty(float.NaN).Min():F3}");
  }

  [Fact]
  public void AMonoProgramme_IsNeverLocked()
  {
    var readings = Run(n => 0.5f * MathF.Sin(2 * MathF.PI * 1_000 * n / Rate));

    Assert.All(readings, r => Assert.False(r.Locked, Describe(r)));
  }

  [Theory]
  [InlineData(0.0)]    // the pilot stops: a mono programme follows
  [InlineData(0.92)]   // the channel turns to noise
  public void ALock_IsReleasedWithinOneBlock_WhenThePilotGoesAway(double noiseRms)
  {
    StereoFmDecoder decoder = new(Rate);
    var before = Run(Station(0.1f), samples: 10L * Block, decoder: decoder);
    Assert.True(before[^1].Locked, Describe(before[^1]));

    Func<long, float> after = noiseRms > 0 ? Noise(noiseRms, 3) : n => 0.5f * MathF.Sin(2 * MathF.PI * 1_000 * n / Rate);
    var readings = Run(after, samples: 10L * Block, decoder: decoder, start: 10L * Block);

    Assert.All(readings.Where(r => r.N >= 11L * Block), r => Assert.False(r.Locked, Describe(r)));
  }
}
