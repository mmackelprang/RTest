using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Sources.Primary;
using Radio.Infrastructure.DependencyInjection;

namespace Radio.Infrastructure.Tests.DependencyInjection;

/// <summary>
/// The Spotify source learns that an announcement is speaking through an OPTIONAL constructor parameter. If
/// the container stopped supplying it, music started during an announcement would silently not be held.
/// </summary>
public class SpotifyAnnouncementRegistrationTests
{
  [Fact]
  public async Task TheSourceTheContainerBuilds_KnowsWhenAnAnnouncementIsSpeaking()
  {
    var configuration = new ConfigurationBuilder().Build();
    var ducking = new Mock<IDuckingService>();
    var player = new Mock<ISpotifyPlayer>();
    player.Setup(p => p.State).Returns(SpotifyPlayerState.Disconnected);
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton<IConfiguration>(configuration);
    services.AddSingleton(Mock.Of<Radio.Configuration.Abstractions.IConfigurationManager>());
    services.AddSoundFlowAudio(configuration);
    services.Replace(ServiceDescriptor.Singleton(ducking.Object));
    services.Replace(ServiceDescriptor.Singleton(player.Object));
    services.Configure<SpotifyOptions>(o => o.Enabled = true);
    await using ServiceProvider provider = services.BuildServiceProvider();

    var source = Assert.IsType<SpotifyAudioSource>(provider.GetRequiredService<IAudioSourceFactory>().CreateSource(AudioSourceType.Spotify));

    Assert.False(source.IsAnnouncing);
    ducking.Setup(d => d.IsDucking).Returns(true);
    Assert.True(source.IsAnnouncing);
  }
}
