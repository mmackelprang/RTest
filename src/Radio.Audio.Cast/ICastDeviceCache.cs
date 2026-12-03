namespace Radio.Audio.Cast;

/// <summary>
/// The persistent store behind <see cref="GoogleCastOutput"/>'s discovered-device cache.
/// </summary>
/// <remarks>
/// <para>ARCH-3c: <see cref="GoogleCastOutput"/> took the concrete <c>CastDeviceCacheRepository</c>,
/// which reads the <c>CastDeviceCache</c> table through Infrastructure's <c>FingerprintDbContext</c>.
/// That was the Cast outputs' only edge into Infrastructure's data layer, so the output now takes this
/// interface (the three members it calls, unchanged) and the repository, which stays in Infrastructure
/// with the database it reads, implements it.</para>
/// <para>⚠ The registration matters more than it looks. The parameter is optional, and with no
/// <see cref="ICastDeviceCache"/> registered the container passes <see langword="null"/> and the output
/// falls back to the JSON file named by <c>CacheFilePath</c> without a word. <c>AddAudioOutputs</c>
/// registers it as a forward to the <c>CastDeviceCacheRepository</c> singleton;
/// <c>CastDeviceCacheRegistrationTests</c> pins that.</para>
/// </remarks>
public interface ICastDeviceCache
{
  /// <summary>
  /// Gets the cached devices it could read, keyed by device id: empty when the store cannot be read at
  /// all, and the rows read so far when a later row fails.
  /// </summary>
  Task<Dictionary<string, CachedCastDevice>> GetAllAsync(CancellationToken ct = default);

  /// <summary>
  /// Saves or updates every device in <paramref name="cache"/>.
  /// </summary>
  Task SaveAllAsync(Dictionary<string, CachedCastDevice> cache, CancellationToken ct = default);

  /// <summary>
  /// Removes devices last seen before <paramref name="cutoff"/>.
  /// </summary>
  Task RemoveStaleAsync(DateTime cutoff, CancellationToken ct = default);
}
