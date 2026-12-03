using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Radio.Core.Interfaces;
using Radio.Fingerprinting.Abstractions;
using Radio.Infrastructure.Audio;
using Radio.Infrastructure.DependencyInjection;

namespace Radio.Infrastructure.Tests.DependencyInjection;

/// <summary>
/// ARCH-4: <c>BackgroundIdentificationService</c> caches a match's cover art through
/// <see cref="ICoverArtCache"/>, resolved OPTIONALLY per identification. If nothing registers the interface it
/// gets null and keeps the CDN URL without a word, so the forward to the <see cref="AlbumArtCacheService"/>
/// singleton is pinned here.
/// </summary>
public class CoverArtCacheRegistrationTests
{
  [Fact]
  public async Task AddSoundFlowAudio_ForwardsTheCoverArtCacheToTheAlbumArtCacheSingleton()
  {
    var services = new ServiceCollection();
    services.AddSoundFlowAudio(new ConfigurationBuilder().Build());

    ServiceDescriptor descriptor = Assert.Single(services, d => d.ServiceType == typeof(ICoverArtCache));
    Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);

    await using ServiceProvider provider = services.BuildServiceProvider();
    AlbumArtCacheService cache = provider.GetRequiredService<AlbumArtCacheService>();

    // One cache, three names: the same singleton the Bluetooth source and the API's album art endpoint use.
    Assert.Same(cache, provider.GetRequiredService<ICoverArtCache>());
    Assert.Same(cache, provider.GetRequiredService<IAlbumArtCacheService>());
  }
}
