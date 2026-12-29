using Radio.Web.Models;
using Radio.Web.Services.ApiClients;
using Radio.Web.Services.Hub;
using Radzen;

namespace Radio.Web.Services.Remote;

/// <summary>What the console is doing, as one phone sees it, and the way that phone asks for changes.</summary>
/// <remarks>
/// Live updates come from the hub. The state is also read again every three seconds while the console can't be
/// reached or the hub is down, so the page rights itself without being touched. One per circuit.
/// </remarks>
public sealed class RemoteConsole : IAsyncDisposable
{
  private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(3);

  private readonly AudioApiService _audio;
  private readonly SourcesApiService _sources;
  private readonly SystemApiService _system;
  private readonly AudioStateHubService _hub;
  private readonly NotificationService _notifications;
  private readonly TimeProvider _time;
  private readonly CancellationTokenSource _life = new();
  private int _running;

  public RemoteConsole(AudioApiService audio, SourcesApiService sources, SystemApiService system,
    AudioStateHubService hub, NotificationService notifications, TimeProvider time)
  {
    _audio = audio;
    _sources = sources;
    _system = system;
    _hub = hub;
    _notifications = notifications;
    _time = time;
  }

  public PlaybackStateDto? Playback { get; private set; }
  public NowPlayingDto? NowPlaying { get; private set; }
  public AudioSourceDto? Source { get; private set; }

  /// <summary>Whether the API answered the last read. True until the first one fails, so nothing flashes up at the start.</summary>
  public bool IsReachable { get; private set; } = true;

  public bool IsAsleep { get; private set; }
  public bool CanControl => Playback is not null && IsReachable && !IsAsleep;
  public bool IsMuted => Playback?.IsMuted ?? false;
  public int VolumePercent => (int)Math.Round((Playback?.Volume ?? 0) * 100);

  /// <summary>Whether an action is under way.</summary>
  public bool IsBusy => Volatile.Read(ref _running) == 1;

  /// <summary>Raised on any thread after any of the above changes.</summary>
  public event Action? Changed;

  public async Task StartAsync()
  {
    _hub.PlaybackStateChanged += OnPlaybackStateChangedAsync;
    _hub.NowPlayingChanged += OnNowPlayingChangedAsync;
    _hub.VolumeChanged += OnVolumeChangedAsync;
    _hub.SourceChanged += RefreshAsync;
    _hub.SleepStateChanged += OnSleepStateChangedAsync;
    await _hub.StartAsync();
    await RefreshAsync();
    _ = KeepUpAsync();
  }

  public async Task RefreshAsync()
  {
    // Asked first because it keeps "no answer" apart from "nothing is playing", and fails without filling the log.
    var source = await _sources.ReadPrimarySourceAsync(_life.Token);
    if (_life.IsCancellationRequested)
    {
      return;
    }

    if (!source.Succeeded)
    {
      IsReachable = false;
      Changed?.Invoke();
      return;
    }

    var playback = _audio.GetPlaybackStateAsync(_life.Token);
    var nowPlaying = _audio.GetNowPlayingAsync(_life.Token);
    var sleep = _system.GetSleepAsync(_life.Token);
    await Task.WhenAll(playback, nowPlaying, sleep);
    if (_life.IsCancellationRequested)
    {
      return;
    }

    Source = source.Source;
    Playback = await playback ?? Playback;
    NowPlaying = await nowPlaying;
    IsAsleep = (await sleep)?.IsSleeping ?? IsAsleep;
    IsReachable = Playback is not null;
    Changed?.Invoke();
  }

  /// <summary>
  /// Runs one action and reports whether it worked. While one is running others are ignored, so quick taps do a
  /// thing once. On failure it says <paramref name="failed"/> and shows how things really are. Never throws.
  /// </summary>
  public Task<bool> RunAsync(Func<CancellationToken, Task<bool>> action, string failed) =>
    RunAsync(action, () => Task.FromResult(failed));

  /// <summary>As the other, for a message that depends on why it failed.</summary>
  public async Task<bool> RunAsync(Func<CancellationToken, Task<bool>> action, Func<Task<string>> failed)
  {
    if (Interlocked.Exchange(ref _running, 1) == 1)
    {
      return false;
    }

    Changed?.Invoke();
    var worked = false;
    try
    {
      worked = await action(_life.Token);
    }
    catch (Exception)
    {
      // Said below. The API clients log their own failures.
    }
    finally
    {
      Volatile.Write(ref _running, 0);
    }

    if (!worked && !_life.IsCancellationRequested)
    {
      Say(await failed());
    }

    await RefreshAsync();
    return worked;
  }

