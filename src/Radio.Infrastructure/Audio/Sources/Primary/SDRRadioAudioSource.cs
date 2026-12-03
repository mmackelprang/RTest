using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Exceptions;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Fingerprinting;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.Audio.SoundFlow;
using Radio.Configuration.Abstractions;
using Radio.Configuration.Models;
using Radio.Metrics;
using Radio.Fingerprinting.Services;
using Radio.Fingerprinting.Models;
using RTLSDRCore;
using RTLSDRCore.Bands;
using RTLSDRCore.Enums;

namespace Radio.Infrastructure.Audio.Sources.Primary;

/// <summary>
/// RTL-SDR software-defined radio audio source.
/// Wraps RTLSDRCore.RadioReceiver and provides async IRadioControl interface.
/// Translates RTLSDRCore events to Radio.Core events for unified API surface.
/// </summary>
public class SDRRadioAudioSource : PrimaryAudioSourceBase, Radio.Core.Interfaces.Audio.IRadioControl, ILiveBandSweeper
{
  private readonly RadioReceiver _radioReceiver;
  private readonly SdrDeviceGate? _deviceGate;
  private readonly IScanStationMap? _scanStationMap;
  // True between this source's gate claim in StartupAsync and its release.
  private bool _holdsDeviceGate;
  private readonly IOptionsMonitor<RadioOptions> _radioOptions;
  private readonly BackgroundIdentificationService? _identificationService;
  private readonly SoundFlowPlaybackService? _playbackService;
  private readonly IConfigurationManager? _configurationManager;
  private readonly Dictionary<string, object> _metadata = new();
  private Frequency _frequencyStep;
  private int _deviceVolume;
  private bool _isScanning;
  private ScanDirection? _scanDirection;
  private Task? _scanTask;
  private CancellationTokenSource? _scanCts;
  private BufferedSoundGenerator<float>? _soundGenerator;
  private string? _playbackId;
  private bool _hasRestoredPreferences;

  // Task #80 v4 — the last-decoded call sign from the receiver's PI code,
  // computed once per PI event via NRSC-4-B Annex D
  // (<see cref="RbdsCallSignDecoder"/>). PI is broadcast on every RDS
  // frame and does not rotate, so a single decode at first RDS lock
  // produces a stable identifier — no histogram, no sliding window, no
  // call-sign-shape heuristic. Reset to null on frequency change.
  // <para>
  // The previous three attempts at this problem (v1 event-driven sampling,
  // v2 frequency-window + shape boost, v3 lock-and-hold) all relied on PS
  // rotation patterns and all failed live UAT because real broadcasters
  // spend 60-80% of airtime broadcasting song titles / DJ names / phone
  // numbers in PS. PI is the industry-standard answer.
  // </para>
  private string? _decodedCallSign;

  /// <summary>
  /// Initializes a new instance of the <see cref="SDRRadioAudioSource"/> class.
  /// </summary>
  /// <param name="logger">The logger instance.</param>
  /// <param name="radioReceiver">The RTLSDRCore radio receiver.</param>
  /// <param name="radioOptions">Radio configuration options.</param>
  /// <param name="metricsCollector">Optional metrics collector for tracking radio operations.</param>
  /// <param name="identificationService">Optional fingerprinting service for track identification.</param>
  /// <param name="playbackService">Optional SoundFlow playback service for audio output.</param>
  /// <param name="configurationManager">Optional configuration manager for restoring persisted preferences.</param>
  /// <param name="getActiveSource">Optional accessor for the audio manager's active source (see <see cref="PrimaryAudioSourceBase.IsActiveSource"/>).</param>
  /// <param name="deviceGate">
  /// Optional SDR device gate (AUD-76). When supplied, <see cref="StartupAsync"/> claims it
  /// before starting the receiver and <see cref="ShutdownAsync"/> releases it afterwards.
  /// </param>
  /// <param name="scanStationMap">
  /// Optional band maps for Scan Up/Down (AUD-100). When supplied, a scan hops between the
  /// stations of the band's fresh map instead of seeking live, and every station a live seek
  /// stops on is recorded there. When null, every scan seeks live and nothing is recorded.
  /// </param>
  public SDRRadioAudioSource(
    ILogger<SDRRadioAudioSource> logger,
    RadioReceiver radioReceiver,
    IOptionsMonitor<RadioOptions> radioOptions,
    IMetricsCollector? metricsCollector = null,
    BackgroundIdentificationService? identificationService = null,
    SoundFlowPlaybackService? playbackService = null,
    IConfigurationManager? configurationManager = null,
    Func<IAudioSource?>? getActiveSource = null,
    SdrDeviceGate? deviceGate = null,
    IScanStationMap? scanStationMap = null)
    : base(logger, metricsCollector, getActiveSource)
  {
    _radioReceiver = radioReceiver ?? throw new ArgumentNullException(nameof(radioReceiver));
    _deviceGate = deviceGate;
    _scanStationMap = scanStationMap;
    _radioOptions = radioOptions ?? throw new ArgumentNullException(nameof(radioOptions));
    _identificationService = identificationService;
    _playbackService = playbackService;
    _configurationManager = configurationManager;

    // Initialize from configuration
    var options = _radioOptions.CurrentValue;
    _frequencyStep = Frequency.FromMegahertz(options.DefaultFMStepMHz);
    _deviceVolume = options.DefaultDeviceVolume;

    // The receiver applies these to the device when it starts. They are read once, so a change on
    // the panel lasts until the next restart.
    _radioReceiver.Gain = options.TunerGainDb;
    _radioReceiver.AutoGainEnabled = options.AutoGain;
    _radioReceiver.SquelchThreshold = options.SquelchThreshold;

    // Subscribe to RTLSDRCore events and translate to Radio.Core events
    _radioReceiver.FrequencyChanged += OnRTLSDRFrequencyChanged;
    _radioReceiver.SignalStrengthUpdated += OnRTLSDRSignalStrengthUpdated;
    _radioReceiver.StateChanged += OnRTLSDRStateChanged;

    // Task #80 v4 — the receiver fires ProgramIdChanged once per RDS lock
    // (and again on PI mutation, which only happens on tune). The handler
    // decodes the call sign via NRSC-4-B Annex D into _decodedCallSign.
    // Subscribed in the constructor so a PI decoded during a startup/scan
    // reaches us even before the first RdsStationNameStable read.
    _radioReceiver.ProgramIdChanged += OnRadioReceiverProgramIdChanged;

    // AUD-100: a live seek's stops go onto the band map as seek-observed stations.
    _radioReceiver.SeekStationFound += OnSeekStationFound;

    // AUD-103: a live seek steps past a known device spur (the band map's measured spur table, the
    // one list the peak rule, Scan and the BAND view's colours also read) instead of stopping on it.
    _radioReceiver.SeekSkips = Radio.Core.Models.BandMapStations.IsKnownSpur;

    // Subscribe to track identification events if service is available
    if (_identificationService != null)
    {
      _identificationService.TrackIdentified += OnTrackIdentified;
    }

    // Initialize metadata
    SetDefaultMetadata();
  }

  // Track if we've logged the first audio data received (to avoid spamming logs)
  private bool _hasLoggedFirstAudioData;
  private long _totalSamplesReceived;
  private long _silentCallbackCount;
  private Timer? _diagnosticTimer;

  // Pre-allocated stereo buffer for mono→stereo conversion (avoids per-callback allocation)
  private float[] _stereoBuffer = Array.Empty<float>();

