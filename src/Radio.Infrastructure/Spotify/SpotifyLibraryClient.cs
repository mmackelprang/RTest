using System.Globalization;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Configuration.Abstractions;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Models.Audio;

namespace Radio.Infrastructure.Spotify;

/// <summary>
/// Spotify's Web API, Personal tier, with the owner's own app and PKCE sign-in (no client secret).
/// Responses are kept in memory for a few minutes only: enough to spare the unpublished request quota,
/// short enough for Spotify's rule against keeping its content.
/// </summary>
public sealed class SpotifyLibraryClient : ISpotifyLibrary, IDisposable
{
  /// <summary>The named HTTP client.</summary>
  public const string HttpClientName = "spotify";

  internal const string RefreshTokenTag = "spotify_refresh_token";

  private const string ApiRoot = "https://api.spotify.com/v1/";
  private const string TokenUrl = "https://accounts.spotify.com/api/token";
  private const string AuthorizeUrl = "https://accounts.spotify.com/authorize";

  // Read the library, and start playback at a chosen track. Nothing here can change the library.
  private const string Scopes =
    "playlist-read-private playlist-read-collaborative user-library-read user-read-recently-played " +
    "user-top-read user-follow-read user-read-playback-state user-modify-playback-state";

  private static readonly TimeSpan SignInWindow = TimeSpan.FromMinutes(10);
  private static readonly TimeSpan QuotaPause = TimeSpan.FromHours(1);
  private const int MaxCachedResponses = 100;

  private readonly ILogger<SpotifyLibraryClient> _logger;
  private readonly IHttpClientFactory _httpClientFactory;
  private readonly IOptionsMonitor<SpotifyOptions> _options;
  private readonly ISecretsProvider _secrets;
  private readonly TimeProvider _time;
  private readonly SemaphoreSlim _tokenLock = new(1, 1);
  private readonly ConcurrentDictionary<string, (JsonElement Body, DateTimeOffset Expires)> _cache = new();

  private string? _accessToken;
  private DateTimeOffset _accessTokenExpires;
  private DateTimeOffset _blockedUntil;
  private SignIn? _signIn;

  /// <summary>Creates the client.</summary>
  public SpotifyLibraryClient(
    ILogger<SpotifyLibraryClient> logger,
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<SpotifyOptions> options,
    ISecretsProvider secrets,
    TimeProvider? timeProvider = null)
  {
    _logger = logger;
    _httpClientFactory = httpClientFactory;
    _options = options;
    _secrets = secrets;
    _time = timeProvider ?? TimeProvider.System;
  }

  /// <inheritdoc/>
  public async Task<bool> IsSignedInAsync(CancellationToken cancellationToken = default) =>
    !string.IsNullOrEmpty(await _secrets.GetSecretAsync(RefreshTokenTag, cancellationToken));

