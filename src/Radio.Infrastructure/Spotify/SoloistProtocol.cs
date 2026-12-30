using System.Text.Json;
using Radio.Core.Models.Audio;

namespace Radio.Infrastructure.Spotify;

/// <summary>
/// Soloist's WebSocket messages, as documented at
/// https://developer.spotify.com/documentation/soloist/reference/websocket-api. Pure functions: a message
/// and the old state in, the new state out. Unknown messages and missing fields change nothing.
/// </summary>
internal static class SoloistProtocol
{
  /// <summary>Applies an event to <paramref name="state"/>.</summary>
  public static SpotifyPlayerState Apply(SpotifyPlayerState state, JsonElement message)
  {
    switch (Text(message, "type"))
    {
      case "auth_state":
        bool loggedIn = Flag(message, "logged_in");
        var auth = state with
        {
          IsLoggedIn = loggedIn,
          IsActiveDevice = Flag(message, "is_active"),
          DeviceName = Text(message, "device_name") ?? state.DeviceName
        };
        return loggedIn ? auth : ForgetPlayback(auth);

      case "playback_state":
        var next = state with
        {
          IsLoggedIn = true,
          Status = ParseStatus(Text(message, "status"), state.Status),
          IsActiveDevice = message.TryGetProperty("is_active", out _) ? Flag(message, "is_active") : state.IsActiveDevice,
          Track = message.TryGetProperty("item", out var item) ? ParseEntity(item) : state.Track,
          Context = message.TryGetProperty("context", out var context) ? ParseEntity(context) : state.Context
        };
        return ApplyOptions(ApplyPosition(next, message), message);

      case "track_changed":
        return state with
        {
          Track = message.TryGetProperty("item", out var changed) ? ParseEntity(changed) : null
        };

      case "playback_changed":
        return state with { Status = ParseStatus(Text(message, "status"), state.Status) };

      case "context_changed":
        return state with
        {
          Context = message.TryGetProperty("context", out var newContext) ? ParseEntity(newContext) : null
        };

      case "device_changed":
        return state with
        {
          IsActiveDevice = Flag(message, "is_active"),
          DeviceName = Text(message, "device_name") ?? state.DeviceName
        };

      case "options_changed":
        return ApplyOptions(state, message);

      case "position_sync":
        return ApplyPosition(state, message);

      case "queue_changed":
        return state with { Upcoming = ParseQueue(message) };

      default:
        return state;
    }
  }

  /// <summary>The state with everything about playback removed; connection and device kept.</summary>
  public static SpotifyPlayerState ForgetPlayback(SpotifyPlayerState state) => state with
  {
    Status = SpotifyPlaybackStatus.Idle,
    Track = null,
    Context = null,
    PositionAnchor = TimeSpan.Zero,
    Speed = 0,
    Upcoming = []
  };

  /// <summary>Reads an entity; null when it is absent or empty.</summary>
  internal static SpotifyItem? ParseEntity(JsonElement entity)
  {
    if (entity.ValueKind != JsonValueKind.Object || Text(entity, "uri") is not { Length: > 0 } uri)
    {
      return null;
    }

    var decorations = Child(entity, "decorations");
    var playback = Child(decorations, "playback");
    var parent = Child(Child(decorations, "parent"), "entity");

    return new SpotifyItem
    {
      Uri = uri,
      Type = Text(entity, "entity_type") is { Length: > 0 } type ? type : TypeFromUri(uri),
      Title = Text(Child(decorations, "identity"), "name") ?? "",
      Subtitle = Creators(decorations),
      Album = Text(Child(Child(parent, "decorations"), "identity"), "name"),
      // An episode's parent is its show.
      AlbumUri = Text(parent, "uri") is { } parentUri && parentUri.StartsWith("spotify:album:", StringComparison.Ordinal) ? parentUri : null,
      ImageUrl = Cover(decorations),
      DurationMs = Number(playback, "duration_ms"),
      IsExplicit = playback.ValueKind == JsonValueKind.Object
        && playback.TryGetProperty("content_ratings", out var ratings)
        && ratings.ValueKind == JsonValueKind.Array
        && ratings.EnumerateArray().Any(r => r.ValueKind == JsonValueKind.String && r.GetString() == "explicit")
    };
  }

