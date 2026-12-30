using Microsoft.AspNetCore.Components;
using Radio.Core.Models.Audio;
using Radio.Web.Components.Shared.Spotify;
using Radio.Web.Services.ApiClients;
using Radzen;

namespace Radio.Web.Services;

/// <summary>
/// Starts Spotify from a song the console knows only by title and artist: a station from the song, or the album
/// it is on. One at a time per open page. What Spotify answers is shown and forgotten: its terms do not allow
/// keeping it.
/// </summary>
public sealed class SpotifySongRadio(
  SpotifyApiService spotify, DialogService dialogs, NotificationService notifications, NavigationManager navigation)
{
  /// <summary>Songs or albums the chooser offers.</summary>
  internal const int MaxChoices = 5;

  /// <summary>Long enough to read what was picked and tap to change it.</summary>
  private const double StartedMessageMs = 10_000;

  /// <summary>
  /// Whether this browser may be sent to the Spotify set-up page. The phone's may not: that page is laid out for the
  /// console's screen.
  /// </summary>
  public bool CanOpenSetup { get; set; } = true;

  /// <summary>Who is starting a station or an album now, or null.</summary>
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
  public Task<bool> StartAsync(object starter, string title, string artist, CancellationToken cancellationToken) =>
    RunAsync(starter, () => StartRadioAsync(title, artist, cancellationToken));

  /// <summary>
  /// Plays the album a song is on, from its first song and in order, asking which album if that is not clear.
  /// The current source plays on until then. <paramref name="cancellationToken"/> stops the search; a start
  /// already sent is not undone.
  /// </summary>
  /// <param name="starter">Who asked, for <see cref="Starting"/>.</param>
  /// <param name="title">The song's title.</param>
  /// <param name="artist">The song's artist.</param>
  /// <param name="albumHint">The console's own name for the album, which may be missing or wrong.</param>
  /// <param name="track">The song as Spotify gave it, when it came from Spotify: it may say its album itself.</param>
  /// <param name="isInPlayer">Whether the song may be the one in the Spotify player, which is then asked first.</param>
  /// <param name="cancellationToken">Stops the search.</param>
  /// <returns>Whether it asked, which takes the focus away from what was tapped.</returns>
  public Task<bool> StartAlbumAsync(
    object starter, string title, string artist, string? albumHint, SpotifyItem? track, bool isInPlayer, CancellationToken cancellationToken) =>
    RunAsync(starter, () => StartAlbumAsync(title, artist, albumHint, track, isInPlayer, cancellationToken));

  private async Task<bool> RunAsync(object starter, Func<Task<bool>> start)
  {
    if (Starting is not null)
    {
      return false;
    }

    Starting = starter;
    Changed?.Invoke();
    try
    {
      return await start();
    }
    catch (OperationCanceledException)
    {
      // The page or the row it was tapped on has gone.
      return false;
    }
    finally
    {
      Starting = null;
      Changed?.Invoke();
    }
  }

  private async Task<bool> StartRadioAsync(string title, string artist, CancellationToken cancellationToken)
  {
    // Before searching: the search quota is small, and a problem known now need not cost any of it.
    if (!await IsReadyAsync(cancellationToken))
    {
      return false;
    }

    var found = await spotify.SearchAsync($"{title} {artist}", cancellationToken);
    cancellationToken.ThrowIfCancellationRequested();
    if (!found.Ok)
    {
      Warn(found.Error!, found.SignInNeeded);
      return false;
    }

    // The same song often comes back once per compilation it is on, which is no choice to offer.
    var songs = found.Value?.Tracks.DistinctBy(t => (t.Title, t.Subtitle)).ToList() ?? [];
    if (songs.Count == 0)
    {
      Warn($"Couldn't find “{title}” by {artist} on Spotify.");
      return false;
    }

    var song = songs.FirstOrDefault(s => SpotifySongMatch.IsSame(title, artist, s));
    var asked = song is null;
    song ??= await ChooseAsync("Start song radio from…", $"No exact match for “{title}” by {artist}.", songs, areAlbums: false);
    if (song is not null)
    {
      await PlayAsync(song, songs);
    }

    return asked;
  }

  private async Task<bool> StartAlbumAsync(
    string title, string artist, string? albumHint, SpotifyItem? track, bool isInPlayer, CancellationToken cancellationToken)
  {
    if (!await IsReadyAsync(cancellationToken))
    {
      return false;
    }

    if (track is null && isInPlayer
      && (await spotify.GetPlayerAsync(cancellationToken)).Value?.Track is { Type: "track" } playing
      && SpotifySongMatch.IsSame(title, artist, playing))
    {
      track = playing;
    }

    // Spotify's own track may say which album it is on, and then there is nothing to search for.
    if (track is not null && SpotifyAlbumMatch.AlbumOf(track, []) is { } known)
    {
      cancellationToken.ThrowIfCancellationRequested();
      await PlayAlbumAsync(known, []);
      return false;
    }

    var found = await spotify.SearchAsync($"{title} {artist}".Trim(), cancellationToken);
    cancellationToken.ThrowIfCancellationRequested();
    if (found.Value is not { } results)
    {
      Warn(found.Error ?? "Something went wrong. Try again.", found.SignInNeeded);
      return false;
    }

    // Spotify's own list can hold a song with no artist named.
    var song = SpotifySongMatch.IsName(artist) ? $"“{title}” by {artist}" : $"“{title}”";

    // Every listing of the song counts here, unlike for song radio: each may be on another album.
    var choice = SpotifyAlbumMatch.Choose(title, artist, albumHint ?? track?.Album, results);
    if (choice.Albums.Count == 0)
    {
      Warn($"Couldn't find an album with {song} on Spotify.");
      return false;
    }

    var album = choice.Clear;
    var asked = album is null;
    album ??= await ChooseAsync(
      "Play which album?",
      choice.HasTheSong
        ? $"{song} is on more than one."
        : $"No exact match for {song}. These have songs like it.",
      choice.Albums,
      areAlbums: true);
    if (album is not null)
    {
      await PlayAlbumAsync(album, choice.Albums);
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
    Started($"Song radio from “{song.Title}” by {song.Subtitle}.", "Wrong song?", others.Count == 0 ? null : async () =>
    {
      if (await ChooseAsync("Start song radio from…", $"Instead of “{song.Title}” by {song.Subtitle}.", others, areAlbums: false) is { } other)
      {
        await PlayAsync(other, songs);
      }
    }, song);
  }

  private async Task PlayAlbumAsync(SpotifyItem album, IReadOnlyList<SpotifyItem> albums)
  {
    // An album on its own plays from its first song. In order: the player may have been left on shuffle.
    var result = await spotify.PlayAsync(new(album.Uri, Shuffle: false));
    if (!result.Ok)
    {
      Warn(result.Error!, result.SignInNeeded);
      return;
    }

    var others = albums.Where(a => a.Uri != album.Uri).ToList();
    var started = SpotifyAlbumMatch.IsOneSong(album)
      ? $"“{album.Title}” is a single with one song on Spotify. Playing it."
      : $"Playing the album “{album.Title}” from the start.";
    Started(started, "Wrong album?", others.Count == 0 ? null : async () =>
    {
      if (await ChooseAsync("Play which album?", $"Instead of “{album.Title}”.", others, areAlbums: true) is { } other)
      {
        await PlayAlbumAsync(other, albums);
      }
    }, album);
  }

  /// <summary>Says what started. With <paramref name="chooseAnother"/>, a tap on the message offers the other results.</summary>
  private void Started(string what, string wrong, Func<Task>? chooseAnother, SpotifyItem playing) => notifications.Notify(new NotificationMessage
  {
    Severity = NotificationSeverity.Success,
    Summary = "Spotify",
    Detail = chooseAnother is null ? what : $"{what} {wrong} Tap to choose another.",
    Duration = StartedMessageMs,
    CloseOnClick = true,
    Click = chooseAnother is null ? null : async _ =>
    {
      if (Starting is not null)
      {
        return;
      }

      Starting = playing;
      Changed?.Invoke();
      try
      {
        await chooseAnother();
      }
      finally
      {
        Starting = null;
        Changed?.Invoke();
      }
    }
  });

  private async Task<SpotifyItem?> ChooseAsync(string heading, string why, IReadOnlyList<SpotifyItem> items, bool areAlbums) =>
    await dialogs.OpenAsync<SongRadioChooser>(heading,
      new Dictionary<string, object>
      {
        [nameof(SongRadioChooser.Why)] = why,
        [nameof(SongRadioChooser.Songs)] = items.Take(MaxChoices).ToList(),
        [nameof(SongRadioChooser.AreAlbums)] = areAlbums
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
