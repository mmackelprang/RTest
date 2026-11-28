using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.API.Controllers;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.Audio.Sources.Primary;
using Xunit;

namespace Radio.API.Tests.Controllers;

/// <summary>
/// AUD-110: a queue tap while another source is active must not start a hidden File Player behind it.
/// </summary>
/// <remarks>
/// Reproduces the box sequence of 2026-11-25: File Player was switched away from (stopped, out of the
/// mixer), Vinyl became the active source, then a tap on the queue panel posted <c>jump/{index}</c>.
/// <c>QueueController</c> resolved the cached File Player (Vinyl has no queue) and jumped on it, which
/// started it playing next to Vinyl; a later Vinyl → Radio switch stopped only Vinyl.
/// <para>
/// The <see cref="AudioManager"/> and <see cref="FilePlayerAudioSource"/> here are the real ones, so the
/// assertions are about the real switch and the real jump. The engine and mixer are mocks; the mixer keeps
/// a list, which is all <c>RemoveSource</c> changes in production too — what silences Vinyl is its
/// <c>StopAsync</c>, so that is the assertion that matters. No playback service is wired, so the File
/// Player's jump takes its device-free path and nothing here depends on timing.
/// </para>
/// </remarks>
public sealed class QueueControllerJumpActivationTests : IAsyncDisposable
{
  private readonly string _dir = Path.Combine(Path.GetTempPath(), $"QueueJumpActivation_{Guid.NewGuid():N}");
  private readonly List<IAudioSource> _mixerSources = new();
  private readonly Mock<IAudioEngine> _engine = new();
  private readonly Mock<IAudioSourceFactory> _factory = new();
  private readonly Mock<IAudioSource> _vinyl = new();
  private readonly Mock<IPrimaryAudioSource> _vinylPrimary;
  private readonly AudioManager _manager;
  private FilePlayerAudioSource? _filePlayer;

  public QueueControllerJumpActivationTests()
  {
    Directory.CreateDirectory(_dir);

    var mixer = new Mock<IMasterMixer>();
    mixer.Setup(m => m.GetActiveSources()).Returns(() => _mixerSources.ToArray());
    mixer.Setup(m => m.AddSource(It.IsAny<IAudioSource>())).Callback<IAudioSource>(s => _mixerSources.Add(s));
    mixer.Setup(m => m.RemoveSource(It.IsAny<IAudioSource>())).Callback<IAudioSource>(s => _mixerSources.Remove(s));
    _engine.Setup(e => e.GetMasterMixer()).Returns(mixer.Object);
    _engine.Setup(e => e.IsReady).Returns(true);

    // Vinyl reports its own state, and StopAsync really moves it to Stopped, so "stopped" is an outcome.
    var vinylState = AudioSourceState.Playing;
    _vinyl.Setup(s => s.Category).Returns(AudioSourceCategory.Primary);
    _vinyl.Setup(s => s.Type).Returns(AudioSourceType.Vinyl);
    _vinyl.Setup(s => s.Name).Returns("Vinyl");
    _vinyl.Setup(s => s.Id).Returns("vinyl");
    _vinyl.Setup(s => s.State).Returns(() => vinylState);
    _vinylPrimary = _vinyl.As<IPrimaryAudioSource>();
    _vinylPrimary.Setup(s => s.StopAsync(It.IsAny<CancellationToken>()))
      .Callback(() => vinylState = AudioSourceState.Stopped)
      .Returns(Task.CompletedTask);
    _vinylPrimary.Setup(s => s.PlayAsync(It.IsAny<CancellationToken>()))
      .Callback(() => vinylState = AudioSourceState.Playing)
      .Returns(Task.CompletedTask);

    _manager = new AudioManager(NullLogger<AudioManager>.Instance, _engine.Object, _factory.Object);
  }