  private static IReadOnlyList<SpotifyQueueEntry> ParseQueue(JsonElement message)
  {
    if (!message.TryGetProperty("upcoming", out var upcoming) || upcoming.ValueKind != JsonValueKind.Array)
    {
      return [];
    }

    var entries = new List<SpotifyQueueEntry>();
    foreach (var entry in upcoming.EnumerateArray())
    {
      if (ParseEntity(Child(entry, "item")) is { } item)
      {
        entries.Add(new SpotifyQueueEntry(item, Text(entry, "source") ?? "context"));
      }
    }

    return entries;
  }

  private static SpotifyPlayerState ApplyPosition(SpotifyPlayerState state, JsonElement message)
  {
    var position = Child(message, "position");
    if (Number(position, "position_ms") is not { } positionMs)
    {
      return state;
    }

    return state with
    {
      PositionAnchor = TimeSpan.FromMilliseconds(positionMs),
      PositionAt = Number(position, "timestamp_ms") is { } at
        ? DateTimeOffset.FromUnixTimeMilliseconds(at)
        : DateTimeOffset.UtcNow,
      Speed = position.TryGetProperty("speed", out var speed) && speed.ValueKind == JsonValueKind.Number
        ? speed.GetDouble()
        : 1
    };
  }

  private static SpotifyPlayerState ApplyOptions(SpotifyPlayerState state, JsonElement message)
  {
    var options = Child(message, "options");
    return options.ValueKind != JsonValueKind.Object
      ? state
      : state with
      {
        Shuffle = options.TryGetProperty("shuffle", out _) ? Flag(options, "shuffle") : state.Shuffle,
        Repeat = Text(options, "repeat") ?? state.Repeat
      };
  }

  private static string? Creators(JsonElement decorations)
  {
    if (decorations.ValueKind != JsonValueKind.Object
      || !decorations.TryGetProperty("creators", out var creators)
      || creators.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    var names = creators.EnumerateArray()
      .Select(c => Text(Child(Child(Child(c, "entity"), "decorations"), "identity"), "name"))
      .Where(n => !string.IsNullOrEmpty(n));
    var joined = string.Join(", ", names);
    return joined.Length > 0 ? joined : null;
  }

  private static string? Cover(JsonElement decorations)
  {
    var visual = Child(decorations, "visual_identity");
    if (visual.ValueKind != JsonValueKind.Object
      || !visual.TryGetProperty("cover", out var covers)
      || covers.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    return covers.EnumerateArray()
      .Where(c => !string.IsNullOrEmpty(Text(c, "url")))
      .OrderBy(c => Text(c, "size") switch { "large" => 0, "xlarge" => 1, "default" => 2, _ => 3 })
      .Select(c => Text(c, "url"))
      .FirstOrDefault();
  }

  private static SpotifyPlaybackStatus ParseStatus(string? status, SpotifyPlaybackStatus fallback) => status switch
  {
    "playing" => SpotifyPlaybackStatus.Playing,
    "paused" => SpotifyPlaybackStatus.Paused,
    "buffering" => SpotifyPlaybackStatus.Buffering,
    "idle" => SpotifyPlaybackStatus.Idle,
    _ => fallback
  };

  private static string TypeFromUri(string uri) => uri.Split(':') is { Length: >= 3 } parts ? parts[1] : "unknown";

  private static JsonElement Child(JsonElement element, string name) =>
    element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var child) ? child : default;

  private static string? Text(JsonElement element, string name) =>
    Child(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

  private static bool Flag(JsonElement element, string name) =>
    Child(element, name).ValueKind == JsonValueKind.True;

  private static long? Number(JsonElement element, string name) =>
    Child(element, name) is { ValueKind: JsonValueKind.Number } value ? (long)value.GetDouble() : null;
}
