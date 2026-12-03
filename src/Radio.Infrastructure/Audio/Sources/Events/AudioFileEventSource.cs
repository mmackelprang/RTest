using Microsoft.Extensions.Logging;
using Radio.Core.Interfaces.Audio;
using Radio.Audio.SoundFlow;
using Radio.Audio.SoundFlow.Sources;
using Radio.Audio.SoundFlow.Sources.Events;

namespace Radio.Infrastructure.Audio.Sources.Events;

/// <summary>
/// Audio file event source for notifications, doorbell sounds, etc.
/// Plays a single audio file as an ephemeral event using SoundFlow.
/// </summary>
public class AudioFileEventSource : EventAudioSourceBase
{
  private readonly string _filePath;
  private readonly TimeSpan _duration;
  private readonly string _name;
  private readonly SoundFlowPlaybackService? _playbackService;
  private Stream? _audioStream;
  private CancellationTokenSource? _playbackCts;
  private Task? _playbackTask;
  private string? _playbackId;

  // ⛔ ONE READER ONLY: OnVolumeChanged. Do NOT gate a stop, a dispose or a detach on this.
  //
  // It is a cached mirror of state SoundFlowPlaybackService._activePlayers owns authoritatively, and
  // it is wrong in BOTH directions: it reads false while audio is live (it is assigned only after
  // PlayFileAsync returns, by which point the player is already in the mixer), and the cancellation
  // handler clears it without stopping anything — which is PHN-10, where it disabled every stop path
  // in the attended-playback seam.
  //
  // It survives on ONE reader for a reason that does not go stale: the failure directions are not
  // comparable. A dropped volume change is a cosmetic miss on a source that is already stopping. A
  // skipped stop is a voice nothing can silence. PHN-2 UAT check #8 (volume changes voicemail
  // loudness) PASSED, so this reader works in the case that matters.
  //
  // ⚠ NOT because "an unconditional SetVolume would orphan a _baseVolumes entry" — an earlier draft
  // of this comment gave that as the reason and THIS ROW RETIRED IT. SetVolume does write
  // _baseVolumes[sourceId] before checking whether a player is registered (after ThrowIfDisposed, so
  // "before checking anything" would be wrong too), but StopCoreAsync and DisposeAsyncCore now both
  // reach SoundFlowPlaybackService.StopAsync unconditionally, and that method Removes the key. The
  // orphan is bounded by the source instance's lifetime, exactly like one from a source that did
  // play. TTSEventSource.OnVolumeChanged has always called SetVolume unconditionally.
  private bool _isPlaybackActive;
  private CancellationTokenSource _transportCts = new();
  private readonly object _transportLock = new();

  // Transport-owned pause flag, deliberately NOT derived from State. EventAudioSourceBase
  // assigns State only AFTER PauseCoreAsync / ResumeCoreAsync return, and SignalTransportChange
  // is called from inside those hooks; CancellationTokenSource.Cancel runs its registered
  // continuations inline, so AwaitCompletionAsync can wake and re-read State while State still
  // holds its PRE-transport value. Each hook writes this flag to its post-transport value
  // BEFORE it signals, so a waiter woken by the signal observes the transition that woke it.
  // Same job as TTSEventSource._isPaused - keeping a paused source from being read as finished
  // - though that one guards a poll and this one guards a deadline.
  private volatile bool _transportPaused;

  /// <summary>
  /// Initializes a new instance of the <see cref="AudioFileEventSource"/> class.
  /// </summary>
  /// <param name="filePath">The path to the audio file.</param>
  /// <param name="duration">The duration of the audio file.</param>
  /// <param name="logger">The logger instance.</param>
  /// <param name="playbackService">Optional SoundFlow playback service.</param>
  public AudioFileEventSource(
    string filePath,
    TimeSpan duration,
    ILogger<AudioFileEventSource> logger,
    SoundFlowPlaybackService? playbackService = null)
    : base(logger)
  {
    _filePath = filePath;
    _duration = duration;
    _name = $"Event: {Path.GetFileName(filePath)}";
    _playbackService = playbackService;
  }

  /// <summary>
  /// Initializes a new instance of the <see cref="AudioFileEventSource"/> class
  /// with a pre-loaded audio stream.
  /// </summary>
  /// <param name="name">The display name for the event.</param>
  /// <param name="audioStream">The pre-loaded audio stream.</param>
  /// <param name="duration">The duration of the audio.</param>
  /// <param name="logger">The logger instance.</param>
  /// <param name="playbackService">Optional SoundFlow playback service.</param>
  public AudioFileEventSource(
    string name,
    Stream audioStream,
    TimeSpan duration,
    ILogger<AudioFileEventSource> logger,
    SoundFlowPlaybackService? playbackService = null)
    : base(logger)
  {
    _filePath = string.Empty;
    _audioStream = audioStream;
    _duration = duration;
    _name = $"Event: {name}";
    _playbackService = playbackService;
  }

