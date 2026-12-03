namespace Radio.Fingerprinting.Abstractions;

/// <summary>
/// Stores a recognised track's cover art locally, so a client is served the host's copy instead of the
/// recognition service's CDN. Implemented by the host application (on the console, by
/// <c>AlbumArtCacheService</c>).
/// </summary>
/// <remarks>
/// Optional. <c>BackgroundIdentificationService</c> resolves it per identification and, when no implementation
/// is registered or the call fails, keeps the external URL the recogniser returned. Without it, a match that
/// carries no art also gets none: art stored for the same song earlier is reused only through
/// <see cref="TryReuse"/> (AUD-115).
/// </remarks>
public interface ICoverArtCache
{
  /// <summary>
  /// Downloads the image at <paramref name="url"/> into the cache.
  /// </summary>
  /// <param name="url">The external cover art URL.</param>
  /// <returns>The path the host serves the cached copy from, or null when the image could not be cached.</returns>
  Task<string?> SaveFromUrlAsync(string url);

  /// <summary>
  /// Whether <paramref name="servedPath"/> names a copy this cache holds right now, so it can be published
  /// again without a download. When it does, the copy's retention is refreshed as a repeated save refreshes it.
  /// </summary>
  /// <param name="servedPath">
  /// A path <see cref="SaveFromUrlAsync"/> returned earlier. Anything else — an external URL, another
  /// host path — is not a copy this cache holds, and returns false.
  /// </param>
  /// <returns>True when the copy exists at the moment of the call. It is not reserved: an expiry sweep running
  /// concurrently can still remove it.</returns>
  bool TryReuse(string servedPath);
}
