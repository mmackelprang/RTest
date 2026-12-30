namespace Radio.Core.Models.Audio;

/// <summary>
/// A track, album, artist or playlist, as the console shows it. Held in memory only: Spotify's terms do
/// not allow keeping its metadata.
/// </summary>
public sealed record SpotifyItem
{
  /// <summary>The Spotify URI, e.g. <c>spotify:track:…</c>.</summary>
  public required string Uri { get; init; }

  /// <summary>track, album, artist, playlist or episode.</summary>
  public required string Type { get; init; }

  /// <summary>The name, unmodified.</summary>
  public required string Title { get; init; }

  /// <summary>Artists for a track or album, the owner for a playlist.</summary>
  public string? Subtitle { get; init; }

  /// <summary>The album, for a track.</summary>
  public string? Album { get; init; }

  /// <summary>That album's URI, for a track, when Spotify gives one.</summary>
  public string? AlbumUri { get; init; }

  /// <summary>album, single or compilation: for an album, or for a track its album, when Spotify says.</summary>
  public string? AlbumType { get; init; }

  /// <summary>Number of tracks on a track's album, when Spotify says.</summary>
  public int? AlbumTrackCount { get; init; }

  /// <summary>Cover art on Spotify's own servers.</summary>
  public string? ImageUrl { get; init; }

  /// <summary>Length in milliseconds, for a track.</summary>
  public long? DurationMs { get; init; }

  /// <summary>Whether Spotify labels it explicit.</summary>
  public bool IsExplicit { get; init; }

  /// <summary>Number of tracks, for a playlist or album.</summary>
  public int? TrackCount { get; init; }

  /// <summary>When it was played, in <see cref="Interfaces.SpotifyList.History"/> only.</summary>
  public DateTimeOffset? PlayedAt { get; init; }

  /// <summary>The id part of <see cref="Uri"/>.</summary>
  public string Id => Uri[(Uri.LastIndexOf(':') + 1)..];

  /// <summary>The page for this item on Spotify, which its guidelines require shown metadata to link to.</summary>
  public string SpotifyUrl => $"https://open.spotify.com/{Type}/{Id}";
}

/// <summary>One page of a list.</summary>
/// <param name="Items">The items.</param>
/// <param name="Total">How many exist in all, when Spotify says.</param>
/// <param name="NextOffset">The offset of the next page, or null at the end.</param>
public sealed record SpotifyItemPage(IReadOnlyList<SpotifyItem> Items, int? Total, int? NextOffset);

/// <summary>An upcoming entry.</summary>
/// <param name="Item">The track.</param>
/// <param name="Source">context (the playlist or album), queue (added by hand) or autoplay (similar music).</param>
public sealed record SpotifyQueueEntry(SpotifyItem Item, string Source);

/// <summary>Playback status as Soloist reports it.</summary>
public enum SpotifyPlaybackStatus
{
  /// <summary>Nothing loaded.</summary>
  Idle,

  /// <summary>Playing.</summary>
  Playing,

  /// <summary>Paused.</summary>
  Paused,

  /// <summary>Loading.</summary>
  Buffering
}

/// <summary>An immutable picture of the player.</summary>
public sealed record SpotifyPlayerState
{
  /// <summary>The state before anything is known.</summary>
  public static readonly SpotifyPlayerState Disconnected = new();

  /// <summary>Whether the console is connected to Soloist.</summary>
  public bool IsConnected { get; init; }

  /// <summary>Whether Soloist has a Spotify session (someone has picked it in the Spotify app).</summary>
  public bool IsLoggedIn { get; init; }

  /// <summary>Whether Soloist is the account's active device.</summary>
  public bool IsActiveDevice { get; init; }

  /// <summary>The name Soloist shows in Spotify's device list.</summary>
  public string? DeviceName { get; init; }

  /// <summary>Playback status.</summary>
  public SpotifyPlaybackStatus Status { get; init; }

  /// <summary>The current track.</summary>
  public SpotifyItem? Track { get; init; }

  /// <summary>The playlist, album or artist being played, if any.</summary>
  public SpotifyItem? Context { get; init; }

  /// <summary>Position at <see cref="PositionAt"/>.</summary>
  public TimeSpan PositionAnchor { get; init; }

  /// <summary>When <see cref="PositionAnchor"/> was true.</summary>
  public DateTimeOffset PositionAt { get; init; }

  /// <summary>How fast the position advances; 0 when paused.</summary>
  public double Speed { get; init; }

  /// <summary>Whether shuffle is on.</summary>
  public bool Shuffle { get; init; }

  /// <summary>off, context or track.</summary>
  public string Repeat { get; init; } = "off";

  /// <summary>What plays next.</summary>
  public IReadOnlyList<SpotifyQueueEntry> Upcoming { get; init; } = [];

  /// <summary>Whether sound is, or is about to be, coming out.</summary>
  public bool IsPlaying => Status is SpotifyPlaybackStatus.Playing or SpotifyPlaybackStatus.Buffering;

  /// <summary>The position at <paramref name="now"/>, kept inside the track.</summary>
  public TimeSpan PositionNow(DateTimeOffset now)
  {
    var position = PositionAnchor;
    if (Status == SpotifyPlaybackStatus.Playing && Speed > 0 && now > PositionAt)
    {
      position += (now - PositionAt) * Speed;
    }

    if (Track?.DurationMs is { } durationMs && position.TotalMilliseconds > durationMs)
    {
      position = TimeSpan.FromMilliseconds(durationMs);
    }

    return position < TimeSpan.Zero ? TimeSpan.Zero : position;
  }
}
