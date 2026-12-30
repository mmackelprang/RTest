using FluentAssertions;
using Radio.Core.Interfaces;
using Radio.Core.Models.Audio;
using Radio.Web.Services;

namespace Radio.Web.Tests.Services;

/// <summary>Which album a song is on, from one search that lists the song several times.</summary>
public class SpotifyAlbumMatchTests
{
  private static SpotifyItem Track(string title, string artist, string? album, string? albumId, string? type = "album", int? tracks = 10) => new()
  {
    Uri = $"spotify:track:{title}-{albumId}",
    Type = "track",
    Title = title,
    Subtitle = artist,
    Album = album,
    AlbumUri = albumId is null ? null : $"spotify:album:{albumId}",
    AlbumType = type,
    AlbumTrackCount = tracks
  };

  private static SpotifySearchResults Found(params SpotifyItem[] tracks) => new(null, tracks, [], [], []);

  private static SpotifyAlbumMatch.Choice Choose(string? hint, params SpotifyItem[] tracks) =>
    SpotifyAlbumMatch.Choose("Faith", "George Michael", hint, Found(tracks));

  [Fact]
  public void OneAlbum_IsClear_AndCarriesWhatTheTrackSaidOfIt()
  {
    var choice = Choose(null, Track("Faith", "George Michael", "Faith", "a") with { ImageUrl = "cover" });

    choice.HasTheSong.Should().BeTrue();
    choice.Clear.Should().BeEquivalentTo(new SpotifyItem
    {
      Uri = "spotify:album:a", Type = "album", Title = "Faith", Subtitle = "George Michael", ImageUrl = "cover", AlbumType = "album", TrackCount = 10
    });
  }

  [Fact]
  public void TheAlbum_IsClear_OverItsSingle_AndOverCompilations_WhateverSpotifysOrder()
  {
    var choice = Choose(null,
      Track("Faith", "George Michael", "Faith", "single", "single", 1),
      Track("Faith", "George Michael", "Now 10", "now", "compilation", 40),
      Track("Faith", "George Michael", "Faith EP", "ep", "single", 4),
      Track("Faith", "George Michael", "Faith", "a"));

    choice.Clear!.Uri.Should().Be("spotify:album:a");
    choice.Albums.Select(a => a.Uri).Should().Equal(
      "spotify:album:a", "spotify:album:ep", "spotify:album:now", "spotify:album:single");
  }

  [Fact]
  public void TwoAlbums_AreNotClear_AndBothAreOffered()
  {
    var choice = Choose(null,
      Track("Faith", "George Michael", "Faith", "a"),
      Track("Faith", "George Michael", "Ladies & Gentlemen", "b"));

    choice.Clear.Should().BeNull();
    choice.HasTheSong.Should().BeTrue();
    choice.Albums.Should().HaveCount(2);
  }

  [Theory]
  [InlineData("Ladies and Gentlemen", "spotify:album:b")]
  [InlineData("ladies & gentlemen (Remastered)", "spotify:album:b")]
  [InlineData("Now 10", "spotify:album:now")]
  [InlineData("Some Other Record", null)]
  [InlineData("--", null)]
  [InlineData("", null)]
  public void TheConsolesOwnNameForTheAlbum_Decides_OnlyWhenItNamesOneFound(string hint, string? clear) =>
    (Choose(hint,
      Track("Faith", "George Michael", "Faith", "a"),
      Track("Faith", "George Michael", "Ladies & Gentlemen", "b"),
      Track("Faith", "George Michael", "Now 10", "now", "compilation", 40)).Clear?.Uri).Should().Be(clear);

  [Fact]
  public void ASingleNamedAfterItsSong_IsNotTakenOnTheConsolesWord_WhileAnAlbumHasTheSong()
  {
    var single = Track("Faith", "George Michael", "Faith", "single", "single", 1);

    Choose("Faith", single, Track("Faith", "George Michael", "Ladies & Gentlemen", "b"), Track("Faith", "George Michael", "Older", "c"))
      .Clear.Should().BeNull("two albums have it, and the name only matches the single");
    Choose("Faith", single, Track("Faith", "George Michael", "Faith", "single2", "single", 1) with { Album = "Faith (Live)" })
      .Clear!.Uri.Should().Be("spotify:album:single", "nothing fuller has the song");
  }

  [Fact]
  public void AlbumsNamedInSignsOnly_AreNotTakenForOneAnother()
  {
    var choice = SpotifyAlbumMatch.Choose("Shivers", "Ed Sheeran", null, Found(
      Track("Shivers", "Ed Sheeran", "=", "equals"), Track("Shivers", "Ed Sheeran", "÷", "divide")));

    choice.Albums.Should().HaveCount(2);
    choice.Clear.Should().BeNull();
  }

