using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Infrastructure.Audio.Fingerprinting.Data;
using Radio.Audio.Cast;
using Radio.Infrastructure.Audio.Outputs;
using Radio.Infrastructure.DependencyInjection;

namespace Radio.Infrastructure.Tests.DependencyInjection;

/// <summary>
/// ARCH-3c: <c>GoogleCastOutput</c> takes its device cache as an OPTIONAL <see cref="ICastDeviceCache"/>
/// constructor parameter. If nothing registers the interface, the container passes null and the output
/// falls back to its JSON file without a word, so the forward to the <see cref="CastDeviceCacheRepository"/>
/// singleton is pinned here.
/// </summary>
public class CastDeviceCacheRegistrationTests
{
  [Fact]
  public void AddSoundFlowAudio_ForwardsTheCastDeviceCacheToTheRepositorySingleton()
  {
    var services = new ServiceCollection();
    services.AddSoundFlowAudio(new ConfigurationBuilder().Build());

    ServiceDescriptor descriptor = Assert.Single(services, d => d.ServiceType == typeof(ICastDeviceCache));
    Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);

    // FingerprintDbContext is registered by the host's fingerprinting extension, not by AddSoundFlowAudio.
    // Its constructor only stores its arguments, and nothing here opens the database.
    services.AddSingleton(new FingerprintDbContext(
      NullLogger<FingerprintDbContext>.Instance,
      new DatabasePathResolver(Options.Create(new DatabaseOptions()))));
    using ServiceProvider provider = services.BuildServiceProvider();

    Assert.Same(provider.GetRequiredService<CastDeviceCacheRepository>(), provider.GetRequiredService<ICastDeviceCache>());
  }
}
