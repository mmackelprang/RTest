using Radio.Core.Interfaces;
using Radio.Core.Models.Audio;

namespace Radio.Web.Services;

/// <summary>
/// Picks the album a song is on from one Spotify search. A song is usually listed several times: on its album,
/// as a single, and on compilations.
/// </summary>
internal static class SpotifyAlbumMatch
{
  /// <summary>What a search says about a song's album.</summary>
  /// <param name="Clear">The album to play without asking, or null when that is not clear.</param>
  /// <param name="Albums">Every album worth offering, the likeliest first.</param>
  /// <param name="HasTheSong">Whether <paramref name="Albums"/> hold the song itself, or only songs like it.</param>
  internal sealed record Choice(SpotifyItem? Clear, IReadOnlyList<SpotifyItem> Albums, bool HasTheSong);

  /// <summary>
  /// Chooses from <paramref name="found"/>. The album is clear when the console's own name for it
  /// (<paramref name="albumHint"/>) matches one the song is on (a single holding only that song excepted, while a
  /// fuller release has it too), or when the song is on just one album of the best kind found: an album before an EP, an EP before a compilation, and any of them before a single holding only
  /// that song.
  /// </summary>
  /// <param name="title">The song's title, as the console has it.</param>
  /// <param name="artist">The song's artist, as the console has it.</param>
  /// <param name="albumHint">The console's name for the album. May be missing or wrong; it only decides between results.</param>
  /// <param name="found">The search results.</param>
  public static Choice Choose(string title, string artist, string? albumHint, SpotifySearchResults found)
  {
    var own = Albums(found.Tracks.Where(t => SpotifySongMatch.IsSame(title, artist, t)), found.Albums);
    if (own.Count == 0)
    {
      return new Choice(null, Albums(found.Tracks, found.Albums), HasTheSong: false);
    }

    // A single is often named after its song, and so is what the console may have stored as the album. Such a
    // name decides only where no fuller release has the song.
    if (SpotifySongMatch.IsName(albumHint) && own.FirstOrDefault(a => IsSameName(a.Title, albumHint!)) is { } named
      && (Rank(named) < OneSongSingle || Rank(own[0]) == OneSongSingle))
    {
      return new Choice(named, own, HasTheSong: true);
    }

    var best = own.Where(a => Rank(a) == Rank(own[0])).ToList();
    return new Choice(best.Count == 1 ? best[0] : null, own, HasTheSong: true);
  }

  /// <summary>The album <paramref name="track"/> is on, as an item that can be shown and played; null if Spotify did not say.</summary>
  /// <param name="track">A track.</param>
  /// <param name="albums">Albums from the same search, for a track that names its album without the album's URI.</param>
  public static SpotifyItem? AlbumOf(SpotifyItem track, IReadOnlyList<SpotifyItem> albums)
  {
    if (track.Album is not { Length: > 0 } name)
    {
      return null;
    }

    if (track.AlbumUri is { } uri)
    {
      return new SpotifyItem
      {
        Uri = uri,
        Type = "album",
        Title = name,
        Subtitle = track.Subtitle,
        ImageUrl = track.ImageUrl,
        AlbumType = track.AlbumType,
        TrackCount = track.AlbumTrackCount
      };
    }

    return albums.FirstOrDefault(a => a.Type == "album" && IsSameName(a.Title, name));
  }

  /// <summary>Whether <paramref name="album"/> holds one song only, so that playing it is playing that song.</summary>
  public static bool IsOneSong(SpotifyItem album) => album.TrackCount == 1;

  /// <summary>What to say beside an album's name: its kind, when it is not a plain album, and its length.</summary>
  public static string? Describe(SpotifyItem album)
  {
    var kind = album.AlbumType switch
    {
      "single" => IsOneSong(album) ? "Single" : "Single or EP",
      "compilation" => "Compilation",
      _ => null
    };
    var length = album.TrackCount switch
    {
      null => null,
      1 => "1 song",
      var count => $"{count} songs"
    };
    return kind is null ? length : length is null ? kind : $"{kind} · {length}";
  }

  // Each album once, in Spotify's order within its kind. Reissues under one name count as one album.
  private static List<SpotifyItem> Albums(IEnumerable<SpotifyItem> tracks, IReadOnlyList<SpotifyItem> albums) => tracks
    .Select(t => AlbumOf(t, albums))
    .OfType<SpotifyItem>()
    .DistinctBy(a => a.Uri)
    // A name made of signs only ("÷") normalises to nothing, and is then no evidence of a reissue.
    .DistinctBy(a => (SpotifySongMatch.Normalize(a.Title) is { Length: > 0 } name ? name : a.Uri, Rank(a)))
    .OrderBy(Rank)
    .ToList();

  // Lower is likelier to be "the album the song came from". A kind Spotify does not name counts as an album.
  private const int OneSongSingle = 3;

  private static int Rank(SpotifyItem album) => album.AlbumType switch
  {
    "single" when IsOneSong(album) => OneSongSingle,
    "compilation" => 2,
    "single" => 1,
    _ => 0
  };

  private static bool IsSameName(string a, string b) =>
    SpotifySongMatch.Normalize(a) is { Length: > 0 } name && name == SpotifySongMatch.Normalize(b);
}
