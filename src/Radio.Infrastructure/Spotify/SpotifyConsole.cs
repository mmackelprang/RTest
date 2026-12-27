using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Configuration.Abstractions;
using Radio.Configuration.Models;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Sources.Primary;

namespace Radio.Infrastructure.Spotify;

/// <summary>
/// What the console does with Spotify: play something chosen on the panel (selecting the source first),
/// follow a phone that starts playing here, and keep the list of saved stations.
/// </summary>
public sealed class SpotifyConsole : IHostedService
{
  /// <summary>Most stations that fit on the panel without paging.</summary>
  public const int MaxStations = 12;

  /// <summary>How long after connecting a report describes what was already going on, not a new start.</summary>
  internal static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

  /// <summary>How long a start asked for here may take to be reported. Spotify's servers can be slow.</summary>
  internal static readonly TimeSpan OwnStartTime = TimeSpan.FromSeconds(10);

  private readonly ILogger<SpotifyConsole> _logger;
  private readonly IOptionsMonitor<SpotifyOptions> _options;
  private readonly ISpotifyPlayer _player;
  private readonly ISpotifyLibrary _library;
  private readonly Func<IAudioManager> _audioManager;
  private readonly IConfigurationManager? _configuration;
  private readonly TimeProvider _time;
  private readonly SemaphoreSlim _startLock = new(1, 1);
  private readonly SemaphoreSlim _stationLock = new(1, 1);
  private SpotifyPlayerState _previous = SpotifyPlayerState.Disconnected;
  private long _connectedAtTicks;
  private long _ownStartAtTicks;

  /// <summary>Creates the service. <paramref name="audioManager"/> is deferred: it is built lazily.</summary>
  public SpotifyConsole(
    ILogger<SpotifyConsole> logger,
    IOptionsMonitor<SpotifyOptions> options,
    ISpotifyPlayer player,
    ISpotifyLibrary library,
    Func<IAudioManager> audioManager,
    IConfigurationManager? configuration = null,
    TimeProvider? timeProvider = null)
  {
    _logger = logger;
    _options = options;
    _player = player;
    _library = library;
    _audioManager = audioManager;
    _configuration = configuration;
    _time = timeProvider ?? TimeProvider.System;
  }

  /// <inheritdoc/>
  public Task StartAsync(CancellationToken cancellationToken)
  {
    _player.StateChanged += OnPlayerStateChanged;
    return Task.CompletedTask;
  }

  /// <inheritdoc/>
  public Task StopAsync(CancellationToken cancellationToken)
  {
    _player.StateChanged -= OnPlayerStateChanged;
    return Task.CompletedTask;
  }

