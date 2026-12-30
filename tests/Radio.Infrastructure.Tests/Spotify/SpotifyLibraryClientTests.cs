using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Radio.Configuration.Abstractions;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Infrastructure.Spotify;

namespace Radio.Infrastructure.Tests.Spotify;

public sealed class SpotifyLibraryClientTests : IDisposable
{
  private const string Track = """
    {"type":"track","uri":"spotify:track:t1","name":"Song","duration_ms":1000,"explicit":true,
     "artists":[{"name":"One"},{"name":"Two"}],
     "album":{"name":"Record","images":[{"url":"big","width":640},{"url":"mid","width":300},{"url":"tiny","width":64}]}}
    """;

  private readonly FakeSpotify _spotify = new();
  private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch.AddYears(56));
  private readonly Dictionary<string, string> _secrets = [];
  private readonly SpotifyLibraryClient _client;

  public SpotifyLibraryClientTests()
  {
    var factory = new Mock<IHttpClientFactory>();
    factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_spotify, disposeHandler: false));
    var secrets = new Mock<ISecretsProvider>();
    secrets.Setup(s => s.GetSecretAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync((string tag, CancellationToken _) => _secrets.GetValueOrDefault(tag));
    secrets.Setup(s => s.SetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .Callback((string tag, string value, CancellationToken _) => _secrets[tag] = value)
      .ReturnsAsync((string tag, string _, CancellationToken _) => tag);
    secrets.Setup(s => s.DeleteSecretAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync((string tag, CancellationToken _) => _secrets.Remove(tag));
    _client = new SpotifyLibraryClient(
      NullLogger<SpotifyLibraryClient>.Instance, factory.Object,
      new TestOptions<SpotifyOptions>(new SpotifyOptions { ClientId = "client" }), secrets.Object, _time);
  }

  public void Dispose() => _client.Dispose();

  [Fact]
  public async Task SignIn_ExchangesTheCode_WithTheVerifierTheChallengeCameFrom()
  {
    var query = System.Web.HttpUtility.ParseQueryString(new Uri(_client.BeginSignIn()).Query);
    Assert.Equal("S256", query["code_challenge_method"]);
    Assert.Equal("http://127.0.0.1:5000/api/spotify/auth/callback", query["redirect_uri"]);

    await _client.CompleteSignInAsync(new Uri($"http://127.0.0.1:5000/x?code=abc&state={query["state"]}"));

    var form = System.Web.HttpUtility.ParseQueryString(Assert.Single(_spotify.Requests).Body);
    var hash = System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!));
    Assert.Equal(query["code_challenge"], Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
    Assert.Equal("abc", form["code"]);
    Assert.True(await _client.IsSignedInAsync());
  }

  [Fact]
  public async Task SignIn_RefusesAnotherState_AndWorksOnlyOnce()
  {
    var state = System.Web.HttpUtility.ParseQueryString(new Uri(_client.BeginSignIn()).Query)["state"];
    await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.CompleteSignInAsync(new Uri("http://127.0.0.1/?code=abc&state=other")));
    await _client.CompleteSignInAsync(new Uri($"http://127.0.0.1/?code=abc&state={state}"));
    await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.CompleteSignInAsync(new Uri($"http://127.0.0.1/?code=abc&state={state}")));
  }

  [Fact]
  public async Task SignIn_Expires()
  {
    var state = System.Web.HttpUtility.ParseQueryString(new Uri(_client.BeginSignIn()).Query)["state"];
    _time.Advance(TimeSpan.FromMinutes(11));
    await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.CompleteSignInAsync(new Uri($"http://127.0.0.1/?code=abc&state={state}")));
  }

  [Theory]
  [InlineData("item")]
  [InlineData("track")]
  public async Task PlaylistContents_AreRead_WithEitherName_SkippingWhatCannotBePlayed(string name)
  {
    SignIn();
    _spotify.Json("playlists/p1/items", $$$"""
      {"total":60,"next":"https://more","items":[{"{{{name}}}":{{{Track}}}},{"{{{name}}}":null},
        {"{{{name}}}":{"type":"track","uri":"spotify:local:a:b:c:1","name":"file"}}]}
      """);
    var page = await _client.GetContentsAsync("spotify:playlist:p1", 0);
    var track = Assert.Single(page.Items);
    Assert.Equal(("Song", "One, Two", "Record", "mid", true), (track.Title, track.Subtitle, track.Album, track.ImageUrl, track.IsExplicit));
    Assert.Equal(60, page.Total);
    // Counted in what Spotify sent, not in what was kept, or the next page would overlap.
    Assert.Equal(3, page.NextOffset);
  }

  [Fact]
  public async Task Search_ReadsEverySection()
  {
    SignIn();
    _spotify.Json("search", $$$"""
      {"tracks":{"items":[{{{Track}}}]},"best_match":{"items":[{{{Track}}}]},"artists":{"items":[]},
       "playlists":{"items":[null,{"type":"playlist","uri":"spotify:playlist:p","name":"Mix","owner":{"display_name":"Me"},"images":[{"url":"cover","width":null,"height":null}],"items":{"total":12}}]}}
      """);
    var found = await _client.SearchAsync(" blue & green ");
    Assert.Contains("q=blue%20%26%20green&", _spotify.Requests[^1].Url);
    Assert.Equal("Song", found.Best!.Title);
    Assert.Empty(found.Albums);
    Assert.Equal(("Me", 12, "cover"), (found.Playlists.Single().Subtitle, found.Playlists.Single().TrackCount, found.Playlists.Single().ImageUrl));
  }

  [Fact]
  public async Task History_KeepsEveryPlayAndItsTime_WhereRecentDoesNot_AndStoresNothing()
  {
    SignIn();
    _spotify.Json("me/player/recently-played", $$$"""
      {"items":[{"track":{{{Track}}},"played_at":"2026-12-28T15:04:05.123Z"},{"track":null,"played_at":"2026-12-28T15:01:00Z"},
        {"track":{{{Track}}},"played_at":"2026-12-28T14:00:00Z"},{"track":{{{Track}}}}]}
      """);

    var history = await _client.GetListAsync(SpotifyList.History, 0);
    var recent = await _client.GetListAsync(SpotifyList.Recent, 0);

    Assert.Equal(
      [new DateTimeOffset(2026, 12, 28, 15, 4, 5, 123, TimeSpan.Zero), new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.Zero), null],
      history.Items.Select(i => i.PlayedAt));
    Assert.Null(Assert.Single(recent.Items).PlayedAt);
    Assert.Equal(1, _spotify.Count("recently-played"));
    // The sign-in is the only thing this client ever writes down.
    Assert.Equal([SpotifyLibraryClient.RefreshTokenTag], _secrets.Keys);
  }

  [Fact]
  public async Task Lists_AreCachedBriefly_AndNotAfterSigningOut()
  {
    SignIn();
    _spotify.Json("me/playlists", """{"total":0,"items":[]}""");
    await _client.GetListAsync(SpotifyList.Playlists, 0);
    await _client.GetListAsync(SpotifyList.Playlists, 0);
    Assert.Equal(1, _spotify.Count("me/playlists"));

    _time.Advance(TimeSpan.FromMinutes(6));
    await _client.GetListAsync(SpotifyList.Playlists, 0);
    Assert.Equal(2, _spotify.Count("me/playlists"));

    await _client.SignOutAsync();
    Assert.Empty(_secrets);
    var ex = await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.GetListAsync(SpotifyList.Playlists, 0));
    Assert.True(ex.SignInNeeded);
  }

  [Fact]
  public async Task ARejectedToken_IsRenewedOnce()
  {
    SignIn();
    var calls = 0;
    _spotify.On("me/albums", _ => ++calls == 1 ? Reply(HttpStatusCode.Unauthorized) : Reply(HttpStatusCode.OK, """{"items":[]}"""));
    await _client.GetListAsync(SpotifyList.Albums, 0);
    Assert.Equal(2, _spotify.Count("api/token"));
  }

  [Theory]
  [InlineData("invalid_grant", false, true)]
  [InlineData("invalid_client", true, false)]
  public async Task ARefusedRefresh_ForgetsTheSignIn_OnlyWhenTheSignInIsTheProblem(string error, bool kept, bool signInNeeded)
  {
    SignIn();
    _spotify.On("api/token", _ => Reply(HttpStatusCode.BadRequest, $$$"""{"error":"{{{error}}}"}"""));
    var ex = await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.GetListAsync(SpotifyList.Albums, 0));
    Assert.Equal(signInNeeded, ex.SignInNeeded);
    Assert.Equal(kept, await _client.IsSignedInAsync());
  }

  [Theory]
  [InlineData("QUOTA_EXCEEDED", 59, 61)]
  [InlineData("RATE_LIMITED", 0, 1)]
  public async Task WhenLimited_NothingIsSent_UntilTheWaitIsOver(string reason, int stillBlockedMinutes, int openMinutes)
  {
    SignIn();
    _spotify.On("me/albums", _ =>
    {
      var reply = Reply(HttpStatusCode.TooManyRequests, $$$"""{"error":{"reason":"{{{reason}}}"}}""");
      reply.Headers.RetryAfter = new(TimeSpan.FromSeconds(20));
      return reply;
    });
    await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.GetListAsync(SpotifyList.Albums, 0));
    _time.Advance(TimeSpan.FromMinutes(stillBlockedMinutes));
    await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.GetListAsync(SpotifyList.Albums, 0));
    Assert.Equal(1, _spotify.Count("me/albums"));

    _time.Advance(TimeSpan.FromMinutes(openMinutes - stillBlockedMinutes));
    await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.GetListAsync(SpotifyList.Albums, 0));
    Assert.Equal(2, _spotify.Count("me/albums"));
  }

  [Fact]
  public async Task PlayingFromATrack_NamesTheDeviceAndTheTrack()
  {
    SignIn();
    _spotify.Json("me/player/devices", """{"devices":[{"id":"phone","name":"Phone"},{"id":"dev1","name":"Radio Console"}]}""");
    _spotify.On("me/player/play", _ => Reply(HttpStatusCode.NoContent));
    await _client.PlayContextAsync("spotify:playlist:p", "spotify:track:t", "Radio Console");
    var sent = _spotify.Requests[^1];
    Assert.EndsWith("me/player/play?device_id=dev1", sent.Url);
    Assert.Equal("""{"context_uri":"spotify:playlist:p","offset":{"uri":"spotify:track:t"}}""", sent.Body);
    await Assert.ThrowsAsync<SpotifyLibraryException>(() => _client.PlayContextAsync("spotify:playlist:p", null, "Other"));
  }

  [Theory]
  [InlineData("spotify:track:a/../../me")]
  [InlineData("spotify:track:")]
  [InlineData("spotify:station:track:a")]
  [InlineData("https://open.spotify.com/track/a")]
  public void AnythingButAPlainSpotifyUri_IsRefused(string uri) =>
    Assert.Throws<SpotifyLibraryException>(() => SpotifyLibraryClient.SplitUri(uri));

  private void SignIn() => _secrets[SpotifyLibraryClient.RefreshTokenTag] = "refresh";

  private static HttpResponseMessage Reply(HttpStatusCode status, string body = "") =>
    new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

  [Theory]
  [InlineData("""{"name":"Record","uri":"spotify:album:a1","album_type":"single","total_tracks":1}""", "spotify:album:a1", "single", 1)]
  [InlineData("""{"name":"Record","uri":"spotify:album:a1"}""", "spotify:album:a1", null, null)]
  [InlineData("""{"name":"Record"}""", null, null, null)]
  [InlineData("""{"name":"Record","uri":"spotify:show:s1","total_tracks":null}""", null, null, null)]
  [InlineData("null", null, null, null)]
  public void ATracksAlbum_IsReadAsFarAsSpotifyGivesIt(string album, string? uri, string? type, int? tracks)
  {
    using var json = System.Text.Json.JsonDocument.Parse(
      """{"type":"track","uri":"spotify:track:t1","name":"Song","album":""" + album + "}");
    var track = SpotifyLibraryClient.ReadItem(json.RootElement)!;
    Assert.Equal((uri, type, tracks), (track.AlbumUri, track.AlbumType, track.AlbumTrackCount));
  }

  [Fact]
  public void AnAlbum_SaysWhatKindItIs()
  {
    using var json = System.Text.Json.JsonDocument.Parse(
      """{"type":"album","uri":"spotify:album:a1","name":"Hits","album_type":"compilation","total_tracks":20}""");
    var album = SpotifyLibraryClient.ReadItem(json.RootElement)!;
    Assert.Equal(("compilation", 20, null), (album.AlbumType, album.TrackCount, album.AlbumUri));
  }

  private sealed class FakeSpotify : HttpMessageHandler
  {
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new()
    {
      ["api/token"] = _ => Reply(HttpStatusCode.OK, """{"access_token":"access","expires_in":3600,"refresh_token":"next"}""")
    };

    public List<(string Url, string Body)> Requests { get; } = [];

    public void Json(string path, string body) => On(path, _ => Reply(HttpStatusCode.OK, body));

    public void On(string path, Func<HttpRequestMessage, HttpResponseMessage> reply) => _routes[path] = reply;

    public int Count(string path) => Requests.Count(r => r.Url.Contains(path));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      var url = request.RequestUri!.AbsoluteUri;
      Requests.Add((url, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
      return _routes.First(r => url.Contains(r.Key)).Value(request);
    }
  }
}
