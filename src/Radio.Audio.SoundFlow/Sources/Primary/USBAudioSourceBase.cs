using Microsoft.Extensions.Logging;
using Radio.Fingerprinting.Events;
using Radio.Core.Exceptions;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Audio.SoundFlow;
using Radio.Metrics;
using Radio.Fingerprinting.Services;
using Radio.Fingerprinting.Models;
using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Enums;
using SoundFlow.Structs;

namespace Radio.Audio.SoundFlow.Sources.Primary;

/// <summary>
/// Base class for USB audio sources that capture audio from USB audio input devices.
/// Provides common functionality for USB port reservation, sound component management,
/// live stream handling, and fingerprinting integration.
/// Routes captured audio to the SoundFlow playback pipeline via a BufferedSoundGenerator.
/// </summary>
public abstract class USBAudioSourceBase : PrimaryAudioSourceBase
{
  private readonly IAudioDeviceManager _deviceManager;
  private readonly Dictionary<string, object> _metadata = new();
  private readonly BackgroundIdentificationService? _identificationService;
  private readonly SoundFlowPlaybackService? _playbackService;
  private string? _reservedPort;
  private object? _soundComponent;
  private AudioCaptureDevice? _captureDevice;
  private AudioEngine? _audioEngine;

  /// <summary>Makes the capture engine. Tests replace it to run without sound hardware.</summary>
  internal Func<AudioEngine> EngineFactory { get; set; } = SerializedMiniAudioEngine.Create;

  private int _audioCaptureCallCount = 0;
  private BufferedSoundGenerator<float>? _soundGenerator;
  private string? _playbackId;
  private int _recoveryInProgress;

  /// <summary>
  /// Initializes a new instance of the <see cref="USBAudioSourceBase"/> class.
  /// </summary>
  /// <param name="logger">The logger instance.</param>
  /// <param name="deviceManager">The audio device manager.</param>
  /// <param name="identificationService">Optional fingerprinting service for track identification.</param>
  /// <param name="metricsCollector">Optional metrics collector for tracking playback metrics.</param>
  /// <param name="playbackService">Optional SoundFlow playback service for routing captured audio to output.</param>
  /// <param name="getActiveSource">Optional accessor for the audio manager's active source (see <see cref="PrimaryAudioSourceBase.IsActiveSource"/>).</param>
  protected USBAudioSourceBase(
    ILogger logger,
    IAudioDeviceManager deviceManager,
    BackgroundIdentificationService? identificationService = null,
    IMetricsCollector? metricsCollector = null,
    SoundFlowPlaybackService? playbackService = null,
    Func<IAudioSource?>? getActiveSource = null)
    : base(logger, metricsCollector, getActiveSource)
  {
    _deviceManager = deviceManager;
    _identificationService = identificationService;
    _playbackService = playbackService;

    // Subscribe to track identification events if service is available
    if (_identificationService != null)
    {
      _identificationService.TrackIdentified += OnTrackIdentified;
    }

    // Subscribe to stalled generator detection for self-healing
    if (_playbackService != null)
    {
      _playbackService.GeneratorStalled += OnGeneratorStalled;
    }
  }

  /// <inheritdoc/>
  public override TimeSpan? Duration => null; // Live stream has no duration

  /// <inheritdoc/>
  public override TimeSpan Position => TimeSpan.Zero; // Live stream has no position

  /// <inheritdoc/>
  public override bool IsSeekable => false; // Live input cannot be seeked

  /// <inheritdoc/>
  public override IReadOnlyDictionary<string, object> Metadata => _metadata;

  /// <summary>
  /// Gets the reserved USB port path, or null if not reserved.
  /// </summary>
  public string? ReservedUSBPort => _reservedPort;

  /// <summary>
  /// Gets the audio device manager.
  /// </summary>
  protected IAudioDeviceManager DeviceManager => _deviceManager;

  /// <summary>
  /// Gets the metadata dictionary for modification by derived classes.
  /// </summary>
  protected Dictionary<string, object> MetadataInternal => _metadata;