  /// <summary>
  /// Handles audio data events from the RTL-SDR receiver.
  /// Delegates samples to the buffered sound generator.
  /// </summary>
  private void OnAudioDataAvailable(object? sender, AudioDataEventArgs e)
  {
    if (_soundGenerator == null)
    {
      return;
    }

    var sampleCount = e.SampleCount;

    if (e.Format.Channels >= 2)
    {
      // Native stereo from receiver (WFM stereo decode) — already interleaved L,R.
      // SampleCount is the interleaved count (L,R,L,R,...), pass through directly.
      _soundGenerator.AddSamples(e.Samples.AsSpan(0, sampleCount));
      _totalSamplesReceived += sampleCount / 2; // track mono-equivalent count
    }
    else
    {
      // Mono audio — duplicate each sample to both L and R channels.
      var stereoCount = sampleCount * 2;

      // Grow the pre-allocated stereo buffer if needed (rarely happens after first call)
      if (_stereoBuffer.Length < stereoCount)
      {
        _stereoBuffer = new float[stereoCount];
      }

      for (int i = 0; i < sampleCount; i++)
      {
        _stereoBuffer[i * 2] = e.Samples[i];     // Left
        _stereoBuffer[i * 2 + 1] = e.Samples[i]; // Right
      }

      _soundGenerator.AddSamples(_stereoBuffer.AsSpan(0, stereoCount));
      _totalSamplesReceived += sampleCount;
    }

    // Silence detection: warn if all samples are zero
    bool allSilent = true;
    for (int i = 0; i < sampleCount; i++)
    {
      if (Math.Abs(e.Samples[i]) > float.Epsilon)
      {
        allSilent = false;
        break;
      }
    }

    if (allSilent && sampleCount > 0)
    {
      _silentCallbackCount++;
      if (_silentCallbackCount % 100 == 1)
      {
        Logger.LogDebug(
          "SDR RADIO: Silent audio data received ({SampleCount} zero samples, silent callbacks: {SilentCount})",
          sampleCount, _silentCallbackCount);
      }
    }
    else
    {
      _silentCallbackCount = 0;
    }

    // Log first audio data received
    if (!_hasLoggedFirstAudioData)
    {
      _hasLoggedFirstAudioData = true;
      Logger.LogInformation(
        "SDR RADIO AUDIO FLOW STARTED: First audio data received from RTL-SDR " +
        "(Frequency: {Frequency}, Band: {Band}, {SampleCount} samples, {Channels}ch)",
        CurrentFrequency.ToDisplayString(), CurrentBand, sampleCount, e.Format.Channels);
    }
  }

  #region IAudioSource Properties

  /// <inheritdoc/>
  public override string Name => "SDR Radio (RTL-SDR)";

  /// <inheritdoc/>
  public override AudioSourceType Type => AudioSourceType.Radio;

  /// <inheritdoc/>
  public override TimeSpan? Duration => null; // Live stream has no duration

  /// <inheritdoc/>
  public override TimeSpan Position => TimeSpan.Zero; // Live stream has no position

  /// <inheritdoc/>
  public override bool IsSeekable => false; // Live radio cannot be seeked

  /// <inheritdoc/>
  public override IReadOnlyDictionary<string, object> Metadata => _metadata;

  /// <inheritdoc/>
  public override object GetSoundComponent()
  {
    // Return the SDR sound generator for SoundFlow integration
    // This directly generates audio samples from RTLSDRCore's push-based audio
    // Note: The generator is created in PlayCoreAsync when we have access to the audio engine
    return _soundGenerator ?? throw new InvalidOperationException(
      "SDR sound generator not initialized. Call PlayAsync first.");
  }

  #endregion

  #region IRadioControl Lifecycle

  /// <inheritdoc/>
  public bool IsRunning => _radioReceiver.IsRunning;

  /// <inheritdoc/>
  public async Task<bool> StartupAsync(CancellationToken cancellationToken = default)
  {
    // AUD-76: take the dongle from any idle band sweep before opening it.
    // The claim cancels the sweep and waits (bounded) for it to close its handle.
    bool started;
    try
    {
      if (_deviceGate != null)
      {
        // Set first: ClaimForRadioAsync marks the gate held before it awaits,
        // so a cancelled wait must still release it below.
        _holdsDeviceGate = true;
        await _deviceGate.ClaimForRadioAsync(cancellationToken);
      }

      started = await Task.Run(() => _radioReceiver.Startup(), cancellationToken);
    }
    catch
    {
      ReleaseDeviceGateIfIdle();
      throw;
    }

    // Startup also returns false when the receiver is already running; only
    // release the claim when the receiver is not running. A failed Startup
    // has already closed the device, so the gate is free only once it is.
    if (!started)
    {
      ReleaseDeviceGateIfIdle();
    }

    return started;
  }

  /// <inheritdoc/>
  public async Task ShutdownAsync(CancellationToken cancellationToken = default)
  {
    // Stop any ongoing scan
    if (_isScanning)
    {
      await StopScanAsync(cancellationToken);
    }

    try
    {
      await Task.Run(() => _radioReceiver.Shutdown(), cancellationToken);
    }
    finally
    {
      ReleaseDeviceGateIfIdle();
    }
  }

  /// <summary>
  /// Releases this source's device-gate claim when it holds one and the
  /// receiver is not running.
  /// </summary>
  private void ReleaseDeviceGateIfIdle()
  {
    if (_deviceGate != null && _holdsDeviceGate && !_radioReceiver.IsRunning)
    {
      _holdsDeviceGate = false;
      _deviceGate.ReleaseFromRadio();
    }
  }

  #endregion

  #region ILiveBandSweeper (AUD-76)

  /// <inheritdoc/>
  public bool CanSweepLive => _radioReceiver.IsRunning && !_radioReceiver.IsScanning;

  /// <inheritdoc/>
  public string? LiveSweepRefusal(RTLSDRCore.Sweep.BandSweepPlan plan) => _radioReceiver.LiveSweepModeConflict(plan);

  /// <inheritdoc/>
  public Task<IReadOnlyList<RTLSDRCore.Sweep.ChannelLevel>> SweepLiveAsync(
    IReadOnlyList<long> channels,
    float gainDb,
    int samplesPerMeasurement,
    IProgress<RTLSDRCore.Sweep.BandSweepProgress>? progress,
    CancellationToken cancellationToken)
  {
    // SweepChannels blocks for the whole sweep (~15 s), so give it its own thread.
    return Task.Factory.StartNew(
      () => _radioReceiver.SweepChannels(channels, gainDb, progress, cancellationToken, samplesPerMeasurement),
      CancellationToken.None,
      TaskCreationOptions.LongRunning,
      TaskScheduler.Default);
  }

  /// <inheritdoc/>
  public Task<IReadOnlyList<RTLSDRCore.Sweep.ChannelLevel>> SweepLiveAsync(
    RTLSDRCore.Sweep.BandSweepPlan plan,
    float gainDb,
    int samplesPerMeasurement,
    IProgress<RTLSDRCore.Sweep.BandSweepProgress>? progress,
    CancellationToken cancellationToken)
  {
    // SweepPlan blocks for the whole sweep, so give it its own thread, as SweepChannels gets.
    return Task.Factory.StartNew(
      () => _radioReceiver.SweepPlan(plan, gainDb, progress, cancellationToken, samplesPerMeasurement),
      CancellationToken.None,
      TaskCreationOptions.LongRunning,
      TaskScheduler.Default);
  }

