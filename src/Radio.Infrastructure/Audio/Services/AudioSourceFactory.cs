using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Audio.SoundFlow;
using Radio.Infrastructure.Audio.Sources.Primary;
using Radio.Infrastructure.Configuration;
using Radio.Configuration.Abstractions;
using Radio.Metrics;
using Radio.Fingerprinting.Services;
using Radio.Fingerprinting;

namespace Radio.Infrastructure.Audio.Services;

/// <summary>
/// Creates audio sources with all required dependencies.
/// Consolidates source creation logic that was spread across AudioManager.
/// </summary>
public class AudioSourceFactory : IAudioSourceFactory
{
  private readonly ILogger<AudioSourceFactory> _logger;
  private readonly ILoggerFactory _loggerFactory;
  private readonly IAudioDeviceManager _deviceManager;
  private readonly IRadioFactory _radioFactory;
  private readonly IBluetoothService _bluetoothService;
  private readonly IOptionsMonitor<BluetoothOptions> _bluetoothOptions;
  private readonly IOptionsMonitor<FilePlayerOptions> _filePlayerOptions;
  private readonly IOptionsMonitor<FilePlayerPreferences> _filePlayerPreferences;
  private readonly IOptionsMonitor<DeviceOptions> _deviceOptions;
  private readonly IOptionsMonitor<GenericSourcePreferences> _genericSourcePreferences;
  private readonly IConfiguration _configuration;
  private readonly BackgroundIdentificationService? _identificationService;
  private readonly IMetricsCollector? _metricsCollector;
  private readonly Radio.Configuration.Abstractions.IConfigurationManager? _configurationManager;
  private readonly SoundFlowPlaybackService? _playbackService;
  private readonly IServiceScopeFactory? _serviceScopeFactory;
  private readonly IAlbumArtCacheService? _albumArtCache;
  private readonly DeviceOptionsResolver? _deviceOptionsResolver;
  private readonly IOptionsMonitor<FingerprintingOptions>? _fingerprintingOptions;
  private readonly Func<IAudioSource?>? _getActiveSource;
  private readonly ISpotifyPlayer? _spotifyPlayer;
  private readonly IOptionsMonitor<SpotifyOptions>? _spotifyOptions;
  private readonly IDuckingService? _duckingService;

  public AudioSourceFactory(
    ILogger<AudioSourceFactory> logger,
    ILoggerFactory loggerFactory,
    IAudioDeviceManager deviceManager,
    IRadioFactory radioFactory,
    IBluetoothService bluetoothService,
    IOptionsMonitor<BluetoothOptions> bluetoothOptions,
    IOptionsMonitor<FilePlayerOptions> filePlayerOptions,
    IOptionsMonitor<FilePlayerPreferences> filePlayerPreferences,
    IOptionsMonitor<DeviceOptions> deviceOptions,
    IOptionsMonitor<GenericSourcePreferences> genericSourcePreferences,
    IConfiguration configuration,
    BackgroundIdentificationService? identificationService = null,
    IMetricsCollector? metricsCollector = null,
    Radio.Configuration.Abstractions.IConfigurationManager? configurationManager = null,
    SoundFlowPlaybackService? playbackService = null,
    IServiceScopeFactory? serviceScopeFactory = null,
    IAlbumArtCacheService? albumArtCache = null,
    DeviceOptionsResolver? deviceOptionsResolver = null,
    IOptionsMonitor<FingerprintingOptions>? fingerprintingOptions = null,
    Func<IAudioSource?>? getActiveSource = null,
    ISpotifyPlayer? spotifyPlayer = null,
    IOptionsMonitor<SpotifyOptions>? spotifyOptions = null,
    IDuckingService? duckingService = null)
  {
    _logger = logger;
    _loggerFactory = loggerFactory;
    _deviceManager = deviceManager;
    _radioFactory = radioFactory;
    _bluetoothService = bluetoothService;
    _bluetoothOptions = bluetoothOptions;
    _filePlayerOptions = filePlayerOptions;
    _filePlayerPreferences = filePlayerPreferences;
    _deviceOptions = deviceOptions;
    _genericSourcePreferences = genericSourcePreferences;
    _configuration = configuration;
    _identificationService = identificationService;
    _metricsCollector = metricsCollector;
    _configurationManager = configurationManager;
    _playbackService = playbackService;
    _serviceScopeFactory = serviceScopeFactory;
    _albumArtCache = albumArtCache;
    _deviceOptionsResolver = deviceOptionsResolver;
    _fingerprintingOptions = fingerprintingOptions;
    _getActiveSource = getActiveSource;
    _spotifyPlayer = spotifyPlayer;
    _spotifyOptions = spotifyOptions;
    _duckingService = duckingService;
  }

  /// <summary>
  /// Gets the active-source accessor handed to every created source.
  /// Exposed for tests that verify DI actually wires the accessor — an
  /// unwired accessor silently restores the cross-source contamination bug.
  /// </summary>
  internal Func<IAudioSource?>? GetActiveSourceAccessor => _getActiveSource;

  /// <summary>
  /// Gets the album art cache handed to every file player and Bluetooth source. Exposed for the test that pins
  /// its injection: the parameter is optional and typed as <see cref="IAlbumArtCacheService"/> since ARCH-5a, so a
  /// missing interface registration would leave it null. File players would then drop embedded art silently;
  /// Bluetooth sources log a warning.
  /// </summary>
  internal IAlbumArtCacheService? AlbumArtCache => _albumArtCache;

