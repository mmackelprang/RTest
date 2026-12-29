using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Radio.Web.Components.Pages;
using Radio.Web.Services.ApiClients;
using Radio.Web.Tests.Services.Remote;
using Radio.Web.Tests.TestHelpers;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>The phone page's frame: three tabs, the volume under all of them, and the console's own troubles.</summary>
public class RemotePageTests : TestContext
{
  private readonly RemoteConsoleRig _rig = new();

  public RemotePageTests()
  {
    JSInterop.Mode = JSRuntimeMode.Loose;
    Services.AddSingleton<TimeProvider>(_rig.Time);
    Services.AddSingleton(_rig.Console);
    Services.AddSingleton(new AudioApiService(_rig.Client(), NullLogger<AudioApiService>.Instance));
  }

  private IRenderedComponent<RemotePage> Page()
  {
    var page = RenderComponent<RemotePage>();
    page.WaitForAssertion(() => _rig.Count(HttpMethod.Get, "/api/sources/primary").Should().BePositive());
    return page;
  }

  [Fact]
  public void OpensOnPlaying_WithThreeTabs()
  {
    var page = Page();
    var tabs = page.FindAll("nav.rm-tabs button");

    page.FindAll("nav.rm-tabs button > span").Select(t => t.TextContent).Should().Equal("Playing", "Music", "History");
    tabs.Select(t => t.GetAttribute("aria-current")).Should().Equal("page", null, null);
  }

  [Fact]
  public void TappingATab_ShowsIt_WithTheVolumeStillThere()
  {
    var page = Page();

    page.FindAll("nav.rm-tabs button")[2].Click();

    page.FindAll("nav.rm-tabs button")[2].GetAttribute("aria-current").Should().Be("page");
    page.Find("main").GetAttribute("aria-label").Should().Be("History");
    page.FindAll(".rm-volume").Should().ContainSingle();
  }

  [Fact]
  public void MovingTheVolume_TellsTheConsole()
  {
    var page = Page();
    page.WaitForAssertion(() => page.Find("input[type=range]").GetAttribute("value").Should().Be("40"));

    page.Find("input[type=range]").Input("63");

    page.WaitForAssertion(() => _rig.Count(HttpMethod.Post, "/api/audio/volume/0.63").Should().Be(1));
  }

  [Fact]
  public void WhenTheConsoleCantBeReached_ItSaysSo_AndNothingCanBeTouched()
  {
    _rig.Silent();

    var page = Page();

    page.WaitForAssertion(() => page.Find("[role=alert]").TextContent.Should().Contain("Can't reach the console. Trying again…"));
    page.Find("input[type=range]").HasAttribute("disabled").Should().BeTrue();
    page.Find(".rm-volume button").HasAttribute("disabled").Should().BeTrue();
  }

  [Fact]
  public void WhenTheConsoleIsAsleep_ItOffersToWakeIt()
  {
    _rig.Sleeping(true);
    _rig.Api.Post("/api/system/sleep");
    var page = Page();
    page.WaitForAssertion(() => page.Markup.Should().Contain("The console is asleep"));
    page.Find("input[type=range]").HasAttribute("disabled").Should().BeTrue();
    _rig.Sleeping(false);

    page.FindAll("button").Single(b => b.TextContent == "Wake").Click();

    page.WaitForAssertion(() => page.Markup.Should().NotContain("The console is asleep"));
    _rig.Api.Requests.Single(r => r.Method == HttpMethod.Post).Body.Should().Contain("false");
  }

  [Fact]
  public void ItAnswersThePhonesPing() => RenderComponent<RemotePage>().Instance.Ping().Should().BeTrue();
}