  #endregion

  #region IRadioControl Frequency Control

  /// <inheritdoc/>
  public Frequency CurrentFrequency => new(_radioReceiver.CurrentFrequency);

  /// <inheritdoc/>
  /// <exception cref="ArgumentOutOfRangeException">No band contains <paramref name="frequency"/> and the device cannot receive it.</exception>
  /// <exception cref="TunerCapabilityException">
  /// The frequency is in AM or Shortwave and the open device has no HF direct sampling (AUD-99).
  /// </exception>
  /// <exception cref="TunerRefusedException">
  /// The device refused the HF switch, the sample rate or the frequency (AUD-99): a hardware fault,
  /// not a bad argument.
  /// </exception>
  /// <remarks>
  /// AUD-95: the receiver infers the band from the frequency, so this tune can change band. The step
  /// follows the receiver's band as <see cref="TuneInBandAsync"/> does (see <see cref="FollowBandStep"/>),
  /// so a tune into another band takes that band's default step and a tune inside the current band
  /// keeps the user's step. The step is checked before the tune's result is turned into an
  /// exception: a refused tune can still leave the receiver on the new band, because the receiver
  /// records the band before it sets the frequency and resumes streaming.
  /// </remarks>
  public async Task SetFrequencyAsync(Frequency frequency, CancellationToken cancellationToken = default)
  {
    RTLSDRCore.Enums.BandType bandBefore = _radioReceiver.CurrentBand.Type;
    TuneResult result = await Task.Run(() => _radioReceiver.TrySetFrequency(frequency.Hertz), cancellationToken);
    FollowBandStep(bandBefore);
    switch (result)
    {
      case TuneResult.OutOfRange:
        throw new ArgumentOutOfRangeException(nameof(frequency),
          $"Failed to set frequency to {frequency.ToDisplayString()}");
      case TuneResult.Unsupported:
        throw NoHfDirectSampling(frequency.ToDisplayString());
      case TuneResult.Refused:
        throw new TunerRefusedException(
          $"The tuner refused {frequency.ToDisplayString()} ({_radioReceiver.CurrentBand.Name})");
    }
  }

  /// <summary>
  /// The exception for a band the device can never receive: it has no HF direct sampling (AUD-99).
  /// </summary>
  private TunerCapabilityException NoHfDirectSampling(string what) =>
    new($"{what} needs HF direct sampling, which this SDR device does not have " +
      $"(product '{_radioReceiver.DeviceInfo.Product}'; see RTLSDR:HfDirectSampling)");

  /// <inheritdoc/>
  public async Task StepFrequencyUpAsync(CancellationToken cancellationToken = default)
  {
    await Task.Run(() => _radioReceiver.TuneFrequencyUp(_frequencyStep.Hertz), cancellationToken);
  }

  /// <inheritdoc/>
  public async Task StepFrequencyDownAsync(CancellationToken cancellationToken = default)
  {
    await Task.Run(() => _radioReceiver.TuneFrequencyDown(_frequencyStep.Hertz), cancellationToken);
  }

  /// <inheritdoc/>
  public Frequency FrequencyStep => _frequencyStep;

  /// <inheritdoc/>
  public Task SetFrequencyStepAsync(Frequency step, CancellationToken cancellationToken = default)
  {
    if (step.Hertz <= 0)
    {
      throw new ArgumentOutOfRangeException(nameof(step), "Frequency step must be greater than zero");
    }

    RTLSDRCore.Models.RadioBand band = _radioReceiver.CurrentBand;
    if (!IsAllowedStep(band, step.Hertz))
    {
      throw new FrequencyStepNotAllowedException(nameof(step), step.Hertz, band.Name, band.AllowedStepSizes);
    }

    _frequencyStep = step;
    return Task.CompletedTask;
  }

  /// <summary>
  /// True when <paramref name="stepHz"/> is one of <paramref name="band"/>'s allowed steps, or the
  /// band lists none (a custom band) (AUD-102).
  /// </summary>
  internal static bool IsAllowedStep(RTLSDRCore.Models.RadioBand band, long stepHz) =>
    band.AllowedStepSizes.Length == 0 || Array.IndexOf(band.AllowedStepSizes, stepHz) >= 0;

  /// <summary>
  /// Sets the step to the receiver's current band's default when the band type differs from
  /// <paramref name="bandBefore"/> (AUD-95) or the step is not one that band allows (AUD-105);
  /// otherwise leaves it alone, so a tune inside the band keeps a step the user chose.
  /// </summary>
  /// <remarks>
  /// Compares band types, so a tune from one custom band to another (each frequency outside every
  /// preset gets a new custom band) keeps the step. Only the in-memory step changes; nothing here
  /// writes the store. <c>PreferencesPersistenceService</c>'s periodic save reads
  /// <see cref="FrequencyStep"/> while radio is the active source, which is also how the step
  /// <see cref="SetBandAsync"/> sets reaches the store.
  /// </remarks>
  /// <param name="bandBefore">The receiver's band type before the tune.</param>
  /// <returns>True when the band type changed.</returns>
  private bool FollowBandStep(RTLSDRCore.Enums.BandType bandBefore)
  {
    RTLSDRCore.Models.RadioBand band = _radioReceiver.CurrentBand;
    bool bandChanged = band.Type != bandBefore;
    if (bandChanged || !IsAllowedStep(band, _frequencyStep.Hertz))
    {
      _frequencyStep = new Frequency(band.DefaultStepHz);
    }
    return bandChanged;
  }

  #endregion

  #region IRadioControl Scanning

  /// <inheritdoc/>
  public bool IsScanning => _isScanning;

  /// <inheritdoc/>
  public ScanDirection? ScanDirection => _scanDirection;

  /// <inheritdoc/>
  public int ScanStopThreshold => HfBands.Requires(_radioReceiver.CurrentBand.Type)
    ? _radioOptions.CurrentValue.HfScanStopThreshold
    : _radioOptions.CurrentValue.ScanStopThreshold;

