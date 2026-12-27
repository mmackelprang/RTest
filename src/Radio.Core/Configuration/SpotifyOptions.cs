namespace Radio.Core.Configuration;

/// <summary>
/// The Spotify source. Off by default: with <see cref="Enabled"/> false nothing connects, nothing is
/// listed, and the console behaves as it did before the source existed. Set-up: docs/SPOTIFY.md.
/// </summary>
public class SpotifyOptions
{
  /// <summary>The configuration section name.</summary>
  public const string SectionName = "Spotify";

  /// <summary>
  /// The device Soloist plays into, as its description reads in deploy/provision/spotify/60-spotify-sink.conf.
  /// Never offered as an output.
  /// </summary>
  public const string PlayerSinkName = "Spotify (to Radio Console)";

  /// <summary>Whether the Spotify source is offered at all.</summary>
  public bool Enabled { get; set; }

  /// <summary>
  /// Whether Spotify takes the Generic USB input's place in the source list while it is enabled. The USB
  /// source itself is untouched, and is listed again when this or <see cref="Enabled"/> is turned off.
  /// </summary>
  public bool ReplacesUsbInput { get; set; } = true;

  /// <summary>
  /// Whether playback started from a phone (choosing the console in Spotify's device list) selects the
  /// Spotify source. Without it the music would play into a device nothing is listening to.
  /// </summary>
  public bool AutoSwitchOnPlay { get; set; } = true;

  /// <summary>
  /// Soloist's local control socket. It has no authentication, so only a loopback address is accepted.
  /// </summary>
  public string PlayerUrl { get; set; } = "ws://127.0.0.1:9090";

  /// <summary>Part of the name of the PipeWire capture device that carries Soloist's sound.</summary>
  public string CaptureDevice { get; set; } = "Spotify Capture";

  /// <summary>
  /// The Client ID of the owner's own Spotify app. Not a secret (sign-in uses PKCE). Empty means search
  /// and library are off; playback chosen from a phone still works.
  /// </summary>
  public string ClientId { get; set; } = "";

  /// <summary>
  /// Where Spotify returns after sign-in. Must match the dashboard exactly; Spotify rejects
  /// <c>localhost</c> and accepts plain http only for a loopback IP address.
  /// </summary>
  public string RedirectUri { get; set; } = "http://127.0.0.1:5000/api/spotify/auth/callback";

  /// <summary>
  /// Track URIs saved as stations. Only the URI is stored: names and pictures are fetched when shown,
  /// because Spotify's terms do not allow keeping them.
  /// </summary>
  public List<string> Stations { get; set; } = new();
}
