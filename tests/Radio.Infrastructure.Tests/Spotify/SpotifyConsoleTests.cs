using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Radio.Audio.SoundFlow;
using Radio.Configuration.Abstractions;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.Audio.Sources.Primary;
using Radio.Infrastructure.Spotify;

namespace Radio.Infrastructure.Tests.Spotify;

/// <summary>The Spotify source and what the console does with it, through a real <see cref="AudioManager"/>.</summary>
public sealed class SpotifyConsoleTests : IAsyncLifetime
{
  private const string Song = "spotify:track:song";

  private readonly FakePlayer _player = new();
  private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
  private readonly Mock<ISpotifyLibrary> _library = new();
  private readonly Mock<IDuckingService> _ducking = new();
  private readonly Mock<IConfigurationManager> _configuration = new();
  private readonly TestOptions<SpotifyOptions> _options = new(new SpotifyOptions { Enabled = true });
  private readonly SourceWithoutDevice _source;
  private readonly AudioManager _manager;
  private readonly SpotifyConsole _console;

  public SpotifyConsoleTests()
  {
    _source = new SourceWithoutDevice(_player, _time, () => _ducking.Object.IsDucking);
    var factory = new Mock<IAudioSourceFactory>();
    factory.Setup(f => f.CreateSource(AudioSourceType.Spotify)).Returns(_source);
    factory.Setup(f => f.CreateSource(AudioSourceType.Radio)).Returns(Radio().Object);
    var engine = new Mock<IAudioEngine>();
    engine.Setup(e => e.GetMasterMixer()).Returns(Mock.Of<IMasterMixer>(m => m.GetActiveSources() == Array.Empty<IAudioSource>()));
    engine.Setup(e => e.IsReady).Returns(true);
    _manager = new AudioManager(NullLogger<AudioManager>.Instance, engine.Object, factory.Object, duckingService: _ducking.Object);
    _console = new SpotifyConsole(
      NullLogger<SpotifyConsole>.Instance, _options, _player, _library.Object, () => _manager, _configuration.Object, _time);

    // As the real player does: a command is answered, and then the state follows.
    _player.OnCommand = command =>
    {
      if (command.StartsWith("play"))
      {
        _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing, Track = _player.State.Track ?? Item(Song) });
      }
      else if (command == "pause")
      {
        _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Paused });
      }

      return Task.CompletedTask;
    };
  }

  public async Task InitializeAsync()
  {
    await _console.StartAsync(CancellationToken.None);
    // Connected some time ago.
    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Idle });
    _time.Advance(TimeSpan.FromMinutes(1));
  }

  public async Task DisposeAsync()
  {
    await _console.StopAsync(CancellationToken.None);
    await _manager.DisposeAsync();
  }

  [Fact]
  public async Task PlayingFromThePanel_SelectsTheSource_WithoutFirstResumingTheOldTrack()
  {
    await _manager.GetOrCreateSourceAsync(AudioSourceType.Radio);
    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Paused, Track = Item("spotify:track:old") });

    await _console.PlayAsync(Song);

    Assert.Same(_source, _manager.ActiveSource);
    Assert.Equal([$"play {Song}"], _player.Commands);
    Assert.Equal(AudioSourceState.Playing, _source.State);
  }

  [Fact]
  public async Task ATrackFromAList_IsPlayedInThatList()
  {
    await _console.PlayAsync(Song, contextUri: "spotify:playlist:p", shuffle: true);
    _library.Verify(l => l.PlayContextAsync("spotify:playlist:p", Song, "Radio Console", It.IsAny<CancellationToken>()));
    Assert.Equal(["shuffle True"], _player.Commands);

    _library.Setup(l => l.GetListAsync(SpotifyList.LikedSongs, 7, 50, It.IsAny<CancellationToken>()))
      .ReturnsAsync(new SpotifyItemPage([Item(Song), Item("spotify:track:b")], 9, null));
    await _console.PlayAsync(Song, list: SpotifyList.LikedSongs, offset: 7);
    _library.Verify(l => l.PlayTracksAsync(new[] { Song, "spotify:track:b" }, "Radio Console", It.IsAny<CancellationToken>()));
  }

  [Fact]
  public async Task AStation_TurnsRepeatOff_SoItCanReachSimilarSongs()
  {
    _player.Report(_player.State with { Repeat = "track" });
    await _console.PlayAsync(Song);
    Assert.Equal(["repeat off", $"play {Song}"], _player.Commands);
  }

  [Fact]
  public async Task WithoutAPlayer_NothingIsSwitched_AndTheMessageSaysWhatToDo()
  {
    await _manager.GetOrCreateSourceAsync(AudioSourceType.Radio);
    _player.Report(_player.State with { IsLoggedIn = false });
    var ex = await Assert.ThrowsAsync<SpotifyPlayerException>(() => _console.PlayAsync(Song));
    Assert.Contains("Radio Console", ex.Message);
    Assert.Equal(AudioSourceType.Radio, _manager.ActiveSource!.Type);
  }

  [Fact]
  public async Task APhoneStartingPlayback_SelectsTheSource()
  {
    await _manager.GetOrCreateSourceAsync(AudioSourceType.Radio);
    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Idle });
    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing, Track = Item(Song) });
    await Eventually.True(() => ReferenceEquals(_manager.ActiveSource, _source), "the switch");
    Assert.Empty(_player.Commands);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task PlaybackAlreadyRunningAtConnect_OrTheSettingOff_DoesNotTakeTheConsoleOver(bool settingOff)
  {
    await _manager.GetOrCreateSourceAsync(AudioSourceType.Radio);
    _options.Set(new SpotifyOptions { Enabled = true, AutoSwitchOnPlay = !settingOff });
    _player.Report(settingOff ? _player.State with { Status = SpotifyPlaybackStatus.Idle } : SpotifyPlayerState.Disconnected);
    // As the real client reports a connection: first that it is there, then what it says.
    _player.Report(_player.State with { IsConnected = true });
    _player.Report(_player.State with { IsLoggedIn = true });
    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing, Track = Item(Song) });
    await Task.Delay(150);
    Assert.Equal(AudioSourceType.Radio, _manager.ActiveSource!.Type);
  }

  [Fact]
  public async Task LeavingTheSource_PausesSpotify_EvenIfThePlayerIsStuck()
  {
    await _console.PlayAsync(Song);
    _player.OnCommand = _ => new TaskCompletionSource().Task;
    var started = DateTime.UtcNow;
    await _manager.GetOrCreateSourceAsync(AudioSourceType.Radio);
    Assert.Equal("pause", _player.Commands[^1]);
    Assert.Equal(AudioSourceType.Radio, _manager.ActiveSource!.Type);
    Assert.InRange((DateTime.UtcNow - started).TotalSeconds, 0, 4);
  }

  [Fact]
  public async Task LeavingBeforeTheStartIsReported_StillPauses_AndTheConsoleStaysWhereItIs()
  {
    _player.OnCommand = _ => Task.CompletedTask;
    await _console.PlayAsync("spotify:playlist:p");
    await _manager.GetOrCreateSourceAsync(AudioSourceType.Radio);
    Assert.Equal("pause", _player.Commands[^1]);

    // A start through Spotify's servers can overtake that pause.
    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing, Track = Item(Song) });
    await Eventually.True(() => _player.Commands.Count(c => c == "pause") == 2, "a second pause");
    Assert.Equal(AudioSourceType.Radio, _manager.ActiveSource!.Type);
  }

  [Fact]
  public async Task TurningOff_LeavesTheSource_BeforeTheSettingIsSaved()
  {
    await _console.PlayAsync(Song);
    var pausedFirst = false;
    _configuration.Setup(c => c.SetValueAsync(It.IsAny<string>(), "Spotify:Enabled", false, It.IsAny<CancellationToken>()))
      .Callback(() => pausedFirst = _player.Commands[^1] == "pause").Returns(Task.CompletedTask);

    await _console.TurnOffAsync();

    Assert.True(pausedFirst);
    Assert.Equal(AudioSourceType.Radio, _manager.ActiveSource!.Type);
  }

  [Fact]
  public async Task AfterAStop_APhoneIsHeardAgain()
  {
    await _console.PlayAsync(Song);
    await _source.StopAsync();
    Assert.False(_source.IsCapturing);
    _time.Advance(TimeSpan.FromMinutes(1));

    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing });

    await Eventually.True(() => _source.IsCapturing, "the capture");
  }

  [Fact]
  public async Task PausingDuringAnAnnouncement_IsRemembered()
  {
    await _console.PlayAsync(Song);
    Duck(true);
    Assert.True(_source.IsPausedForAnnouncement);
    await _source.PauseAsync();
    Duck(false);
    Assert.Equal(AudioSourceState.Paused, _source.State);
    Assert.Equal([$"play {Song}", "pause"], _player.Commands);
  }

  [Fact]
  public async Task AnAnnouncementRightAfterAStart_StillPauses()
  {
    _player.OnCommand = _ => Task.CompletedTask;
    await _console.PlayAsync(Song);
    Duck(true);
    Assert.Equal("pause", _player.Commands[^1]);
  }

  [Fact]
  public async Task ASourceWithoutItsDevice_LetsGoOfThePlayer()
  {
    var devices = new Mock<IAudioDeviceManager>();
    var source = new SpotifyAudioSource(NullLogger<SpotifyAudioSource>.Instance, devices.Object, _player, "Spotify Capture");
    await Assert.ThrowsAnyAsync<Exception>(() => source.InitializeAsync());
    Assert.Equal(AudioSourceState.Disposed, source.State);
  }

  [Fact]
  public async Task AnAnnouncement_PausesSpotify_AndPutsItBack()
  {
    await _console.PlayAsync(Song);
    Duck(true);
    Assert.Equal(AudioSourceState.Paused, _source.State);
    Duck(false);
    Assert.Equal(AudioSourceState.Playing, _source.State);
    Assert.Equal([$"play {Song}", "pause", "play"], _player.Commands);
  }

  [Theory]
  [InlineData("panel")]
  [InlineData("play button")]
  [InlineData("phone")]
  public async Task PlaybackStartedDuringAnAnnouncement_WaitsForItsEnd(string startedFrom)
  {
    await _console.PlayAsync(Song);
    await _source.PauseAsync();
    Duck(true);

    await StartAsync(startedFrom);
    Assert.Equal(SpotifyPlaybackStatus.Paused, _player.State.Status);

    Duck(false);
    Assert.Equal(SpotifyPlaybackStatus.Playing, _player.State.Status);
    Assert.Equal(AudioSourceState.Playing, _source.State);
  }

  [Theory]
  [InlineData("panel")]
  [InlineData("play button")]
  [InlineData("phone")]
  public async Task PlaybackStartedAgainWhileHeld_IsHeldAgain_AndAPauseAfterThatIsRemembered(string startedFrom)
  {
    await _console.PlayAsync(Song);
    Duck(true);

    await StartAsync(startedFrom);
    Assert.Equal(SpotifyPlaybackStatus.Paused, _player.State.Status);

    await _source.PauseAsync();
    Duck(false);
    Assert.Equal(SpotifyPlaybackStatus.Paused, _player.State.Status);
  }

  [Fact]
  public async Task AStartReportedLate_IsStillHeld()
  {
    _player.OnCommand = _ => Task.CompletedTask;
    await _console.PlayAsync("spotify:playlist:p");
    Duck(true);

    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing, Track = Item(Song) });

    Assert.Equal(2, _player.Commands.Count(c => c == "pause"));
  }

  [Fact]
  public async Task APhoneStartingAStoppedSource_DuringAnAnnouncement_IsHeldToo()
  {
    await _console.PlayAsync(Song);
    await _source.StopAsync();
    _time.Advance(TimeSpan.FromMinutes(1));
    Duck(true);

    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing });

    await Eventually.True(() => _source.IsPausedForAnnouncement && !_player.State.IsPlaying, "the hold");
    Duck(false);
    Assert.True(_player.State.IsPlaying);
  }

  [Fact]
  public async Task AnAnnouncementEndingWhileTheHoldIsUnderWay_DoesNotLeaveTheMusicPaused()
  {
    await _console.PlayAsync(Song);
    await _source.PauseAsync();
    Duck(true);
    var normal = _player.OnCommand!;
    _player.OnCommand = command =>
    {
      if (command == "pause")
      {
        // Over, and AudioManager told, before the pause is answered: its resume found nothing to resume.
        _ducking.Setup(d => d.IsDucking).Returns(false);
      }

      return normal(command);
    };

    await _source.ResumeAsync();

    Assert.True(_player.State.IsPlaying);
    Assert.False(_source.IsPausedForAnnouncement);
  }

  private async Task StartAsync(string from)
  {
    switch (from)
    {
      case "panel":
        await _console.PlayAsync("spotify:track:other");
        break;
      case "play button":
        await _source.ResumeAsync();
        break;
      default:
        _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Playing });
        break;
    }
  }

  [Fact]
  public async Task AnAnnouncement_DoesNotStartWhatWasPaused()
  {
    await _console.PlayAsync(Song);
    await _source.PauseAsync();
    Duck(true);
    Duck(false);
    Assert.Equal(AudioSourceState.Paused, _source.State);
  }

  [Fact]
  public async Task TheSource_MirrorsThePlayer()
  {
    await _console.PlayAsync(Song);
    Assert.Equal("Title of song", _source.Metadata[StandardMetadataKeys.Title]);
    _player.Report(_player.State with { Status = SpotifyPlaybackStatus.Paused });
    Assert.Equal(AudioSourceState.Paused, _source.State);
    await _source.ResumeAsync();
    Assert.Equal(AudioSourceState.Playing, _source.State);
    _player.Report(SpotifyPlayerState.Disconnected);
    Assert.Equal(AudioSourceState.Stopped, _source.State);
    Assert.Equal("Spotify player isn't running", _source.Metadata[StandardMetadataKeys.Title]);
  }

  [Fact]
  public async Task SelectingTheSource_WithNothingLoaded_WaitsQuietly()
  {
    await _manager.GetOrCreateSourceAsync(AudioSourceType.Spotify);
    Assert.Equal(AudioSourceState.Stopped, _source.State);
    Assert.Empty(_player.Commands);

    // And again from Stopped, which is not a state CHANGE and used to be promoted to Playing.
    await _source.PlayAsync();
    Assert.Equal(AudioSourceState.Stopped, _source.State);
  }

  [Fact]
  public async Task Stations_KeepOnlyUris_AndStopAtTheLimit()
  {
    await _console.SetStationAsync(Song, saved: true);
    _configuration.Verify(c => c.SetValueAsync(
      It.IsAny<string>(), "Spotify:Stations", It.Is<List<string>>(s => s.Single() == Song), It.IsAny<CancellationToken>()));

    _options.Set(new SpotifyOptions { Enabled = true, Stations = Enumerable.Range(0, 12).Select(i => $"spotify:track:{i}").ToList() });
    await Assert.ThrowsAsync<SpotifyPlayerException>(() => _console.SetStationAsync(Song, saved: true));
  }

  [Theory]
  [InlineData("192.168.1.20", "192.168.1.20", true)]
  [InlineData("::ffff:192.168.1.20", "192.168.1.20", true)]
  [InlineData("192.168.1.21", "192.168.1.20", false)]
  [InlineData("192.168.1.20", null, false)]
  public void OnlyTheCastSpeaker_GetsTheStream(string client, string? cast, bool allowed) =>
    Assert.Equal(allowed, SpotifyStreamGuard.IsCastTarget(IPAddress.Parse(client), cast));

  private void Duck(bool ducking)
  {
    _ducking.Setup(d => d.IsDucking).Returns(ducking);
    _ducking.Raise(d => d.DuckingStateChanged += null, _ducking.Object, new DuckingStateChangedEventArgs
    {
      IsDucking = ducking,
      DuckLevel = ducking ? 20 : 100,
      ActiveEventCount = ducking ? 1 : 0,
      Transition = ducking ? DuckingSourceTransition.Started : DuckingSourceTransition.Ended
    });
  }

  private static SpotifyItem Item(string uri) => new() { Uri = uri, Type = "track", Title = $"Title of {uri.Split(':')[2]}", DurationMs = 1000 };

  private static Mock<IPrimaryAudioSource> Radio()
  {
    var radio = new Mock<IPrimaryAudioSource>();
    radio.Setup(r => r.Type).Returns(AudioSourceType.Radio);
    radio.Setup(r => r.Category).Returns(AudioSourceCategory.Primary);
    radio.Setup(r => r.Id).Returns("radio");
    radio.Setup(r => r.Name).Returns("Radio");
    return radio;
  }

  private sealed class SourceWithoutDevice(ISpotifyPlayer player, TimeProvider time, Func<bool> isAnnouncing)
    : SpotifyAudioSource(NullLogger<SpotifyAudioSource>.Instance, Mock.Of<IAudioDeviceManager>(), player, "Spotify Capture", timeProvider: time, isAnnouncing: isAnnouncing)
  {
    public override Task InitializeAsync(CancellationToken cancellationToken = default)
    {
      State = AudioSourceState.Ready;
      return Task.CompletedTask;
    }

    internal override Task StartCaptureAsync(CancellationToken cancellationToken) => Task.CompletedTask;
  }
}
