using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Extensions;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Metrics;
using Sharpcaster;
using Sharpcaster.Channels;
using Sharpcaster.Models;
using Sharpcaster.Models.ChromecastStatus;
using Sharpcaster.Models.Media;

namespace Radio.Audio.Cast;

/// <summary>
/// Google Chromecast audio output implementation using SharpCaster.
/// Streams audio to Chromecast devices via HTTP stream endpoint.
/// </summary>
public class GoogleCastOutput : AudioOutputBase, IDisconnectableAudioOutput
{
  private readonly ILogger<GoogleCastOutput> _logger;
  private readonly GoogleCastOutputOptions _options;
  private readonly ICastDeviceCache? _cacheRepository;
  private readonly IMetricsCollector? _metricsCollector;
  private readonly ICastDeviceVolumeStore? _volumeStore;
  private ChromecastClient? _client;
  private ChromecastReceiver? _connectedReceiver;

  // Serializes the connection-state SWAPS of _client / _connectedReceiver /
  // ConnectedDevice — not every access of them. (An earlier revision of this
  // comment said it guarded every read. It never did, and believing it makes the
  // unlocked dereferences described below look safer than they actually are.)
  //
  // WHAT IT SERIALIZES: nine await-free critical sections, each touching
  // _connectionGeneration and/or those three fields as one consistent unit:
  //     InitializeAsync         bump, install a fresh client, clear receiver+device
  //     ConnectAsync's claim    bump, snapshot _client
  //     TryPublishConnection    generation check, then publish client+receiver+device
  //     IsCurrentGeneration     generation check only — mutates nothing
  //     DisconnectAsync         bump, snapshot, clear receiver+device
  //     DisposeAsync            bump, snapshot _client (deliberately NOT clearing it)
  //     StopAsync               snapshot _client and _publishedGeneration — mutates nothing
  //     HandleConnectionLost    generation+published check, bump, snapshot, clear
  //                             receiver+device (AUD-84; also leaves _client set)
  //     SnapshotPublished       generation+published check, snapshot client+device —
  //                             mutates nothing (AUD-81: the console volume/mute
  //                             commands, the live status read and the target accessor;
  //                             the only section also entered with a synchronous Wait)
  // _publishedGeneration and the loss-watch pair (_lossWatchedClient/_lossWatchHandler)
  // are written only inside these sections too, alongside the fields they describe.
  // Being await-free is the point: no writer can be preempted mid-swap, so no
  // reader THAT TAKES THE LOCK can observe a half-applied connection. Readers
  // that skip the lock get no such guarantee — see below for why that is sound.
  //
  // Held ONLY for those swaps — never across a SharpCaster network call. That is
  // deliberate: a connect can sit for tens of seconds inside calls that do not
  // observe cancellation, and a teardown that had to queue behind it would turn a
  // data race into a hang. Instead teardown takes the state out from under the
  // connect and does its network work on a snapshot.
  //
  // READS ARE DELIBERATELY UNSYNCHRONIZED. Most reads of these fields — across
  // the start/stream/teardown paths — take no lock at all. Some null-check a field
  // and then dereference it on a second, separate read: TestPlayUrlAsync, and the
  // `_client!` dereferences in the Start/stream helpers. (SyncInitialVolumeAsync was
  // one until AUD-5 — it now takes its client as a parameter — and SetCastVolumeAsync
  // and SetCastMuteAsync were two more until AUD-81 replaced them with the console
  // volume/mute commands, which take their client from the SnapshotPublished section.)
  // Reference assignment is
  // atomic, so such a read always yields a whole reference — but "whole" is not
  // "non-null", and check-then-dereference is sound only because of this:
  //
  //     PRECONDITION: _client IS NEVER SET BACK TO NULL. It is assigned in
  //     exactly two places — InitializeAsync and TryPublishConnectionAsync — and
  //     both assign a non-null client, so the field only ever moves null -> set
  //     -> set, never set -> null. DisconnectAsync, DisposeAsync and
  //     HandleConnectionLostAsync deliberately leave it set (see the note in
  //     DisposeAsync). A reader that has ONCE
  //     observed non-null can therefore never subsequently observe null; it may
  //     see a stale or a newer client, but not a null one.
  //
  //     Note what that does NOT say: the field IS null before the first
  //     successful InitializeAsync, and stays null if the ChromecastClient ctor
  //     throws. So the `_client!` dereferences are not licensed by this
  //     precondition alone — each sits behind a caller's null guard (StartAsync
  //     for the Start/stream chain, the reload guard for the metadata path).
  //     What the precondition buys them is that their guard stays valid across
  //     the awaits that follow it. TestPlayUrlAsync's check-then-dereference
  //     relies on it directly.
  //
  //     NULL THIS FIELD AND EVERY UNLOCKED DEREFERENCE ABOVE BECOMES AN NRE —
  //     snapshot it under the lock at each of those sites first.
  //
  // _connectedReceiver and ConnectedDevice ARE cleared (InitializeAsync,
  // DisconnectAsync — which DisposeAsync calls — and HandleConnectionLostAsync), so unlocked reads of those two can legitimately see null.
  // That is safe only because no unlocked site dereferences them —
  // _connectedReceiver is read purely as an "is anything connected" flag, and
  // ConnectedDevice only through `?.`. Keep it that way.
  //
  // What the unlocked reads do accept is a bounded race: a command aimed at a
  // client that has since been superseded or torn down. The console volume/mute
  // commands (AUD-81) narrow it — they send only to the connection the
  // SnapshotPublished section found current, and only for the generation the caller
  // asked for — but the lock is released before the network call, so a teardown
  // can still land between the snapshot and the send. That is genuinely cheap —
  // SharpCaster throws or the stale client ignores it, the surrounding try/catch
  // logs it, and the winning connection is untouched. A wasted network call, not
  // corrupt state.
  //
  // SyncInitialVolumeAsync WAS the exception to that reassurance, and AUD-5 addressed
  // it. It is a read rather than a command, and its success path fires
  // CastVolumeChanged — whose subscriber wrote AudioManager.MasterVolume, a setter
  // that schedules a persist. Nothing re-checked _connectionGeneration between the
  // status response and the event fire, so a teardown landing in that window could
  // publish the volume of a connection that was no longer current, and the console
  // kept it across a restart. Two things changed, and which one does what matters:
  //   - The method now takes its client AND its generation as parameters, and
  //     re-checks the generation immediately before the fire. That removes the network
  //     round-trip from the window. It does NOT make the window empty: the lock is
  //     released before the Invoke, because subscriber code must never run under it.
  //   - AudioStateUpdateService.OnCastVolumeChanged now ignores IsInitialSync events
  //     outright. THAT is what makes an initial read unable to move master volume, and
  //     it has no timing dependence at all.
  //   - AUD-81 found the side door: the same GET_STATUS response also arrives as a
  //     ReceiverStatusChanged event, which OnReceiverStatusChanged reported as EXTERNAL
  //     (IsInitialSync = false) when it beat the baseline priming. Statuses arriving
  //     while a connect's initial sync is in progress are now baseline-only — see
  //     _initialSyncPendingGeneration. That mark is an Interlocked int, not lock state.
  // Widening this lock was and remains the wrong fix: the exposure is the event fire,
  // not the field read, and holding it across a SharpCaster call is the hang described
  // above.
  private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

  // AUD-111. Queues user Cast picks (POST /api/devices/cast/connect), each from its first read of this
  // output to its response. _lifecycleLock cannot do this: as the comment above says, it is held only
  // for the field swaps and never across a SharpCaster call, and a pick spans several of those — the
  // connect, the start and the output gate. Nothing in this class takes it; DevicesController does,
  // through EnterConnectRequestAsync. Never disposed: a SemaphoreSlim whose wait handle is never read
  // holds nothing to free, and a pick still running at shutdown must be able to release it.
  private readonly SemaphoreSlim _connectRequestGate = new(1, 1);

  // Bumped by anything that supersedes an in-flight connect: InitializeAsync, a newer
  // connect, a disconnect, disposal, or a handled connection loss (AUD-84). A connect captures this when it starts and
  // re-validates before publishing its result — if it changed, the attempt lost
  // the race and tears down what it built instead of overwriting the winner.
  private int _connectionGeneration;

  // AUD-84. The generation whose connection is currently PUBLISHED (connected and
  // visible through _connectedReceiver/ConnectedDevice), or -1 when none is. A loss
  // report carries the generation it was armed for and is acted on only if it is
  // both current AND published: a report for a connect still in flight, or for one
  // already torn down, is stale. Written under _lifecycleLock; read unlocked only by
  // StartDirectChannelAsync to arm the streaming loop's report, which is re-checked
  // under the lock when it fires.
  private int _publishedGeneration = -1;

  // AUD-84. The ChromecastClient.Disconnected subscription for the published
  // connection. Kept as a pair so it can be removed from exactly the client it was
  // added to — a client is reused across connects. Written under _lifecycleLock.
  private ChromecastClient? _lossWatchedClient;
  private EventHandler? _lossWatchHandler;

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Awaited inside <see cref="ConnectAsync(ChromecastDeviceInfo, CastConnectOptions, CancellationToken)"/>
  /// after the receiver has been resolved but before the network connect, which is
  /// precisely where the connect/teardown race used to corrupt state. Set by
  /// <c>GoogleCastOutputConcurrencyTests</c> (<c>:51</c>, <c>:116</c>).
  /// <b>Why the real path is unreachable:</b> the window is microseconds wide, so a stress
  /// loop lands on it only by luck; the hook makes the interleaving deterministic.
  /// <b>NOT covered by this seam:</b> nothing — it inserts a pause, it does not replace a
  /// collaborator. The connect either side of it is the real one.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<Task>? ConnectRaceHookForTests { get; set; }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the SharpCaster transport
  /// connect. Set by <c>GoogleCastOutputConcurrencyTests:121</c>.
  /// <b>Why the real path is unreachable:</b> a fake socket can never complete a Cast
  /// handshake, so offline the connect always throws and diverts into the error handler —
  /// making the supersede-after-a-SUCCESSFUL-connect path, which is the whole point of the
  /// generation check, unreachable without hardware.
  /// <b>NOT covered by this seam:</b> the real SharpCaster handshake and everything its
  /// failure modes imply. The generation check, the publish and the teardown either side
  /// are real; the socket is not. Only hardware UAT covers the transport itself — and per
  /// <c>AUD-3</c> residue (a), that UAT has never been performed.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<ChromecastReceiver, Task>? ConnectTransportOverrideForTests { get; set; }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the Cast status read inside
  /// <see cref="SyncInitialVolumeAsync"/> and, since AUD-81, <see cref="ReadSpeakerVolumeAsync"/>.
  /// Set by <c>GoogleCastOutputConcurrencyTests</c> and <c>GoogleCastOutputConsoleVolumeTests</c>.
  /// <b>Why the real path is unreachable:</b> no fake socket can answer a Cast GET_STATUS,
  /// so offline the read always throws and the method diverts into its catch before the
  /// generation check is ever evaluated. Awaiting inside this delegate is also what lets a
  /// test interleave a teardown at exactly the point the network round-trip occupies in
  /// production.
  /// <b>NOT covered by this seam:</b> SharpCaster's status parsing. The generation check,
  /// the priming and the event fire either side of it are real.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<Task<(float Volume, bool Muted)?>>? CastStatusReadOverrideForTests { get; set; }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the Cast SET_VOLUME inside
  /// <see cref="PushVolumeToDeviceAsync"/>. Set by <c>GoogleCastOutputVolumeMemoryTests</c>,
  /// <c>GoogleCastOutputConsoleVolumeTests</c> and <c>CastConsoleVolumeFollowerTests</c>.
  /// <b>Why the real path is unreachable:</b> the same as
  /// <see cref="CastStatusReadOverrideForTests"/> — no fake socket speaks the Cast protocol.
  /// Awaiting inside the delegate is also how a test holds a push in flight to drive the
  /// AUD-81 coalescing deterministically.
  /// <b>NOT covered by this seam:</b> whether the device honours the level. The choice of
  /// level, the coalescing, and the echo-filter baseline and memory recorded before sending
  /// it are real.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<float, Task>? CastSetVolumeOverrideForTests { get; set; }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the Cast SET_MUTE inside
  /// <see cref="SendMuteToDeviceAsync"/> (AUD-81). Set by <c>GoogleCastOutputConsoleVolumeTests</c>
  /// and <c>CastConsoleVolumeFollowerTests</c>.
  /// <b>Why the real path is unreachable:</b> the same as
  /// <see cref="CastSetVolumeOverrideForTests"/> — no fake socket speaks the Cast protocol, so
  /// offline the send always throws before the "muted by console" bookkeeping it guards.
  /// <b>NOT covered by this seam:</b> whether the device honours the mute. Which mute is sent,
  /// when (console change, start of streaming, teardown), the echo memory and the
  /// muted-by-console mark around it are real.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<bool, Task>? CastSetMuteOverrideForTests { get; set; }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the receiver-application stop inside
  /// <see cref="StopReceiverApplicationAsync"/> (AUD-81, pre-merge review H1): returns whether no
  /// application of ours is left running, or throws. Set by <c>CastConsoleTestHarness</c>.
  /// <b>Why the real path is unreachable:</b> the same as
  /// <see cref="CastSetMuteOverrideForTests"/> — no fake socket speaks the Cast protocol, so the
  /// STOP is never answered.
  /// <b>NOT covered by this seam:</b> how the device's status is read to decide whether our
  /// application is running (checked against SharpCaster 3.0.0's decompiled
  /// <c>ReceiverChannel.StopApplication</c>, which stops the FIRST application in the status).
  /// WHEN the stop is attempted, that the unmute follows it, and that a failed stop leaves the
  /// speaker muted are real.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<Task<bool>>? CastStopApplicationOverrideForTests { get; set; }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the receiver-application launch inside
  /// <see cref="StartAsync(bool, CancellationToken)"/> (AUD-37, final review M-1): returns the
  /// launch status, or throws. Set by <c>GoogleCastOutputStartSupersededTests</c> and
  /// <c>AudioEngineInitializationServiceCastReconnectHostTests</c>.
  /// <b>Why the real path is unreachable:</b> no fake socket speaks the Cast protocol, so offline
  /// the LAUNCH waits out SharpCaster's 30 s response timeout and the start never gets past it.
  /// Awaiting inside the delegate is also how a test holds a start at the launch, where a
  /// teardown can overtake it in production.
  /// <b>NOT covered by this seam:</b> the device launching the application and SharpCaster's
  /// status parsing. Everything after the launch — the mode branch, the start-time mute, the
  /// DirectChannel registration and streaming, and the generation guard — is real.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<Task<ChromecastStatus?>>? CastLaunchApplicationOverrideForTests { get; set; }
  private string? _streamUrl;

  // Direct Channel streaming (experimental)
  private IAudioEngine? _audioEngine;
  private DirectCastStreamingService? _directStreaming;
  private DirectCastAudioChannel? _directChannel;

  // AUD-112: the DirectChannel → HttpMp3 fallback for speakers that cannot play DirectChannel.
  //
  // _httpMp3StreamProvider prepares the HTTP MP3 stream for a fallback and returns its routable
  // URL. Set once at startup by the API host (SetHttpMp3FallbackStreamProvider); null in a host
  // that never sets it, and then a fallback uses whatever stream URL was set, if any.
  private Func<ChromecastDeviceInfo, CancellationToken, Task<string?>>? _httpMp3StreamProvider;

  // Device id → why it cannot play DirectChannel, for speakers whose RECEIVER said so. In memory
  // only: a restart probes again. Later starts on the device skip the DirectChannel receiver.
  private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _directChannelUnsupportedDevices = new();

  // The receiver application this connection's latest start asked the device to launch, or null
  // before any start on it (reset per connection). Read by the teardown paths that must know which
  // application is "ours" (StopReceiverApplicationAsync, DecideFreshUnmuteAsync) and by the
  // HttpMp3 session recovery. Assigned before the LAUNCH is sent, so it names what was requested,
  // not what the device confirmed.
  private volatile string? _launchedApplicationId;

  // What the latest start decided (mode, receiver, why). Diagnostics only.
  private volatile CastStreamingDecision? _streamingDecision;

  // True while the latest start is streaming DirectChannel (not HttpMp3, fallback included).
  private volatile bool _effectiveDirectChannel;

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the network leg of the AUD-112
  /// DirectChannel capability probe (<see cref="ProbeDirectChannelCapabilityAsync"/>): receives
  /// each probe <c>ping</c> payload and returns the receiver's reply JSON, which is then delivered
  /// to the registered <see cref="DirectCastAudioChannel"/> exactly as SharpCaster's receive loop
  /// delivers it (<c>OnMessageReceived</c>) — or null for no reply. Set by
  /// <c>GoogleCastOutputDirectChannelFallbackTests</c>.
  /// <b>Why the real path is unreachable:</b> no fake socket speaks the Cast protocol, so a ping is
  /// never answered.
  /// <b>NOT covered by this seam:</b> SharpCaster's receive loop and its <c>MessageTypes</c>
  /// filter, which drops unknown types before they reach a channel (AUD-92). That the filter admits
  /// <c>pong</c> after <see cref="RegisterCustomChannel"/> is tested separately against a real
  /// <see cref="ChromecastClient"/>. The ping cadence, the timeout on the injected clock, the
  /// parsing and the decision are real.
  /// Null (and therefore free) in production.
  /// </summary>
  internal Func<string, Task<string?>>? DirectChannelProbeReplyOverrideForTests { get; set; }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the HttpMp3 media LOAD (and its retry)
  /// inside <c>LoadMediaOnCastAsync</c>, receiving the stream URL that would be loaded. Set by
  /// <c>GoogleCastOutputDirectChannelFallbackTests</c> (AUD-112).
  /// <b>Why the real path is unreachable:</b> no fake socket answers a LOAD, so offline it waits out
  /// its 5 s and 10 s timeouts.
  /// <b>NOT covered by this seam:</b> the media payload SharpCaster sends and the device's answer.
  /// Which URL is loaded, after which receiver launch, and the mutes and volume sync either side are
  /// real. Null (and therefore free) in production.
  /// </summary>
  internal Func<string, Task>? CastMediaLoadOverrideForTests { get; set; }

  // Cache discovered receivers to use the original objects for connection
  // Indexed by device ID (DeviceUri.ToString()) and also by IP address for fallback matching.
  // AUD-54 (6): concurrent discoveries write these while a connect reads them, so they are
  // concurrent dictionaries. Each single operation is atomic; the two maps are NOT updated as
  // one unit, so a reader can see a device in one and not yet (or no longer) in the other.
  private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ChromecastReceiver> _discoveredReceivers = new();
  private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ChromecastReceiver> _discoveredReceiversByIp = new();
  private CastNowPlayingMetadata? _nowPlayingMetadata;

  // Metadata update debounce: when metadata changes rapidly (source switch
  // → "No Track" → actual track → fingerprint ID), coalesce into a single
  // Cast media reload to avoid garbled audio from rapid reconnections.
  private CancellationTokenSource? _metadataDebouncesCts;
  private readonly object _debounceLock = new();

  // Volume sync: the echo filter's baseline — the level and mute this application last set or
  // observed on the device. A status within 0.01 of it is not a change.
  //
  // AUD-81 removed the third field that used to live here, _suppressNextVolumeEvent. It
  // dropped the NEXT status after any set, whatever that status said — so it could swallow a
  // genuine external change — and it covered exactly one confirmation, so a dragged slider's
  // confirmations of intermediate levels (0.30, 0.32 while 0.34 was the latest) arrived as
  // external changes and were written back to master volume. The recent-push memory below
  // recognises a confirmation by its LEVEL, for every push in the window, and lets anything
  // else through; it subsumes the flag.
  private float _lastSetVolume = -1f;
  private bool _lastSetMute;

  // AUD-81 (connect race): the generation whose connect — including its initial sync — is still
  // in progress, or -1. Set by ConnectAsync at its claim, before any network work (hostile review
  // F1: a reused client still carries the handler, so a status can arrive during the transport
  // connect), and cleared (for that generation only) on every exit from the block that runs from
  // the claim through SyncInitialVolumeAsync. While it is set,
  // OnReceiverStatusChanged treats a status as part of the initial sync: it re-baselines the
  // echo filter and reports nothing. Measured on the box: SharpCaster raises
  // ReceiverStatusChanged for the GET_STATUS response on its receive thread, racing the
  // continuation that primes the baseline, so the handler saw the -1f sentinel and reported
  // the speaker's state as an EXTERNAL change — unmuting a muted console on connect, which is
  // exactly the write AUD-5's IsInitialSync rule exists to prevent. Accessed through
  // Volatile/Interlocked only.
  private int _initialSyncPendingGeneration = -1;

  // AUD-81 (pre-merge review L5): how many diagnostic live reads (ReadSpeakerVolumeAsync) are
  // in flight. SharpCaster raises their GET_STATUS responses as ReceiverStatusChanged too, so a
  // status arriving while one is pending is absorbed into the baseline exactly like one during
  // an initial sync — a diagnostic read must never move master volume. Interlocked only.
  private int _diagnosticReadsPending;

  // AUD-81: every level and mute this application sent to the device, kept while the send is
  // in flight and for EchoWindow after it completes, from any path (console follow, AUD-80
  // restore, after-start sync, start-time mute, teardown). A status matching one of them is the
  // device confirming our own command, even when it arrives late or out of order. For a level,
  // "matching" means lying within EchoLevelTolerance of one of them, or within the range the ones
  // stamped inside EchoWindow span, widened by it (hostile review F3, re-review M2/L1; see
  // IsRecentVolumePush). Guarded by
  // _echoLock, which guards nothing else and is never held across an await.
  //
  // Pre-merge review L3: the window used to run from the send's START only, and the sends it
  // covers are bounded at up to 10 s, so the confirmation of a slow send could arrive after its
  // entry had expired and read as an external change. An entry now stays while its send is in
  // flight and is re-stamped at completion; EchoInFlightLimit only reclaims an entry whose send
  // never completed (SharpCaster gives up on a response after 30 s).
  private static readonly TimeSpan EchoWindow = TimeSpan.FromSeconds(3);

  // AUD-117, AUD-118. How long after a SET_MUTE or SET_VOLUME completes a report of the state before it is still taken
  // as old. The mute reports seen on the box came within a few milliseconds; the rest is margin. The one volume report
  // seen came before the completion, so for a level this second is carried over from the mute. What it costs, in this
  // time and while the command is on its way (up to EchoWindow): a mute or unmute made on the speaker is not copied to
  // the console, nor is a report of the level before ours, with the mute it carries. That includes a speaker that
  // accepts our level and does not apply it: its report is dropped, and we hold our level until it reports again.
  private static readonly TimeSpan SettleWindow = TimeSpan.FromSeconds(1);

  /// <summary>AUD-117: no mute is repeated once this many are in the echo memory.</summary>
  private const int MaxMutesInEchoWindow = 3;
  private static readonly TimeSpan EchoInFlightLimit = TimeSpan.FromSeconds(35);

  // The least distance from a recent push (or beyond the range recent pushes span) at which a
  // reported level is still recognised as their echo (see IsRecentVolumePush) — the same 0.01 the
  // baseline comparison uses. Widened to just over half the speaker's own volume step when it
  // reports one (EchoLevelTolerance).
  private const float MinEchoLevelTolerance = 0.01f;

  // Hostile re-review M2: the volume step the connected speaker reports in its receiver status
  // (SharpCaster 3.0.0 Volume.StepInterval — e.g. 0.05, or 1/15 on a 15-detent speaker), or NaN
  // while it has reported none. In the Cast protocol it is the speaker's own up/down increment; a
  // speaker that ALSO quantises SET_VOLUME to it would report our 0.50 on a 1/15 step as 0.5333.
  // That rounding is assumed device behaviour, not measured on the box's speakers. Taken from every receiver status (the initial read's
  // included) and from the initial read itself; a status without one leaves it as it was. Values
  // outside (0, MaxSpeakerStepInterval] are ignored, so a nonsense report cannot widen the echo
  // tolerance into absorbing every change. Reset per connection (ResetSpeakerStateForNewConnection).
  // Accessed through Volatile only.
  private float _speakerStepInterval = float.NaN;
  private const float MaxSpeakerStepInterval = 0.25f;
  private readonly TimeProvider _timeProvider;
  private readonly object _echoLock = new();
  private readonly List<EchoPush<float>> _recentVolumePushes = new();
  private readonly List<EchoPush<bool>> _recentMutePushes = new();

  /// <summary>One command recorded in the echo memory. Mutated only under <c>_echoLock</c>.</summary>
  private sealed class EchoPush<T>(T value, long stamp)
  {
    public T Value { get; } = value;

    /// <summary>
    /// What our baseline said the speaker held before this command. Set for levels only, and to NaN, which matches
    /// nothing, once the speaker reports a level of its own.
    /// </summary>
    public T? Before { get; set; }
    public long Stamp { get; set; } = stamp;
    public bool InFlight { get; set; } = true;
  }

  // AUD-81: console-driven SET_VOLUME coalescing. At most one drain runs per output; a
  // request made while it runs overwrites the single pending target (latest wins) and is sent
  // when the in-flight push completes. These fields, and _externalChangeSerial, are written only
  // inside _consoleVolumeLock, which is never held across an await; _latestConsoleTarget is also
  // read unlocked (through Volatile) by KnownSpeakerLevel.
  private readonly object _consoleVolumeLock = new();
  private (float Level, int Generation, float ConsoleLevel)? _pendingConsoleVolume;
  private Task<CastConsoleVolumeResult>? _consoleVolumeDrain;
  private float _latestConsoleTarget = float.NaN;

  // AUD-81 follow-up (box UAT 2026-10-01): a SET_VOLUME that CHANGES the level unmutes the
  // speaker — measured on a Google Home Mini, which went from muted to unmuted under a muted console
  // when the console moved 30 % → 45 % (a SET_VOLUME of the level it already held did not unmute it).
  // So while the console is muted no level is sent: the drain parks the latest target here instead
  // (latest wins), and the console's unmute sends it BEFORE the SET_MUTE false
  // (ApplyHeldConsoleVolumeAsync), so the speaker comes back at the level the console asked for.
  // A held level is NOT remembered for AUD-80 while held — the speaker does not hold it — but only
  // when the drain that sends it completes, once per burst like any console level. Dropped by a
  // change reported by the speaker (the newer truth, like a queued target), by a new connection, by
  // a newer level actually sent, and by DiscardHeldConsoleVolume (the console came back to the
  // speaker's own level). Guarded by _consoleVolumeLock.
  private (float Level, int Generation, float ConsoleLevel)? _heldConsoleVolume;

  // AUD-81 (pre-merge review L1/L2): bumped, together with the _connectionVolume write, by every
  // external speaker change OnReceiverStatusChanged reports. The volume drain records a level it
  // sent as the connection's level only if no external change landed while that send was on the
  // network (and its connection is still the published one) — otherwise the speaker's own report
  // is the newer truth and must not be overwritten.
  private int _externalChangeSerial;

  // AUD-81 (pre-merge review L4): console-driven SET_MUTE coalescing, the same one-slot,
  // latest-wins drain as the volume's. Guarded by _consoleMuteLock, never held across an await.
  private readonly object _consoleMuteLock = new();
  private PendingConsoleMute? _pendingConsoleMute;
  private Task<(bool? Applied, float? LevelBeforeUnmute)>? _consoleMuteDrain;

  /// <summary>
  /// A console mute request. <paramref name="Reassert"/>: a mute re-asserted because a level push
  /// of ours unmuted the speaker, or it reported itself unmuted while a mute of ours was settling (see
  /// <c>OnReceiverStatusChanged</c>) — sent only if the console is
  /// still muted when its turn comes, so it can never land on a console unmuted meanwhile.
  /// </summary>
  private readonly record struct PendingConsoleMute(bool Muted, int Generation, bool Reassert);

  // AUD-81 (pre-merge review M1): set on the raising thread for exactly the duration of a
  // CastVolumeChanged raised for a change made ON THE SPEAKER. AudioStateUpdateService copies
  // that change into master volume and mute synchronously inside the event, so the follower's
  // mixer handlers run on this thread while it is set and can tell a speaker re-sync from a
  // console move without comparing floats. [ThreadStatic], so an owner check keeps one output's
  // mark from being read by another.
  [ThreadStatic] private static GoogleCastOutput? t_speakerChangeOwner;
  [ThreadStatic] private static float t_speakerChangeLevel;

  // AUD-81: the generation of the connection this application muted because the console was
  // muted (or re-armed for, F11 — see _consoleMutedDeviceId), or -1. A deliberate teardown of that connection stops the receiver application and
  // then unmutes the speaker, so it is not left muted for its next user (and is left muted when
  // the stop cannot be confirmed — see ReleaseConsoleMuteAsync). Accessed through
  // Interlocked/Volatile only.
  private int _consoleMutedGeneration = -1;

  // AUD-81 (hostile review round 3, LOW-2): true once this connection has OBSERVED the speaker's mute
  // state — an initial read, a receiver status, or a SET_MUTE of ours that was sent — so that
  // _lastSetMute is an observation rather than the "not muted" ResetSpeakerStateForNewConnection
  // sets. Reset per connection. A status raised by a handler left attached to a torn-down client
  // can set it for the next connection (C-126, as for RememberVolume). Volatile only.
  private bool _speakerMuteObserved;

  // AUD-81 (hostile review F11): the ChromecastDeviceInfo.Id of the speaker this application last
  // muted for the console and has not seen unmuted since, or null. Unlike the generation mark
  // above it survives a LOST connection — a lost speaker stays muted — so that a later connection
  // to the same device whose initial read shows it muted re-arms the mark (RecallConsoleMuteAsync)
  // instead of leaving a speaker nobody will unmute under an unmuted console. Cleared by an
  // acknowledged console unmute or teardown unmute of that device, by an unmute observed on it,
  // and by a connection to it whose initial read shows it unmuted. One slot: muting a different
  // device for the console replaces it — and so does the late acknowledgement of a console mute
  // whose connection has since been superseded (the drain records the device it sent to). In-process
  // only, never persisted: after a radio-api restart it is gone, and a speaker left muted by a lost
  // connection before the restart is treated like one muted on its own side (not unmuted for the
  // console). Guarded by _consoleMuteLock.
  //
  // What it cannot tell (hostile re-review L2/L3): "still muted by us" from "unmuted, then muted
  // again by the owner on the speaker while we were disconnected" — nothing was observed in
  // between — so in that case the re-armed mark lets the activation reconcile unmute an owner's
  // mute. And it is keyed by ChromecastDeviceInfo.Id, which can differ between the cached and the
  // live record of one speaker (ConnectAsync's "matched by IP (ID mismatch)" path): a reconnect
  // through the other Id misses the recall, and the speaker stays muted — the safe direction.
  private string? _consoleMutedDeviceId;

  // AUD-81: set once by CastConsoleVolumeFollower. The console's mute state, read when
  // streaming starts, and the logger the console lines go to (Radio.Audio.Cast is held at Warning:
  // LOG-2's Radio.Infrastructure.Audio override held this code there as ...Audio.Outputs, and ARCH-3c
  // kept that level with an override of its own; the follower's namespace is not held).
  private Func<bool>? _isConsoleMuted;
  private ILogger? _consoleLogger;

  // Bound on a console-driven SET_VOLUME/SET_MUTE; and on the receiver-application stop and the
  // unmute sent before a teardown. Timed by _timeProvider (hostile review F9), the same clock as
  // the echo window. A timed-out command is abandoned, not cancelled: its send stays in flight in
  // SharpCaster, and its echo entry with it.
  private static readonly TimeSpan ConsoleCommandTimeout = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan TeardownUnmuteTimeout = TimeSpan.FromSeconds(2);
  private static readonly TimeSpan TeardownAppStopTimeout = TimeSpan.FromSeconds(3);

  // AUD-54 (1). The ReceiverChannel that currently carries OnReceiverStatusChanged, so
  // SubscribeToReceiverStatus can detach it from there before attaching it elsewhere.
  // Read and written only inside _receiverStatusSubscriptionLock, which guards nothing else
  // and is never held across an await.
  private ReceiverChannel? _receiverStatusSubscribedChannel;
  private readonly object _receiverStatusSubscriptionLock = new();

