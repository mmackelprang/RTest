using Bunit;
using FluentAssertions;
using Radio.Web.Components.Pages;
using Radio.Web.Models;
using Radio.Web.Tests.Services.Remote;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>UI-40: the owner's own music on the phone, through the whole page: playlists, folders, songs, Back.</summary>
public class RemoteMyMusicTests : TestContext
{
  private const string Tracks = "/api/files/folder-tracks";
  private readonly RemoteConsoleRig _rig = new();

  public RemoteMyMusicTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    LastHalf("files");
    _rig.AddTo(Services);
    _rig.Api.Get("/api/playlists", new[] { new PlaylistSummaryDto { Id = "p1", Name = "Sunday", ItemCount = 2 } });
    Folders("ABBA", "Björk", "Mötley Crüe");
  }

  [Fact]
  public void OpensOnTheHalfUsedLast()
  {
    var page = Music();

    Half(page, "My music").GetAttribute("aria-pressed").Should().Be("true");

    Half(page, "Spotify").Click();
    Half(page, "Spotify").GetAttribute("aria-pressed").Should().Be("true");
    JSInterop.VerifyInvoke("radioRemote.setPreference").Arguments.Should().Equal("music-half", "spotify");
  }

  [Fact]
  public void PlaylistsFirst_ThenArtistFolders()
  {
    var page = Music();

    page.WaitForAssertion(() => Rows(page).Should().Equal("Sunday", "ABBA", "Björk", "Mötley Crüe"));
  }

  [Theory]
  [InlineData("bjork", "Björk")]
  [InlineData("MOTLEY", "Mötley Crüe")]
  public void FindAnArtist_FiltersTheLoadedNames_IgnoringCaseAndAccents(string typed, string found)
  {
    var page = Music();
    page.WaitForAssertion(() => Rows(page).Should().HaveCount(4));
    var asked = _rig.Api.Requests.Count;

    page.Find("input[type=search]").Input(typed);

    Rows(page).Should().Equal(found);
    _rig.Api.Requests.Should().HaveCount(asked);
  }

  [Fact]
  public void NoneFound_SaysSo()
  {
    var page = Music();
    page.WaitForAssertion(() => Rows(page).Should().HaveCount(4));

    page.Find("input[type=search]").Input("zzz");

    page.Markup.Should().Contain("No artist matches “zzz”.");
  }

  [Fact]
  public void TappingASong_PlaysItsAlbumFromThere()
  {
    Songs("/music/ABBA/01 - Waterloo.mp3", "/music/ABBA/02 - S.O.S.mp3");
    _rig.Api.Post("/api/files/play-folder");
    var page = Open("ABBA");
    page.WaitForAssertion(() => Rows(page).Should().Equal("01 - Waterloo", "02 - S.O.S"));

    Row(page, "02 - S.O.S").Click();

    page.WaitForAssertion(() => Said().Should().Equal("Playing 02 - S.O.S."));
    Body("/api/files/play-folder").Should().Contain("\"path\":\"ABBA\"").And.Contain("02 - S.O.S.mp3").And.Contain("\"shuffle\":false");
  }

  [Fact]
  public void TappingASongInAPlaylist_StartsAtItsPlace()
  {
    _rig.Api.Get("/api/playlists/p1", new PlaylistDetailDto
    {
      Id = "p1", Name = "Sunday",
      Items = [new() { FilePath = "/m/a.mp3", Title = "Gold", Artist = "Spandau Ballet" }, new() { FilePath = "/m/True.mp3" }]
    });
    _rig.Api.Post("/api/playlists/p1/play");
    var page = Open("Sunday");
    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold", "True"));

    Row(page, "True").Click();

    page.WaitForAssertion(() => Said().Should().Equal("Playing True."));
    Body("/api/playlists/p1/play").Should().Contain("\"startIndex\":1");
  }

  [Theory]
  [InlineData("Play", "Playing ABBA.", "false")]
  [InlineData("Shuffle", "Shuffling ABBA.", "true")]
  public void PlayAndShuffle_SayWhatStarted_AndStayPut(string button, string said, string shuffle)
  {
    Songs("/music/ABBA/1.mp3");
    _rig.Api.Post("/api/files/play-folder");
    var page = Open("ABBA");
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());

    Button(page, button).Click();

    page.WaitForAssertion(() => Said().Should().Equal(said));
    Body("/api/files/play-folder").Should().Contain($"\"shuffle\":{shuffle}");
    page.Find(".rm-level:not([hidden]) .rm-top h1").TextContent.Should().Be("ABBA");
  }

  [Fact]
  public void WhenNoFileCanBeFound_ItSaysWhatTheConsoleSaid()
  {
    Songs("/music/ABBA/1.mp3");
    _rig.Api.Route(HttpMethod.Post, "/api/files/play-folder", System.Net.HttpStatusCode.Conflict, "{\"error\":\"None of these files can be found.\"}");
    var page = Open("ABBA");
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());

    Button(page, "Play").Click();

    page.WaitForAssertion(() => Said().Should().Equal("None of these files can be found."));
  }

  [Fact]
  public async Task QuickTaps_PlayOnce()
  {
    Songs("/music/ABBA/1.mp3");
    _rig.Api.Post("/api/files/play-folder");
    var answer = _rig.Api.Hold(HttpMethod.Post, "/api/files/play-folder");
    var page = Open("ABBA");
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());

    var play = Button(page, "Play");
    var first = play.ClickAsync(new());
    var second = play.ClickAsync(new());
    answer.SetResult();
    await Task.WhenAll(first, second);

    _rig.Count(HttpMethod.Post, "/api/files/play-folder").Should().Be(1);
    Said().Should().Equal("Playing ABBA.");
  }

  [Fact]
  public void AFolderWithSongsAndFolders_ShowsBoth()
  {
    _rig.Api.Get(Tracks, new FolderTracksDto { Paths = ["/music/ABBA/1 - Loose.mp3"], SubfolderCount = 1 });
    var page = Open("ABBA", beforeTap: () => Folders("ABBA/Gold"));

    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold", "1 - Loose"));
  }

  [Fact]
  public void AFolderThatCantBeRead_SaysSo_AndCanBeTriedAgain()
  {
    _rig.Api.Route(HttpMethod.Get, Tracks, System.Net.HttpStatusCode.NotFound, "{\"error\":\"Folder not found\"}");
    var page = Open("ABBA");
    page.WaitForAssertion(() => page.Markup.Should().Contain("Folder not found"));
    Songs("/music/ABBA/1.mp3");

    Button(page, "Try again").Click();

    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());
  }

  [Fact]
  public async Task BackGoesUpOneFolder()
  {
    _rig.Api.Get(Tracks, new FolderTracksDto { SubfolderCount = 1 });
    var page = Open("ABBA", beforeTap: () => Folders("ABBA/Gold"));
    page.WaitForAssertion(() => Rows(page).Should().Equal("Gold"));
    Songs("/music/ABBA/Gold/1.mp3");
    Row(page, "Gold").Click();
    page.WaitForAssertion(() => page.Find(".rm-level:not([hidden]) .rm-top h1").TextContent.Should().Be("Gold"));
    JSInterop.Invocations["radioRemote.setDepth"].Last().Arguments.Should().Equal(2);

    page.Find("[aria-label=Back]").Click();
    page.Find(".rm-level:not([hidden]) .rm-top h1").TextContent.Should().Be("ABBA");
    Rows(page).Should().Equal("Gold");

    await page.InvokeAsync(page.Instance.Back); // the phone's own Back
    page.FindAll(".rm-top").Should().BeEmpty();
    Rows(page).Should().Contain("ABBA");
    JSInterop.Invocations["radioRemote.setDepth"].Last().Arguments.Should().Equal(0);
  }

  [Fact]
  public void LookingAtPlaying_AndComingBack_KeepsThePlace()
  {
    Songs("/music/ABBA/1.mp3");
    var page = Open("ABBA");
    page.WaitForAssertion(() => Rows(page).Should().ContainSingle());

    Tab(page, "Playing").Click();
    JSInterop.Invocations["radioRemote.setDepth"].Last().Arguments.Should().Equal(0);
    Tab(page, "Music").Click();

    page.Find(".rm-level:not([hidden]) .rm-top h1").TextContent.Should().Be("ABBA");
    JSInterop.Invocations["radioRemote.setDepth"].Last().Arguments.Should().Equal(1);
  }

  private void LastHalf(string half) =>
    JSInterop.Setup<string?>("radioRemote.getPreference", "music-half").SetResult(half);

  private void Folders(params string[] paths) =>
    _rig.Api.Get("/api/files", new FileListDto("/", paths.Select(p => new FileItemDto(p.Split('/')[^1], p, true, null, null, null, null)).ToList()));

  private void Songs(params string[] paths) => _rig.Api.Get(Tracks, new FolderTracksDto { Paths = [.. paths] });

  private IRenderedComponent<RemotePage> Music()
  {
    var page = RenderComponent<RemotePage>();
    page.WaitForAssertion(() => _rig.Console.CanControl.Should().BeTrue());
    Tab(page, "Music").Click();
    return page;
  }

  private IRenderedComponent<RemotePage> Open(string name, Action? beforeTap = null)
  {
    var page = Music();
    page.WaitForAssertion(() => Rows(page).Should().Contain(name));
    beforeTap?.Invoke();
    Row(page, name).Click();
    return page;
  }

  private static AngleSharp.Dom.IElement Tab(IRenderedFragment page, string name) =>
    page.FindAll("nav.rm-tabs button").Single(b => b.QuerySelector("span")!.TextContent == name);

  private static AngleSharp.Dom.IElement Half(IRenderedFragment page, string name) =>
    page.FindAll(".rm-halves button").Single(b => b.TextContent == name);

  private static AngleSharp.Dom.IElement Button(IRenderedFragment page, string name) =>
    page.FindAll(".rm-level:not([hidden]) .rm-start button, .rm-level:not([hidden]) .rm-again").Single(b => b.TextContent.EndsWith(name));

  private static IEnumerable<string> Rows(IRenderedFragment page) =>
    page.FindAll(".rm-level:not([hidden]) .rm-row .rm-row-name").Select(r => r.TextContent);

  private static AngleSharp.Dom.IElement Row(IRenderedFragment page, string name) =>
    page.FindAll(".rm-level:not([hidden]) .rm-row").Single(r => r.QuerySelector(".rm-row-name")!.TextContent == name);

  private IEnumerable<string> Said() => _rig.Notifications.Messages.Select(m => m.Detail);
  private string Body(string path) => _rig.Api.Requests.Last(r => r.Method == HttpMethod.Post && r.Path == path).Body!;
}