  /// <summary>Sets the volume, 0 to 100. Not run one at a time like the other actions: a drag's last value must always be sent.</summary>
  public async Task SetVolumeAsync(int percent)
  {
    if (await _audio.SetVolumeAsync(percent / 100f, _life.Token) is null)
    {
      if (!_life.IsCancellationRequested)
      {
        Say("Couldn't change the volume.");
      }

      return;
    }

    if (Playback is { } playback)
    {
      Playback = playback with { Volume = percent / 100f };
    }

    Changed?.Invoke();
  }

  /// <summary>Asks for the opposite of what this phone shows, so that two phones muting at once both end up muted.</summary>
  public Task<bool> ToggleMuteAsync()
  {
    var muted = !IsMuted;
    return RunAsync(async ct => await _audio.UpdatePlaybackStateAsync(new(null, null, muted, null), ct) is not null,
      muted ? "Couldn't mute." : "Couldn't unmute.");
  }

  /// <summary>
  /// Starts <paramref name="name"/> playing and says so, since the tab it was started from doesn't show what plays.
  /// </summary>
  /// <param name="name">What was chosen: a song, an album, a playlist.</param>
  /// <param name="shuffle">Whether it was started shuffled.</param>
  /// <param name="start">Starts it, answering with the server's reason when it wouldn't.</param>
  public async Task StartMusicAsync(string name, bool shuffle, Func<CancellationToken, Task<(bool Ok, string? Error)>> start)
  {
    if (IsAsleep)
    {
      Say("The console is asleep. Wake it on the Playing tab.");
      return;
    }

    string? reason = null;
    var worked = await RunAsync(async ct =>
    {
      (var ok, reason) = await start(ct);
      return ok;
    }, () => Task.FromResult(reason ?? $"Couldn't play {name}."));
    if (worked)
    {
      _notifications.Notify(NotificationSeverity.Info, "", $"{(shuffle ? "Shuffling" : "Playing")} {name.TrimEnd('.')}.", 3000);
    }
  }

  public Task<bool> WakeAsync() => RunAsync(ct => _system.SetSleepAsync(false, ct), "Couldn't wake the console.");

  private void Say(string message) => _notifications.Notify(NotificationSeverity.Warning, "", message, 4000);

  private async Task KeepUpAsync()
  {
    var wasConnected = _hub.IsConnected;
    try
    {
      while (true)
      {
        await Task.Delay(RetryEvery, _time, _life.Token);
        var isConnected = _hub.IsConnected;
        if (!IsReachable || !isConnected || !wasConnected)
        {
          await RefreshAsync();
        }

        wasConnected = isConnected;
      }
    }
    catch (OperationCanceledException)
    {
      // The page has gone.
    }
  }

  private async Task OnPlaybackStateChangedAsync()
  {
    if (await _audio.GetPlaybackStateAsync(_life.Token) is { } playback)
    {
      // While a song plays this comes twice a second for the position alone, which no screen here shows.
      var isNews = Playback is null || Playback with { Position = null } != playback with { Position = null };
      Playback = playback;
      if (isNews)
      {
        Changed?.Invoke();
      }
    }
  }

  private Task OnNowPlayingChangedAsync(NowPlayingDto? nowPlaying)
  {
    NowPlaying = nowPlaying;
    Changed?.Invoke();
    return Task.CompletedTask;
  }

  private Task OnVolumeChangedAsync(VolumeDto? volume)
  {
    if (volume is not null && Playback is { } playback)
    {
      Playback = playback with { Volume = volume.Volume, IsMuted = volume.IsMuted };
      Changed?.Invoke();
    }

    return Task.CompletedTask;
  }

  private Task OnSleepStateChangedAsync(bool isSleeping)
  {
    IsAsleep = isSleeping;
    Changed?.Invoke();
    return Task.CompletedTask;
  }

  public ValueTask DisposeAsync()
  {
    _hub.PlaybackStateChanged -= OnPlaybackStateChangedAsync;
    _hub.NowPlayingChanged -= OnNowPlayingChangedAsync;
    _hub.VolumeChanged -= OnVolumeChangedAsync;
    _hub.SourceChanged -= RefreshAsync;
    _hub.SleepStateChanged -= OnSleepStateChangedAsync;
    _life.Cancel();
    return ValueTask.CompletedTask;
  }
}
