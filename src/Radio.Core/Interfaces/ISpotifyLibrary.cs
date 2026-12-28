using Radio.Core.Models.Audio;

namespace Radio.Core.Interfaces;

/// <summary>Lists the console can show from the signed-in account.</summary>
public enum SpotifyList
{
  /// <summary>Recently played tracks, newest first, without repeats.</summary>
  Recent,

  /// <summary>The account's playlists.</summary>
  Playlists,

  /// <summary>Liked songs.</summary>
  LikedSongs,

  /// <summary>Saved albums.</summary>
  Albums,

  /// <summary>Followed artists.</summary>
  Artists,

  /// <summary>Most played tracks of the last few weeks.</summary>
  TopTracks,

  /// <summary>Every recent play, newest first, repeats included, each with when it was played.</summary>
  History
}

/// <summary>Search results by type.</summary>
/// <param name="Best">Spotify's single best match, if it has one.</param>
/// <param name="Tracks">Songs.</param>
/// <param name="Albums">Albums.</param>
/// <param name="Artists">Artists.</param>
/// <param name="Playlists">Playlists.</param>
public sealed record SpotifySearchResults(
  SpotifyItem? Best,
  IReadOnlyList<SpotifyItem> Tracks,
  IReadOnlyList<SpotifyItem> Albums,
  IReadOnlyList<SpotifyItem> Artists,
  IReadOnlyList<SpotifyItem> Playlists);

/// <summary>
/// The owner's Spotify library and search, through Spotify's Web API. Methods throw
/// <see cref="SpotifyLibraryException"/>, whose message is fit to show.
/// </summary>
public interface ISpotifyLibrary
{
  /// <summary>Whether an account is signed in.</summary>
  Task<bool> IsSignedInAsync(CancellationToken cancellationToken = default);

  /// <summary>Starts a sign-in and returns the Spotify page to open.</summary>
  string BeginSignIn();

  /// <summary>Finishes a sign-in with the address Spotify returned to.</summary>
  Task CompleteSignInAsync(Uri returnedTo, CancellationToken cancellationToken = default);

  /// <summary>Forgets the account: tokens and everything fetched with them.</summary>
  Task SignOutAsync(CancellationToken cancellationToken = default);

  /// <summary>Items to a page. Spotify's design guidelines allow at most 20 in one set.</summary>
  const int PageSize = 20;

  /// <summary>One page of a list. <paramref name="limit"/> may be up to 50.</summary>
  Task<SpotifyItemPage> GetListAsync(SpotifyList list, int offset, int limit = PageSize, CancellationToken cancellationToken = default);

  /// <summary>The tracks of a playlist or album, or the albums of an artist.</summary>
  Task<SpotifyItemPage> GetContentsAsync(string uri, int offset, CancellationToken cancellationToken = default);

  /// <summary>Tracks by URI. Ones Spotify no longer has are left out.</summary>
  Task<IReadOnlyList<SpotifyItem>> GetTracksAsync(IReadOnlyList<string> uris, CancellationToken cancellationToken = default);

  /// <summary>Searches everything.</summary>
  Task<SpotifySearchResults> SearchAsync(string query, CancellationToken cancellationToken = default);

  /// <summary>
  /// Plays an album, artist or playlist on the named device, optionally from one of its tracks. Soloist's
  /// own play command cannot start part-way through.
  /// </summary>
  Task PlayContextAsync(string contextUri, string? trackUri, string deviceName, CancellationToken cancellationToken = default);

  /// <summary>Plays tracks in order on the named device, for lists that have no URI of their own, such as liked songs.</summary>
  Task PlayTracksAsync(IReadOnlyList<string> trackUris, string deviceName, CancellationToken cancellationToken = default);
}

/// <summary>A library request failed. The message is fit to show.</summary>
public sealed class SpotifyLibraryException(string message, bool signInNeeded = false, Exception? inner = null)
  : Exception(message, inner)
{
  /// <summary>Whether signing in would fix it.</summary>
  public bool SignInNeeded { get; } = signInNeeded;
}
