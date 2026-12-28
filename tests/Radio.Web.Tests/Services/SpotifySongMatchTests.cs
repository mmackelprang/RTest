using FluentAssertions;
using Radio.Core.Models.Audio;
using Radio.Web.Services;

namespace Radio.Web.Tests.Services;

/// <summary>Names as the console's history and Spotify really give them (sampled 2026-12-28).</summary>
public class SpotifySongMatchTests
{
  [Theory]
  [InlineData("Hey, Soul Sister", "Train", "Hey, Soul Sister", "Train")]
  [InlineData("The Way You Move (feat. Sleepy Brown)", "Outkast", "The Way You Move", "Outkast, Sleepy Brown")]
  [InlineData("Shattered", "Rolling Stones", "Shattered - Remastered 1994", "The Rolling Stones")]
  [InlineData("Ten Ft. Tall", "Someone", "Ten Ft Tall", "Someone")]
  [InlineData("Song [Ft. Another]", "Someone", "Song feat. Another - 2011 Remaster", "Someone")]
  [InlineData("Song", "Someone", "Song (2009 Digital Remaster)", "Someone")]
  [InlineData("Song", "Someone", "Song - Remastered Version", "Someone")]
  [InlineData("Valerie (Remix)", "Steve Winwood", "Valerie - Remix", "Steve Winwood, Tom Lord-Alge")]
  [InlineData("White Wedding (Pt.1)", "Billy Idol", "White Wedding - Pt. 1", "Billy Idol")]
  [InlineData("Mrs. Robinson", "Simon and Garfunkel", "Mrs. Robinson (2001 Remaster)", "Simon & Garfunkel")]
  [InlineData("Déjà Vu", "Beyoncé & JAY-Z", "Deja Vu", "Beyonce, JAŸ-Z")]
  [InlineData("Dont Stop Believin", "Journey", "Don't Stop Believin'", "Journey")]
  public void TheSameSong(string title, string artist, string foundTitle, string foundArtist) =>
    SpotifySongMatch.IsSame(title, artist, Song(foundTitle, foundArtist)).Should().BeTrue();

  [Theory]
  [InlineData("Valerie", "Steve Winwood", "Valerie - Remix", "Steve Winwood")]
  [InlineData("Ten Ft. Tall", "Someone", "Ten", "Someone")]
  [InlineData("Song", "Someone", "Song (Remastered Live)", "Someone")]
  [InlineData("Song", "Someone", "Song - 2011 Remaster / Live", "Someone")]
  [InlineData("Song", "Someone", "Song - 2011 Remaster - Live", "Someone")]
  [InlineData("Song", "Someone", "Song (With the Royal Philharmonic Orchestra)", "Someone")]
  [InlineData("Song", "Someone", "Song feat. Another - Live", "Someone")]
  [InlineData("Song", "Someone", "Song feat. Another (Remix)", "Someone")]
  [InlineData("I Want You to Want Me", "Cheap Trick", "I Want You to Want Me - Live at Nippon Budokan", "Cheap Trick")]
  [InlineData("Faith", "George Michael", "Faith (Karaoke Version)", "George Michael")]
  [InlineData("Jack & Diane", "John Cougar", "Jack & Diane", "John Mellencamp")]
  [InlineData("Charge It To The Game", "Avodagangg", "Charge It To The Game", "Karri")]
  [InlineData("!!!", "Someone", "???", "Someone")]
  public void AnotherVersionOrArtist_IsNot(string title, string artist, string foundTitle, string foundArtist) =>
    SpotifySongMatch.IsSame(title, artist, Song(foundTitle, foundArtist)).Should().BeFalse();

  [Theory]
  [InlineData("Faith", "George Michael", "FM / 101.5 MHz / WFJA", true)]
  [InlineData("1979", "The Smashing Pumpkins", null, true)]
  [InlineData("99", "Toto", null, true)]
  [InlineData("101.5 MHz", "Somebody", null, false)]
  [InlineData("101.5", "Somebody", null, false)]
  [InlineData("WFJA", "Somebody", "FM / 101.5 MHz / WFJA", false)]
  [InlineData("SDR Radio", "RTL-SDR", null, false)]
  [InlineData("Faith", "Radio", null, false)]
  [InlineData("Unknown", "George Michael", null, false)]
  [InlineData("Faith", "--", null, false)]
  [InlineData("Faith", " ", null, false)]
  [InlineData(null, null, null, false)]
  public void OnlyRowsNamingASong(string? title, string? artist, string? details, bool isSong) =>
    SpotifySongMatch.IsSong(title, artist, details).Should().Be(isSong);

  private static SpotifyItem Song(string title, string artist) =>
    new() { Uri = "spotify:track:x", Type = "track", Title = title, Subtitle = artist };
}
