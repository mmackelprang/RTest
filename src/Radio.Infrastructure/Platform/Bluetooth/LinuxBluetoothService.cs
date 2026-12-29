using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Audio.SoundFlow;
using Radio.Infrastructure.Platform.Bluetooth.Native;
using Radio.Metrics;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Enums;
using SoundFlow.Structs;
using Tmds.DBus;

namespace Radio.Infrastructure.Platform.Bluetooth;

internal sealed class LinuxBluetoothService : IBluetoothService, ICaptureStreamSnapshotSource
{
  private readonly ILogger _logger;
  private readonly BluetoothOptions _options;
  private readonly SoundFlowDeviceManager? _deviceManager;
  private readonly SoundFlowPlaybackService? _playbackService;
  private readonly IMetricsCollector? _metricsCollector;
  private Connection? _connection;
  private Linux.IObjectManager? _objectManager;
  private Linux.IAdapter1? _adapter;
  // AUD-41: this is the service's ONLY InterfacesAdded subscription — every new Device1,
  // MediaPlayer1 and MediaTransport1 arrives through it — so it lives for the whole service
  // lifetime and is disposed only in DisposeAsync. It was named _discoveryWatcher and disposed by
  // StopDiscoveryAsync, which blinded the service after the first "Stop Scan": a new phone never
  // entered the device cache (pairing failed "not found") and a reconnect's fresh transport was
  // never attached, until the service restarted.
  private IDisposable? _interfacesAddedWatcher;
  private MiniAudioEngine? _captureEngine;
  private Process? _captureProcess;
  // Typed as the interface so AUD-10's re-bind orchestration can be exercised without libpipewire
  // (see IBtCaptureStream). In production it is always a PipeWireNativeStream.
  private IBtCaptureStream? _nativeStream;
  private CancellationTokenSource? _captureCts;
  private object? _activeGenerator;

  // AUD-15 follow-up: the last AVRCP title|artist, to tell a track change from a metadata refresh.
  private string? _lastAvrcpTrackKey;
  private string? _activeNodeName;
  // The format the current native stream was started with — kept so a parked capture can be
  // re-bound with the same format its generator (still in the mixer) was built for. AUD-10.
  private AudioFormat? _activeCaptureFormat;
  // Note: PipeWire's bluez5 module manages node volume from AVRCP transport
  // automatically with proper cubic (perceptual) mapping. No pw-cli override needed.
  private DateTime? _connectionStartTime;

  // Player tracking
  private Linux.IMediaPlayer1? _mediaPlayer;
  private ObjectPath? _mediaPlayerPath;
  private IDisposable? _playerPropertiesWatcher;

  // Media transport (AVRCP volume)
  private Linux.IMediaTransport1? _mediaTransport;
  private ObjectPath? _mediaTransportPath;
  private IDisposable? _transportPropertiesWatcher;

  // AUD-30 / AUD-31: the D-Bus object path of the adapter StartAsync selected (e.g. "/org/bluez/hci0").
  // BlueZ's ObjectManager signals cover EVERY adapter on the box, and this box has two: hci1 belongs
  // to RotaryPhone (CLAUDE.md § Cross-Service Boundary). Every place that creates, watches or evicts a
  // Device1 — or attaches to a device-scoped MediaPlayer1/MediaTransport1 — from a BlueZ object path
  // checks it against this through AcceptObjectForAdapter. Paths that act on a device by ADDRESS
  // (FindDevicePath, ConnectedDevice, UnpairDeviceAsync's EvictDevice, the reconnection loop) do no
  // check of their own: they read _deviceCache, which only ever receives gated paths (the
  // *ForTests hooks aside).
  // Null until an adapter is selected, and reset to null at the start of every StartAsync; while
  // null, NO device object is accepted (fail closed). StartAsync returns false without subscribing
  // if selection fails, but watchers subscribed by an EARLIER successful start are not disposed by
  // StopAsync, so they can see null briefly during a restart and will ignore what they see.
  private volatile string? _adapterPath;

  // Object paths under a foreign adapter that have already been logged as ignored. Each is logged
  // once, at Debug: under LOG-11 anything at Warning reaches journald, and log volume on this box
  // correlates with audible distortion. Bounded so a busy discovery on the other adapter cannot grow
  // it without limit — once full it is cleared, which at worst re-logs a path at Debug.
  private readonly HashSet<string> _loggedForeignObjectPaths = new(StringComparer.Ordinal);
  private const int MaxLoggedForeignObjectPaths = 256;

  // Maps object path to device info. Holds only Device1 objects under _adapterPath (AUD-30/31).
  private readonly Dictionary<ObjectPath, BluetoothDeviceInfo> _deviceCache = new();

  // Maps a watched device path -> the generation of the subscribe attempt that owns it.
  // Doubles as the duplicate-watch dedup guard (presence == already being watched). The
  // generation token disambiguates concurrent subscribe attempts for the same path: a
  // slow WatchPropertiesAsync completion compares its captured generation against the
  // current one before storing its watcher, so an evict+rediscover that raced ahead of
  // it can't be clobbered (which would orphan the newer watcher and duplicate events).
  private readonly Dictionary<ObjectPath, long> _watchedDevicePaths = new();
  private long _watchGenerationCounter;

  // Maps device path -> its per-device D-Bus PropertiesChanged subscription. The
  // IDisposable returned by WatchPropertiesAsync used to be discarded, leaking one
  // D-Bus match rule + callback delegate for every device ever discovered. We now
  // retain each subscription so it can be disposed when the device is removed
  // (InterfacesRemoved) or on shutdown. Guarded by the _watchedDevicePaths lock —
  // the two collections are always mutated together.
  private readonly Dictionary<ObjectPath, IDisposable> _devicePropertyWatchers = new();

  // Subscription to BlueZ's InterfacesRemoved signal. Without it, _deviceCache /
  // _watchedDevicePaths / _devicePropertyWatchers grew unbounded: every discovered
  // device (paired or not) was added and never evicted over long uptimes.
  private IDisposable? _interfacesRemovedWatcher;
  private readonly SemaphoreSlim _captureDeviceLock = new(1, 1);
  private readonly object _mediaPlayerLock = new();
  private bool _started;
  private Linux.BluezAgent? _agent;
  private bool _userInitiatedDisconnect;
  private BluetoothReconnectionLoop? _reconnectionLoop;
  private readonly BluetoothMgmtMonitor? _mgmtMonitor;
  private CancellationTokenSource? _pipelineMonitorCts;
  private int _pipelineRecoveryFailures;
  private volatile bool _captureIntentionallyStopped;

  // AUD-11: set when the capture target left the registry under a running stream (or the peer audit
  // found the stream on the wrong node) and the stream was torn down on purpose; cleared by a
  // successful re-bind, by GetAudioCaptureDeviceAsync (someone is asking for capture again), by
  // StopAudioCapture and by a device disconnect. PipelineStatus reports WaitingForCaptureNode while
  // it is set and no stream exists.
  private volatile bool _captureTargetLost;

  // AUD-10: the capture that was torn down when its node left the registry, kept so it can be
  // re-bound to the node PipeWire recreates on resume. The GENERATOR is the point: it is still
  // registered in the mixer by BluetoothAudioSource, so feeding the same generator from a new stream
  // is what makes audio come back without anything above this class having to notice. Null when
  // nothing is parked. Written under _captureDeviceLock by the park/re-bind paths; cleared without
  // it by StopAudioCapture and the disconnect path (a plain reference write).
  private volatile ParkedCapture? _parkedCapture;

  private sealed record ParkedCapture(
    string DeviceAddress,
    BufferedSoundGenerator<float> Generator,
    AudioFormat Format,
    CaptureTargetLostReason Reason,
    long ParkedAtTimestamp);

  // AUD-10: registry events arrive on the PipeWire registry thread loop, which must never block and
  // must never call PipeWireNativeStream.Stop() (that would run pw_thread_loop_stop on the capture
  // loop from inside another loop's callback). Capture work they trigger is chained here instead:
  // it runs on the thread pool, one item at a time, IN EVENT ORDER. Order matters — PipeWire reuses
  // registry ids, and "node 76 removed" must be acted on before "node 76 added" even if both land in
  // the same millisecond.
  private readonly object _registryWorkLock = new();
  private Task _registryWorkTail = Task.CompletedTask;

  // How long a re-bind waits for _captureDeviceLock. The recreated node lived ~4 s before the phone
  // gave up (archive/queue/AUD-10.md, 2026-09-25), so waiting longer than this cannot succeed; if the
  // lock is held that long it is held by SearchForCaptureDeviceAsync, which binds the node itself.
  private static readonly TimeSpan RebindLockWait = TimeSpan.FromSeconds(4);

  // Test seams (AUD-10 T3-T5). Null in production. InternalsVisibleTo grants the test project.
  internal Func<uint, AudioFormat, BufferedSoundGenerator<float>, IBtCaptureStream>? CaptureStreamFactory { get; set; }
  internal Action<string, int, string>? PostBindMaintenanceOverride { get; set; }
  internal Func<string, CancellationToken, Task<(string? NodeName, int PipeWireId, int PipeWireSerial)>>? NodeLookupOverride { get; set; }

  // Periodic PW BT-node rescan loop (Plan B: BT autoswitch gate).
  // The rescan polls `pw-cli list-objects` every CaptureNodeRescanIntervalMs and raises
  // CaptureNodeAvailable for any node that transitioned from absent to present for the
  // connected device. Lives until DisposeAsync or until no device is connected.
  //
  // PLAN E: this loop is now the FALLBACK path. The primary path is the event-driven
  // PipeWireRegistryListener; the rescan loop runs only when the listener is unhealthy
  // (e.g., libpw_helper.so is missing the spa_dict_lookup symbol or pw_context_connect
  // failed on startup). EnsureRescanLoopRunning is gated on the listener health.
  private CancellationTokenSource? _rescanCts;
  private Task? _rescanTask;
  private readonly HashSet<string> _knownNodeAddresses = new(StringComparer.OrdinalIgnoreCase);
  private readonly object _knownNodesLock = new();

  // AUD-10: the BT capture nodes the registry listener says exist right now, by registry id, with
  // the serial and name each appeared with. Maintained by the two registry handlers (under
  // _knownNodesLock) and read by the park path, which must notice when the node's REPLACEMENT
  // appeared BEFORE the original was removed — in that order the replacement's NodeAppeared finds
  // the old stream still bound and does nothing, and no second NodeAppeared will come.
  private readonly Dictionary<uint, (string Address, uint Serial, string NodeName)> _liveBtNodes = new();

  // Plan E: event-driven PW registry listener. When healthy, replaces the Plan B
  // periodic pw-cli scrape with a real pw_registry_add_listener subscription.
  // Disposed in DisposeAsync (after StopRescanLoop, before connection cleanup).
  private PipeWireRegistryListener? _registryListener;

  public LinuxBluetoothService(
    ILogger logger,
    IOptions<BluetoothOptions> options,
    SoundFlowDeviceManager? deviceManager = null,
    IMetricsCollector? metricsCollector = null,
    SoundFlowPlaybackService? playbackService = null,
    BluetoothMgmtMonitor? mgmtMonitor = null)
  {
    _logger = logger;
    _options = options.Value;
    _deviceManager = deviceManager;
    _metricsCollector = metricsCollector;
    _playbackService = playbackService;
    _mgmtMonitor = mgmtMonitor;
  }

  public bool IsAvailable => _connection != null && _adapter != null;
  public BluetoothAdapterState State { get; private set; } = BluetoothAdapterState.Unknown;

  public IReadOnlyList<BluetoothDeviceInfo> PairedDevices
  {
    get
    {
      lock (_deviceCache)
      {
        return _deviceCache.Values.Where(d => d.IsPaired).ToList();
      }
    }
  }

  public IReadOnlyList<BluetoothDeviceInfo> DiscoveredDevices
  {
    get
    {
      lock (_deviceCache)
      {
        return _deviceCache.Values.ToList();
      }
    }
  }

  public bool IsDiscovering { get; private set; }

  public bool IsAudioManagedByPlatform => false;

  public bool IsReconnecting => _reconnectionLoop?.IsActive == true;

  public void CancelReconnection()
  {
    _reconnectionLoop?.Cancel();
    _logger.LogInformation("Reconnection loop cancelled by user");
  }

  private BluetoothDisconnectReason? _lastDisconnectReason;
  public BluetoothDisconnectReason? LastDisconnectReason => _lastDisconnectReason;

  public BluetoothDeviceInfo? ConnectedDevice
  {
    get
    {
      lock (_deviceCache)
      {
        return _deviceCache.Values.FirstOrDefault(d => d.IsConnected);
      }
    }
  }

  public BluetoothPipelineStatus PipelineStatus
  {
    get
    {
      if (!_started)
      {
        return BluetoothPipelineStatus.Inactive;
      }
      var connected = ConnectedDevice;
      if (connected == null)
      {
        return BluetoothPipelineStatus.Degraded;
      }
      if (_nativeStream != null || _captureProcess is { HasExited: false })
      {
        return BluetoothPipelineStatus.Healthy;
      }
      // AUD-11: the capture target left PipeWire (or the stream was audited onto the wrong node) and we
      // tore the stream down on purpose. Checked BEFORE _captureIntentionallyStopped because the two
      // are different facts with the same shape, and collapsing them into Degraded is what made this
      // failure indistinguishable from a user switching sources.
      if (_captureTargetLost)
      {
        return BluetoothPipelineStatus.WaitingForCaptureNode;
      }
      // Capture was intentionally stopped (user switched sources) — not broken
      if (_captureIntentionallyStopped)
      {
        return BluetoothPipelineStatus.Degraded;
      }
      return BluetoothPipelineStatus.Broken;
    }
  }

  public event EventHandler<BluetoothAdapterStateChangedEventArgs>? StateChanged;
  public event EventHandler<BluetoothDeviceConnectedEventArgs>? DeviceConnected;
  public event EventHandler<BluetoothDeviceDisconnectedEventArgs>? DeviceDisconnected;
  public event EventHandler<BluetoothDeviceDiscoveredEventArgs>? DeviceDiscovered;
  public event EventHandler<BluetoothPlaybackMetadata>? MetadataChanged;
  public event EventHandler<BluetoothPlaybackStatus>? PlaybackStatusChanged;
  public event EventHandler<TimeSpan>? PositionChanged;
  public event EventHandler<BluetoothVolumeChangedEventArgs>? VolumeChanged;
  public event EventHandler? CaptureStreamRecovered;
  public event EventHandler<CaptureStreamStalledEventArgs>? CaptureStreamStalled;
  public event EventHandler<CaptureNodeAvailableEventArgs>? CaptureNodeAvailable;
  public event EventHandler<CaptureTargetLostEventArgs>? CaptureTargetLost;
  // A2DP codec observability — raised by EmitCodecAsync after each successful
  // MediaTransport1.{Codec,Configuration} read (on attach + on PropertiesChanged).
  public event EventHandler<A2dpCodecChangedEventArgs>? A2dpCodecChanged;
  public float? DeviceVolume { get; private set; }

  /// <summary>
  /// Snapshot for <see cref="BluetoothCaptureWatchdog"/>: connected device
  /// address + elapsed milliseconds since the native capture stream's last
  /// OnProcess callback. Returns null when no native capture stream is active
  /// (no connected device, capture intentionally stopped, or running pw-record
  /// fallback). Implements <see cref="ICaptureStreamSnapshotSource"/>.
  /// </summary>
  public (string Address, long ElapsedMs)? GetCaptureStreamSnapshot()
  {
    var stream = _nativeStream;
    var device = ConnectedDevice;
    if (stream == null || device == null)
    {
      return null;
    }
    return (device.Address, stream.MillisecondsSinceLastOnProcess());
  }

  /// <summary>
  /// Invoked by <see cref="BluetoothCaptureWatchdog"/> when a stall is
  /// confirmed. Raises <see cref="CaptureStreamStalled"/> and increments the
  /// detection metric. Implements <see cref="ICaptureStreamSnapshotSource"/>.
  /// </summary>
  public void RaiseCaptureStreamStalled(string address, long elapsedMs, int consecutiveChecks)
  {
    _metricsCollector?.Increment("bluetooth.capture_stall_detected_total");
    _logger.LogWarning(
      "BluetoothCaptureWatchdog: stall detected for {Address}, elapsed {Elapsed}ms after {N} consecutive checks",
      address, elapsedMs, consecutiveChecks);
    CaptureStreamStalled?.Invoke(this, new CaptureStreamStalledEventArgs
    {
      DeviceAddress = address,
      ElapsedMsSinceLastCallback = elapsedMs,
      ConsecutiveStalledChecks = consecutiveChecks,
    });
  }

  /// <summary>
  /// LOG-6: forwards the watchdog's tick to the active native capture stream so it can write its
  /// OnProcess statistics off the audio thread. No stream (parked, stopped, pw-record fallback) means
  /// nothing to write. Implements <see cref="ICaptureStreamSnapshotSource"/>.
  /// </summary>
  public void EmitCaptureStreamDiagnostics()
  {
    _nativeStream?.EmitDiagnostics(System.Diagnostics.Stopwatch.GetTimestamp());
  }

