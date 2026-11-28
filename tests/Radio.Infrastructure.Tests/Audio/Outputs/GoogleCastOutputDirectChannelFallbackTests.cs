using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Outputs;
using Sharpcaster;
using Sharpcaster.Models.ChromecastStatus;
using Xunit;

namespace Radio.Infrastructure.Tests.Audio.Outputs;

/// <summary>
/// AUD-112: with DirectChannel configured, a speaker that cannot play it (measured 2026-11-28: a
/// Google Home Mini runs CastLite and has no <c>AudioContext</c>, so every DirectChannel cast to it
/// was silent while the console reported Streaming) falls back to HttpMp3 via the Default Media
/// Receiver, says so, and a speaker that can play DirectChannel keeps it.
/// </summary>
/// <remarks>
/// The connection is made through the real <c>ConnectAsync</c> (transport and status read
/// substituted, as in <c>GoogleCastOutputStartSupersededTests</c>); the receiver launch, the
/// receiver's reply to a probe ping and the HttpMp3 media LOAD are substituted. Everything between —
/// the mode decision, the probe and its timeout on a <see cref="FakeTimeProvider"/>, the fallback
/// relaunch and the diagnostics record — is real. Nothing waits on the wall clock except the
/// production 250 ms receiver settle after each launch; the probe timeout is driven by counting
/// pings and advancing the fake clock once per ping.
/// </remarks>
public class GoogleCastOutputDirectChannelFallbackTests : IDisposable
{
  private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(15);
  private const string DirectAppId = "567E3DBA";
  private const string FallbackAppId = "CC1AD845";
  private const string CastLiteUserAgent = "Castlite/1.0 (Google Inc.; Google Home Mini) CrKey/1.68.000001";

  private readonly TcpListener _listener;
  private readonly int _port;
  private readonly Mock<IAudioEngine> _engine = new();
  private readonly FakeTimeProvider _time = new();
  private readonly List<string> _launches = new();
  private readonly List<string> _loadedUrls = new();
  private readonly List<string> _providerCalls = new();
  private readonly SemaphoreSlim _pings = new(0);
  private int _pingCount;
  private int _readersCreated;

  public GoogleCastOutputDirectChannelFallbackTests()
  {
    _listener = new TcpListener(IPAddress.Loopback, 0);
    _listener.Start();
    _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    _ = Task.Run(async () =>
    {
      try
      {
        while (true)
        {
          using var client = await _listener.AcceptTcpClientAsync();
          client.Close();
        }
      }
      catch
      {
        // Listener stopped at teardown.
      }
    });

    _engine
      .Setup(e => e.CreateStreamReader(It.IsAny<string>(), It.IsAny<double?>()))
      .Returns(() =>
      {
        Interlocked.Increment(ref _readersCreated);
        return new MemoryStream(new byte[4096]);
      });
  }

  public void Dispose()
  {
    _listener.Stop();
    _pings.Dispose();
    foreach (var path in _cacheFiles)
    {
      try
      {
        File.Delete(path);
      }
      catch (IOException)
      {
        // Best effort: a temp file.
      }
    }
  }

  private readonly List<string> _cacheFiles = new();

  private string NewCachePath()
  {
    var path = Path.Combine(Path.GetTempPath(), $"cast-cache-{Guid.NewGuid():N}.json");
    _cacheFiles.Add(path);
    return path;
  }

  [Fact]
  public async Task ASpeakerWhoseReceiverReportsWebAudio_StaysOnDirectChannel()
  {
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio");
    Reply(output, _ => Pong(webAudio: true));

    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);

    Assert.Equal(AudioOutputState.Streaming, output.State);
    Assert.NotNull(output.DirectStreaming);
    Assert.Equal(new[] { DirectAppId }, Launches());
    Assert.Equal(1, Volatile.Read(ref _readersCreated));
    Assert.Empty(Loaded());
    Assert.Equal(1, Volatile.Read(ref _pingCount));