  /// <summary>
  /// Plays <paramref name="uri"/>. A track on its own is how a station starts: Spotify's Autoplay follows
  /// it with similar songs, if the account has Autoplay on.
  /// </summary>
  /// <param name="uri">A track, album, playlist or artist.</param>
  /// <param name="contextUri">For a track: the album or playlist to carry on through afterwards.</param>
  /// <param name="list">For a track chosen from a library list, which has no URI of its own: that list.</param>
  /// <param name="offset">The track's place in <paramref name="list"/>; playback carries on from there.</param>
  /// <param name="shuffle">For an album or playlist: shuffled or in order. Null leaves it as it is.</param>
  /// <param name="cancellationToken">Cancellation token.</param>
  public async Task PlayAsync(
    string uri,
    string? contextUri = null,
    SpotifyList? list = null,
    int offset = 0,
    bool? shuffle = null,
    CancellationToken cancellationToken = default)
  {
    var (type, _) = SpotifyLibraryClient.SplitUri(uri);
    if (contextUri is not null)
    {
      SpotifyLibraryClient.SplitUri(contextUri);
    }

    await _startLock.WaitAsync(cancellationToken);
    try
    {
      EnsureReady();
      var source = await SelectSourceAsync(cancellationToken);
      Interlocked.Exchange(ref _ownStartAtTicks, _time.GetUtcNow().UtcTicks);
      try
      {
        if (shuffle is { } wanted && wanted != _player.State.Shuffle)
        {
          await _player.SetShuffleAsync(wanted, cancellationToken);
        }

        if (list is { } from && type == "track")
        {
          var page = await _library.GetListAsync(from, Math.Max(0, offset), 50, cancellationToken);
          var following = page.Items.Select(i => i.Uri).Where(u => u != uri && u.StartsWith("spotify:track:", StringComparison.Ordinal));
          await _library.PlayTracksAsync([uri, .. following], _player.State.DeviceName ?? "", cancellationToken);
        }
        else if (contextUri is not null)
        {
          await _library.PlayContextAsync(contextUri, uri, _player.State.DeviceName ?? "", cancellationToken);
        }
        else if (type == "artist")
        {
          // Soloist documents tracks, albums, playlists and episodes; artists only the Web API does.
          await _library.PlayContextAsync(uri, null, _player.State.DeviceName ?? "", cancellationToken);
        }
        else
        {
          if (type == "track" && _player.State.Repeat != "off")
          {
            // A repeating single track would never reach the similar songs.
            await _player.SetRepeatAsync("off", cancellationToken);
          }

          await _player.PlayAsync(uri, cancellationToken);
        }

        source.NoteStart();
        if (!ReferenceEquals(_audioManager().ActiveSource, source))
        {
          // Another source was chosen while Spotify was still getting ready.
          await _player.PauseAsync(cancellationToken);
        }
      }
      catch
      {
        Interlocked.Exchange(ref _ownStartAtTicks, 0);
        source.SyncToPlayer();
        throw;
      }
    }
    finally
    {
      _startLock.Release();
    }
  }

  /// <summary>Adds a track after the current one.</summary>
  public Task AddToQueueAsync(string trackUri, CancellationToken cancellationToken = default)
  {
    if (SpotifyLibraryClient.SplitUri(trackUri).Type != "track")
    {
      throw new SpotifyPlayerException("Only songs can be added to the queue.");
    }

    EnsureReady();
    return _player.AddToQueueAsync(trackUri, cancellationToken);
  }

  /// <summary>Saves or removes a station.</summary>
  public async Task SetStationAsync(string trackUri, bool saved, CancellationToken cancellationToken = default)
  {
    if (SpotifyLibraryClient.SplitUri(trackUri).Type != "track")
    {
      throw new SpotifyPlayerException("A station starts from a song.");
    }

    await _stationLock.WaitAsync(cancellationToken);
    try
    {
      var stations = _options.CurrentValue.Stations.Where(s => s != trackUri).ToList();
      if (saved)
      {
        if (stations.Count >= MaxStations)
        {
          throw new SpotifyPlayerException($"All {MaxStations} station buttons are in use. Remove one first.");
        }

        stations.Add(trackUri);
      }

      await SaveSettingAsync(nameof(SpotifyOptions.Stations), stations, cancellationToken);
    }
    finally
    {
      _stationLock.Release();
    }
  }

