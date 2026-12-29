using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Fingerprinting.Events;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Audio.SoundFlow;
using Radio.Infrastructure.Platform.Bluetooth;
using Radio.Metrics;
using Radio.Fingerprinting.Services;
using Radio.Fingerprinting;
using Radio.Fingerprinting.Abstractions;
using Radio.Fingerprinting.Models;
using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Components;
using SoundFlow.Enums;
using Radio.Audio.SoundFlow.Sources;
using Radio.Audio.SoundFlow.Sources.Primary;

namespace Radio.Infrastructure.Audio.Sources.Primary;

/// <summary>
/// Bluetooth audio source (A2DP sink) using a platform-provided capture device.
/// Leverages USBAudioSourceBase pipeline for capture integration and fingerprinting hooks.
/// </summary>
public class BluetoothAudioSource : USBAudioSourceBase
{
  private readonly IBluetoothService _bluetoothService;
  private readonly BackgroundIdentificationService? _identificationService;
  private readonly IServiceScopeFactory? _serviceScopeFactory;
  private readonly IAlbumArtCacheService? _albumArtCache;
  private readonly IOptionsMonitor<BluetoothOptions> _options;
  private readonly SoundFlowPlaybackService? _playbackService;
  private readonly SemaphoreSlim _routeLock = new(1, 1);
  private string? _playbackId;
  private AudioCaptureDevice? _captureDevice;
  private BufferedSoundGenerator<float>? _captureGenerator;
  // AUD-29: _btPosition is the position ANCHOR — the last AVRCP Position, or where playback stood at the
  // last state change — and _positionAnchorTimestamp is when it was taken. Phones send AVRCP Position on
  // events (play/pause/seek/track change), not continuously, so Position extrapolates from the anchor
  // while Playing. Both fields are written together under _positionLock.
  private TimeSpan _btPosition;
  private long _positionAnchorTimestamp;
  private readonly object _positionLock = new();
  private readonly TimeProvider _timeProvider;
  private TimeSpan? _btDuration;
  private bool _hasMediaPlayer;

  // The phone's last reported AVRCP transport status, reduced to the one bit
  // anything asks of it.
  //
  // ⚠ This exists instead of reading MetadataInternal["PlaybackStatus"] back out,
  // even though the two are written on the same event. That dictionary is a
  // DISPLAY projection — a plain Dictionary shared with the public Metadata
  // property, written from D-Bus callback threads and enumerated on ASP.NET
  // request threads by AudioDtoMapper — and reading a state-machine input out of
  // it also requires an unguarded (string) cast. See plan AUD-12 C-169 / C-175.
  //
  // ⚠ A bool rather than a BluetoothPlaybackStatus? because a nullable enum is two
  // fields and can tear; the false default is also the right answer for "no AVRCP
  // status seen yet", which is what keeps
  // BluetoothAudioSourceTests.DeviceConnectedEvent_TakesTheMatchingBranch_AndLandsReady
  // and _WhenPlatformManaged_LandsReadyWithoutAcquiring green.
  //
  // ⛔⛔ WHAT `volatile` DOES NOT BUY, stated because the obvious reading is wrong.
  // It makes the single read and the single write of THIS FIELD atomic and ordered.
  // It does NOT make TryPromoteToPlayingFromLastAvrcpStatus atomic: that method is a
  // check-then-act across TWO unsynchronized locations, this field and State — and
  // State (AudioSourceBase) is a plain non-volatile field whose setter is itself an
  // unguarded `if (_state == value) return;`.
  //
  // The reachable lost update, found in AUD-12's pre-merge review rather than by
  // measurement: ApplyDeferredCaptureState writes Ready; TryPromoteToPlayingFromLastAvrcpStatus
  // reads a true here; a D-Bus Paused then lands, writes false here and is DISCARDED by the
  // switch (the `case Paused when State == Playing` arm sees Ready); the helper resumes and
  // writes Playing off the value it already read. Net: the phone says Paused and the source
  // says Playing, with no further edge coming to correct it until the user resumes. The
  // window is the few instructions between the helper's read and its write.
  //
  // ⚠ NOTE THE ORDER, because the obvious narration of this is wrong and an earlier draft of
  // this comment had it. It is NOT "the Paused is discarded and the helper then reads a stale
  // true" — OnPlaybackStatusChanged records this field BEFORE the switch, so by the time a
  // Paused reaches the switch this field is already false, and a volatile read after a
  // completed volatile write cannot return the old value (which is exactly what the paragraph
  // above claims volatile DOES buy). The hazard is the helper's own read-then-act, not a stale
  // read. Same net result; the mechanism is the claim, per CLAUDE.md § Pre-Merge Review.
  //
  // Before AUD-12 the same interleaving left the source in Ready, which was inert — so this is
  // a narrow NEW residual, and it is recorded rather than fixed because a lock here is a change
  // to the live audio path that AUD-12 could not UAT. It self-corrects on the next real
  // Playing edge.
  //
  // ⛔⛔ IT IS CLEARED ON DISCONNECT, AND THAT IS AN OWNER DECISION WITH A KNOWN COST.
  // Do not "simplify" the reset out of OnDeviceDisconnected; read this first.
  //
  // Why it must be cleared: AudioManager caches one BluetoothAudioSource per
  // AudioSourceType for the whole process lifetime, so an uncleared bit outlives every
  // device session — and AUD-12 ADDED a promotion on the reconnect path
  // (ApplyDeferredCaptureState, reached from BOTH OnDeviceConnected and
  // OnCaptureStreamRecovered, the latter of which describes itself as "a fresh
  // post-disconnect session"). A phone that disconnected while playing would then make
  // the NEXT session claim Playing the moment capture landed, however idle that phone
  // actually was — silently, with fingerprinting running against nothing, until the user
  // pressed play. Measured, not argued:
  // BluetoothAudioSourceTests.DeferredCapture_AfterDisconnect_DoesNotPromoteOnStaleAvrcpStatus
  // observes Playing where it should see Ready when this reset is removed.
  //
  // ⚠ WHAT CLEARING ACCEPTS, so a future reader does not mistake a deliberate trade for
  // an oversight and reverse it: a phone that KEEPS PLAYING across a re-attach at the
  // same D-Bus object path gets no corrective Status read — AttachMediaPlayerAsync
  // returns at its dedup before the re-read — so that source parks in Ready, which is
  // AUD-12's own symptom returning on the reconnect path.
  //
  // That hole is C-174, it is filed as queue row AUD-14, and it closes there. The hole
  // on the other side had no row and no owner. A known hole with a scheduled fix beat an
  // unknown one with neither — which is the whole of the reasoning, and it is the
  // owner's call, made 2026-09-08 on AUD-12's PR after its pre-merge review surfaced the
  // choice. AUD-12's plan never considered the field's lifetime at all.
  private volatile bool _avrcpReportsPlaying;

  private CancellationTokenSource? _captureRetryCts;
  private int _recoveryInProgress;

  // Resolved album art keyed by the AVRCP-derived track key (title|artist).
  // BT clears AlbumArtUrl on every AVRCP metadata event and relies solely on a
  // fresh SongRec identification to re-populate it — but SongRec is skipped for
  // the first seconds of a track, for repeats (duplicate suppression), and for
  // plain metadata refreshes, leaving the display with no art. Caching the
  // resolved art lets OnMetadataChanged restore it instantly for a known track.
  private readonly object _artCacheLock = new();
  //
  // Each entry remembers WHERE the art came from, because AUD-1's per-field rule treats
  // the two differently: art the Bluetooth service supplied is source metadata and an
  // identification may never replace it; art an earlier identification supplied is not, so a
  // later identification may refresh it (otherwise one misidentification would pin the wrong
  // art to that AVRCP title|artist key for the life of the process). ⚠ On the appliance every
  // entry is identification art: LinuxBluetoothService supplies no art (AUD-17), so FromSource is
  // only ever true on Windows or under the mock service.
  private readonly Dictionary<string, ResolvedArt> _resolvedArtByTrack = new(StringComparer.OrdinalIgnoreCase);
  private readonly Queue<string> _resolvedArtOrder = new();
  private const int MaxResolvedArtEntries = 64;

  private readonly record struct ResolvedArt(string Url, bool FromSource);

  // True while the AlbumArtUrl in MetadataInternal was supplied by the Bluetooth service
  // (directly, or restored from a source-supplied cache entry). Cleared whenever that art is
  // removed or replaced by fingerprint art. Read by OnTrackIdentified to decide whether present
  // art is source metadata (keep) or an earlier identification's (may be refreshed). Always
  // false on the appliance, for the reason given above (AUD-17).
  private volatile bool _currentArtIsFromSource;

  // Monotonic counter bumped whenever the current track changes. Async art
  // resolution captures the generation at kickoff and only writes to the live
  // metadata bag if the track hasn't changed since — otherwise the previous
  // song's art would leak onto the new track. The art is still cached for reuse.
  private int _trackGeneration;
  private string? _currentTrackKey;

  // AUD-33: when (UTC ticks, 0 = unknown) the current AVRCP track key took effect. Written in
  // OnMetadataChanged, read on the identification thread.
  private long _trackStartedAtTicks;

  // The title this source shows before it has any track metadata, and the device name it
  // falls back to when the connected device reports none. Both are OUR placeholders, not
  // something the phone said, so the AUD-1 per-field merge treats a title equal to either
  // as missing (see OnTrackIdentified).
  private const string DefaultTitle = "Bluetooth";
  private const string DefaultDeviceName = "Bluetooth Device";

  /// <summary>
  /// When true, the fingerprinting pipeline wants to identify the current track. Set on connect and
  /// capture recovery; recomputed on every AVRCP metadata event — true exactly when the track lacks a
  /// title, an artist or album art (on the appliance AVRCP never supplies art, AUD-17, so a track whose
  /// art has not yet been resolved is always "missing"); cleared on disconnect and by the first
  /// identification applied to the track. How often an identification is attempted is the call policy's
  /// decision, not this flag's.
  /// </summary>
  public bool NeedsFingerprintingLookup { get; private set; }

  /// <summary>
  /// For the fingerprint call policy (via <c>SoundFlowAudioTap.CurrentTrackStartedUtc</c>): when the current
  /// AVRCP track key took effect or Bluetooth last became the active source, whichever is later — the same
  /// boundary <see cref="OnTrackIdentified"/> drops stale results against (AUD-33, AUD-34). Null before
  /// either has happened.
  /// </summary>
  internal DateTime? FingerprintTrackBoundaryUtc => LatestTrackBoundaryUtc(Volatile.Read(ref _trackStartedAtTicks));