  public async ValueTask DisposeAsync()
  {
    await _manager.DisposeAsync();
    if (_filePlayer != null)
    {
      await _filePlayer.WhenQueueMetadataIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
      await _filePlayer.DisposeAsync();
    }

    if (Directory.Exists(_dir))
    {
      Directory.Delete(_dir, recursive: true);
    }
  }

  /// <summary>
  /// Brings the manager to the state the box was in at 21:16:53: File Player cached, stopped and out of
  /// the mixer; Vinyl active and playing.
  /// </summary>
  private async Task<FilePlayerAudioSource> ArrangeVinylActiveWithCachedFilePlayerAsync()
  {
    File.WriteAllText(Path.Combine(_dir, "01-a.mp3"), "x");
    File.WriteAllText(Path.Combine(_dir, "02-b.mp3"), "x");
    File.WriteAllText(Path.Combine(_dir, "03-c.mp3"), "x");

    var options = new Mock<IOptionsMonitor<FilePlayerOptions>>();
    options.Setup(o => o.CurrentValue).Returns(new FilePlayerOptions
    {
      RootDirectory = "",
      SupportedExtensions = [".mp3"]
    });
    var preferences = new Mock<IOptionsMonitor<FilePlayerPreferences>>();
    preferences.Setup(o => o.CurrentValue).Returns(new FilePlayerPreferences());

    _filePlayer = new FilePlayerAudioSource(
      NullLogger<FilePlayerAudioSource>.Instance,
      options.Object,
      preferences.Object,
      _dir,
      getActiveSource: () => _manager.ActiveSource);
    _factory.Setup(f => f.CreateSource(AudioSourceType.FilePlayer)).Returns(_filePlayer);

    // File Player first, as on the box, then Vinyl — whose switch stops File Player and removes it.
    await _manager.GetOrCreateSourceAsync(AudioSourceType.FilePlayer, switchToSource: true);
    await _filePlayer.LoadDirectoryAsync("");
    await _manager.SwitchSourceAsync(_vinyl.Object);

    Assert.Same(_vinyl.Object, _manager.ActiveSource);
    Assert.Same(_filePlayer, _manager.GetCachedSource(AudioSourceType.FilePlayer));
    Assert.NotEqual(AudioSourceState.Playing, _filePlayer.State);
    Assert.DoesNotContain(_filePlayer, _mixerSources);
    Assert.Equal(AudioSourceState.Playing, _vinyl.Object.State);
    return _filePlayer;
  }

