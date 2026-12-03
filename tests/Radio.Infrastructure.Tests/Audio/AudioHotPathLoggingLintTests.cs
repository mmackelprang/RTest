using System.Text.RegularExpressions;

namespace Radio.Infrastructure.Tests.Audio;

/// <summary>
/// LOG-6 / LOG-7 / LOG-8: the audio-thread bodies listed here must not log, write to the console, read the wall clock,
/// format messages, or call the diagnostics emitters. Logging from them moved to timers (the BT capture
/// watchdog for OnProcess). Entries marked lock-free must also not take a lock.
/// </summary>
/// <remarks>
/// <para>
/// A source scan rather than a behavioural test, because the most important of these callbacks
/// (<c>PipeWireNativeStream.OnProcess</c>) cannot run without a PipeWire daemon. If this test fails,
/// the fix is to record into a field and emit from a timer — not to widen the allowed patterns.
/// </para>
/// <para>
/// ⚠ What it cannot see: calls <em>out</em> of these bodies. OnProcess calls
/// <c>BufferedSoundGenerator.AddSamples</c> (which takes the ring-buffer lock — not listed) and
/// <c>SrcVariableResampler.Process</c> (listed since <c>LOG-8</c> removed its per-buffer warning).
/// <c>GenerateAudio</c> calls <c>IMetricsCollector.Increment</c>, which in production allocates, reads
/// the clock and locks — a lint on the caller's body cannot see into it. That
/// gap is one reason <c>LOG-10</c> (SCHED_FIFO, punch-list O4) is still blocked after LOG-6.
/// </para>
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
    // LOG-7: the SoundFlow render callback and the per-buffer drift hook it calls. Both keep the ring
    // buffer's own lock (that is the data structure, not diagnostics). In Radio.Audio.SoundFlow since ARCH-5b.
    { "src/Radio.Audio.SoundFlow/BufferedSoundGenerator.cs", "protected override void GenerateAudio(Span<float> buffer, int channels)", true },
    { "src/Radio.Audio.SoundFlow/BufferedSoundGenerator.cs", "private void CompensateClockDrift(int channels)", true },
    { "src/Radio.Audio.SoundFlow/BufferedSoundGenerator.cs", "private void ApplyCrossfadeFloat(int startPos, int rampLength)", true },
    // LOG-8: called from OnProcess for every buffer when the input resampler is on (the default).
    { "src/Radio.Infrastructure/Platform/Bluetooth/Native/SrcVariableResampler.cs", "public unsafe int Process(ReadOnlySpan<float> input, Span<float> output)", false },
  };

  // A logger call, a Serilog static, console/debug/trace output, message formatting, a wall-clock or
  // tick-count read, or a call into the diagnostics emitters (which log).
  private static readonly Regex Forbidden = new(
    @"\b_?[lL]ogger\b|\bLog\.[A-Z]|\.Log(Trace|Debug|Information|Warning|Error|Critical)?\(|\bConsole\.|\bDebug\.|\bTrace\.|" +
    @"\bDateTime(Offset)?\.(Utc)?Now\b|GetUtcNow|TickCount|string\.Format\(|\$""|\$@""|@\$""|\bEmit(Diagnostics|IfDue)\b",
    RegexOptions.Compiled);

  private static readonly Regex Lock = new(@"\block\s*\(|\bMonitor\.", RegexOptions.Compiled);

  [Theory]
  [MemberData(nameof(HotPaths))]
  public void HotPathBody_DoesNotLogOrReadTheWallClock(string relativePath, string signature, bool locksAllowed)
  {
    // ARCH-5b: a file that moved must fail here, by name, rather than as an exception from the read below.
    var path = Path.Combine(RepoRoot(), relativePath);
    Assert.True(File.Exists(path), $"{relativePath} does not exist - the file moved; repoint this lint's row.");
    var body = ExtractBody(File.ReadAllText(path), signature);

    var offenders = body
      .Split('\n')
      .Select(StripComment)
      .Where(line => Forbidden.IsMatch(line) || (!locksAllowed && Lock.IsMatch(line)))
      .ToList();

    Assert.True(offenders.Count == 0,
      $"{signature} in {relativePath} must not log or read the wall clock (LOG-6/7/8, O4):\n  " +
      string.Join("\n  ", offenders.Select(l => l.Trim())));
  }

  private static string StripComment(string line)
  {
    var i = line.IndexOf("//", StringComparison.Ordinal);
    return i >= 0 ? line[..i] : line;
  }

  private static string ExtractBody(string source, string signature)
  {
    var start = source.IndexOf(signature, StringComparison.Ordinal);
    Assert.True(start >= 0, $"Signature not found — update this lint if the method was renamed: {signature}");
    var open = source.IndexOf('{', start);
    var depth = 0;
    for (var i = open; i < source.Length; i++)
    {
      if (source[i] == '{')
      {
        depth++;
      }
      else if (source[i] == '}' && --depth == 0)
      {
        return source[open..(i + 1)];
      }
    }
    throw new InvalidOperationException("Unbalanced braces after " + signature);
  }

  private static string RepoRoot()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RadioConsole.sln")))
    {
      dir = dir.Parent;
    }
    Assert.True(dir is not null, "RadioConsole.sln not found above the test output directory");
    return dir!.FullName;
  }
}
