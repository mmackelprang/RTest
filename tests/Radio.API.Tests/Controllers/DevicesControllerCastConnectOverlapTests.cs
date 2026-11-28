using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.API.Controllers;
using Radio.API.Models;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Outputs;
using Sharpcaster.Models;
using Sharpcaster.Models.ChromecastStatus;
using Xunit;
using IRadioConfigurationManager = Radio.Configuration.Abstractions.IConfigurationManager;

namespace Radio.API.Tests.Controllers;

/// <summary>
/// AUD-111: two overlapping <c>POST /api/devices/cast/connect</c> requests must not interleave on the one
/// <see cref="GoogleCastOutput"/>.
/// </summary>
/// <remarks>
/// Reproduces the overlap that started the box sequence of 2026-11-25: a pick of AudioCast1 was inside its
/// <c>StartAsync</c> (state <c>Ready</c>, so the controller's Connecting check let a second request through)
/// when a pick of the Office speaker arrived, and the second connect superseded the first's connection.
/// The controller here has no audio engine, so the box's later steps — the 502, the switch to local and
/// its teardown of the second pick — are not exercised; what is pinned is that the overlap cannot start.
/// <para>
/// The output is the real one, connected through the real <c>ConnectAsync</c> and started through the real
/// <c>StartAsync</c> in DirectChannel mode. Only the Cast wire is substituted, through the output's labelled
/// kind-C seams (the transport connect, the status read, the receiver launch, volume, mute and the
/// application stop): no fake socket speaks the Cast protocol. Both speakers are seeded as live-discovered
/// receivers (the private discovery map, by reflection, as <c>CastConsoleTestHarness</c> does), so no TCP
/// reachability probe runs. The engine's stream reader is empty, so the DirectChannel loop never sends a
/// chunk and cannot report a send failure mid-test.
/// </para>
/// <para>
/// No timing. The first pick is parked inside its receiver launch; the test then waits for whichever
/// happens first — the second pick logging that it is queued, or the second pick reaching the Cast
/// transport — and only then lets the first pick go. Before the fix the second reaches the transport;
/// after it, the second queues. Either way the wait ends on an event, not on a clock.
/// </para>
/// </remarks>
public sealed class DevicesControllerCastConnectOverlapTests : IAsyncDisposable
{
  private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(15);

  private readonly string _cacheFilePath = Path.Combine(Path.GetTempPath(), $"cast-cache-{Guid.NewGuid():N}.json");
  private readonly GoogleCastOutput _castOutput;
  private readonly Mock<IRadioConfigurationManager> _config = new();
  private readonly ConcurrentQueue<string> _transportConnects = new();

  public DevicesControllerCastConnectOverlapTests()
  {
    var options = new AudioOutputOptions();
    options.GoogleCast.StreamingMode = "DirectChannel";
    // AUD-112: these tests are about serialising picks, not the capability probe; with it on, each
    // start would wait out the probe timeout on the real clock (no fake socket answers a ping).
    options.GoogleCast.DirectChannelCapabilityProbeTimeoutMs = 0;
    options.GoogleCast.CacheFilePath = _cacheFilePath;
    _castOutput = new GoogleCastOutput(NullLogger<GoogleCastOutput>.Instance, Options.Create(options));

    _config
      .Setup(c => c.SetValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .Returns(Task.CompletedTask);
  }

  public async ValueTask DisposeAsync()
  {
    await _castOutput.DisposeAsync();
    try
    {
      File.Delete(_cacheFilePath);
    }
    catch (IOException)
    {
      // Best effort: a leftover temp file is harmless.
    }
  }

  /// <param name="secondClientGivesUpAfterQueueing">
  /// Review MEDIUM-1: the second pick's client aborts (as the panel's 30 s timeout would) after the pick has
  /// queued. The time it spent queued was the server's doing, so it still runs to the end.
  /// </param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task SecondPick_WhileTheFirstIsStarting_WaitsForIt_ThenSwitches_AndBothSucceed(
    bool secondClientGivesUpAfterQueueing)
  {
    var (firstInLaunch, releaseFirst, secondReachedTransport, secondInLaunch, releaseSecond) =
      await ArrangeConnectableOutputAsync(parkSecond: secondClientGivesUpAfterQueueing);
    var secondQueued = NewTcs();
    var secondLog = new SignalingLogger("is waiting for the Cast connect already in progress", secondQueued);
    using var secondClient = new CancellationTokenSource();

    var first = CreateController(NullLogger<DevicesController>.Instance)
      .ConnectToCastDevice(Request("cast-audiocast1", "AudioCast1"), CancellationToken.None);
    await firstInLaunch.Task.WaitAsync(HangGuard);
    Assert.Equal(AudioOutputState.Ready, _castOutput.State);

    var second = CreateController(secondLog)
      .ConnectToCastDevice(Request("cast-office", "Office speaker"), secondClient.Token);
    var whichFirst = await Task.WhenAny(secondQueued.Task, secondReachedTransport.Task).WaitAsync(HangGuard);

    // The fix: the second pick queues behind the first instead of connecting over it. Before AUD-111 it
    // reached the transport here, superseding the first pick's connection mid-start.
    Assert.Same(secondQueued.Task, whichFirst);
    Assert.Equal("cast-audiocast1", _castOutput.ConnectedDevice?.Id);

    releaseFirst.SetResult();
    var firstResult = await first.WaitAsync(HangGuard);
    // Abort the second pick's client while that pick is parked in its own receiver launch — holding the
    // place, mid-start, exactly where a client timeout would land — then let the launch return.
    if (secondClientGivesUpAfterQueueing)
    {
      await secondInLaunch.Task.WaitAsync(HangGuard);
      secondClient.Cancel();
      releaseSecond.SetResult();
    }

    var secondResult = await second.WaitAsync(HangGuard);

    // The first pick was not cut short: it streamed to AudioCast1 and said so.
    Assert.IsType<OkObjectResult>(firstResult);
    // The second then ran as a device switch: one coherent final state, on the device picked last.
    Assert.IsType<OkObjectResult>(secondResult);
    Assert.Equal(AudioOutputState.Streaming, _castOutput.State);
    Assert.Equal("cast-office", _castOutput.ConnectedDevice?.Id);
    Assert.Equal(new[] { "AudioCast1", "Office speaker" }, _transportConnects.ToArray());
    VerifyDefaultSaved("cast-audiocast1", Times.Once());
    VerifyDefaultSaved("cast-office", Times.Once());
  }