  /// <summary>
  /// Gets or sets the sound component. Can be accessed by derived classes.
  /// </summary>
  protected object? SoundComponent
  {
    get => _soundComponent;
    set => _soundComponent = value;
  }

  /// <inheritdoc/>
  public override object GetSoundComponent()
  {
    return _soundComponent ?? throw new InvalidOperationException("Audio source not initialized");
  }

  /// <summary>
  /// Reserves a USB port for this audio source.
  /// </summary>
  /// <param name="usbPort">The USB port path to reserve.</param>
  /// <exception cref="AudioDeviceConflictException">Thrown if the port is already in use.</exception>
  protected void ReserveUSBPort(string usbPort)
  {
    if (_deviceManager.IsUSBPortInUse(usbPort))
    {
      Logger.LogError("USB port {USBPort} is already in use", usbPort);
      State = AudioSourceState.Error;
      throw new AudioDeviceConflictException(
        $"USB port '{usbPort}' is already in use by another source",
        usbPort,
        Id);
    }

    _deviceManager.ReserveUSBPort(usbPort, Id);
    _reservedPort = usbPort;
    _metadata["USBPort"] = usbPort;
  }

  /// <summary>
  /// Releases the reserved USB port if one is held.
  /// </summary>
  protected void ReleaseUSBPort()
  {
    if (_reservedPort != null)
    {
      _deviceManager.ReleaseUSBPort(_reservedPort);
      Logger.LogDebug("Released USB port {USBPort}", _reservedPort);
      _reservedPort = null;
    }
  }

  /// <summary>
  /// Sets default metadata for the USB audio source when no track is identified.
  /// Derived classes should provide specific values via properties.
  /// </summary>
  /// <param name="title">The default title for this source.</param>
  /// <param name="sourceName">The source name (e.g., "Vinyl", "Bluetooth").</param>
  /// <param name="deviceName">The device name (e.g., "Turntable", "USB Device").</param>
  protected void SetDefaultMetadata(string title, string sourceName, string deviceName)
  {
    MetadataInternal[StandardMetadataKeys.Title] = title;
    MetadataInternal[StandardMetadataKeys.Artist] = StandardMetadataKeys.DefaultArtist;
    MetadataInternal[StandardMetadataKeys.Album] = StandardMetadataKeys.DefaultAlbum;
    MetadataInternal[StandardMetadataKeys.AlbumArtUrl] = StandardMetadataKeys.DefaultAlbumArtUrl;
    MetadataInternal["Source"] = sourceName;
    MetadataInternal["Device"] = deviceName;
  }

  /// <summary>How <see cref="SelectCaptureDevice"/> decided (AUD-13).</summary>
  internal enum CaptureDeviceMatch
  {
    /// <summary>A physical input's name contains the configured port.</summary>
    Matched,

    /// <summary>The port is empty or whitespace.</summary>
    PortNotConfigured,

    /// <summary>No physical input's name contains the port.</summary>
    NoMatch
  }

  /// <summary>
  /// Picks the capture device for a configured port: the first whose name contains it
  /// (case-insensitive), skipping PipeWire "Monitor of …" loopbacks of output sinks. There is no
  /// fallback — an empty port or a port that matches nothing selects nothing (AUD-13). Pure, so it is
  /// tested without audio hardware.
  /// </summary>
  internal static (int Index, CaptureDeviceMatch Outcome) SelectCaptureDevice(
    IReadOnlyList<string> deviceNames, string? usbPort)
  {
    if (string.IsNullOrWhiteSpace(usbPort))
    {
      return (-1, CaptureDeviceMatch.PortNotConfigured);
    }

    for (var i = 0; i < deviceNames.Count; i++)
    {
      if (!IsMonitor(deviceNames[i])
          && deviceNames[i].Contains(usbPort, StringComparison.OrdinalIgnoreCase))
      {
        return (i, CaptureDeviceMatch.Matched);
      }
    }

    return (-1, CaptureDeviceMatch.NoMatch);
  }

