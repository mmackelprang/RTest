using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Radio.Web.Tests.TestHelpers;

namespace Radio.Web.Tests.Configuration;

/// <summary>
/// The phone page and the console's pages come from one <c>App.razor</c> but need opposite page shells: the
/// console's is a fixed 1920 x 720 panel that dims and sleeps itself, which a phone must never do.
/// Driven through the real pipeline, because the choice is made from the request's path.
/// </summary>
public class RemoteShellPipelineTests(RadioWebFactory factory) : IClassFixture<RadioWebFactory>
{
  private readonly HttpClient _client = factory.CreateClient();

  [Fact]
  public async Task Remote_IsAPhonePage()
  {
    var html = await _client.GetStringAsync("/remote");

    html.Should().Contain("width=device-width, initial-scale=1").And.Contain("css/remote.css")
      .And.Contain("remote.webmanifest").And.Contain("js/remote.js").And.Contain("class=\"rm\"");
    html.Should().NotContain("width=1920").And.NotContain("user-scalable=no")
      .And.NotContain("idle-dimmer.js").And.NotContain("virtual-keyboard");
  }

  [Theory]
  [InlineData("/")]
  [InlineData("/history")]
  [InlineData("/sleep")]
  public async Task ConsolePages_KeepTheirShell(string path)
  {
    var html = await _client.GetStringAsync(path);

    html.Should().Contain("width=1920, height=720").And.Contain("js/idle-dimmer.js")
      .And.Contain("js/virtual-keyboard.js").And.Contain("retryIntervalMilliseconds: 2000");
    html.Should().NotContain("remote.css").And.NotContain("js/remote.js").And.NotContain("class=\"rm\"");
  }

  [Fact]
  public async Task Manifest_OpensTheRemote_AndItsIconsExist()
  {
    var response = await _client.GetAsync("/remote.webmanifest");
    response.EnsureSuccessStatusCode();
    response.Content.Headers.ContentType?.MediaType.Should().Be("application/manifest+json");
    var manifest = await response.Content.ReadFromJsonAsync<JsonElement>();

    manifest.GetProperty("name").GetString().Should().Be("Console Remote");
    manifest.GetProperty("start_url").GetString().Should().Be("/remote");
    manifest.GetProperty("scope").GetString().Should().Be("/remote");
    manifest.GetProperty("display").GetString().Should().Be("standalone");
    var icons = manifest.GetProperty("icons").EnumerateArray().Select(i => i.GetProperty("src").GetString()!).ToList();
    icons.Should().HaveCount(2);
    foreach (var icon in icons)
    {
      (await _client.GetAsync(icon)).Content.Headers.ContentType?.MediaType.Should().Be("image/png");
    }
  }
}
