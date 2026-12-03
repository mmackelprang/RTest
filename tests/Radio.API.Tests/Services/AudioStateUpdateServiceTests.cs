using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Radio.API.Hubs;
using Radio.API.Models;
using Radio.API.Services;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Fingerprinting.Models;

namespace Radio.API.Tests.Services;

/// <summary>
/// Direct unit tests for the private <c>UpdateCurrentMatchAnchor</c> method of
/// <see cref="AudioStateUpdateService"/> (Task #15 PR B, handoff item #33).
///
/// The anchor logic was previously only exercised through the full SignalR +
/// HostedService plumbing, leaving the three corner-cases unverified:
///
/// <list type="bullet">
///   <item>Empty event list → anchor cleared to null.</item>
///   <item>Mixed events with a no-match at the tail → anchor stays on the
///         most-recent matched event (latest-first scan).</item>
///   <item>All-no-match events → anchor cleared to null.</item>
/// </list>
///
/// We instantiate the service with a mocked <c>IHubContext</c> + empty
/// service provider; the hosted-service lifecycle (ExecuteAsync) is never
/// started — we reach into the method via reflection to exercise its
/// branches deterministically.
/// </summary>
public class AudioStateUpdateServiceTests
{
  private static AudioStateUpdateService CreateService()
  {
    var hubContextMock = new Mock<IHubContext<AudioStateHub>>();
    var clientsMock = new Mock<IHubClients>();
    var allClientsMock = new Mock<IClientProxy>();
    clientsMock.SetupGet(c => c.All).Returns(allClientsMock.Object);
    hubContextMock.SetupGet(h => h.Clients).Returns(clientsMock.Object);

    var configuration = new ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>())
      .Build();

    var services = new ServiceCollection().BuildServiceProvider();

