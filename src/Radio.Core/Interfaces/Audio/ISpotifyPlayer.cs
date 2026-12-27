using Radio.Core.Models.Audio;

namespace Radio.Core.Interfaces.Audio;

/// <summary>
/// The Spotify player on this machine. Commands complete when the player accepts them; what actually
/// happened arrives through <see cref="StateChanged"/>. They throw <see cref="SpotifyPlayerException"/>
/// when the player is unreachable or refuses.
/// </summary>
public interface ISpotifyPlayer
{
  /// <summary>The latest known state.</summary>
  SpotifyPlayerState State { get; }

  /// <summary>Raised after every change, on a background thread.</summary>
  event EventHandler<SpotifyPlayerState>? StateChanged;

  /// <summary>Plays a URI, or resumes when <paramref name="uri"/> is null.</summary>
  Task PlayAsync(string? uri = null, CancellationToken cancellationToken = default);

  /// <summary>Pauses.</summary>
  Task PauseAsync(CancellationToken cancellationToken = default);

  /// <summary>Skips forward.</summary>
  Task NextAsync(CancellationToken cancellationToken = default);

  /// <summary>Skips back, or restarts the track.</summary>
  Task PreviousAsync(CancellationToken cancellationToken = default);

  /// <summary>Seeks within the track.</summary>
  Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default);

  /// <summary>Turns shuffle on or off.</summary>
  Task SetShuffleAsync(bool enabled, CancellationToken cancellationToken = default);

  /// <summary>Sets repeat: off, context or track.</summary>
  Task SetRepeatAsync(string mode, CancellationToken cancellationToken = default);

  /// <summary>Adds a track to the queue.</summary>
  Task AddToQueueAsync(string trackUri, CancellationToken cancellationToken = default);
}

/// <summary>The player could not be reached or refused a command. The message is fit to show.</summary>
public sealed class SpotifyPlayerException(string message, Exception? inner = null) : Exception(message, inner);
