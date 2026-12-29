using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Radio.Web.Models;
using Radio.Web.Services.ApiClients;
using Radio.Web.Services.Hub;
using Radio.Web.Services.Remote;
using Radio.Web.Tests.TestHelpers;
using Radzen;

namespace Radio.Web.Tests.Services.Remote;

/// <summary>A <see cref="RemoteConsole"/> over scripted API answers and a hub that never connects.</summary>
internal sealed class RemoteConsoleRig
{
  public RoutedApiHandler Api { get; } = new();
  public FakeTimeProvider Time { get; } = new();
  public NotificationService Notifications { get; } = new();
  public AudioStateHubService Hub { get; } = new(
    NullLogger<AudioStateHubService>.Instance, new ConfigurationBuilder().Build(), transport: new OfflineHubTransport());
  public RemoteConsole Console { get; }

  public RemoteConsoleRig()
  {
    Playing(new() { SourceType = "Spotify", Title = "Gold", Artist = "Spandau Ballet" });
    State();
    Source("Spotify");
    Sleeping(false);
    Console = new RemoteConsole(new AudioApiService(Client(), NullLogger<AudioApiService>.Instance),
      new SourcesApiService(Client(), NullLogger<SourcesApiService>.Instance),
      new SystemApiService(Client(), NullLogger<SystemApiService>.Instance), Hub, Notifications, Time);
  }

  /// <summary>Registers this console and everything the phone's screens ask for, all answered by <see cref="Api"/>.</summary>
  public void AddTo(IServiceCollection services)
  {
    services.AddSingleton(Console);
    services.AddSingleton(Hub);
    services.AddSingleton(Notifications);
    services.AddSingleton<TimeProvider>(Time);
    services.AddSingleton(new AudioApiService(Client(), NullLogger<AudioApiService>.Instance));
    services.AddSingleton(new RadioApiService(Client(), NullLogger<RadioApiService>.Instance));
    services.AddSingleton(new SourcesApiService(Client(), NullLogger<SourcesApiService>.Instance));
    services.AddSingleton(new FileApiService(Client(), NullLogger<FileApiService>.Instance));
    services.AddSingleton(new SpotifyApiService(Client(), NullLogger<SpotifyApiService>.Instance));
    services.AddSingleton(new PlayHistoryApiService(Client(), NullLogger<PlayHistoryApiService>.Instance));
    services.AddScoped<DialogService>();
    services.AddScoped(sp => ActivatorUtilities.CreateInstance<Radio.Web.Services.SpotifySongRadio>(sp));
    services.AddSingleton(new PlaylistApiService(Client(), NullLogger<PlaylistApiService>.Instance));
    services.AddSingleton(new DevicesApiService(Client(), NullLogger<DevicesApiService>.Instance));
  }

  public HttpClient Client() => new(Api, disposeHandler: false) { BaseAddress = new Uri(HermeticTestRig.ApiBaseUrl) };

  public void State(bool isPlaying = true, float volume = 0.4f, bool muted = false, bool canNext = true, bool canPrevious = true, string? position = null)
  {
    var state = JsonSerializer.Serialize(new PlaybackStateDto(isPlaying, !isPlaying, volume, muted, 0, position, null,
      true, true, true, false, canNext, canPrevious, true, true, true, true, false, "Off"));
    Api.Route(HttpMethod.Get, "/api/audio", HttpStatusCode.OK, state);
    Api.Route(HttpMethod.Post, "/api/audio", HttpStatusCode.OK, state);
  }

  public void Playing(NowPlayingDto song) => Api.Get("/api/audio/nowplaying", song);
  public void Source(string type) => Api.Get("/api/sources/primary", new AudioSourceDto { Id = type, Name = type, Type = type, IsRadio = type == "Radio" });
  public void Sleeping(bool asleep) => Api.Get("/api/system/sleep", new { isSleeping = asleep, wakeState = asleep ? "Asleep" : "Awake" });
  public void SpotifyStatus(bool enabled = true, bool signedIn = true) => Api.Get("/api/spotify/status", new SpotifyStatusDto
  {
    Enabled = enabled, SignedIn = signedIn, PlayerConnected = true, PlayerLoggedIn = true, DeviceName = "Radio Console"
  });

  public void Silent() => Api.Route(HttpMethod.Get, "/api/sources/primary", HttpStatusCode.BadGateway, null);
  public int Count(HttpMethod method, string path) => Api.Requests.Count(r => r.Method == method && r.Path == path);

  public static async Task Until(Func<bool> condition)
  {
    for (var i = 0; i < 500 && !condition(); i++)
    {
      await Task.Delay(10);
    }

    Assert.True(condition(), "never happened");
  }
}
