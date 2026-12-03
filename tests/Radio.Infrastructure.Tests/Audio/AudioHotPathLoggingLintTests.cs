using Radio.Audio.SoundFlow.Tests;

namespace Radio.Infrastructure.Tests.Audio;

/// <summary>
/// LOG-6 / LOG-8: the Bluetooth native audio-thread bodies listed here must not log, write to the console, read the
/// wall clock, format messages, or call the diagnostics emitters. Logging from them moved to timers (the BT capture
/// watchdog for OnProcess). Entries marked lock-free must also not take a lock. What is forbidden, and what the lint
/// cannot see, is in <see cref="HotPathLint"/>.
/// </summary>
/// <remarks>
/// ARCH-6 moved the engine's three rows (<c>BufferedSoundGenerator</c>, LOG-7) to
/// <c>Radio.Audio.SoundFlow.Tests</c>' class of the same name. Both classes call the one <see cref="HotPathLint"/>,
/// which lives in that project and is compiled in here by link.
/// </remarks>
public class AudioHotPathLoggingLintTests
{
  // (file, method signature, whether the body may take a lock — e.g. a ring buffer's own lock)
  public static TheoryData<string, string, bool> HotPaths => new()
  {
    { "src/Radio.Infrastructure/Platform/Bluetooth/Native/PipeWireNativeStream.cs", "private static void OnProcess(IntPtr userData)", false },
    { "src/Radio.Infrastructure/Platform/Bluetooth/Native/OnProcessStatsWindow.cs", "public void RecordCallback(double intervalMs)", false },
    { "src/Radio.Infrastructure/Platform/Bluetooth/Native/OnProcessStatsWindow.cs", "public void RecordExecution(double executionMs)", false },
    { "src/Radio.Infrastructure/Platform/Bluetooth/Native/OnProcessStatsWindow.cs", "public void RecordRealtimeResult(bool applied, int errno, int priority)", false },
    // LOG-8: called from OnProcess for every buffer when the input resampler is on (the default).
    { "src/Radio.Infrastructure/Platform/Bluetooth/Native/SrcVariableResampler.cs", "public unsafe int Process(ReadOnlySpan<float> input, Span<float> output)", false },
  };

  [Theory]
  [MemberData(nameof(HotPaths))]
  public void HotPathBody_DoesNotLogOrReadTheWallClock(string relativePath, string signature, bool locksAllowed) =>
    HotPathLint.AssertBodyIsClean(relativePath, signature, locksAllowed);
}