  private static bool IsMonitor(string deviceName) =>
    deviceName.StartsWith("Monitor of", StringComparison.OrdinalIgnoreCase);

  /// <summary>
  /// Initializes the USB audio capture on the specified port.
  /// </summary>
  /// <param name="usbPort">The USB port to use.</param>
  /// <param name="cancellationToken">Cancellation token.</param>
  /// <returns>A task representing the async operation.</returns>
  protected virtual async Task InitializeUSBCaptureAsync(string usbPort, CancellationToken cancellationToken = default)
  {
    await base.InitializeAsync(cancellationToken);

    // AUD-13 (owner ruling 2026-09-07, extended 2026-09-29): an empty port is a configuration fault,
    // not "any device". Checked before the port is reserved — reserving "" made two unconfigured sources
    // collide on the empty string.
    if (string.IsNullOrWhiteSpace(usbPort))
    {
      Logger.LogWarning(
        "{SourceName}: no USB capture device configured (USBPort is empty) — not binding to any input. " +
        "Set its USBPort to part of a capture device's name.",
        Name);
      State = AudioSourceState.Error;
      throw new USBCaptureDeviceNotFoundException($"{Name}: USBPort is not configured");
    }

    ReserveUSBPort(usbPort);

    try
    {
      // Create SoundFlow MiniAudioEngine for audio capture.
      //
      // Via SerializedMiniAudioEngine.Create so the construction — which runs
      // ma_context_init and an initial device probe — and every later native device call on
      // this engine take NativeAudioDeviceGate. Constructing a raw MiniAudioEngine here would
      // put an ungated native enumeration alongside the shared engine's.
      _audioEngine = EngineFactory();

      // Find the capture device whose name contains the configured port. No fallback: binding to
      // "the first device" chose the input by enumeration order, which on the appliance made
      // GenericUSB an alias of Vinyl and could equally have picked the speakers' own loopback.
      var captureDevices = _audioEngine.CaptureDevices;
      var deviceNames = captureDevices.Select(d => d.Name).ToArray();
      var (index, outcome) = SelectCaptureDevice(deviceNames, usbPort);
      if (outcome != CaptureDeviceMatch.Matched)
      {
        Logger.LogWarning(
          "{SourceName}: no capture device matches USBPort {USBPort} — not binding to any input. " +
          "Physical inputs available: {Devices}",
          Name, usbPort,
          string.Join(", ", deviceNames.Where(n => !IsMonitor(n)).Select(n => $"'{n}'")));
        throw new USBCaptureDeviceNotFoundException($"{Name}: no capture device matches USBPort '{usbPort}'");
      }

      var targetDevice = captureDevices[index];

      // Match the capture sample rate to the playback engine to avoid rate mismatch
      // (44.1kHz capture into 48kHz playback causes ~8% silence padding = faint audio)
      var captureFormat = _playbackService != null
        ? _playbackService.GetAudioFormat()
        : AudioFormat.Cd;
      _captureDevice = _audioEngine.InitializeCaptureDevice(targetDevice, captureFormat);

      // Subscribe to audio capture events
      _captureDevice.OnAudioProcessed += OnAudioCaptured;

      // Store the capture device as the sound component
      _soundComponent = _captureDevice;

      Logger.LogInformation(
        "{SourceName} initialized on USB port {USBPort} using device: {DeviceName}",
        Name, usbPort, targetDevice.Name);
      State = AudioSourceState.Ready;
    }
    catch (Exception ex)
    {
      // A refusal was already explained by its own Warning; only unexpected failures log an Error here.
      if (ex is not USBCaptureDeviceNotFoundException)
      {
        Logger.LogError(ex, "Failed to initialize {SourceName} audio capture on {USBPort}", Name, usbPort);
      }
      CleanupCaptureDevice();
      ReleaseUSBPort();
      State = AudioSourceState.Error;
      throw;
    }
  }

