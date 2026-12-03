using Radio.Fingerprinting.Models;

namespace Radio.Fingerprinting.Abstractions;

/// <summary>
/// Repository for track metadata operations.
/// </summary>
public interface ITrackMetadataRepository
{
  /// <summary>
  /// Gets track metadata by ID.
  /// </summary>
  /// <param name="id">The metadata ID.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The track metadata, or null if not found.</returns>
  Task<TrackMetadata?> GetByIdAsync(string id, CancellationToken ct = default);

  /// <summary>
  /// Gets track metadata by fingerprint ID.
  /// </summary>
  /// <param name="fingerprintId">The fingerprint ID.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The track metadata, or null if not found.</returns>
  Task<TrackMetadata?> GetByFingerprintIdAsync(
    string fingerprintId,
    CancellationToken ct = default);

  /// <summary>
  /// Gets track metadata by MusicBrainz recording ID.
  /// </summary>
  /// <param name="recordingId">The MusicBrainz recording ID.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The track metadata, or null if not found.</returns>
  Task<TrackMetadata?> FindByMusicBrainzIdAsync(
    string recordingId,
    CancellationToken ct = default);

  /// <summary>
  /// Stores or updates track metadata.
  /// </summary>
  /// <param name="metadata">The metadata to store.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The stored metadata.</returns>
  Task<TrackMetadata> StoreAsync(
    TrackMetadata metadata,
    CancellationToken ct = default);

  /// <summary>
  /// Searches for tracks by title, artist, or album.
  /// </summary>
  /// <param name="query">The search query.</param>
  /// <param name="limit">Maximum number of results.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>A list of matching tracks.</returns>
  Task<IReadOnlyList<TrackMetadata>> SearchAsync(
    string query,
    int limit = 20,
    CancellationToken ct = default);

  /// <summary>
  /// The cover art URLs stored for one song, most recently written first, each URL once.
  /// </summary>
  /// <remarks>
  /// A row matches when its <see cref="TrackMetadata.Source"/> is <paramref name="source"/> and its title and
  /// artist both equal <paramref name="title"/> and <paramref name="artist"/> once surrounding spaces are
  /// trimmed, ignoring case in the ASCII range only (a non-ASCII letter in a different case is no match). No
  /// other normalisation: "Song" and "Song - Live" are different songs here. Rows with no URL are skipped.
  /// <para>
  /// A URL that any row of <paramref name="source"/> also carries under a different artist is not returned, even
  /// for this song. A row's art can be one the source was still showing from an earlier song (the store records
  /// where a row's title came from, not its art), and art crossing artists is the sign of that which can be
  /// checked. The cost: art legitimately shared across artists, such as a compilation's cover, is not reused; and
  /// once a song's art has been carried onto another artist's row, the song itself no longer gets it back from here.
  /// </para>
  /// </remarks>
  /// <param name="title">The song's title.</param>
  /// <param name="artist">The song's artist.</param>
  /// <param name="source">Only rows recorded with this source are read.</param>
  /// <param name="limit">The most URLs to return.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>Distinct URLs, ordered by the latest <see cref="TrackMetadata.UpdatedAt"/> among the rows carrying
  /// each; empty when no row matches.</returns>
  Task<IReadOnlyList<string>> FindRecentCoverArtUrlsAsync(
    string title,
    string artist,
    MetadataSource source,
    int limit,
    CancellationToken ct = default);

  /// <summary>
  /// Updates the cover art URL for existing track metadata.
  /// </summary>
  /// <param name="id">The metadata ID.</param>
  /// <param name="coverArtUrl">The new cover art URL.</param>
  /// <param name="ct">Cancellation token.</param>
  Task UpdateCoverArtUrlAsync(string id, string coverArtUrl, CancellationToken ct = default);
}
