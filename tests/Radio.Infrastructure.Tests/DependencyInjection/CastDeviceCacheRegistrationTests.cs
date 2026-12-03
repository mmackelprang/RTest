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

  /// <summary>
  /// The end that matters: the output the container builds holds the repository singleton. This also catches
  /// a later change to the constructor's parameter type, or a second constructor, that the forward above
  /// would not (pre-merge review).
  /// </summary>
  [Fact]
  public async Task TheContainerBuiltGoogleCastOutput_HoldsTheRepositorySingleton()
  {
    var services = new ServiceCollection();
    services.AddSoundFlowAudio(new ConfigurationBuilder().Build());
    services.AddSingleton(new FingerprintDbContext(
      NullLogger<FingerprintDbContext>.Instance,
      new DatabasePathResolver(Options.Create(new DatabaseOptions()))));
    await using ServiceProvider provider = services.BuildServiceProvider();

    GoogleCastOutput output = provider.GetRequiredService<GoogleCastOutput>();

    object? cache = typeof(GoogleCastOutput)
      .GetField("_cacheRepository", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
      .GetValue(output);
    Assert.NotNull(cache);
    Assert.Same(provider.GetRequiredService<CastDeviceCacheRepository>(), cache);
  }
}
