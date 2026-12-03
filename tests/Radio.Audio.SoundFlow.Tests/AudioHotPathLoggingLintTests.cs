namespace Radio.Audio.SoundFlow.Tests;

/// <summary>
/// LOG-7: the engine's audio-thread bodies must not log, write to the console, read the wall clock, format messages,
/// or call the diagnostics emitters. What is forbidden, and what the lint cannot see, is in <see cref="HotPathLint"/>.
/// </summary>
/// <remarks>
/// ARCH-6 moved these three rows here from <c>Radio.Infrastructure.Tests</c>' class of the same name, which keeps the
/// Bluetooth native rows. Both classes call the one <see cref="HotPathLint"/>.
/// </remarks>
public class AudioHotPathLoggingLintTests
{
  // (file, method signature, whether the body may take a lock — e.g. a ring buffer's own lock)
  public static TheoryData<string, string, bool> HotPaths => new()
  {
    // LOG-7: the SoundFlow render callback and the per-buffer drift hook it calls. Both keep the ring
    // buffer's own lock (that is the data structure, not diagnostics). In Radio.Audio.SoundFlow since ARCH-5b.
    { "src/Radio.Audio.SoundFlow/BufferedSoundGenerator.cs", "protected override void GenerateAudio(Span<float> buffer, int channels)", true },
    { "src/Radio.Audio.SoundFlow/BufferedSoundGenerator.cs", "private void CompensateClockDrift(int channels)", true },
    { "src/Radio.Audio.SoundFlow/BufferedSoundGenerator.cs", "private void ApplyCrossfadeFloat(int startPos, int rampLength)", true },
  };

  [Theory]
  [MemberData(nameof(HotPaths))]
  public void HotPathBody_DoesNotLogOrReadTheWallClock(string relativePath, string signature, bool locksAllowed) =>
    HotPathLint.AssertBodyIsClean(relativePath, signature, locksAllowed);
}
