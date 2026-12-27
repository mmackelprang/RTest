using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Radio.Core.Interfaces;
using Radio.Core.Models.Audio;
using Radio.Web.Models;

namespace Radio.Web.Services.ApiClients;

/// <summary>API client for /api/spotify. Nothing throws: failures come back as a message to show.</summary>
public class SpotifyApiService
{
  private const string Unreachable = "The console's audio service isn't answering.";

  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
  {
    Converters = { new JsonStringEnumConverter() }
  };

  private readonly HttpClient _httpClient;
  private readonly ILogger<SpotifyApiService> _logger;

  public SpotifyApiService(HttpClient httpClient, ILogger<SpotifyApiService> logger)
  {
    _httpClient = httpClient;
    _logger = logger;
  }

  public Task<SpotifyResult<SpotifyStatusDto>> GetStatusAsync(CancellationToken ct = default) =>
    GetAsync<SpotifyStatusDto>("status", ct);

  public Task<SpotifyResult<SpotifyPlayerState>> GetPlayerAsync(CancellationToken ct = default) =>
    GetAsync<SpotifyPlayerState>("player", ct);

  public Task<SpotifyResult<SpotifyItemPage>> GetListAsync(SpotifyList list, int offset = 0, CancellationToken ct = default) =>
    GetAsync<SpotifyItemPage>($"library/{list}?offset={offset}", ct);

  public Task<SpotifyResult<SpotifyItemPage>> GetContentsAsync(string uri, int offset = 0, CancellationToken ct = default) =>
    GetAsync<SpotifyItemPage>($"contents?uri={Uri.EscapeDataString(uri)}&offset={offset}", ct);

  public Task<SpotifyResult<SpotifySearchResults>> SearchAsync(string query, CancellationToken ct = default) =>
    GetAsync<SpotifySearchResults>($"search?q={Uri.EscapeDataString(query)}", ct);

  public Task<SpotifyResult<List<SpotifyItem>>> GetStationsAsync(CancellationToken ct = default) =>
    GetAsync<List<SpotifyItem>>("stations", ct);

  public Task<SpotifyResult<bool>> PlayAsync(SpotifyPlayRequest request, CancellationToken ct = default) =>
    SendAsync(HttpMethod.Post, "play", request, ct);

  public Task<SpotifyResult<bool>> AddToQueueAsync(string uri, CancellationToken ct = default) =>
    SendAsync(HttpMethod.Post, "queue", new { uri }, ct);

  public Task<SpotifyResult<bool>> SetStationAsync(string uri, bool saved, CancellationToken ct = default) => saved
    ? SendAsync(HttpMethod.Post, "stations", new { uri }, ct)
    : SendAsync(HttpMethod.Delete, $"stations?uri={Uri.EscapeDataString(uri)}", null, ct);

  public Task<SpotifyResult<bool>> SaveSettingsAsync(
    bool? enabled = null, string? clientId = null, bool? replacesUsbInput = null, bool? autoSwitchOnPlay = null, CancellationToken ct = default) =>
    SendAsync(HttpMethod.Put, "settings", new { enabled, clientId, replacesUsbInput, autoSwitchOnPlay }, ct);

  public async Task<SpotifyResult<string>> StartSignInAsync(CancellationToken ct = default)
  {
    var result = await RequestAsync<JsonElement>(HttpMethod.Post, "auth/start", null, ct);
    return new(result.Ok ? result.Value.GetProperty("url").GetString() : null, result.Error, result.SignInNeeded);
  }

  public Task<SpotifyResult<bool>> CompleteSignInAsync(string url, CancellationToken ct = default) =>
    SendAsync(HttpMethod.Post, "auth/complete", new { url }, ct);

  public Task<SpotifyResult<bool>> DisconnectAsync(CancellationToken ct = default) =>
    SendAsync(HttpMethod.Post, "auth/disconnect", null, ct);

  private Task<SpotifyResult<T>> GetAsync<T>(string path, CancellationToken ct) => RequestAsync<T>(HttpMethod.Get, path, null, ct);

  private async Task<SpotifyResult<bool>> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
  {
    var result = await RequestAsync<object>(method, path, body, ct);
    return new(result.Ok, result.Error, result.SignInNeeded);
  }

  private async Task<SpotifyResult<T>> RequestAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
  {
    try
    {
      using var request = new HttpRequestMessage(method, $"/api/spotify/{path}");
      if (body is not null)
      {
        request.Content = JsonContent.Create(body);
      }

      using var response = await _httpClient.SendAsync(request, ct);
      if (response.StatusCode == HttpStatusCode.NoContent)
      {
        return new(default);
      }

      if (response.IsSuccessStatusCode)
      {
        return new(await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct));
      }

      if (response.StatusCode == HttpStatusCode.Conflict)
      {
        var error = await response.Content.ReadFromJsonAsync<ErrorBody>(JsonOptions, ct);
        return new(default, error?.Error ?? Unreachable, error?.SignInNeeded ?? false);
      }

      _logger.LogWarning("Spotify request {Path} failed: {Status}", path.Split('?')[0], (int)response.StatusCode);
      return new(default, "Something went wrong. Try again.");
    }
    catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
    {
      _logger.LogWarning(ex, "Spotify request {Path} failed", path.Split('?')[0]);
      return new(default, Unreachable);
    }
  }

  private sealed record ErrorBody(string Error, bool SignInNeeded);
}
