using System.Globalization;

namespace Radio.Web.Services.Remote;

/// <summary>Puts a day's name above each day's songs. Days and times are the console's own.</summary>
internal static class RemoteDays
{
  /// <summary><paramref name="songs"/>, newest first, with a line naming the day before each day's first.</summary>
  public static IReadOnlyList<(string? Day, T? Song)> Group<T>(IEnumerable<T> songs, Func<T, DateTime> playedAt, TimeProvider time)
    where T : class
  {
    var lines = new List<(string?, T?)>();
    DateTime? day = null;
    foreach (var song in songs)
    {
      var on = Local(playedAt(song), time).Date;
      if (on != day)
      {
        day = on;
        lines.Add((Name(on, time.GetLocalNow().Date), null));
      }

      lines.Add((null, song));
    }

    return lines;
  }

  public static string Clock(DateTime playedAt, TimeProvider time) =>
    Local(playedAt, time).ToString("h:mm tt", CultureInfo.InvariantCulture);

  private static string Name(DateTime day, DateTime today) => (today - day).Days switch
  {
    0 => "Today",
    1 => "Yesterday",
    _ => day.ToString(day.Year == today.Year ? "dddd, MMMM d" : "dddd, MMMM d, yyyy", CultureInfo.InvariantCulture)
  };

  private static DateTime Local(DateTime playedAt, TimeProvider time) =>
    TimeZoneInfo.ConvertTimeFromUtc(playedAt.ToUniversalTime(), time.LocalTimeZone);
}
