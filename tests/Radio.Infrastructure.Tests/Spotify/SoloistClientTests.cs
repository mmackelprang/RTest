using Microsoft.Extensions.Logging.Abstractions;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Spotify;

namespace Radio.Infrastructure.Tests.Spotify;

public sealed class SoloistClientTests : IAsyncLifetime
{
  // Shapes from https://developer.spotify.com/documentation/soloist/reference/websocket-api
  private const string PlaybackState = """
    {"type":"playback_state","status":"playing","is_active":true,
     "item":{"uri":"spotify:track:aaa","entity_type":"track","decorations":{
       "identity":{"name":"Song"},
       "visual_identity":{"cover":[{"url":"https://i/s","size":"small"},{"url":"https://i/l","size":"large"}]},
       "parent":{"entity":{"uri":"spotify:album:bbb","entity_type":"album","decorations":{"identity":{"name":"Record"}}}},
       "creators":[{"entity":{"uri":"spotify:artist:c","decorations":{"identity":{"name":"One"}}}},
                   {"entity":{"uri":"spotify:artist:d","decorations":{"identity":{"name":"Two"}}}}],
       "playback":{"duration_ms":200000,"content_ratings":["explicit"]}}},
     "context":{"uri":"spotify:playlist:ppp","entity_type":"playlist","decorations":{"identity":{"name":"Mix"}}},
     "position":{"position_ms":1000,"timestamp_ms":1700000000000,"speed":1.0},
     "options":{"shuffle":true,"repeat":"context"}}
    """;

  private readonly FakeSoloist _soloist = new();
  private readonly TestOptions<SpotifyOptions> _options;
  private readonly SoloistClient _client;

  public SoloistClientTests()
  {
    _options = new(new SpotifyOptions { Enabled = true, PlayerUrl = _soloist.Url });
    _client = new SoloistClient(NullLogger<SoloistClient>.Instance, _options);
  }

  public Task InitializeAsync() => Task.CompletedTask;

  public async Task DisposeAsync()
  {
    await _client.StopAsync(CancellationToken.None);
    _client.Dispose();
    _soloist.Dispose();
  }

  [Fact]
  public async Task PlaybackState_IsReadWhole()
  {
    await ConnectAsync();
    await _soloist.SendAsync(PlaybackState);
    await Eventually.True(() => _client.State.Track is not null, "a track");

    var state = _client.State;
    Assert.Equal(SpotifyPlaybackStatus.Playing, state.Status);
    Assert.Equal("Song", state.Track!.Title);
    Assert.Equal("One, Two", state.Track.Subtitle);
    Assert.Equal("Record", state.Track.Album);
    Assert.Equal("spotify:album:bbb", state.Track.AlbumUri);
    Assert.Equal("https://i/l", state.Track.ImageUrl);
    Assert.True(state.Track.IsExplicit);
    Assert.Equal("https://open.spotify.com/track/aaa", state.Track.SpotifyUrl);
    Assert.Equal("Mix", state.Context!.Title);
    Assert.True(state.Shuffle);
    Assert.Equal("context", state.Repeat);
  }

  [Fact]
  public async Task LoggingIn_AsksForTheQueue_AndTheQueueIsRead()
  {
    await ConnectAsync();
    await _soloist.SendAsync("""{"type":"auth_state","logged_in":true,"is_active":false,"device_name":"Radio Console"}""");
    await Eventually.True(() => _soloist.Commands.Contains("get_queue"), "a queue request");

    await _soloist.SendAsync("""
      {"type":"queue_changed","previous":[],"upcoming":[
        {"uid":"1","source":"context","item":{"uri":"spotify:track:x","decorations":{"identity":{"name":"X"}}}},
        {"uid":"2","source":"autoplay","item":{"uri":"spotify:track:y","decorations":{"identity":{"name":"Y"}}}}]}
      """);
    await Eventually.True(() => _client.State.Upcoming.Count == 2, "the queue");
    Assert.Equal(["context", "autoplay"], _client.State.Upcoming.Select(u => u.Source));
  }

  [Fact]
  public async Task ACommand_CompletesWhenAcknowledged_AndCarriesItsFields()
  {
    await ConnectAsync();
    await _client.PlayAsync("spotify:album:abc");
    var sent = Assert.Single(_soloist.Received);
    Assert.Equal("play", sent.GetProperty("command").GetString());
    Assert.Equal("spotify:album:abc", sent.GetProperty("uri").GetString());
  }

  [Fact]
  public async Task Repeat_TurnsTheOtherModeOffFirst()
  {
    await ConnectAsync();
    await _client.SetRepeatAsync("track");
    Assert.Equal(["set_repeat_context", "set_repeat_track"], _soloist.Commands);
  }

