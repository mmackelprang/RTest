using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Audio.Cast;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Spotify;

namespace Radio.Infrastructure.DependencyInjection;

/// <summary>Registers the Spotify source's services. All of them idle while Spotify:Enabled is false.</summary>
public static class SpotifyServiceExtensions
{
  /// <summary>Adds the player connection, the library client and the console logic.</summary>
  public static IServiceCollection AddSpotify(this IServiceCollection services, IConfiguration configuration)
  {
    services.Configure<SpotifyOptions>(configuration.GetSection(SpotifyOptions.SectionName));

    services.AddSingleton<SoloistClient>();
    services.AddSingleton<ISpotifyPlayer>(sp => sp.GetRequiredService<SoloistClient>());

    services.AddHttpClient(SpotifyLibraryClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
    services.AddSingleton<SpotifyLibraryClient>();
    services.AddSingleton<ISpotifyLibrary>(sp => sp.GetRequiredService<SpotifyLibraryClient>());

    // Func<> defers IAudioManager, as BluetoothAutoSwitchService does.
    services.AddSingleton<SpotifyConsole>(sp => new SpotifyConsole(
      sp.GetRequiredService<ILogger<SpotifyConsole>>(),
      sp.GetRequiredService<IOptionsMonitor<SpotifyOptions>>(),
      sp.GetRequiredService<ISpotifyPlayer>(),
      sp.GetRequiredService<ISpotifyLibrary>(),
      () => sp.GetRequiredService<IAudioManager>(),
      sp.GetService<Radio.Configuration.Abstractions.IConfigurationManager>()));

    // The console subscribes before the client connects, so it sees every change.
    services.AddHostedService(sp => sp.GetRequiredService<SpotifyConsole>());
    services.AddHostedService(sp => sp.GetRequiredService<SoloistClient>());

    services.AddSingleton<IStreamGuard>(sp => new SpotifyStreamGuard(
      sp.GetRequiredService<Func<IAudioSource?>>(), sp.GetRequiredService<GoogleCastOutput>()));

    return services;
  }
}
