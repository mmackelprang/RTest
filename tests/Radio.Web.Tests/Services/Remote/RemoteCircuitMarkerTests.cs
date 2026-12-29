using FluentAssertions;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.DependencyInjection;
using Radio.Web.Services.Remote;
using Radio.Web.Tests.TestHelpers;

namespace Radio.Web.Tests.Services.Remote;

/// <summary>The arithmetic is in <c>AttendedPlaybackCircuitHandlerTests.Remote.cs</c>; this is Program.cs's part.</summary>
public class RemoteCircuitMarkerTests(RadioWebFactory factory) : IClassFixture<RadioWebFactory>
{
  [Fact]
  public void ThePageAndTheFramework_GetTheSameMarker()
  {
    using var circuit = factory.Services.CreateScope();
    using var another = factory.Services.CreateScope();

    var marker = circuit.ServiceProvider.GetRequiredService<RemoteCircuitMarker>();

    circuit.ServiceProvider.GetServices<CircuitHandler>().OfType<RemoteCircuitMarker>().Should().Equal(marker);
    another.ServiceProvider.GetRequiredService<RemoteCircuitMarker>().Should().NotBeSameAs(marker);
  }
}