  private QueueController CreateController() =>
    new(NullLogger<QueueController>.Instance, _engine.Object, _manager);

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task Jump_WhileVinylIsActive_SwitchesToFilePlayer_AndStopsVinyl(bool fullPlaylist)
  {
    var filePlayer = await ArrangeVinylActiveWithCachedFilePlayerAsync();
    var controller = CreateController();

    var result = fullPlaylist
      ? await controller.JumpToFullPlaylistIndex(1)
      : await controller.JumpToIndex(1);

    Assert.IsType<OkObjectResult>(result.Result);
    Assert.Equal(AudioSourceState.Playing, filePlayer.State);
    Assert.Contains("02-b.mp3", filePlayer.CurrentFile);

    // The whole point: File Player playing is only acceptable as the active source, with Vinyl stopped
    // and out of the mixer. Before AUD-110 this read Vinyl active, Vinyl playing, File Player playing.
    Assert.Same(filePlayer, _manager.ActiveSource);
    Assert.Equal(AudioSourceState.Stopped, _vinyl.Object.State);
    Assert.DoesNotContain(_vinyl.Object, _mixerSources);
    _vinylPrimary.Verify(s => s.StopAsync(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Fact]
  public async Task Jump_WhenFilePlayerIsAlreadyActive_DoesNotSwitchAgain()
  {
    var filePlayer = await ArrangeVinylActiveWithCachedFilePlayerAsync();
    await _manager.SwitchSourceAsync(filePlayer);
    var manager = CountingManager(out var switches);
    var controller = new QueueController(NullLogger<QueueController>.Instance, _engine.Object, manager);

    var result = await controller.JumpToIndex(1);

    Assert.IsType<OkObjectResult>(result.Result);
    Assert.Same(filePlayer, _manager.ActiveSource);
    Assert.Equal(AudioSourceState.Playing, filePlayer.State);
    Assert.Empty(switches);
  }

  /// <summary>
  /// Review MEDIUM 1: a target that cannot play is refused BEFORE the switch, so a stale tap does not stop
  /// the owner's source and leave silence.
  /// </summary>
  [Theory]
  [InlineData(false, 3)]
  [InlineData(true, 3)]
  [InlineData(false, -1)]
  [InlineData(true, -1)]
  public async Task Jump_ToAnIndexThatDoesNotExist_WhileVinylIsActive_IsRefused_AndVinylKeepsPlaying(
    bool fullPlaylist, int index)
  {
    var filePlayer = await ArrangeVinylActiveWithCachedFilePlayerAsync();
    var manager = CountingManager(out var switches);
    var controller = new QueueController(NullLogger<QueueController>.Instance, _engine.Object, manager);

    var result = fullPlaylist
      ? await controller.JumpToFullPlaylistIndex(index)
      : await controller.JumpToIndex(index);

    Assert.IsType<BadRequestObjectResult>(result.Result);
    Assert.Empty(switches);
    Assert.Same(_vinyl.Object, _manager.ActiveSource);
    Assert.Equal(AudioSourceState.Playing, _vinyl.Object.State);
    Assert.NotEqual(AudioSourceState.Playing, filePlayer.State);
  }

  /// <summary>
  /// An <see cref="IAudioManager"/> that forwards to the real one and records every
  /// <see cref="IAudioSourceManager.SwitchSourceAsync"/> — the only way to see a switch to the source that
  /// is already active, which changes nothing else observable.
  /// </summary>
  private IAudioManager CountingManager(out List<IAudioSource> switches)
  {
    var recorded = new List<IAudioSource>();
    switches = recorded;
    var mock = new Mock<IAudioManager>();
    mock.Setup(m => m.ActiveSource).Returns(() => _manager.ActiveSource);
    mock.Setup(m => m.GetCachedSource(It.IsAny<AudioSourceType>()))
      .Returns<AudioSourceType>(t => _manager.GetCachedSource(t));
    mock.Setup(m => m.SwitchSourceAsync(It.IsAny<IAudioSource>(), It.IsAny<CancellationToken>()))
      .Returns<IAudioSource, CancellationToken>((s, ct) =>
      {
        recorded.Add(s);
        return _manager.SwitchSourceAsync(s, ct);
      });
    return mock.Object;
  }

  [Fact]
  public async Task QueueEdits_WhileVinylIsActive_StillUseTheCachedFilePlayer_WithoutSwitching()
  {
    var filePlayer = await ArrangeVinylActiveWithCachedFilePlayerAsync();
    var controller = CreateController();

    var full = await controller.GetFullPlaylist();
    var moved = await controller.MoveQueueItem(new Radio.API.Models.MoveQueueItemRequest { FromIndex = 1, ToIndex = 2 });
    var removed = await controller.RemoveFromQueue(2);

    Assert.Equal(3, Assert.IsType<List<Radio.API.Models.QueueItemDto>>(Assert.IsType<OkObjectResult>(full.Result).Value).Count);
    Assert.IsType<OkObjectResult>(moved.Result);
    Assert.IsType<OkObjectResult>(removed.Result);

    // The playlist-persistence fallback is deliberate: edits reach the cached File Player and leave Vinyl alone.
    Assert.Same(_vinyl.Object, _manager.ActiveSource);
    Assert.Equal(AudioSourceState.Playing, _vinyl.Object.State);
    Assert.NotEqual(AudioSourceState.Playing, filePlayer.State);
    _vinylPrimary.Verify(s => s.StopAsync(It.IsAny<CancellationToken>()), Times.Never);
  }
}