  /// <inheritdoc/>
  public Task StartScanAsync(ScanDirection direction, CancellationToken cancellationToken = default)
  {
    if (_isScanning)
    {
      throw new InvalidOperationException("Scan already in progress");
    }

    _isScanning = true;
    _scanDirection = direction;
    _scanCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

    // Track scan started metric
    MetricsCollector?.Increment("radio.scan_started", 1.0, new Dictionary<string, string>
    {
      ["direction"] = direction.ToString().ToLowerInvariant()
    });

    // Start scan in background task
    _scanTask = Task.Run(() =>
    {
      try
      {
        bool ascending = direction == Radio.Core.Models.Audio.ScanDirection.Up;

        // AUD-100: a fresh band map turns the scan into hops between its stations, with no
        // stepping through the empty frequencies between. Anything else seeks live.
        ScanStationList? stations = TryGetScanStations(out string band, out string? whyNot);
        if (stations != null)
        {
          Logger.LogInformation(
            "Scan {Direction} from {Frequency} Hz hops between the {Count} stations of the {Band} band map (swept {ScannedAt:u})",
            ascending ? "up" : "down", _radioReceiver.CurrentFrequency, stations.StationsHz.Count, band, stations.ScannedAtUtc);
          _radioReceiver.ScanStations(stations.StationsHz, ascending, stations.MinGapHz);
          return;
        }

        Logger.LogInformation("Scan {Direction} from {Frequency} Hz seeks live on band {Band} ({Reason})",
          ascending ? "up" : "down", _radioReceiver.CurrentFrequency, band, whyNot);

        // Convert ScanStopThreshold (0-100 UI scale) to 0.0-1.0 for RadioReceiver
        var threshold = ScanStopThreshold / 100.0f;
        if (ascending)
        {
          _radioReceiver.ScanFrequencyUp(_frequencyStep.Hertz, threshold);
        }
        else
        {
          _radioReceiver.ScanFrequencyDown(_frequencyStep.Hertz, threshold);
        }
      }
      finally
      {
        _isScanning = false;
        _scanDirection = null;
        RequestIdentificationAfterTune();
      }
    }, _scanCts.Token);

    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  public async Task StopScanAsync(CancellationToken cancellationToken = default)
  {
    if (!_isScanning)
    {
      return;
    }

    _radioReceiver.CancelScan();
    _scanCts?.Cancel();

    // Track scan stopped metric
    MetricsCollector?.Increment("radio.scan_stopped");

    if (_scanTask != null)
    {
      try
      {
        await _scanTask;
      }
      catch (OperationCanceledException)
      {
        // Expected when canceling scan
      }
    }

    _isScanning = false;
    _scanDirection = null;
    _scanCts?.Dispose();
    _scanCts = null;
    _scanTask = null;
  }

  #endregion

  #region IRadioControl Band and Modulation

  /// <inheritdoc/>
  public RadioBand CurrentBand => MapBandFromRTLSDR(_radioReceiver.CurrentBand);

  /// <summary>
  /// Every band the RTL-SDR front end covers, from <c>BandPresets</c> — the same definitions the
  /// band list endpoint serves, so the two cannot disagree.
  /// </summary>
  public IReadOnlyList<RadioBand> SupportedBands { get; } =
    [RadioBand.FM, RadioBand.AM, RadioBand.SW, RadioBand.WB, RadioBand.VHF, RadioBand.AIR];

  /// <inheritdoc/>
  /// <exception cref="ArgumentException"><paramref name="band"/> is not a band this source supports.</exception>
  /// <exception cref="TunerCapabilityException">The band is AM or SW and the open device has no HF direct sampling (AUD-99).</exception>
  /// <exception cref="TunerRefusedException">
  /// The receiver could not switch: the device refused the HF switch, the sample rate or the
  /// frequency, or streaming could not resume (AUD-99).
  /// </exception>
  public async Task SetBandAsync(RadioBand band, CancellationToken cancellationToken = default)
  {
    var rtlBandType = MapBandTypeToRTLSDR(band);
    RTLSDRCore.Enums.BandType bandBefore = _radioReceiver.CurrentBand.Type;
    TuneResult result = await Task.Run(() => _radioReceiver.TrySetBand(rtlBandType), cancellationToken);

    // A refused switch can still leave the receiver on the new band (AUD-95 review): the step
    // follows it there before the result is turned into an exception.
    FollowBandStep(bandBefore);
    if (result == TuneResult.Unsupported)
    {
      throw NoHfDirectSampling($"The {band} band");
    }
    if (result != TuneResult.Success)
    {
      throw new TunerRefusedException($"The tuner refused the switch to the {band} band");
    }

    _frequencyStep = new Frequency(_radioReceiver.CurrentBand.DefaultStepHz); // Update step size to band default

    // Track band change metric
    MetricsCollector?.Increment("radio.band_changes", 1.0, new Dictionary<string, string>
    {
      ["band"] = band.ToString().ToLowerInvariant()
    });
  }

  /// <inheritdoc/>
  /// <remarks>
  /// One <c>RadioReceiver.TrySetBand(type, hz)</c> call. The range check comes first because
  /// <c>TrySetBand</c> clamps an out-of-range frequency into the band without reporting it.
  /// Since AUD-99 <c>TrySetBand</c> reports a band the device has no HF direct sampling for
  /// (<see cref="TunerCapabilityException"/> here), and a refused HF switch, sample rate or
  /// frequency, a throw while switching, or streaming that cannot be restarted
  /// (<see cref="TunerRefusedException"/> here).
  /// </remarks>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="frequency"/> is outside <paramref name="band"/>.</exception>
  /// <exception cref="TunerCapabilityException">The band is AM or SW and the open device has no HF direct sampling (AUD-99).</exception>
  /// <exception cref="TunerRefusedException">The receiver or the device refused the tune.</exception>
  public async Task TuneInBandAsync(RadioBand band, Frequency frequency, CancellationToken cancellationToken = default)
  {
    RTLSDRCore.Enums.BandType rtlBandType = MapBandTypeToRTLSDR(band);
    RTLSDRCore.Models.RadioBand preset = RTLSDRCore.Bands.BandPresets.GetBand(rtlBandType);
    if (!preset.ContainsFrequency(frequency.Hertz))
    {
      throw new ArgumentOutOfRangeException(nameof(frequency),
        $"{frequency.ToDisplayString()} is outside the {band} band");
    }

    RTLSDRCore.Enums.BandType bandBefore = _radioReceiver.CurrentBand.Type;
    TuneResult result = await Task.Run(() => _radioReceiver.TrySetBand(rtlBandType, frequency.Hertz), cancellationToken);

    // The band's default step when the band changed, or (AUD-105 review) when the step is not one
    // the band allows; the same rule as a frequency-only tune (AUD-95). Before the result is turned
    // into an exception, since a refused switch can still leave the receiver on the new band.
    bool bandChanged = FollowBandStep(bandBefore);
    if (result == TuneResult.Unsupported)
    {
      throw NoHfDirectSampling($"The {band} band");
    }
    if (result != TuneResult.Success)
    {
      // A receiver fault, not a bad argument: callers map ArgumentOutOfRangeException to a 400.
      throw new TunerRefusedException(
        $"The receiver failed to switch to the {band} band at {frequency.ToDisplayString()}");
    }

    if (bandChanged)
    {
      MetricsCollector?.Increment("radio.band_changes", 1.0, new Dictionary<string, string>
      {
        ["band"] = band.ToString().ToLowerInvariant()
      });
    }
  }

  #endregion

  #region IRadioControl Audio Control

  /// <inheritdoc/>
  /// <remarks>
  /// Uses 'new' keyword because both PrimaryAudioSourceBase and IRadioControl define Volume.
  /// IRadioControl requires synchronization with DeviceVolume property.
  /// </remarks>
  public new float Volume
  {
    get => _radioReceiver.Volume;
    set
    {
      var clampedValue = Math.Clamp(value, 0.0f, 1.0f);
      _radioReceiver.Volume = clampedValue;
      base.Volume = clampedValue; // Maintain consistency with base class
      _deviceVolume = (int)Math.Round(clampedValue * 100);
    }
  }

  /// <inheritdoc/>
  public int DeviceVolume
  {
    get => _deviceVolume;
    set
    {
      _deviceVolume = Math.Clamp(value, 0, 100);
      _radioReceiver.Volume = _deviceVolume / 100.0f;
    }
  }

  /// <inheritdoc/>
  public bool IsMuted
  {
    get => _radioReceiver.IsMuted;
    set => _radioReceiver.IsMuted = value;
  }

  /// <inheritdoc/>
  public float SquelchThreshold
  {
    get => _radioReceiver.SquelchThreshold;
    set => _radioReceiver.SquelchThreshold = Math.Clamp(value, 0.0f, 1.0f);
  }

  #endregion

  #region IRadioControl Equalizer

  /// <inheritdoc/>
  public RadioEqualizerMode EqualizerMode => RadioEqualizerMode.Off; // RTL-SDR doesn't have EQ

  /// <inheritdoc/>
  public Task SetEqualizerModeAsync(RadioEqualizerMode mode, CancellationToken cancellationToken = default)
  {
    // RTL-SDR doesn't support equalizer modes
    // Silently ignore to maintain compatibility
    return Task.CompletedTask;
  }

  #endregion

  #region IRadioControl Gain Control

  /// <inheritdoc/>
  public bool AutoGainEnabled
  {
    get => _radioReceiver.AutoGainEnabled;
    set => _radioReceiver.AutoGainEnabled = value;
  }

  /// <inheritdoc/>
  public float Gain
  {
    get => _radioReceiver.Gain;
    set => _radioReceiver.Gain = value;
  }

  #endregion

  #region IRadioControl State and Signal

  /// <inheritdoc/>
  public int SignalStrength => (int)(_radioReceiver.SignalStrength * 100);

  /// <inheritdoc/>
  public bool IsStereo => _radioReceiver.StereoDetected; // true when the stereo decoder judges the 19 kHz pilot locked (AUD-109)

  /// <inheritdoc/>
  public string? RdsStationName => _radioReceiver.RdsStationName;

  /// <inheritdoc/>
  /// <remarks>
  /// Task #80 v4 — returns the deterministic NRSC-4-B Annex D call-sign
  /// decode of the receiver's current PI code. Null when:
  /// <list type="bullet">
  ///   <item>RDS hasn't locked yet (no PI received)</item>
  ///   <item>The PI is outside the 4-letter K/W North-American range (3-letter
  ///         stations, LP, international, unencodable)</item>
  ///   <item>The receiver doesn't expose PI (non-RDS modulation or stub)</item>
  /// </list>
  /// Callers (e.g. the save-preset dialog) should fall back to
  /// band + frequency in any of those cases rather than the live rolling PS
  /// — the live PS catches mid-rotation fragments and is exactly what we're
  /// trying to avoid here.
  /// </remarks>
  public string? RdsStationNameStable => _decodedCallSign;

  /// <inheritdoc/>
  public string? RdsProgramType => _radioReceiver.RdsProgramTypeName;

  /// <inheritdoc/>
  public string? RdsRadioText => _radioReceiver.RdsRadioText;

  /// <inheritdoc/>
  public ushort? RdsProgramId => _radioReceiver.RdsProgramId;

  /// <inheritdoc/>
  public Task<bool> GetPowerStateAsync(CancellationToken cancellationToken = default)
  {
    return Task.FromResult(_radioReceiver.IsRunning);
  }

  /// <inheritdoc/>
  public async Task TogglePowerStateAsync(CancellationToken cancellationToken = default)
  {
    if (_radioReceiver.IsRunning)
    {
      await ShutdownAsync(cancellationToken);
    }
    else
    {
      await StartupAsync(cancellationToken);
    }
  }

  #endregion

  #region IRadioControl Events

  /// <inheritdoc/>
  /// <remarks>
  /// Uses 'new' keyword because both PrimaryAudioSourceBase and IRadioControl define StateChanged.
  /// Base class uses AudioSourceStateChangedEventArgs while IRadioControl uses RadioStateChangedEventArgs.
  /// Both events serve different purposes and are intentionally separate.
  /// </remarks>
  public new event EventHandler<RadioStateChangedEventArgs>? StateChanged;

  /// <inheritdoc/>
  public event EventHandler<RadioControlFrequencyChangedEventArgs>? FrequencyChanged;

  /// <inheritdoc/>
  public event EventHandler<RadioControlSignalStrengthEventArgs>? SignalStrengthUpdated;

  #endregion

  #region Event Translation (RTLSDRCore → Radio.Core)

  /// <summary>
  /// Translates RTLSDRCore FrequencyChanged event to Radio.Core event.
  /// </summary>
  private void OnRTLSDRFrequencyChanged(object? sender, RTLSDRCore.FrequencyChangedEventArgs e)
  {
    var oldFreq = new Frequency(e.OldFrequency);
    var newFreq = new Frequency(e.NewFrequency);

    // Track frequency change metric
    MetricsCollector?.Increment("radio.frequency_changes");

    // Task #80 v4 — the previous station's call sign is no longer
    // meaningful after a re-tune. Clear so the next station has to wait
    // for its own PI decode. (The RDS decoder also resets _piCode on
    // frequency change, but that's an internal RTLSDRCore detail; clearing
    // here makes the Infrastructure-level state machine explicit.)
    _decodedCallSign = null;

    RequestIdentificationAfterTune();

    FrequencyChanged?.Invoke(this, new RadioControlFrequencyChangedEventArgs(oldFreq, newFreq));
  }

  /// <summary>
  /// Fingerprint call policy (owner, 2026-10-07): a re-tune makes the next identification attempt immediate
  /// instead of waiting out the rest of the interval (15 s by default) — a new station is a new song — and the
  /// schedule restarts from that attempt rather than gaining an extra call. Only for the active source, and
  /// not while a scan is stepping through frequencies (each step would otherwise ask, and the audio between
  /// stations is noise); the scan's own exit asks once for wherever it stopped. The policy's hourly cap and
  /// failure back-off still apply.
  /// </summary>
  private void RequestIdentificationAfterTune()
  {
    if (_identificationService == null || _isScanning || !IsActiveSource)
    {
      return;
    }

    _identificationService.RequestImmediateIdentification();
  }

  /// <summary>
  /// Decodes the receiver's PI code into a call sign on the first RDS
  /// lock after tune (and on any subsequent PI change). Task #80 v4 —
  /// replaces the three prior PS-rotation-based attempts. PI is invariant
  /// per station, so a single decode produces the final stable
  /// identifier; no histogram, sliding window, or lock-and-hold needed.
  /// </summary>
  /// <remarks>
  /// The result may be null if the PI falls outside the 4-letter K/W
  /// range covered by NRSC-4-B Annex D (3-letter call signs, LP
  /// stations, international, unencodable). That's intentional — the
  /// save-preset seed chain then falls back to band + frequency, which
  /// is correct for those cases.
  /// </remarks>
  private void OnRadioReceiverProgramIdChanged(object? sender, ushort piCode)
  {
    _decodedCallSign = RbdsCallSignDecoder.DecodeCallSign(piCode);
  }

  /// <summary>
  /// The receiver's band as a band-map code (<c>FM</c>, <c>WB</c>, …), or null for a custom band,
  /// which has no code (AUD-100).
  /// </summary>
  private string? ReceiverBandCode()
  {
    BandType type = _radioReceiver.CurrentBand.Type;
    return type == BandType.Custom || !Enum.IsDefined(type) ? null : RTLSDRCore.Sweep.BandSweepPlans.BandCode(type);
  }

  /// <summary>
  /// The stations a scan from the receiver's frequency may hop between, or null when it must seek
  /// live (AUD-100). Never throws: any failure reading the map means a live seek.
  /// </summary>
  private ScanStationList? TryGetScanStations(out string band, out string? whyNot)
  {
    string? code = ReceiverBandCode();
    band = code ?? _radioReceiver.CurrentBand.Name;
    if (_scanStationMap == null)
    {
      whyNot = "no-band-maps";
      return null;
    }

    if (code == null)
    {
      whyNot = "custom-band";
      return null;
    }

    try
    {
      return _scanStationMap.GetScanStations(code, _radioReceiver.CurrentFrequency, out whyNot);
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Reading the {Band} band map for a scan failed; seeking live", code);
      whyNot = "map-read-failed";
      return null;
    }
  }

  /// <summary>
  /// A live seek stopped on a signal: record it on the band map as seek-observed (AUD-100). Runs on
  /// the scan's thread; the receiver logs and swallows anything thrown here.
  /// </summary>
  private void OnSeekStationFound(object? sender, SeekStationFoundEventArgs e)
  {
    string? code = ReceiverBandCode();
    if (_scanStationMap == null || code == null)
    {
      return;
    }

    _scanStationMap.RecordSeekStation(code, e.FrequencyHz, e.Strength);
  }

  /// <summary>
  /// Translates RTLSDRCore SignalStrengthUpdated event to Radio.Core event.
  /// </summary>
  private void OnRTLSDRSignalStrengthUpdated(object? sender, RTLSDRCore.SignalStrengthEventArgs e)
  {
    // Track signal strength as gauge metric with frequency and band tags
    MetricsCollector?.Gauge("radio.signal_strength", e.Strength * 100, new Dictionary<string, string>
    {
      ["frequency_mhz"] = (CurrentFrequency.Hertz / 1_000_000.0).ToString("F2"),
      ["band"] = CurrentBand.ToString()
    });
    
    SignalStrengthUpdated?.Invoke(this, new RadioControlSignalStrengthEventArgs(e.Strength));
  }

  /// <summary>
  /// Translates RTLSDRCore ReceiverStateChanged event to Radio.Core event.
  /// </summary>
  private void OnRTLSDRStateChanged(object? sender, RTLSDRCore.ReceiverStateChangedEventArgs e)
  {
    // Update metadata when state changes
    UpdateMetadataFromState();
    
    // Raise Radio.Core state changed event using the property-based event args
    StateChanged?.Invoke(this, new RadioStateChangedEventArgs(
      "State",
      e.NewState.ToString(),
      e.OldState.ToString()));
  }

  #endregion

  #region Fingerprinting

  /// <summary>
  /// Handles the TrackIdentified event from the fingerprinting service.
  /// Updates metadata with identified track information for radio streams.
  /// </summary>
  private void OnTrackIdentified(object? sender, Radio.Fingerprinting.Events.TrackIdentifiedEventArgs e)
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

    var track = e.Track;
    Logger.LogInformation(
      "Updating SDR Radio metadata from fingerprinting: {Title} by {Artist} (confidence: {Confidence:P0})",
      track.Title, track.Artist, e.Confidence);

    UpdateMetadataFromFingerprint(track, e.Confidence, e.IdentifiedAt);
  }

