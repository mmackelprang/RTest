using Radio.Web.Formatting;
using Radio.Web.Models;

namespace Radio.Web.Services.Remote;

/// <summary>What the phone calls things.</summary>
internal static class RemoteNames
{
  /// <summary>An input, by its type. The API's own names describe the hardware ("SDR Radio (RTL-SDR)").</summary>
  public static string Input(string? type) => type switch
  {
    "FilePlayer" => "File player",
    null or "" or "None" => "Nothing",
    _ => DisplayNames.Source(new AudioSourceDto { Type = type })
  };

  /// <summary>The song playing, each part null when the source names none.</summary>
  public static (string? Title, string? Artist) Song(NowPlayingDto? playing)
  {
    if (playing is null)
    {
      return (null, null);
    }

    var (title, artist) = DisplayNames.Track(playing);
    return (SpotifySongMatch.IsName(title) ? title : null, SpotifySongMatch.IsName(artist) ? artist : null);
  }
}
