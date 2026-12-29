using Radio.Web.Models;

namespace Radio.Web.Services.Remote;

/// <summary>Somewhere the Music tab can go into: a folder, an album, a playlist. Compared by identity.</summary>
public abstract class RemotePlace(string title)
{
  public string Title { get; } = title;
}

/// <summary>The places opened on the Music tab, outermost first, so that Back goes up one.</summary>
public sealed class RemoteTrail
{
  private readonly List<RemotePlace> _places = [];

  public IReadOnlyList<RemotePlace> Places => _places;

  /// <summary>Raised when a place is opened or left.</summary>
  public event Action? Changed;

  public void Open(RemotePlace place)
  {
    _places.Add(place);
    Changed?.Invoke();
  }

  public void Back()
  {
    if (_places.Count > 0)
    {
      _places.RemoveAt(_places.Count - 1);
      Changed?.Invoke();
    }
  }
}

/// <summary>A folder of the owner's own music.</summary>
public sealed class RemoteFolderPlace(string title, string path) : RemotePlace(title)
{
  public string Path { get; } = path;
}

/// <summary>A saved playlist of the owner's own files.</summary>
public sealed class RemotePlaylistPlace(PlaylistSummaryDto playlist) : RemotePlace(playlist.Name)
{
  public PlaylistSummaryDto Playlist { get; } = playlist;
}