  private async Task MonitorBtPipelineAsync(CancellationToken cancellationToken)
  {
    _logger.LogInformation("BT pipeline monitor started (interval: 30s)");

    while (!cancellationToken.IsCancellationRequested)
    {
      try
      {
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
      }
      catch (OperationCanceledException)
      {
        break;
      }

      try
      {
        var connected = ConnectedDevice;
        if (connected == null)
        {
          _pipelineRecoveryFailures = 0;
          continue;
        }

        if (_nativeStream != null || _captureProcess is { HasExited: false })
        {
          _pipelineRecoveryFailures = 0;
          continue;
        }

        // Don't recover if capture was intentionally stopped (user switched sources).
        // The flag is cleared when GetAudioCaptureDeviceAsync is called again.
        if (_captureIntentionallyStopped)
        {
          continue;
        }

        // AUD-10: a capture parked because its node left the registry is waiting for the node to
        // come back, and the re-bind is driven by NodeAppeared — the recreated node lives ~4 s, far
        // inside this loop's 30 s tick, so a timed retry cannot be the primary path. This is the
        // BACKSTOP for a missed event, and for a WrongPeerBound park (where the node never left, so
        // no NodeAppeared will ever come): ONE pw-cli probe per tick, re-binding the SAME generator
        // if the node is there. ⛔ It deliberately does not fall through to GetAudioCaptureDeviceAsync
        // below: that path builds a NEW generator, which BluetoothAudioSource never picks up while it
        // still holds the parked one — so it "recovers" a stream nobody is listening to — and it
        // holds _captureDeviceLock for up to 20 s of retries while the node is gone, blocking the
        // event-driven re-bind for longer than the node lives. Not counted as a recovery failure.
        if (_parkedCapture != null)
        {
          await TryRebindParkedFromProbeAsync(cancellationToken);
          continue;
        }

        if (_pipelineRecoveryFailures >= 3)
        {
          continue; // Already logged error, stop retrying
        }

        // A connected phone with no node is idle, not broken, and since a phone takes over at the
        // connect that is the ordinary state of an active source. One read per tick, rather than a
        // Warning, a 20 s search and an eventual Error for it. A node with no stream is what this
        // loop is for: it is what a missed node event leaves.
        if (!await IsCaptureNodeAvailableAsync(connected.Address, cancellationToken))
        {
          continue;
        }

        _pipelineRecoveryFailures++;
        _logger.LogWarning(
          "BT device connected but capture stream missing (attempt {Attempt}/3) — attempting recovery",
          _pipelineRecoveryFailures);

        // Must use GetAudioCaptureDeviceAsync (not SearchForCaptureDeviceAsync directly)
        // because it acquires _captureDeviceLock to prevent races with BluetoothAudioSource.
        var generator = await GetAudioCaptureDeviceAsync(cancellationToken);
        if (generator != null)
        {
          _logger.LogInformation("BT pipeline recovery successful — capture stream re-established");
          _pipelineRecoveryFailures = 0;
          CaptureStreamRecovered?.Invoke(this, EventArgs.Empty);
        }
        else if (_pipelineRecoveryFailures >= 3)
        {
          _logger.LogError(
            "BT pipeline recovery failed 3 times — giving up until next device connect/disconnect cycle");
        }
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Error in BT pipeline monitor");
      }
    }

    _logger.LogInformation("BT pipeline monitor stopped");
  }

  public async Task SetDeviceVolumeAsync(float volume)
  {
    if (_mediaTransport == null)
    {
      _logger.LogDebug("No media transport attached, cannot set BT volume");
      return;
    }

    try
    {
      var bluezVolume = (ushort)Math.Clamp((int)(volume * 127f), 0, 127);
      await _mediaTransport.SetAsync("Volume", bluezVolume);
      DeviceVolume = volume;
      _logger.LogDebug("Set BT AVRCP volume to {Volume:P0} (BlueZ: {Raw}/127)", volume, bluezVolume);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to set BT AVRCP volume via MediaTransport1");
    }
  }

  /// <inheritdoc/>
  public Task<bool> PauseMediaAsync(CancellationToken cancellationToken = default) =>
    SendMediaCommandAsync("Pause", p => p.PauseAsync());

  /// <inheritdoc/>
  public Task<bool> PlayMediaAsync(CancellationToken cancellationToken = default) =>
    SendMediaCommandAsync("Play", p => p.PlayAsync());

  /// <inheritdoc/>
  /// <remarks>
  /// The path is part of the answer. On 2026-11-06 the transport that stayed idle was
  /// <c>…/fd13</c>, with no <c>sepN</c>, and the one that worked was <c>…/sep4/fd14</c>. This is the
  /// last transport attached, which on this one-phone box is that phone's.
  /// </remarks>
  public async Task<string?> GetMediaTransportStateAsync(CancellationToken cancellationToken = default)
  {
    var transport = _mediaTransport;
    var path = _mediaTransportPath;
    if (transport == null)
    {
      return "none attached";
    }

    try
    {
      var state = await transport.GetAsync<string>("State").WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
      return $"{state} at {path}";
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Removed transports are not detached, so this also reads "that one has gone".
      return $"unreadable at {path}";
    }
  }

  // AUD-40: the console's Pause/Play for a BT source is a request to the PHONE, like a car stereo's.
  // Returns whether the command reached a MediaPlayer1, so the caller can tell the difference
  // between "the phone was asked" and "there was nobody to ask" — the latter must not be reported
  // as a successful pause.
  private async Task<bool> SendMediaCommandAsync(string name, Func<Linux.IMediaPlayer1, Task> command)
  {
    var player = _mediaPlayer;
    if (player == null)
    {
      _logger.LogWarning("AVRCP: cannot send {Command} — no MediaPlayer1 attached " +
        "(the phone may not expose an AVRCP controller)", name);
      return false;
    }
    try
    {
      await command(player);
      _logger.LogInformation("AVRCP: Sent {Command} command via D-Bus ({Path})", name, _mediaPlayerPath);
      return true;
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to send AVRCP {Command} command via D-Bus ({Path})", name, _mediaPlayerPath);
      return false;
    }
  }

  public async Task NextTrackAsync(CancellationToken cancellationToken = default)
  {
    if (_mediaPlayer == null)
    {
      _logger.LogWarning("No AVRCP media player (org.bluez.MediaPlayer1) attached, cannot skip to next track. " +
        "MediaPlayer D-Bus interface not found — phone may not expose AVRCP controller");
      return;
    }
    try
    {
      await _mediaPlayer.NextAsync();
      _logger.LogInformation("AVRCP: Sent Next command via D-Bus ({Path})", _mediaPlayerPath);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to send AVRCP Next command via D-Bus ({Path})", _mediaPlayerPath);
    }
  }

  public async Task PreviousTrackAsync(CancellationToken cancellationToken = default)
  {
    if (_mediaPlayer == null)
    {
      _logger.LogWarning("No AVRCP media player (org.bluez.MediaPlayer1) attached, cannot go to previous track. " +
        "MediaPlayer D-Bus interface not found — phone may not expose AVRCP controller");
      return;
    }
    try
    {
      await _mediaPlayer.PreviousAsync();
      _logger.LogInformation("AVRCP: Sent Previous command via D-Bus ({Path})", _mediaPlayerPath);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to send AVRCP Previous command via D-Bus ({Path})", _mediaPlayerPath);
    }
  }

  public async Task<bool> StartAsync(string deviceName, CancellationToken cancellationToken = default)
  {
    if (_started)
    {
      _logger.LogDebug("Bluetooth service already started, skipping duplicate StartAsync call");
      return IsAvailable;
    }
    _started = true;

    try
    {
      _connection = new Connection(Address.System);
      await _connection.ConnectAsync();
      
      _objectManager = _connection.CreateProxy<Linux.IObjectManager>(Linux.BluezConstants.ServiceName, "/");
      var objects = await _objectManager.GetManagedObjectsAsync();

      // Find adapter — filter by AdapterName if configured, then prefer PreferredAdapterAddress
      var adapterName = _options.AdapterName;
      var preferredAddress = _options.PreferredAdapterAddress;
      Linux.IAdapter1? fallbackAdapter = null;
      ObjectPath? fallbackPath = null;

      ObjectPath? selectedPath = null;

      // Re-select from scratch on every start. StopAsync leaves _adapter set, and a UI stop/start
      // (BluetoothController) comes back through here: with the old proxy still in _adapter the
      // fallback branch below was skipped, selectedPath stayed null, and _adapterPath would have
      // been cleared — every device object then ignored. The old proxy is also bound to the
      // previous Connection, which this method has already replaced. Until selection below
      // completes, device objects are ignored (fail closed).
      _adapter = null;
      _adapterPath = null;

      foreach (var obj in objects)
      {
        if (!obj.Value.ContainsKey(Linux.BluezConstants.AdapterInterface))
        {
          continue;
        }

        // Skip adapters that don't match the configured adapter name. An exact match on the
        // adapter's object path — a StartsWith here let AdapterName "hci1" select /org/bluez/hci10.
        if (!string.IsNullOrEmpty(adapterName) &&
            !IsConfiguredAdapterPath(obj.Key.ToString(), adapterName))
        {
          _logger.LogDebug("Skipping adapter at {Path} — doesn't match configured adapter {Name}",
            obj.Key, adapterName);
          continue;
        }

        var candidate = _connection.CreateProxy<Linux.IAdapter1>(Linux.BluezConstants.ServiceName, obj.Key);

        if (!string.IsNullOrEmpty(preferredAddress))
        {
          try
          {
            var addr = await candidate.GetAsync<string>("Address");
            if (string.Equals(addr, preferredAddress, StringComparison.OrdinalIgnoreCase))
            {
              _adapter = candidate;
              selectedPath = obj.Key;
              _logger.LogInformation("Selected preferred Bluetooth adapter {Address} at {Path}",
                addr, obj.Key);
              break;
            }
          }
          catch (Exception ex)
          {
            _logger.LogWarning(ex, "Could not read address from adapter at {Path}", obj.Key);
          }
        }

        // Keep the first matching adapter as fallback
        fallbackAdapter ??= candidate;
        fallbackPath ??= obj.Key;
      }

      if (_adapter == null && fallbackAdapter != null)
      {
        _adapter = fallbackAdapter;
        selectedPath = fallbackPath;
        if (!string.IsNullOrEmpty(preferredAddress))
        {
          _logger.LogWarning("Preferred adapter {PreferredAddress} not found, falling back to {Path}",
            preferredAddress, fallbackPath);
        }
        else
        {
          _logger.LogInformation("Selected Bluetooth adapter at {Path}", fallbackPath);
        }
      }

      if (_adapter == null)
      {
        _logger.LogError("No Bluetooth adapter found.");
        State = BluetoothAdapterState.Error;
        return false;
      }

      // AUD-30/31: from here on, device objects are only accepted under this adapter's path.
      _adapterPath = selectedPath?.ToString();

      // Set powered
      await _adapter.SetAsync("Powered", true);
      if (!string.IsNullOrEmpty(deviceName))
      {
        await _adapter.SetAsync("Alias", deviceName);
      }
      
      await _adapter.SetAsync("DiscoverableTimeout", (uint)0);
      await _adapter.SetAsync("Discoverable", true);
      await _adapter.SetAsync("PairableTimeout", (uint)0);
      await _adapter.SetAsync("Pairable", true);

      // Check for pre-existing device connections before agent registration.
      // Registering an agent can briefly disconnect devices on some BlueZ versions.
      BluetoothDeviceInfo? preExistingDevice = null;
      try
      {
        var existingObjects = await _objectManager!.GetManagedObjectsAsync();
        foreach (var obj in existingObjects)
        {
          if (!obj.Value.ContainsKey(Linux.BluezConstants.DeviceInterface))
          {
            continue;
          }

          // AUD-30: a connection on RotaryPhone's adapter is not ours to wait for.
          if (!AcceptObjectForAdapter(obj.Key, "pre-existing connection check"))
          {
            continue;
          }

          var props = obj.Value[Linux.BluezConstants.DeviceInterface];
          var device = ParseDevice(obj.Key, props);
          if (device.IsConnected)
          {
            preExistingDevice = device;
            _logger.LogInformation(
              "Pre-existing BT connection detected: {Name} ({Address}) at {ObjectPath} — agent registration may briefly disconnect it",
              device.Name, device.Address, obj.Key);
            break;
          }
        }
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Failed to check for pre-existing BT connections");
      }

      // Register a BlueZ Agent to handle pairing requests automatically.
      // Without an agent, pairing fails with "incorrect PIN or passkey" because
      // BlueZ has no one to delegate the pairing decision to.
      await RegisterAgentAsync();

      // If a device was connected before agent registration, poll for its reconnection
      if (preExistingDevice != null)
      {
        _logger.LogInformation("Waiting up to 5s for {Device} to reconnect after agent registration...",
          preExistingDevice.Name);
        for (var i = 0; i < 200; i++) // 200 * 25ms = 5s
        {
          await Task.Delay(25, cancellationToken);
          if (ConnectedDevice != null)
          {
            _logger.LogInformation("Device {Device} reconnected after {Ms}ms",
              preExistingDevice.Name, (i + 1) * 25);
            break;
          }
        }
        if (ConnectedDevice == null)
        {
          _logger.LogWarning("Device {Device} did not reconnect within 5s — reconnection loop will handle it",
            preExistingDevice.Name);
        }
      }

      // Watch for new interfaces (device connects/disconnects). Like InterfacesRemoved below, this
      // fires for every adapter's objects; OnInterfaceAdded filters by _adapterPath (AUD-30).
      _interfacesAddedWatcher = await _objectManager.WatchInterfacesAddedAsync(OnInterfaceAdded);

      // Watch for removed interfaces so devices that BlueZ drops (unpaired, or a
      // discovered-but-unpaired device that ages out of the object tree) are evicted
      // from our in-memory caches and their per-device property watcher is disposed.
      // ⚠ The signal is NOT adapter-scoped — BlueZ emits it for every adapter's objects, including
      // RotaryPhone's hci1. OnInterfaceRemoved filters by _adapterPath (AUD-31).
      _interfacesRemovedWatcher = await _objectManager.WatchInterfacesRemovedAsync(OnInterfaceRemoved);

      // Set up property watchers on all existing devices so we detect
      // reconnections from already-paired phones.
      await WatchExistingDevicesAsync();

      // Attach to any media players/transports that already exist (e.g. phone
      // was connected before radio-api started). Without this, AVRCP metadata
      // updates won't be received until the next InterfacesAdded event.
      await CheckForMediaPlayersAsync();

      // If a device is already connected at startup, hide discoverability
      if (ConnectedDevice != null)
      {
        await SetDiscoverableAsync(false);
      }

      State = BluetoothAdapterState.On;
      StateChanged?.Invoke(this, new BluetoothAdapterStateChangedEventArgs { NewState = State });

      // Plan E: bring up the event-driven PipeWire registry listener. When
      // healthy, it replaces Plan B's periodic pw-cli scrape (the scrape
      // loop is gated on _registryListener.IsHealthy in EnsureRescanLoopRunning).
      // On failure, the scrape path continues to function as fallback.
      StartRegistryListener();

      // Start pipeline health monitor
      _pipelineMonitorCts = new CancellationTokenSource();
      _ = MonitorBtPipelineAsync(_pipelineMonitorCts.Token);

      return true;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to start Bluetooth service");
      State = BluetoothAdapterState.Error;
      return false;
    }
  }

  public async Task StopAsync(CancellationToken cancellationToken = default)
  {
    // Stop pipeline monitor before other cleanup to prevent recovery attempts during shutdown
    _pipelineMonitorCts?.Cancel();
    _pipelineMonitorCts?.Dispose();
    _pipelineMonitorCts = null;

    StopCaptureSubprocess();
    _captureEngine?.Dispose();
    _captureEngine = null;

    if (_adapter != null)
    {
      try
      {
        await _adapter.SetAsync("Powered", false);
        State = BluetoothAdapterState.Off;
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Error stopping Bluetooth adapter");
      }
    }

    _started = false;
  }

  public async Task StartDiscoveryAsync(CancellationToken cancellationToken = default)
  {
    if (_adapter == null || _objectManager == null)
    {
      return;
    }
    try
    {
      await _adapter.StartDiscoveryAsync();
      IsDiscovering = true;
      _metricsCollector?.Increment("bluetooth.discovery_sessions");

      // The InterfacesAdded watcher is set up once in StartAsync and lives until DisposeAsync —
      // StopDiscoveryAsync does NOT dispose it (AUD-41) — so there is nothing to create here, and
      // creating one would double every DeviceConnected/AttachMediaPlayer.

      // Scan for existing players that appeared before discovery started
      await CheckForMediaPlayersAsync();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to start discovery");
    }
  }

  public async Task StopDiscoveryAsync()
  {
    if (_adapter == null)
    {
      return;
    }
    try
    {
      await _adapter.StopDiscoveryAsync();
      IsDiscovering = false;
      // ⛔ Do not dispose _interfacesAddedWatcher here (AUD-41): it is not a discovery watcher.
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to stop discovery");
    }
  }
  
  /// <summary>
  /// Scans BlueZ for existing Device1 objects and sets up property watchers
  /// so that reconnections from already-paired phones are detected even
  /// without an explicit StartDiscoveryAsync call.
  /// </summary>
  private async Task WatchExistingDevicesAsync()
  {
    if (_objectManager == null)
    {
      return;
    }

    try
    {
      var objects = await _objectManager.GetManagedObjectsAsync();
      IngestExistingDevices(objects);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to watch existing Bluetooth devices");
    }
  }

  /// <summary>
  /// Caches and watches the Device1 objects in a GetManagedObjects snapshot. Split out of
  /// <see cref="WatchExistingDevicesAsync"/> so the adapter gate on startup enumeration — the path
  /// the AUD-30 hci1 object arrives by when radio-api starts with RotaryPhone already running — can be
  /// driven without D-Bus.
  /// </summary>
  internal void IngestExistingDevices(IDictionary<ObjectPath, IDictionary<string, IDictionary<string, object>>> objects)
  {
    foreach (var obj in objects)
    {
      if (!obj.Value.ContainsKey(Linux.BluezConstants.DeviceInterface))
      {
        continue;
      }

      // AUD-30: GetManagedObjects returns every adapter's devices; only ours are cached/watched.
      if (!AcceptObjectForAdapter(obj.Key, "device enumeration"))
      {
        continue;
      }

      var props = obj.Value[Linux.BluezConstants.DeviceInterface];
      var device = ParseDevice(obj.Key, props);

      lock (_deviceCache)
      {
        _deviceCache[obj.Key] = device;
      }

      // Watch property changes (Connected, etc.) on this device
      _ = WatchDevicePropertiesAsync(obj.Key);

      if (device.IsConnected)
      {
        _connectionStartTime = DateTime.UtcNow;
        _metricsCollector?.Increment("bluetooth.devices_connected_total");
        _metricsCollector?.Gauge("bluetooth.active_connections", 1);
        _logger.LogInformation("Bluetooth device already connected: {DeviceName} ({Address}) at {ObjectPath}",
          device.Name, device.Address, obj.Key);
        _pipelineRecoveryFailures = 0;
        EnsureRescanLoopRunning();
        DeviceConnected?.Invoke(this, new BluetoothDeviceConnectedEventArgs { Device = device, AlreadyConnected = true });
      }
    }
  }

