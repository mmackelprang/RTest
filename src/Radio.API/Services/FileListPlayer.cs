using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Sources.Primary;

namespace Radio.API.Services;

/// <summary>What <see cref="IFileListPlayer.PlayAsync"/> did.</summary>
/// <param name="Playing">How many files went into the queue; 0 means nothing was changed.</param>
/// <param name="Missing">How many files were left out: not there any more, or not audio.</param>
public sealed record FileListPlayResult(int Playing, int Missing);

/// <summary>Plays a list of files on the file player: a folder or a saved playlist, from one song (UI-40).</summary>
public interface IFileListPlayer
{
  /// <summary>
  /// Replaces the file player's queue with the files that exist and starts playing. When none exist, nothing changes:
  /// not the queue, not the input, not what is playing.
  /// </summary>
  /// <param name="paths">Full paths, in playing order.</param>
  /// <param name="startIndex">
  /// The song to start at, as an index into <paramref name="paths"/>. If that file is missing, the next one that
  /// exists, or the last one when none follows. Ignored with <paramref name="shuffle"/>, where the order is random.
  /// </param>
  /// <param name="shuffle">The console's shuffle setting is set to this.</param>
  /// <param name="ct">Cancels the file check. Once the change has begun it is carried through.</param>
  Task<FileListPlayResult> PlayAsync(IReadOnlyList<string> paths, int startIndex, bool shuffle, CancellationToken ct = default);
}

/// <inheritdoc cref="IFileListPlayer"/>
public sealed class FileListPlayer : IFileListPlayer
{
  private readonly IAudioManager _audioManager;
  private readonly IOptionsMonitor<FilePlayerOptions> _options;
  private readonly ILogger<FileListPlayer> _logger;

  // One list at a time: with two mixed, one's song number would be used in the other's list.
  private readonly SemaphoreSlim _starting = new(1, 1);

  public FileListPlayer(IAudioManager audioManager, IOptionsMonitor<FilePlayerOptions> options, ILogger<FileListPlayer> logger)
  {
    _audioManager = audioManager;
    _options = options;
    _logger = logger;
  }

  /// <inheritdoc/>
  public async Task<FileListPlayResult> PlayAsync(
    IReadOnlyList<string> paths, int startIndex, bool shuffle, CancellationToken ct = default)
  {
    // The same test LoadPlaylistAsync applies, so its queue holds exactly these files and the index below fits it.
    // Off the request thread: each check can be a round trip to the NAS.
    string[] extensions = _options.CurrentValue.SupportedExtensions;
    var (playable, start) = await Task.Run(() =>
    {
      var found = new List<string>(paths.Count);
      int? foundStart = null;
      for (int i = 0; i < paths.Count; i++)
      {
        ct.ThrowIfCancellationRequested();
        if (extensions.Contains(Path.GetExtension(paths[i]), StringComparer.OrdinalIgnoreCase) && File.Exists(paths[i]))
        {
          if (i >= startIndex)
          {
            foundStart ??= found.Count;
          }
          found.Add(paths[i]);
        }
      }
      return (found, foundStart ?? Math.Max(0, found.Count - 1));
    }, ct);

    int missing = paths.Count - playable.Count;
    if (playable.Count == 0)
    {
      _logger.LogWarning("Nothing played: none of the {Count} files can be found; the input and the queue are unchanged", paths.Count);
      return new FileListPlayResult(0, missing);
    }

    await _starting.WaitAsync(ct);
    try
    {
      await StartAsync(playable, shuffle ? 0 : start, shuffle);
    }
    finally
    {
      _starting.Release();
    }

    _logger.LogInformation("Playing {Count} files from number {Start}, shuffle {Shuffle}, {Missing} missing",
      playable.Count, shuffle ? 1 : start + 1, shuffle, missing);
    return new FileListPlayResult(playable.Count, missing);
  }

  private async Task StartAsync(List<string> playable, int start, bool shuffle)
  {
    if (await _audioManager.GetOrCreateSourceAsync(AudioSourceType.FilePlayer, switchToSource: true, CancellationToken.None)
      is not FilePlayerAudioSource filePlayer)
    {
      throw new InvalidOperationException("The file player could not be started");
    }

    // Shuffle first: LoadPlaylistAsync orders the queue by the setting it finds.
    await filePlayer.SetShuffleAsync(shuffle);
    await filePlayer.LoadPlaylistAsync(playable);
    if (start > 0)
    {
      await filePlayer.JumpToFullPlaylistIndexAsync(start);
    }
    else
    {
      await filePlayer.PlayAsync();
    }
  }
}