  /// <summary>
  /// Called when audio samples are captured from the USB device.
  /// Feeds captured samples into the BufferedSoundGenerator for playback output.
  /// </summary>
  /// <param name="samples">The captured audio samples.</param>
  /// <param name="capability">The device capability (should be Record for capture).</param>
  protected virtual void OnAudioCaptured(Span<float> samples, Capability capability)
  {
    // Log audio capture statistics periodically (every 100th call to avoid log spam)
    // Use Interlocked for thread-safe counter increment
    if (System.Threading.Interlocked.Increment(ref _audioCaptureCallCount) % 100 == 0)
    {
      Logger.LogDebug(
        "{SourceName} audio capture - Samples: {SampleCount}, Capability: {Capability}, State: {State}",
        Name, samples.Length, capability, State);
    }

    // Route captured audio to the playback pipeline via the buffered generator
    _soundGenerator?.AddSamples(samples);
  }

  /// <summary>
  /// Cleans up the capture device and audio engine.
  /// </summary>
  private void CleanupCaptureDevice()
  {
    if (_captureDevice != null)
    {
      _captureDevice.OnAudioProcessed -= OnAudioCaptured;
      _captureDevice.Dispose();
      _captureDevice = null;
    }

    if (_audioEngine != null)
    {
      _audioEngine.Dispose();
      _audioEngine = null;
    }
  }

  /// <inheritdoc/>
  protected override async Task PlayCoreAsync(CancellationToken cancellationToken)
  {
    if (_soundComponent == null)
    {
      Logger.LogError("{SourceName} audio source not initialized - SoundComponent is null", Name);
      throw new InvalidOperationException($"{Name} audio source not initialized");
    }

    Logger.LogInformation(
      "Starting {SourceName} audio capture - Device: {Device}, USBPort: {USBPort}, State: {State}",
      Name,
      MetadataInternal.TryGetValue("Device", out var device) ? device : "unknown",
      _reservedPort ?? "none",
      State);

    try
    {
      _captureDevice?.Start();
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to start audio capture device for {SourceName}", Name);
      throw;
    }

    // Create a BufferedSoundGenerator to bridge captured audio to the SoundFlow playback pipeline
    if (_playbackService != null)
    {
      var engine = _playbackService.GetUnderlyingEngine();
      if (engine != null)
      {
        var format = _playbackService.GetAudioFormat();
        // Id itself, not a prefixed derivative. `$"usb-capture-{Id:N}"` CONTAINED the Id but was not
        // EQUAL to it — Id is a string, so the `:N` specifier was silently ignored — and
        // SoundFlowPlaybackService keys on ordinal equality, so AudioManager's gain and ducking
        // lookups missed. AUD-2. This one line covers the two concrete sources that reach it:
        // VinylAudioSource and GenericUSBAudioSource. BluetoothAudioSource also
        // derives from this class but overrides PlayCoreAsync without calling base, so it
        // does not reach this line and was fixed separately by 2bbd0eb5.
        _playbackId = Id;

        // Always create a fresh generator. The previous one was disposed by
        // PlaybackService.StopAsync (called at the top of PlayComponentAsync).
        // Reusing a disposed generator causes AddSamples to no-op and GenerateAudio
        // to fill silence — the root cause of audio dropout after long uptime.
        _soundGenerator = CreateCaptureGenerator(engine, format);

        var success = await _playbackService.PlayComponentAsync(
          _playbackId, _soundGenerator, Volume, cancellationToken);

        if (success)
        {
          Logger.LogInformation(
            "🔊 {SourceName} audio routed to playback output (PlaybackId={PlaybackId}, GeneratorId={GeneratorId})",
            Name, _playbackId, _soundGenerator.GeneratorId);
        }
        else
        {
          Logger.LogError(
            "Failed to route {SourceName} audio to playback output", Name);
        }
      }
      else
      {
        Logger.LogWarning(
          "{SourceName}: SoundFlow engine not available - captured audio will not play through speakers",
          Name);
      }
    }
    else
    {
      Logger.LogWarning(
        "{SourceName}: SoundFlowPlaybackService not available - captured audio will not play through speakers",
        Name);
    }
  }