  /// <summary>
  /// Handles BlueZ's InterfacesAdded signal. ⚠ BlueZ emits it for objects under EVERY adapter —
  /// including RotaryPhone's hci1 — so everything below is gated on the object path being under the
  /// adapter this service selected (AUD-30). A Device1 for our phone under hci1 used to be cached and
  /// watched, and RotaryPhone refusing it there read as our phone disconnecting.
  /// </summary>
  internal void OnInterfaceAdded((ObjectPath objectPath, IDictionary<string, IDictionary<string, object>> interfaces) change)
  {
    var isDeviceScoped =
      change.interfaces.ContainsKey(Linux.BluezConstants.DeviceInterface) ||
      change.interfaces.ContainsKey(Linux.BluezConstants.MediaPlayerInterface) ||
      change.interfaces.ContainsKey(Linux.BluezConstants.MediaTransportInterface);
    if (isDeviceScoped && !AcceptObjectForAdapter(change.objectPath, "InterfacesAdded"))
    {
      return;
    }

    if (change.interfaces.ContainsKey(Linux.BluezConstants.DeviceInterface))
    {
      var props = change.interfaces[Linux.BluezConstants.DeviceInterface];
      var device = ParseDevice(change.objectPath, props);

      lock (_deviceCache)
      {
        _deviceCache[change.objectPath] = device;
      }

      DeviceDiscovered?.Invoke(this, new BluetoothDeviceDiscoveredEventArgs { Device = device });

      if (device.IsConnected)
      {
        _connectionStartTime = DateTime.UtcNow;
        _metricsCollector?.Increment("bluetooth.devices_connected_total");
        _metricsCollector?.Gauge("bluetooth.active_connections", 1);
        _logger.LogInformation("Bluetooth device connected: {DeviceName} ({Address}) at {ObjectPath}",
          device.Name, device.Address, change.objectPath);

        // Hide adapter from other devices while one is connected
        _ = SetDiscoverableAsync(false);

        _pipelineRecoveryFailures = 0;
        EnsureRescanLoopRunning();
        DeviceConnected?.Invoke(this, new BluetoothDeviceConnectedEventArgs { Device = device });
      }

      // Watch property changes on this device for connect/disconnect tracking
      _ = WatchDevicePropertiesAsync(change.objectPath);
    }

    if (change.interfaces.ContainsKey(Linux.BluezConstants.MediaPlayerInterface))
    {
      _ = AttachMediaPlayerAsync(change.objectPath);
    }

    if (change.interfaces.ContainsKey(Linux.BluezConstants.MediaTransportInterface))
    {
      _ = AttachMediaTransportAsync(change.objectPath);
    }
  }

  private async Task WatchDevicePropertiesAsync(ObjectPath devicePath)
  {
    if (_connection == null)
    {
      return;
    }

    // AUD-30: callers already filter; a watcher on another adapter's device is exactly the bug.
    if (!AcceptObjectForAdapter(devicePath, "property watch"))
    {
      return;
    }

    // Prevent duplicate watchers — each fires DeviceConnected independently. Claim the
    // path and capture a generation token identifying this specific subscribe attempt.
    long myGeneration;
    lock (_watchedDevicePaths)
    {
      if (_watchedDevicePaths.ContainsKey(devicePath))
      {
        _logger.LogDebug("Already watching device properties at {Path}, skipping", devicePath);
        return;
      }
      myGeneration = ++_watchGenerationCounter;
      _watchedDevicePaths[devicePath] = myGeneration;
    }

    try
    {
      var device = _connection.CreateProxy<Linux.IDevice1>(
        Linux.BluezConstants.ServiceName, devicePath);

      var watcher = await device.WatchPropertiesAsync(changes =>
      {
        foreach (var prop in changes.Changed)
        {
          if (prop.Key == "Connected" && prop.Value is bool connected)
          {
            OnDeviceConnectedChanged(devicePath, connected);
          }
        }
      });

      // Retain the subscription so it can be disposed on device removal / shutdown.
      // Only store it if THIS attempt still owns the path (its generation is current).
      // If the device was evicted while we were subscribing — or evicted and then
      // re-watched by a newer attempt — the generation won't match, so we dispose this
      // now-orphaned watcher instead of leaking it or clobbering the newer one.
      bool stillMine;
      lock (_watchedDevicePaths)
      {
        stillMine = _watchedDevicePaths.TryGetValue(devicePath, out var gen) && gen == myGeneration;
        if (stillMine)
        {
          _devicePropertyWatchers[devicePath] = watcher;
        }
      }

      if (!stillMine)
      {
        watcher.Dispose();
      }
    }
    catch (Exception ex)
    {
      // Subscription failed — release our claim so a later discovery of the same device
      // can retry instead of being permanently blocked by the dedup guard. Only clear if
      // we still own it; a newer attempt may already have taken the path over.
      lock (_watchedDevicePaths)
      {
        if (_watchedDevicePaths.TryGetValue(devicePath, out var gen) && gen == myGeneration)
        {
          _watchedDevicePaths.Remove(devicePath);
        }
      }
      _logger.LogDebug(ex, "Failed to watch device properties at {Path}", devicePath);
    }
  }

  /// <summary>
  /// Handles a <c>Device1.Connected</c> change for a watched device path. Extracted from the
  /// PropertiesChanged lambda in <see cref="WatchDevicePropertiesAsync"/> so it can be driven without
  /// D-Bus (AUD-30). ⚠ The disconnect branch tears down capture UNCONDITIONALLY — which is why a
  /// device under another adapter must never reach here: RotaryPhone refusing our phone on hci1 flips
  /// that object's Connected to false while the phone is still streaming to us on hci0.
  /// </summary>
  internal void OnDeviceConnectedChanged(ObjectPath devicePath, bool connected)
  {
    // Belt and braces: the cache and the watchers are already adapter-scoped, so a foreign path
    // cannot normally get here. Checked anyway because the consequence of one getting through is a
    // dead stream on a healthy connection.
    if (!AcceptObjectForAdapter(devicePath, "Connected change"))
    {
      return;
    }

    BluetoothDeviceInfo? deviceInfo;
    lock (_deviceCache)
    {
      _deviceCache.TryGetValue(devicePath, out deviceInfo);
    }

    if (deviceInfo == null)
    {
      return;
    }

    // Update cache with new connection state
    var updatedDevice = new BluetoothDeviceInfo
    {
      Address = deviceInfo.Address,
      Name = deviceInfo.Name,
      IsPaired = deviceInfo.IsPaired,
      IsConnected = connected
    };

    lock (_deviceCache)
    {
      _deviceCache[devicePath] = updatedDevice;
    }

    if (connected)
    {
      _reconnectionLoop?.Cancel();
      _lastDisconnectReason = null;
      _connectionStartTime = DateTime.UtcNow;
      _metricsCollector?.Increment("bluetooth.devices_connected_total");
      _metricsCollector?.Gauge("bluetooth.active_connections", 1);
      _logger.LogInformation("Bluetooth device connected: {DeviceName} ({Address}) at {ObjectPath}",
        updatedDevice.Name, updatedDevice.Address, devicePath);

      // Hide adapter from other devices while one is connected
      _ = SetDiscoverableAsync(false);

      _pipelineRecoveryFailures = 0;
      EnsureRescanLoopRunning();
      DeviceConnected?.Invoke(this, new BluetoothDeviceConnectedEventArgs { Device = updatedDevice });
    }
    else
    {
      var wasUserInitiated = _userInitiatedDisconnect;
      _userInitiatedDisconnect = false;

      // Read disconnect reason from mgmt monitor — wait briefly for it since
      // the D-Bus property change may arrive before our poll loop processes the kernel event
      var mgmtReason = _mgmtMonitor?.ConsumeDisconnectReason(updatedDevice.Address)
        ?? BluetoothDisconnectReason.Unknown;

      // If user initiated via our UI, override reason to LocalHost
      if (wasUserInitiated)
      {
        mgmtReason = BluetoothDisconnectReason.LocalHost;
      }

      _lastDisconnectReason = mgmtReason;

      RecordDisconnectionMetrics();
      // AUD-10: a parked capture belongs to the session that just ended; BluetoothAudioSource
      // removes its generator from the mixer on this same event.
      _parkedCapture = null;
      _captureTargetLost = false;
      // A stop on purpose belonged to that session too. The next one may start with no node to
      // acquire, and acquiring was the only other thing that cleared this.
      _captureIntentionallyStopped = false;
      StopCaptureSubprocess();
      StopRescanLoop();
      // Clean up media transport on disconnect
      _transportPropertiesWatcher?.Dispose();
      _transportPropertiesWatcher = null;
      _mediaTransport = null;
      _mediaTransportPath = null;
      DeviceVolume = null;

      _logger.LogInformation(
        "Bluetooth device disconnected: {DeviceName} ({Address}) at {ObjectPath} reason={Reason} (user-initiated: {UserInitiated})",
        updatedDevice.Name, updatedDevice.Address, devicePath, mgmtReason, wasUserInitiated);

      // Re-show adapter so other devices can discover and pair
      _ = SetDiscoverableAsync(true);

      _pipelineRecoveryFailures = 0;
      DeviceDisconnected?.Invoke(this, new BluetoothDeviceDisconnectedEventArgs
      {
        Device = updatedDevice,
        UserInitiated = wasUserInitiated,
        Reason = mgmtReason
      });

      // Start auto-reconnection only for reasons that suggest signal loss
      var shouldReconnect = _options.AutoReconnect && !mgmtReason.ShouldSuppressReconnect();
      if (shouldReconnect)
      {
        _reconnectionLoop?.Dispose();
        _reconnectionLoop = new BluetoothReconnectionLoop(
          _logger, _options,
          (addr, ct) => ConnectAsync(addr, ct),
          () => ConnectedDevice != null,
          _metricsCollector);
        _reconnectionLoop.Start(updatedDevice.Address);
      }
      else if (!wasUserInitiated)
      {
        _logger.LogInformation("Auto-reconnect suppressed: reason={Reason} for {Address}",
          mgmtReason, updatedDevice.Address);
      }
    }
  }

  /// <summary>
  /// Handles BlueZ's InterfacesRemoved signal. BlueZ emits it whenever an object leaves its tree —
  /// for Device1 that includes an unpair, a discovered-but-unpaired device ageing out, and any
  /// removal BlueZ performs for its own reasons — and it emits it for objects under EVERY adapter,
  /// not only ours. ⚠ Until AUD-31 this handler evicted Device1 objects under any adapter, so a
  /// Device1 for our phone disappearing from RotaryPhone's hci1 was logged as our phone being
  /// "removed from BlueZ". Removals are now ignored unless the path is under the selected adapter.
  /// When the Device1 interface itself is removed we evict it from all in-memory tracking so the
  /// caches don't grow unbounded over long uptimes. A plain disconnect does NOT remove Device1 (it
  /// only flips Connected=false), so this leaves paired-but-disconnected devices in the cache —
  /// exactly what we want for reconnects.
  /// </summary>
  internal void OnInterfaceRemoved((ObjectPath objectPath, string[] interfaces) change)
  {
    // AUD-14: a removed MediaPlayer1 at the path we are attached to must release the attachment. This
    // used to fall through to the Device1-only return below, so _mediaPlayer was never cleared: when
    // BlueZ re-added player0 at the same path (ordinary across pause/reconnect cycles), the attach
    // dedup still saw "already attached" and returned before disposing the old properties watcher and
    // before reading the phone's current Status — leaving a watcher on a dead object and a phone that
    // was already playing never reporting it.
    if (Array.IndexOf(change.interfaces, Linux.BluezConstants.MediaPlayerInterface) >= 0)
    {
      DetachMediaPlayer(change.objectPath);
    }

    if (Array.IndexOf(change.interfaces, Linux.BluezConstants.DeviceInterface) < 0)
    {
      return;
    }

    // AUD-31: nothing under another adapter was ever cached by us, so there is nothing to evict.
    if (!AcceptObjectForAdapter(change.objectPath, "InterfacesRemoved"))
    {
      return;
    }

    BluetoothDeviceInfo? removed;
    lock (_deviceCache)
    {
      _deviceCache.TryGetValue(change.objectPath, out removed);
    }

    EvictDevice(change.objectPath);

    if (removed != null)
    {
      _logger.LogInformation(
        "Bluetooth device removed from BlueZ: {DeviceName} ({Address}) at {ObjectPath} — evicted from cache",
        removed.Name, removed.Address, change.objectPath);
    }
  }

  /// <summary>
  /// Releases the media-player attachment if it is for <paramref name="objectPath"/> (AUD-14): disposes
  /// the properties watcher and clears the proxy and path, so the next InterfacesAdded for a player at
  /// that path performs a full attach (new watcher, initial Status/Track read).
  /// </summary>
  private void DetachMediaPlayer(ObjectPath objectPath)
  {
    lock (_mediaPlayerLock)
    {
      if (_mediaPlayerPath != objectPath)
      {
        return;
      }

      _playerPropertiesWatcher?.Dispose();
      _playerPropertiesWatcher = null;
      _mediaPlayer = null;
      _mediaPlayerPath = null;
    }

    _logger.LogInformation("Media player removed from BlueZ at {ObjectPath} — detached", objectPath);
  }

