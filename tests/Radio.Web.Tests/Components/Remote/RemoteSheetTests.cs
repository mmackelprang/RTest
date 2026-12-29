using Bunit;
using FluentAssertions;
using Radio.Web.Components.Remote;

namespace Radio.Web.Tests.Components.Remote;

public class RemoteSheetTests : TestContext
{
  public RemoteSheetTests() => JSInterop.Mode = JSRuntimeMode.Loose;

  [Fact]
  public void OpeningAndClosing_AreLeftToTheBrowsersOwnDialog()
  {
    var sheet = RenderComponent<RemoteSheet>(p => p.Add(s => s.Title, "Input").Add(s => s.IsOpen, false).AddChildContent("<p>Hi</p>"));
    sheet.FindAll("p").Should().BeEmpty();

    sheet.SetParametersAndRender(p => p.Add(s => s.IsOpen, true));
    sheet.Find("h2").TextContent.Should().Be("Input");
    JSInterop.VerifyInvoke("radioRemote.openSheet");

    sheet.SetParametersAndRender(p => p.Add(s => s.IsOpen, false));
    JSInterop.VerifyInvoke("radioRemote.closeSheet");
    sheet.FindAll("p").Should().BeEmpty();
  }

  [Fact]
  public void ClosedByTheBrowser_TellsItsOwner()
  {
    var closed = 0;
    var sheet = RenderComponent<RemoteSheet>(p => p.Add(s => s.IsOpen, true).Add(s => s.OnClose, () => { closed++; }));

    sheet.Find("dialog").TriggerEvent("onclose", EventArgs.Empty);

    closed.Should().Be(1);
  }
}