  /// <inheritdoc/>
  public IAudioSource CreateSource(AudioSourceType sourceType)
  {
    return sourceType switch
    {
      AudioSourceType.Radio => CreateRadioSource(),
      AudioSourceType.FilePlayer => CreateFilePlayerSource(),
      AudioSourceType.Vinyl => CreateVinylSource(),
      AudioSourceType.GenericUSB => CreateGenericUSBSource(),
      AudioSourceType.Bluetooth => CreateBluetoothSource(),
      AudioSourceType.TestTone => CreateTestToneSource(),
      AudioSourceType.Spotify => CreateSpotifySource(),
      _ => throw new ArgumentOutOfRangeException(nameof(sourceType), sourceType, "Unsupported source type")
    };
  }

  private IAudioSource CreateRadioSource()
  {
    var deviceType = _radioFactory.GetDefaultDeviceType();
    _logger.LogDebug("Creating radio source with device type: {DeviceType}", deviceType);
    return _radioFactory.CreateRadioSource(deviceType);
  }

  private IAudioSource CreateBluetoothSource()
  {
    var logger = _loggerFactory.CreateLogger<BluetoothAudioSource>();
    return new BluetoothAudioSource(
      logger,
      _deviceManager,
      _bluetoothService,
      _bluetoothOptions,
      _identificationService,
      _metricsCollector,
      _playbackService,
      _serviceScopeFactory,
      _albumArtCache,
      _fingerprintingOptions,
      _getActiveSource);
  }

  private IAudioSource CreateFilePlayerSource()
  {
    var rootDir = _configuration["RootDir"] ?? Directory.GetCurrentDirectory();
    var logger = _loggerFactory.CreateLogger<FilePlayerAudioSource>();
    return new FilePlayerAudioSource(
      logger,
      _filePlayerOptions,
      _filePlayerPreferences,
      rootDir,
      _identificationService,
      _metricsCollector,
      _playbackService,
      _configurationManager,
      _albumArtCache,
      fingerprintingOptions: _fingerprintingOptions,
      getActiveSource: _getActiveSource);
  }

  private IAudioSource CreateVinylSource()
  {
    // Resolve USB port from config store first, fall back to IOptionsMonitor
    var resolvedUSBPort = GetVinylUSBPort();
    if (string.IsNullOrWhiteSpace(resolvedUSBPort))
    {
      throw new InvalidOperationException(
        "Vinyl source is not configured. Please configure the USB port in System > Configuration > Devices.");
    }

    var logger = _loggerFactory.CreateLogger<VinylAudioSource>();
    return new VinylAudioSource(
      logger,
      _deviceOptions,
      _deviceManager,
      _identificationService,
      resolvedUSBPort,
      _playbackService,
      _getActiveSource);
  }

  /// <summary>
  /// Gets the Vinyl USB port from the config store (if available) or IOptionsMonitor.
  /// </summary>
  private string GetVinylUSBPort()
  {
    if (_deviceOptionsResolver != null)
    {
      try
      {
        var port = _deviceOptionsResolver.GetVinylUSBPortAsync().GetAwaiter().GetResult();
        if (!string.IsNullOrWhiteSpace(port))
        {
          return port;
        }
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Failed to read Vinyl USB port from config store, using appsettings fallback");
      }
    }

    return _deviceOptions.CurrentValue.Vinyl?.USBPort ?? "";
  }

  private IAudioSource CreateGenericUSBSource()
  {
    var resolvedUSBPort = GetGenericUSBPort();
    if (string.IsNullOrWhiteSpace(resolvedUSBPort))
    {
      throw new InvalidOperationException(
        "Generic USB source is not configured. Please configure the USB port in System > Configuration > Generic Source.");
    }

    var logger = _loggerFactory.CreateLogger<GenericUSBAudioSource>();
    return new GenericUSBAudioSource(
      logger,
      _genericSourcePreferences,
      _deviceManager,
      resolvedUSBPort,
      _identificationService,
      _playbackService,
      _getActiveSource);
  }

  private IAudioSource CreateSpotifySource()
  {
    if (_spotifyPlayer == null || _spotifyOptions?.CurrentValue is not { Enabled: true } options)
    {
      throw new InvalidOperationException("Spotify is turned off. Set Spotify:Enabled; see docs/SPOTIFY.md.");
    }

    return new SpotifyAudioSource(
      _loggerFactory.CreateLogger<SpotifyAudioSource>(),
      _deviceManager,
      _spotifyPlayer,
      options.CaptureDevice,
      _metricsCollector,
      _playbackService,
      _getActiveSource,
      isAnnouncing: () => _duckingService is { IsDucking: true });
  }

  private IAudioSource CreateTestToneSource()
  {
    if (_playbackService == null)
    {
      throw new InvalidOperationException("SoundFlowPlaybackService is required for TestTone source");
    }

    var logger = _loggerFactory.CreateLogger<TestToneAudioSource>();
    return new TestToneAudioSource(logger, _playbackService);
  }

  /// <summary>
  /// Gets the Generic USB port from the config store (if available) or IOptionsMonitor.
  /// </summary>
  private string GetGenericUSBPort()
  {
    if (_deviceOptionsResolver != null)
    {
      try
      {
        var port = _deviceOptionsResolver.GetGenericUSBPortAsync().GetAwaiter().GetResult();
        if (!string.IsNullOrWhiteSpace(port))
        {
          return port;
        }
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Failed to read Generic USB port from config store, using appsettings fallback");
      }
    }

    return _genericSourcePreferences.CurrentValue?.USBPort ?? "";
  }
}