  // AUD-80: the level the current connection should hold on the device — the volume
  // remembered for it, else the level it reported when first seen, else NaN (unknown).
  // SyncVolumeAfterStartAsync pushes this after the receiver app launches; NaN means
  // "leave the device alone". Written from the connect path and from SharpCaster's
  // status callback, so accessed through Volatile (a float write is atomic; a float?
  // would not be).
  private float _connectionVolume = float.NaN;

  // AUD-37 (review M5). True between a CastConnectOptions.HoldUntilReceiverConfirmed connect's
  // claim and ConfirmReceiverAvailable (or the next connect's claim, a disconnect, a handled
  // connection loss, or a re-initialise). While it
  // is set, OnReceiverStatusChanged absorbs status into the echo-filter baseline but neither
  // reports nor remembers it: the receiver may be running another sender's session, and its
  // volume is not ours. Read from SharpCaster's callback thread, hence volatile.
  private volatile bool _holdingForReceiverConfirmation;

  /// <inheritdoc />
  protected override ILogger Logger => _logger;

  /// <inheritdoc />
  public override AudioOutputType Type => AudioOutputType.GoogleCast;

  /// <summary>
  /// Event raised when a Chromecast device is discovered.
  /// </summary>
  public event EventHandler<ChromecastDeviceDiscoveredEventArgs>? DeviceDiscovered;

  /// <summary>
  /// Event raised when connected to a Chromecast device.
  /// </summary>
  public event EventHandler<ChromecastConnectedEventArgs>? Connected;

  /// <summary>
  /// Event raised when disconnected from a Chromecast device.
  /// </summary>
  public event EventHandler<ChromecastDisconnectedEventArgs>? Disconnected;

  /// <summary>
  /// Event raised with the Cast device's volume and mute state: once after each connect
  /// with the level the device holds after the initial sync — which may be a remembered
  /// level this application just pushed (AUD-80) — flagged <c>IsInitialSync</c>; and
  /// whenever the state changes externally (Google Home app, voice command, physical
  /// controls). Not fired for the device's confirmation of a level this application set.
  /// </summary>
  public event EventHandler<CastVolumeChangedEventArgs>? CastVolumeChanged;

  /// <summary>
  /// Gets the currently connected Chromecast device information.
  /// </summary>
  public ChromecastDeviceInfo? ConnectedDevice { get; private set; }

  /// <summary>
  /// AUD-37. The generation of the connection currently published, or -1 when none is. A
  /// lock-free read, so only good for an ownership check by a caller that compares it with
  /// <see cref="ConnectionGeneration"/> and its own <see cref="ConnectedDevice"/> reference.
  /// </summary>
  public int PublishedConnectionGeneration => Volatile.Read(ref _publishedGeneration);

  /// <summary>
  /// AUD-37. The newest connection generation: bumped by every connect attempt's claim and by
  /// every disconnect, loss or re-initialise. Greater than <see cref="PublishedConnectionGeneration"/>
  /// while a newer connect is in flight or after the published connection was taken down.
  /// A lock-free read.
  /// </summary>
  public int ConnectionGeneration => Volatile.Read(ref _connectionGeneration);

  /// <summary>
  /// Gets the Google Cast output options for external inspection (e.g., by controllers
  /// to determine the streaming mode).
  /// </summary>
  public GoogleCastOutputOptions Options => _options;

  /// <summary>
  /// Initializes a new instance of the <see cref="GoogleCastOutput"/> class.
  /// </summary>
  /// <param name="logger">The logger instance.</param>
  /// <param name="options">The Google Cast output options.</param>
  /// <param name="cacheRepository">Optional SQLite-backed cache repository.</param>
  /// <param name="metricsCollector">Optional metrics collector for streaming metrics.</param>
  /// <param name="volumeStore">
  /// Optional per-device volume memory (AUD-80). Without it every connection adopts the
  /// device's own level and nothing is restored.
  /// </param>
  /// <param name="timeProvider">
  /// Clock for the echo memory's window and for the timeouts on console-driven and teardown
  /// SET_VOLUME / SET_MUTE / application-stop commands (AUD-81). Defaults to
  /// <see cref="TimeProvider.System"/>.
  /// </param>
  public GoogleCastOutput(
    ILogger<GoogleCastOutput> logger,
    IOptions<AudioOutputOptions> options,
    ICastDeviceCache? cacheRepository = null,
    IMetricsCollector? metricsCollector = null,
    ICastDeviceVolumeStore? volumeStore = null,
    TimeProvider? timeProvider = null)
    : base("cast-output", "Google Cast Output",
        options?.Value?.GoogleCast?.DefaultVolume ?? 0.7f,
        options?.Value?.GoogleCast?.Enabled ?? false)
  {
    _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    _options = options?.Value?.GoogleCast ?? throw new ArgumentNullException(nameof(options));
    _cacheRepository = cacheRepository;
    _metricsCollector = metricsCollector;
    _volumeStore = volumeStore;
    _timeProvider = timeProvider ?? TimeProvider.System;
  }

  /// <inheritdoc />
  /// <remarks>
  /// Nothing in production assigns this output's <c>Volume</c>; the console reaches the speaker
  /// through <see cref="SetDeviceVolumeFromConsoleAsync"/> (AUD-81). Routed to the same coalesced,
  /// echo-recorded path so a future caller cannot bypass the echo memory.
  /// </remarks>
  protected override void OnVolumeChanged(float volume)
  {
    var target = GetConsoleVolumeTarget();
    if (target != null)
    {
      SetDeviceVolumeFromConsoleAsync(volume, target.Value.Generation)
        .SafeFireAndForget(_logger, "SetCastVolume");
    }
  }

  /// <inheritdoc />
  /// <remarks>Routed like <see cref="OnVolumeChanged"/>, to <see cref="SetDeviceMuteFromConsoleAsync"/>.</remarks>
  protected override void OnMuteChanged(bool muted)
  {
    var target = GetConsoleVolumeTarget();
    if (target != null)
    {
      SetDeviceMuteFromConsoleAsync(muted, target.Value.Generation)
        .SafeFireAndForget(_logger, "SetCastMute");
    }
  }

  /// <inheritdoc />
  public override async Task InitializeAsync(CancellationToken cancellationToken = default)
  {
    ValidateCanInitialize();

    State = AudioOutputState.Initializing;

    try
    {
      _logger.LogInformation("Initializing Google Cast output");

      // Swap in a fresh client under the lock, taking the old one as a snapshot.
      // Bumping the generation invalidates any connect still in flight — it will
      // discard itself rather than publish onto the client we just replaced.
      ChromecastClient? stale;
      await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
      try
      {
        _connectionGeneration++;
        _publishedGeneration = -1;
        // AUD-37: a hold belongs to the connection it was placed for, which this discards.
        _holdingForReceiverConfirmation = false;
        UnwatchConnectionLoss_Locked();
        stale = _client;
        _client = new ChromecastClient();
        _connectedReceiver = null;
        ConnectedDevice = null;
      }
      finally
      {
        _lifecycleLock.Release();
      }

      // Network work happens on the snapshot, outside the lock.
      if (stale != null)
      {
        UnsubscribeFromReceiverStatus(stale);
        try { await stale.DisconnectAsync().ConfigureAwait(false); }
        catch (Exception ex) { _logger.LogDebug(ex, "Error disconnecting previous Cast client during reinit"); }
      }

      State = AudioOutputState.Ready;
      _logger.LogInformation("Google Cast output initialized");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to initialize Google Cast output");
      State = AudioOutputState.Error;
      throw;
    }
  }

  /// <summary>
  /// Returns cached Cast devices without running mDNS discovery.
  /// Fast — no network I/O. Removes stale entries before returning.
  /// </summary>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>A list of cached Chromecast devices.</returns>
  public async Task<IReadOnlyList<ChromecastDeviceInfo>> GetCachedDevicesAsync(
    CancellationToken ct = default)
  {
    ThrowIfDisposed();

    var cachedDevices = await LoadCacheAsync();

    // Remove stale entries
    var expirationCutoff = DateTime.UtcNow.AddDays(-_options.CacheExpirationDays);
    var staleKeys = cachedDevices
      .Where(kv => kv.Value.LastSeen < expirationCutoff)
      .Select(kv => kv.Key)
      .ToList();
    foreach (var key in staleKeys)
    {
      cachedDevices.Remove(key);
    }

    _logger.LogDebug("Returning {Count} cached Cast devices", cachedDevices.Count);
    return cachedDevices.Values.Select(c => c.Device).ToList();
  }

  /// <summary>
  /// Discovers available Chromecast devices on the network.
  /// Merges live mDNS results with a persistent cache so previously seen
  /// devices remain available even if they are temporarily offline.
  /// </summary>
  /// <param name="cancellationToken">Cancellation token.</param>
  /// <returns>A list of discovered Chromecast devices.</returns>
  public async Task<IReadOnlyList<ChromecastDeviceInfo>> DiscoverDevicesAsync(
    CancellationToken cancellationToken = default)
  {
    ThrowIfDisposed();

    _logger.LogInformation(
      "Starting Chromecast device discovery (timeout: {Timeout}s)",
      _options.DiscoveryTimeoutSeconds);

    // Load persistent cache first (SQLite if available, fallback to JSON)
    var cachedDevices = await LoadCacheAsync();

    try
    {
      ChromecastLocator locator = new ChromecastLocator();
      var discoveredDevices = await locator.FindReceiversAsync(TimeSpan.FromSeconds(10));

      foreach (var device in discoveredDevices)
      {
        if (device?.DeviceUri == null)
        {
          _logger.LogDebug("Skipping discovered device with null DeviceUri");
          continue;
        }

        var deviceId = device.DeviceUri.ToString();

        var deviceInfo = new ChromecastDeviceInfo
        {
          Id = deviceId,
          FriendlyName = device.Name ?? "Unknown",
          IpAddress = device.DeviceUri.Host,
          Port = device.DeviceUri.Port,
          Model = device.Model ?? "Unknown"
        };

        // Update or add to cache
        cachedDevices[deviceId] = new CachedCastDevice
        {
          Device = deviceInfo,
          LastSeen = DateTime.UtcNow
        };

        // Keep the live receiver for connection (indexed by ID and by IP for fallback)
        _discoveredReceivers[deviceId] = device;
        _discoveredReceiversByIp[deviceInfo.IpAddress] = device;

        DeviceDiscovered?.Invoke(this, new ChromecastDeviceDiscoveredEventArgs { Device = deviceInfo });

        _logger.LogDebug(
          "Discovered Chromecast: {Name} at {IP}:{Port}",
          deviceInfo.FriendlyName, deviceInfo.IpAddress, deviceInfo.Port);
      }

      _logger.LogInformation("Discovered {Count} Chromecast device(s) via mDNS, {CacheCount} total cached",
        discoveredDevices.Count(), cachedDevices.Count);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Error during Chromecast device discovery");
    }

    // Remove stale entries
    var expirationCutoff = DateTime.UtcNow.AddDays(-_options.CacheExpirationDays);
    var staleKeys = cachedDevices
      .Where(kv => kv.Value.LastSeen < expirationCutoff)
      .Select(kv => kv.Key)
      .ToList();
    foreach (var key in staleKeys)
    {
      if (cachedDevices.TryGetValue(key, out var stale))
      {
        _discoveredReceiversByIp.TryRemove(stale.Device.IpAddress, out _);
      }
      cachedDevices.Remove(key);
      _discoveredReceivers.TryRemove(key, out _);
    }

    // Save merged cache
    await SaveCacheAsync(cachedDevices);

    return cachedDevices.Values.Select(c => c.Device).ToList();
  }

