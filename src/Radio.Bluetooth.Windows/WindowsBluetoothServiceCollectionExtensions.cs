using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio;
using Radio.Infrastructure.Audio.SoundFlow;
using Radio.Infrastructure.Platform.Bluetooth;
using Radio.Metrics;

namespace Radio.Bluetooth.Windows;

/// <summary>
/// Registers the Windows Bluetooth implementation with a host.
/// </summary>
public static class WindowsBluetoothServiceCollectionExtensions
{
  /// <summary>
  /// Registers <see cref="WindowsBluetoothServiceFactory"/> as the
  /// <see cref="IPlatformBluetoothServiceFactory"/>, so that on a non-Linux OS with Bluetooth
  /// enabled, <c>BluetoothServiceFactory.Create</c> returns <c>WindowsBluetoothService</c>.
  /// Order relative to <c>AddSoundFlowAudio</c> does not matter: the factory is resolved when
  /// <see cref="IBluetoothService"/> is first resolved, not at registration.
  /// </summary>
  public static IServiceCollection AddWindowsBluetooth(this IServiceCollection services)
  {
    services.TryAddSingleton<IPlatformBluetoothServiceFactory, WindowsBluetoothServiceFactory>();
    return services;
  }
}

/// <summary>
/// Builds <see cref="WindowsBluetoothService"/> with the arguments
/// <c>BluetoothServiceFactory</c> passed it directly before <c>ARCH-2</c>.
/// </summary>
/// <remarks>
/// One thing did change: the logger category follows the type's new namespace, so it is now
/// <c>Radio.Bluetooth.Windows.WindowsBluetoothService</c> (its A2DP, SMTC and WASAPI helpers log through
/// the same logger). That is outside the <c>Radio.Infrastructure.Platform.Bluetooth</c> Warning override in
/// <c>src/Radio.API/appsettings.json</c>, so on a Windows host its Information lines reach the file sink
/// under the <c>Radio</c> override. The deployed box runs Linux and never constructs this type.
/// </remarks>
public sealed class WindowsBluetoothServiceFactory : IPlatformBluetoothServiceFactory
{
  /// <inheritdoc />
  public IBluetoothService Create(
    ILoggerFactory loggerFactory,
    IOptions<BluetoothOptions> options,
    SoundFlowDeviceManager? deviceManager,
    IMetricsCollector? metricsCollector,
    SoundFlowPlaybackService? playbackService,
    AlbumArtCacheService? albumArtCache)
    => new WindowsBluetoothService(
      loggerFactory.CreateLogger<WindowsBluetoothService>(), options, deviceManager,
      metricsCollector, playbackService, albumArtCache);
}
