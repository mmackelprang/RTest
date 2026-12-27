using System.Net;

namespace Radio.Core.Interfaces.Audio;

/// <summary>
/// Decides whether an HTTP client may be sent the live mix. A refused client gets silence instead, so its
/// connection survives and the sound returns with the next source.
/// </summary>
public interface IStreamGuard
{
  /// <summary>Whether <paramref name="client"/> may hear what is playing now. Called per buffer: must be cheap.</summary>
  bool MayHear(IPAddress? client);
}