  [Fact]
  public async Task APickWhoseClientGivesUpWhileQueued_Answers499_AndTouchesNothing()
  {
    var (firstInLaunch, releaseFirst, secondReachedTransport, _, _) = await ArrangeConnectableOutputAsync();
    var secondQueued = NewTcs();
    using var secondClient = new CancellationTokenSource();

    var first = CreateController(NullLogger<DevicesController>.Instance)
      .ConnectToCastDevice(Request("cast-audiocast1", "AudioCast1"), CancellationToken.None);
    await firstInLaunch.Task.WaitAsync(HangGuard);
    var second = CreateController(new SignalingLogger("is waiting for the Cast connect already in progress", secondQueued))
      .ConnectToCastDevice(Request("cast-office", "Office speaker"), secondClient.Token);
    await secondQueued.Task.WaitAsync(HangGuard);

    secondClient.Cancel();
    var secondResult = await second.WaitAsync(HangGuard);

    Assert.Equal(499, Assert.IsAssignableFrom<StatusCodeResult>(secondResult).StatusCode);
    Assert.False(secondReachedTransport.Task.IsCompleted);

    releaseFirst.SetResult();
    Assert.IsType<OkObjectResult>(await first.WaitAsync(HangGuard));
    Assert.Equal("cast-audiocast1", _castOutput.ConnectedDevice?.Id);
    Assert.Equal(AudioOutputState.Streaming, _castOutput.State);
  }

