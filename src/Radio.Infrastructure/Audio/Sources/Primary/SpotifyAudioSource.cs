using Microsoft.Extensions.Logging;
using Radio.Audio.SoundFlow;
using Radio.Audio.SoundFlow.Sources.Primary;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Fingerprinting.Models;
using Radio.Metrics;
using SoundFlow.Abstracts;
using SoundFlow.Structs;

namespace Radio.Infrastructure.Audio.Sources.Primary;

/// <summary>
/// Spotify, played by Soloist into a virtual PipeWire device and captured from it exactly as a USB input
/// is, so it reaches the speakers, Cast and the visualizers by the existing path. Transport and track data
/// come from <see cref="ISpotifyPlayer"/>, never from song recognition: Spotify's terms forbid analysing
/// its audio, so no identification service is passed to the base.
/// </summary>
/// <remarks>
/// The capture runs for as long as this is the selected source, also while paused, so resuming from a phone
/// is heard at once. The state therefore follows the player, not the capture.
/// </remarks>
public class SpotifyAudioSource : USBAudioSourceBase, IPausesForAnnouncements
{
  /// <summary>Metadata key: the page on Spotify for the current track.</summary>
  public const string SpotifyUrlKey = "SpotifyUrl";

  /// <summary>Metadata key: what is being played from (playlist, album or artist name).</summary>
  public const string ContextKey = "SpotifyContext";

  // Long enough for the local player to answer, short enough not to be felt when switching source.
  private static readonly TimeSpan LeaveTimeout = TimeSpan.FromSeconds(1.5);

  // The player reports a start a little after accepting it. Until then its state still says "not playing",
  // and must not be taken to mean there is nothing to pause.
  private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(3);

  // Real audio gathered before the first sound. The capture delivers 20 ms at a time, so this rides out late
  // blocks; it is also how far the speakers run behind the player.
  private const float CushionSeconds = 0.25f;

  private readonly ISpotifyPlayer _player;
  private readonly string _captureDevice;
  private readonly TimeProvider _time;
  private readonly Func<bool> _isAnnouncing;
  private readonly SemaphoreSlim _announcementLock = new(1, 1);
  private volatile bool _capturing;
  private volatile bool _pausedForAnnouncement;
  private volatile bool _skipResumeOnce;
  private long _startedAtTicks;
  private long _leftAtTicks;
  private IReadOnlyDictionary<string, object> _metadata = Describe(SpotifyPlayerState.Disconnected);

  /// <summary>Creates the source.</summary>
  public SpotifyAudioSource(
    ILogger<SpotifyAudioSource> logger,
    IAudioDeviceManager deviceManager,
    ISpotifyPlayer player,
    string captureDevice,
    IMetricsCollector? metricsCollector = null,
    SoundFlowPlaybackService? playbackService = null,
    Func<IAudioSource?>? getActiveSource = null,
    TimeProvider? timeProvider = null,
    Func<bool>? isAnnouncing = null)
    : base(logger, deviceManager, identificationService: null, metricsCollector, playbackService, getActiveSource)
  {
    _player = player;
    _captureDevice = captureDevice;
    _time = timeProvider ?? TimeProvider.System;
    _isAnnouncing = isAnnouncing ?? (() => false);
    _metadata = Describe(player.State);
    _player.StateChanged += OnPlayerStateChanged;
  }

  /// <inheritdoc/>
  public override string Name => "Spotify";

  /// <inheritdoc/>
  public override AudioSourceType Type => AudioSourceType.Spotify;

  /// <inheritdoc/>
  public override TimeSpan? Duration =>
    _player.State.Track?.DurationMs is { } ms and > 0 ? TimeSpan.FromMilliseconds(ms) : null;

  /// <inheritdoc/>
  public override TimeSpan Position => _player.State.PositionNow(_time.GetUtcNow());

  /// <inheritdoc/>
  public override bool IsSeekable => Duration is not null;

  /// <inheritdoc/>
  /// <remarks>Replaced whole on each change, so a reader never sees half of one track and half of the next.</remarks>
  public override IReadOnlyDictionary<string, object> Metadata => Volatile.Read(ref _metadata);