    return new AudioStateUpdateService(
      NullLogger<AudioStateUpdateService>.Instance,
      hubContextMock.Object,
      services,
      configuration);
  }

  private static void InvokeUpdateCurrentMatchAnchor(
    AudioStateUpdateService svc,
    FingerprintStatusSnapshot snapshot)
  {
    var method = typeof(AudioStateUpdateService).GetMethod(
      "UpdateCurrentMatchAnchor",
      BindingFlags.NonPublic | BindingFlags.Instance);
    Assert.NotNull(method);
    method!.Invoke(svc, new object[] { snapshot });
  }

  private static string? ReadCurrentMatchId(AudioStateUpdateService svc)
  {
    var field = typeof(AudioStateUpdateService).GetField(
      "_currentMatchId",
      BindingFlags.NonPublic | BindingFlags.Instance);
    Assert.NotNull(field);
    return (string?)field!.GetValue(svc);
  }

  private static FingerprintEventRecord Matched(string matchId) => new()
  {
    MatchId = matchId,
    AudioSource = "Test",
    SourceType = "Radio",
    IsMatch = true,
    Count = 1,
    Title = $"Song {matchId}",
    Artist = "Test Artist",
    Phase = FingerprintPhase.Matched,
    Timestamp = DateTime.UtcNow.AddSeconds(-30),
  };

  private static FingerprintEventRecord NoMatch() => new()
  {
    MatchId = Guid.NewGuid().ToString("n"),
    AudioSource = "Test",
    SourceType = "Radio",
    IsMatch = false,
    Count = 1,
    Phase = FingerprintPhase.NoMatch,
    Timestamp = DateTime.UtcNow,
  };

  [Fact]
  public void UpdateCurrentMatchAnchor_EmptyEventList_ReturnsNull()
  {
    // Snapshot carries zero events → anchor must clear to null. This is the
    // cold-start / source-just-switched case where the recognition stream
    // has no history yet.
    var svc = CreateService();
    var snapshot = new FingerprintStatusSnapshot
    {
      Phase = FingerprintPhase.Idle,
      IsEnabled = true,
      RecentEvents = Array.Empty<FingerprintEventRecord>(),
    };

    InvokeUpdateCurrentMatchAnchor(svc, snapshot);

    Assert.Null(ReadCurrentMatchId(svc));
  }

  [Fact]
  public void UpdateCurrentMatchAnchor_NoMatchAtTail_KeepsLastMatchAnchored()
  {
    // The latest-first scan ignores trailing no-match events and anchors on
    // the most-recent matched event still in the snapshot. Without this
    // behaviour, a single fresh no-match capture would blank the NOW row
    // mid-track — exactly the bug §P2 of the Arc 2 spec called out.
    var svc = CreateService();
    var snapshot = new FingerprintStatusSnapshot
    {
      Phase = FingerprintPhase.NoMatch,
      IsEnabled = true,
      RecentEvents = new List<FingerprintEventRecord>
      {
        Matched("anchor-target"),
        NoMatch(),
      },
    };

    InvokeUpdateCurrentMatchAnchor(svc, snapshot);

    Assert.Equal("anchor-target", ReadCurrentMatchId(svc));
  }

  [Fact]
  public void UpdateCurrentMatchAnchor_AllNoMatch_ClearsAnchor()
  {
    // Snapshot full of no-match events (or just one no-match) and no
    // matched events anywhere → anchor clears so the UI doesn't claim a
    // stale row as "now playing".
    var svc = CreateService();
    var snapshot = new FingerprintStatusSnapshot
    {
      Phase = FingerprintPhase.NoMatch,
      IsEnabled = true,
      RecentEvents = new List<FingerprintEventRecord>
      {
        NoMatch(),
        NoMatch(),
        NoMatch(),
      },
    };

    InvokeUpdateCurrentMatchAnchor(svc, snapshot);

    Assert.Null(ReadCurrentMatchId(svc));
  }

  // ─── RDS broadcast-split predicate (Item A) ───────────────────────────────
  // HasRadioStateChanged keeps deciding WHETHER to broadcast (telemetry
  // consumers — signal meter, gain, recognition NOW-row — stay fed). The new
  // HasRdsRelevantChanged predicate decides the per-broadcast flag value that
  // lets the Web RDS marquee path skip its accumulator append on telemetry-only
  // ticks. Both are private static — reached via reflection like the existing
  // anchor tests above.

  private static bool InvokeHasRdsRelevantChanged(RadioStateDto? prev, RadioStateDto? curr)
  {
    var m = typeof(AudioStateUpdateService).GetMethod(
      "HasRdsRelevantChanged",
      BindingFlags.NonPublic | BindingFlags.Static);
    Assert.NotNull(m);
    return (bool)m!.Invoke(null, new object?[] { prev, curr })!;
  }

  private static bool InvokeHasRadioStateChanged(RadioStateDto? prev, RadioStateDto? curr)
  {
    var m = typeof(AudioStateUpdateService).GetMethod(
      "HasRadioStateChanged",
      BindingFlags.NonPublic | BindingFlags.Static);
    Assert.NotNull(m);
    return (bool)m!.Invoke(null, new object?[] { prev, curr })!;
  }

  [Fact]
  public void RdsRelevant_False_OnTelemetryOnlyChange()
  {
    // RSSI / signal-strength drift every poll on a live station. That MUST still
    // broadcast (the meter needs it) but MUST NOT flag the RDS path — otherwise
    // the RDS accumulator re-runs + the CSS marquee restarts ~twice a second.
    var prev = new RadioStateDto { Frequency = 105_100_000, Band = "FM", RssiDbu = 0, SignalStrength = 40, RdsRadioText = "Hotel California" };
    var curr = new RadioStateDto { Frequency = 105_100_000, Band = "FM", RssiDbu = 5, SignalStrength = 60, RdsRadioText = "Hotel California" };

    Assert.True(InvokeHasRadioStateChanged(prev, curr));   // still broadcasts for the signal meter
    Assert.False(InvokeHasRdsRelevantChanged(prev, curr)); // but does NOT flag the RDS path
  }

  [Fact]
  public void RdsRelevant_True_OnRadioTextChange()
  {
    var prev = new RadioStateDto { Frequency = 105_100_000, Band = "FM", RdsRadioText = "Hotel California" };
    var curr = new RadioStateDto { Frequency = 105_100_000, Band = "FM", RdsRadioText = "Life in the Fast Lane" };

    Assert.True(InvokeHasRdsRelevantChanged(prev, curr));
  }

  [Fact]
  public void RdsRelevant_True_OnFrequencyTune()
  {
    var prev = new RadioStateDto { Frequency = 105_100_000, Band = "FM" };
    var curr = new RadioStateDto { Frequency = 98_500_000, Band = "FM" };

    Assert.True(InvokeHasRdsRelevantChanged(prev, curr));
  }

  [Fact]
  public void RdsRelevant_True_OnNowPlayingMatchIdChange()
  {
    var prev = new RadioStateDto { Frequency = 105_100_000, Band = "FM", NowPlayingMatchId = null };
    var curr = new RadioStateDto { Frequency = 105_100_000, Band = "FM", NowPlayingMatchId = "abc123" };

    Assert.True(InvokeHasRdsRelevantChanged(prev, curr));
  }

  [Fact]
  public void RdsRelevant_True_WhenPreviousNull()
  {
    // First broadcast after a tune / source-switch (no baseline) must populate
    // the RDS card immediately.
    var curr = new RadioStateDto { Frequency = 105_100_000, Band = "FM" };

    Assert.True(InvokeHasRdsRelevantChanged(null, curr));
  }

  // ─── attended event playback broadcast (ADR-029 D6 §8.1) ─────────────────

  /// <summary>
  /// Builds the service over a service provider that really contains <paramref name="eventPlayback"/>,
  /// and captures every hub send.
  /// </summary>
  /// <remarks>
  /// ⚠ The capture seam is <c>IClientProxy.SendCoreAsync</c>, not <c>SendAsync</c>. <c>SendAsync</c>
  /// is an extension method and cannot be intercepted by Moq; <c>SendCoreAsync(string, object?[],
  /// CancellationToken)</c> is what it forwards to, and <c>args[0]</c> is the payload. This is the
  /// same seam <c>SleepServiceTests</c> already asserts through.
  ///
  /// ⚠ The fake goes in through a POPULATED ServiceCollection rather than a constructor parameter,
  /// because <see cref="AudioStateUpdateService"/> resolves it with
  /// <c>IServiceProvider.GetService</c>. The existing <c>CreateService()</c> above builds an empty
  /// provider, which is exactly the "not registered at all" case
  /// <see cref="AMissingEventPlaybackServiceDisablesTheBroadcastRatherThanFailingToStart"/> pins.
  /// </remarks>
  private static AudioStateUpdateService CreateServiceWith(
    IEventPlaybackService? eventPlayback,
    Action<string, object?[]>? onSend = null,
    Exception? sendThrows = null,
    ILogger<AudioStateUpdateService>? logger = null,
    Radio.Core.Interfaces.Input.IRotaryEncoderService? encoder = null)
  {
    var hubContextMock = new Mock<IHubContext<AudioStateHub>>();
    var clientsMock = new Mock<IHubClients>();
    var allClientsMock = new Mock<IClientProxy>();

    var setup = allClientsMock.Setup(c => c.SendCoreAsync(
      It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()));

    if (sendThrows is not null)
    {
      setup.ThrowsAsync(sendThrows);
    }
    else
    {
      setup
        .Callback<string, object?[], CancellationToken>(
          (method, args, _) => onSend?.Invoke(method, args))
        .Returns(Task.CompletedTask);
    }

    clientsMock.SetupGet(c => c.All).Returns(allClientsMock.Object);
    hubContextMock.SetupGet(h => h.Clients).Returns(clientsMock.Object);

    var configuration = new ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>())
      .Build();

    var collection = new ServiceCollection();
    if (eventPlayback is not null)
    {
      collection.AddSingleton(eventPlayback);
    }

    if (encoder is not null)
    {
      collection.AddSingleton(encoder);
    }

    return new AudioStateUpdateService(
      logger ?? NullLogger<AudioStateUpdateService>.Instance,
      hubContextMock.Object,
      collection.BuildServiceProvider(),
      configuration);
  }

  /// <summary>
  /// A bounded poll INSIDE a wait, never a sleep before an assertion. The handler is
  /// <c>async void</c>, so the raise returns before the send has necessarily happened; the
  /// rendezvous is on the observation.
  /// </summary>
  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
  {
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
      if (condition())
      {
        return;
      }
      await Task.Delay(10);
    }
    Assert.Fail($"Condition was not met within {timeout}.");
  }

  private static EventPlaybackSnapshot PlayingSnapshot(string id = "evp-abc") => new(
    id, EventPlaybackKind.RemoteMedia, "Voicemail from Jane",
    EventPlaybackState.Playing, TimeSpan.FromSeconds(29), TimeSpan.Zero,
    DateTimeOffset.UtcNow, null);

  [Fact]
  public async Task EventPlaybackChanged_PutsStateAndKindOnTheWireAsStrings()
  {
    // ⚠ THE C-47 PIN. Radio.API registers JsonStringEnumConverter on
    // AddControllers().AddJsonOptions ONLY; SignalR serialises through
    // JsonHubProtocol.PayloadSerializerOptions, which this project never configures. Handing the
    // snapshot record straight to SendAsync would put "state": 1 on the hub while
    // GET /api/audio/events/current says "state": "Playing" — and ADR-029 §8.1 feeds BOTH into the
    // same client field, the REST call as the seed and this as the update.
    //
    // ⚠ Asserted by SERIALISING the captured payload and reading the JSON, not by reflecting over the
    // anonymous type. Both would catch today's defect; only the JSON states the property that
    // actually matters, which is what a client parses.
    var fake = new FakeEventPlaybackService();
    object? captured = null;

    var service = CreateServiceWith(fake, onSend: (method, args) =>
    {
      if (method == "EventPlaybackChanged")
      {
        captured = args[0];
      }
    });

    fake.Raise(PlayingSnapshot());

    await WaitUntilAsync(() => captured is not null, TimeSpan.FromSeconds(5));

    var json = JsonSerializer.Serialize(
      captured, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    using var doc = JsonDocument.Parse(json);

    Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("state").ValueKind);
    Assert.Equal("Playing", doc.RootElement.GetProperty("state").GetString());
    Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("kind").ValueKind);
    Assert.Equal("RemoteMedia", doc.RootElement.GetProperty("kind").GetString());

    service.Dispose();
  }

  [Fact]
  public async Task EventPlaybackChanged_RoundTripsIntoAHandCopyOfTheWebDtoShape()
  {
    // The closest a single assembly can get to proving the ADR §8.1 contract: the payload this
    // service puts on the wire deserialises into the member set Radio.Web's EventPlaybackSnapshotDto
    // declares, with every field intact.
    //
    // ⚠ A HAND COPY, and the name says so now because the old one (…RoundTripsIntoTheWebDtoShape)
    // claimed more than this can deliver. WebShapedSnapshot below MIRRORS that DTO; there is no
    // compile-time link, so renaming or retyping a member on EITHER side leaves this green while the
    // contract is broken. What this test really pins is the shape Radio.API EMITS.
    //
    // The other half now exists and closes the chain:
    // Radio.Web.Tests/Models/EventPlaybackSnapshotDtoWireTests deserialises the same literal into the
    // REAL DTO. Keep the two payloads identical — that literal is the contract, and the projects
    // cannot reference each other to enforce it.
    //
    // ⚠ What it does NOT prove, stated rather than implied: it does not exercise JsonHubProtocol's
    // own serializer options, and no unit test in this repo can — the hub protocol is not reachable
    // from here. U1 and the real wire shape are settled on the box (plan §2.2 item 1). A `state` that
    // arrives there as a number rather than "Playing" is this pin having been got wrong, and it will
    // look like "the chip does not update" rather than like a serialisation fault.
    var fake = new FakeEventPlaybackService();
    object? captured = null;

    var service = CreateServiceWith(fake, onSend: (method, args) =>
    {
      if (method == "EventPlaybackChanged")
      {
        captured = args[0];
      }
    });

    var sent = new EventPlaybackSnapshot(
      "evp-round-trip", EventPlaybackKind.Speech, "Message from Jane",
      EventPlaybackState.Failed, TimeSpan.FromSeconds(7.5), TimeSpan.FromSeconds(2),
      DateTimeOffset.UtcNow, "MediaNotFound");
    fake.Raise(sent);

    await WaitUntilAsync(() => captured is not null, TimeSpan.FromSeconds(5));

    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var json = JsonSerializer.Serialize(captured, options);
    var dto = JsonSerializer.Deserialize<WebShapedSnapshot>(json, options);

    Assert.NotNull(dto);
    Assert.Equal("evp-round-trip", dto!.Id);
    Assert.Equal("Speech", dto.Kind);
    Assert.Equal("Message from Jane", dto.Label);
    Assert.Equal("Failed", dto.State);
    Assert.Equal(TimeSpan.FromSeconds(7.5), dto.Duration);
    Assert.Equal(TimeSpan.FromSeconds(2), dto.PositionAtBroadcast);
    Assert.Equal(sent.BroadcastAtUtc, dto.BroadcastAtUtc);
    Assert.Equal("MediaNotFound", dto.FailureReason);

    service.Dispose();
  }

  [Fact]
  public void AMissingEventPlaybackServiceDisablesTheBroadcastRatherThanFailingToStart()
  {
    // GetService, not GetRequiredService — the same posture every sibling collaborator here takes.
    // This service has to start on a box where parts of the audio stack are not registered at all,
    // and a hosted service that throws in its constructor takes the whole host down with it.
    //
    // ⚠ BOTH HALVES OF THE NAME ARE ASSERTED NOW. Assert.NotNull alone pinned only "rather than
    // failing to start" — real (it reds if GetService becomes GetRequiredService) but silent about
    // the disable, which is the half the name leads with. The warning at construction is the one
    // observable the disable has.
    var logs = new CapturingLogger<AudioStateUpdateService>();
    var service = CreateServiceWith(eventPlayback: null, logger: logs);

    Assert.NotNull(service);
    Assert.Contains(
      logs.Messages,
      m => m.Contains("IEventPlaybackService not available", StringComparison.Ordinal));

    service.Dispose();
  }

  [Fact]
  public async Task DisposeUnsubscribesFromPlaybackChanged()
  {
    // IEventPlaybackService is a SINGLETON, so a missed unsubscribe keeps a disposed hosted service
    // reachable from a live event source for the rest of the process — and it would keep broadcasting
    // through a hub context it no longer owns.
    var fake = new FakeEventPlaybackService();
    var sends = 0;

    var service = CreateServiceWith(fake, onSend: (method, _) =>
    {
      if (method == "EventPlaybackChanged")
      {
        Interlocked.Increment(ref sends);
      }
    });

    fake.Raise(PlayingSnapshot("evp-before"));
    await WaitUntilAsync(() => Volatile.Read(ref sends) == 1, TimeSpan.FromSeconds(5));

    service.Dispose();
    Assert.Equal(0, fake.SubscriberCount);

    fake.Raise(PlayingSnapshot("evp-after"));
    Assert.Equal(1, Volatile.Read(ref sends));
  }

  [Fact]
  public async Task ASubscriberExceptionDoesNotEscapeTheHandler()
  {
    // The async void hazard, and the reason the catch-all is there. An exception escaping an
    // async void handler is a process-level fault; escaping it here would ALSO be logged by
    // EventPlaybackService.Raise as "a PlaybackChanged subscriber threw" — accurate, but filed
    // against the seam rather than against the broadcaster.
    //
    // ⚠ THE ASSERTION IS ON THE LOG, AND THAT IS NOT A STYLISTIC CHOICE. The obvious assertion —
    // Record.Exception(() => fake.Raise(...)) then Assert.Null — is UNFALSIFIABLE here, and an
    // earlier draft of this test used it. Record.Exception observes the CALLING thread; an
    // exception thrown inside an async void method is captured by its state machine and rethrown on
    // the synchronization context, never at the raise. So Assert.Null passed whether or not the
    // catch-all existed, which is the shape of a test that pins nothing.
    //
    // The LogError inside the catch is the one observable that exists if and only if the catch does.
    // Measured by deleting the catch block from OnEventPlaybackChanged and re-running: this test
    // FAILS. Restored, it passes.
    var fake = new FakeEventPlaybackService();
    var logs = new CapturingLogger<AudioStateUpdateService>();
    var service = CreateServiceWith(
      fake, sendThrows: new InvalidOperationException("hub is down"), logger: logs);

    fake.Raise(PlayingSnapshot());

    // async void: the raise returns before the handler has necessarily reached its catch, so the
    // rendezvous is on the observation rather than on a sleep.
    await WaitUntilAsync(() => logs.Errors.Count > 0, TimeSpan.FromSeconds(5));

    Assert.Contains(
      logs.Errors,
      m => m.Contains("Error broadcasting attended event playback state", StringComparison.Ordinal));
    service.Dispose();
  }

  /// <summary>
  /// Records the message of every Warning-or-above line. <see cref="Errors"/> narrows to
  /// Error-or-above for the catch-all assertion above; <see cref="Messages"/> is everything
  /// captured, which is what the constructor-time "not available" warnings need.
  /// </summary>
  private sealed class CapturingLogger<T> : ILogger<T>
  {
    private readonly List<(LogLevel Level, string Message)> _sink = [];

    public List<string> Errors
    {
      get
      {
        lock (_sink) { return [.. _sink.Where(e => e.Level >= LogLevel.Error).Select(e => e.Message)]; }
      }
    }

    public List<string> Messages
    {
      get { lock (_sink) { return [.. _sink.Select(e => e.Message)]; } }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
      LogLevel logLevel, EventId eventId, TState state, Exception? exception,
      Func<TState, Exception?, string> formatter)
    {
      if (logLevel >= LogLevel.Warning)
      {
        lock (_sink)
        {
          _sink.Add((logLevel, formatter(state, exception)));
        }
      }
    }
  }

  /// <summary>Mirrors Radio.Web's EventPlaybackSnapshotDto member-for-member.</summary>
  /// <remarks>
  /// A local copy rather than a project reference: Radio.API.Tests does not reference Radio.Web, and
  /// adding that dependency to assert a wire shape would couple two assemblies that are deliberately
  /// connected only by JSON. If the two ever drift, this test is what notices.
  /// </remarks>
  private sealed record WebShapedSnapshot(
    string Id,
    string? Kind,
    string? Label,
    string? State,
    TimeSpan? Duration,
    TimeSpan PositionAtBroadcast,
    DateTimeOffset BroadcastAtUtc,
    string? FailureReason);

  [Fact]
  public async Task EncoderConfigStatusChanged_CarriesTheFirmwareVerdict_AsAString()
  {
    // ENC-19 rides on ENC-12's broadcast. A string for the reason Status is one: an unknown value from
    // a newer API must reach an older kiosk as "nothing special", not as a deserialisation failure.
    var encoder = new Mock<Radio.Core.Interfaces.Input.IRotaryEncoderService>();
    object? captured = null;
    var service = CreateServiceWith(eventPlayback: null, onSend: (method, args) =>
    {
      if (method == "EncoderConfigStatusChanged")
      {
        captured = args[0];
      }
    }, encoder: encoder.Object);

    encoder.Raise(e => e.ConfigStatusChanged += null, encoder.Object,
      new Radio.Core.Interfaces.Input.EncoderConfigStatusEventArgs
      {
        Status = Radio.Core.Configuration.RotaryEncoderConfigStatus.HardFault,
        PreviousStatus = Radio.Core.Configuration.RotaryEncoderConfigStatus.Transient,
        FirmwareCheck = Radio.Core.Configuration.RotaryEncoderFirmwareCheck.Failed,
      });

    await WaitUntilAsync(() => captured is not null, TimeSpan.FromSeconds(5));

    using var doc = JsonDocument.Parse(JsonSerializer.Serialize(
      captured, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    Assert.Equal("HardFault", doc.RootElement.GetProperty("status").GetString());
    Assert.Equal("Failed", doc.RootElement.GetProperty("firmwareCheck").GetString());

    service.Dispose();
  }

}

/// <summary>
/// The attended-playback seam, reduced to what the broadcast subscriber touches: a retained
/// <see cref="Current"/>, the event, and a <see cref="Raise"/> the test drives.
/// </summary>
/// <remarks>
/// <see cref="SubscriberCount"/> exists so <c>DisposeUnsubscribesFromPlaybackChanged</c> can assert
/// the unsubscribe DIRECTLY rather than only inferring it from a broadcast that did not happen. Both
/// assertions are made; the count is the one that cannot pass for the wrong reason.
/// </remarks>
internal sealed class FakeEventPlaybackService : IEventPlaybackService
{
  private EventHandler<EventPlaybackSnapshot>? _handlers;

  public EventPlaybackSnapshot? Current { get; set; }

  public List<string> StopIds { get; } = [];

  public int SubscriberCount => _handlers?.GetInvocationList().Length ?? 0;

  public event EventHandler<EventPlaybackSnapshot>? PlaybackChanged
  {
    add => _handlers += value;
    remove => _handlers -= value;
  }

  public void Raise(EventPlaybackSnapshot snapshot)
  {
    Current = snapshot;
    _handlers?.Invoke(this, snapshot);
  }

  public Task<EventPlaybackSnapshot> StartAsync(
    EventPlaybackRequest request, CancellationToken cancellationToken = default)
    => throw new NotSupportedException("PHN-1e's subscribers never start a playback.");

  public Task<bool> StopAsync(string playbackId, CancellationToken cancellationToken = default)
  {
    StopIds.Add(playbackId);
    return Task.FromResult(true);
  }

  public Task<bool> SeekAsync(
    string playbackId, TimeSpan position, CancellationToken cancellationToken = default)
    => Task.FromResult(false);

  public Task<bool> PauseAsync(string playbackId, CancellationToken cancellationToken = default)
    => Task.FromResult(false);

  public Task<bool> ResumeAsync(string playbackId, CancellationToken cancellationToken = default)
    => Task.FromResult(false);
}
