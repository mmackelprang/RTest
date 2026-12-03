using System.Text.RegularExpressions;

namespace Radio.Audio.SoundFlow.Tests;

/// <summary>
/// LOG-6 / LOG-7 / LOG-8: the mechanics of the audio hot-path lint. A listed audio-thread body must not log, write
/// to the console, read the wall clock, format messages, or call the diagnostics emitters; a body not marked
/// lock-allowed must also not take a lock.
/// </summary>
/// <remarks>
/// <para>
/// ARCH-6 split the lint's rows by the project that owns the file: the engine's three
/// (<c>BufferedSoundGenerator</c>) are in this project's <c>AudioHotPathLoggingLintTests</c>; the five in
/// <c>Platform/Bluetooth/Native</c> (<c>PipeWireNativeStream</c>, <c>OnProcessStatsWindow</c>,
/// <c>SrcVariableResampler</c>) stay in <c>Radio.Infrastructure.Tests</c>' class of the same name. This file is compiled into both
/// (by link in Infrastructure.Tests), so the two halves cannot disagree about what is forbidden.
/// </para>
/// <para>
/// A source scan rather than a behavioural test, because the most important of these callbacks
/// (<c>PipeWireNativeStream.OnProcess</c>) cannot run without a PipeWire daemon. If the lint fails,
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
internal static class HotPathLint
{
  // A logger call, a Serilog static, console/debug/trace output, message formatting, a wall-clock or
  // tick-count read, or a call into the diagnostics emitters (which log).
  private static readonly Regex Forbidden = new(
    @"\b_?[lL]ogger\b|\bLog\.[A-Z]|\.Log(Trace|Debug|Information|Warning|Error|Critical)?\(|\bConsole\.|\bDebug\.|\bTrace\.|" +
    @"\bDateTime(Offset)?\.(Utc)?Now\b|GetUtcNow|TickCount|string\.Format\(|\$""|\$@""|@\$""|\bEmit(Diagnostics|IfDue)\b",
    RegexOptions.Compiled);

  private static readonly Regex Lock = new(@"\block\s*\(|\bMonitor\.", RegexOptions.Compiled);

  /// <summary>
  /// Fails if the body of <paramref name="signature"/> in <paramref name="relativePath"/> (from the repository root)
  /// logs, reads the wall clock, or (unless <paramref name="locksAllowed"/>) takes a lock. A missing file fails by
  /// name, as does a signature that is not found.
  /// </summary>
  public static void AssertBodyIsClean(string relativePath, string signature, bool locksAllowed)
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
