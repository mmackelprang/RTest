using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.API.Services;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Sources.Primary;
using Xunit;

namespace Radio.API.Tests.Services;

/// <summary>
/// UI-40: playing a list of files from the phone, over a real <see cref="FilePlayerAudioSource"/> (without a
/// playback service, so nothing reaches a sound device).
/// </summary>
public sealed class FileListPlayerTests : IDisposable
{
  private readonly string _dir = Path.Combine(Path.GetTempPath(), $"file-list-player-{Guid.NewGuid():N}");
  private readonly FilePlayerPreferences _preferences = new();
  private readonly Mock<IAudioManager> _manager = new();
  private readonly FilePlayerAudioSource _source;
  private readonly FileListPlayer _player;

  public FileListPlayerTests()
  {
    Directory.CreateDirectory(_dir);
    var options = Mock.Of<IOptionsMonitor<FilePlayerOptions>>(o => o.CurrentValue == new FilePlayerOptions { RootDirectory = "" });
    _source = new FilePlayerAudioSource(NullLogger<FilePlayerAudioSource>.Instance, options,
      Mock.Of<IOptionsMonitor<FilePlayerPreferences>>(o => o.CurrentValue == _preferences), _dir);
    _manager
      .Setup(m => m.GetOrCreateSourceAsync(AudioSourceType.FilePlayer, true, It.IsAny<CancellationToken>()))
      .ReturnsAsync(_source);
    _player = new FileListPlayer(_manager.Object, options, NullLogger<FileListPlayer>.Instance);
  }

  public void Dispose()
  {
    _source.WhenQueueMetadataIdleAsync().Wait(TimeSpan.FromSeconds(30));
    Directory.Delete(_dir, recursive: true);
  }

  [Fact]
  public async Task AllFilesMissing_DoesNotSwitchInput_OrTouchTheQueue()
  {
    await _source.LoadPlaylistAsync([Song("playing.mp3")]);

    FileListPlayResult result = await _player.PlayAsync([Gone("a.mp3"), Gone("b.mp3")], 0, shuffle: false);

    Assert.Equal(new FileListPlayResult(0, 2), result);
    _manager.VerifyNoOtherCalls();
    Assert.EndsWith("playing.mp3", _source.CurrentFile);
  }

  [Fact]
  public async Task StartingAtTheThirdSong_PlaysIt_AndKeepsTheRest()
  {
    string[] songs = [Song("1.mp3"), Song("2.mp3"), Song("3.mp3"), Song("4.mp3")];

    await _player.PlayAsync(songs, 2, shuffle: false);

    Assert.Equal(songs[2], _source.CurrentFile);
    Assert.Equal(songs, await QueueAsync());
  }

  [Fact]
  public async Task WithAnEarlierSongMissing_TheIndexStillMeansTheSameSong()
  {
    string[] songs = [Gone("1.mp3"), Song("2.mp3"), Song("notes.txt"), Song("3.mp3"), Song("4.mp3")];

    FileListPlayResult result = await _player.PlayAsync(songs, 3, shuffle: false);

    Assert.Equal(songs[3], _source.CurrentFile);
    Assert.Equal(new FileListPlayResult(3, 2), result);
  }

  [Theory]
  [InlineData(1, "3.mp3")]
  [InlineData(3, "3.mp3")]
  public async Task AMissingStartSong_MeansTheNextOneThatExists_OrTheLast(int start, string expected)
  {
    await _player.PlayAsync([Song("1.mp3"), Gone("2.mp3"), Song("3.mp3"), Gone("4.mp3")], start, shuffle: false);

    Assert.EndsWith(expected, _source.CurrentFile);
  }

  /// <summary>Two phones at once: were their steps mixed, one's song number would be used in the other's list.</summary>
  [Fact]
  public async Task ASecondRequest_WaitsForTheFirst()
  {
    string[] first = [Song("1.mp3"), Song("2.mp3"), Song("3.mp3")];
    string[] second = [Song("4.mp3")];
    var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource<IAudioSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
    _manager
      .SetupSequence(m => m.GetOrCreateSourceAsync(AudioSourceType.FilePlayer, true, It.IsAny<CancellationToken>()))
      .Returns(() => { reached.SetResult(); return release.Task; })
      .ReturnsAsync(_source);

    Task<FileListPlayResult> one = _player.PlayAsync(first, 2, shuffle: false);
    await reached.Task;
    Task<FileListPlayResult> two = _player.PlayAsync(second, 0, shuffle: false);

    // Slowness can only hide the fault here, not cause a failure.
    Assert.NotSame(two, await Task.WhenAny(two, Task.Delay(500)));

    release.SetResult(_source);
    await Task.WhenAll(one, two);
    Assert.Equal(second, await QueueAsync());
  }

  [Fact]
  public async Task Play_TurnsShuffleOff_AndShuffle_TurnsItOn()
  {
    string[] songs = [Song("1.mp3"), Song("2.mp3")];

    await _player.PlayAsync(songs, 0, shuffle: true);
    Assert.True(_source.IsShuffleEnabled);

    await _player.PlayAsync(songs, 0, shuffle: false);
    Assert.False(_source.IsShuffleEnabled);
    Assert.Equal(songs, await QueueAsync());
  }

  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  public async Task ItEndsPlaying(int start)
  {
    await _player.PlayAsync([Song("1.mp3"), Song("2.mp3")], start, shuffle: false);

    Assert.Equal(AudioSourceState.Playing, _source.State);
  }

  private async Task<IEnumerable<string>> QueueAsync() =>
    (await _source.GetFullPlaylistAsync()).Select(q => q.Id);

  private string Gone(string name) => Path.Combine(_dir, name);

  private string Song(string name)
  {
    File.WriteAllText(Gone(name), "test");
    return Gone(name);
  }
}
