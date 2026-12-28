using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Radio.API.Models;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Spotify;

namespace Radio.API.Controllers;

/// <summary>
/// Spotify on the console: set-up, browsing and choosing what to play. Transport (pause, skip, seek,
/// shuffle, repeat) is the same /api/audio as for every other source.
/// </summary>
[ApiController]
[Route("api/spotify")]
[Produces("application/json")]
public class SpotifyController : ControllerBase
{
  private readonly IOptionsMonitor<SpotifyOptions> _options;
  private readonly ISpotifyPlayer _player;
  private readonly ISpotifyLibrary _library;
  private readonly SpotifyConsole _console;

  /// <summary>Creates the controller.</summary>
  public SpotifyController(
    IOptionsMonitor<SpotifyOptions> options, ISpotifyPlayer player, ISpotifyLibrary library, SpotifyConsole console)
  {
    _options = options;
    _player = player;
    _library = library;
    _console = console;
  }

  /// <summary>What is set up and what is missing.</summary>
  [HttpGet("status")]
  public async Task<ActionResult<SpotifyStatusDto>> GetStatus(CancellationToken cancellationToken)
  {
    var options = _options.CurrentValue;
    var state = _player.State;
    return Ok(new SpotifyStatusDto
    {
      Enabled = options.Enabled,
      ReplacesUsbInput = options.ReplacesUsbInput,
      AutoSwitchOnPlay = options.AutoSwitchOnPlay,
      PlayerConnected = state.IsConnected,
      PlayerLoggedIn = state.IsLoggedIn,
      DeviceName = state.DeviceName,
      ClientId = options.ClientId,
      RedirectUri = options.RedirectUri,
      SignedIn = await _library.IsSignedInAsync(cancellationToken)
    });
  }

  /// <summary>Changes settings; fields left out keep their value.</summary>
  [HttpPut("settings")]
  public Task<IActionResult> SaveSettings([FromBody] SpotifySettingsRequest request, CancellationToken cancellationToken) =>
    RunAsync(async () =>
    {
      if (request.ClientId is { } clientId)
      {
        clientId = clientId.Trim();
        if (clientId.Length > 64 || !clientId.All(char.IsAsciiLetterOrDigit))
        {
          throw new SpotifyLibraryException("A Client ID is only letters and digits.");
        }

        await _console.SaveSettingAsync(nameof(SpotifyOptions.ClientId), clientId, cancellationToken);
      }

      if (request.ReplacesUsbInput is { } replaces)
      {
        await _console.SaveSettingAsync(nameof(SpotifyOptions.ReplacesUsbInput), replaces, cancellationToken);
      }

      if (request.AutoSwitchOnPlay is { } autoSwitch)
      {
        await _console.SaveSettingAsync(nameof(SpotifyOptions.AutoSwitchOnPlay), autoSwitch, cancellationToken);
      }

      if (request.Enabled is { } enabled)
      {
        await (enabled
          ? _console.SaveSettingAsync(nameof(SpotifyOptions.Enabled), true, cancellationToken)
          : _console.TurnOffAsync(cancellationToken));
      }
    });

  /// <summary>The player: current track, where it is playing from, and what is next.</summary>
  [HttpGet("player")]
  public ActionResult<SpotifyPlayerState> GetPlayer() => Ok(_player.State);

  /// <summary>Plays something, selecting the Spotify source first.</summary>
  [HttpPost("play")]
  public Task<IActionResult> Play([FromBody] SpotifyPlayRequest request, CancellationToken cancellationToken) =>
    RunAsync(() => _console.PlayAsync(request.Uri, request.ContextUri, request.List, request.Offset, request.Shuffle, cancellationToken));

  /// <summary>Adds a song after the current one.</summary>
  [HttpPost("queue")]
  public Task<IActionResult> AddToQueue([FromBody] SpotifyUriRequest request, CancellationToken cancellationToken) =>
    RunAsync(() => _console.AddToQueueAsync(request.Uri, cancellationToken));

  /// <summary>One page of a library list.</summary>
  [HttpGet("library/{list}")]
  public Task<IActionResult> GetList(SpotifyList list, [FromQuery] int offset = 0, CancellationToken cancellationToken = default) =>
    GetAsync(() => _library.GetListAsync(list, Math.Max(0, offset), cancellationToken: cancellationToken));

  /// <summary>The songs of a playlist or album, or the albums of an artist.</summary>
  [HttpGet("contents")]
  public Task<IActionResult> GetContents([FromQuery] string uri, [FromQuery] int offset = 0, CancellationToken cancellationToken = default) =>
    GetAsync(() => _library.GetContentsAsync(uri, Math.Max(0, offset), cancellationToken));

