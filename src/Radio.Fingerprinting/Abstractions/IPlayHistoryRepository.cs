using Radio.Fingerprinting.Models;

namespace Radio.Fingerprinting.Abstractions;

/// <summary>
/// Repository for play history operations.
/// </summary>
public interface IPlayHistoryRepository
{
  /// <summary>
  /// Records a play history entry.
  /// </summary>
  /// <param name="entry">The history entry to record.</param>
  /// <param name="ct">Cancellation token.</param>
  Task RecordPlayAsync(PlayHistoryEntry entry, CancellationToken ct = default);

  /// <summary>
  /// Gets the most recent play history entries.
  /// </summary>
  /// <param name="count">The number of entries to retrieve.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>A list of recent play history entries.</returns>
  Task<IReadOnlyList<PlayHistoryEntry>> GetRecentAsync(
    int count = 20,
    CancellationToken ct = default);

  /// <summary>
  /// Gets play history entries within a date range, most recent first, with paging.
  /// The result is always bounded by <paramref name="limit"/> (a sensible default is
  /// applied when null) so a wide range cannot materialize the entire table into memory.
  /// </summary>
  /// <param name="start">The start date/time.</param>
  /// <param name="end">The end date/time.</param>
  /// <param name="limit">Maximum number of entries to return. When null, the repository
  /// applies a bounded default rather than returning the whole range.</param>
  /// <param name="offset">Number of entries to skip for pagination. When null, 0.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>A bounded, paged list of play history entries within the range.</returns>
  Task<IReadOnlyList<PlayHistoryEntry>> GetByDateRangeAsync(
    DateTime start,
    DateTime end,
    int? limit = null,
    int? offset = null,
    CancellationToken ct = default);

  /// <summary>
  /// Counts the play history entries within a date range without materializing the rows.
  /// Used alongside <see cref="GetByDateRangeAsync"/> to report an accurate total for
  /// paginated views.
  /// </summary>
  /// <param name="start">The start date/time.</param>
  /// <param name="end">The end date/time.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The total number of entries in the range.</returns>
  Task<int> GetCountByDateRangeAsync(
    DateTime start,
    DateTime end,
    CancellationToken ct = default);

  /// <summary>
  /// Deletes play history entries whose PlayedAt is older than the given cutoff.
  /// Used by the scheduled retention prune to keep the table bounded.
  /// </summary>
  /// <param name="cutoff">Entries with PlayedAt strictly before this are deleted.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The number of entries deleted.</returns>
  Task<int> PruneOlderThanAsync(DateTime cutoff, CancellationToken ct = default);

  /// <summary>
  /// Gets play history entries for a specific source type.
  /// </summary>
  /// <param name="source">The source type to filter by.</param>
  /// <param name="count">The number of entries to retrieve.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>A list of play history entries for the specified source.</returns>
  Task<IReadOnlyList<PlayHistoryEntry>> GetBySourceAsync(
    PlaySource source,
    int count = 20,
    CancellationToken ct = default);

  /// <summary>
  /// Checks if a track with the same title and artist was recently played.
  /// Used to prevent duplicate entries in quick succession.
  /// </summary>
  /// <param name="title">The track title.</param>
  /// <param name="artist">The artist name.</param>
  /// <param name="withinMinutes">Time window in minutes to check for duplicates.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>True if a matching entry exists within the time window.</returns>
  Task<bool> ExistsRecentlyPlayedAsync(
    string title,
    string artist,
    int withinMinutes = 5,
    CancellationToken ct = default);

  /// <summary>
  /// Gets play statistics for the history.
  /// </summary>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>Play statistics.</returns>
  Task<PlayStatistics> GetStatisticsAsync(CancellationToken ct = default);

  /// <summary>
  /// Gets a specific play history entry by ID.
  /// </summary>
  /// <param name="id">The history entry ID.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The history entry, or null if not found.</returns>
  Task<PlayHistoryEntry?> GetByIdAsync(string id, CancellationToken ct = default);

  /// <summary>
  /// Deletes a play history entry.
  /// </summary>
  /// <param name="id">The history entry ID to delete.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>True if deleted, false if not found.</returns>
  Task<bool> DeleteAsync(string id, CancellationToken ct = default);

  /// <summary>
  /// Updates an existing play history entry with new metadata.
  /// Used when fingerprinting identifies a track after playback started.
  /// </summary>
  /// <param name="entry">The updated history entry.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>True if updated, false if not found.</returns>
  Task<bool> UpdateAsync(PlayHistoryEntry entry, CancellationToken ct = default);

  /// <summary>
  /// Gets the most recent unidentified play history entry for a source.
  /// Used to find entries that can be updated with fingerprinting results.
  /// </summary>
  /// <param name="source">The audio source type.</param>
  /// <param name="withinMinutes">Time window to look back.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The most recent unidentified entry, or null if not found.</returns>
  Task<PlayHistoryEntry?> GetRecentUnidentifiedAsync(
    PlaySource source,
    int withinMinutes = 5,
    CancellationToken ct = default);

  /// <summary>
  /// Finalizes a play history entry by setting its end timestamp.
  /// Calculates DurationSeconds from PlayedAt to endedAt.
  /// Used by song change detection to close out a previous entry.
  /// </summary>
  /// <param name="id">The history entry ID to finalize.</param>
  /// <param name="endedAt">When the song stopped playing.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>True if finalized, false if not found.</returns>
  Task<bool> FinalizeEntryAsync(string id, DateTime endedAt, CancellationToken ct = default);

  /// <summary>
  /// Closes orphaned entries (EndedAt IS NULL) older than the threshold.
  /// Used on startup to clean up after unclean shutdown.
  /// </summary>
  /// <param name="olderThan">Only close entries whose PlayedAt is older than now minus this span.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>The number of orphaned entries that were closed.</returns>
  Task<int> CloseOrphanedEntriesAsync(TimeSpan olderThan, CancellationToken ct = default);

  /// <summary>
  /// Searches play history entries by title, artist, or album.
  /// </summary>
  /// <param name="searchTerm">The search term to match against title, artist, or album.</param>
  /// <param name="limit">Maximum number of results to return.</param>
  /// <param name="offset">Number of results to skip for pagination.</param>
  /// <param name="ct">Cancellation token.</param>
  /// <returns>Paginated search results with total count.</returns>
  Task<(IReadOnlyList<PlayHistoryEntry> Items, int TotalCount)> SearchAsync(
    string searchTerm,
    int? limit = null,
    int? offset = null,
    CancellationToken ct = default);
}