  /// <inheritdoc/>
  public override string Name => _name;

  /// <inheritdoc/>
  public override AudioSourceType Type => AudioSourceType.AudioFileEvent;

  /// <inheritdoc/>
  public override TimeSpan Duration => _duration;

  /// <inheritdoc/>
  /// <remarks>
  /// Read from the player rather than tracked here, so it stays correct across a seek. Falls back
  /// to zero when there is no player — which is also the state before playback starts.
  /// </remarks>
  public override TimeSpan Position =>
    _playbackService is not null && _playbackId is not null
      ? _playbackService.GetPosition(_playbackId) ?? TimeSpan.Zero
      : TimeSpan.Zero;

  /// <inheritdoc/>
  /// <remarks>
  /// True only on the file-path arm with a live playback service. The stream constructor is
  /// excluded deliberately: SoundFlow's StreamDataProvider is built over whatever stream it is
  /// handed, and a non-seekable stream would make Seek report false at runtime. Claiming
  /// IsSeekable and then failing is worse than reporting false.
  /// </remarks>
  public override bool IsSeekable =>
    _playbackService is not null
    && _playbackId is not null
    && !string.IsNullOrEmpty(_filePath);

  /// <summary>
  /// Gets the path to the audio file.
  /// </summary>
  public string FilePath => _filePath;

  /// <inheritdoc/>
  public override object GetSoundComponent()
  {
    // Return the playback ID for mixer integration, or fallback to stream/path
    if (!string.IsNullOrEmpty(_playbackId))
    {
      return _playbackId;
    }
    return _audioStream ?? (object)_filePath;
  }

  /// <inheritdoc/>
  public override async Task InitializeAsync(CancellationToken cancellationToken = default)
  {
    await base.InitializeAsync(cancellationToken);

    try
    {
      // Load the file if not already loaded as a stream
      if (_audioStream == null && !string.IsNullOrEmpty(_filePath))
      {
        if (!File.Exists(_filePath))
        {
          throw new FileNotFoundException($"Audio file not found: {_filePath}");
        }

        _audioStream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Logger.LogDebug("Loaded audio file: {FilePath}", _filePath);
      }

      // Generate a unique playback ID
      _playbackId = $"audio-event-{Guid.NewGuid():N}";

      State = AudioSourceState.Ready;
      Logger.LogInformation("Audio file event source initialized: {Name}", _name);
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to initialize audio file event source");
      State = AudioSourceState.Error;
      throw;
    }
  }

