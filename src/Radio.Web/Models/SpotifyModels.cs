namespace Radio.Web.Models;

/// <summary>What is set up for Spotify (GET /api/spotify/status).</summary>
public sealed record SpotifyStatusDto
{
  public bool Enabled { get; init; }
  public bool ReplacesUsbInput { get; init; }
  public bool AutoSwitchOnPlay { get; init; }
  public bool PlayerConnected { get; init; }
  public bool PlayerLoggedIn { get; init; }
  public string? DeviceName { get; init; }
  public string ClientId { get; init; } = "";
  public string RedirectUri { get; init; } = "";
  public bool SignedIn { get; init; }
}

/// <summary>What to play (POST /api/spotify/play).</summary>
public sealed record SpotifyPlayRequest(
  string Uri, string? ContextUri = null, string? List = null, int Offset = 0, bool? Shuffle = null);

/// <summary>The outcome of a Spotify request: a value, or a message fit to show.</summary>
public sealed record SpotifyResult<T>(T? Value, string? Error = null, bool SignInNeeded = false)
{
  public bool Ok => Error is null;
}