  /// <inheritdoc/>
  public override bool SupportsNext => true;

  /// <inheritdoc/>
  public override bool SupportsPrevious => true;

  /// <inheritdoc/>
  public override bool SupportsShuffle => true;

  /// <inheritdoc/>
  public override bool SupportsRepeat => true;

  /// <inheritdoc/>
  public override bool IsShuffleEnabled => _player.State.Shuffle;

  /// <inheritdoc/>
  public override RepeatMode RepeatMode => _player.State.Repeat switch
  {
    "track" => RepeatMode.One,
    "context" => RepeatMode.All,
    _ => RepeatMode.Off
  };

  /// <summary>Whether the capture is running, i.e. this source has been started and not stopped since.</summary>
  public bool IsCapturing => _capturing;

  /// <summary>When the capture last ended; the default value if it never has.</summary>
  public DateTimeOffset LeftAt => new(Interlocked.Read(ref _leftAtTicks), TimeSpan.Zero);

  /// <inheritdoc/>
  public bool IsPausedForAnnouncement => _pausedForAnnouncement;

  private bool IsPlayingOrStarting =>
    _player.State.IsPlaying || _time.GetUtcNow().UtcTicks - Interlocked.Read(ref _startedAtTicks) < StartGrace.Ticks;

  /// <summary>Notes that the player has just been told to play, before it says that it is.</summary>
  public void NoteStart() => Interlocked.Exchange(ref _startedAtTicks, _time.GetUtcNow().UtcTicks);

  private async Task StartPlayerAsync(CancellationToken cancellationToken)
  {
    await _player.PlayAsync(cancellationToken: cancellationToken);
    NoteStart();
  }

  /// <summary>
  /// Makes the next start leave the player alone, because the caller is about to tell it what to play and
  /// resuming first would sound a moment of the previous track.
  /// </summary>
  public void SkipResumeOnNextStart() => _skipResumeOnce = true;

  /// <inheritdoc/>
  public override async Task InitializeAsync(CancellationToken cancellationToken = default)
  {
    try
    {
      await InitializeUSBCaptureAsync(_captureDevice, cancellationToken);
    }
    catch
    {
      // Nobody keeps a source that failed here, but the player, which outlives it, would.
      await DisposeAsync();
      throw;
    }
  }

  /// <inheritdoc/>
  /// <remarks>While an announcement holds the music, the state is already Paused; pausing then means "leave it so".</remarks>
  public override Task PauseAsync(CancellationToken cancellationToken = default)
  {
    if (_pausedForAnnouncement)
    {
      _pausedForAnnouncement = false;
      Interlocked.Exchange(ref _startedAtTicks, 0);
      return Task.CompletedTask;
    }

    return base.PauseAsync(cancellationToken);
  }

  /// <inheritdoc/>
  public override Task NextAsync(CancellationToken cancellationToken = default) => _player.NextAsync(cancellationToken);

  /// <inheritdoc/>
  public override Task PreviousAsync(CancellationToken cancellationToken = default) => _player.PreviousAsync(cancellationToken);

  /// <inheritdoc/>
  public override Task SetShuffleAsync(bool enabled, CancellationToken cancellationToken = default) =>
    _player.SetShuffleAsync(enabled, cancellationToken);

  /// <inheritdoc/>
  public override Task SetRepeatModeAsync(RepeatMode mode, CancellationToken cancellationToken = default) =>
    _player.SetRepeatAsync(mode switch
    {
      RepeatMode.One => "track",
      RepeatMode.All => "context",
      _ => "off"
    }, cancellationToken);

  /// <inheritdoc/>
  protected override Task SeekCoreAsync(TimeSpan position, CancellationToken cancellationToken) =>
    _player.SeekAsync(position, cancellationToken);