  /// <summary>
  /// Updates metadata from fingerprinting results.
  /// Follows the same pattern as USBAudioSourceBase for consistency.
  /// </summary>
  protected virtual void UpdateMetadataFromFingerprint(TrackMetadata track, double confidence, DateTime identifiedAt)
  {
    // Store current source/device info to restore later
    var sourceInfo = _metadata.TryGetValue("Source", out var source) ? source : null;
    var deviceInfo = _metadata.TryGetValue("Device", out var device) ? device : null;

    // Update standard metadata fields
    _metadata[StandardMetadataKeys.Title] = track.Title;
    _metadata[StandardMetadataKeys.Artist] = track.Artist;
    _metadata[StandardMetadataKeys.Album] = track.Album ?? StandardMetadataKeys.DefaultAlbum;
    
    // Use CoverArtUrl from fingerprinting if available, otherwise use default
    if (!string.IsNullOrEmpty(track.CoverArtUrl))
    {
      _metadata[StandardMetadataKeys.AlbumArtUrl] = track.CoverArtUrl;
      Logger.LogInformation("Album art URL set for '{Title}': {Url}", track.Title, track.CoverArtUrl);
    }
    else
    {
      _metadata[StandardMetadataKeys.AlbumArtUrl] = StandardMetadataKeys.DefaultAlbumArtUrl;
    }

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

    // Add fingerprinting metadata with standard keys for consistency
    _metadata["IdentificationConfidence"] = confidence;
    _metadata["IdentifiedAt"] = identifiedAt;
    _metadata["MetadataSource"] = "Fingerprinting";
  }