  [Fact]
  public async Task AnError_FailsTheCommandThatWasWaiting_AndTheNextOneStillWorks()
  {
    await ConnectAsync();
    _soloist.Reply = name => name == "skip_next" ? """{"type":"error","message":"nope"}""" : null;
    var ex = await Assert.ThrowsAsync<SpotifyPlayerException>(() => _client.NextAsync());
    Assert.Contains("nope", ex.Message);
    await _client.PauseAsync();
  }

  [Fact]
  public async Task LosingTheConnection_ForgetsTheTrack_FailsTheCommand_AndReconnects()
  {
    await ConnectAsync();
    await _soloist.SendAsync(PlaybackState);
    await Eventually.True(() => _client.State.IsPlaying, "playing");
    _soloist.Reply = _ => "";
    var waiting = _client.PauseAsync();
    await Eventually.True(() => _soloist.Commands.Contains("pause"), "the command to arrive");

    await _soloist.HangUpAsync();
    var ex = await Assert.ThrowsAsync<SpotifyPlayerException>(() => waiting);
    Assert.Contains("stopped responding", ex.Message);
    await Eventually.True(() => _client.State is { IsConnected: true, Track: null }, "a new connection");
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task GoingAway_PausesWhatIsPlaying(bool turnedOff)
  {
    await ConnectAsync();
    await _soloist.SendAsync(PlaybackState);
    await Eventually.True(() => _client.State.IsPlaying, "playing");

    if (turnedOff)
    {
      _options.Set(new SpotifyOptions { Enabled = false, PlayerUrl = _soloist.Url });
    }
    else
    {
      await _client.StopAsync(CancellationToken.None);
    }

    await Eventually.True(() => !_client.State.IsConnected, "the disconnect");
    Assert.Equal("pause", _soloist.Commands.Last());
  }

  [Fact]
  public async Task TurningSpotifyOff_Disconnects()
  {
    await ConnectAsync();
    _options.Set(new SpotifyOptions { Enabled = false, PlayerUrl = _soloist.Url });
    await Eventually.True(() => !_client.State.IsConnected, "the disconnect");
    await Assert.ThrowsAsync<SpotifyPlayerException>(() => _client.PauseAsync());
  }

  [Theory]
  [InlineData("ws://127.0.0.1:9090", true)]
  [InlineData("ws://[::1]:9090", true)]
  [InlineData("ws://localhost:9090", true)]
  [InlineData("ws://192.168.86.50:9090", false)]
  [InlineData("ws://127.0.0.1.example.com:9090", false)]
  [InlineData("http://127.0.0.1:9090", false)]
  [InlineData("", false)]
  public void OnlyALoopbackPlayer_IsAccepted(string url, bool accepted) =>
    Assert.Equal(accepted, SoloistClient.ParsePlayerUrl(url) is not null);

  [Fact]
  public void Position_AdvancesWhilePlaying_AndStopsAtTheEnd()
  {
    var at = DateTimeOffset.UnixEpoch;
    var state = new SpotifyPlayerState
    {
      Status = SpotifyPlaybackStatus.Playing,
      Speed = 1,
      PositionAnchor = TimeSpan.FromSeconds(10),
      PositionAt = at,
      Track = new SpotifyItem { Uri = "spotify:track:a", Type = "track", Title = "", DurationMs = 60_000 }
    };
    Assert.Equal(15, state.PositionNow(at.AddSeconds(5)).TotalSeconds);
    Assert.Equal(60, state.PositionNow(at.AddSeconds(500)).TotalSeconds);
    Assert.Equal(10, (state with { Status = SpotifyPlaybackStatus.Paused }).PositionNow(at.AddSeconds(5)).TotalSeconds);
  }

  [Theory]
  [InlineData("""{"entity":{"uri":"spotify:album:bbb","decorations":{"identity":{"name":"Record"}}}}""", "spotify:album:bbb")]
  [InlineData("""{"entity":{"uri":"spotify:show:sss","decorations":{"identity":{"name":"Podcast"}}}}""", null)]
  [InlineData("""{"entity":{"decorations":{"identity":{"name":"Record"}}}}""", null)]
  [InlineData("""{"entity":{"uri":7}}""", null)]
  [InlineData("null", null)]
  public void ATracksAlbum_IsKeptOnlyWhenItsParentIsAnAlbum(string parent, string? albumUri)
  {
    using var json = System.Text.Json.JsonDocument.Parse(
      """{"uri":"spotify:track:aaa","decorations":{"identity":{"name":"Song"},"parent":""" + parent + "}}");
    Assert.Equal(albumUri, SoloistProtocol.ParseEntity(json.RootElement)!.AlbumUri);
  }

  private async Task ConnectAsync()
  {
    await _client.StartAsync(CancellationToken.None);
    await Eventually.True(() => _client.State.IsConnected, "the connection");
  }
}