  public BluetoothAudioSource(
    ILogger<BluetoothAudioSource> logger,
    IAudioDeviceManager deviceManager,
    IBluetoothService bluetoothService,
    IOptionsMonitor<BluetoothOptions> options,
    BackgroundIdentificationService? identificationService = null,
    IMetricsCollector? metricsCollector = null,
    SoundFlowPlaybackService? playbackService = null,
    IServiceScopeFactory? serviceScopeFactory = null,
    IAlbumArtCacheService? albumArtCache = null,
    IOptionsMonitor<FingerprintingOptions>? fingerprintingOptions = null,
    Func<IAudioSource?>? getActiveSource = null,
    TimeProvider? timeProvider = null)
    : base(logger, deviceManager, identificationService, metricsCollector, getActiveSource: getActiveSource)
  {
    _timeProvider = timeProvider ?? TimeProvider.System;
    _bluetoothService = bluetoothService;
    _identificationService = identificationService;
    _serviceScopeFactory = serviceScopeFactory;
    _albumArtCache = albumArtCache;
    _options = options;
    // fingerprintingOptions is not read: it carried the UseShazamForAllSources gate, which the fingerprint
    // call policy retired (see OnMetadataChanged). Kept so the factory and existing callers construct unchanged.
    _playbackService = playbackService;
    SetDefaultMetadata(DefaultTitle, "Bluetooth", DefaultDeviceName);

    _bluetoothService.MetadataChanged += OnMetadataChanged;
    _bluetoothService.PlaybackStatusChanged += OnPlaybackStatusChanged;
    _bluetoothService.PositionChanged += OnPositionChanged;
    _bluetoothService.DeviceConnected += OnDeviceConnected;
    _bluetoothService.DeviceDisconnected += OnDeviceDisconnected;
    _bluetoothService.CaptureStreamRecovered += OnCaptureStreamRecovered;
    _bluetoothService.CaptureStreamStalled += OnCaptureStreamStalled;
    _bluetoothService.CaptureNodeAvailable += OnCaptureNodeAvailable;

    if (_playbackService != null)
    {
      _playbackService.GeneratorStalled += OnGeneratorStalled;
    }

    _silentPlaybackTimer = _timeProvider.CreateTimer(
      _ => _ = CheckForSilentPlaybackAsync(), null, SilentPlaybackTick, SilentPlaybackTick);

    if (_identificationService != null)
    {
      _identificationService.TrackIdentified += OnTrackIdentified;
    }
  }

  public override string Name => "Bluetooth Audio";
  public override AudioSourceType Type => AudioSourceType.Bluetooth;

  public override bool SupportsNext => _hasMediaPlayer;
  public override bool SupportsPrevious => _hasMediaPlayer;
  public override bool SupportsShuffle => false;
  public override bool SupportsRepeat => false;

  /// <summary>Bluetooth is a live stream; not seekable.</summary>
  public override bool IsSeekable => false;

  public override TimeSpan? Duration => _btDuration;
  /// <summary>
  /// The playback position: the last AVRCP position, advanced by the time since it arrived while the
  /// source is Playing and capped at the track duration when that is known (AUD-29).
  /// </summary>
  public override TimeSpan Position
  {
    get
    {
      lock (_positionLock)
      {
        return State == AudioSourceState.Playing ? ExtrapolatedPosition() : _btPosition;
      }
    }
  }

  // Caller holds _positionLock.
  private TimeSpan ExtrapolatedPosition()
  {
    if (_positionAnchorTimestamp == 0)
    {
      return _btPosition;
    }

    var position = _btPosition + _timeProvider.GetElapsedTime(_positionAnchorTimestamp);
    return _btDuration is { } duration && duration > TimeSpan.Zero && position > duration ? duration : position;
  }

  private void SetPositionAnchor(TimeSpan position)
  {
    lock (_positionLock)
    {
      _btPosition = position;
      _positionAnchorTimestamp = _timeProvider.GetTimestamp();
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// AUD-29: re-anchors the position on every transition. Leaving Playing freezes it where the
  /// extrapolation had reached; entering Playing starts the clock from the frozen value.
  /// </remarks>
  protected override void OnStateChanged(AudioSourceState previousState, AudioSourceState newState)
  {
    lock (_positionLock)
    {
      if (previousState == AudioSourceState.Playing)
      {
        _btPosition = ExtrapolatedPosition();
      }
      _positionAnchorTimestamp = _timeProvider.GetTimestamp();
    }

    base.OnStateChanged(previousState, newState);
  }

  public override async Task InitializeAsync(CancellationToken cancellationToken = default)
  {
    ThrowIfDisposed();

    // Start Bluetooth adapter with configured device name (not the source Name)
    var deviceName = _options.CurrentValue.DeviceName;
    Logger.LogInformation("Starting Bluetooth adapter as '{DeviceName}'", deviceName);
    await _bluetoothService.StartAsync(deviceName, cancellationToken);

    // When the platform manages audio routing directly (e.g., Windows AudioPlaybackConnection),
    // no SoundFlow capture device is needed — audio goes to system speakers.
    // Metadata still flows via SMTC events on Windows.
    if (_bluetoothService.IsAudioManagedByPlatform)
    {
      Logger.LogInformation("BluetoothAudioSource: platform manages audio routing, skipping capture device");
      var connected = _bluetoothService.ConnectedDevice;
      var connectedName = connected?.Name ?? DefaultDeviceName;
      MetadataInternal[StandardMetadataKeys.Title] = connectedName;
      MetadataInternal["Device"] = connectedName;
      if (!string.IsNullOrWhiteSpace(connected?.Address))
      {
        MetadataInternal["DeviceAddress"] = connected!.Address;
      }
      NeedsFingerprintingLookup = true;
      State = AudioSourceState.Ready;
      return;
    }

    // Obtain platform audio capture device (may be AudioCaptureDevice or BufferedSoundGenerator)
    var capture = await AcquireCaptureIfNodeExistsAsync(cancellationToken);
    if (capture is AudioCaptureDevice audioCapture)
    {
      _captureDevice = audioCapture;
      SetConnectedDeviceMetadata();
      NeedsFingerprintingLookup = true;
      State = AudioSourceState.Ready;
    }
    else if (capture is SoundComponent soundComponent)
    {
      // PipeWire native / WASAPI loopback capture returns a BufferedSoundGenerator<float>
      SoundComponent = soundComponent;
      SetConnectedDeviceMetadata();
      NeedsFingerprintingLookup = true;
      State = AudioSourceState.Ready;
      Logger.LogInformation("BluetoothAudioSource: capture generator acquired via SoundFlow pipeline");
    }
    else
    {
      // No device connected yet — go to Ready state and wait for OnDeviceConnected
      // to acquire the capture device. This is the normal flow when the user activates
      // the Bluetooth source before pairing their phone.
      Logger.LogInformation("BluetoothAudioSource: waiting for Bluetooth device connection");
      State = AudioSourceState.Ready;
    }

    // Fix race: PlaybackStatusChanged may fire during StartAsync() (D-Bus sends
    // current status immediately) before State is set to Ready. The event handler
    // records the status but skips its own transition because State wasn't Ready
    // yet.
    //
    // ⚠ AUD-12: this catch-up was correct and was the ONLY one. The deferred-capture
    // path lands in the identical Ready state by a different route and had no way
    // back out, so both now call the one helper. Do not re-inline this.
    TryPromoteToPlayingFromLastAvrcpStatus();
  }

  /// <inheritdoc/>
  /// <remarks>
  /// Separate from <see cref="StopCoreAsync"/> because stall recovery calls that directly, and a
  /// recovery is not anyone asking for silence. See <see cref="_stopRequested"/>.
  /// </remarks>
  public override async Task StopAsync(CancellationToken cancellationToken = default)
  {
    _stopRequested = true;
    await base.StopAsync(cancellationToken);
  }

  /// <inheritdoc/>
  /// <remarks>
  /// Owner's ruling, 2026-11-06: picking another source pauses the phone. Otherwise it plays on with
  /// nobody hearing it. Only a phone we know to be playing is asked, and a pause the console already
  /// asked for is the owner's, so that this records only a pause of ours. PauseCoreAsync is not reused:
  /// it throws when the phone cannot be reached, and nothing here may stop the switch.
  /// </remarks>
  internal override async Task PrepareForSwitchAwayAsync()
  {
    if (!_avrcpReportsPlaying || _pausedByConsole)
    {
      return;
    }

    try
    {
      var paused = await _bluetoothService.PauseMediaAsync().WaitAsync(PhoneCommandTimeout, _timeProvider);

      // A disconnect during that await already ended the session this pause belonged to.
      _pausedBySwitch = paused && _bluetoothService.ConnectedDevice != null;
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "BluetoothAudioSource: could not pause the phone for a source switch; switching anyway");
    }
  }

  /// <summary>
  /// Resumes the phone if a switch away paused it. Only then, so picking Bluetooth never starts a phone
  /// its owner stopped. Not while inactive: stall recovery runs PlayCoreAsync too, and that is not
  /// the owner coming back.
  /// </summary>
  private async Task ResumePauseOfOursAsync()
  {
    if (!_pausedBySwitch || !IsActiveSource)
    {
      return;
    }

    _pausedBySwitch = false;
    try
    {
      if (!await _bluetoothService.PlayMediaAsync().WaitAsync(PhoneCommandTimeout, _timeProvider))
      {
        Logger.LogInformation("BluetoothAudioSource: could not resume the phone after a source switch");
      }
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "BluetoothAudioSource: could not resume the phone after a source switch");
    }
  }

  protected override async Task PlayCoreAsync(CancellationToken cancellationToken)
  {
    _stopRequested = false;
    await ResumePauseOfOursAsync();

    // Platform manages audio routing — nothing to start locally
    if (_bluetoothService.IsAudioManagedByPlatform)
    {
      Logger.LogDebug("BluetoothAudioSource: PlayCore — platform manages audio, no capture device to start");
      return;
    }

    if (_captureDevice == null && SoundComponent == null)
    {
      await InitializeAsync(cancellationToken);
    }

    if (_captureDevice != null || SoundComponent != null)
    {
      // Capture device available — route through mixer
      await RouteCaptureThroughMixerAsync();
    }
    else if (_bluetoothService.ConnectedDevice == null)
    {
      // No phone, so there is nothing to retry: every attempt would only log a Warning into
      // journald, 12 times, 10 s apart. Measured on the box 2026-11-06 with Bluetooth restored as
      // the persisted source. OnDeviceConnected acquires when a phone does connect.
      Logger.LogInformation("BluetoothAudioSource: PlayCoreAsync — no device connected, waiting for one");
    }
    else
    {
      // No capture device yet — phone may not be streaming, or PipeWire node isn't ready.
      // Start a background retry loop that periodically attempts to acquire capture.
      Logger.LogInformation(
        "BluetoothAudioSource: PlayCoreAsync — no capture device yet, starting background retry");
      StartCaptureRetryLoop();
    }
  }