  #endregion

  #region Diagnostics

  /// <summary>
  /// Periodic callback that logs SDR pipeline diagnostic information.
  /// </summary>
  private void LogPipelineDiagnostics(object? state)
  {
    var generatorDiag = _soundGenerator?.GetDiagnostics();
    Logger.LogDebug(
      "📻 SDR RADIO DIAGNOSTICS: TotalSamplesReceived={Received}, " +
      "GeneratorPresent={GeneratorPresent}, ReceiverRunning={ReceiverRunning}, " +
      "BufferReceived={BufReceived}, BufferOutput={BufOutput}, " +
      "BufferDropped={BufDropped}, BufferCount={BufCount}/{BufCapacity}",
      _totalSamplesReceived,
      _soundGenerator != null,
      _radioReceiver.IsRunning,
      generatorDiag?.TotalReceived ?? 0,
      generatorDiag?.TotalOutput ?? 0,
      generatorDiag?.TotalDropped ?? 0,
      generatorDiag?.BufferCount ?? 0,
      generatorDiag?.BufferCapacity ?? 0);
  }

  #endregion

  #region Preference Restoration

  /// <summary>
  /// Restores persisted radio preferences (band, frequency, step) from the config store.
  /// Falls back to RadioOptions defaults if no persisted values exist.
  /// Mirrors the pattern in AudioPreferencePersistence.RestoreVolumePreferences().
  /// </summary>
  private async Task RestorePersistedRadioPreferencesAsync(CancellationToken cancellationToken)
  {
    if (_configurationManager == null)
    {
      Logger.LogDebug("📻 SDR RADIO: No configuration manager available, using default preferences");
      return;
    }

    try
    {
      var storeId = _configurationManager.CurrentStoreType == ConfigurationStoreType.Sqlite ? "sqlite" : "config";
      var store = await _configurationManager.GetStoreAsync(storeId, cancellationToken);

      // Read persisted values — stored as Hz by PreferencesPersistenceService
      var bandEntry = await store.GetEntryAsync("Radio:LastBand", ct: cancellationToken);
      var freqEntry = await store.GetEntryAsync("Radio:LastFrequency", ct: cancellationToken);
      var stepEntry = await store.GetEntryAsync("Radio:LastFrequencyStep", ct: cancellationToken);

      // If no persisted frequency exists, this is a fresh install — use defaults
      if (freqEntry == null || string.IsNullOrEmpty(freqEntry.Value))
      {
        Logger.LogDebug("📻 SDR RADIO: No persisted radio preferences found, using defaults");
        return;
      }

      RadioBand savedBand = default;
      bool hasBand = bandEntry != null && !string.IsNullOrEmpty(bandEntry.Value)
        && Enum.TryParse(bandEntry.Value, out savedBand);
      bool hasFrequency = double.TryParse(freqEntry.Value, out double savedFreqHz) && savedFreqHz > 0;
      Frequency savedFreq = new(hasFrequency ? (long)savedFreqHz : 0);

      if (hasBand && hasFrequency)
      {
        // AUD-108: one tune in the saved band. Setting the band and then the frequency inferred the
        // band from the frequency (the first band containing it), so a box saved on AIR at 108 MHz
        // or on VHF at 101.1 MHz came back on FM.
        Logger.LogInformation("📻 SDR RADIO: Restoring persisted band and frequency: {Band} {Frequency}",
          savedBand, savedFreq.ToDisplayString());
        await RadioBandSwitch.TuneAsync(this, savedBand, savedFreq, Logger, cancellationToken);
      }
      else if (hasBand)
      {
        Logger.LogInformation("📻 SDR RADIO: Restoring persisted band: {Band}", savedBand);
        await SetBandAsync(savedBand, cancellationToken);
      }
      else if (hasFrequency)
      {
        Logger.LogInformation("📻 SDR RADIO: Restoring persisted frequency: {Frequency}", savedFreq.ToDisplayString());
        await SetFrequencyAsync(savedFreq, cancellationToken);
      }

      // Restore frequency step (stored as Hz)
      if (stepEntry != null && !string.IsNullOrEmpty(stepEntry.Value)
          && double.TryParse(stepEntry.Value, out var savedStepHz) && savedStepHz > 0)
      {
        // AUD-102: the saved step must be one of the restored band's allowed steps, as a step set
        // through SetFrequencyStepAsync must be. A step the band does not allow (e.g. one saved
        // before AUD-95, when a frequency-only tune into another band kept the old band's step and
        // the preferences loop saved it) falls back to the band's default instead of failing the
        // restore. Logged once per restore. While the radio is the active source the preferences
        // loop saves the step in use, so the default replaces the stale value at its next save.
        RTLSDRCore.Models.RadioBand restoredBand = _radioReceiver.CurrentBand;
        if (IsAllowedStep(restoredBand, (long)savedStepHz))
        {
          _frequencyStep = new Frequency((long)savedStepHz);
          Logger.LogDebug("📻 SDR RADIO: Restoring persisted frequency step: {Step}", _frequencyStep.ToDisplayString());
        }
        else
        {
          _frequencyStep = new Frequency(restoredBand.DefaultStepHz);
          Logger.LogWarning(
            "📻 SDR RADIO: The saved frequency step {SavedStepHz} Hz is not allowed on the {Band} band; using its default {DefaultStepHz} Hz",
            (long)savedStepHz, restoredBand.Name, restoredBand.DefaultStepHz);
        }
      }

      Logger.LogInformation(
        "📻 SDR RADIO: Restored persisted preferences - Band={Band}, Frequency={Frequency}, Step={Step}",
        CurrentBand, CurrentFrequency.ToDisplayString(), _frequencyStep.ToDisplayString());
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "📻 SDR RADIO: Failed to restore persisted preferences, using defaults");
    }
  }

  /// <summary>
  /// Saves the band and frequency this source is leaving. PreferencesPersistenceService does this
  /// every 30 s, but only while radio is the active source, so a station tuned in the seconds before
  /// a switch would otherwise be lost, and a restart with no phone comes back to this station.
  /// </summary>
  /// <remarks>
  /// Written as PreferencesPersistenceService writes them, in Hz. Skipped during a scan or a band
  /// sweep, when the receiver is not on a station. A failed write costs the last few seconds of
  /// tuning, not the stop.
  /// </remarks>
  private async Task SaveLastStationAsync()
  {
    if (_configurationManager == null || _isScanning || _radioReceiver.IsSweeping)
    {
      return;
    }

    try
    {
      var storeId = _configurationManager.CurrentStoreType == ConfigurationStoreType.Sqlite ? "sqlite" : "config";
      var store = await _configurationManager.GetStoreAsync(storeId);
      await store.SetEntriesAsync(
        [
          new ConfigurationEntry { Key = "Radio:LastBand", Value = CurrentBand.ToString() },
          new ConfigurationEntry { Key = "Radio:LastFrequency", Value = CurrentFrequency.Hertz.ToString(CultureInfo.InvariantCulture) },
        ]);
      await store.SaveAsync();
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "📻 SDR RADIO: Failed to save the last station");
    }
  }

  #endregion

  #region Helper Methods

  /// <summary>
  /// Sets default metadata for the SDR Radio source.
  /// </summary>
  private void SetDefaultMetadata()
  {
    _metadata[StandardMetadataKeys.Title] = "SDR Radio";
    _metadata[StandardMetadataKeys.Artist] = "RTL-SDR";
    _metadata[StandardMetadataKeys.Album] = CurrentBand.ToString();
    UpdateMetadataFromState();
  }

  /// <summary>
  /// Updates metadata based on current radio state.
  /// </summary>
  private void UpdateMetadataFromState()
  {
    _metadata[StandardMetadataKeys.Album] = CurrentBand.ToString();
    _metadata["Frequency"] = BandUnits.Format(CurrentBand, CurrentFrequency);
    _metadata["SignalStrength"] = $"{SignalStrength}%";
    _metadata["Stereo"] = IsStereo ? "Yes" : "No";
  }

  /// <summary>
  /// Maps RTLSDRCore RadioBand to Radio.Core RadioBand.
  /// </summary>
  private static RadioBand MapBandFromRTLSDR(RTLSDRCore.Models.RadioBand rtlBand)
  {
    return rtlBand.Type switch
    {
      RTLSDRCore.Enums.BandType.FM => RadioBand.FM,
      RTLSDRCore.Enums.BandType.AM => RadioBand.AM,
      RTLSDRCore.Enums.BandType.Weather => RadioBand.WB,
      RTLSDRCore.Enums.BandType.Aircraft => RadioBand.AIR,
      RTLSDRCore.Enums.BandType.Shortwave => RadioBand.SW,
      RTLSDRCore.Enums.BandType.VHF => RadioBand.VHF,
      _ => RadioBand.FM
    };
  }

  /// <summary>
  /// Maps Radio.Core RadioBand to RTLSDRCore BandType.
  /// </summary>
  private static RTLSDRCore.Enums.BandType MapBandTypeToRTLSDR(RadioBand band)
  {
    return band switch
    {
      RadioBand.FM => RTLSDRCore.Enums.BandType.FM,
      RadioBand.AM => RTLSDRCore.Enums.BandType.AM,
      RadioBand.WB => RTLSDRCore.Enums.BandType.Weather,
      RadioBand.AIR => RTLSDRCore.Enums.BandType.Aircraft,
      RadioBand.VHF => RTLSDRCore.Enums.BandType.VHF,
      RadioBand.SW => RTLSDRCore.Enums.BandType.Shortwave,
      _ => throw new ArgumentException($"Unsupported band: {band}", nameof(band))
    };
  }

  #endregion

  #region PrimaryAudioSourceBase Overrides

  /// <inheritdoc/>
  public override Task InitializeAsync(CancellationToken cancellationToken = default)
  {
    // Initialization is handled by StartupAsync
    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  protected override async Task PlayCoreAsync(CancellationToken cancellationToken = default)
  {
    Logger.LogInformation("📻 SDR RADIO: Starting playback (Frequency: {Frequency}, Band: {Band})",
      CurrentFrequency.ToDisplayString(), CurrentBand);

    // Reset audio flow tracking
    _hasLoggedFirstAudioData = false;
    _totalSamplesReceived = 0;

    // Register under the source's own Id — NOT a minted key. AudioManager addresses this source's
    // gain and ducking by IAudioSource.Id — SetSourceGain, SwitchSourceAsync, OnDuckingLevelChanged
    // and OnDuckingStateChanged, named rather than numbered because the commit that wrote this
    // comment also moved those lines — and
    // SoundFlowPlaybackService's dictionaries carry no StringComparer (:24-28) so lookups are
    // ordinal — a minted key missed every one of them, silently. Same fix and same reason as
    // BluetoothAudioSource (2bbd0eb5). AUD-2.
    _playbackId = Id;

    // On first play, restore persisted band/frequency/step from the config store.
    // This runs once per source lifetime so subsequent play/resume cycles don't re-read.
    if (!_hasRestoredPreferences)
    {
      _hasRestoredPreferences = true;
      await RestorePersistedRadioPreferencesAsync(cancellationToken);
    }

    // Set up the audio output pipeline BEFORE starting the receiver.
    // This ensures the BufferedSoundGenerator is ready to accept samples
    // from the very first USB callback, preventing data loss during startup.
    if (_playbackService != null)
    {
      var engine = _playbackService.GetUnderlyingEngine();
      if (engine == null)
      {
        Logger.LogError("📻 SDR RADIO: SoundFlow audio engine not available - SDR audio output will not work");
        return;
      }

      var format = _playbackService.GetAudioFormat();
      Logger.LogDebug("📻 SDR RADIO: SoundFlow format - SampleRate={SampleRate}, Channels={Channels}",
        format.SampleRate, format.Channels);

      // Create the sound generator and subscribe to audio events BEFORE
      // starting the receiver, so no USB callbacks are missed.
      if (_soundGenerator == null)
      {
        _soundGenerator = new BufferedSoundGenerator<float>(engine, format, Logger, metricsCollector: MetricsCollector);
        _radioReceiver.AudioDataAvailable += OnAudioDataAvailable;
        Logger.LogDebug("📻 SDR RADIO: Created BufferedSoundGenerator and subscribed to AudioDataAvailable");
      }

      // Pre-fill with 1.5s of silence. The RTL-SDR USB device takes ~1s to
      // start delivering data after Startup(). This cushion keeps the mixer
      // fed during that gap and absorbs ongoing USB transfer jitter,
      // clock drift between the RTL-SDR crystal and the system audio clock,
      // and CPU spikes from Blazor rendering / SongRec identification.
      _soundGenerator.PreFillSilence(1.5f);

      // Start the RTL-SDR receiver — USB callbacks begin arriving and
      // accumulate in the buffer on top of the silence cushion.
      await StartupAsync(cancellationToken);
      Logger.LogDebug("📻 SDR RADIO: RTL-SDR receiver started, IsRunning={IsRunning}", IsRunning);

      // Now add to mixer — consumption begins with a 1s head start.
      var success = await _playbackService.PlayComponentAsync(
        _playbackId,
        _soundGenerator,
        Volume,
        cancellationToken);

      if (!success)
      {
        Logger.LogError("📻 SDR RADIO: Failed to add sound component to SoundFlow mixer");
      }
      else
      {
        Logger.LogInformation(
          "📻 SDR RADIO: Audio pipeline ready - waiting for audio data from RTL-SDR " +
          "(PlaybackId={PlaybackId}, Volume={Volume:P0})",
          _playbackId, Volume);

        // Start periodic diagnostic logging
        _diagnosticTimer = new Timer(LogPipelineDiagnostics, null,
          TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
      }
    }
    else
    {
      Logger.LogWarning("📻 SDR RADIO: SoundFlowPlaybackService not available - SDR audio output may not work");
      await StartupAsync(cancellationToken);
    }
  }

  /// <inheritdoc/>
  protected override Task PauseCoreAsync(CancellationToken cancellationToken = default)
  {
    // Radio doesn't support pause - just mute instead
    IsMuted = true;
    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  protected override Task ResumeCoreAsync(CancellationToken cancellationToken = default)
  {
    // AUD-76: a resume cancels any live band sweep. This is not the only wake
    // signal — SleepService.WakeAsync resumes the source only when it was
    // playing before sleep and is paused — so BandMapService also cancels a
    // sleep-triggered sweep once ISleepService.IsSleeping reads false after a
    // channel. The receiver keeps output silent until the sweep's own cleanup
    // has retuned, so unmuting straight away is safe.
    _radioReceiver.CancelSweep();

    // Unmute to "resume"
    IsMuted = false;
    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  protected override async Task StopCoreAsync(CancellationToken cancellationToken = default)
  {
    Logger.LogInformation(
      "📻 SDR RADIO AUDIO FLOW STOPPED: Stopping playback " +
      "(Frequency: {Frequency}, Band: {Band}, TotalSamplesProcessed: {Samples})",
      CurrentFrequency.ToDisplayString(), CurrentBand, _totalSamplesReceived);

    await SaveLastStationAsync();

    // Stop diagnostic timer
    _diagnosticTimer?.Dispose();
    _diagnosticTimer = null;

    // Unsubscribe from audio events before stopping
    _radioReceiver.AudioDataAvailable -= OnAudioDataAvailable;

    // Stop SoundFlow playback first (this disposes the sound generator)
    if (_playbackService != null && _playbackId != null)
    {
      Logger.LogDebug("📻 SDR RADIO: Removing from SoundFlow mixer (PlaybackId={PlaybackId})", _playbackId);
      await _playbackService.StopAsync(_playbackId, cancellationToken);
      _playbackId = null;
      _soundGenerator = null; // Clear reference - generator was disposed by StopAsync
    }

    // Then shutdown the radio receiver
    await ShutdownAsync(cancellationToken);
  }

  /// <inheritdoc/>
  protected override async ValueTask DisposeAsyncCore()
  {
    // Stop diagnostic timer
    _diagnosticTimer?.Dispose();
    _diagnosticTimer = null;

    // Unsubscribe from RTLSDRCore events
    _radioReceiver.FrequencyChanged -= OnRTLSDRFrequencyChanged;
    _radioReceiver.SignalStrengthUpdated -= OnRTLSDRSignalStrengthUpdated;
    _radioReceiver.StateChanged -= OnRTLSDRStateChanged;
    _radioReceiver.AudioDataAvailable -= OnAudioDataAvailable;
    _radioReceiver.ProgramIdChanged -= OnRadioReceiverProgramIdChanged;
    _radioReceiver.SeekStationFound -= OnSeekStationFound;

    // Unsubscribe from fingerprinting events
    if (_identificationService != null)
    {
      _identificationService.TrackIdentified -= OnTrackIdentified;
    }

    // Stop SoundFlow playback (this will also dispose the component)
    if (_playbackService != null && _playbackId != null)
    {
      await _playbackService.StopAsync(_playbackId);
      _playbackId = null;
      _soundGenerator = null; // Disposed by StopAsync
    }
    else
    {
      // Manually dispose if not managed by playback service
      _soundGenerator?.Dispose();
      _soundGenerator = null;
    }

    // Clean up scan resources
    _scanCts?.Dispose();

    // AUD-76: do not leave the gate marked as held by a disposed source, and
    // do not release it while the receiver may still have the device open —
    // shut the receiver down (which closes the device) first. Shutdown is a
    // no-op on a stopped receiver.
    if (_deviceGate != null && _holdsDeviceGate)
    {
      try
      {
        await Task.Run(() => _radioReceiver.Shutdown());
      }
      catch (Exception ex)
      {
        Logger.LogWarning(ex, "Error shutting down the SDR receiver while disposing the radio source");
      }

      // Released only when the receiver is no longer running.
      ReleaseDeviceGateIfIdle();
    }
  }

  #endregion
}
