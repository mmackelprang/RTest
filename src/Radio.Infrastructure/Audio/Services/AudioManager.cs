using Microsoft.Extensions.Logging;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Audio.SoundFlow;
using Radio.Infrastructure.Audio.Sources.Primary;
using Radio.Fingerprinting.Services;
using Radio.Audio.SoundFlow.Sources.Primary;

// Ducking support: AudioManager subscribes to IDuckingService events and applies
// volume reduction to the active primary source via SoundFlowPlaybackService.

namespace Radio.Infrastructure.Audio.Services;

/// <summary>
/// Central coordinator for audio sources and playback.
/// Manages source lifecycle, switching, and mixer integration.
/// </summary>
public class AudioManager : IAudioManager, IAsyncDisposable
{
  private readonly ILogger<AudioManager> _logger;
  private readonly IAudioEngine _audioEngine;
  private readonly IAudioSourceFactory _sourceFactory;
  private readonly BackgroundIdentificationService? _identificationService;
  private readonly AudioPreferencePersistence? _preferencePersistence;
  private readonly PlayHistoryTracker? _playHistoryTracker;
  private readonly SoundFlowPlaybackService? _playbackService;
  private readonly IDuckingService? _duckingService;

  // State
  private IAudioSource? _activeSource;
  private readonly Dictionary<AudioSourceType, IAudioSource> _sourceCache = new();
  private readonly SemaphoreSlim _switchLock = new(1, 1);
  private readonly SemaphoreSlim _createLock = new(1, 1);
  private bool _initialized;
  private bool _disposed;

  /// <summary>
  /// Initializes a new instance of the <see cref="AudioManager"/> class.
  /// </summary>
  public AudioManager(
    ILogger<AudioManager> logger,
    IAudioEngine audioEngine,
    IAudioSourceFactory sourceFactory,
    BackgroundIdentificationService? identificationService = null,
    AudioPreferencePersistence? preferencePersistence = null,
    PlayHistoryTracker? playHistoryTracker = null,
    SoundFlowPlaybackService? playbackService = null,
    IDuckingService? duckingService = null)
  {
    _logger = logger;
    _audioEngine = audioEngine;
    _sourceFactory = sourceFactory;
    _identificationService = identificationService;
    _preferencePersistence = preferencePersistence;
    _playHistoryTracker = playHistoryTracker;
    _playbackService = playbackService;
    _duckingService = duckingService;

    // Subscribe to ducking events to apply volume reduction to active primary source
    if (_duckingService != null)
    {
      _duckingService.DuckingLevelChanged += OnDuckingLevelChanged;
      _duckingService.DuckingStateChanged += OnDuckingStateChanged;
    }
  }

  /// <inheritdoc/>
  public IAudioEngine Engine => _audioEngine;

  /// <inheritdoc/>
  public IAudioSource? ActiveSource => _activeSource;

  /// <inheritdoc/>
  public float MasterVolume
  {
    get => _audioEngine.GetMasterMixer().MasterVolume;
    set
    {
      _audioEngine.GetMasterMixer().MasterVolume = value;
      _preferencePersistence?.ScheduleVolumePersist();
    }
  }

  /// <inheritdoc/>
  public bool IsMuted
  {
    get => _audioEngine.GetMasterMixer().IsMuted;
    set
    {
      _audioEngine.GetMasterMixer().IsMuted = value;
      _preferencePersistence?.ScheduleVolumePersist();
    }
  }

  /// <inheritdoc/>
  public float Balance
  {
    get => _audioEngine.GetMasterMixer().Balance;
    set
    {
      _audioEngine.GetMasterMixer().Balance = value;
      _preferencePersistence?.ScheduleVolumePersist();
    }
  }

  /// <inheritdoc/>
  public float GetSourceGain(AudioSourceType sourceType)
  {
    return _preferencePersistence?.GetSourceGain(sourceType) ?? 1.0f;
  }