  // AUD-40 — the console's Pause and Play are requests TO THE PHONE, the way a car stereo's are.
  //
  // Before AUD-40 these overrides called _captureDevice?.Stop()/Start(), and on Linux
  // _captureDevice is always null (the capture arrives as a BufferedSoundGenerator in
  // SoundComponent), so the base class set State = Paused while the music kept playing —
  // measured by the owner at the cabinet 2026-09-28: "pausing from the console doesn't pause
  // the music in BT mode". Pausing our mixer component instead would silence the room while
  // the phone kept playing and the song ran on unheard, so the phone is asked.
  //
  // ⚠ If the phone cannot be reached (no AVRCP controller, D-Bus error) PauseCoreAsync THROWS,
  // so the base class never assigns Paused: a control that reports success and does nothing is
  // the defect this row exists to remove, and a thrown pause surfaces through the API instead.
  //
  // _pausedByConsole exists because a phone-side pause tears the A2DP transport down (AUD-10)
  // and the phone may then report Stopped rather than Paused. Without the flag that Stopped would
  // demote this source out of Paused, and the console's Play would go to PlayAsync — which does
  // not ask the phone to play — instead of ResumeAsync, which does.
  private volatile bool _pausedByConsole;

  // True from a stop until the next play or the end of the device session. Stop on the console
  // leaves this source active and the phone connected, so without this a pause and resume on the
  // phone would bring the audio back: OnCaptureNodeAvailable would see an active source with no
  // capture, which is exactly what it binds.
  private volatile bool _stopRequested;

  // True from a pause this source sent for a switch away until the phone next plays, the source
  // resumes it, or the device session ends. Not the same fact as _pausedByConsole, which the owner
  // asked for and which a return to Bluetooth must not undo.
  private volatile bool _pausedBySwitch;

  // Both commands hold up AudioManager's switch, so a phone that does not answer gets this long.
  private static readonly TimeSpan PhoneCommandTimeout = TimeSpan.FromSeconds(2);

  // The silent-playback line. Longer than a node takes to appear; rate limited because journald
  // volume matters on this box, and a Warning because LOG-2 holds everything below it here.
  private static readonly TimeSpan SilentPlaybackTick = TimeSpan.FromSeconds(15);
  private static readonly TimeSpan SilentPlaybackThreshold = TimeSpan.FromSeconds(30);
  private static readonly TimeSpan SilentPlaybackReportEvery = TimeSpan.FromMinutes(5);
  private readonly ITimer _silentPlaybackTimer;
  private DateTimeOffset? _silentSince;
  private DateTimeOffset? _silentReportedAt;

  protected override async Task PauseCoreAsync(CancellationToken cancellationToken)
  {
    _captureDevice?.Stop();
    if (!await _bluetoothService.PauseMediaAsync(cancellationToken))
    {
      _captureDevice?.Start();
      throw new InvalidOperationException(
        "The phone could not be asked to pause (no AVRCP media player attached). " +
        "Pause on the phone instead.");
    }
    _pausedByConsole = true;
  }

  protected override async Task ResumeCoreAsync(CancellationToken cancellationToken)
  {
    _captureDevice?.Start();
    _pausedByConsole = false;
    if (!await _bluetoothService.PlayMediaAsync(cancellationToken))
    {
      Logger.LogWarning("BluetoothAudioSource: resume could not reach the phone over AVRCP; " +
        "state follows the phone when it next reports Playing");
    }
  }

  protected override async Task StopCoreAsync(CancellationToken cancellationToken)
  {
    StopCaptureRetryLoop();

    if (_captureDevice != null)
    {
      _captureDevice.OnAudioProcessed -= OnCaptureAudioProcessed;
      _captureDevice.Stop();
      _captureDevice = null;
    }

    if (_playbackId != null && _playbackService != null)
    {
      // Stop loopback capture first, then remove from mixer
      if (_bluetoothService is IBluetoothLoopbackCapture loopback)
      {
        loopback.StopLoopbackCapture();
      }

      // This disposes the generator — clear our references so PlayCoreAsync re-acquires
      await _playbackService.StopAsync(_playbackId, cancellationToken);
      _playbackId = null;
      Logger.LogInformation("BluetoothAudioSource: capture stopped and generator removed from mixer");
    }

    // Clear capture state — the generator was disposed by StopAsync above.
    // Stop the capture subprocess so the cached generator is cleared too.
    // PlayCoreAsync will re-acquire a fresh capture from LinuxBluetoothService on next play.
    _captureGenerator = null;
    SoundComponent = null;
    _bluetoothService.StopAudioCapture();

    // Do NOT call _bluetoothService.StopAsync() here — that powers off the BT adapter.
    // The adapter should stay powered so phone can reconnect when BT source is re-activated.
    // StopAsync is only called in DisposeAsyncCore when the source is fully disposed.
  }

  public override async Task NextAsync(CancellationToken cancellationToken = default)
  {
    ClearAudioBuffer();
    await _bluetoothService.NextTrackAsync(cancellationToken);
  }

  public override async Task PreviousAsync(CancellationToken cancellationToken = default)
  {
    ClearAudioBuffer();
    await _bluetoothService.PreviousTrackAsync(cancellationToken);
  }

  /// <summary>
  /// Says when this source is active and the phone reports Playing, but no capture has been running
  /// for a while. Seen once on the box, 2026-11-06: AVRCP titles arrived with the transport idle and
  /// no node, and nothing above the LOG-2 hold said so. Only the transport can tell a phone that never
  /// started streaming from a stream this console lost, so that is what the line carries.
  /// </summary>
  private async Task CheckForSilentPlaybackAsync()
  {
    try
    {
      // Inactive is a pipeline that reports nothing, as on Windows, not one that is broken. A stop the
      // owner asked for leaves the phone playing, and that silence is not a fault.
      var pipeline = _bluetoothService.PipelineStatus;
      if (!IsActiveSource || !_avrcpReportsPlaying || _stopRequested
          || _bluetoothService.ConnectedDevice == null
          || pipeline is BluetoothPipelineStatus.Healthy or BluetoothPipelineStatus.Inactive
          || _bluetoothService.IsAudioManagedByPlatform)
      {
        _silentSince = null;
        return;
      }

      var now = _timeProvider.GetUtcNow();
      _silentSince ??= now;
      var silentFor = now - _silentSince.Value;
      if (silentFor < SilentPlaybackThreshold
          || now - _silentReportedAt < SilentPlaybackReportEvery)
      {
        return;
      }

      _silentReportedAt = now;
      var transport = await _bluetoothService.GetMediaTransportStateAsync();
      Logger.LogWarning(
        "BluetoothAudioSource: the phone reports Playing but no audio is arriving, for {Seconds:F0} s: " +
        "transport {Transport}, pipeline {Pipeline}",
        silentFor.TotalSeconds, transport ?? "unknown", pipeline);
    }
    catch (Exception ex)
    {
      Logger.LogDebug(ex, "BluetoothAudioSource: silent-playback check failed");
    }
  }

  protected override async ValueTask DisposeAsyncCore()
  {
    _silentPlaybackTimer.Dispose();
    StopCaptureRetryLoop();

    if (_captureDevice != null)
    {
      _captureDevice.OnAudioProcessed -= OnCaptureAudioProcessed;
      _captureDevice.Dispose();
      _captureDevice = null;
    }

    if (_playbackId != null && _playbackService != null)
    {
      if (_bluetoothService is IBluetoothLoopbackCapture loopback)
      {
        loopback.StopLoopbackCapture();
      }
      await _playbackService.StopAsync(_playbackId);
      _playbackId = null;
    }

    _captureGenerator = null;

    _bluetoothService.MetadataChanged -= OnMetadataChanged;
    _bluetoothService.PlaybackStatusChanged -= OnPlaybackStatusChanged;
    _bluetoothService.PositionChanged -= OnPositionChanged;
    _bluetoothService.DeviceConnected -= OnDeviceConnected;
    _bluetoothService.DeviceDisconnected -= OnDeviceDisconnected;
    _bluetoothService.CaptureStreamRecovered -= OnCaptureStreamRecovered;
    _bluetoothService.CaptureStreamStalled -= OnCaptureStreamStalled;
    _bluetoothService.CaptureNodeAvailable -= OnCaptureNodeAvailable;

    if (_playbackService != null)
    {
      _playbackService.GeneratorStalled -= OnGeneratorStalled;
    }

    if (_identificationService != null)
    {
      _identificationService.TrackIdentified -= OnTrackIdentified;
    }

    await _bluetoothService.StopAsync();
    await _bluetoothService.DisposeAsync();

    _routeLock.Dispose();
    await base.DisposeAsyncCore();
  }

  private void ClearAudioBuffer()
  {
    if (_captureGenerator != null)
    {
      _captureGenerator.ClearBuffer();
      Logger.LogDebug("BluetoothAudioSource: cleared audio buffer on song change");
    }
    else if (SoundComponent is BufferedSoundGenerator<float> generator)
    {
      generator.ClearBuffer();
      Logger.LogDebug("BluetoothAudioSource: cleared PipeWire audio buffer on song change");
    }
  }

  private void SetConnectedDeviceMetadata()
  {
    var connected = _bluetoothService.ConnectedDevice;
    var connectedName = connected?.Name ?? DefaultDeviceName;

    // A placeholder for when no title is showing. A takeover's first acquisition lands here with the
    // phone's track already shown, and the phone sends Track only when it changes.
    var shownTitle = MetadataInternal.GetValueOrDefault(StandardMetadataKeys.Title) as string;
    if (string.IsNullOrEmpty(shownTitle) || shownTitle == DefaultTitle)
    {
      MetadataInternal[StandardMetadataKeys.Title] = connectedName;
    }
    MetadataInternal["Device"] = connectedName;
    if (!string.IsNullOrWhiteSpace(connected?.Address))
    {
      MetadataInternal["DeviceAddress"] = connected!.Address;
    }
  }

  private void OnDeviceConnected(object? sender, BluetoothDeviceConnectedEventArgs e)
  {
    Logger.LogDebug("BluetoothAudioSource: device connected event for {DeviceName}", e.Device.Name);
    MetadataInternal[StandardMetadataKeys.Title] = e.Device.Name;
    MetadataInternal["Device"] = e.Device.Name;
    MetadataInternal["DeviceAddress"] = e.Device.Address;
    NeedsFingerprintingLookup = true;

    // A connect is a new session, even if its disconnect was never reported.
    _pausedBySwitch = false;

    // Attempt to acquire audio capture device now that a device is connected
    _ = TryAcquireAudioCaptureAsync();
  }