  /// <summary>Searches songs, albums, artists and playlists.</summary>
  [HttpGet("search")]
  public Task<IActionResult> Search([FromQuery] string q, CancellationToken cancellationToken) =>
    GetAsync(() => _library.SearchAsync(q.Length > 200 ? q[..200] : q, cancellationToken));

  /// <summary>The saved stations, as the songs they start from.</summary>
  [HttpGet("stations")]
  public Task<IActionResult> GetStations(CancellationToken cancellationToken) =>
    GetAsync(() => _library.GetTracksAsync(_options.CurrentValue.Stations, cancellationToken));

  /// <summary>Saves a station.</summary>
  [HttpPost("stations")]
  public Task<IActionResult> AddStation([FromBody] SpotifyUriRequest request, CancellationToken cancellationToken) =>
    RunAsync(() => _console.SetStationAsync(request.Uri, saved: true, cancellationToken));

  /// <summary>Removes a station.</summary>
  [HttpDelete("stations")]
  public Task<IActionResult> RemoveStation([FromQuery] string uri, CancellationToken cancellationToken) =>
    RunAsync(() => _console.SetStationAsync(uri, saved: false, cancellationToken));

  /// <summary>Starts a sign-in; the reply holds the Spotify page to open.</summary>
  [HttpPost("auth/start")]
  public Task<IActionResult> StartSignIn() =>
    GetAsync(() => Task.FromResult(new SpotifySignInDto { Url = _library.BeginSignIn() }));

  /// <summary>
  /// Finishes a sign-in with the address the browser ended on. For signing in from another computer, where
  /// Spotify's return to 127.0.0.1 cannot load but the address bar still holds what is needed.
  /// </summary>
  [HttpPost("auth/complete")]
  public Task<IActionResult> CompleteSignIn([FromBody] SpotifySignInDto request, CancellationToken cancellationToken) =>
    RunAsync(() => Uri.TryCreate(request.Url.Trim(), UriKind.Absolute, out var returnedTo)
      ? _library.CompleteSignInAsync(returnedTo, cancellationToken)
      : throw new SpotifyLibraryException("Paste the whole address, starting with http://127.0.0.1."));

  /// <summary>Where Spotify returns when the browser runs on the console itself.</summary>
  [HttpGet("auth/callback")]
  [Produces("text/html")]
  public async Task<ContentResult> SignInCallback(CancellationToken cancellationToken)
  {
    string message;
    try
    {
      await _library.CompleteSignInAsync(new Uri($"http://127.0.0.1/{Request.QueryString}"), cancellationToken);
      message = "Spotify is connected. You can close this page.";
    }
    catch (SpotifyLibraryException ex)
    {
      message = ex.Message;
    }

    // The code is in this page's address; do not let it travel on.
    Response.Headers["Referrer-Policy"] = "no-referrer";
    return Content(
      "<!doctype html><meta charset=utf-8><title>Radio Console</title>" +
      $"<body style=\"font:20px sans-serif;margin:3em\"><p>{WebUtility.HtmlEncode(message)}</p>", "text/html");
  }

  /// <summary>Disconnects the account and deletes what is stored for it: the sign-in and the stations.</summary>
  [HttpPost("auth/disconnect")]
  public Task<IActionResult> Disconnect(CancellationToken cancellationToken) =>
    RunAsync(async () =>
    {
      await _library.SignOutAsync(cancellationToken);
      await _console.SaveSettingAsync(nameof(SpotifyOptions.Stations), Array.Empty<string>(), cancellationToken);
    });

  private Task<IActionResult> RunAsync(Func<Task> action) =>
    GuardAsync(async () =>
    {
      await action();
      return NoContent();
    });

  private Task<IActionResult> GetAsync<T>(Func<Task<T>> read) => GuardAsync(async () => Ok(await read()));

  /// <summary>Both exception types carry a message written for the person at the console.</summary>
  private async Task<IActionResult> GuardAsync(Func<Task<IActionResult>> action)
  {
    try
    {
      return await action();
    }
    catch (SpotifyPlayerException ex)
    {
      return Conflict(new SpotifyErrorDto { Error = ex.Message });
    }
    catch (SpotifyLibraryException ex)
    {
      return Conflict(new SpotifyErrorDto { Error = ex.Message, SignInNeeded = ex.SignInNeeded });
    }
  }
}