  /// <inheritdoc/>
  public string BeginSignIn()
  {
    var options = _options.CurrentValue;
    if (string.IsNullOrWhiteSpace(options.ClientId))
    {
      throw new SpotifyLibraryException("Enter your Spotify app's Client ID first.");
    }

    var signIn = new SignIn(
      Verifier: Base64Url(RandomNumberGenerator.GetBytes(64)),
      State: Base64Url(RandomNumberGenerator.GetBytes(24)),
      ClientId: options.ClientId.Trim(),
      RedirectUri: options.RedirectUri,
      Expires: _time.GetUtcNow() + SignInWindow);
    Volatile.Write(ref _signIn, signIn);

    return AuthorizeUrl + ToQuery(new()
    {
      ["client_id"] = signIn.ClientId,
      ["response_type"] = "code",
      ["redirect_uri"] = signIn.RedirectUri,
      ["scope"] = Scopes,
      ["state"] = signIn.State,
      ["code_challenge_method"] = "S256",
      ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(signIn.Verifier)))
    });
  }

  /// <inheritdoc/>
  public async Task CompleteSignInAsync(Uri returnedTo, CancellationToken cancellationToken = default)
  {
    var query = ParseQuery(returnedTo.Query);
    var signIn = Volatile.Read(ref _signIn);
    if (signIn is null || signIn.Expires < _time.GetUtcNow())
    {
      throw new SpotifyLibraryException("That sign-in has expired. Start again.", signInNeeded: true);
    }

    if (!query.TryGetValue("state", out var state)
      || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(signIn.State)))
    {
      throw new SpotifyLibraryException("That address belongs to a different sign-in. Start again.", signInNeeded: true);
    }

    // Single use, whatever happens next.
    Interlocked.CompareExchange(ref _signIn, null, signIn);

    if (!query.TryGetValue("code", out var code))
    {
      throw new SpotifyLibraryException("Spotify sign-in was cancelled.", signInNeeded: true);
    }

    await _tokenLock.WaitAsync(cancellationToken);
    try
    {
      ForgetFetched();
      await RequestTokenAsync(new()
      {
        ["grant_type"] = "authorization_code",
        ["code"] = code,
        ["redirect_uri"] = signIn.RedirectUri,
        ["client_id"] = signIn.ClientId,
        ["code_verifier"] = signIn.Verifier
      });
    }
    finally
    {
      _tokenLock.Release();
    }

    _logger.LogInformation("Signed in to Spotify");
  }

  /// <inheritdoc/>
  public async Task SignOutAsync(CancellationToken cancellationToken = default)
  {
    await _tokenLock.WaitAsync(cancellationToken);
    try
    {
      Volatile.Write(ref _signIn, null);
      ForgetFetched();
      await _secrets.DeleteSecretAsync(RefreshTokenTag, cancellationToken);
    }
    finally
    {
      _tokenLock.Release();
    }

    _logger.LogInformation("Signed out of Spotify");
  }

  /// <inheritdoc/>
  public async Task<SpotifyItemPage> GetListAsync(SpotifyList list, int offset, int limit = ISpotifyLibrary.PageSize, CancellationToken cancellationToken = default)
  {
    switch (list)
    {
      case SpotifyList.Recent:
        return Slice((await GetPlaysAsync(cancellationToken)).DistinctBy(t => t.Uri).Select(t => t with { PlayedAt = null }).ToList(), offset, limit);

      case SpotifyList.History:
        return Slice(await GetPlaysAsync(cancellationToken), offset, limit);

      case SpotifyList.Artists:
        // Paged by cursor rather than offset; fifty is plenty for a wall panel.
        var artists = await GetAsync("me/following?type=artist&limit=50", TimeSpan.FromMinutes(5), cancellationToken);
        var followed = ReadItems(artists.GetProperty("artists"), null);
        return Slice(followed, offset, limit);

      case SpotifyList.Playlists:
        return ReadPage(await GetAsync($"me/playlists?limit={limit}&offset={offset}", TimeSpan.FromMinutes(5), cancellationToken), null, offset);

      case SpotifyList.LikedSongs:
        return ReadPage(await GetAsync($"me/tracks?limit={limit}&offset={offset}", TimeSpan.FromMinutes(2), cancellationToken), "track", offset);

      case SpotifyList.Albums:
        return ReadPage(await GetAsync($"me/albums?limit={limit}&offset={offset}", TimeSpan.FromMinutes(5), cancellationToken), "album", offset);

      case SpotifyList.TopTracks:
        return ReadPage(await GetAsync($"me/top/tracks?time_range=short_term&limit={limit}&offset={offset}", TimeSpan.FromMinutes(10), cancellationToken), null, offset);

      default:
        throw new ArgumentOutOfRangeException(nameof(list), list, null);
    }
  }

  /// <summary>The account's last fifty plays, which is all Spotify gives.</summary>
  private async Task<IReadOnlyList<SpotifyItem>> GetPlaysAsync(CancellationToken cancellationToken)
  {
    var body = await GetAsync("me/player/recently-played?limit=50", TimeSpan.FromSeconds(10), cancellationToken);
    if (!body.TryGetProperty("items", out var plays) || plays.ValueKind != JsonValueKind.Array)
    {
      return [];
    }

    var items = new List<SpotifyItem>();
    foreach (var play in plays.EnumerateArray())
    {
      if (play.ValueKind == JsonValueKind.Object && play.TryGetProperty("track", out var track) && ReadItem(track) is { } item)
      {
        var when = DateTimeOffset.TryParse(Text(play, "played_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
          ? at : (DateTimeOffset?)null;
        items.Add(item with { PlayedAt = when });
      }
    }

    return items;
  }

  /// <inheritdoc/>
  public async Task<SpotifyItemPage> GetContentsAsync(string uri, int offset, CancellationToken cancellationToken = default)
  {
    var (type, id) = SplitUri(uri);
    switch (type)
    {
      case "playlist":
        return ReadPage(
          await GetAsync($"playlists/{id}/items?limit={ISpotifyLibrary.PageSize}&offset={offset}", TimeSpan.FromMinutes(5), cancellationToken,
            "Spotify doesn't list the songs in its own playlists here, but you can still play it."),
          "item", offset);

      case "album":
        // Album tracks do not repeat the cover; the caller already has it.
        return ReadPage(await GetAsync($"albums/{id}/tracks?limit={ISpotifyLibrary.PageSize}&offset={offset}", TimeSpan.FromMinutes(5), cancellationToken), null, offset);

      case "artist":
        return ReadPage(await GetAsync($"artists/{id}/albums?include_groups=album,single&limit=10&offset={offset}", TimeSpan.FromMinutes(5), cancellationToken), null, offset);

      default:
        throw new SpotifyLibraryException("There is nothing to open for that.");
    }
  }

  /// <inheritdoc/>
  public async Task<IReadOnlyList<SpotifyItem>> GetTracksAsync(IReadOnlyList<string> uris, CancellationToken cancellationToken = default)
  {
    if (uris.Count == 0)
    {
      return [];
    }

    var ids = string.Join(',', uris.Take(50).Select(u => SplitUri(u).Id));
    var body = await GetAsync($"tracks?ids={ids}", TimeSpan.FromMinutes(5), cancellationToken);
    return body.TryGetProperty("tracks", out var tracks) ? ReadArray(tracks, null) : [];
  }

  /// <inheritdoc/>
  public async Task<SpotifySearchResults> SearchAsync(string query, CancellationToken cancellationToken = default)
  {
    query = query.Trim();
    if (query.Length == 0)
    {
      return new SpotifySearchResults(null, [], [], [], []);
    }

    var body = await GetAsync(
      $"search?q={Uri.EscapeDataString(query)}&type=track,album,artist,playlist&limit=10&best_match=true",
      TimeSpan.FromMinutes(5), cancellationToken);

    IReadOnlyList<SpotifyItem> Section(string name) =>
      body.TryGetProperty(name, out var section) ? ReadItems(section, null) : [];

    return new SpotifySearchResults(
      Section("best_match").FirstOrDefault(), Section("tracks"), Section("albums"), Section("artists"), Section("playlists"));
  }

  /// <inheritdoc/>
  public Task PlayContextAsync(string contextUri, string? trackUri, string deviceName, CancellationToken cancellationToken = default)
  {
    var body = new Dictionary<string, object> { ["context_uri"] = contextUri };
    if (trackUri is not null)
    {
      body["offset"] = new Dictionary<string, string> { ["uri"] = trackUri };
    }

    return PlayAsync(body, deviceName, cancellationToken);
  }

  /// <inheritdoc/>
  public Task PlayTracksAsync(IReadOnlyList<string> trackUris, string deviceName, CancellationToken cancellationToken = default) =>
    PlayAsync(new() { ["uris"] = trackUris }, deviceName, cancellationToken);

  private async Task PlayAsync(Dictionary<string, object> body, string deviceName, CancellationToken cancellationToken)
  {
    var devices = await SendAsync(HttpMethod.Get, "me/player/devices", null, null, cancellationToken);
    string? deviceId = null;
    if (devices.TryGetProperty("devices", out var list) && list.ValueKind == JsonValueKind.Array)
    {
      deviceId = list.EnumerateArray().Where(d => Text(d, "name") == deviceName).Select(d => Text(d, "id")).FirstOrDefault();
    }

    if (deviceId is null)
    {
      throw new SpotifyLibraryException(
        $"Spotify doesn't list \"{deviceName}\" for the signed-in account. Is the player using the same account?");
    }

    await SendAsync(HttpMethod.Put, $"me/player/play?device_id={Uri.EscapeDataString(deviceId)}", body, null, cancellationToken);
  }

  /// <inheritdoc/>
  public void Dispose() => _tokenLock.Dispose();

  /// <summary>Splits a Spotify URI, refusing anything that is not one (it goes into request paths).</summary>
  internal static (string Type, string Id) SplitUri(string uri)
  {
    var parts = uri.Split(':');
    if (parts.Length != 3 || parts[0] != "spotify" || parts[2].Length is 0 or > 64 || !parts[2].All(char.IsAsciiLetterOrDigit)
      || parts[1] is not ("track" or "album" or "artist" or "playlist" or "episode" or "show"))
    {
      throw new SpotifyLibraryException("That isn't a Spotify item.");
    }

    return (parts[1], parts[2]);
  }

  private async Task<JsonElement> GetAsync(string path, TimeSpan keep, CancellationToken cancellationToken, string? notFound = null)
  {
    var now = _time.GetUtcNow();
    if (_cache.TryGetValue(path, out var cached) && cached.Expires > now)
    {
      return cached.Body;
    }

    var body = await SendAsync(HttpMethod.Get, path, null, notFound, cancellationToken);

    foreach (var (key, entry) in _cache)
    {
      if (entry.Expires <= now || _cache.Count >= MaxCachedResponses)
      {
        _cache.TryRemove(key, out _);
      }
    }

    _cache[path] = (body, now + keep);
    return body;
  }

  private async Task<JsonElement> SendAsync(
    HttpMethod method, string path, object? body, string? notFound, CancellationToken cancellationToken)
  {
    for (var attempt = 0; ; attempt++)
    {
      if (_time.GetUtcNow() < _blockedUntil)
      {
        throw new SpotifyLibraryException("Spotify asked the console to slow down. Try again later.");
      }

      var token = await GetAccessTokenAsync(cancellationToken);
      using var request = new HttpRequestMessage(method, ApiRoot + path);
      request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
      if (body is not null)
      {
        request.Content = JsonContent.Create(body);
      }

      using var response = await ExchangeAsync(request, cancellationToken);
      if (response.IsSuccessStatusCode)
      {
        return await ReadBodyAsync(response, cancellationToken);
      }

      if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
      {
        await ForgetAccessTokenAsync(token);
        continue;
      }

      throw await ExplainAsync(response, notFound, cancellationToken);
    }
  }

  private async Task<SpotifyLibraryException> ExplainAsync(HttpResponseMessage response, string? notFound, CancellationToken cancellationToken)
  {
    var error = await ReadBodyAsync(response, cancellationToken);
    var detail = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("error", out var e) ? e : default;
    var reason = Text(detail, "reason");

    switch (response.StatusCode)
    {
      case HttpStatusCode.TooManyRequests:
        // Never retried here. A spent quota does not come back by asking again.
        var wait = reason == "QUOTA_EXCEEDED"
          ? QuotaPause
          : response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
        _blockedUntil = _time.GetUtcNow() + wait;
        _logger.LogWarning("Spotify limited requests ({Reason}); pausing them for {Wait}", reason ?? "rate limit", wait);
        return new SpotifyLibraryException("Spotify asked the console to slow down. Try again later.");

      case HttpStatusCode.Unauthorized:
        return new SpotifyLibraryException("Sign in to Spotify again.", signInNeeded: true);

      case HttpStatusCode.NotFound:
        return new SpotifyLibraryException(notFound ?? "Spotify couldn't find that.");

      default:
        _logger.LogWarning("Spotify answered {Status} ({Reason})", (int)response.StatusCode, reason ?? Text(detail, "message"));
        return new SpotifyLibraryException(
          response.StatusCode == HttpStatusCode.Forbidden
            ? "Spotify refused that. The account that owns the Spotify app needs Premium, and this account must be on its user list."
            : "Spotify had a problem. Try again.");
    }
  }

  private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
  {
    await _tokenLock.WaitAsync(cancellationToken);
    try
    {
      if (_accessToken is not null && _time.GetUtcNow() < _accessTokenExpires)
      {
        return _accessToken;
      }

      var refreshToken = await _secrets.GetSecretAsync(RefreshTokenTag, cancellationToken);
      if (string.IsNullOrEmpty(refreshToken))
      {
        throw new SpotifyLibraryException("Sign in to Spotify first.", signInNeeded: true);
      }

      return await RequestTokenAsync(new()
      {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = refreshToken,
        ["client_id"] = _options.CurrentValue.ClientId.Trim()
      });
    }
    finally
    {
      _tokenLock.Release();
    }
  }

  private async Task ForgetAccessTokenAsync(string rejected)
  {
    await _tokenLock.WaitAsync();
    try
    {
      if (_accessToken == rejected)
      {
        _accessToken = null;
      }
    }
    finally
    {
      _tokenLock.Release();
    }
  }

  /// <summary>
  /// Asks for tokens and stores them. The caller holds <see cref="_tokenLock"/>. Not cancellable: Spotify may
  /// replace the refresh token as it answers, and giving up before storing the new one would lose the sign-in.
  /// </summary>
  private async Task<string> RequestTokenAsync(Dictionary<string, string> form)
  {
    var cancellationToken = CancellationToken.None;
    using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl) { Content = new FormUrlEncodedContent(form) };
    using var response = await ExchangeAsync(request, cancellationToken);
    var body = await ReadBodyAsync(response, cancellationToken);

    if (!response.IsSuccessStatusCode)
    {
      var error = Text(body, "error");
      _logger.LogWarning("Spotify refused a token request: {Status} {Error}", (int)response.StatusCode, error);
      switch (error)
      {
        case "invalid_grant":
          // Expired after 180 days, or revoked. The stored token will never work again.
          ForgetFetched();
          await _secrets.DeleteSecretAsync(RefreshTokenTag, cancellationToken);
          throw new SpotifyLibraryException("Your Spotify sign-in has ended. Sign in again.", signInNeeded: true);
        case "invalid_client":
          // The app's settings are wrong, not the user's sign-in, so the token is kept.
          throw new SpotifyLibraryException("Spotify doesn't recognise the Client ID. Check it in the Spotify dashboard.");
        default:
          throw new SpotifyLibraryException("Spotify sign-in had a problem. Try again.");
      }
    }

    if (Text(body, "access_token") is not { Length: > 0 } accessToken)
    {
      throw new SpotifyLibraryException("Spotify sign-in had a problem. Try again.");
    }

    var lifetime = Number(body, "expires_in") ?? 3600;
    _accessToken = accessToken;
    _accessTokenExpires = _time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(30, lifetime - 60));

    if (Text(body, "refresh_token") is { Length: > 0 } refreshToken)
    {
      await _secrets.SetSecretAsync(RefreshTokenTag, refreshToken, cancellationToken);
    }

    return accessToken;
  }

  private async Task<HttpResponseMessage> ExchangeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
  {
    try
    {
      return await _httpClientFactory.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
    }
    catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
    {
      throw new SpotifyLibraryException("Can't reach Spotify. Check the internet connection.", inner: ex);
    }
  }

  private void ForgetFetched()
  {
    _accessToken = null;
    _cache.Clear();
  }

  private static async Task<JsonElement> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
  {
    var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
    try
    {
      if (bytes.Length > 0)
      {
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
      }
    }
    catch (JsonException)
    {
      // Some player calls answer with an empty or non-JSON body; there is nothing to read from it.
    }

    using var empty = JsonDocument.Parse("{}");
    return empty.RootElement.Clone();
  }

  /// <summary>A page of a list that Spotify does not page by offset.</summary>
  private static SpotifyItemPage Slice(IReadOnlyList<SpotifyItem> all, int offset, int limit) =>
    new(all.Skip(offset).Take(limit).ToList(), all.Count, offset + limit < all.Count ? offset + limit : null);

  private static SpotifyItemPage ReadPage(JsonElement body, string? wrapper, int offset)
  {
    var total = Number(body, "total");
    var received = body.TryGetProperty("items", out var raw) && raw.ValueKind == JsonValueKind.Array ? raw.GetArrayLength() : 0;
    var hasNext = Text(body, "next") is not null && received > 0;
    return new SpotifyItemPage(ReadItems(body, wrapper), total, hasNext ? offset + received : null);
  }

  private static IReadOnlyList<SpotifyItem> ReadItems(JsonElement body, string? wrapper) =>
    body.ValueKind == JsonValueKind.Object && body.TryGetProperty("items", out var items) ? ReadArray(items, wrapper) : [];

  private static IReadOnlyList<SpotifyItem> ReadArray(JsonElement array, string? wrapper)
  {
    if (array.ValueKind != JsonValueKind.Array)
    {
      return [];
    }

    var items = new List<SpotifyItem>();
    foreach (var entry in array.EnumerateArray())
    {
      var element = entry;
      if (wrapper is not null && entry.ValueKind == JsonValueKind.Object)
      {
        // Playlist entries have been called both "item" and "track".
        if (!entry.TryGetProperty(wrapper, out element) && !entry.TryGetProperty("track", out element))
        {
          continue;
        }
      }

      if (ReadItem(element) is { } item)
      {
        items.Add(item);
      }
    }

    return items;
  }

  /// <summary>Reads any Web API object. Null for removed tracks and for local files, which cannot be played here.</summary>
  internal static SpotifyItem? ReadItem(JsonElement element)
  {
    if (element.ValueKind != JsonValueKind.Object
      || Text(element, "uri") is not { } uri
      || Text(element, "type") is not { } type
      || uri.StartsWith("spotify:local:", StringComparison.Ordinal))
    {
      return null;
    }

    var album = element.TryGetProperty("album", out var a) ? a : default;
    return new SpotifyItem
    {
      Uri = uri,
      Type = type,
      Title = Text(element, "name") ?? "",
      Subtitle = type == "playlist"
        ? Text(element.TryGetProperty("owner", out var owner) ? owner : default, "display_name")
        : ArtistNames(element),
      Album = Text(album, "name"),
      AlbumUri = Text(album, "uri") is { } albumUri && albumUri.StartsWith("spotify:album:", StringComparison.Ordinal) ? albumUri : null,
      AlbumType = Text(album, "album_type") ?? Text(element, "album_type"),
      AlbumTrackCount = Number(album, "total_tracks"),
      ImageUrl = Image(element) ?? Image(album),
      DurationMs = Number(element, "duration_ms"),
      IsExplicit = element.TryGetProperty("explicit", out var x) && x.ValueKind == JsonValueKind.True,
      TrackCount = Count(element, "items") ?? Count(element, "tracks") ?? Number(element, "total_tracks")
    };
  }

  private static int? Count(JsonElement element, string name) =>
    element.TryGetProperty(name, out var tracks) ? Number(tracks, "total") : null;

  private static string? ArtistNames(JsonElement element)
  {
    if (!element.TryGetProperty("artists", out var artists) || artists.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    var joined = string.Join(", ", artists.EnumerateArray().Select(a => Text(a, "name")).Where(n => !string.IsNullOrEmpty(n)));
    return joined.Length > 0 ? joined : null;
  }

  /// <summary>The smallest picture that still fills a card (300 px), or the largest there is.</summary>
  private static string? Image(JsonElement element)
  {
    if (element.ValueKind != JsonValueKind.Object
      || !element.TryGetProperty("images", out var images)
      || images.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    var sized = images.EnumerateArray()
      .Select(i => (Url: Text(i, "url"), Width: Number(i, "width") ?? 0))
      .Where(i => i.Url is not null)
      .ToList();
    return sized.Where(i => i.Width >= 300).OrderBy(i => i.Width).Select(i => i.Url).FirstOrDefault()
      ?? sized.OrderByDescending(i => i.Width).Select(i => i.Url).FirstOrDefault();
  }

  private static string? Text(JsonElement element, string name) =>
    element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
      ? value.GetString()
      : null;

  /// <summary>A number, or null when absent or sent as null, as playlist cover sizes are.</summary>
  private static int? Number(JsonElement element, string name) =>
    element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
    && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

  private static string Base64Url(byte[] bytes) =>
    Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

  private static string ToQuery(Dictionary<string, string> values) =>
    "?" + string.Join('&', values.Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value)}"));

  private static Dictionary<string, string> ParseQuery(string query)
  {
    var values = new Dictionary<string, string>();
    foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
      var parts = pair.Split('=', 2);
      values[Uri.UnescapeDataString(parts[0])] = parts.Length > 1 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : "";
    }

    return values;
  }

  private sealed record SignIn(string Verifier, string State, string ClientId, string RedirectUri, DateTimeOffset Expires);
}