  private void OnCaptureStreamRecovered(object? sender, EventArgs e)
  {
    Logger.LogInformation("BluetoothAudioSource: capture stream recovered by pipeline monitor");
    // Re-enable fingerprinting lookup — OnDeviceDisconnected cleared it, and a recovered
    // capture means we have a fresh post-disconnect session that needs SongRec to run for
    // album-art enrichment. Without this, no track on the recovered session gets identified
    // until the service restarts.
    NeedsFingerprintingLookup = true;
    _ = TryAcquireAudioCaptureAsync(nodeSeen: true);
  }

  /// <summary>
  /// H1: binds a node that appears when this source is active and holds no capture. A phone connected
  /// idle often has no node until it plays, so without this the node of a phone played later was bound
  /// by nothing and the phone dropped it after about 4 s (AUD-10). The 30 s pipeline monitor is too slow
  /// for that. ⚠ Not always: on 2026-11-06 a node appeared about 1 s after a connect with AVRCP Paused.
  /// </summary>
  /// <remarks>
  /// <see cref="TryAcquireAudioCaptureAsync"/> decides the two cases that are not this one. A capture
  /// parked by a pause: this source still holds that generator, so it returns, and
  /// LinuxBluetoothService re-binds it (AUD-10). An inactive source: it returns, and
  /// BluetoothAutoSwitchService binds the node, if it is switching to this source.
  /// </remarks>
  private void OnCaptureNodeAvailable(object? sender, CaptureNodeAvailableEventArgs e)
  {
    if (_stopRequested)
    {
      return;
    }

    // Off the PipeWire registry thread: acquisition tears down the old capture synchronously.
    _ = Task.Run(() => TryAcquireAudioCaptureAsync(nodeSeen: true));
  }

  /// <summary>
  /// Handler for FM-BT-3 watchdog detection. Funnels into the same recovery
  /// path used for SoundFlow downstream generator stalls so the existing
  /// <c>_recoveryInProgress</c> interlock dedups both stall sources.
  /// </summary>
  private void OnCaptureStreamStalled(object? sender, CaptureStreamStalledEventArgs e)
  {
    Logger.LogWarning(
      "BluetoothAudioSource: capture stream stall detected via watchdog ({Address}, elapsed={Elapsed}ms, consecutive={N}); triggering recovery",
      e.DeviceAddress, e.ElapsedMsSinceLastCallback, e.ConsecutiveStalledChecks);
    // OnGeneratorStalled accepts either _playbackId or Id — use Id so recovery
    // fires even if _playbackId hasn't been set yet (capture acquired but not
    // yet routed through the mixer).
    OnGeneratorStalled(Id);
  }

  private void OnGeneratorStalled(string sourceId)
  {
    if (sourceId != _playbackId && sourceId != Id)
    {
      return;
    }
    if (Interlocked.CompareExchange(ref _recoveryInProgress, 1, 0) != 0)
    {
      Logger.LogDebug("BluetoothAudioSource: stall recovery already in progress, skipping");
      return;
    }

    Logger.LogWarning(
      "🔴 BluetoothAudioSource: generator stalled — recreating capture pipeline (PlaybackId={PlaybackId})",
      _playbackId);

    _ = Task.Run(async () =>
    {
      try
      {
        // Use full StopCoreAsync to clean up all state (capture device, PipeWire stream,
        // generator, event subscriptions) — partial cleanup would leave stale references
        // that prevent TryAcquireAudioCaptureAsync from re-acquiring.
        await StopCoreAsync(CancellationToken.None);
        await PlayCoreAsync(CancellationToken.None);
        Logger.LogInformation("🟢 BluetoothAudioSource: capture pipeline recreated after stall");
      }
      catch (Exception ex)
      {
        Logger.LogError(ex, "Failed to recreate BT capture pipeline after stall");
      }
      finally
      {
        Interlocked.Exchange(ref _recoveryInProgress, 0);
      }
    });
  }

  /// <summary>
  /// Applies the source state after capture is acquired by the deferred
  /// (post-activation) retry path.
  /// <para>
  /// A source activated before the phone's A2DP stream existed is already
  /// <see cref="AudioSourceState.Playing"/> and must stay that way:
  /// <c>SoundFlowAudioTap.IsActive</c> and source teardown both treat
  /// <c>Playing</c> as "actually producing audio", so demoting to
  /// <c>Ready</c> here silently kills fingerprinting while audio keeps
  /// flowing through the mixer. Only a source that was not already playing
  /// lands in <c>Ready</c>.
  /// </para>
  /// <para>
  /// <c>private</c>. This was <c>internal</c> for tests until <c>TEST-2</c> (ADR-030) showed
  /// the constraint that justified it did not exist: the real call sites are drivable from a
  /// unit test by raising <c>IBluetoothService.DeviceConnected</c> with a mocked capture
  /// object, because <c>SoundComponent</c> and <c>AudioCaptureDevice</c> are abstract types
  /// whose constructors store the engine without dereferencing it. Only the engine is native.
  /// The dispatch that reaches this method is covered by
  /// <c>BluetoothAudioSourceTests.DeviceConnectedEvent_*</c>; do not re-widen this to reach it.
  /// </para>
  /// <para>
  /// ⚠ AUD-12: preserving <c>Playing</c> is only half the invariant this method's
  /// first paragraph states. A source that arrives here in any other state lands in
  /// <c>Ready</c>, which is terminal — see
  /// <see cref="TryPromoteToPlayingFromLastAvrcpStatus"/>. So it also RE-DERIVES
  /// <c>Playing</c> when the phone's last AVRCP report says the phone is playing.
  /// Measured stall: <c>Stopped -&gt; Ready</c> at 10:18:19 on 2026-09-06, then
  /// nothing, for ten-plus minutes, while the graph was audible and fully connected.
  /// </para>
  /// </summary>
  private void ApplyDeferredCaptureState()
  {
    if (State == AudioSourceState.Playing)
    {
      return;
    }

    State = AudioSourceState.Ready;
    TryPromoteToPlayingFromLastAvrcpStatus();
  }

  /// <summary>
  /// Promotes a source sitting in <see cref="AudioSourceState.Ready"/> to
  /// <see cref="AudioSourceState.Playing"/> when the phone's last reported AVRCP
  /// transport status was <c>Playing</c>.
  /// </summary>
  /// <remarks>
  /// ⚠ WITHOUT THIS, Ready IS EFFECTIVELY TERMINAL FOR A PLAYING PHONE, and that is
  /// AUD-12. Measured on the box 2026-09-06: the source reached Ready at 10:18:19 and
  /// never left it, while the mixer stayed audible for ten-plus minutes.
  ///
  /// ⚠ "Effectively", and the precision matters — an earlier draft of this remark said
  /// Ready's ONLY exit is an AVRCP edge, and that is simply false. AudioSourceBase
  /// leaves Ready from PlayAsync (which promotes to Playing unless PlayCoreAsync left it Stopped/Error/Disposed —
  /// PromoteToPlayingUnlessTerminatedSince, TTS-5), StopAsync and
  /// DisposeAsync. (It also writes Initializing in InitializeAsync, which does not
  /// reach THIS type — BluetoothAudioSource overrides InitializeAsync without calling
  /// base — but the sentence is scoped to AudioSourceBase, so name it rather than
  /// leave the enumeration looking complete.) What is true is narrower: no exit fires
  /// ON ITS OWN. Every one of those needs a user or a caller to act, so an untouched
  /// source stays put.
  ///
  /// ⚠ The AVRCP half of that is narrower still, and the reason usually given for it is
  /// also wrong. BlueZ raising PropertiesChanged only on CHANGE
  /// (LinuxBluetoothService.OnPlayerPropertiesChanged) is not the whole story, because
  /// AttachMediaPlayerAsync explicitly RE-READS Status on attach and pushes it through
  /// UpdatePlaybackStatus, which raises PlaybackStatusChanged unconditionally. So a
  /// FRESH attach does deliver a corrective edge. The silence AUD-12 measured belongs to
  /// a RE-attach at the same object path, which returns at AttachMediaPlayerAsync's
  /// dedup before that re-read — i.e. it is C-174 / queue row AUD-14, not BlueZ's
  /// change-only semantics. Conclusion unchanged; the reason is not, and in this repo
  /// the reason is the claim (CLAUDE.md § Pre-Merge Review).
  ///
  /// ⚠ It reads _avrcpReportsPlaying and NOT MetadataInternal["PlaybackStatus"],
  /// even though both are written by the same handler. See that field's remarks
  /// and plan AUD-12 C-169 / C-175 — including what that field does NOT guarantee.
  ///
  /// ⚠ A source that has never seen an AVRCP Playing — including a freshly
  /// constructed one — is NOT promoted. That is deliberate and is pinned by
  /// BluetoothAudioSourceTests.DeviceConnectedEvent_TakesTheMatchingBranch_AndLandsReady
  /// and _WhenPlatformManaged_LandsReadyWithoutAcquiring, both of which drive a
  /// Created source to Ready through the real DeviceConnected dispatch (AUD-12 C-177).
  ///
  /// ⚠ void, not bool. It returned "true if it promoted" until AUD-12's pre-merge
  /// review pointed out that both call sites discard it, so the doc was advertising an
  /// affordance nothing consumed.
  /// </remarks>
  /// <param name="via">
  /// Supplied by the compiler. Names which of the two recovery routes promoted — see the
  /// log line below for why that is worth a parameter.
  /// </param>
  private void TryPromoteToPlayingFromLastAvrcpStatus(
    [System.Runtime.CompilerServices.CallerMemberName] string? via = null)
  {
    // Not while another source is active, for the reason on the Playing arm of
    // OnPlaybackStatusChanged: the switch does not start a source that already reads Playing.
    if (State != AudioSourceState.Ready || !_avrcpReportsPlaying || !IsActiveSource)
    {
      return;
    }

    // ⚠ The ROUTE is logged, not just the state, because this line is box-triage
    // evidence and AUD-12 was found by reading exactly this log. Both callers reach
    // here with State == Ready, so the state alone cannot tell a deferred capture
    // landing (ApplyDeferredCaptureState — the AUD-12 stall) from InitializeAsync's
    // long-standing startup catch-up. The plan's §5 step 5 greps for "promoting to
    // Playing" and then has to say WHICH path fired; this is that answer.
    Logger.LogInformation(
      "BluetoothAudioSource: phone reports Playing but the source is Ready — promoting to Playing (via {Route})",
      via);
    State = AudioSourceState.Playing;
  }