  /// <inheritdoc/>
  protected override Task PlayCoreAsync(CancellationToken cancellationToken)
  {
    _playbackCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

    Logger.LogDebug("Playing audio file event: {Name}", _name);

    try
    {
      // Reset stream position if possible
      if (_audioStream?.CanSeek == true)
      {
        _audioStream.Position = 0;
      }

      // Start playback through SoundFlow if available
      if (_playbackService != null && _playbackId != null)
      {
        _playbackTask = PlayWithSoundFlowAsync(_playbackCts.Token);
      }
      else
      {
        // Fallback: simulate playback by waiting for the duration
        Logger.LogDebug("SoundFlow playback service not available, using simulation");
        _playbackTask = PlaybackLoopAsync(_playbackCts.Token);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error during audio file event playback");
      State = AudioSourceState.Error;
      OnPlaybackCompleted(PlaybackCompletionReason.Error, ex);
    }

    return Task.CompletedTask;
  }

  private async Task PlayWithSoundFlowAsync(CancellationToken cancellationToken)
  {
    try
    {
      bool success;
      if (!string.IsNullOrEmpty(_filePath))
      {
        // Play from file path
        success = await _playbackService!.PlayFileAsync(
          _playbackId!,
          _filePath,
          Volume,
          cancellationToken);
      }
      else if (_audioStream != null)
      {
        // Play from stream
        success = await _playbackService!.PlayStreamAsync(
          _playbackId!,
          _audioStream,
          Volume,
          cancellationToken);
      }
      else
      {
        Logger.LogError("No audio file or stream available for playback");
        State = AudioSourceState.Error;
        OnPlaybackCompleted(PlaybackCompletionReason.Error, new InvalidOperationException("No audio source"));
        return;
      }

      if (!success)
      {
        Logger.LogError("Failed to start SoundFlow playback");
        State = AudioSourceState.Error;
        OnPlaybackCompleted(PlaybackCompletionReason.Error, new InvalidOperationException("Playback failed"));
        return;
      }

      _isPlaybackActive = true;

      // Wait for the content to finish. Position-driven and re-armed by transport, so a seek or
      // a pause does not make completion fire at the wrong time (ADR-029 §14 Q4).
      await AwaitCompletionAsync(cancellationToken);

      if (!cancellationToken.IsCancellationRequested)
      {
        _isPlaybackActive = false;
        State = AudioSourceState.Stopped;
        OnPlaybackCompleted(PlaybackCompletionReason.EndOfContent);
      }
    }
    catch (OperationCanceledException)
    {
      // ⚠ NOTHING HAS BEEN STOPPED HERE, and an earlier version of this comment said "Playback was
      // stopped", which is the sentence that hid PHN-10. Cancellation unblocks AwaitCompletionAsync
      // and ends this task; the SoundFlow SoundPlayer is untouched and still attached to the mixer.
      // Only SoundFlowPlaybackService.StopAsync detaches it, and only StopCoreAsync and
      // DisposeAsyncCore call that.
      //
      // ⚠ This flag is therefore NOT a proxy for "audio is reaching the speakers" and must never be
      // used to gate a stop again. It is cleared here so that OnVolumeChanged — since PHN-10 its ONE
      // remaining reader — stops writing volumes for a source that is going away.
      _isPlaybackActive = false;
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error during SoundFlow playback");
      State = AudioSourceState.Error;
      OnPlaybackCompleted(PlaybackCompletionReason.Error, ex);
    }
  }

  private async Task PlaybackLoopAsync(CancellationToken cancellationToken)
  {
    try
    {
      await Task.Delay(_duration, cancellationToken);
      if (!cancellationToken.IsCancellationRequested)
      {
        State = AudioSourceState.Stopped;
        OnPlaybackCompleted(PlaybackCompletionReason.EndOfContent);
      }
    }
    catch (OperationCanceledException)
    {
      // Playback was stopped
    }
  }

  /// <inheritdoc/>
  protected override Task SeekCoreAsync(TimeSpan position, CancellationToken cancellationToken)
  {
    if (position < TimeSpan.Zero || position > _duration)
    {
      throw new ArgumentOutOfRangeException(nameof(position), "Seek position out of range");
    }

    // Both null-forgiving operators are justified by the guard in SeekAsync, not by hope:
    // EventAudioSourceBase.SeekAsync reaches this only when IsSeekable is true, and IsSeekable
    // above requires _playbackService and _playbackId to both be non-null.
    var moved = _playbackService!.Seek(_playbackId!, position);
    if (!moved)
    {
      Logger.LogWarning(
        "Seek to {Position} was refused by the player for {Name}", position, _name);
    }

    // Re-arm the completion wait either way: on a refusal nothing moved, so recomputing simply
    // restores the same deadline.
    SignalTransportChange();
    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  protected override Task PauseCoreAsync(CancellationToken cancellationToken)
  {
    // Written before the signal below, not after: the waiter woken by SignalTransportChange
    // reads this flag, and State is still Playing at this point (see the field comment).
    _transportPaused = true;

    if (_playbackService is not null && _playbackId is not null)
    {
      _playbackService.Pause(_playbackId);
    }

    // The completion wait must stop counting: a paused source consumes no audio, so it has no
    // deadline. Without this, a pause longer than the remaining audio fires EndOfContent on a
    // source that is silent and unfinished.
    SignalTransportChange();
    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  protected override Task ResumeCoreAsync(CancellationToken cancellationToken)
  {
    if (_playbackService is not null && _playbackId is not null)
    {
      _playbackService.Resume(_playbackId);
    }

    // Cleared after the resume has been issued to the player and before the signal, so the
    // woken waiter recomputes a real deadline instead of re-arming the infinite one. State is
    // still Paused at this point (see the field comment).
    _transportPaused = false;

    SignalTransportChange();
    return Task.CompletedTask;
  }

  /// <summary>
  /// Cancels the current completion wait so it recomputes its deadline from the player's real
  /// position. Called by every transport override. Not a timer and not a poll - it fires only
  /// on a user action.
  ///
  /// The previous source is cancelled and disposed OUTSIDE the lock, deliberately, and both
  /// halves of that need a reason.
  ///
  /// Cancel is outside because it runs its registered continuations inline: cancelling under
  /// _transportLock would execute the waiter's next loop iteration - which itself takes
  /// _transportLock - from inside the critical section, on the cancelling thread.
  ///
  /// Dispose is safe outside for a narrower reason than it looks. AwaitCompletionAsync copies
  /// the token VALUE out under the lock rather than keeping the source, so
  /// CancellationTokenSource.Token - the getter documented to throw once the source is disposed
  /// - has already run while the source was live. And Cancel strictly precedes Dispose here, so
  /// any copy still in flight is an ALREADY-CANCELLED token; CreateLinkedTokenSource completes
  /// a link built from one immediately rather than parking the waiter on a source that is gone.
  /// </summary>
  private void SignalTransportChange()
  {
    CancellationTokenSource previous;
    lock (_transportLock)
    {
      previous = _transportCts;
      _transportCts = new CancellationTokenSource();
    }

    previous.Cancel();
    previous.Dispose();
  }

  /// <summary>
  /// Waits until the content is finished, re-arming whenever transport moves.
  ///
  /// Replaces a single wall-clock Task.Delay(_duration): that delay was correct only for a
  /// playback that is never sought and never paused, which is exactly what ADR-029 stops being
  /// true. If GetPosition yields nothing, remaining falls back to the full duration and the
  /// behaviour is identical to the delay it replaces.
  /// </summary>
  /// <param name="cancellationToken">Cancels the wait outright, e.g. on stop or dispose.</param>
  /// <returns>A task that completes when the content is finished.</returns>
  private async Task AwaitCompletionAsync(CancellationToken cancellationToken)
  {
    while (!cancellationToken.IsCancellationRequested)
    {
      // The token, not the source. SignalTransportChange disposes the previous source outside
      // the lock, and CancellationTokenSource.Token throws ObjectDisposedException once that
      // has happened - which would surface here as an Error state. A copied token stays usable,
      // and Cancel precedes Dispose there, so a copy taken from a source that is about to go
      // away is an already-cancelled token.
      CancellationToken transportToken;
      lock (_transportLock)
      {
        transportToken = _transportCts.Token;
      }

      TimeSpan remaining;
      if (_transportPaused)
      {
        // No deadline while paused - wait for the next transport event instead. Read from the
        // transport flag rather than State: the base class assigns State after the transport
        // hook returns, so State is not yet current when the signal wakes this loop.
        remaining = Timeout.InfiniteTimeSpan;
      }
      else
      {
        var position = _playbackService?.GetPosition(_playbackId!) ?? TimeSpan.Zero;
        remaining = _duration - position;
        if (remaining <= TimeSpan.Zero)
        {
          return;
        }
      }

      using var linked =
        CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, transportToken);
      try
      {
        await Task.Delay(remaining, linked.Token);
        return;
      }
      catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
      {
        // A transport event landed. Recompute and wait again.
      }
    }
  }

  /// <inheritdoc/>
  protected override async Task StopCoreAsync(CancellationToken cancellationToken)
  {
    Logger.LogDebug("Stopping audio file event playback");
    _playbackCts?.Cancel();

    // A stopped source must not inherit a stale pause: PlayAsync can be called again on this
    // instance, and a leftover true would arm an infinite wait on the next playback.
    _transportPaused = false;

    // ⛔ UNCONDITIONAL, and the missing condition is the whole of PHN-10. This used to read
    // `if (_playbackService != null && _playbackId != null && _isPlaybackActive)`, and
    // _isPlaybackActive was ALWAYS false by the time control reached here on every real stop path.
    //
    // EventPlaybackService.TearDownAsync's FIRST statement is playback.Cancel(); _playbackCts is a
    // linked source over that token; AwaitCompletionAsync's filter does not swallow it; and
    // PlayWithSoundFlowAsync's catch (OperationCanceledException) clears the flag while stopping
    // nothing. TearDownAsync then awaits a ducking release fade (Audio:DuckingReleaseMs, 500 ms
    // shipped) before it calls us, so the flag is deterministically false rather than racily so.
    //
    // The consequence was not "two voicemails" but "nothing can stop a voicemail": the user's Stop
    // button, doorbell preemption, the GvMedia:MaxPlaybackSeconds guarantee, the /sleep edges and the
    // last-circuit backstop all funnel through the same disarmed guard.
    //
    // ⚠ Kept BEFORE the _playbackTask join below: stop the audio, then reap the task. Reversing them
    // re-opens the window by up to the join's one-second timeout.
    //
    // ⚠ SoundFlowPlaybackService.StopAsync is a safe no-op on an unregistered id — it TryGetValues
    // and does nothing when the key is absent — which is precisely the "null-guarded and idempotent"
    // property AudioSourceBase.StopAsync's contract already assumes of every StopCoreAsync. It also
    // calls ThrowIfDisposed, hence the catch: an escaping ObjectDisposedException here would skip
    // OnPlaybackCompleted(UserStopped) below. TTSEventSource.StopCoreAsync wraps for the same reason.
    //
    // ⭐ AND IT IGNORES THE TOKEN ENTIRELY — cancellationToken appears in StopAsync's signature and
    // nowhere in its body; it is never observed and never forwarded. That is what makes an
    // ALREADY-CANCELLED token still stop the audio, which is the case on the /sleep edges and the
    // last-circuit backstop. Forwarding it is kept anyway so a future implementation that honours it
    // gets the caller's token rather than none.
    if (_playbackService != null && _playbackId != null)
    {
      try
      {
        await _playbackService.StopAsync(_playbackId, cancellationToken);
      }
      catch (Exception ex)
      {
        Logger.LogWarning(ex, "Error stopping audio file event playback through SoundFlow");
      }

      _isPlaybackActive = false;
    }

    // Wait for the playback task to complete
    if (_playbackTask != null)
    {
      try
      {
        await _playbackTask.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken);
      }
      catch (TimeoutException)
      {
        Logger.LogWarning("Playback task did not complete within timeout");
      }
      catch (OperationCanceledException)
      {
        // Expected when cancellation occurs
      }
    }

    OnPlaybackCompleted(PlaybackCompletionReason.UserStopped);
  }

  /// <inheritdoc/>
  protected override async ValueTask DisposeAsyncCore()
  {
    Logger.LogDebug("Disposing audio file event source");
    _playbackCts?.Cancel();
    _playbackCts?.Dispose();

    // The live transport source is owned here too - SignalTransportChange only ever disposes
    // the one it REPLACES, so without this the last one leaks per instance. Read it under the
    // lock because SignalTransportChange swaps the field there, and cancel before disposing to
    // keep the invariant AwaitCompletionAsync relies on: a token copy is never left waiting on
    // a source that was disposed without being cancelled first.
    CancellationTokenSource transport;
    lock (_transportLock)
    {
      transport = _transportCts;
    }

    transport.Cancel();
    transport.Dispose();

    // ⛔ UNCONDITIONAL — see StopCoreAsync. This guard was dead for the SAME upstream reason that
    // one was: EventPlaybackService.ReleaseSourceAsync calls source.StopAsync() and then
    // source.DisposeAsync(), and TearDownAsync has already cancelled the playback token before
    // either — so _isPlaybackActive was false on entry to both. The voicemail arm therefore had no
    // working backstop at any layer, where TTSEventSource has one.
    //
    // ⚠ It is NOT dead "because StopCoreAsync joins _playbackTask first", and an earlier draft of
    // this comment said so. That join is `WaitAsync(TimeSpan.FromSeconds(1), cancellationToken)`
    // with TimeoutException and OperationCanceledException both swallowed, so it does NOT guarantee
    // the cancellation handler has run — it usually has, which is not the same claim.
    //
    // ⚠ Deliberately NOT the IsPlaying(...) form TTSEventSource uses. IsPlaying answers
    // `player.State == PlaybackState.Playing`, so a PAUSED source would be left registered and still
    // attached to the SoundFlow mixer. Unconditional has no such hole and costs a dictionary miss.
    if (_playbackService != null && _playbackId != null)
    {
      try
      {
        await _playbackService.StopAsync(_playbackId);
      }
      catch (Exception ex)
      {
        Logger.LogWarning(ex, "Error stopping audio file event playback during disposal");
      }

      _isPlaybackActive = false;
    }

    _audioStream?.Dispose();
  }

  /// <inheritdoc/>
  protected override void OnVolumeChanged(float volume)
  {
    // Apply volume to SoundFlow playback if active
    if (_playbackService != null && _playbackId != null && _isPlaybackActive)
    {
      _playbackService.SetVolume(_playbackId, volume);
      Logger.LogDebug("Audio file event volume changed to {Volume}", volume);
    }
    else
    {
      // ⚠ Says "not applied", NOT "not yet playing", and the difference is this row's whole subject.
      // _isPlaybackActive is false both before playback starts AND after a cancellation that stopped
      // nothing — see the field comment — so a message naming the source's playback state asserts
      // something this branch cannot know. It knows only that it did not write the volume.
      Logger.LogDebug(
        "Audio file event volume changed to {Volume} (not applied - no active playback registered)",
        volume);
    }
  }
}
