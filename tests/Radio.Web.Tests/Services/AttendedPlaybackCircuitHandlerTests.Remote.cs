using Radio.Web.Services.Remote;

namespace Radio.Web.Tests.Services;

/// <summary>
/// The phone remote is left open for hours and has no control over a voicemail, so it must not count as
/// somebody attending one: with it counted, reloading the kiosk would no longer stop the audio (<c>D30</c>).
/// Handlers are called in the framework's order, lowest <c>Order</c> first.
/// </summary>
public partial class AttendedPlaybackCircuitHandlerTests
{
  [Fact]
  public async Task AKioskReload_StopsAVoicemail_WithAPhoneOpen()
  {
    var rig = await RigWithLivePlaybackAsync();
    await rig.Handler.OnCircuitOpenedAsync(null!, default); // the kiosk
    await OpenPhoneAsync(rig);

    await rig.Handler.OnCircuitClosedAsync(null!, default); // the kiosk goes

    Assert.Equal("evp-live", Assert.Single(rig.Stops));
  }

  [Fact]
  public async Task APhoneClosing_StopsNothing_WhileTheKioskIsOpen()
  {
    var rig = await RigWithLivePlaybackAsync();
    await rig.Handler.OnCircuitOpenedAsync(null!, default);
    var phone = await OpenPhoneAsync(rig);

    await ClosePhoneAsync(rig, phone);

    Assert.Equal(1, rig.Handler.OpenCircuits);
    Assert.Empty(rig.Stops);
    Assert.Empty(rig.Warnings);
  }

  [Fact]
  public async Task MarkingTwice_CountsOnce()
  {
    var rig = await RigWithLivePlaybackAsync();
    await rig.Handler.OnCircuitOpenedAsync(null!, default);
    var phone = await OpenPhoneAsync(rig);

    await phone.MarkAsync();

    Assert.Equal(1, rig.Handler.OpenCircuits);
    Assert.Empty(rig.Stops);
  }

  [Fact]
  public async Task ACircuitThatIsNotAPhone_IsCountedAsBefore()
  {
    var rig = await RigWithLivePlaybackAsync();
    var unmarked = new RemoteCircuitMarker(rig.Handler);
    await rig.Handler.OnCircuitOpenedAsync(null!, default);

    await ClosePhoneAsync(rig, unmarked);

    Assert.Equal(0, rig.Handler.OpenCircuits);
    Assert.Single(rig.Stops);
  }

  private static async Task<RemoteCircuitMarker> OpenPhoneAsync(Rig rig)
  {
    var marker = new RemoteCircuitMarker(rig.Handler);
    await rig.Handler.OnCircuitOpenedAsync(null!, default);
    await marker.MarkAsync();
    return marker;
  }

  private static async Task ClosePhoneAsync(Rig rig, RemoteCircuitMarker marker)
  {
    Assert.True(marker.Order < rig.Handler.Order);
    await marker.OnCircuitClosedAsync(null!, default);
    await rig.Handler.OnCircuitClosedAsync(null!, default);
  }
}
