using Radio.Core.Interfaces;

namespace Radio.API.Models;

/// <summary>What is set up for Spotify.</summary>
public sealed record SpotifyStatusDto
{
  /// <summary>Whether the source is on.</summary>
  public bool Enabled { get; init; }

  /// <summary>Whether it takes the USB input's place in the source list.</summary>
  public bool ReplacesUsbInput { get; init; }

  /// <summary>Whether playback started from a phone selects the source.</summary>
  public bool AutoSwitchOnPlay { get; init; }

  /// <summary>Whether the player program is running.</summary>
  public bool PlayerConnected { get; init; }

  /// <summary>Whether someone has chosen the console in a Spotify app.</summary>
  public bool PlayerLoggedIn { get; init; }

  /// <summary>The console's name in Spotify's device list.</summary>
  public string? DeviceName { get; init; }

  /// <summary>The Client ID in use. Public by design.</summary>
  public string ClientId { get; init; } = "";

  /// <summary>The redirect address the Spotify app must list.</summary>
  public string RedirectUri { get; init; } = "";

  /// <summary>Whether an account is signed in for search and library.</summary>
  public bool SignedIn { get; init; }
}

/// <summary>Settings to change; null leaves one alone.</summary>
public sealed record SpotifySettingsRequest(
  bool? Enabled = null, string? ClientId = null, bool? ReplacesUsbInput = null, bool? AutoSwitchOnPlay = null);

/// <summary>What to play.</summary>
/// <param name="Uri">A track, album, playlist or artist.</param>
/// <param name="ContextUri">For a track: the album or playlist it was chosen from.</param>
/// <param name="List">For a track chosen from a library list: that list.</param>
/// <param name="Offset">The track's place in <paramref name="List"/>.</param>
/// <param name="Shuffle">Shuffled or in order; null leaves it as it is.</param>
public sealed record SpotifyPlayRequest(
  string Uri, string? ContextUri = null, SpotifyList? List = null, int Offset = 0, bool? Shuffle = null);

/// <summary>A single item.</summary>
public sealed record SpotifyUriRequest(string Uri);

/// <summary>A sign-in address, to open or to hand back.</summary>
public sealed record SpotifySignInDto
{
  /// <summary>The address.</summary>
  public string Url { get; init; } = "";
}

/// <summary>Why something did not work, in words fit to show.</summary>
public sealed record SpotifyErrorDto
{
  /// <summary>The message.</summary>
  public string Error { get; init; } = "";

  /// <summary>Whether signing in would fix it.</summary>
  public bool SignInNeeded { get; init; }
}