  [Fact]
  public async Task APickWithNothingAhead_DoesNotQueue()
  {
    var log = new SignalingLogger("is waiting for the Cast connect already in progress", NewTcs());
    // Refused at the existing Connecting check, after the queue: proves the queue let it straight through.
    typeof(AudioOutputBase).GetProperty(nameof(AudioOutputBase.State))!.SetValue(_castOutput, AudioOutputState.Connecting);

    var result = await CreateController(log)
      .ConnectToCastDevice(Request("cast-office", "Office speaker"), CancellationToken.None)
      .WaitAsync(HangGuard);

    Assert.Equal(409, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
    Assert.False(log.Matched);

    // And it left the place free for the next pick.
    using var next = await _castOutput.EnterConnectRequestAsync(TimeSpan.Zero);
    Assert.NotNull(next);
  }

  /// <summary>
  /// Initialises the output in DirectChannel mode with every Cast-wire seam substituted. The first receiver
  /// launch parks until <c>ReleaseFirst</c> is completed. The second parks the same way on
  /// <c>ReleaseSecond</c>, which starts completed unless <paramref name="parkSecond"/>; later launches return
  /// at once.
  /// </summary>
  private async Task<(TaskCompletionSource FirstInLaunch, TaskCompletionSource ReleaseFirst,
    TaskCompletionSource SecondReachedTransport, TaskCompletionSource SecondInLaunch, TaskCompletionSource ReleaseSecond)>
    ArrangeConnectableOutputAsync(bool parkSecond = false)
  {
    var engine = new Mock<IAudioEngine>();
    engine.Setup(e => e.CreateStreamReader(It.IsAny<string>(), It.IsAny<double?>())).Returns(() => new MemoryStream());
    await _castOutput.InitializeAsync();
    _castOutput.SetAudioEngine(engine.Object);
    SeedDiscovered("cast-audiocast1", "AudioCast1");
    SeedDiscovered("cast-office", "Office speaker");

    var secondReachedTransport = NewTcs();
    _castOutput.ConnectTransportOverrideForTests = receiver =>
    {
      _transportConnects.Enqueue(receiver.Name);
      if (receiver.Name == "Office speaker")
      {
        secondReachedTransport.TrySetResult();
      }
      return Task.CompletedTask;
    };
    _castOutput.CastStatusReadOverrideForTests = () => Task.FromResult<(float Volume, bool Muted)?>((0.40f, false));
    _castOutput.CastSetVolumeOverrideForTests = _ => Task.CompletedTask;
    _castOutput.CastSetMuteOverrideForTests = _ => Task.CompletedTask;
    _castOutput.CastStopApplicationOverrideForTests = () => Task.FromResult(true);

    var firstInLaunch = NewTcs();
    var releaseFirst = NewTcs();
    var secondInLaunch = NewTcs();
    var releaseSecond = NewTcs();
    if (!parkSecond)
    {
      releaseSecond.SetResult();
    }

    var launches = 0;
    _castOutput.CastLaunchApplicationOverrideForTests = async () =>
    {
      switch (Interlocked.Increment(ref launches))
      {
        case 1:
          firstInLaunch.TrySetResult();
          await releaseFirst.Task;
          break;
        case 2:
          secondInLaunch.TrySetResult();
          await releaseSecond.Task;
          break;
      }

      return LaunchStatus();
    };

    return (firstInLaunch, releaseFirst, secondReachedTransport, secondInLaunch, releaseSecond);
  }

  /// <summary>Puts a receiver in the output's live-discovery map, so <c>ConnectAsync</c> skips its TCP probe.</summary>
  private void SeedDiscovered(string id, string name)
  {
    var field = typeof(GoogleCastOutput).GetField("_discoveredReceivers", BindingFlags.NonPublic | BindingFlags.Instance)!;
    var map = (ConcurrentDictionary<string, ChromecastReceiver>)field.GetValue(_castOutput)!;
    map[id] = new ChromecastReceiver { DeviceUri = new Uri("https://127.0.0.1:8009"), Name = name, Model = "test" };
  }

  private DevicesController CreateController(ILogger<DevicesController> logger)
  {
    var prefs = new Mock<IOptionsMonitor<AudioPreferences>>();
    prefs.SetupGet(p => p.CurrentValue).Returns(new AudioPreferences());
    var outputOptions = new AudioOutputOptions();
    outputOptions.GoogleCast.StreamingMode = "DirectChannel";

    return new DevicesController(
      logger,
      new Mock<IAudioDeviceManager>().Object,
      _config.Object,
      prefs.Object,
      Options.Create(outputOptions),
      castOutput: _castOutput);
  }

  private ConnectCastDeviceRequest Request(string id, string name) => new()
  {
    DeviceId = id,
    Name = name,
    IpAddress = "127.0.0.1",
    Port = 8009,
    Model = "test"
  };

  private void VerifyDefaultSaved(string deviceId, Times times) =>
    _config.Verify(c => c.SetValueAsync(
      It.IsAny<string>(), "AudioPreferences:DefaultCastDeviceId", deviceId, It.IsAny<CancellationToken>()), times);

  private static ChromecastStatus LaunchStatus() => new()
  {
    Applications = new System.Collections.ObjectModel.Collection<ChromecastApplication>
    {
      new() { AppId = "CC1AD845", TransportId = "transport-1" }
    }
  };

  private static TaskCompletionSource NewTcs() => new(TaskCreationOptions.RunContinuationsAsynchronously);

  /// <summary>A logger that completes <paramref name="signal"/> the first time a message contains <paramref name="fragment"/>.</summary>
  private sealed class SignalingLogger(string fragment, TaskCompletionSource signal) : ILogger<DevicesController>
  {
    public bool Matched => signal.Task.IsCompleted;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
      LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
      if (formatter(state, exception).Contains(fragment, StringComparison.Ordinal))
      {
        signal.TrySetResult();
      }
    }
  }
}
