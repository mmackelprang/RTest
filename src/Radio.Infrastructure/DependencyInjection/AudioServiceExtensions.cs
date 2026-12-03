using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Interfaces.Bluetooth;
using Radio.Core.Interfaces.External;
using Radio.Core.Interfaces.Input;
using Radio.Infrastructure.Audio;
using Radio.Infrastructure.Audio.Factories;
using Radio.Fingerprinting.Abstractions;
using Radio.Fingerprinting.Services;
using Radio.Infrastructure.Audio.Fingerprinting;
using Radio.Audio.Cast;
using Radio.Infrastructure.Audio.Outputs;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.Audio.SoundFlow;
using Radio.Audio.Dsp.Visualization;
using Radio.Infrastructure.Configuration;
using Radio.Configuration.Abstractions;
using Radio.Infrastructure.Bluetooth;
using Radio.Infrastructure.External;
using Radio.Input;
using Radio.Metrics;

namespace Radio.Infrastructure.DependencyInjection;

/// <summary>
/// Extension methods for registering audio services.
/// </summary>
public static class AudioServiceExtensions
{
  /// <summary>
  /// Adds the SoundFlow audio engine and related services to the service collection.
  /// </summary>
  /// <param name="services">The service collection.</param>
  /// <param name="configuration">The configuration instance.</param>
  /// <returns>The service collection for chaining.</returns>
  public static IServiceCollection AddSoundFlowAudio(
    this IServiceCollection services,
    IConfiguration configuration)
  {
    // Bind audio engine options
    services.Configure<AudioEngineOptions>(
      configuration.GetSection(AudioEngineOptions.SectionName));

    // Bind audio preferences for startup behavior
    services.Configure<AudioPreferences>(
      configuration.GetSection(AudioPreferences.SectionName));

    // Bind FilePlayer preferences
    services.Configure<FilePlayerPreferences>(
      configuration.GetSection(FilePlayerPreferences.SectionName));

    // Bind Bluetooth options/preferences
    services.Configure<BluetoothOptions>(
      configuration.GetSection(BluetoothOptions.SectionName));
    services.Configure<BluetoothPreferences>(
      configuration.GetSection(BluetoothPreferences.SectionName));

    // Bind Device options (for Vinyl, USB, etc.)
    services.Configure<DeviceOptions>(
      configuration.GetSection(DeviceOptions.SectionName));

    // Bind Generic source preferences
    services.Configure<GenericSourcePreferences>(
      configuration.GetSection(GenericSourcePreferences.SectionName));

    // Bind Radio options
    services.Configure<RadioOptions>(
      configuration.GetSection(RadioOptions.SectionName));

    // Register the master mixer (singleton to maintain state)
    services.AddSingleton<SoundFlowMasterMixer>();
    services.AddSingleton<IMasterMixer>(sp => sp.GetRequiredService<SoundFlowMasterMixer>());

    // Register the device manager (singleton to maintain reservations)
    services.AddSingleton<SoundFlowDeviceManager>();
    services.AddSingleton<IAudioDeviceManager>(sp => sp.GetRequiredService<SoundFlowDeviceManager>());

    // Register the audio engine (singleton for single audio context)
    // Note: IMetricsCollector and IVisualizerService are optional — use explicit factory
    // since MS DI's default activation can skip optional constructor parameters.
    services.AddSingleton<SoundFlowAudioEngine>(sp =>
    {
      var logger = sp.GetRequiredService<ILogger<SoundFlowAudioEngine>>();
      var options = sp.GetRequiredService<IOptions<AudioEngineOptions>>();
      var masterMixer = sp.GetRequiredService<SoundFlowMasterMixer>();
      var deviceManager = sp.GetRequiredService<SoundFlowDeviceManager>();
      var metricsCollector = sp.GetService<IMetricsCollector>();
      var visualizerService = sp.GetService<IVisualizerService>();
      return new SoundFlowAudioEngine(logger, options, masterMixer, deviceManager, metricsCollector, visualizerService);
    });
    services.AddSingleton<IAudioEngine>(sp => sp.GetRequiredService<SoundFlowAudioEngine>());

    // Register the playback service (singleton for managing SoundFlow players)
    // Visualization is handled by the MasterMixer-level tap in SoundFlowAudioEngine
    services.AddSingleton<SoundFlowPlaybackService>(sp =>
    {
      var logger = sp.GetRequiredService<ILogger<SoundFlowPlaybackService>>();
      var audioEngine = sp.GetRequiredService<SoundFlowAudioEngine>();
      return new SoundFlowPlaybackService(logger, audioEngine);
    });

    // Bind audio options for ducking configuration
    services.Configure<AudioOptions>(
      configuration.GetSection(AudioOptions.SectionName));

    // Register the ducking service (singleton to maintain state)
    services.AddSingleton<DuckingService>();
    services.AddSingleton<IDuckingService>(sp => sp.GetRequiredService<DuckingService>());

    // Register device options resolver (reads config store, falls back to IOptionsMonitor)
    services.AddSingleton<DeviceOptionsResolver>();

    // AUD-76: one gate for the one RTL-SDR dongle, shared by RadioFactory (which hands it to
    // every SDRRadioAudioSource) and BandMapService. GetService for TimeProvider: nothing
    // registers one in production and the constructor default is TimeProvider.System.
    services.AddSingleton<SdrDeviceGate>(sp => new SdrDeviceGate(
      sp.GetService<ILogger<SdrDeviceGate>>(),
      sp.GetService<TimeProvider>()));

    // AUD-76: band map sweeps (per band since AUD-91). Singleton + AddHostedService(factory) so
    // controllers resolve the same instance the host starts. The radio source and ISleepService
    // are resolved per call through delegates: the audio manager is built lazily, and
    // ISleepService is registered by the API host after this method runs. currentTuning reads
    // the cached radio source's band and frequency; null (no radio source yet) means FM.
    services.Configure<BandMapOptions>(configuration.GetSection(BandMapOptions.SectionName));
    services.AddSingleton<BandMapService>(sp => new BandMapService(
      sp.GetRequiredService<ILogger<BandMapService>>(),
      sp.GetRequiredService<IOptionsMonitor<BandMapOptions>>(),
      new BandMapStore(
        (sp.GetService<IOptions<DatabaseOptions>>()?.Value ?? new DatabaseOptions()).RootPath,
        sp.GetRequiredService<ILogger<BandMapStore>>()),
      sp.GetRequiredService<SdrDeviceGate>(),
      () => sp.GetRequiredService<IAudioManager>().GetCachedSource(AudioSourceType.Radio) as ILiveBandSweeper,
      () => sp.GetService<ISleepService>(),
      // AUD-99: the idle sweep's device gets the same RTLSDR:HfDirectSampling decision as the radio's.
      deviceFactory: SdrHfConfiguration.IdleSweepDeviceFactory(
        () => sp.GetService<IConfiguration>() ?? configuration, sp.GetService<ILogger<BandMapService>>()),
      timeProvider: sp.GetService<TimeProvider>(),
      currentTuning: () =>
        sp.GetRequiredService<IAudioManager>().GetCachedSource(AudioSourceType.Radio) is Radio.Core.Interfaces.Audio.IRadioControl radio
          ? new BandMapTuning(radio.CurrentBand.ToString(), radio.CurrentFrequency.Hertz)
          : null,
      // AUD-103: the device the band list's receivable flag reads decides which bands can be swept.
      // Resolved per call: RadioFactory takes IScanStationMap, i.e. this service.
      receivingDevice: () => Radio.Infrastructure.Services.SdrReceivingDevice.Find(sp.GetService<IRadioFactory>()),
      // AUD-103: off SW, Discover on SW sweeps the broadcast segment nearest the SW band memory.
      // GetAsync reads the configuration store and catches its own failures.
      shortwaveMemoryHz: () => sp.GetService<IRadioBandMemory>()?.GetAsync(Radio.Core.Models.Audio.RadioBand.SW)
        .GetAwaiter().GetResult()?.Hertz));
    services.AddHostedService(sp => sp.GetRequiredService<BandMapService>());
    // AUD-100: Scan Up/Down reads and writes the same maps. RadioFactory's optional
    // IScanStationMap parameter is filled from this registration.
    services.AddSingleton<IScanStationMap>(sp => sp.GetRequiredService<BandMapService>());

    // Register radio factory (singleton for device management). Plain AddSingleton<T>: the
    // container picks the constructor and fills the optional SdrDeviceGate parameter from
    // the registration above (locked by ActiveSourceAccessorRegistrationTests).
    services.AddSingleton<RadioFactory>();
    services.AddSingleton<IRadioFactory>(sp => sp.GetRequiredService<RadioFactory>());

    // Register BlueZ mgmt monitor (singleton + hosted service for disconnect reason detection)
    services.AddSingleton<Platform.Bluetooth.BluetoothMgmtMonitor>();
    services.AddHostedService(sp => sp.GetRequiredService<Platform.Bluetooth.BluetoothMgmtMonitor>());

    // On Linux, register LinuxBluetoothService as the concrete type so the
    // BluetoothCaptureWatchdog (FM-BT-3) can resolve it to read the native
    // PipeWire OnProcess timestamp. The IBluetoothService below resolves the
    // same instance via GetService<LinuxBluetoothService>() to avoid creating
    // two competing instances of the BT service.
    if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
          System.Runtime.InteropServices.OSPlatform.Linux))
    {
      services.AddSingleton<Platform.Bluetooth.LinuxBluetoothService>(sp =>
      {
        var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
        var options = sp.GetRequiredService<IOptions<BluetoothOptions>>();
        var deviceManager = sp.GetRequiredService<IAudioDeviceManager>() as SoundFlowDeviceManager;
        var metricsCollector = sp.GetService<IMetricsCollector>();
        var playbackService = sp.GetService<Audio.SoundFlow.SoundFlowPlaybackService>();
        var mgmtMonitor = sp.GetService<Platform.Bluetooth.BluetoothMgmtMonitor>();
        return new Platform.Bluetooth.LinuxBluetoothService(
          loggerFactory.CreateLogger<Platform.Bluetooth.LinuxBluetoothService>(),
          options, deviceManager, metricsCollector, playbackService, mgmtMonitor);
      });
    }

    // Register Bluetooth service. On Linux this is always the LinuxBluetoothService
    // singleton registered above (whatever Bluetooth:Enabled says; that registration is
    // unconditional on Linux, so the factory below is never reached there). Elsewhere
    // BluetoothServiceFactory.Create decides: Null when disabled, else the platform
    // implementation the host registered as IPlatformBluetoothServiceFactory (Radio.API
    // registers Radio.Bluetooth.Windows' on its Windows TFM), else Null (ARCH-2).
    services.AddSingleton<IBluetoothService>(sp =>
    {
      var linuxService = sp.GetService<Platform.Bluetooth.LinuxBluetoothService>();
      if (linuxService != null)
      {
        return linuxService;
      }
      var logger = sp.GetRequiredService<ILoggerFactory>();
      var options = sp.GetRequiredService<IOptions<BluetoothOptions>>();
      var deviceManager = sp.GetRequiredService<IAudioDeviceManager>() as SoundFlowDeviceManager;
      var metricsCollector = sp.GetService<IMetricsCollector>();
      return Platform.Bluetooth.BluetoothServiceFactory.Create(sp, options, logger, deviceManager, metricsCollector);
    });

    // FM-BT-3 watchdog snapshot source. On Linux this resolves to the
    // LinuxBluetoothService singleton (BT enabled or not); on any other OS the
    // null fallback keeps the watchdog idle.
    services.AddSingleton<ICaptureStreamSnapshotSource>(sp =>
    {
      var linuxService = sp.GetService<Platform.Bluetooth.LinuxBluetoothService>();
      if (linuxService != null)
      {
        return linuxService;
      }
      return NullCaptureStreamSnapshotSource.Instance;
    });

    // FM-BT-3 watchdog. AddSingleton + AddHostedService(factory) so the
    // concrete type is resolvable from DI (per MEMORY "DI / Hosted Service
    // Gotchas").
    services.AddSingleton<BluetoothCaptureWatchdog>();
    services.AddHostedService(sp => sp.GetRequiredService<BluetoothCaptureWatchdog>());

    // Register album art cache service (singleton for disk-backed image cache)
    services.AddSingleton<AlbumArtCacheService>();
    services.AddSingleton<IAlbumArtCacheService>(sp => sp.GetRequiredService<AlbumArtCacheService>());
    // ARCH-4: song recognition caches Shazam cover art through its own one-method contract. It resolves it
    // optionally, so without this line identified art would silently keep its CDN URL
    // (CoverArtCacheRegistrationTests).
    services.AddSingleton<ICoverArtCache>(sp => sp.GetRequiredService<AlbumArtCacheService>());

    // Register audio source factory (encapsulates all source-creation dependencies)
    services.AddSingleton<AudioSourceFactory>();
    services.AddSingleton<IAudioSourceFactory>(sp => sp.GetRequiredService<AudioSourceFactory>());

    // Register audio preference persistence (debounced volume/source saves)
    services.AddSingleton<AudioPreferencePersistence>(sp => new AudioPreferencePersistence(
      sp.GetRequiredService<ILogger<AudioPreferencePersistence>>(),
      sp.GetRequiredService<IAudioEngine>(),
      sp.GetRequiredService<IOptionsMonitor<AudioPreferences>>(),
      sp.GetService<Radio.Configuration.Abstractions.IConfigurationManager>()));

    // Register audio manager (singleton to maintain state)
    // Use explicit factory to ensure all optional services are resolved.
    services.AddSingleton<AudioManager>(sp => new AudioManager(
      sp.GetRequiredService<ILogger<AudioManager>>(),
      sp.GetRequiredService<IAudioEngine>(),
      sp.GetRequiredService<IAudioSourceFactory>(),
      sp.GetService<BackgroundIdentificationService>(),
      sp.GetRequiredService<AudioPreferencePersistence>(),
      sp.GetRequiredService<PlayHistoryTracker>(),
      sp.GetRequiredService<SoundFlowPlaybackService>(),
      sp.GetRequiredService<IDuckingService>()));
    services.AddSingleton<IAudioManager>(sp => sp.GetRequiredService<AudioManager>());
    services.AddSingleton<IAudioSourceManager>(sp => sp.GetRequiredService<AudioManager>());
    services.AddSingleton<IAudioMixerControl>(sp => sp.GetRequiredService<AudioManager>());

    // Active-source accessor for audio sources (Func<> defers IAudioManager
    // resolution, breaking the circular dependency — same pattern as PlayHistoryTracker).
    // Sources use this to ignore TrackIdentified events broadcast while a
    // different source is active.
    services.AddSingleton<Func<IAudioSource?>>(sp => () => sp.GetRequiredService<IAudioManager>().ActiveSource);

    // Register play history tracker (Func<> defers IAudioManager resolution, breaking circular dependency)
    services.AddSingleton<PlayHistoryTracker>(sp => new PlayHistoryTracker(
      sp.GetRequiredService<ILogger<PlayHistoryTracker>>(),
      sp.GetRequiredService<IServiceScopeFactory>(),
      () => sp.GetRequiredService<IAudioManager>().ActiveSource,
      sp.GetRequiredService<IBluetoothService>(),
      sp.GetService<BackgroundIdentificationService>(),
      sp.GetService<IMetricsCollector>()));

    // AUD-78: finalize the in-flight play history entry from a hosted service's StopAsync,
    // while the container can still create a scope. The tracker's Dispose runs too late for that.
    services.AddHostedService<PlayHistoryShutdownFinalizer>();

    // Register Bluetooth auto-switch service (Func<> defers IAudioManager resolution)
    services.AddSingleton<BluetoothAutoSwitchService>(sp => new BluetoothAutoSwitchService(
      sp.GetRequiredService<ILogger<BluetoothAutoSwitchService>>(),
      sp.GetRequiredService<IBluetoothService>(),
      sp.GetRequiredService<IOptionsMonitor<BluetoothOptions>>(),
      () => sp.GetRequiredService<IAudioManager>(),
      sp.GetService<IMetricsCollector>()));

    // Register event audio source services
    services.AddEventAudioSources(configuration);

    // Register audio output services
    services.AddAudioOutputs(configuration);

    // Register visualization services
    services.AddVisualization(configuration);

    // Register announcement service (shared by phone calls + notifications)
    services.AddSingleton<AnnouncementService>();
    services.AddSingleton<IAnnouncementService>(sp => sp.GetRequiredService<AnnouncementService>());

    // ARCH-3b: the band change and saved-station tune the encoder selectors use, as a contract
    // (IRadioBandSwitch, Radio.Core) over the static RadioBandSwitch. Registered here rather than in
    // AddRotaryEncoders, which cannot name an Infrastructure type once it lives in Radio.Input; the
    // selectors resolve it through a Func<>, so RotaryEncoderRegistrationTests' minimal provider does
    // not need it. Stateless, so a singleton.
    services.AddSingleton<IRadioBandSwitch, RadioBandSwitcher>();

    // Register rotary encoder services
    services.AddRotaryEncoders(configuration);

    // Register phone call integration services
    services.AddPhoneIntegration(configuration);

    return services;
  }

  /// <summary>
  /// Adds the SoundFlow audio engine with custom options.
  /// </summary>
  /// <param name="services">The service collection.</param>
  /// <param name="configureOptions">Action to configure audio options.</param>
  /// <returns>The service collection for chaining.</returns>
  public static IServiceCollection AddSoundFlowAudio(
    this IServiceCollection services,
    Action<AudioEngineOptions> configureOptions)
  {
    // Configure options from action
    services.Configure(configureOptions);

    // Register default AudioOutputOptions so SoundFlowDeviceManager can resolve
    // IOptionsMonitor<AudioOutputOptions> (device display filtering/friendly names, runtime refresh).
    services.Configure<AudioOutputOptions>(_ => { });

    // Register the master mixer (singleton to maintain state)
    services.AddSingleton<SoundFlowMasterMixer>();
    services.AddSingleton<IMasterMixer>(sp => sp.GetRequiredService<SoundFlowMasterMixer>());

    // Register the device manager (singleton to maintain reservations)
    services.AddSingleton<SoundFlowDeviceManager>();
    services.AddSingleton<IAudioDeviceManager>(sp => sp.GetRequiredService<SoundFlowDeviceManager>());

    // Register the audio engine (singleton for single audio context)
    services.AddSingleton<SoundFlowAudioEngine>();
    services.AddSingleton<IAudioEngine>(sp => sp.GetRequiredService<SoundFlowAudioEngine>());

    return services;
  }

  /// <summary>
  /// Adds event audio source services (TTS, Audio File Events).
  /// </summary>
  /// <param name="services">The service collection.</param>
  /// <param name="configuration">The configuration instance.</param>
  /// <returns>The service collection for chaining.</returns>
  public static IServiceCollection AddEventAudioSources(
    this IServiceCollection services,
    IConfiguration configuration)
  {
    // Bind TTS options
    services.Configure<TTSOptions>(
      configuration.GetSection(TTSOptions.SectionName));

    // Bind TTS secrets (from secrets store) and resolve ${secret:...} tags
    services.Configure<TTSSecrets>(
      configuration.GetSection(TTSSecrets.SectionName));
    services.AddSecretResolution<TTSSecrets>();

    // Bind TTS preferences
    services.Configure<TTSPreferences>(
      configuration.GetSection(TTSPreferences.SectionName));

    // Bind file player options (for audio file events and file browser)
    services.Configure<FilePlayerOptions>(
      configuration.GetSection(FilePlayerOptions.SectionName));

    // Bind the notification sounds location, which is separate from the music root
    services.Configure<NotificationSoundsOptions>(
      configuration.GetSection(NotificationSoundsOptions.SectionName));

    // Register File Browser service as scoped (IAudioFileRepository is scoped)
    services.AddScoped<FileBrowser>(sp =>
    {
      var logger = sp.GetRequiredService<ILogger<FileBrowser>>();
      var options = sp.GetRequiredService<IOptionsMonitor<FilePlayerOptions>>();
      var metricsCollector = sp.GetService<IMetricsCollector>();
      var audioFileRepository = sp.GetService<IAudioFileRepository>();
      var rootDir = configuration["RootDir"] ?? Directory.GetCurrentDirectory();
      return new FileBrowser(logger, options, rootDir, metricsCollector, audioFileRepository);
    });
    services.AddScoped<IFileBrowser>(sp => sp.GetRequiredService<FileBrowser>());

    // Register TTS factory
    services.AddSingleton<TTSFactory>();
    services.AddSingleton<ITTSFactory>(sp => sp.GetRequiredService<TTSFactory>());

    // Register audio file event source factory
    services.AddSingleton<AudioFileEventSourceFactory>();

    return services;
  }

  /// <summary>
  /// Adds audio output services (Local, Google Cast, HTTP Stream).
  /// </summary>
  /// <param name="services">The service collection.</param>
  /// <param name="configuration">The configuration instance.</param>
  /// <returns>The service collection for chaining.</returns>
  public static IServiceCollection AddAudioOutputs(
    this IServiceCollection services,
    IConfiguration configuration)
  {
    // Bind audio output options
    services.Configure<AudioOutputOptions>(
      configuration.GetSection(AudioOutputOptions.SectionName));

    // Register Local Audio Output (singleton - primary output)
    services.AddSingleton<LocalAudioOutput>();
    services.AddSingleton<IAudioOutput>(sp => sp.GetRequiredService<LocalAudioOutput>());

    // Register Cast device cache repository (singleton - shares FingerprintDbContext)
    services.AddSingleton<CastDeviceCacheRepository>();
    // ARCH-3c: GoogleCastOutput takes the cache as ICastDeviceCache, an OPTIONAL constructor parameter.
    // Without this forward the container would pass null and the output would fall back to its JSON
    // file cache silently. Same singleton as above; CastDeviceCacheRegistrationTests pins it.
    services.AddSingleton<ICastDeviceCache>(sp => sp.GetRequiredService<CastDeviceCacheRepository>());

    // AUD-80: per-device Cast volume memory, persisted in the config store.
    services.AddSingleton<ICastDeviceVolumeStore>(sp => new ConfigStoreCastDeviceVolumeStore(
      sp.GetRequiredService<ILogger<ConfigStoreCastDeviceVolumeStore>>(),
      sp.GetService<Radio.Configuration.Abstractions.IConfigurationManager>()));

    // Register Google Cast Output (singleton - optional external output)
    services.AddSingleton<GoogleCastOutput>();

    // AUD-81: the console's volume and mute drive a connected Cast speaker. Needs the master
    // mixer and engine from AddSoundFlowAudio; constructed at startup by
    // AudioEngineInitializationService, since nothing else depends on it.
    services.AddSingleton<CastConsoleVolumeFollower>();

    // Register HTTP Stream Output (singleton - provides stream URL for Chromecast)
    services.AddSingleton<HttpStreamOutput>();

    return services;
  }

  /// <summary>
  /// Adds audio visualization services (Spectrum, Level Meter, Waveform).
  /// </summary>
  /// <param name="services">The service collection.</param>
  /// <param name="configuration">The configuration instance.</param>
  /// <returns>The service collection for chaining.</returns>
  public static IServiceCollection AddVisualization(
    this IServiceCollection services,
    IConfiguration configuration)
  {
    // Bind visualizer options
    services.Configure<VisualizerOptions>(
      configuration.GetSection(VisualizerOptions.SectionName));

    // Register Visualizer Service (singleton to maintain state)
    services.AddSingleton<VisualizerService>();
    services.AddSingleton<IVisualizerService>(sp => sp.GetRequiredService<VisualizerService>());

    return services;
  }

  /// <summary>
  /// Adds phone call integration services (SignalR client + contact lookup).
  /// </summary>
  public static IServiceCollection AddPhoneIntegration(
    this IServiceCollection services,
    IConfiguration configuration)
  {
    // Bind phone integration options
    services.Configure<PhoneIntegrationOptions>(
      configuration.GetSection(PhoneIntegrationOptions.SectionName));

    // Register SignalR phone call client
    services.AddSingleton<PhoneCallClient>();
    services.AddSingleton<IPhoneIntegrationService>(sp => sp.GetRequiredService<PhoneCallClient>());

    // Register contact lookup service with HttpClient
    services.AddHttpClient<PhoneContactLookupService>();

    // PBAP contact sync
    services.Configure<PbapOptions>(configuration.GetSection(PbapOptions.SectionName));

    var dbRootPath = configuration.GetValue<string>("Database:RootPath") ?? "./data";
    var pbapDbPath = Path.Combine(dbRootPath, "pbap-contacts.db");
    services.AddSingleton<IPbapContactRepository>(sp =>
    {
      var repo = new PbapContactRepository($"Data Source={pbapDbPath}");
      repo.InitializeAsync().GetAwaiter().GetResult();
      return repo;
    });

    services.AddSingleton<PbapSyncService>();
    services.AddSingleton<IPbapSyncService>(sp => sp.GetRequiredService<PbapSyncService>());
    services.AddHostedService(sp => sp.GetRequiredService<PbapSyncService>());

    return services;
  }

  // NOTE: RadioProtocol.Core has been removed and replaced by RTLSDRCore integration.
  // The AddRadioHardware method is no longer needed as RTLSDRCore provides equivalent functionality.
  // See TASK_4_2_SUMMARY.md for details on the RTLSDRCore integration.
}
