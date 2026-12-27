using System.Net;
using Radio.Audio.Cast;
using Radio.Core.Interfaces.Audio;

namespace Radio.Infrastructure.Spotify;

/// <summary>
/// While Spotify is the source, only the speaker the console is casting to gets the live stream. The
/// stream URLs are open to the whole network, and Spotify's terms allow neither recording its audio nor
/// passing it on to several listeners. Every other source streams as before.
/// </summary>
public sealed class SpotifyStreamGuard(Func<IAudioSource?> activeSource, GoogleCastOutput cast) : IStreamGuard
{
  /// <inheritdoc/>
  public bool MayHear(IPAddress? client) =>
    activeSource()?.Type != AudioSourceType.Spotify || IsCastTarget(client, cast.ConnectedDevice?.IpAddress);

  internal static bool IsCastTarget(IPAddress? client, string? castAddress) =>
    client is not null
    && IPAddress.TryParse(castAddress, out var target)
    && client.MapToIPv6().Equals(target.MapToIPv6());
}
