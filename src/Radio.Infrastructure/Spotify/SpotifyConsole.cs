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

  private readonly ILogger<SpotifyConsole> _logger;
  private readonly IOptionsMonitor<SpotifyOptions> _options;
  private readonly ISpotifyPlayer _player;
  private readonly ISpotifyLibrary _library;
  private readonly Func<IAudioManager> _audioManager;
  private readonly IConfigurationManager? _configuration;
  private readonly SemaphoreSlim _startLock = new(1, 1);
  private readonly SemaphoreSlim _stationLock = new(1, 1);
  private SpotifyPlayerState _previous = SpotifyPlayerState.Disconnected;

  /// <summary>Creates the service. <paramref name="audioManager"/> is deferred: it is built lazily.</summary>
  public SpotifyConsole(
    ILogger<SpotifyConsole> logger,
    IOptionsMonitor<SpotifyOptions> options,
    ISpotifyPlayer player,
    ISpotifyLibrary library,
    Func<IAudioManager> audioManager,
    IConfigurationManager? configuration = null)
  {
    _logger = logger;
    _options = options;
    _player = player;
    _library = library;
    _audioManager = audioManager;
    _configuration = configuration;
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
      }
      catch
      {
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

    // Only a start that is seen to happen. The first report after connecting is whatever was already going
    // on, and taking the console over for that would undo the owner's last choice on every restart.
    // Logging in is part of a start: the first time a phone picks the console, both arrive together.
    if (!state.IsPlaying || previous.IsPlaying || !previous.IsConnected || !_options.CurrentValue.AutoSwitchOnPlay)
    {
      return;
    }

    _ = Task.Run(FollowPhoneAsync);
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
        if (_audioManager().ActiveSource?.Type != AudioSourceType.Spotify && _player.State.IsPlaying)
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
