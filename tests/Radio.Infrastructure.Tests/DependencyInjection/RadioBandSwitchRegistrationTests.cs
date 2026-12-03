using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.DependencyInjection;

namespace Radio.Infrastructure.Tests.DependencyInjection;

/// <summary>
/// ARCH-3b: the encoder selectors reach the band switch through <see cref="IRadioBandSwitch"/>, resolved
/// by a <c>Func&lt;&gt;</c> at the first band change or preset recall. <c>RotaryEncoderRegistrationTests</c>
/// cannot see a missing registration (its provider deliberately holds only the encoder registrations),
/// so without this test one would surface on the panel, at the first knob commit.
/// </summary>
public class RadioBandSwitchRegistrationTests
{
  [Fact]
  public void AddSoundFlowAudio_RegistersTheBandSwitchTheSelectorsResolve()
  {
    var services = new ServiceCollection();

    services.AddSoundFlowAudio(new ConfigurationBuilder().Build());

    ServiceDescriptor descriptor = Assert.Single(services, d => d.ServiceType == typeof(IRadioBandSwitch));
    Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    Assert.Equal(typeof(RadioBandSwitcher), descriptor.ImplementationType);
  }
}
