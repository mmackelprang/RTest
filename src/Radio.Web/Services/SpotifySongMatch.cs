using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Radio.Core.Models.Audio;

namespace Radio.Web.Services;

/// <summary>
/// Compares a song named by the console's history with songs named by Spotify. The history's names come from
/// song recognition, radio text and file tags, so spelling and additions such as "feat." differ.
/// </summary>
internal static partial class SpotifySongMatch
{
  // What PlayHistoryTracker writes when a source names no song, and what the sources call themselves.
  private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
  {
    "Unknown", "Unknown Artist", "Unknown Title", "--", "—", "No Track", "Radio", "SDR Radio", "RTL-SDR",
    "File Player", "Vinyl", "USB Input", "USB Audio", "Bluetooth", "Bluetooth Audio"
  };

  /// <summary>Whether a history row names a song, rather than a station, a frequency or a source.</summary>
  /// <param name="title">The row's title.</param>
  /// <param name="artist">The row's artist.</param>
  /// <param name="sourceDetails">For a radio row without a song: "FM / 101.5 MHz / WFJA".</param>
  public static bool IsSong(string? title, string? artist, string? sourceDetails) =>
    IsName(title) && IsName(artist)
    && !Frequency().IsMatch(title!)
    && !(sourceDetails?.Split(" / ").Contains(title!.Trim(), StringComparer.OrdinalIgnoreCase) ?? false);

  /// <summary>
  /// The console's name for a song's album, where it can be trusted to be one. On the radio that field may hold
  /// the band ("FM") instead, and the two cannot be told apart, so it is never used there.
  /// </summary>
  /// <param name="album">The album as the console has it.</param>
  /// <param name="source">The source the song played on, e.g. "Radio" or "Vinyl".</param>
  public static string? AlbumHint(string? album, string? source) =>
    IsName(album) && !Components.Shared.SourceTypeHelper.IsRadioFamily(source) ? album!.Trim() : null;

  /// <summary>
  /// Whether <paramref name="found"/> is surely the song. Another version (live, remix, karaoke) is not: its
  /// title says so, and only additions that leave the song the same are ignored.
  /// </summary>
  public static bool IsSame(string title, string artist, SpotifyItem found) =>
    Joined(title) is { Length: > 0 } wanted && wanted == Joined(found.Title)
    && Artists(artist).Overlaps(Artists(found.Subtitle ?? ""));

  // Without spaces, so that "Pt.1" is "Pt. 1".
  private static string Joined(string title) => Normalize(title).Replace(" ", "");

  internal static bool IsName(string? text) => !string.IsNullOrWhiteSpace(text) && !NotNames.Contains(text.Trim());

  private static HashSet<string> Artists(string names) => ArtistSeparator().Split(names)
    .Append(names)
    .Select(Normalize)
    .Select(n => n.StartsWith("the ", StringComparison.Ordinal) ? n[4..] : n)
    .Where(n => n.Length > 0)
    .ToHashSet();

  internal static string Normalize(string text)
  {
    text = SameSongInBrackets().Replace(text, " ");
    text = SameSongAfterDash().Replace(text, " ");
    text = Featuring().Replace(text, " ");

    var result = new StringBuilder();
    foreach (var c in text.Replace("&", " and ").Normalize(NormalizationForm.FormD))
    {
      if (char.IsLetterOrDigit(c))
      {
        result.Append(char.ToLowerInvariant(c));
      }
      else if (c is not ('\'' or '’' or '`' or '.')
        && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
        && result.Length > 0 && result[^1] != ' ')
      {
        result.Append(' ');
      }
    }

    return result.ToString().TrimEnd();
  }

  // The whole of a bracket or of what follows a dash must be one of these, so "Remastered Live" is not.
  private const string SameRecording =
    @"(?:(?:\d{4}\s+)?(?:digital(?:ly)?\s+)?remaster(?:ed)?(?:\s+version)?(?:\s+\d{4})?|radio edit|single version|album version|original version)";

  [GeneratedRegex(@"[(\[]\s*(?:(?:feat|ft|featuring)\b[^)\]]*|" + SameRecording + @"\s*)[)\]]", RegexOptions.IgnoreCase)]
  private static partial Regex SameSongInBrackets();

  [GeneratedRegex(@"\s+-\s+" + SameRecording + @"\s*(?=$|\s-\s)", RegexOptions.IgnoreCase)]
  private static partial Regex SameSongAfterDash();

  // Not a bare "ft", which is also feet. Stops before what may name another version.
  [GeneratedRegex(@"\s(?:feat\.?|featuring)\s.*?(?=$|\s-\s|[(\[])", RegexOptions.IgnoreCase)]
  private static partial Regex Featuring();

  [GeneratedRegex(@"\s*[,;/&]\s*|\s+(?:feat\.?|ft\.?|featuring|and|with|x)\s+", RegexOptions.IgnoreCase)]
  private static partial Regex ArtistSeparator();

  [GeneratedRegex(@"^\s*(?:(?:AM|FM|SW)\s*)?\d{2,5}(?:\.\d+)?\s*(?:MHz|kHz|AM|FM)\s*$|^\s*\d{2,3}\.\d+\s*$", RegexOptions.IgnoreCase)]
  private static partial Regex Frequency();
}
