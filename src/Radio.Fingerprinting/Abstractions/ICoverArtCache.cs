namespace Radio.Fingerprinting.Abstractions;

/// <summary>
/// Stores a recognised track's cover art locally, so a client is served the host's copy instead of the
/// recognition service's CDN. Implemented by the host application (on the console, by
/// <c>AlbumArtCacheService</c>).
/// </summary>
/// <remarks>
/// Optional. <c>BackgroundIdentificationService</c> resolves it per identification and, when no implementation
/// is registered or the call fails, keeps the external URL the recogniser returned.
/// </remarks>
public interface ICoverArtCache
{
  /// <summary>
  /// Downloads the image at <paramref name="url"/> into the cache.
  /// </summary>
  /// <param name="url">The external cover art URL.</param>
  /// <returns>The path the host serves the cached copy from, or null when the image could not be cached.</returns>
  Task<string?> SaveFromUrlAsync(string url);
}