    var decision = output.StreamingDecision!;
    Assert.Equal("DirectChannel", decision.EffectiveMode);
    Assert.Equal(DirectAppId, decision.ApplicationId);
    Assert.Equal(DirectChannelCapability.Supported, decision.Capability);
    Assert.Null(decision.FallbackReason);
    Assert.DoesNotContain(log.Inner.Lines(), l => l.Level >= LogLevel.Warning);
  }

  [Fact]
  public async Task ASpeakerWhoseReceiverReportsNoWebAudio_FallsBackToHttpMp3OnTheDefaultMediaReceiver()
  {
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio");
    var client = ClientOf(output);
    var channelsBefore = ChannelCount(client);
    Reply(output, _ => Pong(webAudio: false, userAgent: CastLiteUserAgent));

    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);

    Assert.Equal(AudioOutputState.Streaming, output.State);
    Assert.True(output.IsEnabled);

    // The DirectChannel receiver first (it is what answered), then the fallback receiver.
    Assert.Equal(new[] { DirectAppId, FallbackAppId }, Launches());
    Assert.Equal(FallbackAppId, output.LaunchedApplicationId);

    // No PCM was ever sent: the send loop never started, and its channel is gone again.
    Assert.Null(output.DirectStreaming);
    Assert.Equal(0, Volatile.Read(ref _readersCreated));
    Assert.Equal(channelsBefore, ChannelCount(client));

    // HttpMp3, on the stream the host prepared for THIS device.
    Assert.Equal(new[] { "Office speaker@127.0.0.1" }, ProviderCalls());
    Assert.Equal(new[] { "http://10.0.0.5:8080/stream/audio/mp3" }, Loaded());

    var warning = Assert.Single(log.Inner.Lines(), l => l.Level == LogLevel.Warning);
    Assert.StartsWith("Cast: Office speaker (Chromecast Audio) cannot play DirectChannel", warning.Line);
    Assert.Contains("no Web Audio", warning.Line);
    Assert.Contains(CastLiteUserAgent, warning.Line);
    Assert.Contains(FallbackAppId, warning.Line);

    var decision = output.StreamingDecision!;
    Assert.Equal("DirectChannel", decision.ConfiguredMode);
    Assert.Equal("HttpMp3", decision.EffectiveMode);
    Assert.Equal(FallbackAppId, decision.ApplicationId);
    Assert.Equal(DirectChannelCapability.UnsupportedReported, decision.Capability);
    Assert.Contains("no Web Audio", decision.FallbackReason);
  }

  [Fact]
  public async Task ASpeakerOfAListedModel_GetsTheFallbackReceiverStraightAway_WithoutAProbe()
  {
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Google Home Mini");
    Reply(output, _ => Pong(webAudio: true)); // would say "supported" — it must not even be asked

    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);

    Assert.Equal(AudioOutputState.Streaming, output.State);
    Assert.Equal(new[] { FallbackAppId }, Launches()); // the DirectChannel receiver is never launched
    Assert.Equal(0, Volatile.Read(ref _pingCount));
    Assert.Null(output.DirectStreaming);
    Assert.Equal(new[] { "http://10.0.0.5:8080/stream/audio/mp3" }, Loaded());

    var warning = Assert.Single(log.Inner.Lines(), l => l.Level == LogLevel.Warning);
    Assert.StartsWith("Cast: Office speaker (Google Home Mini) cannot play DirectChannel", warning.Line);
    Assert.Contains("DirectChannelUnsupportedModels", warning.Line);

    var decision = output.StreamingDecision!;
    Assert.Equal("HttpMp3", decision.EffectiveMode);
    Assert.Equal(FallbackAppId, decision.ApplicationId);
    Assert.Equal(DirectChannelCapability.UnsupportedModel, decision.Capability);
    Assert.NotNull(decision.FallbackReason);
  }

  [Fact]
  public async Task TheBoxsCurrentHttpMp3Configuration_IsUnchanged_EvenOnAListedModel()
  {
    // The live box today: StreamingMode HttpMp3 + ApplicationId CC1AD845, casting to the Office
    // speaker (a Google Home Mini). Nothing of AUD-112 may touch it.
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Google Home Mini", configure: o =>
    {
      o.StreamingMode = "HttpMp3";
      o.ApplicationId = FallbackAppId;
    });
    output.SetStreamUrl("http://192.168.86.50:8080/stream/audio/mp3"); // as the connect paths do

    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);

    Assert.Equal(AudioOutputState.Streaming, output.State);
    Assert.Equal(new[] { FallbackAppId }, Launches());
    Assert.Equal(0, Volatile.Read(ref _pingCount));
    Assert.Empty(ProviderCalls()); // the caller's URL, not a fallback's
    Assert.Equal(new[] { "http://192.168.86.50:8080/stream/audio/mp3" }, Loaded());
    Assert.DoesNotContain(log.Inner.Lines(), l => l.Level >= LogLevel.Warning);

    var decision = output.StreamingDecision!;
    Assert.Equal("HttpMp3", decision.EffectiveMode);
    Assert.Equal(DirectChannelCapability.NotChecked, decision.Capability);
    Assert.Null(decision.FallbackReason);
  }

  [Fact]
  public async Task AReceiverPageOlderThanTheReport_KeepsDirectChannel_AfterOnePing()
  {
    // The receiver page published before AUD-112 (v11) answers a ping with a pong that has no
    // webAudio field. That is "unknown", decided at once — no timeout is waited out.
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio");
    Reply(output, _ => """{"type":"pong","version":11,"audioCtxState":"none"}""");

    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);

    Assert.Equal(AudioOutputState.Streaming, output.State);
    Assert.NotNull(output.DirectStreaming);
    Assert.Equal(new[] { DirectAppId }, Launches());
    Assert.Equal(1, Volatile.Read(ref _pingCount));
    Assert.Equal(DirectChannelCapability.UnknownReceiverPredatesReport, output.StreamingDecision!.Capability);
    Assert.DoesNotContain(log.Inner.Lines(), l => l.Level >= LogLevel.Warning);
  }

  [Fact]
  public async Task NoReplyAtAll_KeepsDirectChannel_WhenTheProbeTimesOut_AndRePingsMeanwhile()
  {
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio",
      configure: o => o.DirectChannelCapabilityProbeTimeoutMs = 1500);
    Reply(output, _ => null);

    var start = output.StartAsync(automaticAttempt: false, CancellationToken.None);

    // Pings at 0, 500 and 1000 ms; the deadline at 1500 ms. Each ping's timers exist before the
    // ping is sent, so advancing after seeing it cannot outrun them.
    for (var i = 0; i < 3; i++)
    {
      Assert.True(await _pings.WaitAsync(HangGuard), $"ping {i + 1} never sent");
      Assert.False(start.IsCompleted, $"the start finished before the timeout, after {i + 1} ping(s)");
      _time.Advance(Retry);
    }

    await start.WaitAsync(HangGuard);

    Assert.Equal(AudioOutputState.Streaming, output.State);
    Assert.NotNull(output.DirectStreaming);
    Assert.Equal(new[] { DirectAppId }, Launches());
    Assert.InRange(Volatile.Read(ref _pingCount), 3, 4); // a 4th only if the re-ping timer won the tie at 1500 ms
    Assert.Equal(DirectChannelCapability.UnknownNoReport, output.StreamingDecision!.Capability);
    Assert.DoesNotContain(log.Inner.Lines(), l => l.Level >= LogLevel.Warning);
  }

  [Fact]
  public async Task AReportedIncapableSpeaker_IsRemembered_AndTheNextStartSkipsTheDirectChannelReceiver()
  {
    await using var output = await ConnectedOutputAsync(new RecordingLogger<GoogleCastOutput>(), model: "Chromecast Audio");
    Reply(output, _ => Pong(webAudio: false));
    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);
    await output.StopAsync().WaitAsync(HangGuard);
    lock (_launches)
    {
      _launches.Clear();
    }

    var pingsBefore = Volatile.Read(ref _pingCount);
    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);

    Assert.Equal(AudioOutputState.Streaming, output.State);
    Assert.Equal(new[] { FallbackAppId }, Launches());
    Assert.Equal(pingsBefore, Volatile.Read(ref _pingCount));
    Assert.Equal(DirectChannelCapability.UnsupportedRemembered, output.StreamingDecision!.Capability);
  }

  [Fact]
  public async Task ATeardownWhileTheProbeWaits_LeavesNothing_AndRemembersNothing()
  {
    // Pre-merge review M1/M3: the probe can wait seconds. A teardown that overtakes it must leave no
    // channel, no streaming service, no fallback launch and no Warning — and the "cannot play"
    // reply that arrives afterwards must not be remembered against any device.
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio");
    var client = ClientOf(output);
    var channelsBefore = ChannelCount(client);
    var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    output.DirectChannelProbeReplyOverrideForTests = _ =>
    {
      _pings.Release();
      return reply.Task;
    };

    var start = output.StartAsync(automaticAttempt: true, CancellationToken.None);
    Assert.True(await _pings.WaitAsync(HangGuard));

    await output.DisconnectAsync().WaitAsync(HangGuard);
    reply.SetResult(Pong(webAudio: false, userAgent: CastLiteUserAgent));
    await start.WaitAsync(HangGuard); // superseded: returns normally

    Assert.Equal(AudioOutputState.Ready, output.State);
    Assert.False(output.IsEnabled);
    Assert.Null(output.DirectStreaming);
    Assert.Equal(new[] { DirectAppId }, Launches());     // no fallback relaunch
    Assert.Empty(ProviderCalls());
    Assert.Empty(Loaded());
    Assert.Equal(0, Volatile.Read(ref _readersCreated));
    Assert.Equal(channelsBefore, ChannelCount(client));
    Assert.DoesNotContain(log.Inner.Lines(), l => l.Level >= LogLevel.Warning);

    var remembered = (System.Collections.Concurrent.ConcurrentDictionary<string, string>)typeof(GoogleCastOutput)
      .GetField("_directChannelUnsupportedDevices", BindingFlags.NonPublic | BindingFlags.Instance)!
      .GetValue(output)!;
    Assert.Empty(remembered);
  }

  [Fact]
  public async Task ATeardownDuringTheFallbackLaunch_NeverLoadsMedia_AndNeverMarksStreaming()
  {
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio");
    Reply(output, _ => Pong(webAudio: false));
    var original = output.CastLaunchApplicationOverrideForTests!;
    var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var launchCount = 0;
    output.CastLaunchApplicationOverrideForTests = async () =>
    {
      var status = await original();
      if (Interlocked.Increment(ref launchCount) == 2)
      {
        secondEntered.TrySetResult();
        await secondGate.Task;
      }

      return status;
    };

    var start = output.StartAsync(automaticAttempt: true, CancellationToken.None);
    await secondEntered.Task.WaitAsync(HangGuard);
    await output.DisconnectAsync().WaitAsync(HangGuard);
    secondGate.SetResult();
    await start.WaitAsync(HangGuard);

    Assert.Equal(new[] { DirectAppId, FallbackAppId }, Launches());
    Assert.Equal(AudioOutputState.Ready, output.State);
    Assert.False(output.IsEnabled);
    Assert.Empty(ProviderCalls());
    Assert.Empty(Loaded());
  }

  [Fact]
  public async Task CancellationWhileTheProbeWaits_FailsTheStart_AndRemovesWhatItBuilt()
  {
    await using var output = await ConnectedOutputAsync(new RecordingLogger<GoogleCastOutput>(), model: "Chromecast Audio");
    var client = ClientOf(output);
    var channelsBefore = ChannelCount(client);
    Reply(output, _ => null);
    using var cts = new CancellationTokenSource();

    var start = output.StartAsync(automaticAttempt: true, cts.Token);
    Assert.True(await _pings.WaitAsync(HangGuard));
    cts.Cancel();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start.WaitAsync(HangGuard));
    Assert.NotEqual(AudioOutputState.Streaming, output.State);
    Assert.Null(output.DirectStreaming);
    Assert.Equal(0, Volatile.Read(ref _readersCreated));
    Assert.Equal(channelsBefore, ChannelCount(client));
    Assert.Equal(new[] { DirectAppId }, Launches());
  }

  [Fact]
  public async Task ANewerConnectToAnotherSpeakerWhileTheProbeWaits_AbandonsTheStart_AndRemembersNothingForEither()
  {
    // Second review MEDIUM-2: unlike a disconnect, a newer connect leaves a device connected — the
    // wrong one to remember the probe's "cannot play" against. The post-probe generation check must
    // abandon the start before anything is remembered or warned.
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio");
    var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    output.DirectChannelProbeReplyOverrideForTests = _ =>
    {
      _pings.Release();
      return reply.Task;
    };

    var start = output.StartAsync(automaticAttempt: true, CancellationToken.None);
    Assert.True(await _pings.WaitAsync(HangGuard));

    await output.ConnectAsync(new ChromecastDeviceInfo
    {
      Id = "cast-kids",
      FriendlyName = "Kids room speaker",
      IpAddress = "127.0.0.1",
      Port = _port,
      Model = "Google Nest Mini"
    }).WaitAsync(HangGuard);
    Assert.Equal("cast-kids", output.ConnectedDevice?.Id);

    reply.SetResult(Pong(webAudio: false));
    await start.WaitAsync(HangGuard);

    var remembered = (System.Collections.Concurrent.ConcurrentDictionary<string, string>)typeof(GoogleCastOutput)
      .GetField("_directChannelUnsupportedDevices", BindingFlags.NonPublic | BindingFlags.Instance)!
      .GetValue(output)!;
    Assert.Empty(remembered);
    Assert.Equal(new[] { DirectAppId }, Launches());
    Assert.Empty(Loaded());
    Assert.DoesNotContain(log.Inner.Lines(), l => l.Line.Contains("cannot play DirectChannel"));
    Assert.NotEqual(AudioOutputState.Streaming, output.State);
  }

  [Fact]
  public async Task WhileStreamingDirectChannel_AMetadataUpdateNeverReloadsMedia_EvenWithAStreamUrlLeftOver()
  {
    var log = new RecordingLogger<GoogleCastOutput>();
    await using var output = await ConnectedOutputAsync(log, model: "Chromecast Audio");
    Reply(output, _ => Pong(webAudio: true));
    await output.StartAsync(automaticAttempt: false, CancellationToken.None).WaitAsync(HangGuard);
    output.SetStreamUrl("http://10.0.0.5:8080/stream/audio/mp3"); // e.g. left over from an earlier fallback

    await output.UpdateNowPlayingMetadataAsync("Title", "Artist", null, null);

    Assert.Contains(log.Inner.Lines(), l => l.Line == "Cast streaming DirectChannel — metadata stored, not sent as a media reload");
    Assert.DoesNotContain(log.Inner.Lines(), l => l.Line.StartsWith("Cast metadata update debounced"));
  }

  [Fact]
  public void RegisteringTheChannel_LetsSharpCasterDeliverTheReceiversPong()
  {
    // SharpCaster 3.0.0 dispatches an inbound message only when MessageTypes.TryGetValue(type)
    // succeeds (decompiled ChromecastClient.Receive), and the dictionary is case-sensitive: its
    // own heartbeat type is "PONG", our receiver's is "pong" (AUD-92).
    var client = new ChromecastClient();
    var before = MessageTypes(client);
    Assert.False(before.ContainsKey("pong"));
    Assert.True(before.ContainsKey("PONG"));

    var output = new GoogleCastOutput(new RecordingLogger<GoogleCastOutput>(), Options.Create(new AudioOutputOptions()));
    output.RegisterCustomChannel(client, new DirectCastAudioChannel("urn:x-cast:com.radioconsole.audio", Mock.Of<ILogger>()));

    var after = MessageTypes(client);
    Assert.True(after.TryGetValue("pong", out _));
    Assert.All(before.Keys, k => Assert.True(after.ContainsKey(k), $"lost SharpCaster's own type {k}"));
    Assert.False(after.ContainsKey("Pong")); // still case-sensitive, as SharpCaster built it
    Assert.NotSame(before, after);           // replaced, never mutated under the receive loop

    output.RegisterCustomChannel(client, new DirectCastAudioChannel("urn:x-cast:com.radioconsole.audio", Mock.Of<ILogger>()));
    Assert.Same(after, MessageTypes(client)); // idempotent: nothing to add, nothing replaced
  }

  [Fact]
  public async Task AtTeardown_TheFallbacksReceiver_CountsAsOurs_SoAConsoleMutedSpeakerIsNotUnmutedUnderIt()
  {
    // AUD-81's guarantee: the teardown unmutes a console-muted speaker only when no application of
    // ours is running. After a fallback "ours" is CC1AD845, not the configured 567E3DBA. Here the
    // device's held status lists CC1AD845 behind another application, which SharpCaster's stop
    // cannot close — so the answer must be "cannot confirm stopped" (false), never "nothing of
    // ours is running" (true, which would unmute the speaker while our MP3 plays).
    var options = new AudioOutputOptions();
    options.GoogleCast.StreamingMode = "DirectChannel";
    options.GoogleCast.ApplicationId = DirectAppId;
    options.GoogleCast.CacheFilePath = NewCachePath();
    await using var output = new GoogleCastOutput(new RecordingLogger<GoogleCastOutput>(), Options.Create(options), timeProvider: _time);
    await output.InitializeAsync();
    var client = ClientOf(output);
    client.GetChannel<Sharpcaster.Channels.ReceiverChannel>()!.OnMessageReceived(
      """{"type":"RECEIVER_STATUS","status":{"applications":[{"appId":"OTHER0001","sessionId":"s1","transportId":"t1"},{"appId":"CC1AD845","sessionId":"s2","transportId":"t2"}],"volume":{"level":0.5,"muted":true}}}""",
      "RECEIVER_STATUS");
    SetLaunched(output, FallbackAppId);

    var stopped = await InvokePrivate<Task<bool>>(output, "StopReceiverApplicationAsync", client);

    Assert.False(stopped);
  }

  [Fact]
  public async Task AFreshConnectionUnmute_TreatsTheFallbacksReceiverAsOurs()
  {
    // The D2 fresh-connection unmute decides on the device's own status: our application running
    // means "leave muted". After a fallback, CC1AD845 is ours.
    var options = new AudioOutputOptions();
    options.GoogleCast.StreamingMode = "DirectChannel";
    options.GoogleCast.ApplicationId = DirectAppId;
    options.GoogleCast.CacheFilePath = NewCachePath();
    await using var output = new GoogleCastOutput(new RecordingLogger<GoogleCastOutput>(), Options.Create(options), timeProvider: _time);
    SetLaunched(output, FallbackAppId);
    var unmuted = false;
    var status = new ChromecastStatus
    {
      Applications = new System.Collections.ObjectModel.Collection<ChromecastApplication>
      {
        new() { AppId = FallbackAppId, TransportId = "t2" }
      },
      Volume = new Sharpcaster.Models.Volume { Level = 0.5, Muted = true }
    };

    var task = InvokePrivate<Task>(output, "DecideFreshUnmuteAsync",
      status, (Func<Task>)(() => { unmuted = true; return Task.CompletedTask; }), "cast-office", CancellationToken.None);
    await task;

    Assert.Equal("OurApplicationRunning", task.GetType().GetProperty("Result")!.GetValue(task)!.ToString());
    Assert.False(unmuted);
  }

  [Theory]
  [InlineData("""{"type":"pong","webAudio":true}""", DirectChannelCapability.Supported)]
  [InlineData("""{"type":"pong","webAudio":false}""", DirectChannelCapability.UnsupportedReported)]
  [InlineData("""{"type":"pong","version":11}""", DirectChannelCapability.UnknownReceiverPredatesReport)]
  [InlineData("""{"type":"pong","webAudio":"false"}""", DirectChannelCapability.UnknownReceiverPredatesReport)]
  public void ACapabilityReport_IsReadFromAPong(string payload, string expected)
  {
    Assert.True(GoogleCastOutput.TryReadCapabilityReport(payload, out var result));
    Assert.Equal(expected, result.Capability);
  }

  [Theory]
  [InlineData("""{"type":"PONG"}""")]
  [InlineData("""{"type":"status","webAudio":false}""")]
  [InlineData("not json")]
  [InlineData("[]")]
  public void AnythingButAPong_IsNotACapabilityReport(string payload)
  {
    Assert.False(GoogleCastOutput.TryReadCapabilityReport(payload, out _));
  }

  [Theory]
  [InlineData("Google Home Mini", "Google Home Mini", true)]
  [InlineData("google home mini", "Google Home Mini", true)]
  [InlineData("Google Nest Mini", " Google Home Mini , Google Nest Mini ", true)]
  [InlineData("Google Home", "Google Home Mini", false)]
  [InlineData("Google Home Mini", "", false)]
  [InlineData("Google Home Mini", null, false)]
  public void TheModelList_IsCommaSeparated_TrimmedAndCaseInsensitive(string model, string? list, bool expected)
  {
    Assert.Equal(expected, GoogleCastOutput.IsUnsupportedModel(model, list));
  }

  // --- helpers ---

  private static readonly TimeSpan Retry = GoogleCastOutput.DirectChannelProbePingInterval;

  private async Task<GoogleCastOutput> ConnectedOutputAsync(
    ILogger<GoogleCastOutput> logger, string model, Action<GoogleCastOutputOptions>? configure = null)
  {
    var options = new AudioOutputOptions();
    options.GoogleCast.StreamingMode = "DirectChannel";
    options.GoogleCast.ApplicationId = DirectAppId;
    options.GoogleCast.CacheFilePath = NewCachePath();
    configure?.Invoke(options.GoogleCast);

    var output = new GoogleCastOutput(logger, Options.Create(options), timeProvider: _time);
    await output.InitializeAsync();
    output.SetAudioEngine(_engine.Object);
    output.ConnectTransportOverrideForTests = _ => Task.CompletedTask;
    output.CastStatusReadOverrideForTests = () => Task.FromResult<(float Volume, bool Muted)?>((0.40f, false));
    output.CastStopApplicationOverrideForTests = () => Task.FromResult(true);
    output.CastSetVolumeOverrideForTests = _ => Task.CompletedTask;
    output.CastSetMuteOverrideForTests = _ => Task.CompletedTask;
    output.CastLaunchApplicationOverrideForTests = () =>
    {
      lock (_launches)
      {
        _launches.Add(output.LaunchedApplicationId ?? "<none>");
      }

      return Task.FromResult<ChromecastStatus?>(new ChromecastStatus
      {
        Applications = new System.Collections.ObjectModel.Collection<ChromecastApplication>
        {
          new() { AppId = output.LaunchedApplicationId ?? "<none>", TransportId = "transport-1" }
        }
      });
    };
    output.CastMediaLoadOverrideForTests = url =>
    {
      lock (_loadedUrls)
      {
        _loadedUrls.Add(url);
      }

      return Task.CompletedTask;
    };
    output.SetHttpMp3FallbackStreamProvider((device, _) =>
    {
      lock (_providerCalls)
      {
        _providerCalls.Add($"{device.FriendlyName}@{device.IpAddress}");
      }

      return Task.FromResult<string?>("http://10.0.0.5:8080/stream/audio/mp3");
    });

    await output.ConnectAsync(new ChromecastDeviceInfo
    {
      Id = "cast-office",
      FriendlyName = "Office speaker",
      IpAddress = "127.0.0.1",
      Port = _port,
      Model = model
    });

    Assert.Equal(AudioOutputState.Ready, output.State);
    return output;
  }

  private void Reply(GoogleCastOutput output, Func<string, string?> reply) =>
    output.DirectChannelProbeReplyOverrideForTests = ping =>
    {
      Assert.Contains("\"type\":\"ping\"", ping);
      Interlocked.Increment(ref _pingCount);
      _pings.Release();
      return Task.FromResult(reply(ping));
    };

  private static string Pong(bool webAudio, string? userAgent = null) =>
    System.Text.Json.JsonSerializer.Serialize(new { type = "pong", version = 12, webAudio, userAgent });

  private string[] Launches()
  {
    lock (_launches)
    {
      return _launches.ToArray();
    }
  }

  private string[] Loaded()
  {
    lock (_loadedUrls)
    {
      return _loadedUrls.ToArray();
    }
  }

  private string[] ProviderCalls()
  {
    lock (_providerCalls)
    {
      return _providerCalls.ToArray();
    }
  }

  private static void SetLaunched(GoogleCastOutput output, string applicationId) =>
    typeof(GoogleCastOutput)
      .GetField("_launchedApplicationId", BindingFlags.NonPublic | BindingFlags.Instance)!
      .SetValue(output, applicationId);

  private static T InvokePrivate<T>(GoogleCastOutput output, string method, params object[] args) =>
    (T)typeof(GoogleCastOutput)
      .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
      .Invoke(output, args)!;

  private static Dictionary<string, Type> MessageTypes(ChromecastClient client) =>
    (Dictionary<string, Type>)client.GetType()
      .GetProperty("MessageTypes", BindingFlags.NonPublic | BindingFlags.Instance)!
      .GetValue(client)!;

  private static ChromecastClient ClientOf(GoogleCastOutput output) =>
    (ChromecastClient)typeof(GoogleCastOutput)
      .GetField("_client", BindingFlags.NonPublic | BindingFlags.Instance)!
      .GetValue(output)!;

  private static int ChannelCount(ChromecastClient client) =>
    ((System.Collections.IEnumerable)client.GetType()
      .GetProperty("Channels", BindingFlags.NonPublic | BindingFlags.Instance)!
      .GetValue(client)!).Cast<object>().Count();
}
