using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Radio.Web.Services.ApiClients;

/// <summary>Sends a "play this" request and reads the server's own reason when it refuses (UI-40).</summary>
internal static class PlayRequest
{
  public static async Task<(bool Ok, string? Error)> SendAsync(
    HttpClient http, string url, object body, ILogger logger, CancellationToken ct)
  {
    try
    {
      using HttpResponseMessage response = await http.PostAsJsonAsync(url, body, ct);
      if (response.IsSuccessStatusCode)
      {
        return (true, null);
      }

      logger.LogWarning("Play request {Url} was refused: {Status}", url, (int)response.StatusCode);
      string text = await response.Content.ReadAsStringAsync(ct);
      return (false, ReadError(text));
    }
    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
    {
      logger.LogError(ex, "Play request {Url} failed", url);
      return (false, null);
    }
  }

  private static string? ReadError(string text)
  {
    try
    {
      using JsonDocument json = JsonDocument.Parse(text);
      return json.RootElement.ValueKind == JsonValueKind.Object
        && json.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String
        ? error.GetString() : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }
}