  /// <param name="nodeSeen">The caller knows a node exists, so one failed read must not lose it: it
  /// gets the service's whole search, which is safe here because no lock of AudioManager's is held.</param>
  private async Task TryAcquireAudioCaptureAsync(bool nodeSeen = false)
  {
    try
    {
      // Platform manages audio directly — no capture device needed
      if (_bluetoothService.IsAudioManagedByPlatform)
      {
        ApplyDeferredCaptureState();
        Logger.LogDebug(
          "BluetoothAudioSource: platform manages audio, no capture device needed (state={State})",
          State);
        return;
      }

      // M7: while another source is active, this path acquires nothing. Capture reaches the mixer
      // when this source is started: by the auto-switch, or by the owner selecting it.
      if (!IsActiveSource)
      {
        Logger.LogDebug("BluetoothAudioSource: not the active source, leaving capture to the switch");
        return;
      }

      if (_captureDevice != null || SoundComponent != null)
      {
        Logger.LogDebug("BluetoothAudioSource: capture device already acquired, skipping");
        return;
      }

      var capture = nodeSeen
        ? await _bluetoothService.GetAudioCaptureDeviceAsync()
        : await AcquireCaptureIfNodeExistsAsync(CancellationToken.None);

      // That search can run for 20 s, and the owner can have pressed Stop or picked a source in it.
      if (nodeSeen && capture != null && (_stopRequested || !IsActiveSource))
      {
        Logger.LogDebug("BluetoothAudioSource: no longer wanted, releasing the capture just bound");
        _bluetoothService.StopAudioCapture();
        return;
      }

      if (capture is AudioCaptureDevice audioCapture)
      {
        _captureDevice = audioCapture;
        ApplyDeferredCaptureState();
        Logger.LogInformation("BluetoothAudioSource: audio capture device acquired after device connected");

        // Route whether the source was already Playing (activated before the phone
        // connected) or has only just become Ready.
        await RouteCaptureThroughMixerAsync();
      }
      else if (capture is SoundComponent soundComponent)
      {
        SoundComponent = soundComponent;
        ApplyDeferredCaptureState();
        Logger.LogInformation("BluetoothAudioSource: PipeWire capture generator acquired after device connected");

        // Route whether the source was already Playing (activated before the phone
        // connected) or has only just become Ready.
        await RouteCaptureThroughMixerAsync();
      }
      else if (nodeSeen)
      {
        Logger.LogWarning("BluetoothAudioSource: no audio capture device available after retries");
      }
      else
      {
        // The ordinary answer for a phone that is connected and not playing.
        Logger.LogDebug("BluetoothAudioSource: no capture yet");
      }
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "BluetoothAudioSource: failed to acquire audio capture device on connect");
    }
  }

  /// <summary>
  /// Routes the acquired capture device/generator through the SoundFlow mixer.
  /// Called both from PlayCoreAsync and from TryAcquireAudioCaptureAsync when
  /// capture is acquired after playback already started.
  /// </summary>
  private async Task RouteCaptureThroughMixerAsync()
  {
    // M7: every route starts here, so an inactive source starts none, including stall recovery,
    // which reaches this through PlayCoreAsync. Inactive sources can still hold a capture (prewarm,
    // stall recovery), and the next PlayCoreAsync routes it. ⚠ This is a check at the start, not a
    // guarantee for the whole route: a switch-away during PlayComponentAsync is not covered.
    if (!IsActiveSource)
    {
      Logger.LogDebug("BluetoothAudioSource: not the active source, keeping capture out of the mixer");
      return;
    }

    // Serialize routing to prevent duplicate generators in the mixer.
    // Both TryAcquireAudioCaptureAsync (DeviceConnected event) and PlayCoreAsync
    // can race into this method before _playbackId is set by the first caller.
    await _routeLock.WaitAsync();
    try
    {
      if (_playbackId != null)
      {
        Logger.LogDebug("BluetoothAudioSource: capture already routed to mixer (PlaybackId={PlaybackId})", _playbackId);
        return;
      }

      if (_captureDevice != null && _playbackService != null)
      {
        // Linux capture path: bridge AudioCaptureDevice → BufferedSoundGenerator → mixer
        var engine = _playbackService.GetUnderlyingEngine();
        var format = _playbackService.GetAudioFormat();

        if (engine == null)
        {
          Logger.LogError("BluetoothAudioSource: SoundFlow engine not available — cannot create capture bridge");
          _captureDevice.Start();
          return;
        }

        _captureGenerator = new BufferedSoundGenerator<float>(engine, format, Logger, metricsCollector: MetricsCollector);
        Logger.LogInformation("BluetoothAudioSource: created capture bridge generator #{GeneratorId}",
          _captureGenerator.GeneratorId);

        // Pre-fill with silence to cushion against capture startup latency and
        // ongoing jitter from the audio capture device callback timing.
        _captureGenerator.PreFillSilence(0.5f);

        _captureDevice.OnAudioProcessed += OnCaptureAudioProcessed;
        _captureDevice.Start();

        // Use the audio source ID so AudioManager.SetSourceGain can find
        // this component and apply the gain offset (e.g., auto-gain +28dB).
        _playbackId = Id;
        var success = await _playbackService.PlayComponentAsync(
          _playbackId, _captureGenerator, Volume, CancellationToken.None);

        if (success)
        {
          StopCaptureRetryLoop();
          Logger.LogInformation("BluetoothAudioSource: capture bridge active — AudioCaptureDevice → mixer (PlaybackId={PlaybackId})", _playbackId);
        }
        else
        {
          Logger.LogError("BluetoothAudioSource: failed to register capture generator with mixer");
          _playbackId = null;
        }
      }
      else if (SoundComponent is BufferedSoundGenerator<float> generator && _playbackService != null)
      {
        // PipeWire/WASAPI capture path: register generator directly with mixer
        // Use the audio source ID so AudioManager.SetSourceGain can apply the gain offset.
        //
        // Nothing has read this generator yet, and a capture bound ahead of a takeover has been
        // filling it for as long as the old source took to stop. Played from the oldest sample,
        // that backlog would stay as seconds of latency, so it is dropped. The same two arms as the
        // AUD-10 re-bind: with priming off, the 0.5 s silence cushion is that mode's only margin.
        if (generator.IsPrimingEnabled)
        {
          generator.RearmPriming();
        }
        else
        {
          generator.ResetWithSilence(0.5f);
        }
        _playbackId = Id;
        var success = await _playbackService.PlayComponentAsync(
          _playbackId, generator, Volume, CancellationToken.None);

        if (success)
        {
          StopCaptureRetryLoop();
          Logger.LogInformation(
            "BluetoothAudioSource: capture generator #{GeneratorId} added to mixer (PlaybackId={PlaybackId})",
            generator.GeneratorId, _playbackId);

          // Start loopback capture on Windows (Linux pw-record is already running)
          if (_bluetoothService is IBluetoothLoopbackCapture loopback)
          {
            loopback.StartLoopbackCapture();
          }
        }
        else
        {
          Logger.LogError("BluetoothAudioSource: failed to add capture generator to SoundFlow mixer");
          _playbackId = null;
        }
      }
    }
    finally
    {
      _routeLock.Release();
    }
  }

  /// <summary>
  /// Starts a background loop that periodically attempts to acquire the BT capture device
  /// when the source is Playing but no capture is established (e.g., phone wasn't streaming
  /// when source was activated, or PipeWire node disappeared temporarily).
  /// </summary>
  private void StartCaptureRetryLoop()
  {
    StopCaptureRetryLoop();
    _captureRetryCts = new CancellationTokenSource();
    _ = RetryCaptureInBackgroundAsync(_captureRetryCts.Token);
  }

  private void StopCaptureRetryLoop()
  {
    _captureRetryCts?.Cancel();
    _captureRetryCts?.Dispose();
    _captureRetryCts = null;
  }

  private async Task RetryCaptureInBackgroundAsync(CancellationToken ct)
  {
    const int maxRetries = 12;
    const int retryDelaySeconds = 10;

    try
    {
      for (int i = 0; i < maxRetries && !ct.IsCancellationRequested; i++)
      {
        await Task.Delay(TimeSpan.FromSeconds(retryDelaySeconds), ct);

        if (_playbackId != null || State != AudioSourceState.Playing)
        {
          return;
        }

        Logger.LogDebug("BluetoothAudioSource: capture retry attempt {Attempt}/{Max}", i + 1, maxRetries);
        await TryReacquireCaptureAsync(ct);
        if (_playbackId != null)
        {
          return;
        }
      }

      if (State == AudioSourceState.Playing && _playbackId == null)
      {
        // Information: this is every phone that stays idle for two minutes after a takeover, and the
        // node event still binds it when it plays.
        Logger.LogInformation("BluetoothAudioSource: capture retry finished after {Max} attempts", maxRetries);
      }
    }
    catch (OperationCanceledException) { }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "BluetoothAudioSource: capture retry loop error");
    }
  }

  /// <summary>
  /// Acquires the capture, without searching for a node that a connected phone does not have yet.
  /// </summary>
  /// <remarks>
  /// A takeover at the connect starts this source with the phone usually idle, so "no node" is an
  /// ordinary answer here. The service's acquisition would search for one, about 20 reads of pw-cli over 20 s,
  /// and <c>AudioManager</c> holds its switch lock across this source's start, so no one could pick a
  /// source meanwhile. One probe answers it, and <see cref="OnCaptureNodeAvailable"/> binds the node
  /// when the phone plays. With no phone this falls through, because the service reports that itself.
  /// </remarks>
  private async Task<object?> AcquireCaptureIfNodeExistsAsync(CancellationToken cancellationToken)
  {
    var connected = _bluetoothService.ConnectedDevice;
    if (connected != null
        && !await _bluetoothService.IsCaptureNodeAvailableAsync(connected.Address, cancellationToken))
    {
      Logger.LogDebug("BluetoothAudioSource: {Device} has no capture node yet", connected.Name);
      return null;
    }

    return await _bluetoothService.GetAudioCaptureDeviceAsync(cancellationToken);
  }

  /// <summary>
  /// Attempts to reacquire the BT capture device and route it through the mixer.
  /// Unlike TryAcquireAudioCaptureAsync, this does not alter the source state —
  /// it's designed for use when the source is already in Playing state but lost its capture.
  /// </summary>
  private async Task TryReacquireCaptureAsync(CancellationToken ct = default)
  {
    try
    {
      if (_bluetoothService.IsAudioManagedByPlatform)
      {
        return;
      }
      if (_captureDevice != null || SoundComponent != null || _playbackId != null)
      {
        return;
      }

      var capture = await AcquireCaptureIfNodeExistsAsync(ct);
      if (capture is AudioCaptureDevice audioCapture)
      {
        _captureDevice = audioCapture;
        await RouteCaptureThroughMixerAsync();
      }
      else if (capture is SoundComponent soundComponent)
      {
        SoundComponent = soundComponent;
        await RouteCaptureThroughMixerAsync();
      }
    }
    catch (OperationCanceledException) { throw; }
    catch (Exception ex)
    {
      Logger.LogDebug(ex, "BluetoothAudioSource: capture reacquisition attempt failed");
    }
  }

  private async void OnDeviceDisconnected(object? sender, BluetoothDeviceDisconnectedEventArgs e)
  {
    try
    {
      Logger.LogDebug("BluetoothAudioSource: device disconnected event for {DeviceName}", e.Device.Name);
      StopCaptureRetryLoop();
      NeedsFingerprintingLookup = false;
      _hasMediaPlayer = false;

      // ⚠ AUD-12, by owner decision. The media player is gone one line above, so its
      // last reported transport status is no longer a statement about anything live —
      // and without this the bit outlives the session and decides the NEXT one, because
      // AudioManager caches one BluetoothAudioSource per source type for the whole
      // process. Cleared HERE, beside _hasMediaPlayer and before the first await below,
      // so it runs even if the teardown that follows throws. See the field's remarks for
      // the trade this accepts.
      //
      // ⚠ WHAT THIS PLACEMENT DOES NOT BUY, and the trade is two-sided rather than free.
      // Clearing early guarantees the clear RUNS; it does not guarantee the bit STAYS
      // clear for the rest of the teardown. This method is `async void` on a D-Bus
      // callback thread and awaits below before assigning Stopped, so a late
      // PlaybackStatusChanged(Playing) arriving in that window re-arms the bit, and
      // nothing clears it again — the Stopped assignment writes State only. A later
      // OnCaptureStreamRecovered -> ApplyDeferredCaptureState would then promote off it,
      // which is the very outcome this clear exists to prevent.
      //
      // ⛔ NOT fixed here, and the reason is that the window is C-174's to close, not
      // this row's. Those late edges are reachable only because LinuxBluetoothService
      // never nulls _mediaPlayer/_mediaPlayerPath and never disposes the player
      // properties watcher outside a fresh attach — the stale-watcher leak filed as
      // queue row AUD-14. Close AUD-14 and the window closes with it. A second clear
      // beside the Stopped assignment would also close it, but that is a live-audio-path
      // change AUD-12 could not UAT, and it would trade away the throw-robustness this
      // placement was chosen for. Recorded, deliberately, rather than half-fixed.
      _avrcpReportsPlaying = false;
      _pausedByConsole = false;
      _pausedBySwitch = false;
      _stopRequested = false;

      SetPositionAnchor(TimeSpan.Zero);
      _btDuration = null;

      // Remove capture from mixer and clear capture state so reconnect starts fresh
      if (_playbackId != null && _playbackService != null)
      {
        try
        {
          await _playbackService.StopAsync(_playbackId);
          Logger.LogDebug("BluetoothAudioSource: removed capture generator from mixer on disconnect");
        }
        catch (Exception ex)
        {
          Logger.LogDebug(ex, "BluetoothAudioSource: error removing capture from mixer on disconnect");
        }
        _playbackId = null;
      }

      if (_captureDevice != null)
      {
        _captureDevice.OnAudioProcessed -= OnCaptureAudioProcessed;
        _captureDevice.Stop();
        _captureDevice = null;
      }
      _captureGenerator = null;
      SoundComponent = null;

      if (State == AudioSourceState.Playing || State == AudioSourceState.Paused)
      {
        State = AudioSourceState.Stopped;
        SetDefaultMetadata(DefaultTitle, "Bluetooth", DefaultDeviceName);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "BluetoothAudioSource: unhandled error during device disconnect cleanup");
    }
  }

  private void OnPositionChanged(object? sender, TimeSpan position)
  {
    SetPositionAnchor(position);
  }

  private void OnMetadataChanged(object? sender, BluetoothPlaybackMetadata e)
  {
    if (e == null)
    {
      return;
    }

    // Track-change detection drives the async-art generation guard and the per-track art cache
    // below. AUD-33: it runs BEFORE the new title is written, so an identification handled on the
    // fingerprint thread in between is already judged against the new track's start.
    var newTrackKey = MakeTrackKey(e.Title, e.Artist);
    if (!string.Equals(newTrackKey, _currentTrackKey, StringComparison.Ordinal))
    {
      _currentTrackKey = newTrackKey;
      Interlocked.Increment(ref _trackGeneration);
      Volatile.Write(ref _trackStartedAtTicks, DateTime.UtcNow.Ticks);

      // Clear stale audio from the previous song so the new track is heard immediately
      // rather than draining 0.8-2.0s of buffered audio from the old song.
      //
      // ⚠ AUD-39: ONLY on a real track change. This used to run on EVERY AVRCP Track event — and
      // phones re-send the same track's metadata for many reasons (art arriving, a player refresh,
      // a status poke) — so each refresh threw away the whole playback cushion mid-song: the
      // listener lost 0.6-2 s of the song, then the stream underran until the cushion rebuilt.
      ClearAudioBuffer();
    }

    // AVRCP metadata arriving means a media player is attached — enable next/prev
    _hasMediaPlayer = true;
    SetPositionAnchor(TimeSpan.Zero);

    MetricsCollector?.Increment("bluetooth.metadata_updates");
    MetadataInternal[StandardMetadataKeys.Title] = e.Title;
    MetadataInternal[StandardMetadataKeys.Artist] = e.Artist;
    MetadataInternal[StandardMetadataKeys.Album] = e.Album;

    if (e.Duration > TimeSpan.Zero)
    {
      _btDuration = e.Duration;
      MetadataInternal[StandardMetadataKeys.Duration] = e.Duration.ToString();
    }
    else
    {
      _btDuration = null;
    }

    // Propagate album art the Bluetooth service supplied with the track, if any.
    //
    // ⚠ On Linux — the appliance — there never is any: LinuxBluetoothService reads no art
    // (BlueZ's org.bluez.MediaPlayer1 offers only an OBEX cover-art handle, and the phone does not
    // publish even that), so e.AlbumArtUrl is always null there and the else-if below never runs.
    // Bluetooth art on the appliance comes from song recognition (OnTrackIdentified). AUD-17.
    // Only the Windows media-session watcher and the mock service ever set it. Whatever URL arrives
    // goes through the album-art cache, which downloads http(s):// and returns null for anything it
    // cannot fetch; on null AlbumArtUrl stays absent and SongRec may fill it later.

    // Always clear stale art from the previous song first (PlayHistoryTracker
    // reads AlbumArtUrl from source metadata, so leftover art must not leak).
    MetadataInternal.Remove(StandardMetadataKeys.AlbumArtUrl);
    _currentArtIsFromSource = false;

    // Restore art we already resolved for this exact track so the display does
    // not blank out on AVRCP metadata refreshes, track repeats, or the window
    // before SongRec re-identifies (and while duplicate-suppression blocks it).
    if (newTrackKey != null && TryGetResolvedArt(newTrackKey, out var cachedArt))
    {
      MetadataInternal[StandardMetadataKeys.AlbumArtUrl] = cachedArt.Url;
      _currentArtIsFromSource = cachedArt.FromSource;
    }
    else if (!string.IsNullOrEmpty(e.AlbumArtUrl))
    {
      if (_albumArtCache != null && _serviceScopeFactory != null)
      {
        _ = CacheSourceSuppliedArtAsync(e.AlbumArtUrl, e.Title, e.Artist);
      }
      else
      {
        Logger.LogWarning(
          "Bluetooth service supplied album art '{Url}' but album-art cache or scope factory is null — " +
          "BT album art will not appear. Check DI registration of IAlbumArtCacheService.",
          e.AlbumArtUrl);
      }
    }

    // Call policy (owner, 2026-10-07): fingerprint only while the track lacks a title, an artist or album
    // art. Art is part of the test because on the appliance SongRec is the only source of BT cover art
    // there is: LinuxBluetoothService supplies none, because BlueZ offers no URL-shaped art and here
    // exposes no cover-art handle either (AUD-17). So a track whose art has not been resolved yet is
    // always "incomplete" and gets the identification that fetches its art; one whose art the resolved-art
    // cache restored above is complete and makes no call. When SongRec does not identify the track
    // either, the UI shows the fallback icon — accepted UX. (This replaced the UseShazamForAllSources
    // gate, which existed only to get that art and also fingerprinted tracks that needed nothing.)
    //
    // This is a GATE only. What is done with the answer is decided per field in
    // OnTrackIdentified and is not configurable: since AUD-1 an identification may only
    // fill fields AVRCP left missing.
    var hasIncompleteMetadata = string.IsNullOrEmpty(e.Title) || string.IsNullOrEmpty(e.Artist)
      || SourceMetadataPrecedence.ShouldFillAlbumArt(MetadataInternal);
    NeedsFingerprintingLookup = hasIncompleteMetadata;

    if (NeedsFingerprintingLookup)
    {
      _identificationService?.RequestImmediateIdentification();
    }
  }

  private void OnTrackIdentified(object? sender, TrackIdentifiedEventArgs e)
  {
    // TrackIdentified is broadcast to every subscriber, not just the source the
    // audio came from. Only the active source may adopt an identification —
    // fingerprinting always taps the active source's audio.
    if (!IsActiveSource)
    {
      return;
    }

    // AUD-33: capture + recognition takes ~15 s. A result whose sample began before the current
    // track key took effect describes the previous track: applying it would cache that track's art
    // under THIS track's key, and duplicate suppression can hold off the correcting identification
    // for minutes. Dropped before the lookup flag is cleared, so when that flag is set for this track
    // (title, artist or art missing) the next scheduled attempt still applies to it.
    var trackStartedTicks = Volatile.Read(ref _trackStartedAtTicks);
    // AUD-34: the boundary is also this source's last activation, so a sample captured from the
    // previous source (or before a switch away and back on the same track) is dropped too.
    if (e.WasCapturedBefore(LatestTrackBoundaryUtc(trackStartedTicks)))
    {
      Logger.LogInformation(
        "Dropped fingerprint result '{Title}' by '{Artist}': sampled before the current BT track started or BT became the active source",
        e.Track.Title, e.Track.Artist);
      // The service marked this song as recently identified before raising the event. AVRCP metadata
      // can trail the audio by a second or two, so a dropped result may name the track now playing;
      // without this its re-identification — BT's only source of art — would be suppressed for minutes.
      _identificationService?.ForgetRecentIdentification(e.Track);
      return;
    }

    // After fingerprinting identifies a track, stop re-fingerprinting
    // until new AVRCP metadata arrives (OnMetadataChanged resets the flag)
    if (NeedsFingerprintingLookup)
    {
      NeedsFingerprintingLookup = false;
      Logger.LogDebug(
        "Track identified via fingerprinting: '{Title}' by '{Artist}' — skipping further fingerprinting",
        e.Track.Title, e.Track.Artist);
    }

    // AUD-1: per-FIELD precedence, decided by the owner 2026-09-08. The source's own
    // metadata wins for every field it actually supplied; an identification fills only
    // the fields the source left missing, each decided on its own.
    //
    // This deliberately does NOT branch on UseShazamForAllSources. That flag is the gate
    // in OnMetadataChanged — whether SongRec runs at all — and letting it also decide what
    // happens to the ANSWER is the conflation AUD-1 removed. No configuration makes an
    // identification replace a title, artist or album AVRCP supplied.
    //
    // "Missing" covers "" and whitespace (the usual shape of an AVRCP field the phone did
    // not publish), "--", and the title placeholders this class writes itself when it has
    // no track metadata: its default title and the connected device's name
    // (SetConnectedDeviceMetadata / OnDeviceConnected).
    var deviceName = MetadataInternal.TryGetValue("Device", out var device) ? device as string : null;
    var filled = SourceMetadataPrecedence.FillMissingFrom(
      MetadataInternal, e.Track, DefaultTitle, DefaultDeviceName, deviceName);

    // Genre/year/track number: BluetoothPlaybackMetadata has no such fields, so AVRCP
    // never supplies them and the identification is their only writer. Written as the
    // base class did before AUD-1 overrode it (UpdateMetadataFromFingerprint below).
    if (e.Track.Genre != null)
    {
      MetadataInternal[StandardMetadataKeys.Genre] = e.Track.Genre;
    }
    if (e.Track.ReleaseYear.HasValue)
    {
      MetadataInternal[StandardMetadataKeys.Year] = e.Track.ReleaseYear.Value;
    }
    if (e.Track.TrackNumber.HasValue)
    {
      MetadataInternal[StandardMetadataKeys.TrackNumber] = e.Track.TrackNumber.Value;
    }
    MetadataInternal["IdentificationConfidence"] = e.Confidence;
    MetadataInternal["IdentifiedAt"] = e.IdentifiedAt;

    // Cover art by the same rule, but written by CacheAndSetCoverArtAsync rather than the
    // helper, because a remote URL must be downloaded into the local album-art cache
    // before the browser can fetch it. On the appliance the Bluetooth service supplies no art
    // (AUD-17), and OnMetadataChanged removes the key on every AVRCP event unless the
    // resolved-art cache restores it — so for a track not yet resolved this fills every
    // time, which is the SongRec-sourced album art the gate exists to keep.
    //
    // Art counts as SOURCE metadata only when the Bluetooth service supplied it
    // (_currentArtIsFromSource — never on the appliance, only on Windows or under the mock).
    // Art an earlier identification supplied is not, so it is refreshed by each later
    // identification exactly as it was before AUD-1 — a misidentified track's art is
    // corrected by the next correct identification instead of being pinned to the AVRCP
    // title|artist key, and the play-history art patch inside CacheAndSetCoverArtAsync
    // still runs on every identification.
    //
    // ⚠ The write is fire-and-forget: two identifications landing before the first
    // download completes can both start one. That was equally true before AUD-1.
    var artIsSourceSupplied = _currentArtIsFromSource
      && !SourceMetadataPrecedence.ShouldFillAlbumArt(MetadataInternal);
    var requestingArt = !artIsSourceSupplied
      && !string.IsNullOrEmpty(e.Track.CoverArtUrl)
      && _serviceScopeFactory != null;

    if (requestingArt)
    {
      _ = CacheAndSetCoverArtAsync(e.Track.CoverArtUrl!, e.Track.Title, e.Track.Artist);
    }

    // "cover art requested" means the art write was STARTED, not that it landed — the
    // download can still fail or be dropped by the track-generation guard;
    // CacheAndSetCoverArtUrlAsync logs "Cover art found …" only when it actually writes.
    var fields = filled.Describe();
    if (requestingArt)
    {
      fields = filled.Any ? fields + "; cover art requested" : "cover art requested";
    }
    Logger.LogInformation(
      "Fingerprint result for BT '{Title}' by '{Artist}' (confidence: {Confidence:P0}); filled from it: {Fields}",
      e.Track.Title, e.Track.Artist, e.Confidence, fields);
  }

  /// <summary>
  /// Suppresses <see cref="USBAudioSourceBase"/>'s fingerprint handling for Bluetooth.
  /// </summary>
  /// <remarks>
  /// ⚠ <b>AUD-1: the base class subscribes its OWN <c>TrackIdentified</c> handler</b>, before
  /// this class subscribes <see cref="OnTrackIdentified"/>, and its default implementation of this
  /// method writes Title, Artist, Album and AlbumArtUrl <b>unconditionally</b> — the art falling
  /// back to the placeholder path when the identification has none. That handler runs only while
  /// the source is Playing or Paused, which is exactly when it matters on the appliance: the
  /// 2026-09-10 production log shows it firing (<c>"Updating Bluetooth Audio metadata from
  /// fingerprinting"</c>) ahead of this class's own overwrite on the same identification. Left in
  /// place it would overwrite AVRCP metadata whatever <see cref="OnTrackIdentified"/> decided, so
  /// Bluetooth's per-field merge would be decoration. <see cref="OnTrackIdentified"/> is the only
  /// place Bluetooth applies an identification.
  /// </remarks>
  protected override void UpdateMetadataFromFingerprint(TrackMetadata track, double confidence, DateTime identifiedAt)
  {
  }

  private async Task CacheAndSetCoverArtAsync(string coverArtUrl, string title, string artist)
  {
    try
    {
      await CacheAndSetCoverArtUrlAsync(coverArtUrl, title, artist);
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Failed to cache cover art from fingerprint for '{Title}' by '{Artist}'", title, artist);
    }
  }

  /// <summary>
  /// Downloads album art the Bluetooth service supplied with the track into the local cache and
  /// sets <see cref="StandardMetadataKeys.AlbumArtUrl"/> to the resulting /api/albumart/... path.
  /// If the cache returns null (anything that is not a fetchable http(s):// URL, network errors,
  /// etc.) metadata is left without AlbumArtUrl and the UI falls back to the default icon.
  /// </summary>
  /// <remarks>
  /// ⚠ Never called on the appliance: LinuxBluetoothService supplies no art (AUD-17). Its callers are
  /// the Windows media-session watcher and the mock service. ⚠ The Windows watcher supplies an
  /// already-local /api/albumart/... path (or a data: URI), which this method hands to
  /// SaveFromUrlAsync — whose HttpClient has no BaseAddress — so that art is dropped today (AUD-88).
  /// </remarks>
  private async Task CacheSourceSuppliedArtAsync(string artUrl, string title, string artist)
  {
    // Capture the track identity/generation at kickoff so a late-completing
    // download does not write onto a track that has since changed.
    var generationAtStart = Volatile.Read(ref _trackGeneration);
    var trackKey = _currentTrackKey ?? MakeTrackKey(title, artist);

    try
    {
      var localUrl = await _albumArtCache!.SaveFromUrlAsync(artUrl);
      if (string.IsNullOrEmpty(localUrl))
      {
        Logger.LogDebug(
          "Source-supplied art URL not cacheable for '{Title}' by '{Artist}' (URL: {Url}); waiting for SongRec",
          title, artist, artUrl);
        return;
      }

      // Remember the resolved art for this track so future refreshes/repeats can
      // restore it without a fresh (possibly suppressed) identification.
      if (trackKey != null)
      {
        StoreResolvedArt(trackKey, localUrl, fromSource: true);
      }

      // Only write to the live metadata if we're still on the same track.
      if (Volatile.Read(ref _trackGeneration) == generationAtStart)
      {
        MetadataInternal[StandardMetadataKeys.AlbumArtUrl] = localUrl;
        _currentArtIsFromSource = true;
        Logger.LogInformation(
          "Cached source-supplied album art for '{Title}' by '{Artist}': {LocalUrl}",
          title, artist, localUrl);

        await UpdateRecentPlayHistoryCoverArtAsync(localUrl, title, artist);
      }
      else
      {
        Logger.LogDebug(
          "Track changed while caching source-supplied art for '{Title}' by '{Artist}'; cached for reuse but not applied to live metadata",
          title, artist);
      }
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Failed to cache source-supplied album art for '{Title}' by '{Artist}'", title, artist);
    }
  }

  /// <summary>
  /// Normalizes a title+artist pair into a stable cache key. Returns null when
  /// both are empty (e.g. device-name-only metadata) so we don't cache art
  /// against a meaningless key.
  /// </summary>
  private static string? MakeTrackKey(string? title, string? artist)
  {
    var t = title?.Trim() ?? string.Empty;
    var a = artist?.Trim() ?? string.Empty;
    if (t.Length == 0 && a.Length == 0)
    {
      return null;
    }
    return $"{t}|{a}".ToLowerInvariant();
  }

  /// <summary>True when the URL is an absolute remote URL we should download
  /// and cache. Local proxy paths (/api/albumart/...) and data: URIs are already
  /// browser-fetchable and must NOT be re-run through SaveFromUrlAsync (whose
  /// HttpClient has no BaseAddress and would throw on a relative path).</summary>
  private static bool IsRemoteUrl(string url) =>
    url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
    url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

  private void StoreResolvedArt(string trackKey, string artUrl, bool fromSource)
  {
    lock (_artCacheLock)
    {
      if (!_resolvedArtByTrack.ContainsKey(trackKey))
      {
        _resolvedArtOrder.Enqueue(trackKey);
        if (_resolvedArtOrder.Count > MaxResolvedArtEntries)
        {
          var evicted = _resolvedArtOrder.Dequeue();
          _resolvedArtByTrack.Remove(evicted);
        }
      }
      _resolvedArtByTrack[trackKey] = new ResolvedArt(artUrl, fromSource);
    }
  }

  private bool TryGetResolvedArt(string trackKey, out ResolvedArt art)
  {
    lock (_artCacheLock)
    {
      return _resolvedArtByTrack.TryGetValue(trackKey, out art);
    }
  }

  private async Task CacheAndSetCoverArtUrlAsync(string coverArtUrl, string title, string artist)
  {
    // Capture the track identity/generation at kickoff so a late-completing
    // download does not write onto a track that has since changed.
    var generationAtStart = Volatile.Read(ref _trackGeneration);
    var trackKey = _currentTrackKey ?? MakeTrackKey(title, artist);

    // BackgroundIdentificationService already caches SongRec art to a local
    // /api/albumart/... path before raising TrackIdentified. Only download when
    // handed an absolute remote URL — re-running SaveFromUrlAsync on an
    // already-local path is a no-op that returns null (cache HttpClient has no
    // BaseAddress), matching how FilePlayer/SDR assign the local path directly.
    if (_albumArtCache != null && IsRemoteUrl(coverArtUrl))
    {
      var localUrl = await _albumArtCache.SaveFromUrlAsync(coverArtUrl);
      if (!string.IsNullOrEmpty(localUrl))
      {
        coverArtUrl = localUrl;
      }
    }

    // Remember the resolved art for this track so future refreshes/repeats can
    // restore it without a fresh (possibly suppressed) identification.
    if (trackKey != null)
    {
      StoreResolvedArt(trackKey, coverArtUrl, fromSource: false);
    }

    // Only write to the live metadata if we're still on the same track.
    if (Volatile.Read(ref _trackGeneration) == generationAtStart)
    {
      MetadataInternal[StandardMetadataKeys.AlbumArtUrl] = coverArtUrl;
      _currentArtIsFromSource = false;
      Logger.LogInformation("Cover art found for '{Title}' by '{Artist}': {Url}", title, artist, coverArtUrl);
      await UpdateRecentPlayHistoryCoverArtAsync(coverArtUrl, title, artist);
    }
    else
    {
      Logger.LogDebug(
        "Track changed while resolving cover art for '{Title}' by '{Artist}'; cached for reuse but not applied to live metadata",
        title, artist);
    }
  }

  /// <summary>
  /// Updates the most recent Bluetooth play history entry's cover art URL.
  /// Called after async MusicBrainz/CoverArtArchive lookup completes.
  /// </summary>
  private async Task UpdateRecentPlayHistoryCoverArtAsync(string coverArtUrl, string title, string artist)
  {
    try
    {
      if (_serviceScopeFactory == null)
      {
        return;
      }

      using var scope = _serviceScopeFactory.CreateScope();
      var playHistoryRepo = scope.ServiceProvider.GetService<IPlayHistoryRepository>();
      var metadataRepo = scope.ServiceProvider.GetService<ITrackMetadataRepository>();
      if (playHistoryRepo == null || metadataRepo == null)
      {
        return;
      }

      // Find the most recent BT entry that matches this track
      var recentEntries = await playHistoryRepo.GetRecentAsync(5);
      var btEntry = recentEntries?.FirstOrDefault(e =>
        e.Source == PlaySource.Bluetooth &&
        string.Equals(e.Track?.Title, title, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(e.Track?.Artist, artist, StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrEmpty(e.Track?.CoverArtUrl));

      if (btEntry?.Track != null && !string.IsNullOrEmpty(btEntry.TrackMetadataId))
      {
        var updatedMetadata = btEntry.Track with
        {
          CoverArtUrl = coverArtUrl,
          UpdatedAt = DateTime.UtcNow
        };
        await metadataRepo.StoreAsync(updatedMetadata);
        Logger.LogDebug(
          "Updated play history cover art for '{Title}' by '{Artist}'",
          title, artist);
      }
    }
    catch (Exception ex)
    {
      Logger.LogDebug(ex, "Failed to update play history cover art for '{Title}' by '{Artist}'", title, artist);
    }
  }

  /// <summary>
  /// Forwards captured audio samples from AudioCaptureDevice to the BufferedSoundGenerator
  /// so they flow through the SoundFlow playback mixer.
  /// </summary>
  private void OnCaptureAudioProcessed(Span<float> samples, Capability capability)
  {
    _captureGenerator?.AddSamples(samples);
  }

  /// <summary>
  /// True while this source still holds a route from the phone's A2DP stream to the
  /// mixer — a routed playback id, a capture device, an attached
  /// <see cref="USBAudioSourceBase.SoundComponent"/>, or a platform that owns the
  /// routing itself.
  /// </summary>
  /// <remarks>
  /// ⚠ This exists for exactly one caller: the Stopped arm of
  /// OnPlaybackStatusChanged. Stopped has THREE provenances and only one of them is
  /// safe to promote out of — see the comment there and plan AUD-12 C-170.
  ///
  /// ⛔ THE DISCRIMINATION ONLY HOLDS ON THE NON-PLATFORM-MANAGED PATH, and the first
  /// disjunct is why. IsAudioManagedByPlatform is a CONFIGURATION, not a connection:
  /// LinuxBluetoothService hard-codes false, and WindowsBluetoothService computes
  /// `_a2dpSinkManager != null &amp;&amp; !_options.EnableLoopbackCapture`. OnDeviceDisconnected
  /// nulls the other three and cannot touch that one, so wherever it is true this
  /// property is UNCONDITIONALLY true and separates neither provenance. The deployed
  /// appliance is Linux, where it is false, so the guard is real there — but do not read
  /// the Stopped-arm comment as an invariant that holds on every platform. AUD-12's plan
  /// C-170 states it unqualified; that is the plan being loose, not this code.
  ///
  /// ⚠ private, and it stays private. Three of its four arms are reachable from a
  /// unit test through IBluetoothService alone — see docs/testing.md § Test Seams
  /// rule 1 and plan AUD-12 C-184. The fourth (_playbackId) is not, and that gap is
  /// recorded in the plan's §4.8 rather than closed with a seam.
  /// </remarks>
  private bool HasCapturePath =>
    _bluetoothService.IsAudioManagedByPlatform
    || _playbackId != null
    || _captureDevice != null
    || SoundComponent != null;

  private void OnPlaybackStatusChanged(object? sender, BluetoothPlaybackStatus e)
  {
    // ⚠ Recorded BEFORE the switch below, because the switch DISCARDS transitions
    // it does not accept and the fact that the phone reported Playing must survive
    // that. That discard is exactly what AUD-12 was.
    //
    // ⚠ ForwardSeek / ReverseSeek are excluded on purpose: they are transient and
    // BlueZ returns to "playing" or "paused" when the seek ends, so letting one
    // clear a known-Playing status would open a window in which the catch-up in
    // TryPromoteToPlayingFromLastAvrcpStatus refuses a promotion it should make.
    //
    // ⚠ Stopped IS recorded, and must be — otherwise a legitimately stopped phone
    // would keep a stale true here and the catch-up would promote out of a state it
    // should not. But note what that costs upstream, because this handler cannot see
    // it: LinuxBluetoothService.UpdatePlaybackStatus maps EVERY unrecognised status
    // string to Stopped via its `_ =>` arm, so an unknown or transient AVRCP value
    // clears this bit while the phone is still playing, and the catch-up then refuses
    // a promotion it should make. Same failure shape as AUD-12 itself, self-correcting
    // on the next real Playing edge. The fix belongs in that switch — distinguishing
    // "stopped" from "unparseable" — not here, and it is out of AUD-12's scope.
    if (e is BluetoothPlaybackStatus.Playing or BluetoothPlaybackStatus.Paused
        or BluetoothPlaybackStatus.Stopped or BluetoothPlaybackStatus.Error)
    {
      _avrcpReportsPlaying = e == BluetoothPlaybackStatus.Playing;
    }

    MetadataInternal["PlaybackStatus"] = e.ToString();
    Logger.LogDebug("Bluetooth playback status: {Status}", e);

    // Mirror the phone's playback state so the UI accurately reflects
    // whether the phone is playing or paused (drives play history + state updates).
    switch (e)
    {
      case BluetoothPlaybackStatus.Playing:
        _pausedByConsole = false;
        _pausedBySwitch = false;
        // ⚠ Stopped joined this accept set in AUD-12, and the guard on it is not
        // decoration. AUD-10 (the A2DP transport dies on pause) drives this source
        // to Stopped routinely, and before AUD-12 an AVRCP Playing arriving in that
        // state was written to metadata a few lines up and then silently dropped
        // here — Stopped was absorbing.
        //
        // ⛔ Stopped has THREE provenances, and only the first is safe to promote out
        // of. (1) The Stopped case below — the phone's transport stopping while our
        // pipeline stays intact; promoting back is correct. (2) OnDeviceDisconnected,
        // which by the time it assigns Stopped has already pulled the generator out of
        // the mixer and nulled _captureDevice / SoundComponent. (3) AudioSourceBase's
        // StopAsync, i.e. the user or a caller stopping this source — StopCoreAsync
        // nulls _captureDevice, _playbackId and SoundComponent BEFORE the base class
        // assigns Stopped, so it is refused by the same guard and for the same reason.
        //
        // ⚠ (3) was missing from this comment until AUD-12's post-rebase review, and
        // the omission is the interesting part: the census read as complete, and the
        // guard happened to refuse the un-named case anyway. A comment that says "TWO"
        // is a claim about the whole program, not about the two it names.
        //
        // Promoting (2) or (3) to Playing would assert audio is flowing from a phone
        // that is not connected, and (2) would then fire TryReacquireCaptureAsync below
        // at a device that is gone. HasCapturePath is false in both cases ON THIS BOX.
        //
        // ⛔ It is NOT false there when the platform owns routing: that disjunct is a
        // configuration flag OnDeviceDisconnected cannot clear, so on Windows this
        // guard refuses nothing. See HasCapturePath's own remarks. Linux hard-codes
        // the flag false, which is why the guard is real where this ships — and the
        // reacquire below is separately gated on !IsAudioManagedByPlatform, so the
        // "fires at a device that is gone" consequence does not follow on that path
        // either. Plan AUD-12 C-170 states the invariant unqualified; that is the
        // plan being loose, not this code.
        //
        // C-174 — now queue row AUD-14 — records the BlueZ watcher leak that makes the
        // unsafe provenance reachable rather than theoretical.
        //
        // ⛔ M7: never while another source is active. AudioManager.SwitchSourceAsync only starts
        // a source whose State is not Playing, so a source promoted here would be skipped by the
        // switch and never routed: the takeover would silence the radio and play nothing. The
        // edge is not lost: it is recorded in _avrcpReportsPlaying above, and the switch's own
        // PlayAsync lands the source in Playing regardless.
        if (IsActiveSource
            && (State == AudioSourceState.Ready
                || State == AudioSourceState.Paused
                || (State == AudioSourceState.Stopped && HasCapturePath)))
        {
          State = AudioSourceState.Playing;
        }
        // Phone started streaming — if source is active but has no capture, try to acquire.
        // This handles the case where the phone was paused when the source was activated.
        if (State == AudioSourceState.Playing && _playbackId == null && !_bluetoothService.IsAudioManagedByPlatform)
        {
          _ = TryReacquireCaptureAsync();
        }
        break;
      case BluetoothPlaybackStatus.Paused when State == AudioSourceState.Playing:
        State = AudioSourceState.Paused;
        break;
      case BluetoothPlaybackStatus.Stopped when State == AudioSourceState.Paused && _pausedByConsole:
        // AUD-40: the console asked for this pause, and the phone's transport teardown (AUD-10)
        // surfaced as Stopped. Stay Paused so the console's Play resumes the phone.
        break;
      case BluetoothPlaybackStatus.Stopped when State == AudioSourceState.Playing || State == AudioSourceState.Paused:
        State = AudioSourceState.Stopped;
        break;
    }
  }
}
