using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Radio.API.Models;
using Radio.API.Tests.TestSupport;

namespace Radio.API.Tests.Controllers;

/// <summary>The Spotify endpoints on a console where nothing is set up, and the source list with it on.</summary>
public class SpotifyControllerTests(CustomWebApplicationFactory<Program> factory)
  : IClassFixture<CustomWebApplicationFactory<Program>>
{
  private readonly HttpClient _client = factory.CreateClient();

  [Fact]
  public async Task OutOfTheBox_ItIsOff_AndTheSourcesAreAsBefore()
  {
    var status = await _client.GetFromJsonAsync<SpotifyStatusDto>("/api/spotify/status");
    var sources = await _client.GetFromJsonAsync<AvailableSourcesDto>("/api/sources");

    Assert.False(status!.Enabled);
    Assert.False(status.SignedIn);
    Assert.Contains("GenericUSB", sources!.PrimarySources);
    Assert.DoesNotContain("Spotify", sources.PrimarySources);
  }

  [Theory]
  [InlineData("true", false)]
  [InlineData("false", true)]
  public async Task TurnedOn_ItTakesTheUsbInputsPlace_UnlessToldNotTo(string replaces, bool usbListed)
  {
    using var enabled = factory.WithWebHostBuilder(b => b
      .UseSetting("Spotify:Enabled", "true")
      .UseSetting("Spotify:ReplacesUsbInput", replaces));

    var sources = await enabled.CreateClient().GetFromJsonAsync<AvailableSourcesDto>("/api/sources");

    Assert.Contains("Spotify", sources!.PrimarySources);
    Assert.Equal(usbListed, sources.PrimarySources.Contains("GenericUSB"));
  }

  [Theory]
  [InlineData("/api/spotify/library/Playlists")]
  [InlineData("/api/spotify/search?q=x")]
  public async Task WithoutASignIn_TheLibrarySaysSo(string url)
  {
    var response = await _client.GetAsync(url);
    var body = await response.Content.ReadFromJsonAsync<JsonElement>();

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.True(body.GetProperty("signInNeeded").GetBoolean());
  }

  [Theory]
  [InlineData("not a client id")]
  [InlineData("<script>")]
  public async Task AClientId_IsOnlyLettersAndDigits(string clientId)
  {
    var response = await _client.PutAsJsonAsync("/api/spotify/settings", new { clientId });

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
  }

  [Fact]
  public async Task TheSignInPage_DoesNotRepeatWhatItWasSent()
  {
    var response = await _client.GetAsync("/api/spotify/auth/callback?code=%3Cb%3Ex&state=%3Cb%3Ey");

    Assert.DoesNotContain("<b>", await response.Content.ReadAsStringAsync());
    Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
  }
}
