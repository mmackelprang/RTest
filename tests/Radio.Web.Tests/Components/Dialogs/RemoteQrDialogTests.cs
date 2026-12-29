using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Radio.Web.Components.Dialogs;
using Radzen;
using Xunit;

namespace Radio.Web.Tests.Components.Dialogs;

/// <summary>UI-41: the QR code that opens the phone remote.</summary>
public class RemoteQrDialogTests : TestContext
{
  private const string Address = "http://192.168.86.50:5002/remote";
  private readonly FakeTimeProvider _time = new();

  public RemoteQrDialogTests()
  {
    Services.AddRadzenComponents();
    Services.AddSingleton<TimeProvider>(_time);
  }

  private DialogService Dialogs => Services.GetRequiredService<DialogService>();

  private IRenderedComponent<RemoteQrDialog> Render(string? address = Address) =>
    RenderComponent<RemoteQrDialog>(p => p.Add(d => d.Address, address));

  [Fact]
  public void ShowsTheCodeAndTheAddressInWords()
  {
    var cut = Render();

    Assert.Contains(Address, cut.Find(".remote-qr-address").TextContent);
    var svg = cut.Find("svg.remote-qr-code");
    Assert.Equal("img", svg.GetAttribute("role"));

    using var generator = new QRCoder.QRCodeGenerator();
    using var code = generator.CreateQrCode(Address, QRCoder.QRCodeGenerator.ECCLevel.M);
    var expected = code.ModuleMatrix.SelectMany((row, y) =>
      Enumerable.Range(0, row.Count).Where(x => row[x]).Select(x => $"M{x} {y}h1v1h-1z"));
    Assert.Equal(string.Concat(expected), cut.Find("svg.remote-qr-code path").GetAttribute("d"));
  }

  [Fact]
  public void WithNoAddress_SaysSoInsteadOfShowingACode()
  {
    var cut = Render(null);

    Assert.Empty(cut.FindAll("svg"));
    Assert.Contains("can't find its network address", cut.Markup);
  }

  [Fact]
  public async Task ClosesItselfAfterThirtySeconds_AndNotBefore()
  {
    var closed = 0;
    Dialogs.OnClose += _ => closed++;
    // Close() raises OnClose only for a dialog that is open.
    _ = Dialogs.OpenAsync<RemoteQrDialog>("test");
    var cut = Render();

    _time.Advance(TimeSpan.FromMilliseconds(29_999));
    await cut.InvokeAsync(() => { });
    Assert.Equal(0, closed);

    _time.Advance(TimeSpan.FromMilliseconds(1));
    cut.WaitForAssertion(() => Assert.Equal(1, closed));
  }

  [Fact]
  public async Task OnceClosed_TheTimerDoesNotCloseALaterDialog()
  {
    var closed = 0;
    Dialogs.OnClose += _ => closed++;
    var cut = Render();
    await cut.InvokeAsync(() => cut.Instance.Dispose());
    _ = Dialogs.OpenAsync<RemoteQrDialog>("a later dialog");

    _time.Advance(TimeSpan.FromMinutes(1));

    Assert.Equal(0, closed);
  }
}