  /// <summary>
  /// Loads the persistent device cache. Uses SQLite if available, falling back to JSON.
  /// Migrates JSON data to SQLite on first load.
  /// </summary>
  private async Task<Dictionary<string, CachedCastDevice>> LoadCacheAsync()
  {
    // Try SQLite first
    if (_cacheRepository != null)
    {
      var sqliteCache = await _cacheRepository.GetAllAsync();

      // One-time migration: if JSON file exists and SQLite is empty, import from JSON
      if (sqliteCache.Count == 0 && !string.IsNullOrEmpty(_options.CacheFilePath) &&
          File.Exists(_options.CacheFilePath))
      {
        try
        {
          var json = await File.ReadAllTextAsync(_options.CacheFilePath);
          var jsonCache = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, CachedCastDevice>>(json);
          if (jsonCache != null && jsonCache.Count > 0)
          {
            _logger.LogInformation("Migrating {Count} Cast devices from JSON to SQLite", jsonCache.Count);
            await _cacheRepository.SaveAllAsync(jsonCache);
            sqliteCache = jsonCache;

            // Remove the old JSON file after successful migration
            File.Delete(_options.CacheFilePath);
            _logger.LogInformation("Deleted old JSON cache file: {Path}", _options.CacheFilePath);
          }
        }
        catch (Exception ex)
        {
          _logger.LogWarning(ex, "Failed to migrate Cast device cache from JSON to SQLite");
        }
      }

      return sqliteCache;
    }

    // Fallback to JSON file
    try
    {
      if (!string.IsNullOrEmpty(_options.CacheFilePath) && File.Exists(_options.CacheFilePath))
      {
        var json = await File.ReadAllTextAsync(_options.CacheFilePath);
        var cached = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, CachedCastDevice>>(json);
        if (cached != null)
        {
          _logger.LogDebug("Loaded {Count} cached Cast devices from JSON", cached.Count);
          return cached;
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to load Cast device cache");
    }

    return new Dictionary<string, CachedCastDevice>();
  }

  /// <summary>
  /// Saves the device cache. Uses SQLite if available, falling back to JSON.
  /// </summary>
  private async Task SaveCacheAsync(Dictionary<string, CachedCastDevice> cache)
  {
    if (_cacheRepository != null)
    {
      await _cacheRepository.SaveAllAsync(cache);
      var expirationCutoff = DateTime.UtcNow.AddDays(-_options.CacheExpirationDays);
      await _cacheRepository.RemoveStaleAsync(expirationCutoff);
      return;
    }

    // Fallback to JSON file
    try
    {
      var directory = Path.GetDirectoryName(_options.CacheFilePath);
      if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
      {
        Directory.CreateDirectory(directory);
      }

      var json = System.Text.Json.JsonSerializer.Serialize(cache, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
      await File.WriteAllTextAsync(_options.CacheFilePath!, json);
      _logger.LogDebug("Saved {Count} Cast devices to JSON cache", cache.Count);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to save Cast device cache");
    }
  }

  /// <summary>
  /// Prefix of the <see cref="InvalidOperationException"/> message <see cref="ConnectAsync(ChromecastDeviceInfo, CastConnectOptions, CancellationToken)"/> throws
  /// when its state guard refuses to connect (AUD-85). Callers match on this constant, not on a
  /// copy of the text, so the throw site and the match cannot drift apart.
  /// </summary>
  public const string ConnectRefusedByStatePrefix = "Cannot connect in state";

  /// <summary>
  /// Key under which that refusal's <see cref="Exception.Data"/> carries the
  /// <see cref="AudioOutputState"/> the guard refused (AUD-85). Read it with
  /// <see cref="TryGetConnectRefusedState"/>: the state at the moment of the refusal, which a
  /// later read of <see cref="AudioOutputBase.State"/> may no longer show.
  /// </summary>
  public const string ConnectRefusedStateDataKey = "Radio.GoogleCastOutput.ConnectRefusedState";

  /// <summary>
  /// The state <see cref="ConnectAsync(ChromecastDeviceInfo, CastConnectOptions, CancellationToken)"/>'s
  /// state guard refused, when <paramref name="exception"/> is that refusal; false for any other
  /// exception.
  /// </summary>
  public static bool TryGetConnectRefusedState(Exception exception, out AudioOutputState state)
  {
    ArgumentNullException.ThrowIfNull(exception);
    if (exception.Data[ConnectRefusedStateDataKey] is AudioOutputState refused)
    {
      state = refused;
      return true;
    }

    state = default;
    return false;
  }

  /// <summary>
  /// AUD-111. Waits until no other user Cast pick is in progress on this output, then holds the place
  /// until the returned handle is disposed. Two picks holding this never interleave.
  /// </summary>
  /// <remarks>
  /// Only <c>DevicesController.ConnectToCastDevice</c> takes it. The startup auto-connect, the
  /// fire-and-forget connect behind <c>POST /api/devices/output</c> and the reconnect watcher do not, so
  /// they can still overlap a pick; the controller's existing 409 answers and <c>ConnectAsync</c>'s state
  /// guard are what handle those.
  /// </remarks>
  /// <param name="timeout">How long to wait for the pick ahead to finish; <see cref="TimeSpan.Zero"/> only tries.</param>
  /// <param name="cancellationToken">Cancels the wait.</param>
  /// <returns>The handle that releases the place, or null when <paramref name="timeout"/> passed first.</returns>
  public async Task<IDisposable?> EnterConnectRequestAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
  {
    ThrowIfDisposed();
    return await _connectRequestGate.WaitAsync(timeout, cancellationToken).ConfigureAwait(false)
      ? new ConnectRequestRelease(_connectRequestGate)
      : null;
  }

  /// <summary>Releases a place taken by <see cref="EnterConnectRequestAsync"/>, once however often it is disposed.</summary>
  private sealed class ConnectRequestRelease(SemaphoreSlim gate) : IDisposable
  {
    private int _released;

    public void Dispose()
    {
      if (Interlocked.Exchange(ref _released, 1) == 0)
      {
        gate.Release();
      }
    }
  }

  /// <summary>
  /// Connects to a specific Chromecast device.
  /// </summary>
  /// <param name="device">The device to connect to.</param>
  /// <param name="cancellationToken">Cancellation token.</param>
  /// <returns>A task representing the async operation.</returns>
  public Task ConnectAsync(ChromecastDeviceInfo device, CancellationToken cancellationToken = default) =>
    ConnectAsync(device, CastConnectOptions.Default, cancellationToken);

  /// <summary>
  /// Connects to a specific Chromecast device, as <paramref name="options"/> says.
  /// </summary>
  /// <param name="device">The device to connect to.</param>
  /// <param name="options">How to connect; <see cref="CastConnectOptions.Default"/> is a user's connect.</param>
  /// <param name="cancellationToken">Cancellation token.</param>
  /// <returns>A task representing the async operation.</returns>
  public async Task ConnectAsync(
    ChromecastDeviceInfo device, CastConnectOptions options, CancellationToken cancellationToken = default)
  {
    ThrowIfDisposed();
    ArgumentNullException.ThrowIfNull(device);
    ArgumentNullException.ThrowIfNull(options);

    // Recover from Error state by reinitializing
    if (State == AudioOutputState.Error)
    {
      _logger.LogInformation("Recovering from Error state before connecting");
      await InitializeAsync(cancellationToken);
    }

    // Stop streaming before switching to a new device, and remember to restart after
    var wasStreaming = State == AudioOutputState.Streaming;
    if (wasStreaming)
    {
      _logger.LogInformation("Stopping current Cast stream before connecting to new device");
      await StopAsync(cancellationToken);
    }

    var guardState = State;
    if (guardState != AudioOutputState.Ready && guardState != AudioOutputState.Stopped)
    {
      var refused = new InvalidOperationException(
        $"{ConnectRefusedByStatePrefix} {guardState}. Output must be in Ready or Stopped state.");
      refused.Data[ConnectRefusedStateDataKey] = guardState;
      throw refused;
    }

    State = AudioOutputState.Connecting;

    // AUD-37 (M4). A client this attempt built for itself (the cached-device path); never
    // published unless the attempt succeeds, so on failure nothing else would close it.
    ChromecastClient? attemptClient = null;

    // Everything from here on must leave State somewhere recoverable. Connecting
    // is a dead end for this class: ConnectAsync refuses to run unless the state
    // is Ready/Stopped, and ValidateCanInitialize only accepts Created/Error — so
    // any path that returns while still Connecting wedges the output until the
    // process restarts. That includes the claim block below, which can throw
    // ObjectDisposedException on a disposed lock.
    try
    {
      // Claim this attempt. Anything that supersedes it (another connect, a
      // disconnect, disposal) bumps the generation, and the commit below then
      // abandons rather than publishing over the winner.
      //
      // AUD-81 (connect race; hostile review F1). The initial-sync mark is set HERE, at the
      // claim, before any network work — not after the publish. On a live-discovered device the
      // claim reuses _client, whose ReceiverChannel still carries OnReceiverStatusChanged from
      // the previous connection; a RECEIVER_STATUS arriving during ConnectChromecast, or between
      // the publish (which resets the echo baseline to its sentinels) and the subscribe, would
      // otherwise be compared with the previous speaker's baseline or with the sentinels and
      // reported as an EXTERNAL change — written to master volume, or unmuting a muted console.
      // While the mark is set such a status only re-baselines. It is cleared in the finally
      // below for THIS generation only (compare-and-swap), on every exit from the block: a
      // superseded or failed connect clears its own mark, and never lifts a newer connect's.
      int myGeneration;
      ChromecastClient? client;
      await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
      try
      {
        myGeneration = ++_connectionGeneration;
        client = _client;
        Volatile.Write(ref _initialSyncPendingGeneration, myGeneration);

        // AUD-37 (review M5). Set with the claim: every connect states its own hold, so a hold
        // cannot outlive the attempt that asked for it into a later connect's connection.
        _holdingForReceiverConfirmation = options.HoldUntilReceiverConfirmed;
      }
      finally
      {
        _lifecycleLock.Release();
      }

      try
      {
        _logger.LogInformation(
          "Connecting to Chromecast: {Name} at {IP}:{Port}",
          device.FriendlyName, device.IpAddress, device.Port);

        // Resolve the receiver into a LOCAL, so a concurrent teardown clearing
        // _connectedReceiver cannot null it out from under the connect below.
        // Try live discovery first by exact ID, then by IP (IDs can differ due to
        // URI normalization).
        ChromecastReceiver? receiver;
        if (_discoveredReceivers.TryGetValue(device.Id, out receiver))
        {
          _logger.LogDebug("Using live ChromecastReceiver from discovery (matched by ID)");
        }
        else if (_discoveredReceiversByIp.TryGetValue(device.IpAddress, out receiver))
        {
          _logger.LogInformation("Live ChromecastReceiver matched by IP {IP} (ID mismatch: cached={CachedId}, live={LiveId})",
            device.IpAddress, device.Id, receiver.DeviceUri);
        }
        else
        {
          // Device is from persistent cache, not live discovery.
          // Verify reachability with a TCP connect check before attempting full connection.
          var connectPort = await FindReachablePortAsync(device, cancellationToken).ConfigureAwait(false);

          var deviceUri = new Uri($"https://{device.IpAddress}:{connectPort}");
          _logger.LogInformation("TCP check passed, creating ChromecastReceiver from cache: {Uri}", deviceUri);

          // Create a fresh ChromecastClient for cached connections to avoid stale
          // socket state. Built locally and only published at commit time.
          var stale = client;
          client = new ChromecastClient();
          attemptClient = client;
          if (stale != null)
          {
            try { await stale.DisconnectAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogDebug(ex, "Error disconnecting previous Cast client for cached connection"); }
          }

          receiver = new ChromecastReceiver
          {
            DeviceUri = deviceUri,
            Port = connectPort,
            Name = device.FriendlyName,
            Model = device.Model
          };
        }

        if (client == null)
        {
          throw new InvalidOperationException("Client not initialized. Call InitializeAsync first.");
        }

        // AUD-84. Before every transport connect, never once per client: SharpCaster's own
        // DisconnectAsync swaps the guarded heartbeat channel back for an unguarded one,
        // and a client is reused across connects. The fault sink is bound to THIS attempt's
        // generation, so a report from a connection that has since been replaced is stale.
        var generationForFaults = myGeneration;
        SharpCasterCallbackGuard.TryHarden(
          client,
          fault => ReportConnectionLost(generationForFaults, "a SharpCaster background send failed", fault),
          _logger);

        if (ConnectRaceHookForTests != null)
        {
          await ConnectRaceHookForTests().ConfigureAwait(false);
        }

        _logger.LogDebug("Calling ConnectChromecast with URI: {Uri}", receiver.DeviceUri);
        if (ConnectTransportOverrideForTests != null)
        {
          await ConnectTransportOverrideForTests(receiver).ConfigureAwait(false);
        }
        else
        {
          await client.ConnectChromecast(receiver).ConfigureAwait(false);
        }

        // Publish only if nothing superseded us while we were on the network.
        if (!await TryPublishConnectionAsync(myGeneration, client, receiver, device, cancellationToken).ConfigureAwait(false))
        {
          _logger.LogWarning(
            "Cast connect to {Name} was superseded while connecting — discarding this connection",
            device.FriendlyName);
          try { await client.DisconnectAsync().ConfigureAwait(false); }
          catch (Exception ex) { _logger.LogDebug(ex, "Error discarding superseded Cast connection"); }

          // Hand the state machine back to the winner. Returning while still
          // Connecting would leave the output permanently unusable — and losing
          // this race is the NORMAL outcome of a teardown during startup
          // auto-connect, not an edge case.
          State = AudioOutputState.Ready;
          return;
        }

        // Still under the initial-sync mark set at the claim: the device answers the status
        // read below with a status that SharpCaster also raises as ReceiverStatusChanged, on
        // its own thread, possibly before the read's continuation has primed the echo
        // baseline. Such a status is part of the initial sync, never an external change.
        // Subscribe to receiver status changes for bidirectional volume sync
        SubscribeToReceiverStatus(client);

        // Read initial device volume. The generation goes with it: the read is a
        // network round-trip, and this connection can be superseded inside it.
        await SyncInitialVolumeAsync(client, myGeneration, device, options.HoldUntilReceiverConfirmed).ConfigureAwait(false);
      }
      finally
      {
        Interlocked.CompareExchange(ref _initialSyncPendingGeneration, -1, myGeneration);
      }

      Connected?.Invoke(this, new ChromecastConnectedEventArgs { Device = device });

      _logger.LogInformation(
        "Connected to Chromecast: {Name}",
        device.FriendlyName);

      State = AudioOutputState.Ready;

      // Resume streaming if we auto-stopped to switch devices
      if (wasStreaming)
      {
        _logger.LogInformation("Restarting Cast stream after device switch");
        await StartAsync(cancellationToken).ConfigureAwait(false);
      }
    }
    catch (Exception ex)
    {
      // AUD-37 (review M3): an automatic retry's failure is expected and its caller reports it;
      // at Error it would reach journald on every attempt.
      _logger.Log(
        options.AutomaticAttempt ? LogLevel.Debug : LogLevel.Error,
        ex, "Failed to connect to Chromecast: {Name}", device.FriendlyName);
      State = AudioOutputState.Error;

      // AUD-37 (M4). A client built by this attempt and never published would otherwise be
      // left open: if ConnectChromecast got past its TLS handshake, SharpCaster has started
      // its receive loop and heartbeat timer, which the callback guard re-arms after every
      // elapse. Not awaited, so the caller sees the failure at once — DisconnectAsync stops
      // the heartbeat synchronously, before its first await.
      if (attemptClient != null && !ReferenceEquals(attemptClient, Volatile.Read(ref _client)))
      {
        _ = DiscardUnpublishedClientAsync(attemptClient);
      }

      throw;
    }
  }

  /// <summary>
  /// AUD-37 (M4). Closes a client a failed connect built and never published. Bounded and
  /// never throws: on a client whose transport never came up, SharpCaster's DisconnectAsync
  /// awaits a receive loop that was never started, after it has already stopped the heartbeat
  /// and disposed the socket — so the bound only abandons that final await.
  /// </summary>
  private async Task DiscardUnpublishedClientAsync(ChromecastClient client)
  {
    try
    {
      await client.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: closing the client of a failed connect did not complete cleanly");
    }
  }

  /// <summary>
  /// AUD-37. Asks the connected receiver which applications it is running, fresh from the
  /// device. Throws when no device is connected or the read fails or times out (10 s).
  /// </summary>
  /// <returns>The running applications' ids; empty when nothing is running.</returns>
  /// <remarks>
  /// The client is taken from the published connection as one snapshot under <c>_lifecycleLock</c>
  /// (AUD-81's <see cref="SnapshotPublishedConnectionAsync"/>), never from unlocked reads of
  /// <c>_client</c> and <c>_connectedReceiver</c>. SharpCaster raises the GET_STATUS response as a
  /// <c>ReceiverStatusChanged</c> too, so the read is counted in <c>_diagnosticReadsPending</c> from
  /// before the request until the read itself completes (not when the 10 s bound gives up), as
  /// <see cref="ReadSpeakerVolumeAsync"/> does: its reply only re-baselines the echo filter and is
  /// never reported as an external change.
  /// </remarks>
  public async Task<IReadOnlyList<string>> GetRunningApplicationIdsAsync(CancellationToken cancellationToken = default)
  {
    ThrowIfDisposed();

    var connection = await SnapshotPublishedConnectionAsync().ConfigureAwait(false)
      ?? throw new InvalidOperationException("No Chromecast device connected");

    Interlocked.Increment(ref _diagnosticReadsPending);
    Task<ChromecastStatus?> read;
    try
    {
      read = ReceiverApplicationsStatusReadOverrideForTests != null
        ? ReceiverApplicationsStatusReadOverrideForTests()
        : connection.Client.ReceiverChannel.GetChromecastStatusAsync();
    }
    catch
    {
      Interlocked.Decrement(ref _diagnosticReadsPending);
      throw;
    }

    _ = read.ContinueWith(
      _ => Interlocked.Decrement(ref _diagnosticReadsPending),
      CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    var status = await read.WaitAsync(TimeSpan.FromSeconds(10), _timeProvider, cancellationToken).ConfigureAwait(false)
      ?? throw new InvalidOperationException("The Cast receiver returned no status");

    return status.Applications?
      .Select(a => a.AppId)
      .Where(id => !string.IsNullOrEmpty(id))
      .ToList() ?? new List<string>();
  }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Stands in for the receiver channel's GET_STATUS in
  /// <see cref="GetRunningApplicationIdsAsync"/>. <b>Why the real path is unreachable:</b> no fake
  /// socket speaks the Cast protocol. <b>NOT covered by this seam:</b> SharpCaster's request and its
  /// status parsing. The connection snapshot, the <c>_diagnosticReadsPending</c> bracketing, the bound
  /// and the result mapping are real. Null (and therefore free) in production.
  /// </summary>
  internal Func<Task<ChromecastStatus?>>? ReceiverApplicationsStatusReadOverrideForTests { get; set; }

  /// <summary>
  /// AUD-37 (review M5). Ends the hold a <see cref="CastConnectOptions.HoldUntilReceiverConfirmed"/>
  /// connect placed: the caller has established the receiver is free for us. From here receiver
  /// status changes are reported and remembered as for any connection, and the remembered level
  /// the connect held back is still this connection's level, which
  /// <see cref="SyncVolumeAfterStartAsync"/> pushes when <c>StartAsync</c> has launched our receiver
  /// application and started streaming.
  /// Pushes nothing itself. A no-op when no hold is in place.
  /// <para>AUD-81 (F11): the console-mute recall the held connect deferred runs here, before the
  /// hold ends and before <c>StartAsync</c>'s start-time mute and the after-start push read the mark.
  /// It uses the speaker's mute as this connection last observed it (the initial read, or a status
  /// absorbed during the hold), and only when it observed one: after a failed initial read nothing
  /// is re-armed, as for an unheld connect.</para>
  /// </summary>
  public void ConfirmReceiverAvailable()
  {
    if (!_holdingForReceiverConfirmation)
    {
      return;
    }

    string? recalledName = null;
    try
    {
      _lifecycleLock.Wait();
      try
      {
        var connection = SnapshotPublishedConnection_Locked();
        // Round-4 M-1 order: the flag first, then the baseline, so a true flag is never paired with
        // the per-connection "not muted" reset.
        if (connection != null && Volatile.Read(ref _speakerMuteObserved) &&
            RecallConsoleMute_Locked(connection.Generation, connection.Device.Id, _lastSetMute))
        {
          recalledName = connection.Device.FriendlyName;
        }
      }
      finally
      {
        _lifecycleLock.Release();
      }
    }
    catch (ObjectDisposedException)
    {
      // Disposed: nothing to recall.
    }
    finally
    {
      _holdingForReceiverConfirmation = false;
    }

    if (recalledName != null)
    {
      LogConsoleMuteRecalled(recalledName);
    }
  }

  /// <summary>
  /// AUD-37 (review M5). True while the current connection was made with
  /// <see cref="CastConnectOptions.HoldUntilReceiverConfirmed"/> and not yet confirmed.
  /// </summary>
  public bool IsHoldingForReceiverConfirmation => _holdingForReceiverConfirmation;

  /// <summary>
  /// Publishes a completed connection, but only if this attempt is still the
  /// current one. Returns false when a newer connect, a disconnect, or disposal
  /// superseded it while it was on the network — in which case the caller owns
  /// tearing down what it built.
  /// </summary>
  private async Task<bool> TryPublishConnectionAsync(
    int generation,
    ChromecastClient client,
    ChromecastReceiver receiver,
    ChromecastDeviceInfo device,
    CancellationToken cancellationToken)
  {
    await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
    try
    {
      if (_connectionGeneration != generation)
      {
        return false;
      }

      _client = client;
      _connectedReceiver = receiver;
      ConnectedDevice = device;
      _publishedGeneration = generation;
      ResetSpeakerStateForNewConnection();
      WatchForConnectionLoss_Locked(client, generation);
      Name = $"Cast: {device.FriendlyName}";
      return true;
    }
    finally
    {
      _lifecycleLock.Release();
    }
  }

  /// <summary>
  /// Forgets everything this output believed about the PREVIOUS connection's speaker, as a new
  /// connection is published (AUD-81, pre-merge review M2). Called inside the publish section.
  /// </summary>
  /// <remarks>
  /// The echo baseline used to survive across connections. After a console-muted speaker was
  /// LOST, <c>_lastSetMute</c> stayed true, so on a reconnect whose initial read failed the
  /// start-time mute concluded the speaker was already muted and streamed to it unmuted under a
  /// muted console. Now an unread speaker is "unknown", which the start-time mute treats as
  /// unmuted (it sends the mute). Takes only the short echo/console locks, never an await, so it
  /// keeps the publish section await-free. Leaves <c>_consoleMutedDeviceId</c> alone: that is
  /// about the device, not the connection (see <see cref="RecallConsoleMuteAsync"/>).
  /// </remarks>
  private void ResetSpeakerStateForNewConnection()
  {
    _lastSetVolume = -1f;
    _lastSetMute = false;
    // AUD-112: nothing has been launched on the new connection yet.
    _launchedApplicationId = null;
    Volatile.Write(ref _speakerMuteObserved, false);
    Volatile.Write(ref _speakerStepInterval, float.NaN);
    Interlocked.Exchange(ref _consoleMutedGeneration, -1);

    lock (_echoLock)
    {
      _recentVolumePushes.Clear();
      _recentMutePushes.Clear();
    }

    lock (_consoleVolumeLock)
    {
      _pendingConsoleVolume = null;
      _heldConsoleVolume = null;
      Volatile.Write(ref _latestConsoleTarget, float.NaN);
      Volatile.Write(ref _connectionVolume, float.NaN);
    }

    lock (_consoleMuteLock)
    {
      _pendingConsoleMute = null;
    }
  }

  /// <summary>
  /// Disconnects from the currently connected Chromecast device.
  /// </summary>
  /// <param name="cancellationToken">Cancellation token.</param>
  /// <returns>A task representing the async operation.</returns>
  public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
    DisconnectAsync(automaticAttempt: false, cancellationToken);

  /// <summary>
  /// Disconnects from the currently connected Chromecast device.
  /// </summary>
  /// <param name="automaticAttempt">
  /// AUD-37 (review M3): the reconnect watcher's tear-down; a failure is logged at Debug instead
  /// of Error. It is still thrown.
  /// </param>
  /// <param name="cancellationToken">Cancellation token.</param>
  /// <returns>A task representing the async operation.</returns>
  public async Task DisconnectAsync(bool automaticAttempt, CancellationToken cancellationToken)
  {
    ThrowIfDisposed();

    // Take the connection state out from under any in-flight connect FIRST,
    // then do the network work on the snapshot. Bumping the generation here is
    // what lets a teardown preempt a connect parked in an uncancellable
    // SharpCaster call instead of queueing behind it — queueing would convert
    // this race into a multi-second hang on the output picker.
    ChromecastClient? client;
    ChromecastDeviceInfo? disconnectedDevice;
    ChromecastReceiver? disconnectedReceiver;
    bool hadConnection;
    bool wasHeld;
    int closedGeneration;
    await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
    try
    {
      closedGeneration = _publishedGeneration;
      _connectionGeneration++;
      _publishedGeneration = -1;
      wasHeld = _holdingForReceiverConfirmation;
      _holdingForReceiverConfirmation = false;
      UnwatchConnectionLoss_Locked();
      hadConnection = _connectedReceiver != null;
      disconnectedReceiver = _connectedReceiver;
      client = _client;
      disconnectedDevice = ConnectedDevice;
      _connectedReceiver = null;
      ConnectedDevice = null;
    }
    finally
    {
      _lifecycleLock.Release();
    }

    CancelPendingMetadataUpdate();

    if (!hadConnection)
    {
      // Debug, not Warning (AUD-54 ②, AUD-84 follow-up 3): this is the normal outcome of a
      // teardown after a handled connection loss, which has already cleared the connection.
      _logger.LogDebug("Disconnect requested but no Chromecast device is connected");
      return;
    }

    try
    {
      _logger.LogInformation("Disconnecting from Chromecast: {Name}", disconnectedDevice?.FriendlyName);

      // AUD-81: before closing, so the speaker is not left muted by a muted console. Usually a
      // no-op — StopAsync has released it — but DisposeAsync reaches here without a StopAsync,
      // and a release StopAsync could not complete (receiver application not confirmed stopped)
      // is retried here. Either way the application is stopped before any unmute.
      // AUD-37 (review M5): never for a connection still held for receiver confirmation — the
      // reconnect watcher's stand-down from a receiver busy with another sender. That connection
      // was never ours to mute (the F11 recall waits for the confirmation), and the stand-down
      // must send no Cast message at all: no application stop, no unmute.
      if (!wasHeld)
      {
        await ReleaseConsoleMuteAsync(client, closedGeneration, disconnectedDevice, disconnectedReceiver).ConfigureAwait(false);
      }

      UnsubscribeFromReceiverStatus(client);

      if (client != null)
      {
        await client.DisconnectAsync().ConfigureAwait(false);
      }

      Name = "Google Cast Output";

      Disconnected?.Invoke(this, new ChromecastDisconnectedEventArgs
      {
        Device = disconnectedDevice,
        Reason = "User requested disconnect"
      });

      State = AudioOutputState.Ready;
      _logger.LogInformation("Disconnected from Chromecast");
    }
    catch (Exception ex)
    {
      _logger.Log(automaticAttempt ? LogLevel.Debug : LogLevel.Error, ex, "Error disconnecting from Chromecast");
      throw;
    }
  }

  /// <inheritdoc />
  public override Task StartAsync(CancellationToken cancellationToken = default) =>
    StartAsync(automaticAttempt: false, cancellationToken);

  /// <summary>
  /// <see cref="StartAsync(CancellationToken)"/>, for a caller that says whether this is an
  /// automatic retry.
  /// </summary>
  /// <param name="automaticAttempt">
  /// AUD-37 (review M3): the reconnect watcher's start; a failure is logged at Debug instead of
  /// Error (the watcher reports it). It is still thrown.
  /// </param>
  /// <param name="cancellationToken">Cancellation token.</param>
  public async Task StartAsync(bool automaticAttempt, CancellationToken cancellationToken)
  {
    ValidateCanStart();

    if (_connectedReceiver == null)
    {
      _logger.LogInformation("No Chromecast device connected yet — output ready, waiting for device connection");
      State = AudioOutputState.Ready;
      return;
    }

    // AUD-37 (final review M-1): the connection this start is for. A teardown (DisconnectAsync,
    // InitializeAsync, a handled loss, disposal) or a newer connect changes it, and the start
    // then abandons itself at its next check instead of streaming on a connection nobody owns —
    // see StartIsStillCurrentAsync for exactly where the checks are and what they leave open.
    var startGeneration = Volatile.Read(ref _publishedGeneration);
    var startDeviceName = ConnectedDevice?.FriendlyName;
    DirectChannelStart? directStart = null;

    try
    {
      var startTimer = System.Diagnostics.Stopwatch.StartNew();
      _logger.LogInformation("Starting Google Cast output (mode: {Mode})", _options.StreamingMode);

      var configuredDirect = IsDirectChannelConfigured;
      var device = ConnectedDevice;
      var model = ResolveConnectedModel();
      CastStreamingDecision? decision = null;

      if (_client != null)
      {
        // AUD-112: a speaker already known to be unable to play DirectChannel (by its model, or
        // because its receiver said so on an earlier start) is sent HttpMp3 via the fallback
        // receiver straight away — the DirectChannel receiver is never launched on it.
        var known = configuredDirect ? KnownDirectChannelIncapability(device?.Id, model) : null;
        var useDirect = configuredDirect && known == null;
        var applicationId = configuredDirect && !useDirect
          ? _options.HttpMp3FallbackApplicationId
          : _options.ApplicationId;

        if (known != null)
        {
          LogDirectChannelFallback(device, model, known.Value.Reason);
        }

        var launchStatus = await LaunchReceiverApplicationAsync(applicationId, startTimer, cancellationToken)
          .ConfigureAwait(false);

        // The launch is the long network wait; nothing of this start's own exists yet.
        await ThrowIfStartSupersededAsync(startGeneration).ConfigureAwait(false);

        // Branch on streaming mode
        if (useDirect)
        {
          var outcome = await StartDirectChannelAsync(launchStatus, device, startGeneration, cancellationToken);
          directStart = outcome.Created;
          if (outcome.NeedsFallbackReceiver)
          {
            // The DirectChannel receiver said it cannot play. What this start created for it is
            // already removed; launch the fallback receiver (it replaces ours on the device) and
            // stream HttpMp3 to it. Re-checked first: do not relaunch on a connection that a
            // teardown took while the probe waited.
            await ThrowIfStartSupersededAsync(startGeneration).ConfigureAwait(false);
            LogDirectChannelFallback(device, model, outcome.FallbackReason!);
            applicationId = _options.HttpMp3FallbackApplicationId;
            await LaunchReceiverApplicationAsync(applicationId, startTimer, cancellationToken).ConfigureAwait(false);
            await ThrowIfStartSupersededAsync(startGeneration).ConfigureAwait(false);
            await StartHttpMp3FallbackAsync(device, cancellationToken).ConfigureAwait(false);
          }

          decision = new CastStreamingDecision(
            device?.FriendlyName, model, _options.StreamingMode,
            directStart != null ? "DirectChannel" : "HttpMp3", applicationId,
            outcome.Capability, outcome.FallbackReason);
        }
        else if (configuredDirect)
        {
          await StartHttpMp3FallbackAsync(device, cancellationToken).ConfigureAwait(false);
          decision = new CastStreamingDecision(
            device?.FriendlyName, model, _options.StreamingMode, "HttpMp3", applicationId,
            known!.Value.Capability, known.Value.Reason);
        }
        else
        {
          await StartHttpMp3Async(cancellationToken);
          decision = new CastStreamingDecision(
            device?.FriendlyName, model, _options.StreamingMode, "HttpMp3", applicationId,
            DirectChannelCapability.NotChecked, null);
        }
      }

      // Every mode's path, the no-client one included: never mark Streaming (nor enabled) a
      // connection that was torn down or replaced while this start was on the network.
      await ThrowIfStartSupersededAsync(startGeneration).ConfigureAwait(false);

      _effectiveDirectChannel = directStart != null;
      if (decision != null)
      {
        _streamingDecision = decision;
      }

      IsEnabledInternal = true;
      State = AudioOutputState.Streaming;

      await OnReachedStreamingAsync().ConfigureAwait(false);

      _logger.LogInformation("Google Cast output started streaming to {Name} (mode: {Mode}, setupMs: {SetupMs})",
        ConnectedDevice?.FriendlyName, decision?.EffectiveMode ?? _options.StreamingMode, startTimer.ElapsedMilliseconds);
    }
    catch (CastStartSupersededException)
    {
      // Not a failure, and State is left as the teardown set it (Ready, Stopped or Error) — Error
      // here would overwrite it. Returns normally, as the start did before this check existed, so
      // no caller sees a new exception; a caller that needs to know reads State (the reconnect
      // host re-checks that the connection is still its own).
      await AbandonSupersededStartAsync(directStart).ConfigureAwait(false);
      _logger.Log(automaticAttempt ? LogLevel.Debug : LogLevel.Information,
        "Cast: start on {Name} abandoned — its connection was closed or replaced while it was starting",
        startDeviceName ?? "<unknown device>");
    }
    catch (Exception ex)
    {
      _logger.Log(automaticAttempt ? LogLevel.Debug : LogLevel.Error, ex, "Failed to start Google Cast output");
      State = AudioOutputState.Error;
      throw;
    }
  }

  /// <summary>
  /// What <see cref="StartAsync(bool, CancellationToken)"/> does the moment the output is <c>Streaming</c>. Never throws.
  /// </summary>
  /// <remarks>
  /// <para>Replays a connection loss reported while the start was still running: it was
  /// deferred, not dropped, and there is now a streaming output to rescue.</para>
  /// <para>AUD-81 (pre-merge review M3): then re-checks the console's mute. The start-time mute
  /// ran before <c>Streaming</c>, and until this point the follower ignored console changes
  /// (nothing is driven before <c>Streaming</c>), so a console mute made in between would
  /// otherwise be lost and the speaker would play out loud under a muted console. From here on
  /// the follower sees every change itself. A no-op when the speaker is already muted.</para>
  /// <para><c>internal</c> so a test can drive it: the <see cref="StartAsync(bool, CancellationToken)"/> that calls it
  /// needs a launched receiver application, which no offline test can produce.</para>
  /// </remarks>
  internal async Task OnReachedStreamingAsync()
  {
    ReplayDeferredConnectionLoss();

    try
    {
      await MuteForConsoleAtStartAsync().ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: the console mute re-check after reaching Streaming did not complete");
    }
  }

  /// <summary>
  /// Starts the DirectChannel streaming mode: sends Base64-encoded WAV chunks
  /// directly over a custom Cast message bus, bypassing HTTP entirely.
  /// </summary>
  /// <returns>
  /// <see cref="DirectChannelOutcome.Created"/>: what this start created and published in
  /// <c>_directStreaming</c>/<c>_directChannel</c>, so a start found superseded after this returns
  /// can remove exactly that; null on the HttpMp3 fallbacks. When
  /// <see cref="DirectChannelOutcome.NeedsFallbackReceiver"/> is set (AUD-112: the receiver
  /// reported it cannot play DirectChannel), nothing of this start's is left and nothing has been
  /// started: the caller launches the fallback receiver and streams HttpMp3.
  /// </returns>
  private async Task<DirectChannelOutcome> StartDirectChannelAsync(
    Sharpcaster.Models.ChromecastStatus.ChromecastStatus? launchStatus,
    ChromecastDeviceInfo? device,
    int startGeneration,
    CancellationToken cancellationToken)
  {
    if (_audioEngine == null)
    {
      // Pre-AUD-112 fallback, unchanged: HttpMp3 on the receiver already launched (see the
      // known-issues entry — on the DirectChannel receiver that loads media it does not play).
      _logger.LogWarning("Cast: DirectChannel mode requires audio engine — call SetAudioEngine() first. Falling back to HttpMp3.");
      await StartHttpMp3Async(cancellationToken);
      return new DirectChannelOutcome(null, DirectChannelCapability.NotChecked, "no audio engine for DirectChannel", false);
    }

    // Extract the transport ID from the launched application status.
    // This is the destination address for all custom messages to the receiver.
    var transportId = launchStatus?.Application?.TransportId;
    if (string.IsNullOrEmpty(transportId))
    {
      _logger.LogWarning("Cast: Could not get transport ID from launch status — falling back to HttpMp3");
      await StartHttpMp3Async(cancellationToken);
      return new DirectChannelOutcome(null, DirectChannelCapability.NotChecked, "no transport id in the launch status", false);
    }

    _logger.LogInformation(
      "Cast: Starting DirectChannel streaming — transport: {TransportId}, namespace: {Namespace}, chunk: {ChunkMs}ms",
      transportId, _options.DirectChannelNamespace, _options.DirectChannelChunkSizeMs);

    // Create the custom audio channel and wire it to the client.
    var channel = new DirectCastAudioChannel(_options.DirectChannelNamespace, _logger);
    channel.Client = _client!;
    _directChannel = channel;

    // Register the channel with SharpCaster's internal channel list (replacing any earlier
    // one for this namespace) so SharpCaster routes our namespace to it. SharpCaster v3.0.0
    // has no public RegisterChannel API, so we inject via reflection. Routing to the channel
    // is not delivery by itself: SharpCaster drops message types it does not know, so this also
    // registers the receiver's `pong` (AUD-92) — see the remarks on RegisterCustomChannel.
    RegisterCustomChannel(_client!, channel);

    // Create the streaming service. Its loss report is armed with the generation this start
    // is for; HandleConnectionLostAsync re-checks it under the lock, so a report that outlives
    // this connection is ignored. A start whose connection is torn down or replaced meanwhile
    // never starts this loop (the check just below), or stops it again (StartAsync's check
    // before Streaming) — see StartIsStillCurrentAsync for the window those checks leave.
    var streaming = new DirectCastStreamingService(
      _logger, _audioEngine, channel, _options, _metricsCollector,
      onSendsFailing: fault => ReportConnectionLost(
        startGeneration, "DirectChannel audio sends kept failing", fault));
    streaming.SetTransportId(transportId);
    _directStreaming = streaming;
    var created = new DirectChannelStart(streaming, channel);

    // AUD-112: ask the receiver whether it can play DirectChannel at all, before any audio is
    // sent. Bounded by DirectChannelCapabilityProbeTimeoutMs on the injected clock; anything but a
    // definite "no" keeps DirectChannel, so an old or silent receiver page behaves as before.
    DirectChannelProbeResult probe;
    try
    {
      probe = await ProbeDirectChannelCapabilityAsync(channel, streaming, transportId, device, cancellationToken)
        .ConfigureAwait(false);
    }
    catch
    {
      // Cancelled (or anything unexpected): remove what this start built, as any failed start must.
      await AbandonSupersededStartAsync(created).ConfigureAwait(false);
      throw;
    }

    // The probe can wait seconds. A teardown or a newer connect that overtook it must find nothing
    // of this start's left — and its result must not be remembered against, or logged for, a
    // device it was not about (pre-merge review M1).
    if (!await StartIsStillCurrentAsync(startGeneration).ConfigureAwait(false))
    {
      await AbandonSupersededStartAsync(created).ConfigureAwait(false);
      throw new CastStartSupersededException();
    }

    if (probe.Capability == DirectChannelCapability.UnsupportedReported)
    {
      // The device this start was for (captured by StartAsync before the launch), never whatever
      // is connected now.
      var deviceId = device?.Id;
      if (deviceId != null)
      {
        _directChannelUnsupportedDevices[deviceId] = probe.Reason!;
      }

      // Nothing has been streamed: remove the service (never started) and the channel, exactly as
      // an abandoned start does, then let the caller launch the fallback receiver.
      await AbandonSupersededStartAsync(created).ConfigureAwait(false);
      return new DirectChannelOutcome(null, probe.Capability, probe.Reason, true);
    }

    // AUD-81: mute for a muted console BEFORE the first chunk is sent. Repeated (as a no-op,
    // the speaker then being muted) by SyncVolumeAfterStartAsync below.
    await MuteForConsoleAtStartAsync().ConfigureAwait(false);

    // AUD-37 (final review M-1): after the mute, before the first chunk. The mute is a network
    // round-trip, and a teardown that overtook it must not find a send loop started after it.
    if (!await StartIsStillCurrentAsync(startGeneration).ConfigureAwait(false))
    {
      await AbandonSupersededStartAsync(created).ConfigureAwait(false);
      throw new CastStartSupersededException();
    }

    streaming.Start();

    // Sync volume to Cast device
    await SyncVolumeAfterStartAsync();
    return new DirectChannelOutcome(created, probe.Capability, null, false);
  }

  /// <summary>What one DirectChannel start created (AUD-37, final review M-1).</summary>
  private sealed record DirectChannelStart(DirectCastStreamingService Streaming, DirectCastAudioChannel Channel);

  /// <summary>
  /// The result of <see cref="StartDirectChannelAsync"/> (AUD-112). <paramref name="Created"/> is
  /// null on every HttpMp3 path. <paramref name="NeedsFallbackReceiver"/>: the receiver reported it
  /// cannot play DirectChannel and the caller must launch the fallback receiver and stream HttpMp3.
  /// </summary>
  private sealed record DirectChannelOutcome(
    DirectChannelStart? Created, string Capability, string? FallbackReason, bool NeedsFallbackReceiver);

  /// <summary>What the AUD-112 capability probe found.</summary>
  internal readonly record struct DirectChannelProbeResult(string Capability, string? Reason);

  /// <summary>How often the capability probe re-sends its ping while it waits (AUD-112).</summary>
  internal static readonly TimeSpan DirectChannelProbePingInterval = TimeSpan.FromMilliseconds(500);

  /// <summary>
  /// AUD-112. Sends a <c>ping</c> to the just-launched DirectChannel receiver, again every
  /// <see cref="DirectChannelProbePingInterval"/>, and waits — up to
  /// <c>DirectChannelCapabilityProbeTimeoutMs</c> on the injected <see cref="TimeProvider"/> — for a
  /// <c>pong</c> that says whether the receiver can play DirectChannel.
  /// </summary>
  /// <remarks>
  /// <para>Receiver v12 (<c>docs/receiver-direct-channel.html</c>) adds <c>webAudio</c> (whether
  /// <c>AudioContext</c> or <c>webkitAudioContext</c> exists) and <c>userAgent</c> to its pong.
  /// <c>webAudio: false</c> is the only answer that triggers the fallback. A pong without the field
  /// comes from a receiver page that predates v12 and ends the probe at once as unknown; no pong
  /// within the timeout is unknown too. Unknown keeps DirectChannel, as before AUD-112.</para>
  /// <para>Re-sent because the receiver can still be loading when the first ping arrives (the
  /// launch reply comes before the page has registered its message listener), and a message to a
  /// page that is not yet listening is lost. Every timer is created BEFORE the ping it guards is
  /// sent, so a test that observes a ping can advance a fake clock without racing timer creation.</para>
  /// <para>The pong reaches the channel only because <see cref="RegisterCustomChannel"/> adds
  /// <c>pong</c> to SharpCaster's private <c>MessageTypes</c> (AUD-92). The pong also feeds
  /// <see cref="DirectCastStreamingService.LastRttMs"/> through the service's own handler.</para>
  /// <para>Sends are not awaited before waiting: a stalled socket must not hold the probe past its
  /// timeout. In production a failed send is logged by <see cref="DirectCastStreamingService.SendPingAsync"/>
  /// itself, at Warning (it catches and returns false); the Debug continuation here only sees a
  /// fault from the test seam.</para>
  /// </remarks>
  private async Task<DirectChannelProbeResult> ProbeDirectChannelCapabilityAsync(
    DirectCastAudioChannel channel, DirectCastStreamingService streaming, string transportId,
    ChromecastDeviceInfo? device, CancellationToken cancellationToken)
  {
    var timeoutMs = _options.DirectChannelCapabilityProbeTimeoutMs;
    if (timeoutMs <= 0)
    {
      return new DirectChannelProbeResult(DirectChannelCapability.ProbeDisabled, null);
    }

    var report = new TaskCompletionSource<DirectChannelProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    void OnMessage(object? sender, string payload)
    {
      if (TryReadCapabilityReport(payload, out var result))
      {
        report.TrySetResult(result);
      }
    }

    channel.MessageReceived += OnMessage;
    using var timers = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    try
    {
      var deadline = Task.Delay(TimeSpan.FromMilliseconds(timeoutMs), _timeProvider, timers.Token);
      var pings = 0;
      while (true)
      {
        var retry = Task.Delay(DirectChannelProbePingInterval, _timeProvider, timers.Token);
        pings++;
        SendProbePing(channel, streaming, transportId);

        var first = await Task.WhenAny(report.Task, deadline, retry).ConfigureAwait(false);
        if (report.Task.IsCompleted)
        {
          var result = await report.Task.ConfigureAwait(false);
          _logger.LogInformation(
            "Cast: DirectChannel capability of {Name}: {Capability} (after {Pings} ping(s))",
            device?.FriendlyName, result.Capability, pings);
          return result;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (first == deadline)
        {
          _logger.LogInformation(
            "Cast: {Name}'s receiver did not report whether it can play DirectChannel within {Timeout} ms " +
            "({Pings} ping(s)) — streaming DirectChannel",
            device?.FriendlyName, timeoutMs, pings);
          return new DirectChannelProbeResult(DirectChannelCapability.UnknownNoReport, null);
        }
      }
    }
    finally
    {
      channel.MessageReceived -= OnMessage;
      timers.Cancel();
    }
  }

  /// <summary>Sends one probe ping, without waiting for it. Never throws.</summary>
  private void SendProbePing(DirectCastAudioChannel channel, DirectCastStreamingService streaming, string transportId)
  {
    var seam = DirectChannelProbeReplyOverrideForTests;
    Task send;
    if (seam != null)
    {
      var payload = JsonSerializer.Serialize(new { type = "ping", ts = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds() });
      send = DeliverTestReplyAsync(seam, payload, channel);
    }
    else
    {
      // The streaming service's ping, so the pong also records the round-trip time (AUD-92).
      send = streaming.SendPingAsync();
    }

    _ = send.ContinueWith(
      t => _logger.LogDebug(t.Exception, "Cast: a DirectChannel capability probe ping failed (transport {Transport})", transportId),
      CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
      TaskScheduler.Default);
  }

  private static async Task DeliverTestReplyAsync(
    Func<string, Task<string?>> seam, string payload, DirectCastAudioChannel channel)
  {
    var reply = await seam(payload).ConfigureAwait(false);
    if (reply != null)
    {
      using var doc = JsonDocument.Parse(reply);
      var type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
      channel.OnMessageReceived(reply, type);
    }
  }

  /// <summary>
  /// Reads a receiver message as an AUD-112 capability report. True for any <c>pong</c>: with a
  /// boolean <c>webAudio</c> it is a definite answer, without one the receiver page predates the
  /// report (unknown). False for anything else, or for a message that is not JSON.
  /// </summary>
  internal static bool TryReadCapabilityReport(string payload, out DirectChannelProbeResult result)
  {
    result = default;
    try
    {
      using var doc = JsonDocument.Parse(payload);
      var root = doc.RootElement;
      if (root.ValueKind != JsonValueKind.Object ||
          !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
          !string.Equals(type.GetString(), "pong", StringComparison.Ordinal))
      {
        return false;
      }

      if (!root.TryGetProperty("webAudio", out var webAudio) ||
          webAudio.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
      {
        result = new DirectChannelProbeResult(DirectChannelCapability.UnknownReceiverPredatesReport, null);
        return true;
      }

      if (webAudio.GetBoolean())
      {
        result = new DirectChannelProbeResult(DirectChannelCapability.Supported, null);
        return true;
      }

      var userAgent = root.TryGetProperty("userAgent", out var ua) && ua.ValueKind == JsonValueKind.String
        ? ua.GetString()
        : null;
      // Bounded: it goes into a Warning line and the diagnostics endpoint.
      if (userAgent is { Length: > 160 })
      {
        userAgent = userAgent[..160];
      }

      result = new DirectChannelProbeResult(
        DirectChannelCapability.UnsupportedReported,
        "its receiver reports no Web Audio (AudioContext)" +
        (string.IsNullOrEmpty(userAgent) ? "" : $" — {userAgent}"));
      return true;
    }
    catch (JsonException)
    {
      return false;
    }
  }

  /// <summary>
  /// AUD-112. Why the connected speaker is already known to be unable to play DirectChannel, or
  /// null: its receiver said so on an earlier start (remembered for this process), or its model is
  /// listed in <c>DirectChannelUnsupportedModels</c>.
  /// </summary>
  private (string Capability, string Reason)? KnownDirectChannelIncapability(string? deviceId, string? model)
  {
    if (deviceId != null && _directChannelUnsupportedDevices.TryGetValue(deviceId, out var remembered))
    {
      return (DirectChannelCapability.UnsupportedRemembered, remembered + " (reported on an earlier start)");
    }

    if (!string.IsNullOrWhiteSpace(model) && IsUnsupportedModel(model, _options.DirectChannelUnsupportedModels))
    {
      return (DirectChannelCapability.UnsupportedModel,
        $"its model '{model}' is listed in GoogleCast:DirectChannelUnsupportedModels");
    }

    return null;
  }

  /// <summary>True when <paramref name="model"/> is one of the comma-separated <paramref name="list"/> (trimmed, any case).</summary>
  internal static bool IsUnsupportedModel(string model, string? list) =>
    !string.IsNullOrWhiteSpace(list) &&
    list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Any(m => string.Equals(m, model.Trim(), StringComparison.OrdinalIgnoreCase));

  /// <summary>
  /// The connected speaker's model: the live receiver's mDNS <c>md</c> record when it has one,
  /// else the model the connect request carried. Null when neither is known.
  /// </summary>
  private string? ResolveConnectedModel()
  {
    static bool Known(string? m) => !string.IsNullOrWhiteSpace(m) && !string.Equals(m, "Unknown", StringComparison.OrdinalIgnoreCase);
    var live = _connectedReceiver?.Model;
    if (Known(live))
    {
      return live;
    }

    var requested = ConnectedDevice?.Model;
    return Known(requested) ? requested : null;
  }

  private bool IsDirectChannelConfigured =>
    string.Equals(_options.StreamingMode, "DirectChannel", StringComparison.OrdinalIgnoreCase);

  /// <summary>The single Warning a fallback logs, naming the device and the reason (AUD-112).</summary>
  private void LogDirectChannelFallback(ChromecastDeviceInfo? device, string? model, string reason) =>
    _logger.LogWarning(
      "Cast: {Name} ({Model}) cannot play DirectChannel — {Reason}; falling back to HttpMp3 via receiver {ApplicationId}",
      device?.FriendlyName ?? "<unknown device>", model ?? "unknown model", reason, _options.HttpMp3FallbackApplicationId);

  /// <summary>
  /// Launches <paramref name="applicationId"/> on the connected device (or the test seam), records
  /// it as this connection's application, logs, and gives the receiver its 250 ms to initialise.
  /// </summary>
  private async Task<ChromecastStatus?> LaunchReceiverApplicationAsync(
    string applicationId, System.Diagnostics.Stopwatch startTimer, CancellationToken cancellationToken)
  {
    _launchedApplicationId = applicationId;
    var launchStatus = CastLaunchApplicationOverrideForTests != null
      ? await CastLaunchApplicationOverrideForTests().ConfigureAwait(false)
      : await _client!.LaunchApplicationAsync(applicationId);
    _logger.LogInformation("Cast: Receiver {ApplicationId} launched on {Device} ({LaunchMs}ms)",
      applicationId, ConnectedDevice?.FriendlyName, startTimer.ElapsedMilliseconds);

    // Allow receiver to start initializing before sending commands
    await Task.Delay(250, cancellationToken);
    return launchStatus;
  }

  /// <summary>
  /// AUD-112. HttpMp3 for a DirectChannel-configured speaker that cannot play DirectChannel: asks
  /// the host to prepare the HTTP MP3 stream for <paramref name="device"/> (DirectChannel callers
  /// never wire it), then starts HttpMp3 exactly as HttpMp3 mode does.
  /// </summary>
  private async Task StartHttpMp3FallbackAsync(ChromecastDeviceInfo? device, CancellationToken cancellationToken)
  {
    var provider = _httpMp3StreamProvider;
    if (provider != null && device != null)
    {
      try
      {
        var url = await provider(device, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(url))
        {
          SetStreamUrl(url);
        }
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
      {
        throw;
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Cast: could not prepare the HTTP MP3 stream for the HttpMp3 fallback");
      }
    }

    await StartHttpMp3Async(cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  /// AUD-112. Sets how a DirectChannel → HttpMp3 fallback gets its stream: given the device, the
  /// delegate makes sure the HTTP MP3 stream is serving and returns a URL that device can reach
  /// (or null). Set once at startup by the API host.
  /// </summary>
  public void SetHttpMp3FallbackStreamProvider(Func<ChromecastDeviceInfo, CancellationToken, Task<string?>> provider) =>
    _httpMp3StreamProvider = provider;

  /// <summary>
  /// AUD-112. What the latest start decided: configured and effective mode, the receiver launched,
  /// whether the speaker can play DirectChannel and why a fallback was taken. Null before the first
  /// start. Read by <c>GET /api/devices/cast/diagnostics</c>.
  /// </summary>
  public CastStreamingDecision? StreamingDecision => _streamingDecision;

  /// <summary>
  /// The receiver application this connection's latest start launched (AUD-112), or null before
  /// any start on the current connection.
  /// </summary>
  public string? LaunchedApplicationId => _launchedApplicationId;

  /// <summary>
  /// Thrown inside <see cref="StartAsync(bool, CancellationToken)"/> when its connection was torn
  /// down or replaced while it was starting; caught there and never escapes it.
  /// </summary>
  private sealed class CastStartSupersededException : Exception
  {
    public CastStartSupersededException()
      : base("The Cast connection this start was for was closed or replaced while it was starting")
    {
    }
  }

  /// <summary>
  /// AUD-37 (final review M-1). True while <paramref name="startGeneration"/> is still the
  /// published, current connection — read under <c>_lifecycleLock</c>, so it is ordered against
  /// every teardown's generation bump. False after disposal.
  /// </summary>
  /// <remarks>
  /// <para><see cref="StartAsync(bool, CancellationToken)"/> checks this after every network wait:
  /// after the launch (before anything of its own exists); after the AUD-112 capability probe
  /// (before anything is remembered, warned or muted); before and after the AUD-112 fallback
  /// relaunch; before the DirectChannel send loop's <c>Start()</c> (after the start-time mute);
  /// and before it sets <c>IsEnabled</c> and <c>Streaming</c> on every mode's path. A start that fails a check removes the DirectChannel
  /// streaming service and channel it created (<see cref="AbandonSupersededStartAsync"/>) and
  /// returns without touching <c>State</c>.</para>
  /// <para>What it does NOT close: the checks are not held across the steps they precede (the
  /// <c>State</c> setter raises <c>StateChanged</c>, which must not run under the lock). A
  /// teardown whose generation bump lands between the last check and the <c>Streaming</c>
  /// assignment — no await separates them — still leaves that start's stream running; the
  /// teardown's own later <c>State</c> write then applies. Nor does it undo what the network
  /// already received: a superseded start's receiver application stays launched, and on HttpMp3
  /// its media load may already have been sent.</para>
  /// </remarks>
  private async Task<bool> StartIsStillCurrentAsync(int startGeneration)
  {
    try
    {
      await _lifecycleLock.WaitAsync().ConfigureAwait(false);
    }
    catch (ObjectDisposedException)
    {
      return false;
    }

    try
    {
      return startGeneration >= 0 &&
        _publishedGeneration == startGeneration &&
        _connectionGeneration == startGeneration;
    }
    finally
    {
      try { _lifecycleLock.Release(); }
      catch (ObjectDisposedException) { /* output disposed */ }
    }
  }

  private async Task ThrowIfStartSupersededAsync(int startGeneration)
  {
    if (!await StartIsStillCurrentAsync(startGeneration).ConfigureAwait(false))
    {
      throw new CastStartSupersededException();
    }
  }

  /// <summary>
  /// AUD-37 (final review M-1). Removes what a superseded start created, as
  /// <see cref="StopAsync"/> does: clears the published streaming field only if it still holds
  /// this start's service (an exchange — a newer start's service is left in place), then ALWAYS
  /// stops and disposes this start's own service, and unregisters its channel by reference — a
  /// no-op if a newer start's channel has replaced it. Stopping unconditionally matters when a
  /// newer start has already overwritten the field: the exchange then fails, and skipping the
  /// stop would leave this start's send loop running with its reader held (start-guard review
  /// M1). Both calls are idempotent (StopAsync releases its reader and CTS by exchange;
  /// DisposeAsync is guarded by its disposed flag), so a concurrent StopAsync or loss handling
  /// that already took the service makes this a no-op. Never throws.
  /// </summary>
  private async Task AbandonSupersededStartAsync(DirectChannelStart? created)
  {
    if (created == null)
    {
      return;
    }

    try
    {
      Interlocked.CompareExchange(ref _directStreaming, null, created.Streaming);
      try
      {
        await created.Streaming.StopAsync().ConfigureAwait(false);
      }
      finally
      {
        await created.Streaming.DisposeAsync().ConfigureAwait(false);
      }
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: error stopping the DirectChannel streaming of an abandoned start");
    }

    Interlocked.CompareExchange(ref _directChannel, null, created.Channel);
    UnregisterCustomChannel(created.Channel);
  }

  /// <summary>
  /// Starts the standard HttpMp3 streaming mode: the Cast device fetches audio
  /// from an HTTP MP3 stream endpoint.
  /// </summary>
  private async Task StartHttpMp3Async(CancellationToken cancellationToken)
  {
    // Subscribe to status changes to monitor device transitions
    var mediaChannel = _client!.GetChannel<MediaChannel>();
    if (mediaChannel != null)
    {
      mediaChannel.StatusChanged += (_, status) =>
      {
        _logger.LogInformation(
          "Cast: StatusChanged event — PlayerState: {State}, IdleReason: {IdleReason}, MediaSessionId: {SessionId}",
          status?.PlayerState, status?.IdleReason, status?.MediaSessionId);
      };
    }

    // Load media if we have a stream URL
    if (!string.IsNullOrEmpty(_streamUrl))
    {
      // AUD-81: mute for a muted console before the media starts playing.
      await MuteForConsoleAtStartAsync().ConfigureAwait(false);
      await LoadMediaOnCastAsync(mediaChannel, cancellationToken);
      await SyncVolumeAfterStartAsync();
    }
    else
    {
      _logger.LogWarning("Cast: No stream URL set — Chromecast will not receive audio");
    }
  }

  /// <summary>
  /// Re-applies this connection's volume (<c>_connectionVolume</c>, AUD-80) after the
  /// receiver application launches. Leaves the device alone when that level is unknown.
  /// </summary>
  /// <remarks>
  /// This used to push the output's own <c>Volume</c> — which nothing sets after
  /// construction, so it was always <c>GoogleCast.DefaultVolume</c> — on every start, and
  /// without baselining the echo filter. Measured on the box 2026-09-29: every connect was
  /// followed by <c>Synced volume from Cast device: 70 % (initial: false)</c>.
  /// <c>internal</c> so a test can drive it: the StartAsync chain that calls it needs a
  /// launched receiver application, which no offline test can produce.
  /// </remarks>
  internal async Task SyncVolumeAfterStartAsync()
  {
    // AUD-81: a muted console must not play out loud on the speaker, so the mute goes first.
    await MuteForConsoleAtStartAsync().ConfigureAwait(false);

    var target = Volatile.Read(ref _connectionVolume);
    if (float.IsNaN(target))
    {
      _logger.LogInformation(
        "Cast: no remembered or reported volume for {Name} — leaving the device's own volume unchanged",
        ConnectedDevice?.FriendlyName);
      return;
    }

    // AUD-81 follow-up (box UAT 2026-10-01): a SET_VOLUME that changes the level unmutes this
    // speaker, and in DirectChannel our audio is already streaming by now. So, in this order:
    //   1. A speaker known to be muted (for the console, or on its own side) that already holds
    //      this level (within EchoLevelTolerance of the level last set or observed) is left alone:
    //      re-sending its own level is what this push used to do on every start, and it does not
    //      need to happen.
    //   2. A muted speaker under a console that is muted gets NO level now — whoever muted the
    //      speaker (hostile review H1: muted on its own side, the start-time mute is skipped and the
    //      speaker is not marked as the console's, but a level would still unmute it under the
    //      muted console). The level is held and sent, before the unmute, when the console is
    //      unmuted — so there is no unmute window under a muted console at all.
    //   3. Otherwise the level is pushed; if the speaker was muted on its own side (under an
    //      unmuted console) the mute is re-asserted straight after it. A mute that was the
    //      console's is not re-asserted under an unmuted console (PushVolumeKeepingMuteAsync).
    if (_lastSetMute)
    {
      if (Math.Abs(_lastSetVolume - target) <= EchoLevelTolerance)
      {
        _logger.LogDebug(
          "Cast: {Name} is muted and already at {Volume:P0} — no volume sent after start",
          ConnectedDevice?.FriendlyName, target);
        return;
      }

      if (IsConsoleMutedNow())
      {
        HoldConsoleVolume(target, Volatile.Read(ref _publishedGeneration), float.NaN);
        ConsoleLogger.LogInformation(
          "Cast: console is muted → volume {Volume:P0} for {Name} held until the console is unmuted",
          target, ConnectedDevice?.FriendlyName);
        return;
      }
    }

    try
    {
      // Bounded: on a connection whose socket write has stalled, this SET_VOLUME queues
      // behind the stalled write on SharpCaster's send lock indefinitely, and StartAsync
      // could not reach Streaming (and replay a deferred loss) until the TCP timeout.
      if (await PushVolumeKeepingMuteAsync(_client!, target).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
      {
        _logger.LogInformation("Cast: Volume synced to {Volume:P0}", target);
      }
    }
    catch (Exception volEx)
    {
      _logger.LogWarning(volEx, "Cast: Failed to sync volume after start");
    }
  }

  /// <summary>
  /// Registers a custom channel with SharpCaster's internal channel list via reflection,
  /// REPLACING any channel already registered for the same namespace. SharpCaster v3.0.0 has
  /// no public API for this; its private <c>Channels</c> property is an
  /// <c>IEnumerable&lt;IChromecastChannel&gt;</c> that we swap for a new array.
  /// </summary>
  /// <remarks>
  /// <para>
  /// AUD-54 (2). This used to append, so every StartAsync on a reused client added one more
  /// <see cref="DirectCastAudioChannel"/> for the namespace. SharpCaster's receive loop
  /// (<c>ChromecastClient.Receive</c>) routes an inbound message to
  /// <c>Channels.FirstOrDefault(c =&gt; c.Namespace == castMessage.Namespace)</c> — the FIRST
  /// match — so after one Stop/Start the live streaming service's channel was never the one
  /// chosen. Replacing by namespace keeps exactly one channel per namespace, and the
  /// <c>total channels</c> count in the log line stays constant across Stop/Start.
  /// </para>
  /// <para>
  /// Routing alone is not delivery (verified by decompiling SharpCaster 3.0.0, <c>lib/net9.0</c>).
  /// In <c>ChromecastClient.Receive</c>, after choosing the channel, a message is dispatched to
  /// <c>OnMessageReceived</c> only if its <c>type</c> is a key of the private
  /// <c>MessageTypes</c> dictionary, built with the default (case-sensitive) comparer from the
  /// <c>Type</c> of SharpCaster's own registered messages (<c>PongMessage</c>'s is
  /// <c>"PONG"</c>). Our receiver sends <c>type: 'pong'</c>, which is not one of them; a miss
  /// takes the else branch — a log call when the client has a logger (ours has none) and
  /// <c>Debugger.Break()</c> — and the message is never delivered. Until AUD-112 that is what
  /// happened to every pong (AUD-92: <c>DirectCastStreamingService.LastRttMs</c> stayed 0). This
  /// method now ends by adding the receiver's types to that dictionary
  /// (<see cref="EnsureReceiverMessageTypesDeliverable"/>), which the AUD-112 capability probe
  /// depends on.
  /// </para>
  /// <para>
  /// The swap is a single reference assignment, so the receive loop enumerates either the old
  /// array or the new one, never a half-built one. It is not ordered against SharpCaster's own
  /// rebuild of the list in <c>RecreateHeartbeatChannel</c> (run by its DisconnectAsync), nor
  /// against <c>SharpCasterCallbackGuard.TryHarden</c>, which also rewrites it; a collision with
  /// either can lose one of the two writes.
  /// </para>
  /// <c>internal</c> so a test can drive it against a real, unconnected
  /// <see cref="ChromecastClient"/>.
  /// </remarks>
  internal void RegisterCustomChannel(ChromecastClient client, DirectCastAudioChannel channel)
  {
    try
    {
      if (!TryRewriteChannels(client, existing =>
          existing.Where(ch => !(ch is Sharpcaster.Interfaces.IChromecastChannel c && c.Namespace == channel.Namespace))
            .Append(channel)
            .ToList(), out var count))
      {
        return;
      }

      _logger.LogInformation("Cast: Registered custom channel for namespace {Ns} (total channels: {Count})",
        channel.Namespace, count);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Cast: Failed to register custom channel via reflection");
    }

    EnsureReceiverMessageTypesDeliverable(client);
  }

  /// <summary>
  /// The message types our receiver sends back on the DirectChannel namespace, which SharpCaster
  /// must know or it drops them (AUD-92). Lower case, as the receiver sends them; SharpCaster's
  /// own heartbeat <c>PONG</c> is upper case and a different key.
  /// </summary>
  internal static readonly IReadOnlyList<string> ReceiverMessageTypes = new[] { "pong" };

  /// <summary>
  /// AUD-92 / AUD-112. Adds <see cref="ReceiverMessageTypes"/> to SharpCaster 3.0.0's private
  /// <c>MessageTypes</c> dictionary on <paramref name="client"/>, so the receive loop delivers our
  /// receiver's replies to <see cref="DirectCastAudioChannel.OnMessageReceived"/> instead of dropping
  /// them. Idempotent; never throws (a failure is a Warning, and the probe then sees no reply).
  /// </summary>
  /// <remarks>
  /// <para>Checked against the decompiled <c>lib/net9.0/Sharpcaster.dll</c>:
  /// <c>ChromecastClient.Receive</c> dispatches a message only if
  /// <c>MessageTypes.TryGetValue(message.Type, out _)</c> succeeds, and discards the value — so the
  /// value stored here is never read; the existing <c>PONG</c> entry's type is reused for
  /// tidiness. <c>MessageTypes</c> is built once, in the client's constructor
  /// (<c>InitializeClient</c>), and nothing rebuilds it, so the addition survives reconnects of the
  /// same client. On a miss the loop calls <c>Debugger.Break()</c>.</para>
  /// <para>Replaced as one reference assignment with a new dictionary (same comparer), never
  /// mutated in place: the receive loop reads it on its own thread without a lock, and a
  /// <c>Dictionary</c> is safe for concurrent readers only while nobody writes to it.</para>
  /// </remarks>
  internal void EnsureReceiverMessageTypesDeliverable(ChromecastClient client)
  {
    try
    {
      var prop = client.GetType().GetProperty("MessageTypes",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
      if (prop?.GetValue(client) is not Dictionary<string, Type> existing)
      {
        _logger.LogWarning("Cast: Could not find SharpCaster's MessageTypes — receiver replies will be dropped");
        return;
      }

      if (ReceiverMessageTypes.All(existing.ContainsKey))
      {
        return;
      }

      var value = existing.TryGetValue("PONG", out var pongType) ? pongType : typeof(object);
      var extended = new Dictionary<string, Type>(existing, existing.Comparer);
      foreach (var type in ReceiverMessageTypes)
      {
        extended.TryAdd(type, value);
      }

      prop.SetValue(client, extended);
      _logger.LogDebug("Cast: SharpCaster now delivers receiver message types [{Types}]",
        string.Join(",", ReceiverMessageTypes));
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Cast: Failed to register receiver message types via reflection");
    }
  }

  /// <summary>
  /// Removes <paramref name="channel"/> (by reference) from the client it was registered on, if
  /// it is still there. Never throws. A no-op when the channel has no client or was already
  /// replaced. <c>internal</c> for the same reason as <see cref="RegisterCustomChannel"/>.
  /// </summary>
  internal void UnregisterCustomChannel(DirectCastAudioChannel? channel)
  {
    var client = channel?.Client;
    if (channel == null || client == null)
    {
      return;
    }

    try
    {
      var removed = false;
      if (TryRewriteChannels(client, existing =>
          {
            var kept = existing.Where(ch => !ReferenceEquals(ch, channel)).ToList();
            removed = kept.Count != existing.Count;
            return kept;
          }, out var count) && removed)
      {
        _logger.LogDebug("Cast: Unregistered custom channel for namespace {Ns} (total channels: {Count})",
          channel.Namespace, count);
      }
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: Failed to unregister custom channel via reflection");
    }
  }

  /// <summary>
  /// Replaces SharpCaster's private <c>Channels</c> with <paramref name="rewrite"/>'s result,
  /// as an array of the property's element type. False (with a Warning) when the property
  /// cannot be found or read.
  /// </summary>
  private bool TryRewriteChannels(ChromecastClient client, Func<List<object>, List<object>> rewrite, out int count)
  {
    count = 0;
    var prop = client.GetType().GetProperty("Channels",
      System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    if (prop == null)
    {
      _logger.LogWarning("Cast: Could not find Channels property on ChromecastClient");
      return false;
    }

    if (prop.GetValue(client) is not System.Collections.IEnumerable existing)
    {
      _logger.LogWarning("Cast: Channels property is null");
      return false;
    }

    var newList = rewrite(existing.Cast<object>().ToList());

    var interfaceType = prop.PropertyType.GetGenericArguments().FirstOrDefault();
    if (interfaceType != null)
    {
      var arr = Array.CreateInstance(interfaceType, newList.Count);
      for (int i = 0; i < newList.Count; i++)
      {
        arr.SetValue(newList[i], i);
      }
      prop.SetValue(client, arr);
    }
    else
    {
      prop.SetValue(client, newList);
    }

    count = newList.Count;
    return true;
  }

  /// <inheritdoc />
  public override async Task StopAsync(CancellationToken cancellationToken = default)
  {
    if (!ValidateCanStop())
    {
      return;
    }

    try
    {
      State = AudioOutputState.Stopping;
      _logger.LogInformation("Stopping Google Cast output");

      CancelPendingMetadataUpdate();

      // Stop DirectChannel streaming if active. Taken with an exchange so this and
      // HandleConnectionLostAsync, which can run concurrently, never both stop it.
      // The channel is taken together with the streaming service, before the (up to 5 s)
      // stop, and released in a finally, so a throwing StopAsync still unregisters it.
      var directStreaming = Interlocked.Exchange(ref _directStreaming, null);
      if (directStreaming != null)
      {
        var directChannel = Interlocked.Exchange(ref _directChannel, null);
        try
        {
          await directStreaming.StopAsync();
        }
        finally
        {
          await directStreaming.DisposeAsync();
          UnregisterCustomChannel(directChannel);
        }
        _logger.LogInformation("DirectChannel streaming stopped");
      }

      // Stop media playback on the Chromecast. Snapshot the client under the
      // lock so a concurrent connect swapping _client cannot make us send the
      // media stop down a half-built connection.
      ChromecastClient? stopClient;
      int stopGeneration;
      ChromecastDeviceInfo? stopDevice;
      ChromecastReceiver? stopReceiver;
      await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
      try
      {
        stopClient = _client;
        stopGeneration = _publishedGeneration;
        stopDevice = ConnectedDevice;
        stopReceiver = _connectedReceiver;
      }
      finally
      {
        _lifecycleLock.Release();
      }

      if (stopClient != null)
      {
        var mediaChannel = stopClient.GetChannel<MediaChannel>();
        if (mediaChannel != null && mediaChannel.MediaStatus == null)
        {
          // AUD-54 ②. This client holds no current media status (none was ever received, or
          // SharpCaster cleared it after a failed media send or an empty MEDIA_STATUS), so there
          // is no media session to stop — the normal case in DirectChannel mode, which never loads media.
          // SharpCaster 3.0.0's MediaChannel.StopAsync would throw InvalidOperationException
          // ("MediaSessionID is not available") here before sending anything, which logged a
          // Warning on every DirectChannel teardown.
          _logger.LogDebug("Cast: no media session on this connection — skipping media stop");
        }
        else if (mediaChannel != null)
        {
          try
          {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await mediaChannel.StopAsync().WaitAsync(cts.Token);
          }
          catch (TimeoutException)
          {
            _logger.LogWarning("Timed out stopping Cast media — device may be unreachable");
          }
          catch (OperationCanceledException)
          {
            _logger.LogWarning("Cast media stop cancelled — device may be unreachable");
          }
          catch (System.Reflection.TargetInvocationException tie)
            when (tie.InnerException?.Message.Contains("INVALID_MEDIA_SESSION_ID") == true)
          {
            _logger.LogDebug("Cast media session already ended, ignoring stop error");
          }
          catch (InvalidOperationException ioe)
            when (ioe.Message.Contains("INVALID_MEDIA_SESSION_ID"))
          {
            _logger.LogDebug("Cast media session already ended, ignoring stop error");
          }
          catch (ArgumentNullException)
          {
            _logger.LogDebug("Cast: No active media session to stop (MediaSessionId is null)");
          }
          catch (InvalidOperationException ioe)
            when (ioe.Message.Contains("MediaSessionID is not available", StringComparison.Ordinal))
          {
            // The media status was cleared between the check above and the call (a failed
            // media send clears it). Thrown before anything is sent, so nothing was stopped.
            _logger.LogDebug("Cast: no media session to stop (media status cleared), ignoring");
          }
          catch (Exception ex)
          {
            // SharpCaster's MediaChannel.StopAsync → SendAsync can throw once the
            // session is already tearing down (socket closed / channel disposed by
            // the concurrent disconnect). The disconnect itself still succeeds, so
            // log-and-continue rather than letting it escape to the outer catch —
            // which logged a spurious ERROR *and* skipped the clean teardown below
            // (leaving IsEnabledInternal stuck true).
            _logger.LogWarning(ex, "Cast media stop failed during teardown; continuing");
          }
        }
      }

      // AUD-81 (pre-merge review H1). After the media stop, never before it: in HttpMp3 the live
      // MP3 keeps playing until then. And the media stop alone is not enough — in DirectChannel
      // stopping the send loop does not stop the receiver, which still holds up to
      // DirectChannelMaxBufferAhead of our audio, and the gate deactivates the HTTP output only
      // after this method returns. So a speaker the console muted is unmuted only after its
      // receiver application has been stopped, and is left muted if that cannot be confirmed.
      // ReleaseConsoleMuteAsync states exactly what that guarantees.
      await ReleaseConsoleMuteAsync(stopClient, stopGeneration, stopDevice, stopReceiver).ConfigureAwait(false);

      IsEnabledInternal = false;
      State = AudioOutputState.Stopped;

      _logger.LogInformation("Google Cast output stopped");
    }
    catch (Exception ex)
    {
      // AUD-54 (4). The same end state as the success path. Steps outside the media-stop
      // try (stopping the DirectChannel loop, taking the lock) can throw, and leaving
      // IsEnabledInternal true here was exactly what the media-stop catch exists to prevent.
      _logger.LogError(ex, "Failed to stop Google Cast output");
      IsEnabledInternal = false;
      State = AudioOutputState.Stopped;
    }
  }

  /// <summary>
  /// Sets the stream URL that will be used when streaming to Chromecast.
  /// The Chromecast will connect to this URL to receive the audio stream.
  /// </summary>
  /// <param name="streamUrl">The HTTP stream URL.</param>
  public void SetStreamUrl(string streamUrl)
  {
    _streamUrl = streamUrl;
    _logger.LogDebug("Stream URL set to: {Url}", streamUrl);
  }

  /// <summary>
  /// Gets the active DirectChannel streaming service, if any.
  /// Used for diagnostics and latency measurement.
  /// </summary>
  public DirectCastStreamingService? DirectStreaming => _directStreaming;

  /// <summary>
  /// Sets the audio engine reference for DirectChannel streaming mode.
  /// When set, the DirectCastStreamingService can create a stream reader
  /// to read PCM audio directly from the engine's output tap.
  /// Only required when <see cref="GoogleCastOutputOptions.StreamingMode"/> is "DirectChannel".
  /// </summary>
  /// <param name="audioEngine">The audio engine instance.</param>
  public void SetAudioEngine(IAudioEngine audioEngine)
  {
    _audioEngine = audioEngine;
    _logger.LogInformation("Cast: Audio engine set for DirectChannel streaming");
  }

  /// <summary>
  /// Sets now-playing metadata that will be sent to the Cast device.
  /// The metadata is included when loading media and can be updated mid-stream
  /// via <see cref="UpdateNowPlayingMetadataAsync"/>.
  /// </summary>
  public void SetNowPlayingMetadata(string? title, string? artist, string? album, string? albumArtUrl)
  {
    _nowPlayingMetadata = new CastNowPlayingMetadata(title, artist, album, albumArtUrl);
    _logger.LogDebug("Cast now-playing metadata set: {Title} - {Artist} [{Album}]", title, artist, album);
  }

  /// <summary>
  /// Tests Cast playback with an arbitrary URL to diagnose audio issues.
  /// Re-launches the receiver app and loads the URL fresh.
  /// </summary>
  public async Task<object> TestPlayUrlAsync(string url, string contentType)
  {
    if (_client == null)
    {
      return new { success = false, error = "Not connected to a Cast device" };
    }

    // AUD-54 (3). This relaunches the receiver application on the connected device. On a
    // live session that hands the device a new transport id while the DirectChannel loop keeps
    // sending to the old one, so it is refused while an operation of ours owns the session.
    // A StartAsync still launching the receiver leaves the state at Ready until it reaches
    // Streaming, so this check does not see that window.
    var state = State;
    if (state is AudioOutputState.Streaming or AudioOutputState.Connecting or AudioOutputState.Stopping)
    {
      return new
      {
        success = false,
        error = $"Cast output is {state} — stop casting before running a test playback, " +
                "because the test relaunches the receiver app and would break the live session."
      };
    }

    try
    {
      // Re-launch the media receiver app to get a clean session
      _logger.LogInformation("Cast test: Launching media receiver app");
      await _client.LaunchApplicationAsync(_options.ApplicationId);
      await Task.Delay(500);

      var media = new Media
      {
        ContentId = url,
        ContentUrl = url,
        ContentType = contentType,
        StreamType = StreamType.Buffered
      };

      var payload = JsonSerializer.Serialize(media);
      _logger.LogInformation("Cast test: Payload = {Payload}", payload);

      var mediaChannel = _client.GetChannel<MediaChannel>();
      if (mediaChannel == null)
      {
        return new { success = false, error = "MediaChannel not available" };
      }

      var loadStatus = await mediaChannel.LoadAsync(media, true);
      _logger.LogInformation(
        "Cast test: Load response — PlayerState: {State}, IdleReason: {Reason}, MediaSessionId: {Id}",
        loadStatus?.PlayerState, loadStatus?.IdleReason, loadStatus?.MediaSessionId);

      // Wait for playback to start
      await Task.Delay(3000);
      var finalStatus = await mediaChannel.GetMediaStatusAsync().WaitAsync(TimeSpan.FromSeconds(5));
      _logger.LogInformation(
        "Cast test: Final status (3s) — PlayerState: {State}, IdleReason: {Reason}",
        finalStatus?.PlayerState, finalStatus?.IdleReason);

      return new
      {
        success = finalStatus?.PlayerState is PlayerStateType.Playing or PlayerStateType.Buffering,
        loadState = loadStatus?.PlayerState.ToString(),
        finalState = finalStatus?.PlayerState.ToString(),
        finalIdleReason = finalStatus?.IdleReason,
        url,
        contentType,
        payload
      };
    }
    catch (Exception ex)
    {
      return new { success = false, error = ex.Message, url };
    }
  }

  /// <summary>
  /// Updates now-playing metadata on the Cast device by reloading media.
  /// Uses debouncing to coalesce rapid metadata changes (e.g., source switch
  /// → "No Track" → actual track → fingerprint identification) into a single
  /// Cast media reload. Without debouncing, each change triggers a full stream
  /// reconnection, causing garbled audio during the first few seconds.
  /// </summary>
  public async Task UpdateNowPlayingMetadataAsync(
    string? title, string? artist, string? album, string? albumArtUrl,
    CancellationToken cancellationToken = default)
  {
    _nowPlayingMetadata = new CastNowPlayingMetadata(title, artist, album, albumArtUrl);

    // AUD-112: never reload media while streaming DirectChannel. A stream URL can be left over from
    // an earlier HttpMp3 fallback, and loading it onto the DirectChannel receiver would play the
    // MP3 alongside the PCM it is already playing.
    if (_effectiveDirectChannel && State == AudioOutputState.Streaming)
    {
      _logger.LogDebug("Cast streaming DirectChannel — metadata stored, not sent as a media reload");
      return;
    }

    if (State != AudioOutputState.Streaming || _client == null || string.IsNullOrEmpty(_streamUrl))
    {
      _logger.LogDebug("Cast not streaming, metadata stored for next load");
      return;
    }

    // Debounce: cancel any pending metadata reload and schedule a new one.
    // This ensures rapid changes coalesce into a single Cast media reload.
    // AUD-54 (6): the linked source is built INSIDE the lock, from the CTS this call just
    // installed. Reading the field after the lock (as this used to) could pick up a CTS that a
    // concurrent update or CancelPendingMetadataUpdate had already disposed.
    CancellationTokenSource linkedCts;
    lock (_debounceLock)
    {
      _metadataDebouncesCts?.Cancel();
      _metadataDebouncesCts?.Dispose();
      var debounceCts = new CancellationTokenSource();
      _metadataDebouncesCts = debounceCts;
      linkedCts = CancellationTokenSource.CreateLinkedTokenSource(debounceCts.Token, cancellationToken);
    }

    _logger.LogDebug("Cast metadata update debounced: {Title} - {Artist}", title, artist);

    // Fire-and-forget the delayed reload so we don't block the caller
    _ = Task.Run(async () =>
    {
      try
      {
        // Wait for metadata to stabilize — if another update comes
        // within this window, this task gets cancelled via debounceCts.
        // 3s covers the typical gap between source switch ("No Track")
        // and actual track metadata being available (~2s).
        await Task.Delay(3000, linkedCts.Token);

        // Re-checked after the wait: a StopAsync that ran between the Streaming check at the
        // top of this method and the debounce lock found nothing pending to cancel.
        if (State != AudioOutputState.Streaming)
        {
          return;
        }

        // The linked token, so a stop or disconnect that cancels the pending update also
        // abandons the wait on a reload already under way. It cannot recall a LOAD that
        // SharpCaster has already written to the socket.
        await LoadMediaWithRecoveryAsync(linkedCts.Token);
        _logger.LogInformation(
          "Cast metadata updated: {Title} - {Artist}", title, artist);
      }
      catch (OperationCanceledException)
      {
        // Debounced away — a newer update superseded this one
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Failed to update Cast now-playing metadata");
      }
      finally
      {
        linkedCts.Dispose();
      }
    }, CancellationToken.None);
  }

  /// <summary>
  /// Cancels a metadata reload still waiting out its debounce (AUD-54 (6)), so it cannot fire
  /// a media LOAD after the stream it was meant for has been stopped or disconnected. Called by
  /// StopAsync, DisconnectAsync, HandleConnectionLostAsync and DisposeAsync. Idempotent. A
  /// reload already past its debounce is only told to stop waiting; see the call site.
  /// </summary>
  private void CancelPendingMetadataUpdate()
  {
    lock (_debounceLock)
    {
      _metadataDebouncesCts?.Cancel();
      _metadataDebouncesCts?.Dispose();
      _metadataDebouncesCts = null;
    }
  }

  /// <summary>
  /// Attempts to load media on the Cast device. If the session has expired
  /// (receiver app closed after idle), relaunches the app and retries once.
  /// </summary>
  private async Task LoadMediaWithRecoveryAsync(CancellationToken cancellationToken)
  {
    var media = BuildMedia();
    var mediaChannel = _client!.GetChannel<MediaChannel>();
    if (mediaChannel == null)
    {
      return;
    }

    try
    {
      await mediaChannel.LoadAsync(media, true).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
    }
    catch (Exception ex) when (IsCastSessionExpired(ex))
    {
      _logger.LogInformation("Cast session expired — relaunching media receiver");
      await RelaunchMediaReceiverAsync(cancellationToken);

      // Retry load after relaunch
      mediaChannel = _client.GetChannel<MediaChannel>();
      if (mediaChannel != null)
      {
        try
        {
          await mediaChannel.LoadAsync(media, true).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
          _logger.LogInformation("Cast: Media loaded successfully after session recovery");
        }
        catch (TimeoutException)
        {
          _logger.LogDebug("Cast: Recovered LoadAsync timed out — device may still be processing");
        }
      }
    }
    catch (TimeoutException)
    {
      _logger.LogDebug("Cast: Metadata LoadAsync timed out — device may still be processing");
    }
  }

  /// <summary>
  /// Determines whether an exception indicates the Cast session has expired.
  /// </summary>
  private static bool IsCastSessionExpired(Exception ex)
  {
    var message = ex is System.Reflection.TargetInvocationException tie
      ? tie.InnerException?.Message ?? ex.Message
      : ex.Message;

    return message.Contains("INVALID_MEDIA_SESSION_ID", StringComparison.OrdinalIgnoreCase)
        || message.Contains("No running applications", StringComparison.OrdinalIgnoreCase)
        || message.Contains("session not found", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>
  /// Relaunches the media receiver after an idle timeout.
  /// </summary>
  private async Task RelaunchMediaReceiverAsync(CancellationToken cancellationToken)
  {
    try
    {
      // AUD-112: the receiver this session runs on — the fallback's after a DirectChannel → HttpMp3
      // fallback. Relaunching the configured DirectChannel receiver here would load the MP3 onto a
      // page that does not play it.
      await _client!.LaunchApplicationAsync(_launchedApplicationId ?? _options.ApplicationId);
      await Task.Delay(500, cancellationToken);
      _logger.LogInformation("Cast: Media receiver relaunched after idle recovery");
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Cast: Failed to relaunch media receiver");
    }
  }

  /// <summary>
  /// Standard Google Cast protocol port.
  /// </summary>
  private const int StandardCastPort = 8009;

  /// <summary>
  /// Finds a reachable TCP port on a cached Cast device.
  /// Tries the cached port first, then falls back to the standard Cast port (8009).
  /// </summary>
  private async Task<int> FindReachablePortAsync(ChromecastDeviceInfo device, CancellationToken ct)
  {
    // Always try the standard Cast protocol port (8009) first.
    // Port 443 on Google Home devices is HTTPS management, not Cast protocol —
    // it accepts TCP but times out on Cast protocol messages.
    var portsToTry = device.Port == StandardCastPort
      ? new[] { StandardCastPort }
      : new[] { StandardCastPort, device.Port };

    foreach (var port in portsToTry)
    {
      _logger.LogDebug("Verifying Cast device reachability at {IP}:{Port}", device.IpAddress, port);
      using var tcpCheck = new TcpClient();
      try
      {
        using var tcpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tcpCts.CancelAfter(TimeSpan.FromSeconds(3));
        await tcpCheck.ConnectAsync(device.IpAddress, port, tcpCts.Token);
        if (port != device.Port)
        {
          _logger.LogInformation(
            "Cast device '{Name}': using standard port {Port} instead of discovered port {DiscoveredPort}",
            device.FriendlyName, port, device.Port);
        }
        return port;
      }
      catch
      {
        _logger.LogDebug("TCP check failed on {IP}:{Port}", device.IpAddress, port);
      }
    }

    throw new InvalidOperationException(
      $"Cast device '{device.FriendlyName}' at {device.IpAddress} is not reachable (tried ports {string.Join(", ", portsToTry)})");
  }

  /// <summary>
  /// Loads media on the Cast device with retry logic. The first load after
  /// LaunchApplicationAsync often fails silently (receiver not yet ready).
  /// If the first load results in FINISHED/Idle quickly, we retry once.
  /// </summary>
  private async Task LoadMediaOnCastAsync(MediaChannel? mediaChannel, CancellationToken cancellationToken)
  {
    if (CastMediaLoadOverrideForTests != null)
    {
      await CastMediaLoadOverrideForTests(_streamUrl ?? "").ConfigureAwait(false);
      return;
    }

    if (mediaChannel == null)
    {
      _logger.LogWarning("Cast: MediaChannel is null — cannot load media");
      return;
    }

    _logger.LogInformation(
      "Cast: Loading media URL {StreamUrl} (type: audio/mpeg, stream: Live, metadata: {HasMetadata})",
      _streamUrl, _nowPlayingMetadata != null);

    var media = BuildMedia();

    // First attempt
    MediaStatus? status = null;
    try
    {
      status = await mediaChannel.LoadAsync(media, true).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
      _logger.LogInformation(
        "Cast: Media load response — PlayerState: {State}, IdleReason: {IdleReason}, MediaSessionId: {SessionId}",
        status?.PlayerState, status?.IdleReason, status?.MediaSessionId);
    }
    catch (TimeoutException)
    {
      _logger.LogInformation("Cast: Media load timed out (5s) — continuing in background");
    }

    // If the load immediately resulted in Idle/FINISHED or didn't start playing,
    // wait and retry — receiver may not have been fully initialized
    if (status?.PlayerState is PlayerStateType.Idle ||
        status?.IdleReason is "FINISHED" or "ERROR" or "CANCELLED")
    {
      _logger.LogInformation("Cast: First load resulted in {State}/{Reason} — retrying after 1s delay",
        status?.PlayerState, status?.IdleReason);
      await Task.Delay(1000, cancellationToken);

      try
      {
        media = BuildMedia(); // Rebuild in case metadata changed
        status = await mediaChannel.LoadAsync(media, true).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        _logger.LogInformation(
          "Cast: Retry load response — PlayerState: {State}, IdleReason: {IdleReason}, MediaSessionId: {SessionId}",
          status?.PlayerState, status?.IdleReason, status?.MediaSessionId);
      }
      catch (TimeoutException)
      {
        _logger.LogInformation("Cast: Retry load timed out — Cast device may still be processing");
      }
    }
  }

  /// <summary>
  /// Builds a Media object with the current stream URL and now-playing metadata.
  /// </summary>
  private Media BuildMedia()
  {
    var media = new Media
    {
      ContentId = _streamUrl,
      ContentUrl = _streamUrl,
      ContentType = "audio/mpeg",
      StreamType = StreamType.Live
    };

    if (_nowPlayingMetadata != null)
    {
      var metadata = new MediaMetadata
      {
        MetadataType = MetadataType.Music,
        Title = _nowPlayingMetadata.Title ?? "",
        SubTitle = _nowPlayingMetadata.Artist ?? ""
      };

      // Add album art if we have a valid absolute URL
      if (!string.IsNullOrEmpty(_nowPlayingMetadata.AlbumArtUrl) &&
          _nowPlayingMetadata.AlbumArtUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
      {
        metadata.Images = new[]
        {
          new Image { Url = _nowPlayingMetadata.AlbumArtUrl }
        };
      }

      media.Metadata = metadata;
    }

    return media;
  }

  /// <summary>
  /// Monitors a background LoadAsync task and runs connectivity diagnostics on failure.
  /// </summary>
  private async Task MonitorBackgroundLoadAsync(Task<MediaStatus?> loadTask)
  {
    try
    {
      var status = await loadTask;
      _logger.LogInformation(
        "Cast: Background load completed — PlayerState: {State}, IdleReason: {IdleReason}",
        status?.PlayerState, status?.IdleReason);
    }
    catch (TimeoutException)
    {
      _logger.LogWarning("Cast: LoadAsync timed out (30s) — Cast device never reached PLAYING state");
      await DiagnoseStreamConnectivityAsync();
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Cast: Background load failed");
      await DiagnoseStreamConnectivityAsync();
    }
  }

  /// <summary>
  /// Self-tests the stream URL from this machine to diagnose Cast connectivity issues.
  /// If the URL is reachable locally but Cast can't play it, the issue is likely a firewall.
  /// </summary>
  private async Task DiagnoseStreamConnectivityAsync()
  {
    if (string.IsNullOrEmpty(_streamUrl))
    {
      return;
    }

    try
    {
      using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
      var response = await httpClient.GetAsync(_streamUrl, HttpCompletionOption.ResponseHeadersRead);
      _logger.LogWarning(
        "Cast: Stream URL {Url} IS reachable from this machine (HTTP {Status}) but the Cast device cannot reach it. " +
        "This is almost certainly a FIREWALL issue. Fix with: " +
        "netsh advfirewall firewall add rule name=\"Radio Console Stream\" dir=in action=allow protocol=TCP localport=8080",
        _streamUrl, (int)response.StatusCode);
    }
    catch (Exception ex)
    {
      _logger.LogError(
        "Cast: Stream URL {Url} is NOT reachable even from this machine: {Error}. Is the HTTP stream server running?",
        _streamUrl, ex.Message);
    }
  }

  /// <summary>
  /// Subscribes to ReceiverChannel status events for bidirectional volume sync.
  /// </summary>
  /// <param name="client">
  /// The client to subscribe on, passed explicitly rather than read from
  /// <c>_client</c> so the caller's snapshot is used — a concurrent connect or
  /// teardown may already have swapped the field.
  /// </param>
  /// <remarks>
  /// AUD-54 (1). A client is reused when the next device was live-discovered, so a second
  /// connect used to attach <see cref="OnReceiverStatusChanged"/> a second time to the same
  /// <see cref="ReceiverChannel"/>, and a disconnect removed only one of the two. This method
  /// now removes the handler from the channel it was last attached to (which may belong to an
  /// older client that was replaced without being unsubscribed) and from this channel, then
  /// attaches it once. Within these two methods, at most one channel carries the handler at a
  /// time. It does not order this call against a teardown that runs between a connect's publish
  /// and its subscribe; a handler attached after such a teardown stays until the next subscribe
  /// or unsubscribe.
  /// </remarks>
  private void SubscribeToReceiverStatus(ChromecastClient? client)
  {
    if (client == null)
    {
      return;
    }

    var receiverChannel = client.GetChannel<ReceiverChannel>();
    if (receiverChannel == null)
    {
      return;
    }

    lock (_receiverStatusSubscriptionLock)
    {
      if (_receiverStatusSubscribedChannel != null)
      {
        _receiverStatusSubscribedChannel.ReceiverStatusChanged -= OnReceiverStatusChanged;
      }

      // Removing before adding makes a repeat subscribe on the same channel a no-op.
      receiverChannel.ReceiverStatusChanged -= OnReceiverStatusChanged;
      receiverChannel.ReceiverStatusChanged += OnReceiverStatusChanged;
      _receiverStatusSubscribedChannel = receiverChannel;
    }

    _logger.LogDebug("Subscribed to Cast receiver status changes for volume sync");
  }

  /// <summary>
  /// Unsubscribes from ReceiverChannel status events.
  /// </summary>
  /// <param name="client">The client to unsubscribe from (caller's snapshot).</param>
  private void UnsubscribeFromReceiverStatus(ChromecastClient? client)
  {
    if (client == null)
    {
      return;
    }

    var receiverChannel = client.GetChannel<ReceiverChannel>();
    if (receiverChannel == null)
    {
      return;
    }

    lock (_receiverStatusSubscriptionLock)
    {
      receiverChannel.ReceiverStatusChanged -= OnReceiverStatusChanged;
      if (ReferenceEquals(_receiverStatusSubscribedChannel, receiverChannel))
      {
        _receiverStatusSubscribedChannel = null;
      }
    }
  }

  /// <summary>
  /// Reads the initial device volume after connecting, restores the volume remembered for
  /// this device if there is one (AUD-80), and syncs our local state.
  /// </summary>
  /// <param name="client">
  /// The client to read from, passed explicitly rather than read from <c>_client</c>
  /// so the caller's snapshot is used — the same reason
  /// <see cref="SubscribeToReceiverStatus"/> takes one: a concurrent connect or
  /// teardown may already have swapped the field.
  /// </param>
  /// <param name="generation">
  /// The connection generation the caller claimed. Re-checked after the network read
  /// and before anything is published; the comment on that check states exactly what
  /// it does and does not guarantee.
  /// </param>
  /// <param name="device">The device connected to; its <c>Id</c> keys the volume memory.</param>
  /// <param name="holdForConfirmation">
  /// AUD-37 (review M5): the connect was made with <see cref="CastConnectOptions.HoldUntilReceiverConfirmed"/>.
  /// The remembered level becomes this connection's level but is NOT pushed (a receiver busy with
  /// another sender must not have its volume changed), and a never-seen device's own reading is
  /// adopted for this connection but not remembered.
  /// </param>
  private async Task SyncInitialVolumeAsync(
    ChromecastClient client, int generation, ChromecastDeviceInfo device, bool holdForConfirmation)
  {
    try
    {
      (float Volume, bool Muted)? reading = null;
      try
      {
        reading = await ReadCastVolumeStatusAsync(client).ConfigureAwait(false);
      }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "Could not read initial Cast device volume — will sync on first status update");
      }

      if (reading != null)
      {
        // Primed BEFORE the currency check, and therefore primed even for a reading
        // that is about to be discarded. That is deliberate. These two fields are the
        // echo filter's baseline, not connection state: _lastSetVolume starts at the
        // -1f sentinel, and OnReceiverStatusChanged reports a status event arriving
        // AFTER this sync completes while it is still -1f as an EXTERNAL change. (One
        // arriving DURING the sync only re-baselines — see _initialSyncPendingGeneration.)
        // Skipping the priming here would convert a suppressed initial sync into a
        // spurious user-authored one on the next status — the same write to master
        // volume, through the other door.
        _lastSetVolume = reading.Value.Volume;
        _lastSetMute = reading.Value.Muted;
        Volatile.Write(ref _speakerMuteObserved, true);

        _logger.LogInformation(
          "Cast device initial volume: {Volume:P0}, Muted: {Muted}",
          reading.Value.Volume, reading.Value.Muted);
      }

      var remembered = await GetRememberedVolumeAsync(device.Id).ConfigureAwait(false);

      // AUD-5. The read above is a network round-trip, and four sites bump the
      // generation while it is in flight: InitializeAsync, a newer connect's claim,
      // DisconnectAsync and DisposeAsync. Publishing this reading for a connection
      // that has since been superseded is what the defect was — the subscriber wrote
      // AudioManager.MasterVolume, whose setter schedules a persist.
      //
      // What this check does and does not do, stated precisely because this file
      // has shipped comments that claimed more than the code enforced:
      //   IT DOES remove the network round-trip from the window. A supersede landing
      //     any time between the claim and the status response is caught here.
      //   IT DOES NOT make the window empty. The lock is released before anything
      //     below runs — subscriber code must never run under _lifecycleLock — so a
      //     bump landing after the release can still see this connection write
      //     _connectionVolume, push its remembered level to its own device, and fire.
      //   IT IS NOT what stops an initial read moving master volume. That is
      //     AudioStateUpdateService.OnCastVolumeChanged, which ignores IsInitialSync
      //     events outright and has no timing dependence at all. This check is the
      //     producer honouring its own contract for whatever subscribes next.
      if (!await IsCurrentGenerationAsync(generation).ConfigureAwait(false))
      {
        _logger.LogInformation(
          "Cast initial volume read belongs to a superseded connection (generation {Generation}) — not published",
          generation);
        return;
      }

      if (reading != null && !holdForConfirmation)
      {
        // AUD-81 (F11): before StartAsync's start-time mute and the follower's activation
        // reconcile, both of which read IsSpeakerMutedByConsole. Changes no device state and
        // raises nothing, so the initial sync still never reaches the console's mute.
        // AUD-37 (review M5): under a hold it waits for ConfirmReceiverAvailable. A receiver that
        // turns out to be busy with another sender is never marked as muted for the console, so the
        // stand-down's DisconnectAsync can never try to stop an application or unmute it.
        await RecallConsoleMuteAsync(generation, device, reading.Value.Muted).ConfigureAwait(false);
      }

      // AUD-80. Which level this connection holds, in order of preference:
      //   1. the level remembered for THIS device — pushed to it if it differs;
      //   2. for a device never seen, the level it reported — adopted and remembered;
      //   3. neither (the read failed, nothing remembered) — unknown; the device is left
      //      alone and its first status update is handled as before.
      // Deliberately NOT the console's master volume for a never-seen device, and NOT
      // GoogleCast.DefaultVolume: master volume is the local speakers' level (casting
      // never reads it), and pushing a configured default is exactly what made every
      // reconnect land at 70 %.
      float? effectiveVolume = reading?.Volume;
      if (remembered is float target)
      {
        Volatile.Write(ref _connectionVolume, target);
        if (holdForConfirmation)
        {
          // AUD-37 review M5: not yet known to be ours — no SET_VOLUME (which would also unmute a
          // muted speaker, AUD-81) to a receiver that may be serving another sender.
          // _connectionVolume holds the target, so the push after our receiver app launches
          // (SyncVolumeAfterStartAsync, under AUD-81's muted-console and mute-keeping rules)
          // applies it then.
          _logger.LogDebug(
            "Cast: holding remembered volume {Volume:P0} for {Name} until the receiver is confirmed free",
            target, device.FriendlyName);
        }
        // EchoLevelTolerance, not a bare 0.01: a speaker that quantises to its step reports a
        // remembered 0.50 as e.g. 0.5333 on every reconnect, which is the same level, not a
        // reason to push it again (round-3 review LOW-1). The read noted the step first.
        else if (reading == null || Math.Abs(reading.Value.Volume - target) > EchoLevelTolerance)
        {
          try
          {
            // AUD-81 follow-up: this push unmutes a muted speaker (box UAT 2026-10-01). A speaker
            // the read found muted is muted again straight after it — unless the mute was the
            // console's (RecallConsoleMuteAsync above re-armed the mark) and the console is unmuted
            // now: then it is not re-muted, and if the push left it unmuted the mark and the device
            // record are released (see PushVolumeKeepingMuteAsync). In the connect order
            // (ConnectAsync, then StartAsync) no audio of ours is streaming to this connection yet;
            // a StartAsync racing this connect is not excluded, and is what the mute after the
            // push bounds.
            if (await PushVolumeKeepingMuteAsync(client, target).ConfigureAwait(false))
            {
              effectiveVolume = target;
              _logger.LogInformation(
                "Cast: restored remembered volume {Volume:P0} on {Name} (device reported {Reported:P0})",
                target, device.FriendlyName, reading?.Volume);
            }
          }
          catch (Exception ex)
          {
            // _connectionVolume keeps the target, so the push after the receiver
            // launches (SyncVolumeAfterStartAsync) tries again.
            _logger.LogWarning(ex, "Cast: could not restore remembered volume on {Name}", device.FriendlyName);
          }
        }
      }
      else if (reading != null)
      {
        Volatile.Write(ref _connectionVolume, reading.Value.Volume);
        if (!holdForConfirmation)
        {
          // Under a hold the reading may be another sender's level, which is not ours to keep.
          _volumeStore?.Remember(device.Id, reading.Value.Volume);
        }
      }
      else
      {
        Volatile.Write(ref _connectionVolume, float.NaN);
      }

      if (reading == null || effectiveVolume == null)
      {
        // Nothing was observed on the device, so there is nothing to report — the same
        // contract as before AUD-80.
        return;
      }

      // Fire event so subscribers can observe the device's volume after this sync
      CastVolumeChanged?.Invoke(this, new CastVolumeChangedEventArgs
      {
        Volume = effectiveVolume.Value,
        IsMuted = reading.Value.Muted,
        IsInitialSync = true
      });
    }
    catch (Exception ex)
    {
      // Also where an ObjectDisposedException from IsCurrentGenerationAsync lands when
      // disposal races the read. Swallowing it is intended: a disposed output must not
      // publish, and an exception escaping into ConnectAsync would put the output in
      // Error for a sync that is not needed to stream.
      _logger.LogDebug(ex, "Initial Cast volume sync did not complete");
    }
  }

  /// <summary>
  /// The volume remembered for <paramref name="deviceId"/>, or null when there is no
  /// store, nothing is remembered, or the store cannot be read.
  /// </summary>
  private async Task<float?> GetRememberedVolumeAsync(string deviceId)
  {
    if (_volumeStore == null)
    {
      return null;
    }

    try
    {
      return await _volumeStore.GetVolumeAsync(deviceId).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Could not read the remembered volume for Cast device {DeviceId}", deviceId);
      return null;
    }
  }

  /// <summary>
  /// Sends <paramref name="volume"/> to the device as a SET_VOLUME. Returns false when the
  /// client exposes no receiver channel (nothing sent). Throws what SharpCaster throws.
  /// </summary>
  private async Task<bool> PushVolumeToDeviceAsync(ChromecastClient client, float volume)
  {
    // Baseline the echo filter to the level being set BEFORE sending it. The device
    // confirms a SET_VOLUME with a status carrying the new level, and
    // OnReceiverStatusChanged must see that as our own change (within 0.01 of
    // _lastSetVolume), not an external one. Until AUD-80 the after-start push skipped
    // this, so every connect's confirmation of DefaultVolume (70 %) arrived as an
    // external change and was written — and persisted — as master volume.
    // AUD-81: also recorded in the recent-push memory, which recognises the confirmation
    // even when a later push has already moved the baseline on — for as long as the send is in
    // flight and EchoWindow after it completes (pre-merge review L3).
    var previous = _lastSetVolume;
    var echo = RecordVolumePush(volume, previous);
    _lastSetVolume = volume;
    try
    {
      if (CastSetVolumeOverrideForTests != null)
      {
        await CastSetVolumeOverrideForTests(volume).ConfigureAwait(false);
        return true;
      }

      var receiverChannel = client.GetChannel<ReceiverChannel>();
      if (receiverChannel == null)
      {
        _lastSetVolume = previous;
        return false;
      }

      await receiverChannel.SetVolume(volume).ConfigureAwait(false);
      return true;
    }
    catch
    {
      _lastSetVolume = previous;
      throw;
    }
    finally
    {
      CompleteEchoPush(echo);
    }
  }

  /// <summary>
  /// <see cref="PushVolumeToDeviceAsync"/>, then — when this output's baseline had the speaker
  /// muted before the push, unless that mute was the console's and the console is unmuted now
  /// (hostile review round 3, LOW-1; in that case, if the push left the speaker unmuted, the
  /// console mute's mark and device record are released instead, round 4 MEDIUM-1) — a SET_MUTE
  /// true straight after it (AUD-81 follow-up). A
  /// SET_VOLUME that changes the level unmutes the speaker (measured on a Google Home Mini, box UAT
  /// 2026-10-01). Used only by the two pushes that are not console moves and cannot be held for a
  /// console unmute: the AUD-80 restore on connect and the after-start push. For those, the speaker's
  /// mute as found is kept. This is not a rule for every level of ours: a console move under an
  /// unmuted console goes through the console volume drain, which sends the level alone, so it does
  /// unmute a speaker muted on its own side (the device does it; the console stays unmuted).
  /// Returns what the level push returned; a re-mute that fails or sends nothing is logged at
  /// Warning and does not fail the push. Bounded only by the caller (the re-mute by
  /// <see cref="ConsoleCommandTimeout"/>).
  /// </summary>
  private async Task<bool> PushVolumeKeepingMuteAsync(ChromecastClient client, float volume)
  {
    // Hostile review (round 3) LOW-1: decided from the state BEFORE the push. A speaker whose mute
    // was the console's (the mark — e.g. re-armed by F11 after a lost connection) is not muted again
    // when the console is unmuted now: the console wants it unmuted. Re-muting it would leave it
    // silent under an unmuted console.
    // Round-4 MEDIUM-1: after the push, one of two things is true.
    //   - The baseline shows the speaker UNMUTED (_lastSetMute false): the level unmuted it, as the
    //     console is. The mark and the device record are released here, for the marked connection,
    //     exactly as an acknowledged console unmute releases them. On the after-start push the
    //     level-echo rule in OnReceiverStatusChanged has usually done this already (harmless to
    //     repeat); on the AUD-80 restore it has NOT — that push runs inside the initial sync, whose
    //     replies only re-baseline — so without this the mark and the record outlived the mute, and
    //     a later teardown or F11 re-arm could unmute a mute the owner made afterwards.
    //   - The baseline still shows it muted (a device that does not unmute on a level change, or a
    //     reply that has not arrived by the time the send completes): the mark is left, and the
    //     follower's activation reconcile unmutes it — when that reconcile runs, i.e. when the output
    //     gate makes Cast the active output (CastConsoleVolumeFollower.OnActiveOutputChanged). A reconnect while Cast is
    //     already the active output (e.g. the wasStreaming restart) does not run it, and the speaker
    //     then stays muted and marked until the console's mute is next toggled.
    var markedGeneration = Volatile.Read(ref _consoleMutedGeneration);
    var leftForConsole = _lastSetMute && markedGeneration >= 0 && !IsConsoleMutedNow();
    var reMute = _lastSetMute && !leftForConsole;
    if (!await PushVolumeToDeviceAsync(client, volume).ConfigureAwait(false))
    {
      return false;
    }

    if (leftForConsole && !_lastSetMute)
    {
      try
      {
        await ReleaseConsoleMuteRecordAsync(markedGeneration).ConfigureAwait(false);
      }
      catch (Exception ex)
      {
        // ObjectDisposedException from the lifecycle lock when disposal races this push. The level
        // was sent; a disposed output has nothing left to release.
        _logger.LogDebug(ex, "Cast: could not release the console mute record after setting the volume");
      }
    }

    if (reMute)
    {
      try
      {
        // Hostile review L1: "muted again" only when the SET_MUTE was actually sent.
        if (await SendMuteToDeviceAsync(client, true)
              .WaitAsync(ConsoleCommandTimeout, _timeProvider).ConfigureAwait(false))
        {
          _logger.LogInformation(
            "Cast: speaker {Name} was muted — muted again after setting its volume to {Volume:P0}",
            ConnectedDevice?.FriendlyName, volume);
        }
        else
        {
          _logger.LogWarning(
            "Cast: could not mute {Name} again after setting its volume (no receiver channel) — a volume change can unmute it",
            ConnectedDevice?.FriendlyName);
        }
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex,
          "Cast: could not mute {Name} again after setting its volume — a volume change can unmute it",
          ConnectedDevice?.FriendlyName);
      }
    }

    return true;
  }

  /// <summary>
  /// Performs the Cast status read behind <see cref="SyncInitialVolumeAsync"/> and
  /// <see cref="ReadSpeakerVolumeAsync"/>, or
  /// the test substitute for it. Returns null when the client exposes no receiver
  /// channel or the status carries no volume.
  /// </summary>
  private async Task<(float Volume, bool Muted)?> ReadCastVolumeStatusAsync(ChromecastClient client)
  {
    if (CastStatusReadOverrideForTests != null)
    {
      return await CastStatusReadOverrideForTests().ConfigureAwait(false);
    }

    var receiverChannel = client.GetChannel<ReceiverChannel>();
    if (receiverChannel == null)
    {
      return null;
    }

    var status = await receiverChannel.GetChromecastStatusAsync().ConfigureAwait(false);
    if (status?.Volume?.Level == null)
    {
      return null;
    }

    // Only for the client that is still the published one: a read that outlived its connection
    // must not hand the next speaker this one's step.
    if (ReferenceEquals(Volatile.Read(ref _client), client))
    {
      NoteSpeakerStepInterval(status.Volume.StepInterval);
    }

    return ((float)status.Volume.Level.Value, status.Volume.Muted ?? false);
  }

  /// <summary>
  /// True when <paramref name="generation"/> is still the current connection
  /// generation. Await-free inside the lock, like every other critical section here.
  /// </summary>
  /// <remarks>
  /// Deliberately takes no <see cref="CancellationToken"/>. Callers must sit inside a
  /// catch that tolerates <see cref="ObjectDisposedException"/>: <c>DisposeAsync</c>
  /// disposes <c>_lifecycleLock</c>, and a disposed output must not publish anything
  /// anyway, so the throw is the right outcome rather than a case to handle.
  /// </remarks>
  private async Task<bool> IsCurrentGenerationAsync(int generation)
  {
    await _lifecycleLock.WaitAsync().ConfigureAwait(false);
    try
    {
      return _connectionGeneration == generation;
    }
    finally
    {
      _lifecycleLock.Release();
    }
  }

  /// <summary>
  /// Handles ReceiverStatusChanged events from SharpCaster.
  /// Detects external volume/mute changes and fires <see cref="CastVolumeChanged"/>.
  /// </summary>
  private void OnReceiverStatusChanged(object? sender, ChromecastStatus status)
  {
    if (status.Volume == null)
    {
      return;
    }

    var deviceVolume = (float)(status.Volume.Level ?? 0);
    var deviceMuted = status.Volume.Muted ?? false;
    // LOW-2: every branch below that sets _speakerMuteObserved has left _lastSetMute holding what the
    // device just said, and sets the flag only AFTER that baseline write (round-4 L-a). That guarantee holds for a
    // reader that reads the flag FIRST and the baseline second, which is what its one reader, the
    // L3 skip in DrainConsoleMuteAsync, does: it then never pairs a true flag with the
    // per-connection "not muted" reset.

    // Hostile re-review M2: before any branch, so the initial sync's own status supplies it too.
    NoteSpeakerStepInterval(status.Volume.StepInterval);

    // AUD-37 (review M5). While a HoldUntilReceiverConfirmed connect is not yet confirmed, the
    // connection is not yet known to be ours: the receiver may be serving another sender, whose
    // volume and mute changes must not reach the console (the CastVolumeChanged subscriber writes
    // master volume and mute) nor this device's remembered level. Absorbed into the baseline, in
    // the same baseline-only branch as AUD-81's initial sync, so that, once confirmed, only a
    // change made after the confirmation is reported. The hold covers the whole window from the
    // connect's claim to ConfirmReceiverAvailable (or a teardown), which outlasts the initial-sync
    // mark: the watcher reads the running applications after the connect returns.
    var holding = _holdingForReceiverConfirmation;

    // AUD-81 (connect race). A status that arrives while a connection's initial sync is in
    // progress is the device answering that sync — typically SharpCaster raising the
    // GET_STATUS response as an event, concurrently with the read's own continuation. It
    // re-baselines the echo filter and nothing else: no CastVolumeChanged, nothing
    // remembered, no queued console target dropped. Reporting it was how a connect unmuted a
    // muted console (it compared against the -1f sentinel, so it looked external).
    // What this gives up: a genuine change made on the speaker inside that window is absorbed
    // into the baseline rather than reported. The window runs from the connect's claim (hostile
    // review F1), so it covers the transport connect too — on a reused client that includes a
    // change made on the previously connected speaker while the next connect is in progress. When the read itself fails, the device state is
    // still unknown to subscribers (no initial-sync event), as before — but the baseline now
    // holds what the device said, so its next identical status is not mistaken for a change.
    // Pre-merge review L5: the same for a status arriving while a diagnostic live read
    // (ReadSpeakerVolumeAsync) is in flight — SharpCaster raises its response the same way.
    if (holding
        || Volatile.Read(ref _initialSyncPendingGeneration) != -1
        || Volatile.Read(ref _diagnosticReadsPending) > 0)
    {
      _lastSetVolume = deviceVolume;
      _lastSetMute = deviceMuted;
      Volatile.Write(ref _speakerMuteObserved, true);
      _logger.LogDebug(
        "Cast status during an initial sync, a diagnostic read or a receiver-confirmation hold: {Volume:P0}, Muted: {Muted} — baseline only, not an external change",
        deviceVolume, deviceMuted);
      return;
    }

    // AUD-81. A level or mute that this application sent within EchoWindow is the device
    // confirming our own command — even when the confirmation is late, or a later push has
    // already moved the baseline on — so it is not an external change. For the level that means
    // near one of our recent pushes, or within the range the freshest of them span, by a tolerance
    // of 0.01 or just over half the speaker's volume step (F3, M2: a device rounds our level to
    // its own step; see IsRecentVolumePush for what that does and does not cover).
    // The baseline follows the device. Anything else is compared with the baseline, except the
    // level before a recent push (AUD-118, below).
    var volumeEcho = IsRecentVolumePush(deviceVolume);

    // AUD-117. Both read once, so one report is judged by one answer: other threads change them.
    var baselineMuted = _lastSetMute;
    var consoleMuted = IsConsoleMutedNow();

    // AUD-117. The report contradicts a SET_MUTE of ours that is on its way or was acknowledged within
    // SettleWindow. The owner's Google Home Mini reports its old state within a millisecond or so of the
    // acknowledgement (box log 2026-12-29). The speaker may also really have changed (a level sent just before the
    // mute unmutes it). The two look the same here, so the mute is never reported as a change made on the speaker.
    // One exception: after the mute was acknowledged, an unmute at the level of a recent push of ours, under a console
    // that is not muted, is left to the level-echo rule below, which releases the mute.
    var unmutedByOurLevel = !deviceMuted && volumeEcho && !consoleMuted;
    var crossesOurMute = deviceMuted != baselineMuted
      && IsMutePushSettling(baselineMuted, unmutedByOurLevel ? TimeSpan.Zero : SettleWindow);

    // AUD-117. The output is stopping or stopped, or its connection is no longer the published one. The console is
    // leaving this speaker, so nothing it reports is copied to the console or remembered: copying its mute silenced
    // the output the console moved to. What this gives up: a level set on the speaker in that time is not remembered.
    if (State is AudioOutputState.Stopping or AudioOutputState.Stopped || Volatile.Read(ref _publishedGeneration) < 0)
    {
      _lastSetVolume = deviceVolume;
      if (!crossesOurMute)
      {
        _lastSetMute = deviceMuted;
        Volatile.Write(ref _speakerMuteObserved, true);
      }

      return;
    }

    // Under a muted console, an unmute that crosses our mute is taken as real, up to the bound below: the baseline
    // follows it and the mute is queued again. If the speaker's confirmation of the first one arrives before that turn, the baseline is
    // muted again and the second is skipped. In the other cases the baseline keeps what we asked for, so a console
    // unmute already waiting behind the mute is still sent (one that comes later: see DrainConsoleMuteAsync). Bounded, so a speaker that never confirms is not sent mutes
    // without end.
    var muteAgain = crossesOurMute && !deviceMuted && consoleMuted && RecentMutesSent() < MaxMutesInEchoWindow;
    if (crossesOurMute)
    {
      ConsoleLogger.LogInformation(
        "Cast: speaker reported muted: {Muted} at {Volume:P0} while our {Command} was settling — not copied to the console{Again}",
        deviceMuted, deviceVolume, baselineMuted ? "mute" : "unmute", muteAgain ? "; queueing the mute again" : "");
    }

    if (muteAgain)
    {
      _lastSetMute = false;
      Volatile.Write(ref _speakerMuteObserved, true);
    }

    var muteEcho = !crossesOurMute && deviceMuted != baselineMuted && IsRecentMutePush(deviceMuted);

    var volumeChanged = !volumeEcho && Math.Abs(deviceVolume - _lastSetVolume) > 0.01f;

    // AUD-118. The level the speaker had before a change of ours that is still settling. The owner's Google Home Mini
    // sent one 22 ms after the console's first change (box log 2026-12-29), and the console copied it. A speaker set
    // back to that level looks the same here, so it is taken as old either way (cost: see SettleWindow). Its mute is as
    // old as its level, so neither is copied and the baseline keeps what we asked for. A mute that crosses ours is
    // still handled below.
    if (volumeChanged && IsLevelBeforeRecentPush(deviceVolume))
    {
      ConsoleLogger.LogInformation(
        "Cast: speaker reported its old level {Volume:P0} while our change was settling — not copied to the console",
        deviceVolume);
      if (!crossesOurMute)
      {
        return;
      }

      volumeChanged = false;
    }

    var muteChanged = !crossesOurMute && !muteEcho && deviceMuted != baselineMuted;

    if (volumeEcho)
    {
      _lastSetVolume = deviceVolume;
    }

    if (muteEcho)
    {
      _lastSetMute = deviceMuted;
    }

    // AUD-81 follow-up — the level-echo unmute rule. The speaker reports itself UNMUTED (a change
    // from the muted baseline, and not the echo of an unmute of ours) at a level that is the echo of
    // one of OUR level pushes (IsRecentVolumePush: in flight, or completed within EchoWindow). A
    // SET_VOLUME that changes the level unmutes this speaker, and SharpCaster raises its reply
    // status before the send completes (box UAT 2026-10-01), so this is the unmute our own command
    // caused. It is NEVER reported as external and NEVER changes the console's mute — whoever muted
    // the speaker, and whatever IsSpeakerMutedByConsole says at this instant. Hostile review M2: the
    // rule deliberately does not require that mark — a console mute's acknowledgement, which sets
    // it, can still be on its way when the level's reply arrives — and ReassertConsoleMute falls
    // back to the published connection when no connection is marked. Only the baseline follows the
    // device (_lastSetMute = false): no _externalChangeSerial bump, no queued target dropped, no
    // "changed externally" line. Then:
    //   - the console is muted (consoleMuted — the console is muted before any console mute is
    //     sent, so a mute still on its way is covered): the mute is re-asserted, once for this
    //     status, through the console mute drain (dropped if the console is unmuted by its turn);
    //   - otherwise the console is unmuted, so the speaker's unmute matches it: whatever this
    //     application had muted for the console is released (mark cleared, device record
    //     forgotten), exactly as an acknowledged console unmute does. This is the path a console
    //     unmute takes when its held level unmutes the speaker before the SET_MUTE false (hostile
    //     review M1): the volume drain still records the level as sent (no serial bump), so AUD-80
    //     remembers it, and the mute drain still sends the explicit unmute, so the outcome does not
    //     depend on whether the device unmutes on a level change.
    // How it is told from the owner's own unmute, precisely: by the level. An unmute whose status
    // carries a level that is not the echo of a recent push of ours — every unmute more than
    // EchoWindow after our last level push completed, or one that comes with a level change made on
    // the speaker — is external and handled below exactly as before (AUD-5). What that gives up:
    // the owner unmuting on the speaker WITHOUT changing its level, while a level push of ours is
    // still in flight or within EchoWindow after it completed, is re-muted under a muted console
    // (which matches the console), and is not reported under an unmuted one (the console is already
    // unmuted, so there is nothing to sync). "In flight" can be long (round-3 LOW-4): a SET_VOLUME
    // that was abandoned (timed out, never answered) stays in the echo memory as in flight for up to
    // EchoInFlightLimit (35 s), and for all that time an owner's unmute at that same level is
    // swallowed this way.
    //
    // Hostile review (round 3) M-A: the rule also runs when the unmute DID match an unmute of ours
    // (muteEcho), provided the console is muted now. The echo memory matches any SET_MUTE false of
    // ours within EchoWindow, not only the latest mute command, so a console mute racing a level
    // within 3 s of an acknowledged console unmute (the SET_MUTE true reaching the device first,
    // then the level unmuting it) had its level reply classed as the echo of that earlier unmute —
    // and nothing re-asserted the mute. muteEcho implies the baseline was muted before this status,
    // and a redundant re-assert under a muted console is harmless (the speaker is meant to be muted);
    // under an unmuted console an echoed unmute is exactly what it looks like and is left alone.
    // What this gives up, in addition to the above (round-4 L-e): under a muted console, an owner's
    // unmute on the speaker within EchoWindow (3 s) of an acknowledged unmute of ours, at the level
    // of a recent push of ours, is now re-muted as well — which matches the console.
    // The echo memory is not narrowed to the latest mute command instead: an out-of-order or late
    // reply to an earlier unmute would then read as external and could unmute the console.
    if (!deviceMuted && volumeEcho && (muteChanged || (muteEcho && consoleMuted)))
    {
      // The baseline tells the truth (the device is unmuted), so the mute drain does send the
      // mute rather than skipping it as "already muted".
      _lastSetMute = false;
      Volatile.Write(ref _speakerMuteObserved, true);
      if (consoleMuted)
      {
        _logger.LogDebug(
          "Cast: speaker reported unmuted at {Volume:P0}, the echo of our own level push, under a muted console — re-asserting the mute",
          deviceVolume);
        ReassertConsoleMute();
      }
      else
      {
        Interlocked.Exchange(ref _consoleMutedGeneration, -1);
        ForgetConsoleMute(ConnectedDevice?.Id);
        _logger.LogDebug(
          "Cast: speaker reported unmuted at {Volume:P0}, the echo of our own level push, under an unmuted console — not an external change",
          deviceVolume);
      }

      return;
    }

    if (!volumeChanged && !muteChanged)
    {
      if (muteAgain)
      {
        ReassertConsoleMute();
      }
      else if (!crossesOurMute)
      {
        // The baseline equals deviceMuted here: either it already did (no mute change), or muteEcho set it.
        Volatile.Write(ref _speakerMuteObserved, true);
      }

      return;
    }

    _lastSetVolume = deviceVolume;
    if (!crossesOurMute)
    {
      _lastSetMute = deviceMuted;
      Volatile.Write(ref _speakerMuteObserved, true);
    }

    // AUD-81 (pre-merge review M1). On EVERY reported change — a mute-only one too — the
    // speaker's own report becomes the connection's level, and console targets still queued are
    // dropped. It used to happen only when the level changed, so after a mute-only event the
    // known level stayed the pending console target, which a quantising device's report (0.46
    // for 0.4567) need not match. A push already in flight is not recalled; whichever of the two
    // the device applies last is where it stays, and the drain does not overwrite this level
    // with its own when it completes (L1/L2, _externalChangeSerial). Done before the event
    // below, so a subscriber reading KnownSpeakerLevel sees the speaker's level.
    lock (_consoleVolumeLock)
    {
      _pendingConsoleVolume = null;
      _heldConsoleVolume = null;
      Volatile.Write(ref _latestConsoleTarget, float.NaN);
      Volatile.Write(ref _connectionVolume, deviceVolume);
      _externalChangeSerial++;
    }

    if (volumeChanged)
    {
      // AUD-118: the speaker has moved on from the level before our change, so a return to it is a change of its own.
      ForgetLevelsBeforePushes();

      // AUD-80: a level set on the speaker (buttons, Google Home) is the level to come
      // back to. Keyed by ConnectedDevice, which a handler left attached to a torn-down
      // client can misattribute (C-126 in the AUD-5 plan) — bounded, as that note says.
      RememberVolume(deviceVolume);
    }

    if (muteChanged && !deviceMuted)
    {
      // Unmuted on the speaker itself: nothing of ours is left to release at teardown, and nothing
      // to re-arm on a later connection to it. Keyed by ConnectedDevice, which a handler left
      // attached to a torn-down client can misattribute (C-126, as for RememberVolume above).
      Interlocked.Exchange(ref _consoleMutedGeneration, -1);
      ForgetConsoleMute(ConnectedDevice?.Id);
    }

    _logger.LogInformation(
      "Cast device volume changed externally: {Volume:P0}, Muted: {Muted} (level changed: {VolumeChanged})",
      deviceVolume, deviceMuted, volumeChanged);

    // AUD-81 (pre-merge review M1): the re-sync this event causes is made explicit rather than
    // inferred from float equality. While it is raised, SpeakerChangeBeingApplied reports the
    // speaker's level on this thread, so the follower recognises the master/mute writes
    // AudioStateUpdateService makes synchronously inside it as the speaker's own and pushes
    // nothing back. Restored (not cleared) afterwards, in case of nesting.
    var previousOwner = t_speakerChangeOwner;
    var previousLevel = t_speakerChangeLevel;
    t_speakerChangeOwner = this;
    t_speakerChangeLevel = deviceVolume;
    try
    {
      CastVolumeChanged?.Invoke(this, new CastVolumeChangedEventArgs
      {
        Volume = deviceVolume,
        IsMuted = deviceMuted,
        IsInitialSync = false,
        VolumeChanged = volumeChanged,
        MuteKnown = !crossesOurMute
      });
    }
    finally
    {
      t_speakerChangeOwner = previousOwner;
      t_speakerChangeLevel = previousLevel;
    }

    if (muteAgain)
    {
      ReassertConsoleMute();
    }
  }

  /// <summary>
  /// While this output is raising <see cref="CastVolumeChanged"/> for a change made on the
  /// speaker, and only on the thread raising it: the speaker's reported level. Otherwise null.
  /// </summary>
  /// <remarks>
  /// AUD-81 (pre-merge review M1). <c>AudioStateUpdateService</c> copies an external change into
  /// master volume and mute synchronously inside the event, so the console follower's mixer
  /// handlers run inside this window and can tell that re-sync from a console move by asking,
  /// instead of by comparing floats.
  /// </remarks>
  public float? SpeakerChangeBeingApplied =>
    ReferenceEquals(t_speakerChangeOwner, this) ? t_speakerChangeLevel : null;

  /// <summary>Records <paramref name="volume"/> for the connected device, if any (AUD-80).</summary>
  private void RememberVolume(float volume)
  {
    var deviceId = ConnectedDevice?.Id;
    if (deviceId != null)
    {
      _volumeStore?.Remember(deviceId, volume);
    }
  }

  /// <summary>
  /// Subscribes to <paramref name="client"/>'s <c>Disconnected</c> event for the connection
  /// being published, replacing any previous subscription. Caller holds <c>_lifecycleLock</c>.
  /// </summary>
  /// <remarks>
  /// SharpCaster raises <c>Disconnected</c> from its own teardown, which it runs on a
  /// heartbeat timeout and on any CLOSE the receiver sends (the receiver app closing,
  /// another sender taking over — not only a speaker going away). Against a speaker that
  /// has simply gone silent, the heartbeat timeout fires only because
  /// <see cref="GuardedTimerInvoker"/> re-arms SharpCaster's one-shot timer after each
  /// elapse; the library itself never re-arms it after a PING that goes unanswered. It raises it for OUR disconnects too; those are told apart by generation, since
  /// every deliberate teardown here bumps the generation before touching the client.
  /// The handler runs inside SharpCaster's unguarded <c>async void HeartBeatTimedOut</c>
  /// (see <see cref="SharpCasterCallbackGuard"/>), so it must not throw.
  /// </remarks>
  private void WatchForConnectionLoss_Locked(ChromecastClient client, int generation)
  {
    UnwatchConnectionLoss_Locked();
    EventHandler handler = (_, _) => ReportConnectionLost(
      generation, "the Cast connection closed (heartbeat timeout or the receiver closed it)", null);
    client.Disconnected += handler;
    _lossWatchedClient = client;
    _lossWatchHandler = handler;
  }

  /// <summary>Removes the subscription added by <see cref="WatchForConnectionLoss_Locked"/>, if any. Caller holds <c>_lifecycleLock</c>.</summary>
  private void UnwatchConnectionLoss_Locked()
  {
    if (_lossWatchedClient != null && _lossWatchHandler != null)
    {
      _lossWatchedClient.Disconnected -= _lossWatchHandler;
    }

    _lossWatchedClient = null;
    _lossWatchHandler = null;
  }

  /// <summary>
  /// Reports that the connection armed at <paramref name="generation"/> appears to be gone.
  /// Never throws and never blocks: the work is queued, because callers run on threads that must
  /// not wait on it — the guard's fault context (a thread-pool work item, or the timer/receive-loop
  /// thread for a synchronous throw), SharpCaster's teardown raising <c>Disconnected</c>, and our
  /// own streaming loop.
  /// </summary>
  /// <param name="generation">The connection generation the reporter was armed for.</param>
  /// <param name="reason">What was observed, for the log line and the event.</param>
  /// <param name="cause">The exception observed, if any.</param>
  internal void ReportConnectionLost(int generation, string reason, Exception? cause)
  {
    try
    {
      // AUD-81 (hostile review L6): noted before anything else, so a teardown unmute waiting on this
      // connection stops waiting (see ReleaseConsoleMuteAsync).
      // Round-3 LOW-3: a full fence, not a release write. This and the teardown's write of
      // _teardownLossWatch are each followed by a read of the other's field (a Dekker handshake);
      // Volatile.Write/Read permit the store-load reordering that lets both sides miss each other,
      // which would only cost the 2 s unmute timeout, but is closed anyway.
      Interlocked.Exchange(ref _lastReportedLossGeneration, generation);
      if (Volatile.Read(ref _teardownLossWatch) is { } watch && watch.Generation == generation)
      {
        watch.Lost.TrySetResult();
      }

      LastConnectionLossHandling = Task.Run(() => HandleConnectionLostAsync(generation, reason, cause));
    }
    catch
    {
      // Nothing to do: this is called from places where an escape would end the process.
    }
  }

  /// <summary>
  /// <b>Test seam (kind B — observation).</b> The most recently queued loss-handling task, so a
  /// test can await its completion instead of sleeping. Read by <c>GoogleCastOutputConnectionLossTests</c>.
  /// Written on every report in production too; nothing there reads it.
  /// </summary>
  internal Task LastConnectionLossHandling { get; private set; } = Task.CompletedTask;

  /// <summary>A loss report that arrived while the output was not yet Streaming.</summary>
  private sealed record DeferredConnectionLoss(int Generation, string Reason, Exception? Cause);

  // AUD-81 (hostile review L6): the connection generation most recently reported lost (by any
  // reporter, whatever HandleConnectionLostAsync then makes of it), or -1; and the teardown unmute
  // currently waiting on connection Generation, completed by a loss report for it. Measured on the
  // box 2026-10-01: stopping our receiver application makes the speaker close our connection, so
  // the teardown unmute on it can only time out (2 s). A loss already reported — or reported while
  // that unmute is on the wire — sends the teardown straight to the fresh connection instead.
  // Written through Interlocked (a full fence: each write is followed by a read of the other
  // field — round-3 LOW-3), read through Volatile.
  private int _lastReportedLossGeneration = -1;
  private TeardownLossWatch? _teardownLossWatch;

  private sealed class TeardownLossWatch(int generation)
  {
    public int Generation { get; } = generation;
    public TaskCompletionSource Lost { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
  }

  // Written by HandleConnectionLostAsync, taken (exchange) by ReplayDeferredConnectionLoss.
  private DeferredConnectionLoss? _deferredLoss;

  /// <summary>
  /// Re-reports a loss that was deferred because the output was not yet Streaming. Called by
  /// StartAsync once it sets Streaming. <c>internal</c> so a test can drive it: StartAsync
  /// needs a launched receiver application.
  /// </summary>
  internal void ReplayDeferredConnectionLoss()
  {
    var deferred = Interlocked.Exchange(ref _deferredLoss, null);
    if (deferred != null)
    {
      ReportConnectionLost(deferred.Generation, deferred.Reason, deferred.Cause);
    }
  }

  /// <summary>
  /// Tears down a connection that was lost rather than closed: leaves <c>Streaming</c>, stops the
  /// DirectChannel loop, raises <see cref="Disconnected"/> with
  /// <see cref="ChromecastDisconnectedEventArgs.IsConnectionLost"/> set so the console can restore
  /// its local speakers, and closes the client. Acts at most once per connection.
  /// </summary>
  private async Task HandleConnectionLostAsync(int generation, string reason, Exception? cause)
  {
    ChromecastClient? client;
    ChromecastDeviceInfo? device;
    var deferredNow = false;

    try
    {
      await _lifecycleLock.WaitAsync().ConfigureAwait(false);
    }
    catch (ObjectDisposedException)
    {
      return; // Output disposed; nothing left to tear down.
    }

    try
    {
      // Current AND published. The generation bump below is what makes this once-only:
      // every further report for this connection — a second guard fault, the client's
      // own Disconnected when we close it below, the streaming loop — now finds a
      // different generation and stops here.
      if (_connectionGeneration != generation || _publishedGeneration != generation)
      {
        _logger.LogDebug(cause,
          "Cast: loss report for connection generation {Generation} ignored — not the current connection ({Reason})",
          generation, reason);
        return;
      }

      // Only a STREAMING output is rescued. Any other state means an operation of ours is
      // mid-flight on this connection — StartAsync still launching the receiver, or the gate's
      // StopAsync / a device switch tearing it down — and that operation owns the outcome.
      // Acting here would race it: marking Error under a StartAsync that then sets Streaming
      // left a zombie stream nothing could report on, and marking Error under a device switch
      // made its ConnectAsync throw (pre-merge review M1, M3). The report is DEFERRED, not
      // dropped: several reporters fire only once (the client's Disconnected, the streaming
      // loop's report), so dropping one could leave a dead connection nothing reports again.
      // StartAsync replays it on reaching Streaming; if a teardown wins instead it bumps the
      // generation, and the replayed report is then ignored as stale.
      if (State != AudioOutputState.Streaming)
      {
        _logger.LogInformation(cause,
          "Cast: loss reported while the output is {State}, not Streaming — deferred until it streams ({Reason})",
          State, reason);
        Interlocked.Exchange(ref _deferredLoss, new DeferredConnectionLoss(generation, reason, cause));
        deferredNow = true;
        client = null;
        device = null;
      }
      else
      {
        _connectionGeneration++;
        _publishedGeneration = -1;
        // AUD-37: a hold belongs to the connection it was placed for, which is gone.
        _holdingForReceiverConfirmation = false;
        UnwatchConnectionLoss_Locked();
        client = _client;
        device = ConnectedDevice;
        _connectedReceiver = null;
        ConnectedDevice = null;
      }
    }
    finally
    {
      // Guarded: DisposeAsync disposes the lock after its own release (with the client's
      // disconnect in between), and a report granted the semaphore in that window would
      // otherwise fault on the way out.
      try { _lifecycleLock.Release(); }
      catch (ObjectDisposedException) { /* output disposed */ }
    }

    if (deferredNow)
    {
      // StartAsync may have set Streaming and looked for a deferred report between the state
      // check above and the write. Both sides take it with an exchange, so exactly one acts.
      if (State == AudioOutputState.Streaming)
      {
        ReplayDeferredConnectionLoss();
      }
      return;
    }

    _logger.LogWarning(cause,
      "Cast: lost the connection to {Name} ({Reason}) — Cast output stopped",
      device?.FriendlyName ?? "<unknown device>", reason);

    // AUD-81: a LOST connection cannot be unmuted — there is no socket left to send SET_MUTE
    // on. If the console had muted this speaker it stays muted until it is unmuted on the
    // speaker or in Google Home, or by the console while casting to it again (a connect never
    // unmutes a speaker by itself). Clearing the mark keeps a later teardown from aiming the
    // unmute at whatever connection comes next. _consoleMutedDeviceId is deliberately KEPT
    // (F11): a later connection to the same device that finds it still muted re-arms the mark
    // (RecallConsoleMuteAsync), so the activation reconcile unmutes it if the console has been
    // unmuted meanwhile.
    Interlocked.Exchange(ref _consoleMutedGeneration, -1);

    IsEnabledInternal = false;
    Name = "Google Cast Output";
    // Error, not Ready: the output did not stop cleanly, and ConnectAsync recovers from Error
    // by building a fresh ChromecastClient — which is what a dead socket calls for.
    State = AudioOutputState.Error;
    CancelPendingMetadataUpdate();

    // Raised BEFORE the slow cleanup below, so the local speakers come back without waiting
    // on it: stopping the streaming loop can take up to its 5 s cap when a send is stuck on
    // the dead socket.
    try
    {
      Disconnected?.Invoke(this, new ChromecastDisconnectedEventArgs
      {
        Device = device,
        Reason = reason,
        IsConnectionLost = true
      });
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Cast: a Disconnected subscriber threw while handling a lost connection");
    }

    var directStreaming = Interlocked.Exchange(ref _directStreaming, null);
    if (directStreaming != null)
    {
      UnregisterCustomChannel(Interlocked.Exchange(ref _directChannel, null));
      try { await directStreaming.DisposeAsync().ConfigureAwait(false); }
      catch (Exception ex) { _logger.LogDebug(ex, "Cast: error stopping DirectChannel streaming after connection loss"); }
    }

    try
    {
      UnsubscribeFromReceiverStatus(client);
      if (client != null)
      {
        await client.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
      }
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: error closing the client after connection loss");
    }
  }

  // ---------------------------------------------------------------------------------------
  // AUD-81 — the console drives the connected speaker's volume and mute.
  // ---------------------------------------------------------------------------------------

  /// <summary>A published connection, snapshotted as one unit under <c>_lifecycleLock</c>.</summary>
  private sealed record PublishedConnection(int Generation, ChromecastClient Client, ChromecastDeviceInfo Device);

  /// <summary>
  /// The published connection, or null when none is (nothing published, or the published
  /// generation has been superseded). Caller holds <c>_lifecycleLock</c>. Mutates nothing.
  /// </summary>
  private PublishedConnection? SnapshotPublishedConnection_Locked()
  {
    if (_publishedGeneration < 0 || _publishedGeneration != _connectionGeneration ||
        _client == null || ConnectedDevice == null)
    {
      return null;
    }

    return new PublishedConnection(_publishedGeneration, _client, ConnectedDevice);
  }

  /// <summary>
  /// The SnapshotPublished critical section, awaited. Null after disposal (the lock is
  /// disposed) as well as when nothing is published.
  /// </summary>
  private async Task<PublishedConnection?> SnapshotPublishedConnectionAsync()
  {
    try
    {
      await _lifecycleLock.WaitAsync().ConfigureAwait(false);
    }
    catch (ObjectDisposedException)
    {
      return null;
    }

    try
    {
      return SnapshotPublishedConnection_Locked();
    }
    finally
    {
      try { _lifecycleLock.Release(); }
      catch (ObjectDisposedException) { /* output disposed */ }
    }
  }

  /// <summary>
  /// The SnapshotPublished critical section, entered with a synchronous <c>Wait</c> for callers
  /// that cannot await — the master mixer's event handlers. Safe because every holder of the
  /// lock is await-free inside it, so the wait is bounded by a few field writes.
  /// </summary>
  private PublishedConnection? SnapshotPublishedConnection()
  {
    try
    {
      _lifecycleLock.Wait();
    }
    catch (ObjectDisposedException)
    {
      return null;
    }

    try
    {
      return SnapshotPublishedConnection_Locked();
    }
    finally
    {
      try { _lifecycleLock.Release(); }
      catch (ObjectDisposedException) { /* output disposed */ }
    }
  }

  /// <summary>
  /// The connection the console may drive right now — present only while this output is
  /// <c>Streaming</c> with a published connection — with the speaker's level as this output
  /// currently understands it: the latest console target still queued or in flight, else the
  /// level last set, restored or observed on the device (<c>NaN</c> when unknown).
  /// </summary>
  public CastConsoleTarget? GetConsoleVolumeTarget()
  {
    if (IsDisposed || State != AudioOutputState.Streaming)
    {
      return null;
    }

    var connection = SnapshotPublishedConnection();
    if (connection == null)
    {
      return null;
    }

    return new CastConsoleTarget(
      connection.Generation,
      connection.Device.Id,
      connection.Device.FriendlyName,
      KnownSpeakerLevel,
      _lastSetMute);
  }

  /// <summary>
  /// The speaker level this output last set, restored or observed (or the latest console
  /// target still queued or in flight), 0.0-1.0; <c>NaN</c> when unknown. Not a live read —
  /// see <see cref="ReadSpeakerVolumeAsync"/>.
  /// </summary>
  public float KnownSpeakerLevel
  {
    get
    {
      var latest = Volatile.Read(ref _latestConsoleTarget);
      return float.IsNaN(latest) ? Volatile.Read(ref _connectionVolume) : latest;
    }
  }

  /// <summary>The speaker mute this output last set or observed. Not a live read.</summary>
  public bool KnownSpeakerMuted => _lastSetMute;

  /// <summary>
  /// True while this application has muted the connected speaker because the console was
  /// muted — on this connection, or on an earlier one to the same device that the initial read
  /// found still muted (see <see cref="RecallConsoleMuteAsync"/>); a deliberate teardown stops the
  /// receiver application and then unmutes it.
  /// </summary>
  public bool IsSpeakerMutedByConsole => Volatile.Read(ref _consoleMutedGeneration) >= 0;

  /// <summary>
  /// Wires the console follower in (AUD-81): <paramref name="isConsoleMuted"/> is read when
  /// streaming starts, and the console lines are logged to <paramref name="consoleLogger"/>.
  /// </summary>
  internal void AttachConsoleFollower(Func<bool> isConsoleMuted, ILogger consoleLogger)
  {
    _isConsoleMuted = isConsoleMuted ?? throw new ArgumentNullException(nameof(isConsoleMuted));
    _consoleLogger = consoleLogger ?? throw new ArgumentNullException(nameof(consoleLogger));
  }

  private ILogger ConsoleLogger => _consoleLogger ?? _logger;

  /// <summary>
  /// Sends <paramref name="level"/> to the speaker of connection <paramref name="generation"/>,
  /// coalesced: at most one SET_VOLUME is in flight per output, and requests made while one is
  /// in flight replace a single pending target (latest wins), sent when it completes. A target
  /// whose connection is no longer the published one, or arriving while the output is not
  /// <c>Streaming</c>, is dropped.
  /// </summary>
  /// <param name="level">The speaker level, 0.0-1.0.</param>
  /// <param name="generation">The connection the caller mapped the level for
  /// (<see cref="CastConsoleTarget.Generation"/>).</param>
  /// <param name="consoleLevel">The console level it was mapped from, carried through to the
  /// result for logging only.</param>
  /// <returns>
  /// The burst this request joined: every request made while one drain runs gets the same task,
  /// which completes when the drain has nothing left to send. On completion the final applied
  /// level has been written as the connection's level and remembered for the device (once per
  /// burst, not per request) — unless a change reported by the speaker, or a new connection,
  /// superseded it while it was on the network, in which case neither happens. A failure is
  /// logged at Warning once per burst and reported in the result, never thrown.
  /// </returns>
  public Task<CastConsoleVolumeResult> SetDeviceVolumeFromConsoleAsync(
    float level, int generation, float consoleLevel = float.NaN)
  {
    var clamped = float.IsNaN(level) ? 0f : Math.Clamp(level, 0f, 1f);
    lock (_consoleVolumeLock)
    {
      _pendingConsoleVolume = (clamped, generation, consoleLevel);
      Volatile.Write(ref _latestConsoleTarget, clamped);
      return _consoleVolumeDrain ??= Task.Run(DrainConsoleVolumeAsync);
    }
  }

  /// <summary>
  /// <b>Test seam (kind B — observation).</b> The drain currently running, if any, so a test can
  /// await it. Read by <c>GoogleCastOutputConsoleVolumeTests</c>; nothing in production reads it.
  /// </summary>
  internal Task<CastConsoleVolumeResult>? CurrentConsoleVolumeDrainForTests
  {
    get
    {
      lock (_consoleVolumeLock)
      {
        return _consoleVolumeDrain;
      }
    }
  }

  /// <summary>
  /// Sends pending console targets one at a time until none is left. Runs on the thread pool,
  /// never under <c>_lifecycleLock</c> (it takes it only for the SnapshotPublished section
  /// before each send).
  /// </summary>
  private async Task<CastConsoleVolumeResult> DrainConsoleVolumeAsync()
  {
    float? applied = null;
    var appliedConsole = float.NaN;
    ChromecastDeviceInfo? appliedDevice = null;
    Exception? failure = null;
    var sends = 0;

    while (true)
    {
      (float Level, int Generation, float ConsoleLevel) next;
      lock (_consoleVolumeLock)
      {
        if (_pendingConsoleVolume is not { } pending)
        {
          _consoleVolumeDrain = null;
          Volatile.Write(ref _latestConsoleTarget, float.NaN);
          break;
        }

        next = pending;
        _pendingConsoleVolume = null;
      }

      // Re-checked per send, not once per burst: the connection can be superseded or torn
      // down while an earlier push in the same burst was on the network.
      var connection = State == AudioOutputState.Streaming
        ? await SnapshotPublishedConnectionAsync().ConfigureAwait(false)
        : null;
      if (connection == null || connection.Generation != next.Generation)
      {
        _logger.LogDebug(
          "Cast: console volume {Volume:P0} dropped — connection generation {Generation} is no longer the streaming one",
          next.Level, next.Generation);
        continue;
      }

      // AUD-81 follow-up (D1.1). Checked per send, at send time: a level change unmutes the
      // speaker (box UAT 2026-10-01), so while the console is muted the target is held, not sent,
      // and goes out before the console's unmute (ApplyHeldConsoleVolumeAsync). Nothing is
      // remembered for it here and the burst's result does not report it, so the follower logs
      // nothing for a held move beyond this Debug line.
      if (IsConsoleMutedNow())
      {
        HoldConsoleVolume(next.Level, next.Generation, next.ConsoleLevel);
        _logger.LogDebug(
          "Cast: console is muted — volume {Volume:P0} held, not sent (a level change would unmute the speaker)",
          next.Level);
        continue;
      }

      int serialAtSend;
      lock (_consoleVolumeLock)
      {
        serialAtSend = _externalChangeSerial;
        // A level actually being sent supersedes any older held one.
        _heldConsoleVolume = null;
      }

      sends++;
      try
      {
        if (await PushVolumeToDeviceAsync(connection.Client, next.Level)
              .WaitAsync(ConsoleCommandTimeout, _timeProvider).ConfigureAwait(false))
        {
          // Pre-merge review L1/L2. Recorded as the connection's level (and, at the end of the
          // burst, remembered) only if nothing has superseded it since the send went out: the
          // connection is still the published one, and no external change was reported
          // meanwhile — that report is the newer truth, and overwriting it would also hand the
          // follower a known level the speaker never reported. Checked and written under the
          // lock the external path writes under, so neither write can land between the other's
          // check and write.
          bool current;
          lock (_consoleVolumeLock)
          {
            current = _externalChangeSerial == serialAtSend &&
              Volatile.Read(ref _publishedGeneration) == next.Generation;
            if (current)
            {
              Volatile.Write(ref _connectionVolume, next.Level);
            }
          }

          if (current)
          {
            applied = next.Level;
            appliedConsole = next.ConsoleLevel;
            appliedDevice = connection.Device;
          }
          else
          {
            applied = null;
            appliedDevice = null;
            _logger.LogDebug(
              "Cast: console volume {Volume:P0} was sent, but a speaker change or a new connection superseded it — not recorded",
              next.Level);
          }
        }
      }
      catch (Exception ex)
      {
        failure ??= ex;
      }
    }

    if (applied is float level && appliedDevice != null)
    {
      // Once per burst: the store persists the whole map on every change, so remembering
      // every slider tick would be one config-store write per tick.
      _volumeStore?.Remember(appliedDevice.Id, level);
    }

    if (failure != null)
    {
      _logger.LogWarning(failure,
        "Cast: the console volume could not be applied to the speaker ({Sends} send(s) in this burst)",
        sends);
    }

    return new CastConsoleVolumeResult(applied, appliedConsole, appliedDevice?.FriendlyName, sends, failure != null);
  }

  /// <summary>Parks a console level while the console is muted (see <c>_heldConsoleVolume</c>). Latest wins.</summary>
  private void HoldConsoleVolume(float level, int generation, float consoleLevel)
  {
    lock (_consoleVolumeLock)
    {
      _heldConsoleVolume = (level, generation, consoleLevel);
    }
  }

  /// <summary>
  /// The level held for a muted console on connection <paramref name="generation"/>, or null.
  /// Not a live value of the speaker: the speaker does not hold it until the console is unmuted.
  /// Read by the tests.
  /// </summary>
  internal float? HeldConsoleVolume(int generation)
  {
    lock (_consoleVolumeLock)
    {
      return _heldConsoleVolume is { } held && held.Generation == generation ? held.Level : null;
    }
  }

  /// <summary>
  /// Drops the level held for a muted console (AUD-81 follow-up). The follower calls it when the
  /// console comes back to the speaker's own level, which it then sends nothing for — so an older
  /// held level must not be applied at the unmute.
  /// </summary>
  public void DiscardHeldConsoleVolume()
  {
    lock (_consoleVolumeLock)
    {
      _heldConsoleVolume = null;
    }
  }

  /// <summary>
  /// Before a console unmute of connection <paramref name="generation"/> (AUD-81 follow-up, D1.1):
  /// sends the level held while the console was muted, and waits for it — and for any console
  /// burst already running, whose level must also land before the unmute. Returns the level the
  /// burst applied, or null when nothing was sent (nothing held or running, the send failed, or
  /// the console was muted again meanwhile and the level was held again). A held level for another
  /// connection is dropped; one superseded by a newer queued target is dropped in its favour.
  /// </summary>
  private async Task<float?> ApplyHeldConsoleVolumeAsync(int generation)
  {
    Task<CastConsoleVolumeResult>? burst;
    lock (_consoleVolumeLock)
    {
      if (_heldConsoleVolume is { } held)
      {
        _heldConsoleVolume = null;
        if (held.Generation == generation && _pendingConsoleVolume == null)
        {
          _pendingConsoleVolume = held;
          Volatile.Write(ref _latestConsoleTarget, held.Level);
          _consoleVolumeDrain ??= Task.Run(DrainConsoleVolumeAsync);
        }
      }

      burst = _consoleVolumeDrain;
    }

    if (burst == null)
    {
      return null;
    }

    try
    {
      return (await burst.ConfigureAwait(false)).AppliedLevel;
    }
    catch (Exception ex)
    {
      // The drain never throws; this is a guard, not a path.
      _logger.LogDebug(ex, "Cast: the held console volume could not be applied before the unmute");
      return null;
    }
  }

  /// <summary>
  /// The console's mute state as the follower reports it; false when no follower is attached or
  /// the read throws.
  /// </summary>
  private bool IsConsoleMutedNow()
  {
    try
    {
      return _isConsoleMuted?.Invoke() ?? false;
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: could not read the console's mute state");
      return false;
    }
  }

  /// <summary>
  /// <b>Test seam (kind B — observation).</b> The most recent mute re-assert started by
  /// <see cref="ReassertConsoleMute"/>. Read by <c>GoogleCastOutputConsoleVolumeTests</c>; nothing in
  /// production reads it.
  /// </summary>
  internal Task LastMuteReassertForTests { get; private set; } = Task.CompletedTask;

  /// <summary>
  /// AUD-81 follow-up (D1.3): re-mutes the speaker of the console-muted connection after a level
  /// push of ours unmuted it, or after it reported itself unmuted while a mute of ours was settling
  /// (AUD-117). Queued on the console mute drain as a re-assert, which is sent only if
  /// the console is still muted when its turn comes — so a console unmute made meanwhile wins.
  /// Bounded like any console mute (<see cref="ConsoleCommandTimeout"/>); one Information line on
  /// success. Never throws.
  /// </summary>
  private void ReassertConsoleMute()
  {
    // The connection muted for the console; else the published one — a speaker muted on its own side
    // under a muted console, or one whose console mute is still on its way (hostile review M2: its
    // acknowledgement, which sets the mark, may not have been processed yet; that mute is sent only
    // to the published connection, so the fallback names the same one). The drain sends it only to
    // the published connection, and only while the console is muted.
    var generation = Volatile.Read(ref _consoleMutedGeneration);
    if (generation < 0)
    {
      generation = Volatile.Read(ref _publishedGeneration);
    }

    LastMuteReassertForTests = ReassertAsync();

    async Task ReassertAsync()
    {
      try
      {
        await RequestConsoleMuteAsync(new PendingConsoleMute(true, generation, Reassert: true)).ConfigureAwait(false);
      }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "Cast: the mute re-assert did not complete");
      }
    }
  }

  /// <summary>
  /// Sends the console's mute state to the speaker of connection <paramref name="generation"/>,
  /// coalesced like the volume (pre-merge review L4): at most one SET_MUTE is in flight per
  /// output, and a request made meanwhile replaces a single pending state (latest wins), sent
  /// when it completes. A state is skipped when the speaker already holds it as far as this
  /// output knows (which is what keeps an external mute, re-synced to the console, from being
  /// pushed back), when the output is not <c>Streaming</c>, or when its connection is no longer
  /// the published one. Muting marks the connection "muted by console"; see
  /// <see cref="IsSpeakerMutedByConsole"/>. An unmute skipped because the speaker is already unmuted
  /// still clears that mark and the device's console-mute record (hostile review L3). A mute
  /// re-assert (see <c>OnReceiverStatusChanged</c>) never replaces a console request waiting in the
  /// slot (hostile review M3).
  /// </summary>
  /// <returns>
  /// True when the burst this request joined ended with the speaker acknowledging
  /// <paramref name="muted"/>; false when nothing was sent, a later request in the same burst
  /// won, or the send failed. Failures are logged, never thrown.
  /// </returns>
  public async Task<bool> SetDeviceMuteFromConsoleAsync(bool muted, int generation) =>
    (await SetDeviceMuteFromConsoleWithLevelAsync(muted, generation).ConfigureAwait(false)).Acknowledged;

  /// <summary>
  /// <see cref="SetDeviceMuteFromConsoleAsync"/>, also reporting the level sent just before an
  /// unmute (AUD-81 follow-up): an unmute first sends the level held while the console was muted
  /// (and waits for any console volume burst already running), then the SET_MUTE false, so the
  /// speaker comes back at the level the console asked for.
  /// </summary>
  public Task<CastConsoleMuteResult> SetDeviceMuteFromConsoleWithLevelAsync(bool muted, int generation) =>
    RequestConsoleMuteAsync(new PendingConsoleMute(muted, generation, Reassert: false));

  private async Task<CastConsoleMuteResult> RequestConsoleMuteAsync(PendingConsoleMute request)
  {
    Task<(bool? Applied, float? LevelBeforeUnmute)> drain;
    lock (_consoleMuteLock)
    {
      // Hostile review M3: a re-assert fills an empty slot or replaces another re-assert, never a
      // console request. A console request waiting there is the console's own, newer word: a mute
      // already does what the re-assert would, and an unmute must not be lost (the re-assert would
      // then be dropped at its turn, the console being unmuted, and the unmute with its held level
      // gone with it). The re-assert joins the drain either way.
      if (!(request.Reassert && _pendingConsoleMute is { Reassert: false }))
      {
        _pendingConsoleMute = request;
      }

      drain = _consoleMuteDrain ??= Task.Run(DrainConsoleMuteAsync);
    }

    var (applied, levelBeforeUnmute) = await drain.ConfigureAwait(false);
    var acknowledged = applied == request.Muted;
    return new CastConsoleMuteResult(acknowledged, acknowledged && !request.Muted ? levelBeforeUnmute : null);
  }

  /// <summary>
  /// Sends pending console mute states one at a time until none is left; returns the last state
  /// the speaker acknowledged (or null), and for an acknowledged unmute the level the held-level
  /// send applied just before it (or null). The sends are sequential, so the "muted by console"
  /// mark is set and cleared in the order the speaker received them.
  /// </summary>
  private async Task<(bool? Applied, float? LevelBeforeUnmute)> DrainConsoleMuteAsync()
  {
    bool? applied = null;
    float? appliedLevelBeforeUnmute = null;

    while (true)
    {
      PendingConsoleMute next;
      lock (_consoleMuteLock)
      {
        if (_pendingConsoleMute is not { } pending)
        {
          _consoleMuteDrain = null;
          break;
        }

        next = pending;
        _pendingConsoleMute = null;
      }

      if (State != AudioOutputState.Streaming)
      {
        continue;
      }

      if (next.Reassert && !IsConsoleMutedNow())
      {
        // D1.3: the console was unmuted after the re-assert was queued. Its own unmute wins.
        continue;
      }

      // Round-4 review M-1: read the observed flag BEFORE the baseline. The status handler writes
      // the baseline first and the flag second, so only this order guarantees that a true flag
      // means the baseline read below is the device's own report, not the per-connection reset.
      var speakerMuteObserved = Volatile.Read(ref _speakerMuteObserved);

      // An unmute that is about to be skipped as "already unmuted" still sends a held level
      // first, so the speaker ends at the console's level either way.
      // AUD-117: but not while a mute of ours is settling. The baseline may then say "unmuted" only because the
      // speaker reported its old state, and an unmute skipped on that leaves it muted. A needless one does no harm.
      var muteIsSettling = !next.Muted && IsMutePushSettling(true, SettleWindow);
      if (!muteIsSettling && next.Muted == Volatile.Read(ref _lastSetMute) && (next.Muted || !HasHeldConsoleVolume()))
      {
        if (!next.Muted && speakerMuteObserved)
        {
          // Hostile review L3: nothing to send, but the speaker is unmuted under an unmuted console,
          // so nothing of ours is left to release either — clear the mark and the device record, as
          // an acknowledged unmute does. Left behind, the record would let a later connection that
          // finds the speaker muted by its owner re-arm the mark (F11) and unmute the owner's mute.
          // Round-3 LOW-2: only when this connection has OBSERVED the speaker unmuted. After a failed
          // initial read the "not muted" baseline is only the per-connection reset, and the speaker
          // may still be muted by us; forgetting the record then would stop a later connection that
          // finds it muted from re-arming the mark, and nothing would unmute it for the console.
          await ReleaseConsoleMuteRecordAsync(next.Generation).ConfigureAwait(false);
        }

        continue;
      }

      var connection = await SnapshotPublishedConnectionAsync().ConfigureAwait(false);
      if (connection == null || connection.Generation != next.Generation)
      {
        continue;
      }

      float? levelBeforeUnmute = null;
      if (!next.Muted)
      {
        // AUD-81 follow-up (D1.1): the level FIRST, then the unmute — a level sent after the
        // unmute would play the first moments at the old level, and one sent while muted would
        // unmute the speaker by itself (box UAT 2026-10-01).
        levelBeforeUnmute = await ApplyHeldConsoleVolumeAsync(connection.Generation).ConfigureAwait(false);

        bool superseded;
        lock (_consoleMuteLock)
        {
          superseded = _pendingConsoleMute != null;
        }

        // A newer request (the console muted again while the level was on the network) wins; this
        // unmute is not sent, so there is no unmuted moment between the two.
        // Hostile review M1: when a held level WAS applied, the explicit unmute is sent even though
        // the baseline may already show the speaker unmuted — the device unmutes on a level change
        // and its reply arrives before the level's send completes (the level-echo rule in
        // OnReceiverStatusChanged keeps that reply away from the console). Sending it anyway makes the
        // outcome the same whether or not a device unmutes on a level change, and an unmute of an
        // unmuted speaker is harmless. Without a held level, an unmuted baseline still means there is
        // nothing to send.
        if (superseded || (!muteIsSettling && !_lastSetMute && levelBeforeUnmute == null))
        {
          continue;
        }
      }

      bool sent;
      try
      {
        sent = await SendMuteToDeviceAsync(connection.Client, next.Muted)
          .WaitAsync(ConsoleCommandTimeout, _timeProvider).ConfigureAwait(false);
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Cast: the console {Action} could not be applied to the speaker",
          next.Muted ? "mute" : "unmute");
        sent = false;
      }

      if (!sent)
      {
        if (next.Reassert)
        {
          // Hostile review L2: a re-assert is sent once, for one status, and is not retried, so a
          // failed one leaves the speaker unmuted under a muted console until something else mutes
          // it. Said at Warning on the follower's logger, which the shipped log configuration keeps.
          ConsoleLogger.LogWarning(
            "Cast: speaker {Name} reported itself unmuted while the console is muted and could not be muted again — " +
            "toggle the console's mute, or mute it on the speaker",
            connection.Device.FriendlyName);
        }

        continue;
      }

      if (next.Muted)
      {
        Volatile.Write(ref _consoleMutedGeneration, connection.Generation);
        RememberConsoleMute(connection.Device.Id);
        if (next.Reassert)
        {
          ConsoleLogger.LogInformation(
            "Cast: speaker {Name} reported itself unmuted while the console is muted — muted it again",
            connection.Device.FriendlyName);
        }
      }
      else
      {
        Interlocked.CompareExchange(ref _consoleMutedGeneration, -1, connection.Generation);
        ForgetConsoleMute(connection.Device.Id);
      }

      applied = next.Muted;
      appliedLevelBeforeUnmute = levelBeforeUnmute;
    }

    return (applied, appliedLevelBeforeUnmute);
  }

  /// <summary>
  /// Clears the "muted by console" mark of connection <paramref name="generation"/> and, while it is
  /// still the published connection, forgets the console-mute record of its device (hostile review L3).
  /// Sends nothing.
  /// </summary>
  private async Task ReleaseConsoleMuteRecordAsync(int generation)
  {
    Interlocked.CompareExchange(ref _consoleMutedGeneration, -1, generation);
    var connection = await SnapshotPublishedConnectionAsync().ConfigureAwait(false);
    if (connection != null && connection.Generation == generation)
    {
      ForgetConsoleMute(connection.Device.Id);
    }
  }

  private bool HasHeldConsoleVolume()
  {
    lock (_consoleVolumeLock)
    {
      return _heldConsoleVolume != null;
    }
  }

  /// <summary>
  /// Mutes the speaker as streaming starts when the console is muted, so a muted console never
  /// plays out loud on it. Never UNmutes: a speaker muted on its own side while the console is
  /// not stays muted. Not gated on the console's active output — this runs only from
  /// <c>StartAsync</c>, i.e. because Cast is being made the output, and on the common path
  /// (<c>cast/connect</c>) the output gate records <c>google-cast</c> only after the stream has
  /// started.
  /// </summary>
  /// <remarks>
  /// Skipped only when this connection has positively seen the speaker muted. A speaker whose
  /// state is unknown — its initial read failed, so the baseline is still the "not muted" that
  /// <see cref="ResetSpeakerStateForNewConnection"/> sets — is treated as unmuted, and the mute is
  /// sent (pre-merge review M2). Sending a mute to an already-muted speaker is harmless; skipping
  /// one is how a muted console would play out loud.
  /// </remarks>
  private async Task MuteForConsoleAtStartAsync()
  {
    bool consoleMuted;
    try
    {
      consoleMuted = _isConsoleMuted?.Invoke() ?? false;
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: could not read the console's mute state");
      return;
    }

    if (!consoleMuted || _lastSetMute)
    {
      // Not muted, or this connection has already seen the speaker muted — by us earlier in
      // this start (then it is already marked), by us on an earlier connection to this device
      // (then RecallConsoleMuteAsync re-armed the mark when the initial read found it muted), or
      // on its own side (then a teardown must not unmute it, so it is not marked).
      return;
    }

    var connection = await SnapshotPublishedConnectionAsync().ConfigureAwait(false);
    if (connection == null)
    {
      return;
    }

    try
    {
      if (await SendMuteToDeviceAsync(connection.Client, true)
            .WaitAsync(ConsoleCommandTimeout, _timeProvider).ConfigureAwait(false))
      {
        Volatile.Write(ref _consoleMutedGeneration, connection.Generation);
        RememberConsoleMute(connection.Device.Id);
        ConsoleLogger.LogInformation(
          "Cast: console is muted → speaker {Name} muted as casting starts", connection.Device.FriendlyName);
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Cast: could not mute {Name} for the muted console as casting started",
        connection.Device.FriendlyName);
    }
  }

  /// <summary>Records that this application muted <paramref name="deviceId"/> for the console.</summary>
  private void RememberConsoleMute(string deviceId)
  {
    lock (_consoleMuteLock)
    {
      _consoleMutedDeviceId = deviceId;
    }
  }

  /// <summary>
  /// Forgets the console mute recorded for <paramref name="deviceId"/>, if that is the device
  /// recorded; a different device's record is left alone.
  /// </summary>
  private void ForgetConsoleMute(string? deviceId)
  {
    lock (_consoleMuteLock)
    {
      if (deviceId != null && string.Equals(_consoleMutedDeviceId, deviceId, StringComparison.Ordinal))
      {
        _consoleMutedDeviceId = null;
      }
    }
  }

  /// <summary>
  /// On a new connection's initial read (hostile review F11): if <paramref name="device"/> is the
  /// speaker this application last muted for the console and has not seen unmuted since — e.g. the
  /// connection that muted it was LOST, so nothing could unmute it — re-arm the "muted by console"
  /// mark for connection <paramref name="generation"/> when the read shows it still muted, and
  /// forget the record when the read shows it unmuted (someone unmuted it elsewhere).
  /// </summary>
  /// <remarks>
  /// Sends nothing and raises nothing; it only decides what <see cref="IsSpeakerMutedByConsole"/>
  /// reports. With the mark re-armed, the follower's activation reconcile unmutes the speaker if the
  /// console is unmuted, nothing is sent while the console is still muted, and a deliberate teardown
  /// releases it like any console mute (application stop first). A connection to a different
  /// device leaves the record as it is. The mark is written under <c>_lifecycleLock</c> and only
  /// while <paramref name="generation"/> is still the published connection, so it cannot land on a
  /// connection published after this one (whose publish resets it under the same lock). The record
  /// is in-process only; see <c>_consoleMutedDeviceId</c>.
  /// </remarks>
  private async Task RecallConsoleMuteAsync(int generation, ChromecastDeviceInfo device, bool speakerMuted)
  {
    bool rearmed;
    await _lifecycleLock.WaitAsync().ConfigureAwait(false);
    try
    {
      rearmed = RecallConsoleMute_Locked(generation, device.Id, speakerMuted);
    }
    finally
    {
      _lifecycleLock.Release();
    }

    if (rearmed)
    {
      LogConsoleMuteRecalled(device.FriendlyName);
    }
  }

  /// <summary>
  /// The decision behind <see cref="RecallConsoleMuteAsync"/>. Caller holds <c>_lifecycleLock</c>.
  /// Await-free. Returns true when the mark was re-armed.
  /// </summary>
  private bool RecallConsoleMute_Locked(int generation, string deviceId, bool speakerMuted)
  {
    if (_publishedGeneration != generation || _connectionGeneration != generation)
    {
      return false;
    }

    lock (_consoleMuteLock)
    {
      if (!string.Equals(_consoleMutedDeviceId, deviceId, StringComparison.Ordinal))
      {
        return false;
      }

      if (speakerMuted)
      {
        Volatile.Write(ref _consoleMutedGeneration, generation);
        return true;
      }

      _consoleMutedDeviceId = null;
      return false;
    }
  }

  private void LogConsoleMuteRecalled(string deviceName) =>
    ConsoleLogger.LogInformation(
      "Cast: speaker {Name} is still muted from an earlier console mute — treated as muted by the console",
      deviceName);

  /// <summary>
  /// Before a deliberate teardown of connection <paramref name="generation"/>: if this
  /// application muted its speaker for the console, stops the receiver application on the device
  /// and THEN unmutes the speaker, so it is not left muted for its next user. Bounded by short
  /// timeouts; never throws. A connection that was LOST is not handled here (see
  /// <c>HandleConnectionLostAsync</c>): it cannot be unmuted.
  /// </summary>
  /// <remarks>
  /// <para><b>What is guaranteed</b> (pre-merge review H1): an unmute is sent only when the
  /// device's most recent receiver status — the one SharpCaster holds for the channel, or the
  /// answer to the stop sent here — lists no receiver application of ours (the one this connection
  /// launched, else <c>ApplicationId</c>; see <see cref="StopReceiverApplicationAsync"/>), so
  /// neither the live HttpMp3 stream nor DirectChannel audio the receiver had buffered can play out
  /// loud after it. When that held status already lists none, no stop is sent and the unmute
  /// follows without a new round-trip; the status is then as current as the device last made it.
  /// If it cannot be established (the held status has no applications list, which is also how a
  /// channel that never received a status looks — hostile review F4 — the stop
  /// failed or timed out, the device's answer still lists our application, or a different
  /// application is first in its status, which the library's stop would close instead) the
  /// speaker is deliberately LEFT MUTED and an Information line says so: a muted speaker the owner
  /// has to unmute is recoverable; a muted console playing out loud is the one outcome this
  /// feature must never produce. The mark is kept in that case, so a later teardown of the same
  /// connection (DisconnectAsync after StopAsync) tries again.</para>
  /// <para><b>When the unmute on this connection fails</b> (AUD-81 follow-up, D2). Measured on the
  /// box 2026-10-01: stopping our receiver application makes the speaker close our connection, so the
  /// unmute sent after the stop timed out. After a confirmed stop, an unmute that times out, throws
  /// or finds no receiver channel — or whose connection is reported lost before it is sent (then it
  /// is not sent) or while it is on the wire (then it is not waited for; hostile review L6) — is
  /// retried over a fresh, short-lived connection that launches
  /// nothing (<see cref="UnmuteOverFreshConnectionAsync"/>), which unmutes only when the device's own
  /// fresh status shows our application not running and the speaker muted — the same H1 guarantee.
  /// It is not tried when the console is no longer the reason the speaker is muted (the per-device
  /// console-mute record was cleared — e.g. an unmute was observed on the speaker meanwhile).</para>
  /// <para><b>What is not:</b> that the unmute itself lands (a failure is logged; the speaker stays
  /// muted). Only a connection the console muted is touched: otherwise a teardown leaves the
  /// receiver application to the media-stop and close paths, as before AUD-81.</para>
  /// <para>A later <c>StartAsync</c> on the same client still launches the application:
  /// SharpCaster 3.0.0's <c>ChromecastClient.LaunchApplicationAsync</c> joins an existing session
  /// only when its last receiver status lists the application, and the stop's response — a
  /// RECEIVER_STATUS without it — is what that status is replaced with (the receive loop runs
  /// <c>ReceiverChannel.OnMessageReceived</c> before completing the request).</para>
  /// </remarks>
  private async Task ReleaseConsoleMuteAsync(
    ChromecastClient? client, int generation, ChromecastDeviceInfo? device, ChromecastReceiver? receiver)
  {
    var deviceName = device?.FriendlyName;
    if (client == null || generation < 0 || Volatile.Read(ref _consoleMutedGeneration) != generation)
    {
      return;
    }

    bool applicationGone;
    try
    {
      applicationGone = await StopReceiverApplicationAsync(client)
        .WaitAsync(TeardownAppStopTimeout, _timeProvider).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: stopping the receiver application before the teardown unmute failed");
      applicationGone = false;
    }

    if (!applicationGone)
    {
      ConsoleLogger.LogInformation(
        "Cast: speaker {Name} left muted — its receiver application could not be confirmed stopped, and " +
        "unmuting could play our audio under a muted console; unmute it on the speaker or in Google Home",
        deviceName);
      return;
    }

    // Claimed only now, so a failed stop above keeps the mark for a later teardown to retry.
    if (Interlocked.CompareExchange(ref _consoleMutedGeneration, -1, generation) != generation)
    {
      return;
    }

    Exception? failure = null;
    var lossWatch = new TeardownLossWatch(generation);
    // Round-3 LOW-3: a full fence before the read of _lastReportedLossGeneration below (see
    // ReportConnectionLost).
    Interlocked.Exchange(ref _teardownLossWatch, lossWatch);
    try
    {
      if (Volatile.Read(ref _lastReportedLossGeneration) == generation)
      {
        // L6: this connection is already reported lost (on the box: the speaker closed it when our
        // application stopped) — an unmute on it can only time out.
        failure = new ObjectDisposedException("the Cast connection", "reported lost before the teardown unmute");
        _logger.LogDebug("Cast: the connection was reported lost — unmuting over a new connection directly");
      }
      else
      {
        var unmute = SendMuteToDeviceAsync(client, false).WaitAsync(TeardownUnmuteTimeout, _timeProvider);
        if (await Task.WhenAny(unmute, lossWatch.Lost.Task).ConfigureAwait(false) == unmute)
        {
          if (await unmute.ConfigureAwait(false))
          {
            ConsoleLogger.LogInformation(
              "Cast: speaker {Name} unmuted before closing, after its receiver application stopped — it had been muted for the console",
              deviceName);
            ForgetConsoleMute(device?.Id);
            return;
          }
        }
        else
        {
          // L6: the connection was reported lost while the unmute was on the wire. It is not waited
          // for; whatever it ends with is observed here. The fresh connection reads whether it landed.
          _ = unmute.ContinueWith(
            t => _logger.LogDebug(t.Exception, "Cast: the teardown unmute on the lost connection failed"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
          failure = new ObjectDisposedException("the Cast connection", "reported lost during the teardown unmute");
          _logger.LogDebug("Cast: the connection was reported lost during the teardown unmute — unmuting over a new connection");
        }
      }
    }
    catch (Exception ex)
    {
      failure = ex;
      _logger.LogDebug(ex, "Cast: teardown unmute on the existing connection failed");
    }
    finally
    {
      Interlocked.CompareExchange(ref _teardownLossWatch, null, lossWatch);
    }

    // D2: the connection is unusable (no receiver channel) or the unmute failed or timed out —
    // on the box, because the speaker closed our connection when its application stopped.
    if (device == null || receiver == null)
    {
      ConsoleLogger.LogInformation(
        "Cast: could not unmute speaker {Name} before closing ({Error}) — it may stay muted",
        deviceName, failure?.GetType().Name ?? "no receiver channel");
      return;
    }

    await UnmuteOverFreshConnectionAsync(receiver, device).ConfigureAwait(false);
  }

  /// <summary>
  /// <b>Test seam (kind C — substitution).</b> Substitutes the fresh, short-lived connection behind
  /// <see cref="UnmuteOverFreshConnectionAsync"/> (AUD-81 follow-up, D2): <c>Connect</c> stands in for
  /// <c>ChromecastClient.ConnectChromecast</c> and returns the device's status (or throws, or never
  /// completes), <c>Unmute</c> for the SET_MUTE false sent over it. Set by <c>CastConsoleTestHarness</c>.
  /// <b>Why the real path is unreachable:</b> the same as <see cref="CastSetMuteOverrideForTests"/> —
  /// no fake socket speaks the Cast protocol (or completes its TLS handshake).
  /// <b>NOT covered by this seam:</b> that SharpCaster 3.0.0's <c>ConnectChromecast</c> launches no
  /// application (checked against its decompiled source: TCP, TLS, CONNECT to the platform receiver,
  /// GET_STATUS — no LAUNCH), and that the client is disconnected afterwards. WHEN the fresh connection
  /// is tried, the decision taken on its status, the bound and the bookkeeping are real.
  /// Null (and therefore free) in production.
  /// </summary>
  internal (Func<ChromecastReceiver, Task<ChromecastStatus?>> Connect, Func<Task> Unmute)? CastFreshConnectionOverrideForTests { get; set; }

  /// <summary>The whole fresh-connection unmute, connect to disconnect, is bounded by this.</summary>
  private static readonly TimeSpan FreshConnectionUnmuteTimeout = TimeSpan.FromSeconds(5);

  private enum FreshUnmuteOutcome { Unmuted, AlreadyUnmuted, OurApplicationRunning, StatusUnreadable, NoLongerTheConsoles }

  /// <summary>
  /// AUD-81 follow-up (D2): after a deliberate teardown whose unmute could not be sent on the closing
  /// connection, opens a FRESH connection to the same device that launches nothing, reads its receiver
  /// status, and — only if that status lists neither <c>ApplicationId</c> nor the application this
  /// connection launched (AUD-112: the HttpMp3 fallback's receiver), and shows
  /// the speaker muted — sends SET_MUTE false; then closes it. Bounded as a whole by
  /// <see cref="FreshConnectionUnmuteTimeout"/> on the injected clock. One Information line with the
  /// outcome. Never throws.
  /// </summary>
  /// <remarks>
  /// <para>Called only from <see cref="ReleaseConsoleMuteAsync"/>, i.e. only on a deliberate
  /// teardown after our application was confirmed stopped — never on a connection loss.</para>
  /// <para>The status here is the device's own answer to a fresh GET_STATUS, so a missing
  /// applications list means nothing is running (unlike the held status of the old channel, see
  /// <see cref="StopReceiverApplicationAsync"/>). A status without a volume is "unreadable" and the
  /// speaker is left muted.</para>
  /// <para>The console-mute record for the device (<c>_consoleMutedDeviceId</c>) is checked before
  /// connecting and again just before the SET_MUTE: if it was cleared meanwhile the console is no
  /// longer the reason, and nothing is sent. On a bound that expires, the connection attempt is
  /// abandoned (it cannot be cancelled) and told not to send the unmute if it completes later; an
  /// unmute already on the wire at that moment is not recalled.</para>
  /// </remarks>
  private async Task UnmuteOverFreshConnectionAsync(ChromecastReceiver receiver, ChromecastDeviceInfo device)
  {
    if (!IsConsoleMuteRecordedFor(device.Id))
    {
      _logger.LogDebug(
        "Cast: {Name} is no longer muted for the console — no unmute over a new connection", device.FriendlyName);
      return;
    }

    // Hostile review L4. The client is created here, not inside the attempt, so that an attempt
    // abandoned on the bound — ConnectChromecast can hang — is still closed: its socket would
    // otherwise stay open (and its heartbeat running) until the connect gave up by itself.
    using var abandon = new CancellationTokenSource();
    var client = CastFreshConnectionOverrideForTests == null ? NewShortLivedClient() : null;
    var attempt = FreshConnectionUnmuteCoreAsync(receiver, client, device.Id, abandon.Token);
    FreshUnmuteOutcome outcome;
    try
    {
      outcome = await attempt.WaitAsync(FreshConnectionUnmuteTimeout, _timeProvider).ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      abandon.Cancel();
      // The abandoned attempt keeps running; whatever it throws later is observed, not left to the
      // unobserved-task handler.
      _ = attempt.ContinueWith(
        t => _logger.LogDebug(t.Exception, "Cast: the abandoned unmute connection failed after its bound"),
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
        TaskScheduler.Default);
      if (client != null)
      {
        _ = CloseShortLivedClientAsync(client);
      }

      ConsoleLogger.LogInformation(
        "Cast: speaker {Name} left muted — it could not be reached over a new connection to unmute it ({Error}); " +
        "unmute it on the speaker or in Google Home",
        device.FriendlyName, ex.GetType().Name);
      _logger.LogDebug(ex, "Cast: the unmute over a new connection failed");
      return;
    }

    switch (outcome)
    {
      case FreshUnmuteOutcome.Unmuted:
        ForgetConsoleMute(device.Id);
        ConsoleLogger.LogInformation(
          "Cast: speaker {Name} unmuted over a new connection after closing — the old connection could not send it; " +
          "it had been muted for the console",
          device.FriendlyName);
        break;
      case FreshUnmuteOutcome.AlreadyUnmuted:
        ForgetConsoleMute(device.Id);
        ConsoleLogger.LogInformation(
          "Cast: speaker {Name} is already unmuted after closing (read over a new connection)", device.FriendlyName);
        break;
      case FreshUnmuteOutcome.OurApplicationRunning:
        ConsoleLogger.LogInformation(
          "Cast: speaker {Name} left muted — a new connection still shows our receiver application running, and " +
          "unmuting could play our audio under a muted console; unmute it on the speaker or in Google Home",
          device.FriendlyName);
        break;
      case FreshUnmuteOutcome.StatusUnreadable:
        ConsoleLogger.LogInformation(
          "Cast: speaker {Name} left muted — a new connection could not read its status; unmute it on the speaker or in Google Home",
          device.FriendlyName);
        break;
      default:
        _logger.LogDebug(
          "Cast: {Name} stopped being muted for the console during the new connection — no unmute sent", device.FriendlyName);
        break;
    }
  }

  /// <summary>
  /// The fresh connection itself: connect (no launch), decide on its status, maybe unmute, close.
  /// <paramref name="client"/> is null only when the test seam stands in for the connection.
  /// Throws what the connect or the unmute throws.
  /// </summary>
  private async Task<FreshUnmuteOutcome> FreshConnectionUnmuteCoreAsync(
    ChromecastReceiver receiver, ChromecastClient? client, string deviceId, CancellationToken abandoned)
  {
    if (client == null)
    {
      var fake = CastFreshConnectionOverrideForTests
        ?? throw new InvalidOperationException("no client and no test connection");
      return await DecideFreshUnmuteAsync(
        await fake.Connect(receiver).ConfigureAwait(false), fake.Unmute, deviceId, abandoned).ConfigureAwait(false);
    }

    try
    {
      var status = await client.ConnectChromecast(receiver).ConfigureAwait(false);
      return await DecideFreshUnmuteAsync(status, async () =>
      {
        var channel = client.GetChannel<ReceiverChannel>()
          ?? throw new InvalidOperationException("the new connection exposes no receiver channel");
        await channel.SetMute(false).ConfigureAwait(false);
      }, deviceId, abandoned).ConfigureAwait(false);
    }
    finally
    {
      // A second close after an abandon's is harmless: both are guarded.
      await CloseShortLivedClientAsync(client).ConfigureAwait(false);
    }
  }

  /// <summary>A client for the short-lived unmute connection, with SharpCaster's callbacks guarded.</summary>
  private ChromecastClient NewShortLivedClient()
  {
    var client = new ChromecastClient();
    // AUD-84: SharpCaster's heartbeat-timeout handler is async void; unguarded, a throw there ends
    // the process. A fault on this throwaway connection matters to nothing else.
    SharpCasterCallbackGuard.TryHarden(
      client, fault => _logger.LogDebug(fault, "Cast: fault on the short-lived unmute connection"), _logger);
    return client;
  }

  /// <summary>Closes the short-lived unmute connection. Never throws.</summary>
  private async Task CloseShortLivedClientAsync(ChromecastClient client)
  {
    try
    {
      await client.DisconnectAsync().ConfigureAwait(false);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Cast: error closing the short-lived unmute connection");
    }
  }

  private async Task<FreshUnmuteOutcome> DecideFreshUnmuteAsync(
    ChromecastStatus? status, Func<Task> unmute, string deviceId, CancellationToken abandoned)
  {
    if (status?.Volume == null)
    {
      return FreshUnmuteOutcome.StatusUnreadable;
    }

    // AUD-112: either receiver may be ours — the configured one, or the one this connection
    // launched (the HttpMp3 fallback's). Treating both as ours can only leave the speaker muted
    // more often, which is the safe direction here.
    var configuredId = _options.ApplicationId;
    var launchedId = _launchedApplicationId;
    if (status.Applications?.Any(a => a.AppId == configuredId || (launchedId != null && a.AppId == launchedId)) == true)
    {
      return FreshUnmuteOutcome.OurApplicationRunning;
    }

    if (status.Volume.Muted != true)
    {
      return FreshUnmuteOutcome.AlreadyUnmuted;
    }

    if (abandoned.IsCancellationRequested || !IsConsoleMuteRecordedFor(deviceId))
    {
      return FreshUnmuteOutcome.NoLongerTheConsoles;
    }

    await unmute().ConfigureAwait(false);
    return FreshUnmuteOutcome.Unmuted;
  }

  /// <summary>True while <paramref name="deviceId"/> is the device recorded as muted for the console.</summary>
  private bool IsConsoleMuteRecordedFor(string deviceId)
  {
    lock (_consoleMuteLock)
    {
      return string.Equals(_consoleMutedDeviceId, deviceId, StringComparison.Ordinal);
    }
  }

  /// <summary>
  /// Stops our receiver application (the one this connection launched, else <c>ApplicationId</c>;
  /// AUD-112) on the device behind
  /// <paramref name="client"/>. True when the channel's most recent receiver status lists no
  /// application of ours (none was running, or the stop sent here removed it); false when the held
  /// status has no applications list (never received, or not reported), or that cannot otherwise
  /// be established. Throws what SharpCaster throws.
  /// </summary>
  private async Task<bool> StopReceiverApplicationAsync(ChromecastClient client)
  {
    if (CastStopApplicationOverrideForTests != null)
    {
      return await CastStopApplicationOverrideForTests().ConfigureAwait(false);
    }

    var receiverChannel = client.GetChannel<ReceiverChannel>();
    if (receiverChannel == null)
    {
      return false;
    }

    // AUD-112: the application this connection launched (the HttpMp3 fallback's receiver when the
    // fallback was taken), else the configured one — so a fallback session is stopped, and a
    // stranger's session of the other receiver is not.
    var applicationId = _launchedApplicationId ?? _options.ApplicationId;
    var status = receiverChannel.ReceiverStatus;
    if (status?.Applications == null)
    {
      // Hostile review F4. Unknown is not "stopped": the speaker stays muted. A held status with
      // no applications list is treated as unknown, not as "nothing running", because that is
      // exactly how SharpCaster 3.0.0 presents a channel that has never received a status — its
      // ReceiverStatus is a default object, not null (measured in
      // GoogleCastOutputConsoleVolumeTests.WithNoReceiverStatusEverReceived_…). The cost: a device
      // whose real status omits the list is left muted at teardown, which is logged and
      // recoverable. (The stop's own answer below is the device's report, so there a missing
      // list does mean nothing is running.)
      return false;
    }

    var ours = status.Applications.FirstOrDefault(a => a.AppId == applicationId);
    if (ours == null)
    {
      // The device's last status lists no application of ours: nothing of ours can be playing.
      return true;
    }

    if (!ReferenceEquals(status.Application, ours))
    {
      // SharpCaster's StopApplication stops the FIRST application in the status. Closing someone
      // else's is not ours to do, so our stop cannot be made.
      return false;
    }

    var after = await receiverChannel.StopApplication().ConfigureAwait(false);
    return after != null && after.Applications?.Any(a => a.AppId == applicationId) != true;
  }

  /// <summary>
  /// Sends <paramref name="muted"/> as a SET_MUTE, recording it in the echo memory and baseline
  /// first. Returns false when the client exposes no receiver channel (nothing sent). Throws
  /// what SharpCaster throws, with the baseline restored.
  /// </summary>
  private async Task<bool> SendMuteToDeviceAsync(ChromecastClient client, bool muted)
  {
    var echo = RecordMutePush(muted);
    var previous = _lastSetMute;
    _lastSetMute = muted;
    try
    {
      if (CastSetMuteOverrideForTests != null)
      {
        await CastSetMuteOverrideForTests(muted).ConfigureAwait(false);
      }
      else
      {
        var receiverChannel = client.GetChannel<ReceiverChannel>();
        if (receiverChannel == null)
        {
          _lastSetMute = previous;
          return false;
        }

        await receiverChannel.SetMute(muted).ConfigureAwait(false);
      }

      // LOW-2: the speaker acknowledged this state, so the baseline is now an observation.
      Volatile.Write(ref _speakerMuteObserved, true);
      return true;
    }
    catch
    {
      _lastSetMute = previous;
      throw;
    }
    finally
    {
      CompleteEchoPush(echo);
    }
  }

  /// <summary>
  /// A LIVE read of the connected speaker's level and mute, bounded at 3 s, for diagnostics
  /// (<c>GET /api/devices/cast/volume</c>). Null when the output is not <c>Streaming</c> with a
  /// published connection. Read-only: changes nothing here and fires nothing — including through
  /// SharpCaster's side door, which raises the read's GET_STATUS response as a
  /// <c>ReceiverStatusChanged</c>: a status arriving while the read is in flight only re-baselines
  /// the echo filter (pre-merge review L5; see <c>_diagnosticReadsPending</c>). The price: a
  /// change made on the speaker inside that window is absorbed, not reported.
  /// </summary>
  /// <exception cref="TimeoutException">The speaker did not answer within 3 s.</exception>
  public async Task<CastSpeakerVolumeReading?> ReadSpeakerVolumeAsync(CancellationToken cancellationToken = default)
  {
    if (IsDisposed || State != AudioOutputState.Streaming)
    {
      return null;
    }

    var connection = await SnapshotPublishedConnectionAsync().ConfigureAwait(false);
    if (connection == null)
    {
      return null;
    }

    // Marked BEFORE the request is sent and lifted only when the READ completes — not when the
    // 3 s wait below gives up — because SharpCaster raises the response's status event before it
    // completes the read, however late that is.
    Interlocked.Increment(ref _diagnosticReadsPending);
    Task<(float Volume, bool Muted)?> read;
    try
    {
      read = ReadCastVolumeStatusAsync(connection.Client);
    }
    catch
    {
      Interlocked.Decrement(ref _diagnosticReadsPending);
      throw;
    }

    _ = read.ContinueWith(
      _ => Interlocked.Decrement(ref _diagnosticReadsPending),
      CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    var reading = await read.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);

    var known = KnownSpeakerLevel;
    return new CastSpeakerVolumeReading(
      connection.Device.FriendlyName,
      reading?.Volume,
      reading?.Muted,
      float.IsNaN(known) ? null : known,
      _lastSetMute,
      IsSpeakerMutedByConsole);
  }

  /// <summary>Records a level sent to the device, for <see cref="IsRecentVolumePush"/>.</summary>
  private EchoPush<float> RecordVolumePush(float level, float before)
  {
    lock (_echoLock)
    {
      PruneEchoMemory_Locked();
      var push = new EchoPush<float>(level, _timeProvider.GetTimestamp()) { Before = before };
      _recentVolumePushes.Add(push);
      return push;
    }
  }

  /// <summary>Records a mute sent to the device, for <see cref="IsRecentMutePush"/>.</summary>
  private EchoPush<bool> RecordMutePush(bool muted)
  {
    lock (_echoLock)
    {
      PruneEchoMemory_Locked();
      var push = new EchoPush<bool>(muted, _timeProvider.GetTimestamp());
      _recentMutePushes.Add(push);
      return push;
    }
  }

  /// <summary>
  /// Marks a recorded send complete (acknowledged, failed or abandoned) and re-stamps it, so its
  /// confirmation is recognised for <see cref="EchoWindow"/> from completion, not from start.
  /// </summary>
  private void CompleteEchoPush<T>(EchoPush<T> push)
  {
    lock (_echoLock)
    {
      push.Stamp = _timeProvider.GetTimestamp();
      push.InFlight = false;
    }
  }

  /// <summary>
  /// True when <paramref name="level"/> is the echo of a level this application sent: within
  /// <see cref="EchoLevelTolerance"/> of any retained push (in flight, or completed within the
  /// last <see cref="EchoWindow"/>), or within the closed range spanned by the FRESH pushes —
  /// those stamped within the last <see cref="EchoWindow"/> — widened by that tolerance at each
  /// end. False when there are none.
  /// </summary>
  /// <remarks>
  /// <para>Hostile review F3. This used to be "within 0.01 of one recent push", so a speaker that
  /// quantises more coarsely than 0.01 reported our own push as an external change — master volume
  /// rewritten and AUD-80 remembering it. A level between two of our recent pushes is an echo
  /// however the device rounded it: during a console drag (0.437 then 0.50) a 1/15-step speaker's
  /// 0.4667 is recognised.</para>
  /// <para>Hostile re-review M2. The range alone missed the echo that always arrives — the final
  /// level of a move is an extreme of the range (or the only push), and a 1/15-step speaker reports
  /// 0.50 as 0.5333. The tolerance is therefore the larger of 0.01 and just over half the step the
  /// speaker reports (<see cref="_speakerStepInterval"/>): a speaker rounding to its nearest step is
  /// never more than half a step from what it was sent. With no step reported it stays 0.01, and
  /// such a speaker's coarse echo of a single push still reads as external.</para>
  /// <para>Re-review L1. A push whose send is still in flight more than <see cref="EchoWindow"/>
  /// after it started (a slow or abandoned send — a timed-out console push stays in flight until
  /// SharpCaster gives up, up to <see cref="EchoInFlightLimit"/>) still matches its own echo by the
  /// point tolerance, but no longer stretches the range: one stale entry plus a later push used to
  /// span a range wide enough to absorb a genuine speaker change for up to 35 s.</para>
  /// <para>What it gives up: a genuine change made on the speaker within the window that lands
  /// inside the fresh range, or within the tolerance of a retained push, is absorbed, not
  /// reported. Anything else is reported (AUD-5), except the level before a recent push
  /// (AUD-118, <see cref="IsLevelBeforeRecentPush"/>).</para>
  /// </remarks>
  private bool IsRecentVolumePush(float level)
  {
    var tolerance = EchoLevelTolerance;
    lock (_echoLock)
    {
      PruneEchoMemory_Locked();

      float lowest = float.MaxValue;
      float highest = float.MinValue;
      foreach (EchoPush<float> push in _recentVolumePushes)
      {
        if (Math.Abs(level - push.Value) <= tolerance)
        {
          return true;
        }

        if (_timeProvider.GetElapsedTime(push.Stamp) <= EchoWindow)
        {
          lowest = Math.Min(lowest, push.Value);
          highest = Math.Max(highest, push.Value);
        }
      }

      return lowest <= highest && level >= lowest - tolerance && level <= highest + tolerance;
    }
  }

  /// <summary>
  /// The echo tolerance for a level: <see cref="MinEchoLevelTolerance"/>, or just over half the
  /// speaker's reported volume step when that is larger (hostile re-review M2).
  /// </summary>
  private float EchoLevelTolerance
  {
    get
    {
      var step = Volatile.Read(ref _speakerStepInterval);
      return float.IsNaN(step) ? MinEchoLevelTolerance : Math.Max(MinEchoLevelTolerance, (step / 2f) + 0.001f);
    }
  }

  /// <summary>
  /// Records the volume step a receiver status reports, when it reports a usable one (see
  /// <see cref="_speakerStepInterval"/>). A missing or out-of-range value changes nothing.
  /// </summary>
  private void NoteSpeakerStepInterval(double? stepInterval)
  {
    if (stepInterval is double step && step > 0 && step <= MaxSpeakerStepInterval)
    {
      Volatile.Write(ref _speakerStepInterval, (float)step);
    }
  }

  /// <summary>
  /// True when <paramref name="muted"/> was sent by a send in flight or completed within the last
  /// <see cref="EchoWindow"/>.
  /// </summary>
  private bool IsRecentMutePush(bool muted)
  {
    lock (_echoLock)
    {
      PruneEchoMemory_Locked();
      return _recentMutePushes.Exists(p => p.Value == muted);
    }
  }

  /// <summary>
  /// Whether the newest SET_MUTE of ours asks for <paramref name="muted"/> and the speaker may still report the state
  /// before it: sent within <see cref="EchoWindow"/> and not acknowledged, or completed within
  /// <paramref name="afterCompletion"/>. Bounded so that a send that is never answered stops counting.
  /// </summary>
  private bool IsMutePushSettling(bool muted, TimeSpan afterCompletion)
  {
    lock (_echoLock)
    {
      return _recentMutePushes.LastOrDefault() is { } push
        && push.Value == muted
        && _timeProvider.GetElapsedTime(push.Stamp) < (push.InFlight ? EchoWindow : afterCompletion);
    }
  }

  /// <summary>
  /// AUD-118. Whether <paramref name="level"/> is the one the speaker held before a SET_VOLUME of ours that it may not
  /// have applied yet: sent within <see cref="EchoWindow"/> and not acknowledged, or completed within
  /// <see cref="SettleWindow"/>. Compared as the baseline is, not by the wider echo tolerance: the speaker repeats a
  /// level it already had.
  /// </summary>
  private bool IsLevelBeforeRecentPush(float level)
  {
    lock (_echoLock)
    {
      return _recentVolumePushes.Exists(p =>
        Math.Abs(level - p.Before) <= MinEchoLevelTolerance
        && _timeProvider.GetElapsedTime(p.Stamp) < (p.InFlight ? EchoWindow : SettleWindow));
    }
  }

  /// <summary>AUD-118: stops <see cref="IsLevelBeforeRecentPush"/> matching any level recorded so far.</summary>
  private void ForgetLevelsBeforePushes()
  {
    lock (_echoLock)
    {
      _recentVolumePushes.ForEach(p => p.Before = float.NaN);
    }
  }

  /// <summary>How many SET_MUTE true the echo memory holds: in flight, or completed within <see cref="EchoWindow"/>.</summary>
  private int RecentMutesSent()
  {
    lock (_echoLock)
    {
      PruneEchoMemory_Locked();
      return _recentMutePushes.Count(p => p.Value);
    }
  }

  private void PruneEchoMemory_Locked()
  {
    _recentVolumePushes.RemoveAll(IsExpired);
    _recentMutePushes.RemoveAll(IsExpired);
  }

  private bool IsExpired<T>(EchoPush<T> push) =>
    _timeProvider.GetElapsedTime(push.Stamp) > (push.InFlight ? EchoInFlightLimit : EchoWindow);

  /// <inheritdoc />
  public override async ValueTask DisposeAsync()
  {
    if (IsDisposed)
    {
      return;
    }

    if (_connectedReceiver != null)
    {
      try
      {
        await DisconnectAsync();
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Error during disconnect in dispose");
      }
    }

    var directStreaming = Interlocked.Exchange(ref _directStreaming, null);
    if (directStreaming != null)
    {
      var directChannel = Interlocked.Exchange(ref _directChannel, null);
      try
      {
        await directStreaming.DisposeAsync();
      }
      finally
      {
        UnregisterCustomChannel(directChannel);
      }
    }

    CancelPendingMetadataUpdate();

    // Final generation bump so a connect still in flight discards itself rather
    // than publishing onto a disposed output, and take the client as a snapshot.
    ChromecastClient? client;
    await _lifecycleLock.WaitAsync().ConfigureAwait(false);
    try
    {
      _connectionGeneration++;
      _publishedGeneration = -1;
      UnwatchConnectionLoss_Locked();
      client = _client;
      // Deliberately NOT nulled: several Start/stream helpers dereference
      // _client with `!` on the assumption it outlives the output, and nulling
      // it here would turn disposal-during-startup into an NRE instead of the
      // ObjectDisposedException those paths already expect.
    }
    finally
    {
      _lifecycleLock.Release();
    }

    if (client != null)
    {
      await client.DisconnectAsync().ConfigureAwait(false);
    }

    _lifecycleLock.Dispose();
    DisposeBase();
  }
}

/// <summary>
/// AUD-112. What one Cast start decided, for diagnostics.
/// </summary>
/// <param name="DeviceName">The speaker's friendly name.</param>
/// <param name="DeviceModel">Its model (mDNS <c>md</c>, else the connect request's), or null.</param>
/// <param name="ConfiguredMode"><c>GoogleCast:StreamingMode</c> as configured.</param>
/// <param name="EffectiveMode">"DirectChannel" or "HttpMp3": what is actually streaming.</param>
/// <param name="ApplicationId">The receiver application launched last.</param>
/// <param name="Capability">One of the <see cref="DirectChannelCapability"/> values.</param>
/// <param name="FallbackReason">Why HttpMp3 replaced a configured DirectChannel; null when it did not.</param>
public sealed record CastStreamingDecision(
  string? DeviceName,
  string? DeviceModel,
  string ConfiguredMode,
  string EffectiveMode,
  string ApplicationId,
  string Capability,
  string? FallbackReason);

/// <summary>
/// AUD-112. Whether a speaker can play DirectChannel, as far as one start found out.
/// </summary>
public static class DirectChannelCapability
{
  /// <summary>
  /// Nothing was checked: HttpMp3 is configured, or DirectChannel could not start for a pre-AUD-112
  /// reason (no audio engine, no transport id), in which case the decision's fallback reason says which.
  /// </summary>
  public const string NotChecked = "not-checked";

  /// <summary>The receiver reported Web Audio: DirectChannel plays.</summary>
  public const string Supported = "supported";

  /// <summary>The receiver reported no Web Audio on this start: fallback taken.</summary>
  public const string UnsupportedReported = "unsupported-reported";

  /// <summary>The receiver reported no Web Audio on an earlier start in this process: fallback taken without launching it.</summary>
  public const string UnsupportedRemembered = "unsupported-remembered";

  /// <summary>The model is listed in <c>DirectChannelUnsupportedModels</c>: fallback taken without launching the DirectChannel receiver.</summary>
  public const string UnsupportedModel = "unsupported-model";

  /// <summary>The receiver answered with a pong that has no capability field (a page older than receiver v12): DirectChannel kept.</summary>
  public const string UnknownReceiverPredatesReport = "unknown-receiver-predates-report";

  /// <summary>No pong within the probe timeout: DirectChannel kept.</summary>
  public const string UnknownNoReport = "unknown-no-report";

  /// <summary><c>DirectChannelCapabilityProbeTimeoutMs</c> is 0: not asked, DirectChannel kept.</summary>
  public const string ProbeDisabled = "probe-disabled";
}

/// <summary>
/// Information about a discovered Chromecast device.
/// </summary>
public record ChromecastDeviceInfo
{
  /// <summary>
  /// Gets or sets the unique identifier for the device.
  /// </summary>
  public required string Id { get; init; }

  /// <summary>
  /// Gets or sets the friendly name of the device.
  /// </summary>
  public required string FriendlyName { get; init; }

  /// <summary>
  /// Gets or sets the IP address of the device.
  /// </summary>
  public required string IpAddress { get; init; }

  /// <summary>
  /// Gets or sets the port number.
  /// </summary>
  public required int Port { get; init; }

  /// <summary>
  /// Gets or sets the device model.
  /// </summary>
  public required string Model { get; init; }
}

/// <summary>
/// Event arguments for Chromecast device discovery.
/// </summary>
public class ChromecastDeviceDiscoveredEventArgs : EventArgs
{
  /// <summary>
  /// Gets the discovered device.
  /// </summary>
  public required ChromecastDeviceInfo Device { get; init; }
}

/// <summary>
/// Event arguments for Chromecast connection.
/// </summary>
public class ChromecastConnectedEventArgs : EventArgs
{
  /// <summary>
  /// Gets the connected device.
  /// </summary>
  public required ChromecastDeviceInfo Device { get; init; }
}

/// <summary>
/// Event arguments for Chromecast disconnection.
/// </summary>
public class ChromecastDisconnectedEventArgs : EventArgs
{
  /// <summary>
  /// Gets the disconnected device.
  /// </summary>
  public ChromecastDeviceInfo? Device { get; init; }

  /// <summary>
  /// Gets the reason for disconnection.
  /// </summary>
  public string? Reason { get; init; }

  /// <summary>
  /// True when the connection was lost rather than closed by this application — the
  /// speaker lost power or Wi-Fi (a write to it failed or stalled, or it stopped answering
  /// heartbeats), or the receiver closed the session itself (AUD-84). False for a disconnect this application asked for.
  /// </summary>
  public bool IsConnectionLost { get; init; }
}

/// <summary>
/// Event arguments for Cast device volume changes (external).
/// </summary>
public class CastVolumeChangedEventArgs : EventArgs
{
  /// <summary>
  /// Gets the new volume level (0.0 to 1.0).
  /// </summary>
  public required float Volume { get; init; }

  /// <summary>
  /// Gets whether the device is muted.
  /// </summary>
  public required bool IsMuted { get; init; }

  /// <summary>
  /// Gets whether this is the initial sync after connecting (not an external change).
  /// </summary>
  public bool IsInitialSync { get; init; }

  /// <summary>
  /// Whether the speaker's LEVEL changed (AUD-81, pre-merge review M1). False for a change of
  /// mute only — <see cref="Volume"/> is then just the level the speaker reported alongside it,
  /// possibly quantised, and a subscriber must not copy it anywhere as if it were news. True by
  /// default, so a producer that does not distinguish keeps the old meaning.
  /// </summary>
  public bool VolumeChanged { get; init; } = true;

  /// <summary>
  /// Whether <see cref="IsMuted"/> can be copied (AUD-117). False when the report contradicts a mute or
  /// unmute this application was sending, or had sent within the last second, so it does not say where the speaker ends up.
  /// </summary>
  public bool MuteKnown { get; init; } = true;
}

/// <summary>
/// AUD-37. How <see cref="GoogleCastOutput.ConnectAsync(ChromecastDeviceInfo, CastConnectOptions, CancellationToken)"/>
/// connects. <see cref="Default"/> is a user's connect, unchanged from before.
/// </summary>
public sealed record CastConnectOptions
{
  /// <summary>A user's connect: no hold.</summary>
  public static CastConnectOptions Default { get; } = new();

  /// <summary>
  /// Review M5: the connect is made before the caller knows the receiver is free for us (the
  /// reconnect watcher connects, then reads the receiver's running applications). Until
  /// <see cref="GoogleCastOutput.ConfirmReceiverAvailable"/> — or the next connect, or a
  /// disconnect — the connection holds: the device's remembered volume is not pushed (it stays
  /// the connection's level, for the push after our receiver app launches), a never-seen
  /// device's reading is not remembered, and receiver status changes are neither reported
  /// through <see cref="GoogleCastOutput.CastVolumeChanged"/> nor remembered. The initial-sync
  /// event still fires, flagged <c>IsInitialSync</c>. Expressed as a property of the connect so
  /// that any later initial-sync machinery can honour the same flag.
  /// </summary>
  public bool HoldUntilReceiverConfirmed { get; init; }

  /// <summary>
  /// Review M3: an automatic retry (the reconnect watcher's), whose failure is expected and is
  /// reported by its caller. The connect's own failure line is logged at Debug instead of Error.
  /// </summary>
  public bool AutomaticAttempt { get; init; }
}

/// <summary>
/// The connection the console may drive, from <see cref="GoogleCastOutput.GetConsoleVolumeTarget"/> (AUD-81).
/// </summary>
/// <param name="Generation">The connection's generation; pass it back with each command.</param>
/// <param name="DeviceId">The speaker's device id (the per-device volume key).</param>
/// <param name="DeviceName">The speaker's friendly name.</param>
/// <param name="SpeakerLevel">The speaker's level as this output understands it; NaN when unknown.</param>
/// <param name="SpeakerMuted">The speaker's mute as this output last set or observed it.</param>
public readonly record struct CastConsoleTarget(
  int Generation, string DeviceId, string DeviceName, float SpeakerLevel, bool SpeakerMuted);

/// <summary>
/// The outcome of one coalesced burst of console volume pushes (AUD-81).
/// </summary>
/// <param name="AppliedLevel">The last level the speaker acknowledged, or null when none was.</param>
/// <param name="AppliedConsoleLevel">The console level that level was mapped from (NaN if not given).</param>
/// <param name="DeviceName">The speaker the applied level went to.</param>
/// <param name="Sends">How many SET_VOLUMEs were sent in the burst.</param>
/// <param name="Failed">True when at least one send failed.</param>
public sealed record CastConsoleVolumeResult(
  float? AppliedLevel, float AppliedConsoleLevel, string? DeviceName, int Sends, bool Failed);

/// <summary>
/// The outcome of a console mute or unmute request (AUD-81 follow-up).
/// </summary>
/// <param name="Acknowledged">True when the burst the request joined ended with the speaker
/// acknowledging the requested state.</param>
/// <param name="LevelBeforeUnmute">For an acknowledged unmute, the level sent to the speaker just
/// before it — the level held while the console was muted, or a console burst that was still
/// running — or null when none was sent.</param>
public readonly record struct CastConsoleMuteResult(bool Acknowledged, float? LevelBeforeUnmute);

/// <summary>
/// A live read of the connected Cast speaker's volume (AUD-81), with this output's own view beside it.
/// </summary>
/// <param name="DeviceName">The speaker's friendly name.</param>
/// <param name="Level">The level the speaker reported, or null when its status carried none.</param>
/// <param name="Muted">The mute the speaker reported, or null when its status carried no volume.</param>
/// <param name="KnownLevel">The level this output last set or observed, or null when unknown.</param>
/// <param name="KnownMuted">The mute this output last set or observed.</param>
/// <param name="MutedByConsole">True when this application muted the speaker for the console.</param>
public sealed record CastSpeakerVolumeReading(
  string DeviceName, float? Level, bool? Muted, float? KnownLevel, bool KnownMuted, bool MutedByConsole);

/// <summary>
/// Now-playing metadata to display on Cast devices (Google Home app).
/// </summary>
/// <param name="Title">Track title.</param>
/// <param name="Artist">Artist name.</param>
/// <param name="Album">Album name.</param>
/// <param name="AlbumArtUrl">Absolute URL to album art image.</param>
public record CastNowPlayingMetadata(string? Title, string? Artist, string? Album, string? AlbumArtUrl);

/// <summary>
/// A cached Cast device entry with a last-seen timestamp.
/// </summary>
public class CachedCastDevice
{
  /// <summary>
  /// Gets or sets the device info.
  /// </summary>
  public required ChromecastDeviceInfo Device { get; set; }

  /// <summary>
  /// Gets or sets when the device was last seen on the network.
  /// </summary>
  public DateTime LastSeen { get; set; }
}
