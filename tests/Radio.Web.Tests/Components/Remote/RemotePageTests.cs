using Bunit;
using FluentAssertions;
using Radio.Web.Components.Pages;

namespace Radio.Web.Tests.Components.Remote;

/// <summary>The phone page's frame: three tabs, opening on what is playing.</summary>
public class RemotePageTests : TestContext
{
  public RemotePageTests() => JSInterop.Mode = JSRuntimeMode.Loose;

  [Fact]
  public void OpensOnPlaying_WithThreeTabs()
  {
    var page = RenderComponent<RemotePage>();
    var tabs = page.FindAll("nav.rm-tabs button");

    page.FindAll("nav.rm-tabs button > span").Select(t => t.TextContent).Should().Equal("Playing", "Music", "History");
    tabs.Select(t => t.GetAttribute("aria-current")).Should().Equal("page", null, null);
  }

  [Fact]
  public void TappingATab_ShowsIt()
  {
    var page = RenderComponent<RemotePage>();

    page.FindAll("nav.rm-tabs button")[2].Click();

    page.FindAll("nav.rm-tabs button")[2].GetAttribute("aria-current").Should().Be("page");
    page.Find("main").GetAttribute("aria-label").Should().Be("History");
  }

  [Fact]
  public void ItAnswersThePhonesPing() => RenderComponent<RemotePage>().Instance.Ping().Should().BeTrue();
}
