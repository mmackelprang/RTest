using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Radio.API.Services;
using Radio.API.Tests.TestSupport;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Xunit;

namespace Radio.API.Tests.Controllers;

/// <summary>
/// UI-40: <c>POST /api/files/play-folder</c> and <c>POST /api/playlists/{id}/play</c> through the real routes. Only
/// the player is a stand-in, so nothing reaches a sound device.
/// </summary>
public sealed class FilesControllerPlayFolderTests : IClassFixture<CustomWebApplicationFactory<Program>>, IDisposable
{
  private readonly string _root = Path.Combine(Path.GetTempPath(), $"play-folder-{Guid.NewGuid():N}");
  private readonly string _media;
  private readonly RecordingPlayer _player = new();
  private readonly HttpClient _client;
  private readonly IServiceProvider _services;

  public FilesControllerPlayFolderTests(CustomWebApplicationFactory<Program> factory)
  {
    _media = Path.Combine(_root, "media");
    Directory.CreateDirectory(_media);
    var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
    {
      services.PostConfigure<FilePlayerOptions>(o => o.RootDirectory = _media);
      services.AddSingleton<IFileListPlayer>(_player);
    }));
    _client = host.CreateClient();
    _services = host.Services;
  }

  public void Dispose()
  {
    _client.Dispose();
    Directory.Delete(_root, recursive: true);
  }

  [Fact]
  public async Task AFolderNamed_RockAndRoll_Hash1_IsPlayed()
  {
    const string album = "Rock & Roll #1 (100%) – Été";
    string first = Song($"{album}/01 - a.mp3");
    string second = Song($"{album}/02 - b & c #2.mp3");
    Song($"{album}/Bonus/03 - not this.mp3");

    HttpResponseMessage response = await _client.PostAsJsonAsync("/api/files/play-folder",
      new { path = Path.Combine(_media, album), startPath = second, shuffle = false });

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal([first, second], _player.Paths);
    Assert.Equal(1, _player.Start);
    Assert.Equal(2, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("playing").GetInt32());
  }

  [Fact]
  public async Task AStartSongThatHasGone_StartsAtTheNextOne()
  {
    Song("Album/1.mp3");
    Song("Album/3.mp3");

    await _client.PostAsJsonAsync("/api/files/play-folder",
      new { path = "Album", startPath = Path.Combine(_media, "Album", "2.mp3"), shuffle = false });

    Assert.Equal(1, _player.Start);
  }

  [Fact]
  public async Task AFolderOutsideTheMusic_Is400()
  {
    string outside = Path.Combine(_root, "outside");
    Directory.CreateDirectory(outside);

    HttpResponseMessage response = await _client.PostAsJsonAsync("/api/files/play-folder", new { path = outside, shuffle = false });

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Null(_player.Paths);
  }

  [Fact]
  public async Task AFolderThatHasGone_Is404()
  {
    HttpResponseMessage response = await _client.PostAsJsonAsync("/api/files/play-folder",
      new { path = Path.Combine(_media, "gone"), shuffle = false });

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  [Fact]
  public async Task APlaylist_PlaysInItsOwnOrder_FromTheSongAskedFor()
  {
    string id = await SavePlaylistAsync("/music/b.mp3", "/music/a.mp3");

    HttpResponseMessage response = await _client.PostAsJsonAsync($"/api/playlists/{id}/play", new { startIndex = 1, shuffle = true });

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal(["/music/b.mp3", "/music/a.mp3"], _player.Paths);
    Assert.Equal(1, _player.Start);
    Assert.True(_player.Shuffle);
  }

  [Fact]
  public async Task NoFilesLeft_Is409_WithAMessage()
  {
    _player.Result = new FileListPlayResult(0, 1);
    string id = await SavePlaylistAsync("/music/gone.mp3");

    HttpResponseMessage response = await _client.PostAsJsonAsync($"/api/playlists/{id}/play", new { startIndex = 0, shuffle = false });

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Equal("None of these files can be found.",
      (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
  }

  [Fact]
  public async Task AnUnknownPlaylist_Is404()
  {
    HttpResponseMessage response = await _client.PostAsJsonAsync("/api/playlists/none/play", new { startIndex = 0, shuffle = false });

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  private async Task<string> SavePlaylistAsync(params string[] paths)
  {
    using IServiceScope scope = _services.CreateScope();
    var repository = scope.ServiceProvider.GetRequiredService<IPlaylistRepository>();
    Playlist saved = await repository.CreateAsync("Test", null,
      paths.Select((p, i) => new PlaylistItem { Id = Guid.NewGuid().ToString("N"), PlaylistId = "", Position = i, FilePath = p }).ToList());
    return saved.Id;
  }

  private string Song(string relative)
  {
    string path = Path.GetFullPath(Path.Combine(_media, relative));
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, "test");
    return path;
  }

  private sealed class RecordingPlayer : IFileListPlayer
  {
    public IReadOnlyList<string>? Paths { get; private set; }
    public int Start { get; private set; }
    public bool Shuffle { get; private set; }
    public FileListPlayResult? Result { get; set; }

    public Task<FileListPlayResult> PlayAsync(IReadOnlyList<string> paths, int startIndex, bool shuffle, CancellationToken ct = default)
    {
      (Paths, Start, Shuffle) = (paths, startIndex, shuffle);
      return Task.FromResult(Result ?? new FileListPlayResult(paths.Count, 0));
    }
  }
}