  /// <inheritdoc/>
  protected override async Task PlayCoreAsync(CancellationToken cancellationToken)
  {
    if (!_capturing)
    {
      await StartCaptureAsync(cancellationToken);
      _capturing = true;
    }

    var skipResume = _skipResumeOnce;
    _skipResumeOnce = false;
    var state = _player.State;
    if (skipResume || state.IsPlaying)
    {
      // Reports that came while nothing was capturing were ignored, so this start has not been held yet.
      HoldIfAnnouncing(state);
      return;
    }

    if (state.Track is null)
    {
      // Nothing to resume. Not an error: the source is selected and waiting for a choice.
      DeclineToPlay();
      return;
    }

    try
    {
      await StartPlayerAsync(cancellationToken);
    }
    catch (SpotifyPlayerException ex)
    {
      Logger.LogWarning("Spotify did not resume: {Reason}", ex.Message);
      DeclineToPlay();
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// The base's drift correction repeats 2 ms at a time until the buffer holds 0.6 s. From an empty buffer
  /// that is about 300 repeats, heard as a flutter for the first seconds. Spotify's virtual device has no
  /// clock of its own and runs on the speakers', so there is normally no drift to correct: fill a cushion first instead.
  /// </remarks>
  protected internal override BufferedSoundGenerator<float> CreateCaptureGenerator(AudioEngine engine, AudioFormat format)
  {
    var generator = new BufferedSoundGenerator<float>(
      engine, format, Logger, metricsCollector: MetricsCollector, disableDriftCompensation: true);
    generator.ConfigurePriming(CushionSeconds);
    return generator;
  }

  /// <summary>Starts the capture. Separate so tests can run the rest without an audio device.</summary>
  internal virtual Task StartCaptureAsync(CancellationToken cancellationToken) => base.PlayCoreAsync(cancellationToken);

  /// <summary>
  /// Ends a start as Stopped. PlayAsync promotes to Playing unless the state CHANGED to a terminal one
  /// meanwhile, and Stopped to Stopped is not a change, so this passes through Ready.
  /// </summary>
  private void DeclineToPlay()
  {
    State = AudioSourceState.Ready;
    State = AudioSourceState.Stopped;
  }

  /// <summary>Sets the state from what the player is doing now, after a command that did not take effect.</summary>
  public void SyncToPlayer() => OnPlayerStateChanged(this, _player.State);

  /// <inheritdoc/>
  /// <remarks>Only the capture is rebuilt: the base version would also pause Spotify.</remarks>
  protected override async Task RestartCaptureAsync()
  {
    await base.StopCoreAsync(CancellationToken.None);
    await StartCaptureAsync(CancellationToken.None);
  }

  /// <inheritdoc/>
  protected override Task PauseCoreAsync(CancellationToken cancellationToken)
  {
    _pausedForAnnouncement = false;
    Interlocked.Exchange(ref _startedAtTicks, 0);
    return _player.PauseAsync(cancellationToken);
  }

  /// <inheritdoc/>
  protected override Task ResumeCoreAsync(CancellationToken cancellationToken) => StartPlayerAsync(cancellationToken);

  /// <inheritdoc/>
  protected override async Task StopCoreAsync(CancellationToken cancellationToken)
  {
    _pausedForAnnouncement = false;
    var wasCapturing = _capturing;
    _capturing = false;

    if (wasCapturing)
    {
      Interlocked.Exchange(ref _leftAtTicks, _time.GetUtcNow().UtcTicks);
    }

    if (wasCapturing && _player.State.IsConnected && IsPlayingOrStarting)
    {
      Interlocked.Exchange(ref _startedAtTicks, 0);
      try
      {
        await _player.PauseAsync(cancellationToken).WaitAsync(LeaveTimeout, cancellationToken);
      }
      catch (Exception ex) when (ex is SpotifyPlayerException or TimeoutException)
      {
        // Leaving must happen regardless. The capture stops below, so nothing more is heard.
        Logger.LogWarning("Spotify did not pause while leaving the source: {Reason}", ex.Message);
      }
    }

    await base.StopCoreAsync(cancellationToken);
  }

  /// <inheritdoc/>
  public async Task PauseForAnnouncementAsync()
  {
    await _announcementLock.WaitAsync();
    try
    {
      // Also when it is already held: something may have started the player again since.
      if (_capturing && IsPlayingOrStarting)
      {
        _pausedForAnnouncement = true;
        Interlocked.Exchange(ref _startedAtTicks, 0);
        await _player.PauseAsync();
      }
    }
    catch (Exception ex)
    {
      Logger.LogWarning("Spotify did not pause for an announcement: {Reason}", ex.Message);
    }
    finally
    {
      _announcementLock.Release();
    }
  }

  /// <inheritdoc/>
  public async Task ResumeAfterAnnouncementAsync()
  {
    await _announcementLock.WaitAsync();
    try
    {
      if (_pausedForAnnouncement)
      {
        _pausedForAnnouncement = false;
        await StartPlayerAsync(CancellationToken.None);
      }
    }
    catch (Exception ex)
    {
      Logger.LogWarning("Spotify did not resume after an announcement: {Reason}", ex.Message);
    }
    finally
    {
      _announcementLock.Release();
    }
  }

  /// <summary>No recognition result may touch this source's metadata, whoever raises it.</summary>
  protected override void UpdateMetadataFromFingerprint(TrackMetadata track, double confidence, DateTime identifiedAt)
  {
  }

  /// <inheritdoc/>
  protected override ValueTask DisposeAsyncCore()
  {
    _player.StateChanged -= OnPlayerStateChanged;
    _capturing = false;
    return base.DisposeAsyncCore();
  }

  private void OnPlayerStateChanged(object? sender, SpotifyPlayerState state)
  {
    Volatile.Write(ref _metadata, Describe(state));

    if (!_capturing)
    {
      return;
    }

    State = state.Status switch
    {
      SpotifyPlaybackStatus.Playing or SpotifyPlaybackStatus.Buffering => AudioSourceState.Playing,
      SpotifyPlaybackStatus.Paused => AudioSourceState.Paused,
      _ => AudioSourceState.Stopped
    };

    HoldIfAnnouncing(state);
  }

  /// <summary>Whether an announcement is speaking now.</summary>
  internal bool IsAnnouncing => _isAnnouncing();

  private void HoldIfAnnouncing(SpotifyPlayerState state)
  {
    if (state.IsPlaying && IsAnnouncing)
    {
      _ = HoldForAnnouncementAsync();
    }
  }

  /// <summary>
  /// Holds playback that began while an announcement was already speaking, whoever started it: the panel,
  /// the Play button or a phone. AudioManager acts only on changes to the announcements or the source, not on a start.
  /// </summary>
  private async Task HoldForAnnouncementAsync()
  {
    await PauseForAnnouncementAsync();
    if (!IsAnnouncing)
    {
      // It ended meanwhile, so AudioManager's resume may have come before this pause.
      await ResumeAfterAnnouncementAsync();
    }
  }

  private static Dictionary<string, object> Describe(SpotifyPlayerState state)
  {
    var metadata = new Dictionary<string, object> { ["Source"] = "Spotify" };
    if (state.Track is { } track)
    {
      metadata[StandardMetadataKeys.Title] = track.Title;
      metadata[StandardMetadataKeys.Artist] = track.Subtitle ?? StandardMetadataKeys.DefaultArtist;
      metadata[StandardMetadataKeys.Album] = track.Album ?? StandardMetadataKeys.DefaultAlbum;
      metadata[StandardMetadataKeys.AlbumArtUrl] = track.ImageUrl ?? StandardMetadataKeys.DefaultAlbumArtUrl;
      metadata[SpotifyUrlKey] = track.SpotifyUrl;
      if (state.Context is { Title.Length: > 0 } context)
      {
        metadata[ContextKey] = context.Title;
      }

      return metadata;
    }

    metadata[StandardMetadataKeys.Title] = !state.IsConnected ? "Spotify player isn't running"
      : !state.IsLoggedIn ? "Choose this console in the Spotify app"
      : "Choose something to play";
    metadata[StandardMetadataKeys.Artist] = StandardMetadataKeys.DefaultArtist;
    metadata[StandardMetadataKeys.Album] = StandardMetadataKeys.DefaultAlbum;
    metadata[StandardMetadataKeys.AlbumArtUrl] = StandardMetadataKeys.DefaultAlbumArtUrl;
    return metadata;
  }
}