  /// <inheritdoc/>
  public void SetSourceGain(AudioSourceType sourceType, float gain)
  {
    gain = Math.Clamp(gain, AudioPreferencePersistence.MinGain, AudioPreferencePersistence.MaxGain);
    _preferencePersistence?.SetSourceGain(sourceType, gain);

    // If this source is currently active, update the live playback component gain
    if (_activeSource != null && _activeSource.Type == sourceType && _playbackService != null)
    {
      var applied = _playbackService.SetGainOffset(_activeSource.Id, gain);

      if (applied)
      {
        _logger.LogInformation(
          "Applied live gain offset {Gain:F2} to active source {SourceName}",
          gain, _activeSource.Name);
      }
      else if (_activeSource.State == AudioSourceState.Playing)
      {
        // The source reports Playing, yet nothing is registered under its Id, so the user's gain
        // slider is moving nothing. Warning, not Information: since LOG-11 radio-api's journal
        // carries Warning and above, and Radio.API's Serilog "Radio" override floors at
        // Information, so Debug would be written nowhere at all. This is user-visible; it should
        // be loud.
        //
        // ⚠ THE MESSAGE NAMES CANDIDATES, NOT A CAUSE, AND THAT IS DELIBERATE. An earlier draft
        // ended "The source's playback key and its IAudioSource.Id have diverged" — which this
        // condition does not establish. AudioSourceBase.PlayAsync promotes to Playing once
        // PlayCoreAsync returns unless PlayCoreAsync left it Stopped/Error/Disposed
        // (PromoteToPlayingUnlessTerminatedSince, TTS-5) — none of the paths below does — and at
        // least four paths reach Playing with nothing registered and nothing diverged:
        // USBAudioSourceBase.cs:350-352 (engine null), :344-345 (PlayComponentAsync returned
        // false — no playback device), BluetoothAudioSource.cs:293 (capture not acquired yet, so
        // StartCaptureRetryLoop runs — a normal state on this box for minutes at a time), and
        // BluetoothAudioSource.cs:271-274 (IsAudioManagedByPlatform — registers nothing, by
        // design, forever). Asserting AUD-2 here would be the same defect this change exists to
        // remove, in the code that removes it.
        _logger.LogWarning(
          "Gain offset {Gain:F2} did NOT reach {SourceName}: no player or component is registered " +
          "under SourceId={SourceId} while the source reports Playing. Either the source's " +
          "playback key has diverged from its Id (AUD-2), or it never registered — no playback " +
          "device, or a capture source still waiting to acquire.",
          gain, _activeSource.Name, _activeSource.Id);
      }
      else
      {
        // Not a failure. AudioManager stores a gain offset for a source that is not playing on
        // purpose, and SoundFlowPlaybackService reads it back at registration time.
        _logger.LogDebug(
          "Stored gain offset {Gain:F2} for {SourceName} (State={State}); it applies when playback starts.",
          gain, _activeSource.Name, _activeSource.State);
      }
    }
  }

  /// <inheritdoc/>
  public Dictionary<string, float> GetAllSourceGains()
  {
    return _preferencePersistence?.GetAllSourceGains() ?? new Dictionary<string, float>();
  }

  /// <inheritdoc/>
  public IAudioSource? GetCachedSource(AudioSourceType sourceType)
  {
    return _sourceCache.TryGetValue(sourceType, out var source) ? source : null;
  }

  /// <inheritdoc/>
  public async Task InitializeAsync(CancellationToken cancellationToken = default)
  {
    if (_initialized)
    {
      return;
    }

    _logger.LogInformation("Initializing AudioManager");

    // Ensure the audio engine is initialized
    if (!_audioEngine.IsReady)
    {
      await _audioEngine.InitializeAsync(cancellationToken);
    }

    // Restore volume/mute/balance from persisted preferences
    if (_preferencePersistence != null)
    {
      await _preferencePersistence.RestoreVolumePreferencesAsync();
    }

    // Restore per-source gain offsets from persisted preferences
    if (_preferencePersistence != null)
    {
      await _preferencePersistence.RestoreSourceGainOffsetsAsync();
    }

    _initialized = true;
    _logger.LogInformation("AudioManager initialized successfully");
  }

