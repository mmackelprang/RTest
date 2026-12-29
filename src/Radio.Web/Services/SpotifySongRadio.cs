using Microsoft.AspNetCore.Components;
using Radio.Core.Models.Audio;
using Radio.Web.Components.Shared.Spotify;
using Radio.Web.Services.ApiClients;
using Radzen;

namespace Radio.Web.Services;

/// <summary>
/// Starts a Spotify station from a song in the console's own history, which knows only its title and artist.
/// One at a time per open page. What Spotify answers is shown and forgotten: its terms do not allow keeping it.
/// </summary>
public sealed class SpotifySongRadio(
  SpotifyApiService spotify, DialogService dialogs, NotificationService notifications, NavigationManager navigation)
{
  /// <summary>Songs the chooser offers.</summary>
  internal const int MaxChoices = 5;

  /// <summary>Long enough to read which song was picked and tap to change it.</summary>
  private const double StartedMessageMs = 10_000;

  /// <summary>
  /// Whether this browser may be sent to the Spotify set-up page. The phone's may not: that page is laid out for the
  /// console's screen.
  /// </summary>
  public bool CanOpenSetup { get; set; } = true;

  /// <summary>Who is starting a station now, or null.</summary>
  public object? Starting { get; private set; }

  /// <summary>Raised when <see cref="Starting"/> changes.</summary>
  public event Action? Changed;

  /// <summary>Whether Spotify is turned on, or null if the API doesn't say within a few seconds.</summary>
  public async Task<bool?> IsOfferedAsync()
  {
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    try
    {
      return (await spotify.GetStatusAsync(limit.Token)).Value?.Enabled;
    }
    catch (OperationCanceledException)
    {
      return null;
    }
  }

  /// <summary>
  /// Looks the song up and plays it, asking which one if no result is surely it. The current source plays on
  /// until then. <paramref name="cancellationToken"/> stops the search; a start already sent is not undone.
  /// </summary>
  /// <returns>Whether it asked, which takes the focus away from what was tapped.</returns>
  public async Task<bool> StartAsync(object starter, string title, string artist, CancellationToken cancellationToken)
  {
    if (Starting is not null)
    {
      return false;
    }

    var asked = false;
    Starting = starter;
    Changed?.Invoke();
    try
    {
      // Before searching: the search quota is small, and a problem known now need not cost any of it.
      if (!await IsReadyAsync(cancellationToken))
      {
        return asked;
      }

      var found = await spotify.SearchAsync($"{title} {artist}", cancellationToken);
      cancellationToken.ThrowIfCancellationRequested();
      if (!found.Ok)
      {
        Warn(found.Error!, found.SignInNeeded);
        return asked;
      }

      // The same song often comes back once per compilation it is on, which is no choice to offer.
      var songs = found.Value?.Tracks.DistinctBy(t => (t.Title, t.Subtitle)).ToList() ?? [];
      if (songs.Count == 0)
      {
        Warn($"Couldn't find “{title}” by {artist} on Spotify.");
        return asked;
      }

      var song = songs.FirstOrDefault(s => SpotifySongMatch.IsSame(title, artist, s));
      if (song is null)
      {
        asked = true;
        song = await ChooseAsync($"No exact match for “{title}” by {artist}.", songs);
      }

      if (song is not null)
      {
        await PlayAsync(song, songs);
      }
    }
    catch (OperationCanceledException)
    {
      // The page or the row it was tapped on has gone.
    }
    finally
    {
      Starting = null;
      Changed?.Invoke();
    }

    return asked;
  }

  private async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
  {
    var result = await spotify.GetStatusAsync(cancellationToken);
    if (result.Value is not { } status)
    {
      Warn(result.Error ?? "Something went wrong. Try again.");
    }
    else if (!status.Enabled)
    {
      Warn("Spotify is turned off.");
    }
    else if (!status.SignedIn)
    {
      Warn("Sign in to Spotify first.", signInNeeded: true);
    }
    else if (!status.PlayerConnected)
    {
      Warn("The Spotify player isn't running.");
    }
    else if (!status.PlayerLoggedIn)
    {
      Warn($"Open Spotify on a phone or computer and choose “{status.DeviceName ?? "Radio Console"}” from the device list first.");
    }
    else
    {
      return true;
    }

    return false;
  }

  private async Task PlayAsync(SpotifyItem song, IReadOnlyList<SpotifyItem> songs)
  {
    // A track on its own is how a station starts; see SpotifyConsole.PlayAsync.
    var result = await spotify.PlayAsync(new(song.Uri));
    if (!result.Ok)
    {
      Warn(result.Error!, result.SignInNeeded);
      return;
    }

    var others = songs.Where(s => s.Uri != song.Uri).ToList();
    var started = $"Song radio from “{song.Title}” by {song.Subtitle}.";
    notifications.Notify(new NotificationMessage
    {
      Severity = NotificationSeverity.Success,
      Summary = "Spotify",
      Detail = others.Count > 0 ? $"{started} Wrong song? Tap to choose another." : started,
      Duration = StartedMessageMs,
      CloseOnClick = true,
      Click = others.Count > 0 ? async _ => await ChooseAnotherAsync(song, others, songs) : null
    });
  }

  private async Task ChooseAnotherAsync(SpotifyItem playing, IReadOnlyList<SpotifyItem> others, IReadOnlyList<SpotifyItem> songs)
  {
    if (Starting is not null)
    {
      return;
    }

    Starting = playing;
    Changed?.Invoke();
    try
    {
      if (await ChooseAsync($"Instead of “{playing.Title}” by {playing.Subtitle}.", others) is { } song)
      {
        await PlayAsync(song, songs);
      }
    }
    finally
    {
      Starting = null;
      Changed?.Invoke();
    }
  }

  private async Task<SpotifyItem?> ChooseAsync(string why, IReadOnlyList<SpotifyItem> songs) =>
    await dialogs.OpenAsync<SongRadioChooser>("Start song radio from…",
      new Dictionary<string, object>
      {
        [nameof(SongRadioChooser.Why)] = why,
        [nameof(SongRadioChooser.Songs)] = songs.Take(MaxChoices).ToList()
      },
      new DialogOptions { ShowClose = true, Width = "min(600px, calc(100vw - 24px))", CloseDialogOnOverlayClick = true, AutoFocusFirstElement = false }) as SpotifyItem;

  private void Warn(string message, bool signInNeeded = false) => notifications.Notify(new NotificationMessage
  {
    Severity = NotificationSeverity.Warning,
    Summary = "Spotify",
    Detail = !signInNeeded ? message : CanOpenSetup ? $"{message} Tap to set up." : "Sign in to Spotify on the console first.",
    Duration = 6000,
    CloseOnClick = true,
    Click = signInNeeded && CanOpenSetup ? _ => navigation.NavigateTo("/spotify") : null
  });
}