  [Fact]
  public void TheSameAlbumListedTwice_IsOneAlbum()
  {
    var choice = Choose(null,
      Track("Faith", "George Michael", "Faith", "a"),
      Track("Faith - Remastered", "George Michael", "Faith (Remastered)", "a2"),
      Track("Faith", "George Michael", "Faith", "a"));

    choice.Clear!.Uri.Should().Be("spotify:album:a");
    choice.Albums.Should().HaveCount(1);
  }

  [Fact]
  public void OnlyCompilations_OrOnlyASingle_AreClearWhenThereIsOne()
  {
    Choose(null, Track("Faith", "George Michael", "Now 10", "now", "compilation", 40)).Clear!.Uri.Should().Be("spotify:album:now");
    Choose(null,
      Track("Faith", "George Michael", "Now 10", "now", "compilation", 40),
      Track("Faith", "George Michael", "Hits of 1987", "hits", "compilation", 30)).Clear.Should().BeNull();

    var single = Choose(null, Track("Faith", "George Michael", "Faith", "single", "single", 1)).Clear!;
    SpotifyAlbumMatch.IsOneSong(single).Should().BeTrue();
  }

  [Fact]
  public void AKindSpotifyDoesNotName_CountsAsAnAlbum()
  {
    var choice = Choose(null,
      Track("Faith", "George Michael", "Now 10", "now", "compilation", null),
      Track("Faith", "George Michael", "Faith", "a", null, null));

    choice.Clear!.Uri.Should().Be("spotify:album:a");
    SpotifyAlbumMatch.IsOneSong(choice.Clear).Should().BeFalse();
  }

  [Fact]
  public void WithoutTheSong_NothingIsClear_AndTheAlbumsOfSongsLikeItAreOffered()
  {
    var choice = Choose("Faith",
      Track("Faith - Live", "George Michael", "Live in London", "live"),
      Track("Faith", "Someone Else", "Faith", "other"));

    choice.Clear.Should().BeNull();
    choice.HasTheSong.Should().BeFalse();
    choice.Albums.Select(a => a.Uri).Should().Equal("spotify:album:live", "spotify:album:other");
  }

  [Fact]
  public void ATrackWithoutItsAlbumsUri_TakesItFromTheAlbumsOfTheSameSearch_OrIsLeftOut()
  {
    var album = new SpotifyItem { Uri = "spotify:album:a", Type = "album", Title = "Faith (Remastered)", Subtitle = "George Michael", TrackCount = 10 };
    var artist = new SpotifyItem { Uri = "spotify:artist:x", Type = "artist", Title = "Faith" };
    var found = new SpotifySearchResults(null,
      [Track("Faith", "George Michael", "Faith", null), Track("Faith", "George Michael", "Unlisted", null), Track("Faith", "George Michael", null, "nameless")],
      [artist, album], [], []);

    var choice = SpotifyAlbumMatch.Choose("Faith", "George Michael", null, found);

    choice.Clear.Should().BeSameAs(album);
    choice.Albums.Should().HaveCount(1);
  }

  [Fact]
  public void NothingFound_OffersNothing() =>
    Choose(null).Should().BeEquivalentTo(new SpotifyAlbumMatch.Choice(null, [], false));

  [Theory]
  [InlineData("album", 12, "12 songs")]
  [InlineData("single", 1, "Single · 1 song")]
  [InlineData("single", 4, "Single or EP · 4 songs")]
  [InlineData("compilation", null, "Compilation")]
  [InlineData(null, null, null)]
  public void AnAlbum_IsDescribedByKindAndLength(string? type, int? tracks, string? text) =>
    SpotifyAlbumMatch.Describe(new SpotifyItem { Uri = "spotify:album:a", Type = "album", Title = "x", AlbumType = type, TrackCount = tracks })
      .Should().Be(text);

  [Theory]
  [InlineData("Faith", "Vinyl", "Faith")]
  [InlineData(" Faith ", "Bluetooth", "Faith")]
  [InlineData("FM", "Radio", null)]
  [InlineData("Faith", "Radio", null)]
  [InlineData("--", "Vinyl", null)]
  [InlineData(null, "Vinyl", null)]
  [InlineData("Faith", null, "Faith")]
  public void TheConsolesAlbumName_IsNeverTakenFromTheRadio(string? album, string? source, string? hint) =>
    SpotifySongMatch.AlbumHint(album, source).Should().Be(hint);
}