  /// <inheritdoc/>
  public async Task<IAudioSource?> ActivateStandInSourceAsync(
    AudioSourceType sourceType,
    CancellationToken cancellationToken = default)
  {
    var source = await GetOrCreateSourceAsync(sourceType, switchToSource: false, cancellationToken);

    // Only into an empty seat: whatever became active while this was being created is the real choice.
    if (source != null && _activeSource == null)
    {
      await SwitchToSourceAsync(source, persistSelection: false, cancellationToken);
    }
    return source;
  }

  /// <inheritdoc/>
  public Task SwitchSourceAsync(IAudioSource source, CancellationToken cancellationToken = default) =>
    SwitchToSourceAsync(source, persistSelection: true, cancellationToken);

  private async Task SwitchToSourceAsync(IAudioSource source, bool persistSelection, CancellationToken cancellationToken)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentNullException.ThrowIfNull(source);

    if (source.Category != AudioSourceCategory.Primary)
    {
      throw new ArgumentException("Only primary sources can be switched to", nameof(source));
    }

    await _switchLock.WaitAsync(cancellationToken);
    try
    {
      _logger.LogInformation(
        "Switching from source {OldSource} to {NewSource} ({NewSourceType})",
        _activeSource?.Name ?? "none",
        source.Name,
        source.Type);

      var mixer = _audioEngine.GetMasterMixer();
      var oldSource = _activeSource;

      // Stop the old source immediately to prevent simultaneous playback.
      // Only one primary source should ever produce audio at a time.
      // Always stop regardless of state — external events (e.g., AVRCP status)
      // can set state to Stopped/Ready while the source's audio component
      // (BufferedSoundGenerator, pw-record subprocess) is still in the mixer.
      if (oldSource != null && oldSource != source)
      {
        _logger.LogInformation(
          "Stopping old source {OldSource} (State={OldState}) before switching to {NewSource}",
          oldSource.Name, oldSource.State, source.Name);

        try
        {
          // Only here: this is what makes a replaced source different from a stopped one.
          if (oldSource is PrimaryAudioSourceBase replacedSource)
          {
            await replacedSource.PrepareForSwitchAwayAsync();
          }

          if (oldSource is IPrimaryAudioSource oldPrimary)
          {
            await oldPrimary.StopAsync(cancellationToken);
          }

          // Remove from mixer so its audio components are disconnected
          if (mixer.GetActiveSources().Contains(oldSource))
          {
            mixer.RemoveSource(oldSource);
            _logger.LogInformation("Removed old source {SourceName} from mixer", oldSource.Name);
          }
        }
        catch (Exception ex)
        {
          _logger.LogWarning(ex, "Error stopping old source {SourceName} during switch", oldSource.Name);
        }
      }

      // Ensure the new source is in the mixer
      var currentActiveSources = mixer.GetActiveSources();
      if (!currentActiveSources.Contains(source))
      {
        _logger.LogInformation("Adding new source {SourceName} to mixer", source.Name);
        mixer.AddSource(source);
      }

      // AUD-34: stamp the activation BEFORE publishing the source as active, so an identification
      // that the new source judges as its own (IsActiveSource) already sees the boundary. A capture
      // begun on the old source is otherwise applied here whenever the new source's own track
      // identity did not change — the same song resumed over BT, or the same file on return.
      // Only a real change: re-selecting the active source is not an activation.
      if (oldSource != source && source is PrimaryAudioSourceBase activatedSource)
      {
        activatedSource.MarkActivated(DateTime.UtcNow);
      }

      // Update the active source reference
      _activeSource = source;

      // Clear ducking multiplier on old source (prevents stale multiplier if reactivated)
      if (oldSource != null && _playbackService != null)
      {
        _playbackService.ClearDuckingMultiplier(oldSource.Id);
      }

      // If ducking is currently active, the new source INHERITS the current duck level (AUD-26).
      // The alternative — start un-ducked and wait for the next ducking event — is wrong here,
      // because a sustained duck raises no further level events: the new source would play at full
      // volume over the rest of the announcement. The multiplier is stored BEFORE the source starts
      // and is picked up at registration, which works only because SoundFlowPlaybackService.StopAsync
      // no longer removes it (every Play*Async stops its own key first); before AUD-26 this write was
      // wiped by the new source's own registration, for any source this method starts.
      //
      // With no duck in effect, clear the incoming source's entry instead. Entries now survive a
      // stop, so a stale one — left, for instance, by a fade step that read _activeSource just before
      // this method replaced it — would otherwise be picked up at registration and play the source
      // attenuated with no duck running.
      if (_playbackService != null)
      {
        if (_duckingService is { IsDucking: true })
        {
          var multiplier = DuckingMultiplierFor(source, _duckingService.CurrentDuckLevel);
          _playbackService.SetDuckingMultiplier(source.Id, multiplier);

          // Re-check after the write. Nothing orders this block against OnDuckingStateChanged, so a
          // release plus ducking-ended can run between the IsDucking read above and the Set — which
          // would strand this write after ClearAllDuckingMultipliers had already run. DuckingService
          // drops IsDucking before it raises ducking-ended, so a false here means that raise has
          // happened or is about to; clearing is right either way. A duck that restarts in between
          // writes its own attack levels. Only reachable with an instant release — the shipped
          // 500 ms fade makes the window microseconds against half a second — but it is a new path
          // AUD-26 opened, so it is closed rather than argued away.
          if (!_duckingService.IsDucking)
          {
            _playbackService.ClearDuckingMultiplier(source.Id);
          }
        }
        else
        {
          _playbackService.ClearDuckingMultiplier(source.Id);
        }
      }

      // Reset song change detection state for the new source
      _identificationService?.ResetSongChangeState();

      // Determine if new source can auto-play
      var canAutoPlay = source.Type switch
      {
        AudioSourceType.Radio => true,      // Radio tunes to last frequency
        AudioSourceType.Vinyl => true,      // Vinyl captures from USB input
        AudioSourceType.GenericUSB => true, // Generic USB captures from input
        AudioSourceType.Bluetooth => true,  // Bluetooth is a live source (A2DP sink)
        AudioSourceType.TestTone => true,   // TestTone generates audio immediately
        AudioSourceType.Spotify => true,    // Resumes what was playing, if anything
        AudioSourceType.FilePlayer => false, // Requires file to be loaded first
        _ => false
      };

      // Start playback on the new source if it can auto-play
      if (source is IPrimaryAudioSource newPrimary)
      {
        if (source.State == AudioSourceState.Created)
        {
          _logger.LogDebug("Initializing source: {SourceName}", source.Name);
        }

        if (canAutoPlay && source.State != AudioSourceState.Playing)
        {
          _logger.LogInformation(
            "Starting playback on new source: {SourceName}",
            source.Name);
          await newPrimary.PlayAsync(cancellationToken);
        }
        else if (!canAutoPlay)
        {
          _logger.LogInformation(
            "Source {SourceName} requires content selection before playback",
            source.Name);
        }
      }

      // A source that must not overlap an announcement was silenced above; also hold it in place, or it
      // would play on unheard. Released with the others when ducking ends.
      if (_duckingService is { IsDucking: true } && source is IPausesForAnnouncements pausing)
      {
        await pausing.PauseForAnnouncementAsync();
        if (!_duckingService.IsDucking)
        {
          await pausing.ResumeAfterAnnouncementAsync();
        }
      }

      // Apply per-source gain offset
      if (_playbackService != null && _preferencePersistence != null)
      {
        var gain = _preferencePersistence.GetSourceGain(source.Type);
        var applied = _playbackService.SetGainOffset(source.Id, gain);

        if (!applied && source.State == AudioSourceState.Playing)
        {
          _logger.LogWarning(
            "Gain offset {Gain:F2} did NOT reach {SourceName} ({SourceType}): nothing is registered " +
            "under SourceId={SourceId} while the source reports Playing.",
            gain, source.Name, source.Type, source.Id);
        }
        else
        {
          // Covers BOTH remaining cases — applied=true, and applied=false on a source that is not
          // playing — which is why the line reports applied={Applied} rather than describing
          // either one. The second is the NORMAL case here, not a failure: FilePlayer is the one
          // type with canAutoPlay=false in the switch above, so a switch to it stores the offset
          // with nothing yet registered, and SoundFlowPlaybackService.PlayFileAsync picks it up
          // from _gainOffsets at registration time.
          // Reporting `applied` rather than asserting success is the whole point of this change.
          _logger.LogDebug(
            "Gain offset {Gain:F2} for source {SourceName} ({SourceType}), applied={Applied}",
            gain, source.Name, source.Type, applied);
        }
      }

      // Persist the source selection
      if (persistSelection && _preferencePersistence != null)
      {
        await _preferencePersistence.PersistSourcePreferenceAsync(source.Type, cancellationToken);
      }

      _logger.LogInformation(
        "Successfully switched to source: {SourceName} ({SourceType})",
        source.Name, source.Type);
    }
    finally
    {
      _switchLock.Release();
    }
  }

  /// <inheritdoc/>
  public async Task StopAsync(CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    _logger.LogInformation("Stopping audio playback");

    if (_activeSource is IPrimaryAudioSource primarySource)
    {
      await primarySource.StopAsync(cancellationToken);
    }

    _logger.LogInformation("Audio playback stopped");
  }

  /// <inheritdoc/>
  public async Task<IAudioSource?> GetOrCreateSourceAsync(
    AudioSourceType sourceType,
    bool switchToSource = true,
    CancellationToken cancellationToken = default)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    // Check cache first (fast path, no lock)
    if (_sourceCache.TryGetValue(sourceType, out var cachedSource))
    {
      _logger.LogDebug("Returning cached source for type: {SourceType}", sourceType);

      if (switchToSource && cachedSource != _activeSource)
      {
        await SwitchSourceAsync(cachedSource, cancellationToken);
      }

      return cachedSource;
    }

    // Serialize source creation to prevent duplicate instances (e.g., two Radio
    // requests arriving simultaneously, both trying to open the RTL-SDR device).
    // IMPORTANT: Never call SwitchSourceAsync while holding _createLock — it
    // acquires _switchLock and would create an inconsistent lock ordering.
    IAudioSource? source = null;
    await _createLock.WaitAsync(cancellationToken);
    try
    {
      // Double-check cache after acquiring lock
      if (_sourceCache.TryGetValue(sourceType, out cachedSource))
      {
        _logger.LogDebug("Returning cached source for type (after lock): {SourceType}", sourceType);
        source = cachedSource;
        // Don't return here — fall through to switch logic after lock release
      }
      else
      {
        _logger.LogInformation("Creating new source for type: {SourceType}", sourceType);

        try
        {
          source = _sourceFactory.CreateSource(sourceType);
        }
        catch (ArgumentOutOfRangeException)
        {
          _logger.LogWarning("Source type {SourceType} is not supported", sourceType);
          return null;
        }
        catch (Exception ex)
        {
          _logger.LogError(ex, "Failed to create source for type: {SourceType}", sourceType);
          return null;
        }

        if (source == null)
        {
          _logger.LogWarning("Source type {SourceType} is not supported", sourceType);
          return null;
        }

        // Initialize the source before adding to mixer
        if (source is IPrimaryAudioSource primarySource)
        {
          _logger.LogDebug("Initializing source: {SourceName}", source.Name);
          await primarySource.InitializeAsync(cancellationToken);

          if (source.State == AudioSourceState.Error)
          {
            _logger.LogWarning("Source {SourceName} failed to initialize", source.Name);
            return null;
          }
        }

        // Cache the source for reuse
        _sourceCache[sourceType] = source;

        // Subscribe to state changes for source cleanup and play history tracking
        SubscribeToSourceStateChanges(source);

        // Add to mixer
        var mixer = _audioEngine.GetMasterMixer();
        mixer.AddSource(source);

        _logger.LogInformation(
          "Created and registered source: {SourceName} ({SourceType})",
          source.Name, source.Type);
      }
    }
    finally
    {
      _createLock.Release();
    }

    // Switch to the source if requested (outside _createLock to avoid deadlock with _switchLock)
    if (switchToSource && source != null && source != _activeSource)
    {
      await SwitchSourceAsync(source, cancellationToken);
    }

    return source;
  }

  /// <summary>
  /// Subscribes to state changes for the given source for source cleanup
  /// and delegates play history tracking to PlayHistoryTracker.
  /// </summary>
  private void SubscribeToSourceStateChanges(IAudioSource source)
  {
    source.StateChanged += OnSourceStateChanged;
    _playHistoryTracker?.SubscribeToSource(source);
  }

  /// <summary>
  /// Unsubscribes from state changes for the given source.
  /// </summary>
  private void UnsubscribeFromSourceStateChanges(IAudioSource source)
  {
    source.StateChanged -= OnSourceStateChanged;
    _playHistoryTracker?.UnsubscribeFromSource(source);
  }

  /// <summary>
  /// Handles source state changes. Logs state transitions for diagnostics.
  /// Play history recording is handled separately by PlayHistoryTracker.
  /// </summary>
  private void OnSourceStateChanged(object? sender, AudioSourceStateChangedEventArgs e)
  {
    if (sender is not IAudioSource source)
    {
      return;
    }

    _logger.LogInformation(
      "Source state changed: {SourceName} ({SourceType}) {OldState} -> {NewState}, IsActiveSource={IsActive}",
      source.Name, source.Type, e.PreviousState, e.NewState, source == _activeSource);
  }

  /// <summary>
  /// The volume multiplier for a duck level: that level, or silence for a source that must not be heard
  /// under an announcement at all. Such a source is also paused, by <see cref="OnDuckingStateChanged"/>;
  /// silencing it covers the moment before the pause takes effect.
  /// </summary>
  private static float DuckingMultiplierFor(IAudioSource source, float duckLevel) =>
    source is IPausesForAnnouncements && duckLevel < 100f ? 0f : duckLevel / 100f;

  /// <summary>
  /// Handles ducking level changes by applying a volume multiplier to the active primary source.
  /// Called during fade transitions (attack/release) with interpolated duck levels.
  /// </summary>
  private void OnDuckingLevelChanged(object? sender, DuckingLevelChangedEventArgs e)
  {
    if (_playbackService == null || _activeSource == null)
    {
      return;
    }

    // Convert duck level percentage (0-100) to multiplier (0.0-1.0)
    var multiplier = DuckingMultiplierFor(_activeSource, e.NewLevel);
    var applied = _playbackService.SetDuckingMultiplier(_activeSource.Id, multiplier);

    _logger.LogDebug(
      "Ducking level: {PrevLevel:F0}% -> {NewLevel:F0}% (multiplier={Mult:F2}, source={Source}, applied={Applied})",
      e.PreviousLevel, e.NewLevel, multiplier, _activeSource.Name, applied);

    // ⚠ THE TransitionComplete GATE IS LOAD-BEARING AND MUST NOT BE REMOVED AS REDUNDANT.
    // This handler runs once per fade STEP, and DuckingService.CalculateFadeParameters gives
    // FadeSmooth Math.Max(5, requestedDurationMs / 16) steps (DuckingService.cs:491-495). At the
    // SHIPPED defaults — DuckingAttackMs 100 and DuckingReleaseMs 500 (AudioOptions.cs:32,:37) —
    // that is Max(5, 6) = 6 on the attack and Max(5, 31) = 31 on the release, so 37 calls per duck
    // cycle, very unevenly split. Warning on every step would put dozens of lines into journald per
    // TTS announcement, on a box where log volume correlates with audible audio distortion
    // (CLAUDE.md § Deployment). TransitionComplete is raised at most
    // once per transition — on the final fade step, or on the instant/single-step early returns
    // (DuckingService.cs:417/:426/:455) — which bounds this at one line per transition, so two per
    // attack-and-release cycle.
    //
    // ⚠ A CANCELLED fade breaks out of the step loop and raises NO completing event
    // (DuckingService.cs:438-442), so a duck that is preempted mid-fade emits nothing here. That is
    // acceptable and is the reason the gate is safe rather than lossy: key divergence is a property
    // of the source, not of one transition, so the next transition that does complete reports it.
    // Do NOT "fix" the gap by warning on every step.
    if (!applied && e.TransitionComplete && _activeSource.State == AudioSourceState.Playing)
    {
      _logger.LogWarning(
        "Ducking multiplier {Mult:F2} did NOT reach {SourceName}: nothing is registered under " +
        "SourceId={SourceId} while the source reports Playing. Event audio is not ducking this source.",
        multiplier, _activeSource.Name, _activeSource.Id);
    }
  }

  /// <summary>
  /// Handles ducking state changes.
  /// </summary>
  /// <remarks>
  /// ⚠ THE OUTER BRANCH IS <see cref="DuckingStateChangedEventArgs.IsDucking"/> AND MUST STAY THAT
  /// WAY. Transition (PHN-1f) is consulted only to choose between two LOG LINES; it never decides
  /// whether to clear the ducking multiplier. The reason is concrete: DuckingSourceTransition.Started
  /// is 0, so any args object built without setting the field reports Started — and an outer branch
  /// keyed on it would take the "started" arm for a raise carrying IsDucking:false, skip
  /// ClearDuckingMultiplier, and leave the radio STUCK DUCKED. That is a worse failure than the
  /// mislabelled log line the field exists to fix.
  ///
  /// ⚠ Since PHN-1f a raise can also mean "a source left while others remain" — Ended with IsDucking
  /// still TRUE. Before that field existed this method logged "Ducking started" for it, which is the
  /// comment-accuracy class CLAUDE.md § Pre-Merge Review names.
  /// </remarks>
  private void OnDuckingStateChanged(object? sender, DuckingStateChangedEventArgs e)
  {
    if (_activeSource is IPausesForAnnouncements pausing)
    {
      // Neither call throws, and the source runs them in order.
      _ = e.IsDucking ? pausing.PauseForAnnouncementAsync() : pausing.ResumeAfterAnnouncementAsync();
    }

    if (_playbackService == null)
    {
      return;
    }

    if (e.IsDucking)
    {
      if (e.Transition == DuckingSourceTransition.Started)
      {
        // Type and Id, never Name: the triggering source is an event source, and
        // TTSEventSource.Name embeds the utterance text (TTS-11). What Id buys is that the line
        // still says WHICH event source triggered the duck — once Name is gone it is the only
        // stable handle left, and two concurrent TTS events are otherwise indistinguishable.
        //
        // ⚠ Id does NOT join this line to SoundFlowMasterMixer's Added/Removed line, and an
        // earlier revision of this comment claimed it did. NO path emits both for the same
        // source, by enumeration: AnnouncementService ducks but never calls IMasterMixer.AddSource
        // (its SetActiveSource only assigns a field); EventPlaybackService ducks but never adds,
        // and says so in its own header; SourcesController.PlayTTSEvent adds to the mixer but does
        // not duck. The mixer lines this method's siblings write are for PRIMARY sources, and
        // TriggeringSource is an IEventAudioSource. Claiming the join is exactly the failure class
        // TTS-11 exists to fix — a comment asserting an improvement the code does not deliver.
        _logger.LogInformation(
          "Ducking started: source={TriggerSource} id={TriggerId}, duckLevel={DuckLevel:F0}%, activeEvents={EventCount}",
          e.TriggeringSource?.Type.ToString() ?? "unknown", e.TriggeringSource?.Id ?? "unknown",
          e.DuckLevel, e.ActiveEventCount);
      }
      else
      {
        // A source left and others remain. Debug rather than Information: the ducking level did not
        // move and nothing was restored, and since LOG-11 the journal carries Warning and above
        // anyway — this is file-sink detail, on a box where log volume correlates with audible
        // distortion.
        _logger.LogDebug(
          "Ducking continues: source={TriggerSource} id={TriggerId} left, activeEvents={EventCount}",
          e.TriggeringSource?.Type.ToString() ?? "unknown", e.TriggeringSource?.Id ?? "unknown",
          e.ActiveEventCount);
      }

      return;
    }

    // Ducking ended — restore full volume. The active source is cleared first and on its own
    // because its result is what volumeRestored reports; every OTHER entry is then cleared too (see
    // below).
    // ⚠ SEMANTICALLY unchanged from before PHN-1f, deliberately: the edge is still literally
    // `!e.IsDucking`, and nothing about when this block runs has moved. The BYTES did move — the block
    // came out of an `else` and now sits behind an early `return`, two spaces to the left — and an
    // earlier revision of this comment said "byte for byte", which is the kind of claim a diff
    // falsifies at a glance.
    var restored = false;
    if (_activeSource != null)
    {
      restored = _playbackService.ClearDuckingMultiplier(_activeSource.Id);

      if (!restored && _activeSource.State == AudioSourceState.Playing)
      {
        _logger.LogWarning(
          "Ducking release did NOT reach {SourceName}: nothing is registered under SourceId={SourceId} " +
          "while the source reports Playing. The source may be left at its ducked volume.",
          _activeSource.Name, _activeSource.Id);
      }
    }

    // Then clear every other entry. Since AUD-26 a multiplier survives SoundFlowPlaybackService.StopAsync,
    // so an entry stranded on a source that is no longer active — a fade step that read _activeSource
    // just before SwitchSourceAsync replaced it and then wrote to the OLD source after that method had
    // cleared it — is no longer wiped by the old source's next registration. Before AUD-26 that
    // wipe was the only thing that stopped such an entry from mattering. "No source should be
    // attenuated" is exactly true at this point, so this is where the dictionary is emptied.
    // otherEntriesCleared counts entries removed, NOT sources that had been audibly attenuated.
    var otherEntriesCleared = _playbackService.ClearAllDuckingMultipliers();

    // ⚠ "volumeRestored" is REPORTED, not ASSERTED. The wording this replaces — "Ducking ended:
    // volume restored, activeEvents={EventCount}" — was printed unconditionally: with a null
    // _activeSource (nothing to restore) and with a missed key (nothing restored) it said exactly
    // what it says on success. archive/handoffs/HANDOFF-GA-PUNCH-LIST.md cites this family of lines as evidence
    // that ducking works end to end; it never was such evidence, and AUD-2 corrects that entry.
    _logger.LogInformation(
      "Ducking ended: activeEvents={EventCount}, volumeRestored={Restored}, otherEntriesCleared={OtherEntries}",
      e.ActiveEventCount, restored, otherEntriesCleared);
  }

  /// <inheritdoc/>
  public async ValueTask DisposeAsync()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;

    _logger.LogInformation("Disposing AudioManager");

    // Unsubscribe from ducking events
    if (_duckingService != null)
    {
      _duckingService.DuckingLevelChanged -= OnDuckingLevelChanged;
      _duckingService.DuckingStateChanged -= OnDuckingStateChanged;
    }

    // Dispose play history tracker (unsubscribes from identification + BT metadata events)
    _playHistoryTracker?.Dispose();

    // Stop current playback (don't call StopAsync as it checks disposed flag)
    try
    {
      if (_activeSource is IPrimaryAudioSource primarySource)
      {
        await primarySource.StopAsync();
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Error stopping playback during disposal");
    }

    // Dispose cached sources
    foreach (var source in _sourceCache.Values)
    {
      try
      {
        UnsubscribeFromSourceStateChanges(source);
        await source.DisposeAsync();
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Error disposing source {SourceName}", source.Name);
      }
    }

    _sourceCache.Clear();

    // Dispose preference persistence (timer cleanup)
    _preferencePersistence?.Dispose();

    _switchLock.Dispose();
    _createLock.Dispose();

    _logger.LogInformation("AudioManager disposed");
  }
}
