using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Radio.Web.Services.Remote;

/// <summary>
/// Leaves a phone remote's page out of <see cref="AttendedPlaybackCircuitHandler"/>'s count. That count stops
/// a voicemail when the last page that could be attending it goes. A phone has no control over a voicemail and
/// may be left open for hours, so counting it would keep the voicemail playing after the kiosk reloads.
/// </summary>
/// <remarks>
/// One per circuit: the phone's layout and the framework must get the same instance, because the layout marks
/// it and the framework tells it when that circuit closes. It knows its own circuit only by being scoped to
/// it, so the shared handler still never looks at which circuit is which (ADR-029 §7.4).
/// </remarks>
public sealed class RemoteCircuitMarker(AttendedPlaybackCircuitHandler attended) : CircuitHandler
{
  private int _marked;

  /// <summary>Before <see cref="AttendedPlaybackCircuitHandler"/>, whose own decrement then stays matched.</summary>
  public override int Order => -1;

  /// <summary>Called by the phone's layout. Only the first call counts.</summary>
  public Task MarkAsync() =>
    Interlocked.Exchange(ref _marked, 1) == 0 ? attended.DiscountOneAsync() : Task.CompletedTask;

  /// <inheritdoc />
  public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
  {
    if (Interlocked.Exchange(ref _marked, 0) == 1)
    {
      attended.CountOneAgain();
    }

    return Task.CompletedTask;
  }
}