  /// <summary>Turns Spotify off, first stopping it and leaving its source while the player can still be told to.</summary>
  public async Task TurnOffAsync(CancellationToken cancellationToken = default)
  {
    await _startLock.WaitAsync(cancellationToken);
    try
    {
      var manager = _audioManager();
      if (manager.ActiveSource is SpotifyAudioSource source)
      {
        try
        {
          await manager.GetOrCreateSourceAsync(AudioSourceType.Radio, switchToSource: true, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
          _logger.LogWarning(ex, "Could not go back to the radio while turning Spotify off");
        }

        if (ReferenceEquals(manager.ActiveSource, source))
        {
          await source.StopAsync(cancellationToken);
        }
      }

      await SaveSettingAsync(nameof(SpotifyOptions.Enabled), false, cancellationToken);
    }
    finally
    {
      _startLock.Release();
    }
  }

  /// <summary>Stores one Spotify setting; it takes effect at once.</summary>
  public async Task SaveSettingAsync<T>(string name, T value, CancellationToken cancellationToken = default)
  {
    if (_configuration is null)
    {
      throw new SpotifyPlayerException("Settings can't be saved on this system.");
    }

    var storeId = _configuration.CurrentStoreType == ConfigurationStoreType.Sqlite ? "sqlite" : "config";
    await _configuration.SetValueAsync(storeId, $"{SpotifyOptions.SectionName}:{name}", value, cancellationToken);
  }

  private void EnsureReady()
  {
    var state = _player.State;
    if (!state.IsConnected)
    {
      throw new SpotifyPlayerException("The Spotify player isn't running.");
    }

    if (!state.IsLoggedIn)
    {
      throw new SpotifyPlayerException(
        $"Open Spotify on a phone or computer and choose \"{state.DeviceName ?? "Radio Console"}\" from the device list first.");
    }
  }

  private async Task<SpotifyAudioSource> SelectSourceAsync(CancellationToken cancellationToken)
  {
    var manager = _audioManager();
    SpotifyAudioSource? source;
    try
    {
      source = await manager.GetOrCreateSourceAsync(AudioSourceType.Spotify, switchToSource: false, cancellationToken) as SpotifyAudioSource;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      throw new SpotifyPlayerException("The Spotify audio device isn't set up on this console.", ex);
    }

    if (source is null)
    {
      throw new SpotifyPlayerException("Spotify is turned off, or its audio device isn't set up.");
    }

    if (!ReferenceEquals(manager.ActiveSource, source))
    {
      source.SkipResumeOnNextStart();
      await manager.SwitchSourceAsync(source, cancellationToken);
    }
    else if (!source.IsCapturing)
    {
      source.SkipResumeOnNextStart();
      await source.PlayAsync(cancellationToken);
    }

    return source;
  }

  private void OnPlayerStateChanged(object? sender, SpotifyPlayerState state)
  {
    var previous = Interlocked.Exchange(ref _previous, state);

    var now = _time.GetUtcNow().UtcTicks;
    if (state.IsConnected && !previous.IsConnected)
    {
      Interlocked.Exchange(ref _connectedAtTicks, now);
    }

    if (!state.IsPlaying || previous.IsPlaying)
    {
      return;
    }

    if (now - Interlocked.Exchange(ref _ownStartAtTicks, 0) < OwnStartTime.Ticks)
    {
      _ = Task.Run(DropOwnStartIfLeftAsync);
      return;
    }

    // Only a start that is seen to happen. Soloist's first report after connecting is whatever was already
    // going on, and taking the console over for that would undo the owner's last choice on every restart.
    if (now - Interlocked.Read(ref _connectedAtTicks) < SettleTime.Ticks || !_options.CurrentValue.AutoSwitchOnPlay)
    {
      return;
    }

    _ = Task.Run(FollowPhoneAsync);
  }

  /// <summary>A start asked for here has arrived. If the user has moved on since, it must not play on unheard.</summary>
  private async Task DropOwnStartIfLeftAsync()
  {
    try
    {
      if (_audioManager().ActiveSource?.Type != AudioSourceType.Spotify)
      {
        await _player.PauseAsync();
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning("Spotify did not pause after its source was left: {Reason}", ex.Message);
    }
  }

  private async Task FollowPhoneAsync()
  {
    try
    {
      if (!await _startLock.WaitAsync(0))
      {
        // The panel is starting something; it selects the source itself.
        return;
      }

      try
      {
        var manager = _audioManager();
        if (manager.GetCachedSource(AudioSourceType.Spotify) is SpotifyAudioSource left && _time.GetUtcNow() - left.LeftAt < SettleTime)
        {
          // Perhaps the tail of a start from just before leaving, with the pause right behind it.
          await Task.Delay(TimeSpan.FromSeconds(1), _time);
        }

        // Spotify selected but stopped counts as not selected: nothing is capturing it.
        if (manager.ActiveSource is not SpotifyAudioSource { IsCapturing: true } && _player.State.IsPlaying)
        {
          _logger.LogInformation("Playback was started from a Spotify app; selecting the Spotify source");
          await SelectSourceAsync(CancellationToken.None);
        }
      }
      finally
      {
        _startLock.Release();
      }
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Could not select the Spotify source for playback started elsewhere");
    }
  }
}
