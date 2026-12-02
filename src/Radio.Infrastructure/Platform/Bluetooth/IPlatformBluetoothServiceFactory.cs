using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio;
using Radio.Infrastructure.Audio.SoundFlow;
using Radio.Metrics;

namespace Radio.Infrastructure.Platform.Bluetooth;

/// <summary>
/// Builds a platform's <see cref="IBluetoothService"/> for a host on an OS other than Linux.
/// </summary>
/// <remarks>
/// <para>
/// The seam <c>ARCH-2</c> introduced when the Windows implementation left Radio.Infrastructure
/// for Radio.Bluetooth.Windows. Radio.Infrastructure registers no implementation of this
/// interface; a host that wants one registers it (Radio.API calls
/// <c>AddWindowsBluetooth()</c>, on its Windows TFM only).
/// <see cref="BluetoothServiceFactory.Create"/> calls it when Bluetooth is enabled and the OS
/// is not Linux.
/// </para>
/// <para>
/// It is never called on Linux: <c>AddSoundFlowAudio</c> registers
/// <see cref="LinuxBluetoothService"/> there and the <see cref="IBluetoothService"/> registration
/// returns it without calling <see cref="BluetoothServiceFactory.Create"/>, and if <c>Create</c> is
/// called directly there, <see cref="BluetoothServiceFactory.Select"/> ranks Linux first (<c>Create</c>
/// resolves this interface before that check, but does not call it).
/// </para>
/// </remarks>
public interface IPlatformBluetoothServiceFactory
{
  /// <summary>
  /// Creates the service. Its caller in this repo is <see cref="BluetoothServiceFactory.Create"/>,
  /// run by the singleton <see cref="IBluetoothService"/> registration when it is first resolved.
  /// </summary>
  IBluetoothService Create(
    ILoggerFactory loggerFactory,
    IOptions<BluetoothOptions> options,
    SoundFlowDeviceManager? deviceManager,
    IMetricsCollector? metricsCollector,
    SoundFlowPlaybackService? playbackService,
    AlbumArtCacheService? albumArtCache);
}