  /// <summary>
  /// Evicts a device from all in-memory tracking: drops its cached info and its "watched"
  /// marker, and disposes its per-device PropertiesChanged subscription. Idempotent and
  /// safe to call for unknown paths. Centralizes teardown so the InterfacesRemoved signal
  /// handler and explicit unpair share identical cleanup.
  /// </summary>
  private void EvictDevice(ObjectPath devicePath)
  {
    IDisposable? watcher = null;
    lock (_watchedDevicePaths)
    {
      _watchedDevicePaths.Remove(devicePath);
      if (_devicePropertyWatchers.Remove(devicePath, out var w))
      {
        watcher = w;
      }
    }

    lock (_deviceCache)
    {
      _deviceCache.Remove(devicePath);
    }

    if (watcher != null)
    {
      try
      {
        watcher.Dispose();
      }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "Disposing device property watcher for {Path} threw", devicePath);
      }
    }
  }

  private void RecordDisconnectionMetrics()
  {
    _metricsCollector?.Increment("bluetooth.devices_disconnected_total");
    _metricsCollector?.Gauge("bluetooth.active_connections", 0);
    if (_connectionStartTime.HasValue)
    {
      var duration = (DateTime.UtcNow - _connectionStartTime.Value).TotalSeconds;
      _metricsCollector?.Gauge("bluetooth.connection_duration_seconds", duration);
      _connectionStartTime = null;
    }
  }

  private BluetoothDeviceInfo ParseDevice(ObjectPath path, IDictionary<string, object> props)
  {
    return new BluetoothDeviceInfo
    {
      Address = props.ContainsKey("Address") ? (string)props["Address"] : "Unknown",
      Name = props.ContainsKey("Name") ? (string)props["Name"] : (props.ContainsKey("Alias") ? (string)props["Alias"] : "Unknown Device"),
      IsPaired = props.ContainsKey("Paired") && (bool)props["Paired"],
      IsConnected = props.ContainsKey("Connected") && (bool)props["Connected"]
    };
  }

  public async Task<bool> PairDeviceAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
    if (_connection == null || _objectManager == null)
    {
      _logger.LogWarning("Cannot pair: Bluetooth service not started");
      return false;
    }

    try
    {
      var devicePath = FindDevicePath(deviceAddress);
      if (devicePath == null)
      {
        _logger.LogWarning("Device {Address} not found for pairing", deviceAddress);
        return false;
      }

      var device = _connection.CreateProxy<Linux.IDevice1>(
        Linux.BluezConstants.ServiceName, devicePath.Value);
      await device.PairAsync();
      _metricsCollector?.Increment("bluetooth.pair_attempts", 1.0,
        new Dictionary<string, string> { { "result", "success" } });
      _logger.LogInformation("Paired with device {Address}", deviceAddress);
      return true;
    }
    catch (Exception ex)
    {
      _metricsCollector?.Increment("bluetooth.pair_attempts", 1.0,
        new Dictionary<string, string> { { "result", "failure" } });
      _logger.LogError(ex, "Failed to pair with device {Address}", deviceAddress);
      return false;
    }
  }

  public async Task<bool> UnpairDeviceAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
    if (_connection == null || _adapter == null)
    {
      _logger.LogWarning("Cannot unpair: Bluetooth service not started");
      return false;
    }

    try
    {
      var devicePath = FindDevicePath(deviceAddress);
      if (devicePath == null)
      {
        _logger.LogWarning("Device {Address} not found for unpairing", deviceAddress);
        return false;
      }

      await _adapter.RemoveDeviceAsync(devicePath.Value);
      // Evict from all caches and dispose the per-device property watcher. BlueZ also
      // fires InterfacesRemoved for this path, but doing it here makes cleanup immediate
      // and deterministic (EvictDevice is idempotent, so the signal is a harmless no-op).
      EvictDevice(devicePath.Value);
      _logger.LogInformation("Unpaired device {Address}", deviceAddress);
      return true;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to unpair device {Address}", deviceAddress);
      return false;
    }
  }

  public Task<bool> AcceptConnectionAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
    // BlueZ handles incoming connections automatically if Pairable is true
    return Task.FromResult(true);
  }

  public async Task<bool> ConnectAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
    if (_connection == null)
    {
      _logger.LogWarning("Cannot connect: Bluetooth service not started");
      return false;
    }

    try
    {
      var devicePath = FindDevicePath(deviceAddress);
      if (devicePath == null)
      {
        _logger.LogWarning("Device {Address} not found for connection", deviceAddress);
        return false;
      }

      var device = _connection.CreateProxy<Linux.IDevice1>(
        Linux.BluezConstants.ServiceName, devicePath.Value);

      // BlueZ Connect() blocks for 30-60s when device is unreachable.
      // Use a 15s timeout so the reconnection backoff loop can progress.
      using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
      timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

      await device.ConnectAsync().WaitAsync(timeoutCts.Token);
      _logger.LogInformation("Initiated connection to device {Address}", deviceAddress);
      return true;
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
      _logger.LogDebug("Connect to {Address} timed out after 15s", deviceAddress);
      return false;
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Failed to connect to device {Address}", deviceAddress);
      return false;
    }
  }

  public async Task DisconnectAsync(CancellationToken cancellationToken = default)
  {
    var connected = ConnectedDevice;
    if (connected == null || _connection == null)
    {
      return;
    }

    _userInitiatedDisconnect = true;
    _reconnectionLoop?.Cancel();

    try
    {
      var devicePath = FindDevicePath(connected.Address);
      if (devicePath != null)
      {
        var device = _connection.CreateProxy<Linux.IDevice1>(
          Linux.BluezConstants.ServiceName, devicePath.Value);
        await device.DisconnectAsync();
        _logger.LogInformation("Disconnected device {DeviceName} ({Address})",
          connected.Name, connected.Address);
      }
    }
    catch (Exception ex)
    {
      _userInitiatedDisconnect = false; // reset on failure to prevent suppressing future reconnects
      _logger.LogError(ex, "Failed to disconnect device {Address}", connected.Address);
    }
  }

  public async Task DisconnectAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
    if (_connection == null)
    {
      return;
    }

    // Only suppress auto-reconnect when disconnecting the active device.
    // Disconnecting a paired-but-not-active device won't fire a Connected
    // property-change event, so the flag would never be consumed/reset —
    // permanently suppressing auto-reconnect.
    var isActiveDevice = ConnectedDevice?.Address?.Equals(deviceAddress, StringComparison.OrdinalIgnoreCase) == true;
    if (isActiveDevice)
    {
      _userInitiatedDisconnect = true;
      _reconnectionLoop?.Cancel();
    }

    try
    {
      var devicePath = FindDevicePath(deviceAddress);
      if (devicePath != null)
      {
        var device = _connection.CreateProxy<Linux.IDevice1>(
          Linux.BluezConstants.ServiceName, devicePath.Value);
        await device.DisconnectAsync();
        _logger.LogInformation("Disconnected device {Address}", deviceAddress);
      }
    }
    catch (Exception ex)
    {
      if (isActiveDevice)
      {
        _userInitiatedDisconnect = false; // reset on failure to prevent suppressing future reconnects
      }
      _logger.LogError(ex, "Failed to disconnect device {Address}", deviceAddress);
    }
  }

  private ObjectPath? FindDevicePath(string deviceAddress)
  {
    var normalizedAddress = deviceAddress.Replace(":", "_").ToUpperInvariant();
    lock (_deviceCache)
    {
      foreach (var kvp in _deviceCache)
      {
        if (kvp.Value.Address.Replace(":", "_").Equals(normalizedAddress, StringComparison.OrdinalIgnoreCase)
          || kvp.Value.Address.Equals(deviceAddress, StringComparison.OrdinalIgnoreCase))
        {
          return kvp.Key;
        }
      }
    }
    return null;
  }

  public async Task<object?> GetAudioCaptureDeviceAsync(CancellationToken cancellationToken = default)
  {
    // Clear the intentional-stop flag — someone is requesting capture again
    _captureIntentionallyStopped = false;
    _captureTargetLost = false;

    var connected = ConnectedDevice;
    if (connected == null)
    {
      _logger.LogWarning("No connected Bluetooth device — cannot create audio capture");
      return null;
    }

    // If native stream or capture subprocess is already running, return cached generator
    if (_nativeStream != null && _activeGenerator != null)
    {
      _logger.LogDebug("Returning existing capture generator (native stream)");
      return _activeGenerator;
    }
    if (_captureProcess != null && !_captureProcess.HasExited && _activeGenerator != null)
    {
      _logger.LogDebug("Returning existing capture generator (PID {Pid})", _captureProcess.Id);
      return _activeGenerator;
    }

    // Wait for any concurrent search to complete (with timeout instead of zero-wait).
    // Multiple callers race here: TryAcquireAudioCaptureAsync (from DeviceConnected event)
    // and InitializeAsync (from auto-switch). Second caller should wait and get cached result.
    if (!await _captureDeviceLock.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
    {
      _logger.LogWarning("Timeout waiting for capture device lock");
      return null;
    }

    try
    {
      // Re-check after acquiring lock — another caller may have completed
      if (_nativeStream != null && _activeGenerator != null)
      {
        _logger.LogDebug("Capture already active after lock wait (native stream)");
        return _activeGenerator;
      }
      if (_captureProcess != null && !_captureProcess.HasExited && _activeGenerator != null)
      {
        _logger.LogDebug("Capture already active after lock wait (PID {Pid})", _captureProcess.Id);
        return _activeGenerator;
      }

      return await SearchForCaptureDeviceAsync(connected, cancellationToken);
    }
    finally
    {
      _captureDeviceLock.Release();
    }
  }

  private async Task<object?> SearchForCaptureDeviceAsync(
    BluetoothDeviceInfo connected, CancellationToken cancellationToken)
  {
    // A fresh acquisition supersedes any parked capture (AUD-10): it builds a NEW generator, and
    // the parked one is abandoned. The asker routes the new one, except for BluetoothAutoSwitchService's
    // bind ahead of a switch: there it is read from here by the source that switch starts, provided that
    // source holds no older capture of its own.
    _parkedCapture = null;

    // Cleanup previous capture
    StopCaptureSubprocess();
    _captureEngine?.Dispose();
    _captureEngine = null;

    if (_playbackService == null)
    {
      _logger.LogError("SoundFlowPlaybackService not available — cannot create BT capture bridge");
      return null;
    }

    var engine = _playbackService.GetUnderlyingEngine();
    var format = _playbackService.GetAudioFormat();
    if (engine == null)
    {
      _logger.LogError("SoundFlow engine not available — cannot create BT capture bridge");
      return null;
    }

    // Use pw-record to capture directly from the PipeWire bluez input node.
    // PipeWire creates a node named "bluez_input.<ADDRESS>.<N>" when a BT A2DP
    // source connects. pw-record --target captures from it directly — no ALSA
    // bridge, .asoundrc, or null sink configuration needed.
    const int maxRetries = 20;
    const int retryDelayMs = 1000;

    for (var attempt = 1; attempt <= maxRetries; attempt++)
    {
      cancellationToken.ThrowIfCancellationRequested();

      if (ConnectedDevice == null)
      {
        _logger.LogWarning("Bluetooth device disconnected during capture device polling");
        return null;
      }

      try
      {
        // Find the PipeWire node name for this BT device
        var (nodeName, nodeId, nodeSerial) = await FindPipeWireBluetoothNodeAsync(connected.Address, cancellationToken);
        if (nodeName == null)
        {
          _logger.LogDebug("PipeWire BT node not found for {Address} (attempt {Attempt}/{Max})",
            connected.Address, attempt, maxRetries);
          if (attempt < maxRetries)
          {
            await Task.Delay(retryDelayMs, cancellationToken);
          }
          continue;
        }

        _logger.LogInformation("Found PipeWire BT node: {Node} (id={NodeId}, serial={Serial}, attempt {Attempt})",
          nodeName, nodeId, nodeSerial, attempt);

        var generator = new BufferedSoundGenerator<float>(
          engine, format, _logger, maxBufferSeconds: 4.0f,
          metricsCollector: _metricsCollector,
          // Path D: when the libsamplerate resampler is doing the work,
          // disable the legacy CompensateClockDrift hook to avoid
          // double-correcting the clock skew.
          disableDriftCompensation: _options.UseInputResampler);

        // AUD-15: hold playback until real audio fills the target, instead of a silence pre-fill that the
        // mixer drains while the stream is still connecting.
        if (_options.CaptureTargetBufferMs > 0)
        {
          generator.ConfigurePriming(_options.CaptureTargetBufferMs / 1000f);
        }

        StartCaptureSubprocess(generator, format, nodeName, nodeSerial);

        // Give the stream a moment to connect
        await Task.Delay(500, cancellationToken);

        // Check if native stream or fallback process is running
        var isRunning = _nativeStream != null ||
          (_captureProcess != null && !_captureProcess.HasExited);

        if (isRunning)
        {
          _logger.LogInformation(
            "BT capture running (attempt {Attempt}/{Max}, mode={Mode}, target {Node})",
            attempt, maxRetries,
            _nativeStream != null ? "native" : "pw-record",
            nodeName);
          _activeGenerator = generator;
          _activeNodeName = nodeName;

          SchedulePostBindMaintenance(nodeName, nodeId, connected.Address, _nativeStream);

          return generator;
        }

        // Capture failed immediately
        _logger.LogDebug("Capture exited early (attempt {Attempt}/{Max})", attempt, maxRetries);
        StopCaptureSubprocess();
      }
      catch (OperationCanceledException) { throw; }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "BT capture attempt {Attempt} failed", attempt);
      }

      if (attempt < maxRetries)
      {
        await Task.Delay(retryDelayMs, cancellationToken);
      }
    }

    _logger.LogWarning("BT capture device not accessible after {MaxRetries} attempts", maxRetries);
    _metricsCollector?.Increment("bluetooth.audio_capture_errors");
    return null;
  }

  /// <summary>
  /// Deferred work after a capture binds: disconnect WirePlumber's auto-links from the BT node,
  /// normalize its volume, (pw-record fallback) link it explicitly, and (native stream) audit what
  /// the stream is actually attached to. Runs once, 1500 ms after the bind, cancelled if the capture
  /// is torn down first. Shared by the initial acquisition and by the AUD-10 re-bind.
  /// </summary>
  /// <param name="nodeName">The BT node's <c>node.name</c>.</param>
  /// <param name="nodeId">The BT node's registry global id — <c>wpctl set-volume</c> takes an id.</param>
  /// <param name="deviceAddress">The connected device's address.</param>
  /// <param name="boundStream">The native stream just started, or null for the pw-record fallback.</param>
  private void SchedulePostBindMaintenance(
    string nodeName, int nodeId, string deviceAddress, IBtCaptureStream? boundStream)
  {
    if (PostBindMaintenanceOverride != null)
    {
      PostBindMaintenanceOverride(nodeName, nodeId, deviceAddress);
      return;
    }

    var cts = _captureCts;
    if (cts == null)
    {
      return;
    }
    var captureCt = cts.Token;

    _ = Task.Run(async () =>
    {
      try
      {
        await Task.Delay(1500, captureCt);

        // Disconnect PipeWire/WirePlumber auto-links from
        // bluez_input → default sink. Without this, BT audio
        // plays through both our pipeline AND directly to
        // speakers, causing an out-of-sync duplicate.
        DisconnectPipeWireBtAutoLinks(nodeName);

        // Override PipeWire's AVRCP-managed node volume to 1.0.
        // PipeWire's bluez5 module applies cubic mapping from phone
        // AVRCP volume, making BT audio ~30% quieter than other sources.
        // We normalize the capture level here and control volume via
        // our own master volume and per-source gain instead.
        NormalizeBtNodeVolume(nodeId);

        // For fallback pw-record mode, also do link management
        if (_nativeStream == null && _captureProcess != null)
        {
          LinkPipeWireRecordToBtNode(nodeName);
        }
        else if (boundStream != null && ReferenceEquals(_nativeStream, boundStream))
        {
          // AUD-11: verify what we ACTUALLY got, not what we asked for. Only meaningful for the
          // native stream — the pw-record fallback runs with node.autoconnect=false and does its
          // own explicit re-link above.
          var wrongPeers = AuditCaptureStreamPeer(nodeName);
          if (wrongPeers != null)
          {
            EnqueueRegistryWork(
              () => TearDownAndParkAsync(
                deviceAddress, CaptureTargetLostReason.WrongPeerBound, wrongPeers, boundStream),
              "wrong-peer teardown");
          }
        }
      }
      catch (OperationCanceledException) { }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "Deferred link setup failed for node {NodeId}", nodeId);
      }
    }, captureCt);
  }

  /// <summary>
  /// Queries PipeWire for a bluez_input node matching the given BT address.
  /// Returns (nodeName, pipeWireId) or (null, 0) if not found.
  /// </summary>
  private async Task<(string? NodeName, int PipeWireId, int PipeWireSerial)> FindPipeWireBluetoothNodeAsync(
    string btAddress, CancellationToken cancellationToken)
  {
    // PipeWire names use underscores: "D4:3A:2C:64:87:9E" → "D4_3A_2C_64_87_9E"
    var addressUnderscored = btAddress.Replace(':', '_');
    var prefix = $"bluez_input.{addressUnderscored}";

    try
    {
      var output = await RunPwCliListNodesAsync(cancellationToken);
      if (output == null)
      {
        return (null, 0, 0);
      }

      var result = ParsePwCliOutputForBtNode(output, prefix);

      if (result.NodeName == null)
      {
        _logger.LogDebug("pw-cli returned {Lines} lines but no node matching {Prefix}",
          output.Split('\n').Length, prefix);
      }

      return result;
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to query PipeWire for BT node");
    }

    return (null, 0, 0);
  }

  /// <summary>
  /// Runs `pw-cli list-objects` and returns the stdout payload, or null on failure.
  /// Shared by the probe (<see cref="IsCaptureNodeAvailableAsync"/>) and the full
  /// acquisition path (<see cref="FindPipeWireBluetoothNodeAsync"/>).
  /// </summary>
  private async Task<string?> RunPwCliListNodesAsync(CancellationToken cancellationToken)
  {
    var psi = new ProcessStartInfo
    {
      FileName = "pw-cli",
      Arguments = "list-objects",
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true
    };

    using var process = Process.Start(psi);
    if (process == null)
    {
      _logger.LogWarning("Failed to start pw-cli process");
      return null;
    }

    var (output, stderr) = await ReadToExitAsync(process, cancellationToken);

    if (process.ExitCode != 0 || output.Length == 0)
    {
      _logger.LogDebug("pw-cli exit={ExitCode}, stdout={StdoutLen}b, stderr={Stderr}",
        process.ExitCode, output.Length,
        stderr.Length > 200 ? stderr[..200] : stderr.TrimEnd());
      return null;
    }

    return output;
  }

  /// <summary>
  /// Reads a redirected process to completion. Cancelling ends the process as well: disposing a
  /// <see cref="Process"/> only releases the managed handle.
  /// </summary>
  internal static async Task<(string Stdout, string Stderr)> ReadToExitAsync(
    Process process, CancellationToken cancellationToken)
  {
    try
    {
      var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
      var stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
      await process.WaitForExitAsync(cancellationToken);
      return (stdout, stderr);
    }
    catch (OperationCanceledException)
    {
      try
      {
        process.Kill();
      }
      catch (Exception)
      {
        // Best effort: a failed kill must not replace the cancellation the caller is waiting for.
      }
      throw;
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// ⚠ Reads <c>UUIDs</c> and deliberately not <c>ServicesResolved</c>. Measured on the box
  /// 2026-11-06: the Pixel, connected and bonded, read <c>Connected: true</c> and
  /// <c>ServicesResolved: false</c>, so a gate on that property would never open for it. <c>UUIDs</c>
  /// is stored with the bond and held the A2DP Source entry at that moment. Only devices under our
  /// adapter are found here: <see cref="_deviceCache"/> holds nothing from RotaryPhone's hci1 (AUD-30).
  /// </remarks>
  public async Task<bool> IsAudioSourceDeviceAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
    var devicePath = FindDevicePath(deviceAddress);
    if (_connection == null || devicePath == null)
    {
      return false;
    }

    try
    {
      var device = _connection.CreateProxy<Linux.IDevice1>(Linux.BluezConstants.ServiceName, devicePath.Value);
      return HasA2dpSourceProfile(await device.GetAsync<string[]>("UUIDs").WaitAsync(cancellationToken));
    }
    catch (OperationCanceledException) { throw; }
    catch (Exception ex)
    {
      // "Not known to": the caller then waits for the node, which proves it instead.
      _logger.LogDebug(ex, "Could not read the services of {Address}", deviceAddress);
      return false;
    }
  }

  /// <summary>Whether a Device1 <c>UUIDs</c> list includes A2DP Source.</summary>
  internal static bool HasA2dpSourceProfile(IEnumerable<string> uuids) =>
    uuids.Contains(Linux.BluezConstants.A2dpSourceUuid, StringComparer.OrdinalIgnoreCase);

  /// <summary>
  /// Probes whether a PipeWire bluez_input source node exists for the given BT address.
  /// Pure probe — does NOT acquire the capture. Returns false on transient errors (treated
  /// as not-available so the caller falls through to the deferred event subscription).
  /// </summary>
  public async Task<bool> IsCaptureNodeAvailableAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
    var prefix = $"bluez_input.{deviceAddress.Replace(':', '_')}";
    try
    {
      var output = await RunPwCliListNodesAsync(cancellationToken);
      if (output == null)
      {
        return false;
      }

      var (nodeName, _, _) = ParsePwCliOutputForBtNode(output, prefix);
      return nodeName != null;
    }
    catch (OperationCanceledException) { throw; }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "IsCaptureNodeAvailableAsync probe failed (treating as not-available)");
      return false;
    }
  }

  /// <summary>
  /// Plan E: brings up the event-driven PipeWire registry listener. Wires its
  /// NodeAppeared/NodeDisappeared events into CaptureNodeAvailable so existing
  /// consumers (BluetoothAudioSource autoswitch gate) see the same event
  /// contract regardless of which detection path produced it.
  ///
  /// If the listener fails to start (missing libpw_helper.so symbol, no
  /// PipeWire daemon, ...), IsHealthy stays false and EnsureRescanLoopRunning
  /// falls back to the Plan B periodic pw-cli scrape.
  /// </summary>
  private void StartRegistryListener()
  {
    if (_registryListener != null)
    {
      return;
    }
    try
    {
      _registryListener = new PipeWireRegistryListener(_logger);
      _registryListener.NodeAppeared += OnRegistryNodeAppeared;
      _registryListener.NodeDisappeared += OnRegistryNodeDisappeared;
      _registryListener.Start();

      if (_registryListener.IsHealthy)
      {
        _logger.LogInformation(
          "PW registry listener active — Plan B periodic re-scan disabled");
      }
      else
      {
        _logger.LogWarning(
          "PW registry listener unhealthy — falling back to Plan B periodic re-scan loop");
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to start PipeWireRegistryListener — fallback scrape will be used");
      _registryListener = null;
    }
  }

  /// <summary>
  /// Handler for <see cref="PipeWireRegistryListener.NodeAppeared"/>. Surfaces
  /// the appearance as <see cref="CaptureNodeAvailable"/> for its consumers (the Plan B
  /// autoswitch gate, and BluetoothAudioSource when it is active with no capture),
  /// then queues the AUD-10 re-bind of a parked capture.
  /// </summary>
  /// <remarks>
  /// ⚠ AUD-10 §1.2: this used to publish the registry global id as <c>PipeWireSerial</c>, under a
  /// comment asserting that the id "doubles as the object.serial". On the appliance it does not —
  /// our own log shows id=76 / serial=58968 for the same node — and it was latent only because the
  /// registry filter never matched a real node name, so this handler had never run. It now
  /// publishes <see cref="BtNodeRegistryEventArgs.ObjectSerial"/>, which the listener read from
  /// the global's own <c>object.serial</c> property.
  ///
  /// Fires on the PipeWire registry thread loop. It does nothing heavy here: the re-bind is queued
  /// (<see cref="EnqueueRegistryWork"/>) and runs on the thread pool.
  /// </remarks>
  internal void OnRegistryNodeAppeared(object? sender, BtNodeRegistryEventArgs e)
  {
    var appearedAt = Stopwatch.GetTimestamp();
    lock (_knownNodesLock)
    {
      _knownNodeAddresses.Add(e.DeviceAddress);
      if (e.ObjectSerial != 0)
      {
        _liveBtNodes[e.Id] = (e.DeviceAddress, e.ObjectSerial, e.NodeName);
      }
    }
    _metricsCollector?.Increment("bluetooth.capture_node_appeared_total");
    _logger.LogInformation(
      "PW capture node appeared for {Address} (registry id={Id}, serial={Serial}, name={Node})",
      e.DeviceAddress, e.Id, e.ObjectSerial, e.NodeName);
    CaptureNodeAvailable?.Invoke(this, new CaptureNodeAvailableEventArgs
    {
      DeviceAddress = e.DeviceAddress,
      PipeWireSerial = (int)e.ObjectSerial,
    });

    // Always queued, never pre-filtered here: the park for the node this one replaces may be queued
    // just ahead of it and not have run yet, so "nothing is parked" is not knowable on this thread.
    // The queued item's own first check is lock-free, so the common case (nothing parked) costs one
    // thread-pool hop.
    var address = e.DeviceAddress;
    var serial = e.ObjectSerial;
    var nodeName = e.NodeName;
    var registryId = (int)e.Id;
    EnqueueRegistryWork(
      () => RebindParkedCaptureAsync(address, serial, nodeName, registryId, appearedAt, "NodeAppeared"),
      "node-appeared re-bind");
  }

  /// <summary>
  /// Handler for <see cref="PipeWireRegistryListener.NodeDisappeared"/>. Queues the AUD-11
  /// teardown-and-park of the capture stream bound to that node.
  /// </summary>
  /// <remarks>
  /// ⚠ AUD-11: this was informational + metric-only, and that is why the wrong-jack defect was
  /// silent. When the bluez_input node goes away, <c>radio-bt-stream</c> did not fail — PipeWire
  /// re-linked it to the DEFAULT source and it kept recording an unplugged jack, [active], with
  /// every downstream indicator green (measured at 1 Hz on 2026-09-25: node gone 11:29:31.9,
  /// stream on alsa_input 11:29:34.1). node.dont-reconnect (PipeWireNativeStream.BuildStreamProperties)
  /// is expected to stop that at the PipeWire layer; this handler is the independent guard, because
  /// whether the property is honoured is the session manager's decision and not ours.
  ///
  /// ⭐ Tearing the stream down is a SAFETY property, not tidiness. While a pw_stream with
  /// node.autoconnect exists, PipeWire may bind it to something. The only state in which the wrong
  /// jack is impossible is the state where there is no stream.
  ///
  /// ⚠ AUD-10: this can now fire on every pause (PipeWire destroys the A2DP node when the transport
  /// goes idle), not rarely. So the teardown is cheap and logs nothing above Information. ⚠ Not every
  /// connection does: on 2026-11-06 one transport stayed active through pauses, so its node stayed.
  ///
  /// ⚠ Re-acquisition is NOT started from here, and the retry loop is NOT kicked — the node
  /// genuinely is gone, and asking 20 more times does not change that
  /// (project memory: project_autoswitch_bt_bug.md). It is event-driven: the node PipeWire
  /// recreates on resume arrives through <see cref="OnRegistryNodeAppeared"/>, which re-binds the
  /// parked generator (<see cref="RebindParkedCaptureAsync"/>). ⚠ The path an earlier plan named for
  /// this — NodeAppeared → CaptureNodeAvailable → BluetoothAutoSwitchService — does NOT re-arm it:
  /// that service only acts after a connect, and only when Bluetooth is NOT already the active
  /// source (BluetoothAutoSwitchService.SwitchIfStillNeededAsync). On a resume it already is.
  /// </remarks>
  internal void OnRegistryNodeDisappeared(object? sender, BtNodeRegistryEventArgs e)
  {
    lock (_knownNodesLock)
    {
      _knownNodeAddresses.Remove(e.DeviceAddress);
      _liveBtNodes.Remove(e.Id);
    }
    _metricsCollector?.Increment("bluetooth.capture_node_disappeared_total");
    _logger.LogInformation(
      "PW registry: BT node disappeared id={Id} serial={Serial} address={Address}",
      e.Id, e.ObjectSerial, e.DeviceAddress);

    var address = e.DeviceAddress;
    var serial = e.ObjectSerial;
    EnqueueRegistryWork(
      () => TearDownAndParkAsync(address, CaptureTargetLostReason.NodeRemoved, null, null, serial),
      "node-removed teardown");
  }

  /// <summary>
  /// A BT capture node currently in the registry for <paramref name="deviceAddress"/> whose serial is
  /// not <paramref name="excludeSerial"/>, or null. Reads <see cref="_liveBtNodes"/>.
  /// </summary>
  private (uint Id, uint Serial, string NodeName)? FindLiveBtNode(string deviceAddress, uint excludeSerial)
  {
    lock (_knownNodesLock)
    {
      foreach (var (id, node) in _liveBtNodes)
      {
        if (node.Serial != excludeSerial
          && string.Equals(node.Address, deviceAddress, StringComparison.OrdinalIgnoreCase))
        {
          return (id, node.Serial, node.NodeName);
        }
      }
    }
    return null;
  }

  /// <summary>
  /// Chains capture work triggered by a registry event (or by the peer audit) onto a single
  /// ordered queue that runs on the thread pool. See <see cref="_registryWorkTail"/>.
  /// </summary>
  private void EnqueueRegistryWork(Func<Task> work, string what)
  {
    lock (_registryWorkLock)
    {
      _registryWorkTail = _registryWorkTail.ContinueWith(
        async _ =>
        {
          try
          {
            await work().ConfigureAwait(false);
          }
          catch (Exception ex)
          {
            _logger.LogWarning(ex, "BT capture registry work failed ({What})", what);
          }
        },
        CancellationToken.None,
        TaskContinuationOptions.DenyChildAttach,
        TaskScheduler.Default).Unwrap();
    }
  }

  /// <summary>
  /// Completes when every registry-triggered capture work item queued so far has run. A
  /// rendezvous for tests (CLAUDE.md § Test Timing — synchronise on the observation, never on a
  /// delay); production code never waits on it.
  /// </summary>
  internal Task WhenRegistryWorkIdleAsync()
  {
    lock (_registryWorkLock)
    {
      return _registryWorkTail;
    }
  }

  /// <summary>
  /// Decides whether a registry removal must tear down the running capture. Pure, for testability
  /// (plan AUD-11 §4.4 option 1) — the risk in this predicate is a too-broad match killing healthy
  /// playback on a removal that was not ours.
  /// </summary>
  /// <param name="connectedAddress">The connected device's address, or null if none.</param>
  /// <param name="removedAddress">The address carried by the removed node.</param>
  /// <param name="nativeStreamRunning">Whether a native capture stream currently exists.</param>
  internal static bool ShouldTearDownForRemovedNode(
    string? connectedAddress, string removedAddress, bool nativeStreamRunning)
  {
    // PipeWire node names are upper-case; BlueZ addresses can arrive mixed-case.
    return nativeStreamRunning
      && connectedAddress != null
      && string.Equals(connectedAddress, removedAddress, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>
  /// Tears down the native capture stream for <paramref name="deviceAddress"/> and parks its
  /// generator so <see cref="RebindParkedCaptureAsync"/> can feed it from the node's replacement.
  /// </summary>
  /// <param name="deviceAddress">The device whose node was lost.</param>
  /// <param name="reason">Why.</param>
  /// <param name="boundPeers">For <see cref="CaptureTargetLostReason.WrongPeerBound"/>, what the stream was really on.</param>
  /// <param name="expectedStream">
  /// When non-null, tear down only if this is still the current stream — the audit that found a
  /// wrong peer must not tear down a stream that has since been re-bound.
  /// </param>
  /// <param name="removedSerial">
  /// For <see cref="CaptureTargetLostReason.NodeRemoved"/>: the removed node's <c>object.serial</c>, or
  /// 0 if unknown. When known, the stream is torn down only if it is bound to THAT serial — a late
  /// removal of a node we already moved off must not kill the stream bound to its replacement, and a
  /// removal of another node for the same MAC must not kill a healthy one.
  /// </param>
  internal async Task TearDownAndParkAsync(
    string deviceAddress, CaptureTargetLostReason reason, string? boundPeers,
    IBtCaptureStream? expectedStream, uint removedSerial = 0)
  {
    if (!await _captureDeviceLock.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false))
    {
      _logger.LogWarning(
        "BT capture: could not take the capture lock to tear down {Address}'s stream ({Reason}); "
        + "the stream may still be linked to another source. See AUD-11.",
        deviceAddress, reason);
      return;
    }

    ParkedCapture? parkedNow = null;
    try
    {
      var stream = _nativeStream;
      if (expectedStream != null && !ReferenceEquals(stream, expectedStream))
      {
        return;
      }
      if (!ShouldTearDownForRemovedNode(ConnectedDevice?.Address, deviceAddress, stream != null))
      {
        return;
      }
      if (removedSerial != 0 && stream!.TargetNodeSerial != removedSerial)
      {
        return;
      }

      var generator = _activeGenerator as BufferedSoundGenerator<float>;
      var format = _activeCaptureFormat;
      _captureTargetLost = true;
      _parkedCapture = generator != null && format != null
        ? new ParkedCapture(deviceAddress, generator, format.Value, reason, Stopwatch.GetTimestamp())
        : null;
      parkedNow = _parkedCapture;
      if (generator != null)
      {
        // The generator stays in the mixer and will be pulled dry for the whole pause; that is
        // expected, so its underrun Warning is suppressed until the re-bind (H1 of the pre-merge
        // review: otherwise one journald Warning per second of pause).
        generator.ProducerParked = true;
      }

      if (reason == CaptureTargetLostReason.NodeRemoved)
      {
        // The node is gone, so it has no links left to disconnect: skip the pw-link subprocess
        // StopCaptureSubprocess would otherwise spawn. This runs on every pause.
        _activeNodeName = null;
      }
      StopCaptureSubprocess();

      _metricsCollector?.Increment("bluetooth.capture_target_lost_total");
      // Information, not Warning (plan AUD-10 Task D amendment 1): with the registry listener
      // working, this is what every pause on the handset looks like. The Warning a person needs
      // is the re-bind line, and the WrongPeerBound case already warned in the audit.
      _logger.LogInformation(
        "BT capture target lost ({Reason}) for {Address}: stream torn down and parked "
        + "(generator {Parked}) rather than left for PipeWire to re-link to another source. "
        + "See AUD-10/AUD-11.",
        reason, deviceAddress, _parkedCapture != null ? "kept for re-bind" : "none to keep");
    }
    finally
    {
      _captureDeviceLock.Release();
    }

    try
    {
      CaptureTargetLost?.Invoke(this, new CaptureTargetLostEventArgs
      {
        DeviceAddress = deviceAddress,
        Reason = reason,
        BoundPeerNodeName = boundPeers,
      });
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "CaptureTargetLost subscriber threw");
    }

    // AUD-10: if the replacement node appeared BEFORE this one was removed, its NodeAppeared already
    // ran, found the old stream still bound, and did nothing — and no second NodeAppeared will come.
    // Bind to it now rather than leaving the 30 s monitor probe to find it after the ~4 s the
    // unlinked node lives. (Nothing live yet is the common case: the replacement arrives on resume.)
    if (parkedNow != null && reason == CaptureTargetLostReason.NodeRemoved)
    {
      var replacement = FindLiveBtNode(deviceAddress, removedSerial);
      if (replacement is { } r)
      {
        await RebindParkedCaptureAsync(
          deviceAddress, r.Serial, r.NodeName, (int)r.Id, Stopwatch.GetTimestamp(),
          "replacement already present at park").ConfigureAwait(false);
      }
    }
  }

  /// <summary>
  /// AUD-10 Task C — re-binds a PARKED capture to a node that has (re)appeared for the same device,
  /// by starting a new native stream against the node's <c>object.serial</c> and feeding it into the
  /// parked generator, which BluetoothAudioSource still has in the mixer.
  /// </summary>
  /// <remarks>
  /// ⭐ MEASURED: PipeWire recreates the A2DP node on resume under the same name and a NEW serial
  /// (58968 → 59112), and when nothing bound it the transport fell back to idle ~4 s later and the
  /// phone gave up. ⚠ EXPECTED, NOT MEASURED: that PipeWire re-acquires the BlueZ transport when
  /// something links the recreated node, so binding it here is what brings audio back. That rests on
  /// PipeWire source (spa/plugins/bluez5/media-source.c:689-709 @ 1.0.7) and is unverified until the
  /// box session (plan AUD-10 §5.1 step 3, §7) — if the stream links but the transport sticks at
  /// `pending`, this method is necessary but not sufficient. Nothing else re-arms a parked capture:
  /// BluetoothAutoSwitchService ignores an already-active BT source.
  ///
  /// ⚠ Deliberately NOT routed through <see cref="SearchForCaptureDeviceAsync"/>: that scrapes pw-cli
  /// and waits between attempts, builds a NEW generator nothing would route, and the whole budget is
  /// ~4 s. The serial comes straight from the registry event (or one probe).
  ///
  /// ⚠ Idempotent. The registry event, the pipeline monitor's probe, the connect path and
  /// BluetoothAudioSource's stall recovery can all try to start capture. Everything is decided under
  /// <see cref="_captureDeviceLock"/>, and this is a no-op when any stream already exists, when nothing
  /// is parked, when capture was intentionally stopped, or when the node is for another device.
  ///
  /// ⚠ Logs ONE Warning per re-bind with the latency since the node appeared — LOG-11 keeps
  /// Information out of radio-api's journal, and this latency is the number the box session measures.
  /// </remarks>
  /// <returns>True if a stream was started.</returns>
  internal async Task<bool> RebindParkedCaptureAsync(
    string deviceAddress, uint objectSerial, string nodeName, int registryId,
    long appearedAtTimestamp, string trigger)
  {
    if (objectSerial == 0 || _parkedCapture == null)
    {
      return false;
    }

    if (!await _captureDeviceLock.WaitAsync(RebindLockWait).ConfigureAwait(false))
    {
      _logger.LogWarning(
        "BT capture re-bind for {Node} (serial {Serial}) abandoned: the capture lock stayed busy for "
        + "{Wait} ms, longer than the recreated node lives. See AUD-10.",
        nodeName, objectSerial, (int)RebindLockWait.TotalMilliseconds);
      return false;
    }

    IBtCaptureStream? started = null;
    long parkedMs = 0;
    try
    {
      var parked = _parkedCapture;
      if (parked == null
        || _nativeStream != null
        || _captureProcess is { HasExited: false }
        || _captureIntentionallyStopped)
      {
        return false;
      }

      var connectedAddress = ConnectedDevice?.Address;
      if (connectedAddress == null
        || !string.Equals(connectedAddress, deviceAddress, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(parked.DeviceAddress, deviceAddress, StringComparison.OrdinalIgnoreCase))
      {
        return false;
      }

      if (parked.Generator.IsDisposed)
      {
        // BluetoothAudioSource removed it from the mixer (source stopped, device disconnected) —
        // there is nothing left to feed. Its own acquisition path owns what happens next.
        _parkedCapture = null;
        _logger.LogInformation(
          "BT capture re-bind skipped for {Node}: the parked generator was disposed", nodeName);
        return false;
      }

      _captureCts?.Dispose();
      _captureCts = new CancellationTokenSource();

      // The parked generator was pulled dry for the whole pause. Give it the same start a fresh generator
      // gets, and let its underrun accounting resume. With priming on (AUD-15, the default) that is an
      // emptied buffer re-armed to fill with real audio before playing — silence is not a cushion when
      // the producer has not started delivering yet. With priming off it is StartCaptureSubprocess's
      // 0.5 s silence cushion, ZEROED, since PreFillSilence on a used ring buffer would replay audio
      // from before the pause.
      if (parked.Generator.IsPrimingEnabled)
      {
        parked.Generator.RearmPriming();
      }
      else
      {
        parked.Generator.ResetWithSilence(0.5f);
      }
      parked.Generator.ProducerParked = false;

      IBtCaptureStream? stream = null;
      try
      {
        stream = CreateCaptureStream(objectSerial, parked.Format, parked.Generator);
        stream.Start();
      }
      catch (Exception ex)
      {
        parked.Generator.ProducerParked = true;
        try { stream?.Dispose(); }
        catch (Exception disposeEx) { _logger.LogDebug(disposeEx, "Disposing a failed re-bind stream threw"); }
        _captureCts.Cancel();
        _captureCts.Dispose();
        _captureCts = null;
        _logger.LogWarning(ex,
          "BT capture re-bind to {Node} (serial {Serial}) failed to start; still parked. See AUD-10.",
          nodeName, objectSerial);
        return false;
      }

      _nativeStream = stream;
      _activeGenerator = parked.Generator;
      _activeNodeName = nodeName;
      _activeCaptureFormat = parked.Format;
      _parkedCapture = null;
      _captureTargetLost = false;
      _pipelineRecoveryFailures = 0;

      // StopAudioCapture does not take this lock. It sets _captureIntentionallyStopped BEFORE it
      // stops the stream, so if it ran while this stream was being started, either it saw the stream
      // (and stopped it) or this re-check sees its flag. Narrows the window; does not close it.
      if (_captureIntentionallyStopped)
      {
        StopCaptureSubprocess();
        return false;
      }

      started = stream;
      parkedMs = (long)Stopwatch.GetElapsedTime(parked.ParkedAtTimestamp).TotalMilliseconds;
    }
    finally
    {
      _captureDeviceLock.Release();
    }

    var elapsedMs = Stopwatch.GetElapsedTime(appearedAtTimestamp).TotalMilliseconds;
    _metricsCollector?.Increment("bluetooth.capture_rebind_total");
    _logger.LogWarning(
      "BT capture re-bound to {Node} (serial {Serial}) {ElapsedMs:F0} ms after it appeared "
      + "(trigger: {Trigger}; parked for {ParkedMs} ms). See AUD-10.",
      nodeName, objectSerial, elapsedMs, trigger, parkedMs);

    SchedulePostBindMaintenance(nodeName, registryId, deviceAddress, started);
    return true;
  }

  /// <summary>
  /// The pipeline monitor's backstop for a parked capture: one node probe, then the same re-bind
  /// as the registry event. See the parked branch in <see cref="MonitorBtPipelineAsync"/>.
  /// </summary>
  internal async Task<bool> TryRebindParkedFromProbeAsync(CancellationToken cancellationToken)
  {
    var parked = _parkedCapture;
    if (parked == null)
    {
      return false;
    }

    var probeStarted = Stopwatch.GetTimestamp();
    var lookup = NodeLookupOverride ?? FindPipeWireBluetoothNodeAsync;
    var (nodeName, nodeId, nodeSerial) = await lookup(parked.DeviceAddress, cancellationToken)
      .ConfigureAwait(false);
    if (nodeName == null || nodeSerial <= 0)
    {
      return false;
    }

    return await RebindParkedCaptureAsync(
      parked.DeviceAddress, (uint)nodeSerial, nodeName, nodeId, probeStarted,
      "pipeline-monitor probe").ConfigureAwait(false);
  }

  /// <summary>
  /// Creates (but does not start) the native capture stream for a serial, feeding a generator.
  /// </summary>
  private IBtCaptureStream CreateCaptureStream(
    uint objectSerial, AudioFormat format, BufferedSoundGenerator<float> generator)
  {
    if (CaptureStreamFactory != null)
    {
      return CaptureStreamFactory(objectSerial, format, generator);
    }

    return new PipeWireNativeStream(
      objectSerial,
      format.SampleRate,
      format.Channels,
      (samples, count) => generator.AddSamples(samples.AsSpan(0, count)),
      _logger,
      _options.UseRealtimeCaptureThread,
      _options.RealtimeCaptureThreadPriority,
      // Path D (archive/plans/2026-05-22-bt-input-resampler.md): variable-rate
      // libsamplerate resampler eliminates the BT-vs-speaker clock-skew
      // duplication. Default true; flip via BluetoothOptions.UseInputResampler.
      useResampler: _options.UseInputResampler,
      initialResamplerRatio: _options.InputResamplerInitialRatio,
      // AUD-15: hold the buffer at the priming target by steering the resampler ratio.
      bufferLevelProvider: () => generator.LevelWhilePlaying,
      resamplerTargetSamples: generator.PrimeTargetSamples);
  }

  /// <summary>
  /// True when <paramref name="objectPath"/> is a BlueZ object strictly BELOW the adapter at
  /// <paramref name="adapterPath"/> — a Device1 (<c>/org/bluez/hci0/dev_…</c>) or one of its children
  /// (<c>…/player0</c>, <c>…/sep1/fd0</c>). The match is on a path-segment boundary, so
  /// <c>/org/bluez/hci1</c> does not claim <c>/org/bluez/hci10/…</c>, and the adapter object itself
  /// is not "under" itself. A null or empty <paramref name="adapterPath"/> (no adapter selected)
  /// matches nothing: with no adapter of our own, no device object is ours. AUD-30 / AUD-31.
  /// </summary>
  internal static bool IsObjectUnderAdapter(string? objectPath, string? adapterPath)
  {
    if (string.IsNullOrEmpty(objectPath) || string.IsNullOrEmpty(adapterPath))
    {
      return false;
    }

    var root = adapterPath.TrimEnd('/');
    if (root.Length == 0)
    {
      return false;
    }

    // Ordinal, not OrdinalIgnoreCase: D-Bus object paths are case-sensitive and BlueZ writes them
    // lower-case, so a case-folded match could only ever produce a false positive.
    return objectPath.Length > root.Length + 1
      && objectPath[root.Length] == '/'
      && objectPath.StartsWith(root, StringComparison.Ordinal);
  }

  /// <summary>
  /// True when <paramref name="adapterObjectPath"/> is exactly the adapter named
  /// <paramref name="adapterName"/> (<c>"hci0"</c> ⇒ <c>/org/bluez/hci0</c>). An exact comparison:
  /// the StartsWith this replaced let a configured <c>"hci1"</c> select <c>/org/bluez/hci10</c>.
  /// The whole comparison is case-insensitive, as the old check was — config is typed by hand, and
  /// BlueZ only ever emits lower-case adapter paths, so folding the rest costs nothing.
  /// </summary>
  internal static bool IsConfiguredAdapterPath(string adapterObjectPath, string adapterName) =>
    string.Equals(adapterObjectPath, $"/org/bluez/{adapterName}", StringComparison.OrdinalIgnoreCase);

  /// <summary>
  /// Gate for every device-object handler: true when <paramref name="objectPath"/> is under the
  /// selected adapter. Otherwise logs the path ONCE at Debug (see <see cref="_loggedForeignObjectPaths"/>)
  /// and returns false. <paramref name="site"/> names the caller in that one log line.
  /// </summary>
  private bool AcceptObjectForAdapter(ObjectPath objectPath, string site)
  {
    var path = objectPath.ToString();
    var adapterPath = _adapterPath;
    if (IsObjectUnderAdapter(path, adapterPath))
    {
      return true;
    }

    bool firstSighting;
    lock (_loggedForeignObjectPaths)
    {
      if (_loggedForeignObjectPaths.Count >= MaxLoggedForeignObjectPaths)
      {
        _loggedForeignObjectPaths.Clear();
      }
      firstSighting = _loggedForeignObjectPaths.Add(path);
    }

    if (firstSighting)
    {
      _logger.LogDebug(
        "Ignoring BlueZ object {ObjectPath} ({Site}) — not under our adapter {AdapterPath}; further events for it are ignored silently",
        path, site, adapterPath ?? "(none selected)");
    }
    return false;
  }

  /// <summary>
  /// Test hook: sets the adapter path StartAsync would have selected, without D-Bus.
  /// </summary>
  internal void SetSelectedAdapterPathForTests(string? adapterPath) => _adapterPath = adapterPath;

  // AUD-41 seam: stands in for the D-Bus adapter proxy and the InterfacesAdded subscription that
  // StartAsync would create, so Stop Scan can be driven without a system bus.
  internal void SetDiscoveryPlumbingForTests(Linux.IAdapter1 adapter, IDisposable interfacesAddedWatcher)
  {
    _adapter = adapter;
    _interfacesAddedWatcher = interfacesAddedWatcher;
  }

  /// <summary>
  /// Test hook: writes a cache entry at an arbitrary path, bypassing the adapter gate. Lets a test
  /// put a foreign-adapter entry where the pre-AUD-30 code would have put one, so the handlers' own
  /// gates can be shown to hold independently of the gate in front of the cache.
  /// </summary>
  internal void PrimeCachedDeviceForTests(string objectPath, BluetoothDeviceInfo device)
  {
    lock (_deviceCache)
    {
      _deviceCache[new ObjectPath(objectPath)] = device;
    }
  }

  /// <summary>
  /// Test hook: the device object paths currently in the device cache.
  /// </summary>
  internal IReadOnlyCollection<string> CachedDevicePathsForTests()
  {
    lock (_deviceCache)
    {
      return _deviceCache.Keys.Select(k => k.ToString()).ToList();
    }
  }

  /// <summary>
  /// Test hook: marks the service started and puts <paramref name="device"/> in the device cache as
  /// the connected device. The real path gets there through D-Bus, which a unit test does not have.
  /// </summary>
  internal void PrimeConnectedDeviceForTests(BluetoothDeviceInfo device)
  {
    _started = true;
    // The primed path is under hci0, so hci0 is the selected adapter unless a test chose otherwise.
    _adapterPath ??= "/org/bluez/hci0";
    lock (_deviceCache)
    {
      _deviceCache[new ObjectPath($"/org/bluez/hci0/dev_{device.Address.Replace(':', '_')}")] = device;
    }
  }

  /// <summary>
  /// Test hook: binds a native capture the way <see cref="SearchForCaptureDeviceAsync"/> does once it
  /// has found a node — minus the pw-cli scrape, the 500 ms settle and the post-bind maintenance.
  /// </summary>
  internal bool BindNativeCaptureForTests(
    BufferedSoundGenerator<float> generator, AudioFormat format, string nodeName, int objectSerial)
  {
    StartCaptureSubprocess(generator, format, nodeName, objectSerial);
    if (_nativeStream == null)
    {
      return false;
    }
    _activeGenerator = generator;
    _activeNodeName = nodeName;
    return true;
  }

  /// <summary>
  /// Starts the periodic PW BT-node rescan loop if not already running. Idempotent —
  /// safe to call from multiple DeviceConnected handlers.
  ///
  /// Plan E: skips entirely when the event-driven <see cref="_registryListener"/>
  /// is healthy. The scrape loop is the fallback path; when the listener is up,
  /// node appearance/disappearance is surfaced via OnRegistryNodeAppeared /
  /// OnRegistryNodeDisappeared instead.
  /// </summary>
  private void EnsureRescanLoopRunning()
  {
    // Plan E: gate on listener health — listener-healthy means no scrape needed.
    if (_registryListener?.IsHealthy == true)
    {
      return;
    }

    if (_rescanTask != null && !_rescanTask.IsCompleted)
    {
      return;
    }
    _rescanCts = new CancellationTokenSource();
    var token = _rescanCts.Token;
    _rescanTask = Task.Run(() => RescanLoopAsync(token), token);
  }

  /// <summary>
  /// Stops the rescan loop and clears the known-node-address cache.
  /// Called from device-disconnect path and DisposeAsync.
  /// </summary>
  private void StopRescanLoop()
  {
    try
    {
      _rescanCts?.Cancel();
    }
    catch (ObjectDisposedException) { /* already torn down */ }
    _rescanCts?.Dispose();
    _rescanCts = null;
    _rescanTask = null;
    lock (_knownNodesLock)
    {
      _knownNodeAddresses.Clear();
    }
  }

  /// <summary>
  /// Periodic rescan loop. Polls IsCaptureNodeAvailableAsync against the currently-connected
  /// device every <see cref="BluetoothOptions.CaptureNodeRescanIntervalMs"/>; raises
  /// <see cref="CaptureNodeAvailable"/> on the absent→present transition.
  /// </summary>
  private async Task RescanLoopAsync(CancellationToken ct)
  {
    var interval = Math.Max(250, _options.CaptureNodeRescanIntervalMs);
    while (!ct.IsCancellationRequested)
    {
      try
      {
        var connectedAddress = ConnectedDevice?.Address;
        if (connectedAddress != null)
        {
          var available = await IsCaptureNodeAvailableAsync(connectedAddress, ct);
          bool wasKnown;
          lock (_knownNodesLock)
          {
            wasKnown = _knownNodeAddresses.Contains(connectedAddress);
            if (available)
            {
              _knownNodeAddresses.Add(connectedAddress);
            }
            else
            {
              _knownNodeAddresses.Remove(connectedAddress);
            }
          }
          if (available && !wasKnown)
          {
            _logger.LogInformation("PW capture node appeared for {Address}", connectedAddress);
            _metricsCollector?.Increment("bluetooth.capture_node_appeared_total");
            CaptureNodeAvailable?.Invoke(this, new CaptureNodeAvailableEventArgs
            {
              DeviceAddress = connectedAddress,
              // Serial is filled by the full acquisition path; not needed for the gate decision.
              PipeWireSerial = 0
            });
          }
        }
      }
      catch (OperationCanceledException) { break; }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "Rescan loop iteration failed");
      }

      try { await Task.Delay(interval, ct); }
      catch (OperationCanceledException) { break; }
    }
  }

  /// <summary>
  /// Parses pw-cli list-objects output to find a bluez_input node matching the given prefix.
  /// Extracted as a static method for testability.
  /// </summary>
  /// <remarks>
  /// In pw-cli output, object.serial typically appears BEFORE node.name within the same
  /// object block. We track the serial as we go and return it when the node.name matches,
  /// rather than looking forward. We reset state on ANY new "id" line (not just Nodes)
  /// to prevent cross-object serial leakage (e.g., picking up a Device serial).
  /// </remarks>
  internal static (string? NodeName, int PipeWireId, int PipeWireSerial) ParsePwCliOutputForBtNode(
    string pwCliOutput, string nodeNamePrefix)
  {
    var lines = pwCliOutput.Split('\n');
    var lastNodeId = 0;
    var lastNodeSerial = 0;
    var isCurrentObjectANode = false;
    string? matchedNodeName = null;
    var matchedNodeId = 0;

    foreach (var line in lines)
    {
      var trimmed = line.Trim();

      // Any "id X, type ..." line starts a new object — reset tracking state
      if (trimmed.StartsWith("id ") && trimmed.Contains(", type PipeWire:Interface:"))
      {
        // Reset match state if we cross into a new object without finding serial
        if (matchedNodeName != null)
        {
          return (matchedNodeName, matchedNodeId, 0);
        }

        isCurrentObjectANode = trimmed.Contains(":Node/");
        if (isCurrentObjectANode)
        {
          var commaIdx = trimmed.IndexOf(',');
          if (commaIdx > 3 && int.TryParse(trimmed[3..commaIdx], out var id))
          {
            lastNodeId = id;
          }
          lastNodeSerial = 0;
        }
        else
        {
          // Non-Node object: reset node tracking to prevent leakage
          lastNodeSerial = 0;
        }
        continue;
      }

      // Track object.serial for the current Node object
      if (isCurrentObjectANode && trimmed.StartsWith("object.serial = "))
      {
        var start = trimmed.IndexOf('"') + 1;
        var end = trimmed.LastIndexOf('"');
        if (start > 0 && end > start && int.TryParse(trimmed[start..end], out var serial))
        {
          lastNodeSerial = serial;
        }
      }

      // Check for matching node.name
      if (isCurrentObjectANode && trimmed.StartsWith("node.name = ") && trimmed.Contains(nodeNamePrefix))
      {
        var start = trimmed.IndexOf('"') + 1;
        var end = trimmed.LastIndexOf('"');
        if (start > 0 && end > start)
        {
          matchedNodeName = trimmed[start..end];
          matchedNodeId = lastNodeId;
          // If we already have the serial (appeared before node.name), return now
          if (lastNodeSerial > 0)
          {
            return (matchedNodeName, matchedNodeId, lastNodeSerial);
          }
          // Otherwise keep scanning this object's properties for the serial
        }
      }

      // If we matched the name but serial came after, catch it here
      if (matchedNodeName != null && trimmed.StartsWith("object.serial = "))
      {
        var start = trimmed.IndexOf('"') + 1;
        var end = trimmed.LastIndexOf('"');
        if (start > 0 && end > start && int.TryParse(trimmed[start..end], out var serial))
        {
          return (matchedNodeName, matchedNodeId, serial);
        }
      }
    }

    // If we found the node but not the serial, return with serial=0
    if (matchedNodeName != null)
    {
      return (matchedNodeName, matchedNodeId, 0);
    }

    return (null, 0, 0);
  }

  // Note: SetPipeWireNodeVolumeAsync removed — PipeWire's bluez5 module manages
  // node volume from AVRCP transport natively with cubic perceptual mapping.
  // Previously we forced volume=1.0 here, which defeated AVRCP and required
  // the entire auto-gain learning system. Now we let PipeWire handle it.

  private void StartCaptureSubprocess(
    BufferedSoundGenerator<float> generator, AudioFormat format, string targetNode,
    int targetSerial = 0)
  {
    StopCaptureSubprocess();

    _captureCts = new CancellationTokenSource();

    // Pre-fill the buffer with silence before the stream starts delivering data — unless the generator
    // primes (AUD-15), in which case the silence would only be drained before real audio arrived.
    if (!generator.IsPrimingEnabled)
    {
      generator.PreFillSilence(0.5f);
    }

    // AUD-11 C-163: targetSerial == 0 means "pw-cli gave us the node NAME but we never saw its
    // object.serial line" (ParsePwCliOutputForBtNode returns exactly that on two of its paths). The
    // old ternary turned that into the literal target `target.object = 0`, which matches no node — and
    // an unresolvable target.object plus node.autoconnect is how this stream ends up on the built-in
    // line-in. Prefer the pw-record fallback: it targets by node NAME (a valid target.object value) and
    // it runs with node.autoconnect=false, so it cannot be moved. See LinkPipeWireRecordToBtNode's
    // remarks, which have described this exact substitution since March.
    if (targetSerial <= 0)
    {
      _logger.LogWarning(
        "BT capture: no object.serial for node {Node} — refusing a native stream whose target.object "
        + "would be unresolvable, using the pw-record fallback (targets by name) instead. See AUD-11.",
        targetNode);
      _metricsCollector?.Increment("bluetooth.capture_target_serial_missing_total");
      StartCaptureSubprocessFallback(generator, format, targetNode, targetSerial);
      return;
    }

    // Use PipeWire native stream instead of pw-record subprocess.
    // The native stream connects directly to the target node via libpipewire,
    // eliminating subprocess churn and pw-link management entirely.
    var nodeId = (uint)targetSerial;
    try
    {
      _nativeStream = CreateCaptureStream(nodeId, format, generator);
      _nativeStream.Start();
      _activeCaptureFormat = format;
      _logger.LogInformation(
        "Started PipeWire native capture (target node serial {Serial}, node name {Node})",
        nodeId, targetNode);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "PipeWire native stream failed, falling back to pw-record subprocess");
      _nativeStream?.Dispose();
      _nativeStream = null;
      StartCaptureSubprocessFallback(generator, format, targetNode, targetSerial);
    }
  }

  /// <summary>
  /// Fallback to pw-record subprocess if native stream fails (e.g. missing libpw_helper.so).
  /// </summary>
  private void StartCaptureSubprocessFallback(
    BufferedSoundGenerator<float> generator, AudioFormat format, string targetNode,
    int targetSerial = 0)
  {
    var ct = _captureCts!.Token;
    var targetArg = targetSerial > 0 ? targetSerial.ToString() : targetNode;
    _captureProcess = Process.Start(new ProcessStartInfo
    {
      FileName = "stdbuf",
      Arguments = $"-o0 pw-record -P node.autoconnect=false --target {targetArg} --rate {format.SampleRate} --channels {format.Channels} --format s16 -",
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true
    });

    if (_captureProcess == null)
    {
      _logger.LogError("Failed to start pw-record subprocess");
      return;
    }

    _logger.LogInformation("Started pw-record capture fallback (PID {Pid}, target {Node})",
      _captureProcess.Id, targetNode);

    _ = Task.Run(async () =>
    {
      const int readBufferSize = 48000 * 2 * 2 / 10;
      var buffer = new byte[readBufferSize];
      var stream = _captureProcess.StandardOutput.BaseStream;
      var pendingByte = -1;

      try
      {
        while (!ct.IsCancellationRequested)
        {
          var offset = 0;
          if (pendingByte >= 0)
          {
            buffer[0] = (byte)pendingByte;
            offset = 1;
            pendingByte = -1;
          }

          var bytesRead = await stream.ReadAsync(buffer, offset, buffer.Length - offset, ct);
          if (bytesRead == 0)
          {
            break;
          }

          var totalBytes = offset + bytesRead;
          if (totalBytes % 2 != 0)
          {
            pendingByte = buffer[totalBytes - 1];
            totalBytes--;
          }
          if (totalBytes < 2)
          {
            continue;
          }

          var sampleCount = totalBytes / 2;
          var floatSamples = ArrayPool<float>.Shared.Rent(sampleCount);
          try
          {
            var shorts = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, totalBytes));
            for (var i = 0; i < shorts.Length; i++)
            {
              floatSamples[i] = shorts[i] / 32768f;
            }
            generator.AddSamples(floatSamples.AsSpan(0, sampleCount));
          }
          finally
          {
            ArrayPool<float>.Shared.Return(floatSamples);
          }
        }
      }
      catch (OperationCanceledException) { }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "pw-record capture feed loop ended");
      }
    }, ct);
  }

  public void StopAudioCapture()
  {
    // Flag FIRST — RebindParkedCaptureAsync re-checks it after starting a stream (see there).
    _captureIntentionallyStopped = true;
    // The caller (BluetoothAudioSource.StopCoreAsync) has just removed the generator from the mixer,
    // so a parked capture has nothing left to feed and must not be re-bound. And "waiting for the
    // node" is no longer true — the user switched away — so PipelineStatus falls to Degraded.
    _parkedCapture = null;
    _captureTargetLost = false;
    StopCaptureSubprocess();
  }

  private void StopCaptureSubprocess()
  {
    // ⚠ AUD-10: this can now run on two threads at once — the D-Bus disconnect handler calls it
    // without _captureDeviceLock, and since the registry listener actually delivers events,
    // NodeDisappeared reaches TearDownAndParkAsync, which calls it under the lock, for the same
    // disconnect. Each resource is therefore SWAPPED OUT atomically, so exactly one caller cancels
    // and disposes it: a double Dispose of a CancellationTokenSource can throw into the D-Bus handler
    // before it raises DeviceDisconnected, and a double stop of a PipeWire thread loop is a native
    // use-after-free.
    var cts = Interlocked.Exchange(ref _captureCts, null);
    if (cts != null)
    {
      try { cts.Cancel(); }
      catch (ObjectDisposedException) { /* already torn down */ }
      cts.Dispose();
    }
    _activeGenerator = null;

    // Stop native PipeWire stream
    var stream = Interlocked.Exchange(ref _nativeStream, null);
    if (stream != null)
    {
      try { stream.Dispose(); }
      catch (Exception ex) { _logger.LogDebug(ex, "Error stopping native PipeWire stream"); }
    }

    // Stop pw-record fallback subprocess
    var process = Interlocked.Exchange(ref _captureProcess, null);
    if (process != null)
    {
      try
      {
        if (!process.HasExited)
        {
          process.Kill();
          process.WaitForExit(2000);
        }
      }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "Error stopping capture subprocess");
      }
      process.Dispose();
    }

    // Disconnect PipeWire's auto-link from the BT input node to the default
    // output sink. PipeWire/WirePlumber automatically links bluez_input to the
    // default audio output, which bypasses our application entirely.
    var nodeName = Interlocked.Exchange(ref _activeNodeName, null);
    if (nodeName != null)
    {
      DisconnectPipeWireBtAutoLinks(nodeName);
    }
  }

  /// <summary>
  /// Manually links pw-record's input ports to the BT node's output ports.
  /// WirePlumber overrides pw-record's --target flag and links it to the default
  /// audio source instead. This method: (1) disconnects any existing links to
  /// pw-record inputs, (2) creates explicit links from the BT node outputs.
  /// </summary>
  private void LinkPipeWireRecordToBtNode(string btNodeName)
  {
    try
    {
      // Disconnect whatever WirePlumber linked to pw-record
      RunPipeWireLinkCommand($"-d alsa_input.usb-Generic_USB_Microphone_IM20000001-00.analog-stereo:capture_FL pw-record:input_FL");
      RunPipeWireLinkCommand($"-d alsa_input.usb-Generic_USB_Microphone_IM20000001-00.analog-stereo:capture_FR pw-record:input_FR");

      // Also try disconnecting from any other source that WirePlumber might link
      // (Built-in Audio, other USB devices, etc.) by querying current links
      DisconnectAllLinksToPort("pw-record:input_FL");
      DisconnectAllLinksToPort("pw-record:input_FR");

      // Create explicit links from BT node to pw-record
      RunPipeWireLinkCommand($"{btNodeName}:output_FL pw-record:input_FL");
      RunPipeWireLinkCommand($"{btNodeName}:output_FR pw-record:input_FR");

      _logger.LogInformation("Linked pw-record to BT node {BtNode}", btNodeName);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Failed to link pw-record to BT node {BtNode}", btNodeName);
    }
  }

  /// <summary>
  /// Disconnects all links connected to the given input port.
  /// </summary>
  private void DisconnectAllLinksToPort(string inputPort)
  {
    try
    {
      var psi = new ProcessStartInfo
      {
        FileName = "pw-link",
        Arguments = "-l",
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
      };

      using var process = Process.Start(psi);
      if (process == null)
      {
        return;
      }
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit(3000);

      // Parse: "portname\n  |<- sourceport" format
      var lines = output.Split('\n');
      var inTargetPort = false;

      foreach (var rawLine in lines)
      {
        var line = rawLine.TrimEnd();

        if (line.TrimStart() == inputPort || line.Trim() == inputPort)
        {
          inTargetPort = true;
          continue;
        }

        if (!line.StartsWith("  ") && line.Length > 0)
        {
          inTargetPort = false;
          continue;
        }

        if (inTargetPort && line.Contains("|<-"))
        {
          var sourcePort = line[(line.IndexOf("|<-") + 4)..].Trim();
          RunPipeWireLinkCommand($"-d {sourcePort} {inputPort}");
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Failed to disconnect links to {Port}", inputPort);
    }
  }

  /// <summary>
  /// Runs a pw-link command with the given arguments.
  /// </summary>
  private void RunPipeWireLinkCommand(string arguments)
  {
    try
    {
      using var process = Process.Start(new ProcessStartInfo
      {
        FileName = "pw-link",
        Arguments = arguments,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
      });
      process?.WaitForExit(3000);
    }
    catch { /* ignore */ }
  }

  /// <summary>
  /// Parses <c>pw-link -l</c> output and returns the distinct node names feeding the given stream's
  /// input ports. Extracted as a static for testability — same reason as
  /// <see cref="ParsePwCliOutputForBtNode"/>.
  /// </summary>
  /// <remarks>
  /// ⚠ AUD-11. This is the only check in the system that observes the stream's actual PEER rather than
  /// its liveness. BluetoothCaptureWatchdog cannot answer this: it compares elapsed time since the last
  /// OnProcess callback, and the built-in line-in delivers callbacks perfectly on schedule, so a
  /// wrong-but-live source is invisible to it at every threshold (plan AUD-11 C-165).
  ///
  /// ⚠ TWO OUTPUT SHAPES ARE ACCEPTED, deliberately. The existing parsers in this file
  /// (DisconnectAllLinksToPort) read the indented form:
  ///     radio-bt-stream:input_FL
  ///       |&lt;- bluez_input.B0_D5_FB_D2_0D_68.2:output_FL
  /// while the evidence recorded for AUD-11 (archive/queue/AUD-11.md) is the single-line form:
  ///     radio-bt-stream:input_FL  &lt;- bluez_input.B0_D5_FB_D2_0D_68.2:output_FL   [active]
  /// Which one the appliance's pw-link prints has not been settled here; accepting both removes a
  /// class of "the audit silently found nothing".
  ///
  /// ⛔ An empty result means "no peers found", which callers MUST treat as a failed audit and not as
  /// a pass. The method this replaced (IsPwRecordLinkedToBtNode) returned true — "assume ok" — on every
  /// failure path, and had no callers.
  /// </remarks>
  internal static IReadOnlyCollection<string> ParsePwLinkOutputForStreamPeers(
    string pwLinkOutput, string streamNodeName)
  {
    var peers = new HashSet<string>(StringComparer.Ordinal);
    var inputPrefix = streamNodeName + ":input";
    var inTargetPort = false;

    foreach (var rawLine in pwLinkOutput.Split('\n'))
    {
      var line = rawLine.TrimEnd('\r', ' ', '\t');
      var trimmed = line.Trim();

      // Single-line form: "<our port>  <- <peer port>   [active]"
      var arrowIdx = trimmed.IndexOf("<-", StringComparison.Ordinal);
      if (arrowIdx > 0 && !trimmed.StartsWith("|<-", StringComparison.Ordinal)
        && trimmed.StartsWith(inputPrefix, StringComparison.Ordinal))
      {
        AddPeerNode(peers, trimmed[(arrowIdx + 2)..]);
        inTargetPort = false;
        continue;
      }

      // Indented form: our port on its own line, then "  |<- <peer port>" continuation lines.
      if (arrowIdx < 0 && trimmed.StartsWith(inputPrefix, StringComparison.Ordinal))
      {
        inTargetPort = true;
        continue;
      }

      if (inTargetPort && trimmed.StartsWith("|<-", StringComparison.Ordinal))
      {
        AddPeerNode(peers, trimmed[3..]);
        continue;
      }

      // A non-indented, non-empty line ends the current port's continuation block.
      if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
      {
        inTargetPort = false;
      }
    }

    return peers;
  }

  /// <summary>
  /// Strips the trailing "[active]"/"[inactive]" marker and the ":port" suffix from a pw-link peer
  /// token, leaving the bare node name. Empty tokens are dropped.
  /// </summary>
  private static void AddPeerNode(HashSet<string> peers, string token)
  {
    var value = token.Trim();

    var bracketIdx = value.IndexOf('[');
    if (bracketIdx >= 0)
    {
      value = value[..bracketIdx].TrimEnd();
    }

    // Node names contain dots but not colons; the port suffix is everything after the LAST colon.
    var colonIdx = value.LastIndexOf(':');
    if (colonIdx > 0)
    {
      value = value[..colonIdx];
    }

    if (value.Length > 0)
    {
      peers.Add(value);
    }
  }

  /// <summary>
  /// Audits what <c>radio-bt-stream</c> is actually linked to. Returns the comma-joined wrong peers
  /// when it is linked to anything other than <paramref name="expectedNodeName"/> (the caller queues
  /// a teardown); returns null when it is correctly bound OR when the audit could not tell.
  /// </summary>
  /// <remarks>
  /// ⚠ AUD-11's second, independent guard. node.dont-reconnect is a request to WirePlumber, whose
  /// configuration on this box is hand-maintained and whose bluez.lua patch is documented as "lost on
  /// WP package upgrade". This audit is what notices the day the request stops being honoured.
  ///
  /// ⚠ Runs ONCE per bind — the initial acquisition and each AUD-10 re-bind — on the deferred task
  /// that already shells out to <c>pw-link -l</c> for DisconnectPipeWireBtAutoLinks. It is NOT
  /// periodic: subprocess churn and log volume on this box correlate with audible distortion.
  ///
  /// ⛔ Fails CLOSED in what it REPORTS, not in what it DOES: an empty peer set, a pw-link that will
  /// not start or that throws is a Warning saying the binding is UNVERIFIED — never a silent pass —
  /// but it does not tear down a stream it could not see. Only a positively observed wrong peer does.
  /// </remarks>
  private string? AuditCaptureStreamPeer(string expectedNodeName)
  {
    const string StreamNodeName = "radio-bt-stream";

    string output;
    try
    {
      var psi = new ProcessStartInfo
      {
        FileName = "pw-link",
        Arguments = "-l",
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
      };
      using var process = Process.Start(psi);
      if (process == null)
      {
        _logger.LogWarning(
          "BT capture peer audit: could not start pw-link; the stream's actual source is UNVERIFIED. "
          + "Expected {Expected}. See AUD-11.", expectedNodeName);
        _metricsCollector?.Increment("bluetooth.capture_peer_audit_unverified_total");
        return null;
      }
      output = process.StandardOutput.ReadToEnd();
      process.WaitForExit(3000);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex,
        "BT capture peer audit: pw-link failed; the stream's actual source is UNVERIFIED. "
        + "Expected {Expected}. See AUD-11.", expectedNodeName);
      _metricsCollector?.Increment("bluetooth.capture_peer_audit_unverified_total");
      return null;
    }

    var peers = ParsePwLinkOutputForStreamPeers(output, StreamNodeName);

    if (peers.Count == 0)
    {
      _logger.LogWarning(
        "BT capture peer audit: {Stream} has NO input links. Expected {Expected}. See AUD-11.",
        StreamNodeName, expectedNodeName);
      _metricsCollector?.Increment("bluetooth.capture_peer_audit_unverified_total");
      return null;
    }

    var wrong = peers.Where(p => !string.Equals(p, expectedNodeName, StringComparison.Ordinal)).ToList();
    if (wrong.Count == 0)
    {
      // Debug, not Information: the healthy case must cost nothing on a box where log volume
      // correlates with audible distortion. Nothing below Warning reaches journald here anyway.
      _logger.LogDebug(
        "BT capture peer audit OK: {Stream} <- {Expected}", StreamNodeName, expectedNodeName);
      return null;
    }

    var wrongJoined = string.Join(", ", wrong);
    _metricsCollector?.Increment("bluetooth.capture_wrong_peer_total");
    _logger.LogWarning(
      "BT capture is bound to the WRONG node: {Stream} <- [{Actual}], expected {Expected}. "
      + "This is AUD-11 — the graph shows an active capture and every downstream indicator reads "
      + "healthy while the audio comes from somewhere else. Queueing a teardown (skipped if the "
      + "stream has been replaced by then).",
      StreamNodeName, wrongJoined, expectedNodeName);
    return wrongJoined;
  }

  /// <summary>
  /// Disconnects PipeWire's automatic links from a bluez_input node to the
  /// default audio output sink, preventing BT audio from bypassing our mixer.
  /// </summary>
  private void DisconnectPipeWireBtAutoLinks(string btNodeName)
  {
    try
    {
      // Query current links and find ones from this BT node to any output sink
      var psi = new ProcessStartInfo
      {
        FileName = "pw-link",
        Arguments = "-l",
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
      };

      using var process = Process.Start(psi);
      if (process == null)
      {
        return;
      }

      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit(3000);

      // Parse links: find output ports of the BT node that connect to a sink
      // Format: "  |-> alsa_output.xxx:playback_FL"
      // We look for lines under the BT node's output ports
      var lines = output.Split('\n');
      var inBtNode = false;
      string? currentBtPort = null;

      foreach (var rawLine in lines)
      {
        var line = rawLine.TrimEnd();

        // Detect BT node output port headers (no leading whitespace beyond node name)
        if (line.StartsWith(btNodeName + ":"))
        {
          inBtNode = true;
          currentBtPort = line.TrimEnd();
          continue;
        }

        // Lines under a different node reset the flag
        if (!line.StartsWith(" ") && line.Length > 0)
        {
          inBtNode = false;
          currentBtPort = null;
          continue;
        }

        // Under BT node, find links to output sinks
        if (inBtNode && currentBtPort != null && line.Contains("|->"))
        {
          var targetPort = line.Substring(line.IndexOf("|->") + 4).Trim();
          if (targetPort.StartsWith("alsa_output."))
          {
            // Disconnect this link
            DisconnectPipeWireLink(currentBtPort, targetPort);
          }
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Failed to disconnect PipeWire BT auto-links for {NodeName}", btNodeName);
    }
  }

  /// <summary>
  /// Disconnects a single PipeWire link between two ports.
  /// </summary>
  private void DisconnectPipeWireLink(string outputPort, string inputPort)
  {
    try
    {
      var psi = new ProcessStartInfo
      {
        FileName = "pw-link",
        Arguments = $"-d \"{outputPort}\" \"{inputPort}\"",
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
      };

      using var process = Process.Start(psi);
      if (process == null)
      {
        return;
      }

      process.WaitForExit(3000);

      _logger.LogInformation(
        "Disconnected PipeWire auto-link: {Output} -> {Input}",
        outputPort, inputPort);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Failed to disconnect PipeWire link {Output} -> {Input}",
        outputPort, inputPort);
    }
  }

  /// <summary>
  /// Overrides the PipeWire node volume of the BT input node to 1.0 (full scale).
  /// PipeWire's bluez5 module applies AVRCP volume with cubic mapping, which makes
  /// BT audio significantly quieter than other sources. We normalize capture volume
  /// here and control output level via our own master volume + per-source gain.
  /// </summary>
  private void NormalizeBtNodeVolume(int pipeWireNodeId)
  {
    try
    {
      var psi = new ProcessStartInfo
      {
        FileName = "wpctl",
        Arguments = $"set-volume {pipeWireNodeId} 1.0",
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
      };

      using var process = Process.Start(psi);
      if (process == null)
      {
        _logger.LogWarning("Failed to start wpctl for BT volume normalization");
        return;
      }

      var stderr = process.StandardError.ReadToEnd();
      process.WaitForExit(3000);

      if (process.ExitCode == 0)
      {
        _logger.LogInformation(
          "Normalized BT node volume to 1.0 (PipeWire id={NodeId})", pipeWireNodeId);
      }
      else
      {
        _logger.LogWarning(
          "wpctl set-volume failed (exit={ExitCode}): {Stderr}",
          process.ExitCode, stderr.Trim());
      }
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Failed to normalize BT node volume (PipeWire id={NodeId})", pipeWireNodeId);
    }
  }

  private static DeviceInfo? FindBluetoothCaptureDevice(DeviceInfo[] devices, string connectedName)
  {
    // Strategy 1: Match the bt_capture null sink monitor.
    // PipeWire config creates a virtual null sink called "bt_capture" and
    // WirePlumber routes bluez_input streams to it. The monitor source
    // (bt_capture.monitor) appears as a capture device in PulseAudio/MiniAudio.
    foreach (var device in devices)
    {
      if (device.Name != null && device.Name.Contains("bt_capture", StringComparison.OrdinalIgnoreCase))
      {
        return device;
      }
    }

    // Strategy 2: Match by "bluez" prefix (direct PipeWire Bluetooth source)
    foreach (var device in devices)
    {
      if (device.Name != null && device.Name.Contains("bluez", StringComparison.OrdinalIgnoreCase))
      {
        return device;
      }
    }

    // Strategy 3: Match by connected device name
    foreach (var device in devices)
    {
      if (device.Name != null && device.Name.Contains(connectedName, StringComparison.OrdinalIgnoreCase))
      {
        return device;
      }
    }

    // Strategy 4: Match by "bluetooth" keyword
    foreach (var device in devices)
    {
      if (device.Name != null && device.Name.Contains("bluetooth", StringComparison.OrdinalIgnoreCase))
      {
        return device;
      }
    }

    return null;
  }

  public async ValueTask DisposeAsync()
  {
    _pipelineMonitorCts?.Cancel();
    _pipelineMonitorCts?.Dispose();
    _pipelineMonitorCts = null;

    StopRescanLoop();

    // Plan E: dispose the registry listener before the rest of the chain so
    // the pw_thread_loop unwinds cleanly while the rest of the BT/DBus state
    // is still intact.
    if (_registryListener != null)
    {
      try
      {
        _registryListener.NodeAppeared -= OnRegistryNodeAppeared;
        _registryListener.NodeDisappeared -= OnRegistryNodeDisappeared;
        _registryListener.Dispose();
      }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "PipeWireRegistryListener disposal threw");
      }
      _registryListener = null;
    }

    _reconnectionLoop?.Dispose();
    _reconnectionLoop = null;
    _playerPropertiesWatcher?.Dispose();
    _transportPropertiesWatcher?.Dispose();
    _interfacesAddedWatcher?.Dispose();
    _interfacesAddedWatcher = null;
    _interfacesRemovedWatcher?.Dispose();
    _interfacesRemovedWatcher = null;

    // Dispose every per-device PropertiesChanged subscription so no D-Bus match rules
    // or delegates outlive the service.
    List<IDisposable> deviceWatchers;
    lock (_watchedDevicePaths)
    {
      deviceWatchers = _devicePropertyWatchers.Values.ToList();
      _devicePropertyWatchers.Clear();
      _watchedDevicePaths.Clear();
    }
    foreach (var deviceWatcher in deviceWatchers)
    {
      try
      {
        deviceWatcher.Dispose();
      }
      catch (Exception ex)
      {
        _logger.LogDebug(ex, "Disposing a device property watcher during shutdown threw");
      }
    }

    _nativeStream?.Dispose();
    _nativeStream = null;
    _captureEngine?.Dispose();
    _captureEngine = null;
    await UnregisterAgentAsync();
    await StopAsync();
    _connection?.Dispose();
  }

  private async Task RegisterAgentAsync()
  {
    if (_connection == null)
    {
      return;
    }

    try
    {
      _agent = new Linux.BluezAgent(_logger, _options.AutoAcceptConnections, () =>
      {
        var device = ConnectedDevice;
        return (device?.Address, device?.Name);
      });

      // Export the agent object on D-Bus so BlueZ can call its methods
      await _connection.RegisterObjectAsync(_agent);

      var agentManager = _connection.CreateProxy<Linux.IAgentManager1>(
        Linux.BluezConstants.ServiceName, "/org/bluez");

      // "NoInputNoOutput" capability enables Just Works pairing (no PIN prompt)
      await agentManager.RegisterAgentAsync(_agent.ObjectPath, "NoInputNoOutput");
      await agentManager.RequestDefaultAgentAsync(_agent.ObjectPath);

      _logger.LogInformation("Bluetooth pairing agent registered (auto-accept: {AutoAccept})",
        _options.AutoAcceptConnections);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to register Bluetooth pairing agent — pairing may require manual acceptance");
    }
  }

  /// <summary>
  /// Toggles adapter discoverability for single-device exclusivity.
  /// Hidden when a device is connected (prevents other phones from seeing the radio),
  /// shown again on disconnect so new devices can pair.
  /// </summary>
  private async Task SetDiscoverableAsync(bool discoverable)
  {
    if (_adapter == null)
    {
      return;
    }

    try
    {
      await _adapter.SetAsync("Discoverable", discoverable);
      _logger.LogInformation("Bluetooth adapter discoverable: {Discoverable}", discoverable);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to set adapter discoverable to {Discoverable}", discoverable);
    }
  }

  private async Task UnregisterAgentAsync()
  {
    if (_connection == null || _agent == null)
    {
      return;
    }

    try
    {
      var agentManager = _connection.CreateProxy<Linux.IAgentManager1>(
        Linux.BluezConstants.ServiceName, "/org/bluez");
      await agentManager.UnregisterAgentAsync(_agent.ObjectPath);
      _connection.UnregisterObject(_agent);
      _agent = null;
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "Failed to unregister Bluetooth agent (may already be unregistered)");
    }
  }

  private async Task CheckForMediaPlayersAsync()
  {
    try
    {
      if (_objectManager == null)
      {
        return;
      }
      var objects = await _objectManager.GetManagedObjectsAsync();
      foreach (var obj in objects)
      {
        var isMediaObject =
          obj.Value.ContainsKey(Linux.BluezConstants.MediaPlayerInterface) ||
          obj.Value.ContainsKey(Linux.BluezConstants.MediaTransportInterface);
        // AUD-30: a player/transport under RotaryPhone's adapter (e.g. its HFP transport) is not
        // ours — attaching to it would route AVRCP metadata and volume from the wrong link.
        if (isMediaObject && !AcceptObjectForAdapter(obj.Key, "media player/transport scan"))
        {
          continue;
        }

        if (obj.Value.ContainsKey(Linux.BluezConstants.MediaPlayerInterface) && _mediaPlayer == null)
        {
          await AttachMediaPlayerAsync(obj.Key);
        }

        if (obj.Value.ContainsKey(Linux.BluezConstants.MediaTransportInterface) && _mediaTransport == null)
        {
          await AttachMediaTransportAsync(obj.Key);
        }
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to check for existing media players/transports");
    }
  }

  private async Task AttachMediaPlayerAsync(ObjectPath objectPath)
  {
    try
    {
      if (_connection == null)
      {
        return;
      }

      // Thread-safe dedup — multiple concurrent InterfacesAdded callbacks
      // can race into this method for the same player path
      lock (_mediaPlayerLock)
      {
        if (_mediaPlayerPath == objectPath && _mediaPlayer != null)
        {
          _logger.LogDebug("Already attached to media player at {Path}, skipping", objectPath);
          return;
        }

        _playerPropertiesWatcher?.Dispose();
        _mediaPlayerPath = objectPath;
      }
      _mediaPlayer = _connection.CreateProxy<Linux.IMediaPlayer1>(Linux.BluezConstants.ServiceName, objectPath);
      
      _playerPropertiesWatcher = await _mediaPlayer.WatchPropertiesAsync(OnPlayerPropertiesChanged);
      
      // Get initial state
      try
      {
        var status = await _mediaPlayer.GetAsync<string>("Status");
        UpdatePlaybackStatus(status);
        
        var track = await _mediaPlayer.GetAsync<IDictionary<string, object>>("Track");
        UpdateMetadata(track);
      }
      catch (Exception ex)
      {
        // Properties might not be available yet
        _logger.LogDebug("Failed to get initial player state: {Error}", ex.Message);
      }

      _logger.LogInformation("Attached to Media Player at {ObjectPath}", objectPath);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, $"Failed to attach media player at {objectPath}");
    }
  }

  private async Task AttachMediaTransportAsync(ObjectPath objectPath)
  {
    try
    {
      if (_connection == null)
      {
        return;
      }

      if (_mediaTransportPath == objectPath && _mediaTransport != null)
      {
        _logger.LogDebug("Already attached to media transport at {Path}", objectPath);
        return;
      }

      _transportPropertiesWatcher?.Dispose();
      _mediaTransportPath = objectPath;
      _mediaTransport = _connection.CreateProxy<Linux.IMediaTransport1>(
        Linux.BluezConstants.ServiceName, objectPath);

      _transportPropertiesWatcher = await _mediaTransport.WatchPropertiesAsync(OnTransportPropertiesChanged);

      // Read initial volume
      try
      {
        var volume = await _mediaTransport.GetAsync<ushort>("Volume");
        var normalized = volume / 127f;
        DeviceVolume = normalized;
        _logger.LogDebug("Initial BT transport volume: {Raw}/127 ({Normalized:P0})", volume, normalized);
      }
      catch
      {
        // Volume property might not be available
      }

      _logger.LogInformation("Attached to MediaTransport1 at {Path}", objectPath);

      // Initial A2DP codec emission (Plan C / FM-BT-6) — give BlueZ a beat to
      // populate Codec + Configuration on the transport, then emit once so the
      // initial negotiated codec is logged + surfaced as metrics + UI badge
      // even when no later property change fires.
      _ = Task.Run(EmitInitialCodecAsync);
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Failed to attach media transport at {Path}", objectPath);
    }
  }

  private void OnTransportPropertiesChanged(PropertyChanges changes)
  {
    var codecChanged = false;
    foreach (var prop in changes.Changed)
    {
      if (prop.Key == "Volume" && prop.Value is ushort volume)
      {
        var normalized = volume / 127f;
        DeviceVolume = normalized;
        VolumeChanged?.Invoke(this, new BluetoothVolumeChangedEventArgs { Volume = normalized });
        _logger.LogDebug("BT AVRCP volume changed: {Raw}/127 ({Normalized:P0})", volume, normalized);
      }
      else if (prop.Key == "Codec" || prop.Key == "Configuration")
      {
        codecChanged = true;
      }
    }

    // Codec/Configuration arrives via PropertiesChanged on BlueZ re-negotiation.
    // Fire-and-forget the async D-Bus read + emission so we don't block the
    // signal callback (Tmds.DBus invokes this on a pool thread).
    if (codecChanged)
    {
      _ = Task.Run(() => EmitCodecAsync("changed"));
    }
  }

  /// <summary>
  /// Initial codec emission after MediaTransport1 attach. Waits briefly so BlueZ
  /// can populate Codec + Configuration on the transport before we read.
  /// </summary>
  private async Task EmitInitialCodecAsync()
  {
    try
    {
      await Task.Delay(500);
    }
    catch
    {
      // ignore
    }
    await EmitCodecAsync("initial");
  }

  /// <summary>
  /// Reads the negotiated A2DP codec from MediaTransport1 and emits log line +
  /// metrics gauges + <see cref="A2dpCodecChanged"/> event. Safe to call from any
  /// thread; tolerates a null transport or partial read.
  /// </summary>
  private async Task EmitCodecAsync(string trigger)
  {
    var connected = ConnectedDevice;
    if (connected == null)
    {
      return;
    }
    A2dpCodecInfo? info;
    try
    {
      info = await GetA2dpCodecInfoAsync(connected.Address);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "EmitCodecAsync ({Trigger}) read failed", trigger);
      return;
    }
    if (info == null)
    {
      return;
    }

    _logger.LogInformation(
      "BluetoothCodec: {Address} {Trigger} codec={Codec} sampleRate={Rate}Hz bitpool={Bitpool}",
      connected.Address, trigger, info.CodecName, info.SampleRateHz,
      info.BitpoolOrNull?.ToString() ?? "n/a");

    _metricsCollector?.Gauge("bluetooth.a2dp.codec", info.CodecId);
    _metricsCollector?.Gauge("bluetooth.a2dp.sample_rate_hz", info.SampleRateHz);
    _metricsCollector?.Gauge("bluetooth.a2dp.bitpool", info.BitpoolOrNull ?? -1);

    A2dpCodecChanged?.Invoke(this, new A2dpCodecChangedEventArgs
    {
      DeviceAddress = connected.Address,
      CodecInfo = info
    });
  }

  private void OnPlayerPropertiesChanged(PropertyChanges changes)
  {
    foreach (var prop in changes.Changed)
    {
      switch (prop.Key)
      {
        case "Status":
          UpdatePlaybackStatus(prop.Value as string);
          break;
        case "Track":
          if (prop.Value is IDictionary<string, object> track)
          {
            UpdateMetadata(track);
          }
          break;
        case "Position":
          if (prop.Value is uint pos)
          {
            PositionChanged?.Invoke(this, TimeSpan.FromMilliseconds(pos));
          }
          break;
      }
    }
  }

  private void UpdatePlaybackStatus(string? statusStr)
  {
    if (string.IsNullOrEmpty(statusStr))
    {
      return;
    }
    
    var status = statusStr.ToLower() switch
    {
      "playing" => BluetoothPlaybackStatus.Playing,
      "paused" => BluetoothPlaybackStatus.Paused,
      "stopped" => BluetoothPlaybackStatus.Stopped,
      "forward-seek" => BluetoothPlaybackStatus.ForwardSeek,
      "reverse-seek" => BluetoothPlaybackStatus.ReverseSeek,
      "error" => BluetoothPlaybackStatus.Error,
      _ => BluetoothPlaybackStatus.Stopped
    };
    
    PlaybackStatusChanged?.Invoke(this, status);
  }

  private void UpdateMetadata(IDictionary<string, object> track)
  {
    if (track == null)
    {
      return;
    }

    // No album art is read here, deliberately (AUD-17). The Track dict comes from BlueZ's
    // org.bluez.MediaPlayer1, whose only cover-art attribute is ImgHandle — an AVRCP cover-art
    // (OBEX BIP) handle, not a URL — and on the appliance BlueZ does not expose even that: no
    // ImgHandle in Track and no ObexPort on the player (measured 2026-09-29), with BlueZ's
    // experimental cover-art support off and obexd running without -E. Whether the phone would offer
    // cover art with that enabled is untested. Enabling it would change a Bluetooth stack RotaryPhone
    // shares, and the owner declined that 2026-09-30. Bluetooth album art on Linux comes from song
    // recognition only.
    var meta = new BluetoothPlaybackMetadata
    {
      Title = GetString(track, "Title"),
      Artist = GetString(track, "Artist"),
      Album = GetString(track, "Album"),
      Duration = track.ContainsKey("Duration")
        ? TimeSpan.FromMilliseconds(Convert.ToUInt32(track["Duration"]))
        : TimeSpan.Zero
    };

    _logger.LogDebug("AVRCP metadata: {Title} by {Artist} (album: {Album})",
      meta.Title, meta.Artist, meta.Album);

    // AUD-15 follow-up: a new title|artist is a track change, and the phone pauses the A2DP stream for a
    // moment around it. Tell the playback buffer, so that expected gap is not logged as a Warning. AVRCP
    // also re-sends unchanged metadata; only a changed key counts. The first track after connect is not a
    // boundary (priming covers the start).
    var trackKey = $"{meta.Title}|{meta.Artist}";
    var previousKey = Interlocked.Exchange(ref _lastAvrcpTrackKey, trackKey);
    if (previousKey != null && !string.Equals(previousKey, trackKey, StringComparison.Ordinal))
    {
      (_activeGenerator as BufferedSoundGenerator<float>)?.NotifyProducerBoundary();
    }

    MetadataChanged?.Invoke(this, meta);
  }

  private string GetString(IDictionary<string, object> dict, string key)
  {
    if (dict.TryGetValue(key, out var val) && val is string s)
    {
      return s;
    }
    return string.Empty;
  }

  // A2DP codec observability — Plan C Task 4 — reads BlueZ MediaTransport1.Codec
  // (byte) + Configuration (byte[]) properties and parses them via the pure
  // A2dpCodecConfigParser. Used by the API surface (BluetoothController.BuildStatus
  // → BluetoothStatusDto.CodecName / SampleRateHz / Bitpool) and by the
  // OnTransportPropertiesChanged handler that emits the A2dpCodecChanged event.
  // Returns null if no transport is attached or the read fails.
  public async Task<A2dpCodecInfo?> GetA2dpCodecInfoAsync(string deviceAddress, CancellationToken ct = default)
  {
    var transport = _mediaTransport;
    if (transport == null)
    {
      return null;
    }

    try
    {
      var codecId = await transport.GetAsync<byte>("Codec");
      var config = await transport.GetAsync<byte[]>("Configuration");
      if (config == null)
      {
        return null;
      }
      return Linux.A2dpCodecConfigParser.Parse(codecId, config);
    }
    catch (Exception ex)
    {
      _logger.LogDebug(ex, "GetA2dpCodecInfoAsync read failed for {Address}", deviceAddress);
      return null;
    }
  }
}