  /// <inheritdoc/>
  protected override Task PauseCoreAsync(CancellationToken cancellationToken)
  {
    Logger.LogInformation("Pausing {SourceName} audio (stopping capture + playback)", Name);

    try
    {
      _captureDevice?.Stop();
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Failed to stop audio capture device during pause for {SourceName}", Name);
    }

    // Pause the SoundFlow playback component so buffered audio stops flowing to output
    if (_playbackId != null && _playbackService != null)
    {
      _playbackService.Pause(_playbackId);
    }

    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  protected override Task ResumeCoreAsync(CancellationToken cancellationToken)
  {
    Logger.LogInformation("Resuming {SourceName} audio", Name);

    // Resume the SoundFlow playback component before restarting capture
    if (_playbackId != null && _playbackService != null)
    {
      _playbackService.Resume(_playbackId);
    }

    return PlayCoreAsync(cancellationToken);
  }

  /// <inheritdoc/>
  protected override async Task StopCoreAsync(CancellationToken cancellationToken)
  {
    Logger.LogInformation("Stopping {SourceName} audio capture", Name);

    try
    {
      _captureDevice?.Stop();
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Failed to stop audio capture device for {SourceName}", Name);
    }

    // Disconnect from the playback pipeline
    if (_playbackService != null && _playbackId != null)
    {
      Logger.LogDebug(
        "Removing {SourceName} from SoundFlow mixer (PlaybackId={PlaybackId})",
        Name, _playbackId);
      await _playbackService.StopAsync(_playbackId, cancellationToken);
      _playbackId = null;
      _soundGenerator = null; // Disposed by StopAsync
    }
  }

  /// <summary>Creates the buffer between the capture and the mixer. Called for every start.</summary>
  protected internal virtual BufferedSoundGenerator<float> CreateCaptureGenerator(AudioEngine engine, AudioFormat format) =>
    new(engine, format, Logger, metricsCollector: MetricsCollector);

  /// <summary>Rebuilds the capture pipeline after a stall. Overridden by a source whose stop does more than that.</summary>
  protected virtual async Task RestartCaptureAsync()
  {
    await StopCoreAsync(CancellationToken.None);
    await PlayCoreAsync(CancellationToken.None);
  }

  private void OnGeneratorStalled(string sourceId)
  {
    if (sourceId != _playbackId)
    {
      return;
    }
    if (Interlocked.CompareExchange(ref _recoveryInProgress, 1, 0) != 0)
    {
      Logger.LogDebug("{SourceName}: stall recovery already in progress, skipping", Name);
      return;
    }

    Logger.LogWarning(
      "🔴 {SourceName}: generator stalled — recreating capture pipeline (PlaybackId={PlaybackId})",
      Name, _playbackId);

    _ = Task.Run(async () =>
    {
      try
      {
        await RestartCaptureAsync();
        Logger.LogInformation("🟢 {SourceName}: capture pipeline recreated after stall", Name);
      }
      catch (Exception ex)
      {
        Logger.LogError(ex, "Failed to recreate capture pipeline for {SourceName} after stall", Name);
      }
      finally
      {
        Interlocked.Exchange(ref _recoveryInProgress, 0);
      }
    });
  }

  /// <summary>
  /// Handles the TrackIdentified event from the fingerprinting service.
  /// Updates metadata with identified track information.
  /// </summary>
  /// <param name="sender">The event sender.</param>
  /// <param name="e">The event arguments containing track metadata.</param>
  private void OnTrackIdentified(object? sender, TrackIdentifiedEventArgs e)
  {
    // TrackIdentified is broadcast to every subscriber, not just the source the
    // audio came from. Only the active source may adopt an identification —
    // fingerprinting always taps the active source's audio.
    if (!IsActiveSource)
    {
      return;
    }

    // Only update metadata if this is the active source
    if (State != AudioSourceState.Playing && State != AudioSourceState.Paused)
    {
      return;
    }

    // Update metadata with fingerprinted track information using StandardMetadataKeys
    UpdateMetadataFromFingerprint(e.Track, e.Confidence, e.IdentifiedAt);
  }

  /// <summary>
  /// Updates metadata from fingerprinted track information.
  /// Can be overridden by derived classes to customize behavior.
  /// </summary>
  /// <remarks>
  /// ⚠ This default REPLACES Title/Artist/Album/AlbumArtUrl unconditionally, which is right
  /// for a capture source with no metadata of its own (vinyl, line-in) and wrong for one that
  /// has some. <c>BluetoothAudioSource</c> (Radio.Infrastructure) overrides it to do nothing and applies the
  /// AUD-1 per-field rule in its own handler instead. The log line lives here rather than in
  /// the caller so that an override which writes nothing does not log that it updated anything.
  /// </remarks>
  /// <param name="track">The identified track metadata.</param>
  /// <param name="confidence">The confidence level of the identification.</param>
  /// <param name="identifiedAt">When the track was identified.</param>
  protected virtual void UpdateMetadataFromFingerprint(TrackMetadata track, double confidence, DateTime identifiedAt)
  {
    Logger.LogInformation(
      "Updating {SourceName} metadata from fingerprinting: {Title} by {Artist} (confidence: {Confidence:P0})",
      Name, track.Title, track.Artist, confidence);

    // Store current source/device info to restore later
    var sourceInfo = _metadata.TryGetValue("Source", out var source) ? source : null;
    var deviceInfo = _metadata.TryGetValue("Device", out var device) ? device : null;

    // Update standard metadata fields
    _metadata[StandardMetadataKeys.Title] = track.Title;
    _metadata[StandardMetadataKeys.Artist] = track.Artist;
    _metadata[StandardMetadataKeys.Album] = track.Album ?? StandardMetadataKeys.DefaultAlbum;
    
    // Use CoverArtUrl from fingerprinting if available, otherwise use default
    _metadata[StandardMetadataKeys.AlbumArtUrl] = !string.IsNullOrEmpty(track.CoverArtUrl)
      ? track.CoverArtUrl
      : StandardMetadataKeys.DefaultAlbumArtUrl;

    // Add optional metadata if available
    if (track.Genre != null)
    {
      _metadata[StandardMetadataKeys.Genre] = track.Genre;
    }

    if (track.ReleaseYear.HasValue)
    {
      _metadata[StandardMetadataKeys.Year] = track.ReleaseYear.Value;
    }

    if (track.TrackNumber.HasValue)
    {
      _metadata[StandardMetadataKeys.TrackNumber] = track.TrackNumber.Value;
    }

    // Restore source/device information
    if (sourceInfo != null)
    {
      _metadata["Source"] = sourceInfo;
    }
    if (deviceInfo != null)
    {
      _metadata["Device"] = deviceInfo;
    }

    // Add fingerprinting metadata
    _metadata["IdentificationConfidence"] = confidence;
    _metadata["IdentifiedAt"] = identifiedAt;
  }

  /// <inheritdoc/>
  protected override async ValueTask DisposeAsyncCore()
  {
    // Unsubscribe from events
    if (_playbackService != null)
    {
      _playbackService.GeneratorStalled -= OnGeneratorStalled;
    }
    if (_identificationService != null)
    {
      _identificationService.TrackIdentified -= OnTrackIdentified;
    }

    // Disconnect from the playback pipeline
    if (_playbackService != null && _playbackId != null)
    {
      await _playbackService.StopAsync(_playbackId);
      _playbackId = null;
      _soundGenerator = null; // Disposed by StopAsync
    }
    else
    {
      _soundGenerator?.Dispose();
      _soundGenerator = null;
    }

    CleanupCaptureDevice();
    ReleaseUSBPort();
    _soundComponent = null;
    await base.DisposeAsyncCore();
  }
}

/// <summary>
/// A USB audio source refused to bind because its configured port is empty or matches no capture device
/// (AUD-13). The source is left in <see cref="AudioSourceState.Error"/>; the reason is in its Warning.
/// </summary>
public sealed class USBCaptureDeviceNotFoundException : InvalidOperationException
{
  public USBCaptureDeviceNotFoundException(string message) : base(message) { }
}
