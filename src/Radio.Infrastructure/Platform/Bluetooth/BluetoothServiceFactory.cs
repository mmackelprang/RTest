using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio;
using Radio.Infrastructure.Audio.SoundFlow;
using Radio.Metrics;

namespace Radio.Infrastructure.Platform.Bluetooth;

/// <summary>
/// Picks the <see cref="IBluetoothService"/> for hosts where the Linux registration in
/// <c>AudioServiceExtensions.AddSoundFlowAudio</c> did not already supply one, i.e. every
/// OS but Linux.
/// </summary>
/// <remarks>
/// Until <c>ARCH-2</c> this chose at compile time: the Windows TFM of Radio.Infrastructure
/// compiled only <c>WindowsBluetoothService</c> under <c>#if WINDOWS_TARGET</c>. Radio.Infrastructure
/// is now <c>net10.0</c> only and the Windows implementation lives in Radio.Bluetooth.Windows,
/// which Infrastructure cannot reference, so the choice is made at run time from what the host
/// registered: a host that wants a platform implementation registers an
/// <see cref="IPlatformBluetoothServiceFactory"/> (Radio.API does, on its Windows TFM only).
/// </remarks>
public static class BluetoothServiceFactory
{
  public static IBluetoothService Create(
      IServiceProvider serviceProvider,
      IOptions<BluetoothOptions> options,
      ILoggerFactory loggerFactory,
      Radio.Infrastructure.Audio.SoundFlow.SoundFlowDeviceManager? deviceManager,
      IMetricsCollector? metricsCollector = null)
  {
      if (!options.Value.Enabled)
      {
          return new NullBluetoothService();
      }

      var playbackService = serviceProvider.GetService<SoundFlowPlaybackService>();
      var albumArtCache = serviceProvider.GetService<AlbumArtCacheService>();
      var mgmtMonitor = serviceProvider.GetService<BluetoothMgmtMonitor>();
      var platformFactory = serviceProvider.GetService<IPlatformBluetoothServiceFactory>();

      switch (Select(RuntimeInformation.IsOSPlatform(OSPlatform.Linux), platformFactory != null))
      {
          case BluetoothServiceChoice.Linux:
              return new LinuxBluetoothService(loggerFactory.CreateLogger<LinuxBluetoothService>(), options, deviceManager, metricsCollector, playbackService, mgmtMonitor);
          case BluetoothServiceChoice.Platform:
              return platformFactory!.Create(
                loggerFactory, options, deviceManager, metricsCollector, playbackService, albumArtCache);
          default:
              return new NullBluetoothService();
      }
  }

  /// <summary>
  /// The selection rule, separated from construction so it can be tested on any host: Linux
  /// always gets <see cref="LinuxBluetoothService"/>, even when a platform factory is
  /// registered; any other OS gets the registered platform factory's service, or the null
  /// service when none is registered. <see cref="BluetoothOptions.Enabled"/> is checked
  /// before this is called.
  /// <para>
  /// <b>Test seam (kind A — visibility).</b> <c>internal</c> so
  /// <c>BluetoothServiceSelectionTests</c> can run the whole rule on every host; production
  /// reaches it unchanged through <see cref="Create"/>.
  /// </para>
  /// </summary>
  internal static BluetoothServiceChoice Select(bool isLinux, bool hasPlatformFactory)
  {
      if (isLinux)
      {
          return BluetoothServiceChoice.Linux;
      }
      return hasPlatformFactory ? BluetoothServiceChoice.Platform : BluetoothServiceChoice.Null;
  }
}

/// <summary>Which implementation <see cref="BluetoothServiceFactory.Select"/> chose.</summary>
internal enum BluetoothServiceChoice
{
  Null,
  Linux,
  Platform,
}

internal sealed class NullBluetoothService : IBluetoothService
{
  public bool IsAvailable => false;

  public BluetoothAdapterState State => BluetoothAdapterState.Unknown;

  public IReadOnlyList<BluetoothDeviceInfo> PairedDevices => Array.Empty<BluetoothDeviceInfo>();

  public IReadOnlyList<BluetoothDeviceInfo> DiscoveredDevices => Array.Empty<BluetoothDeviceInfo>();

  public bool IsDiscovering => false;

  public BluetoothDeviceInfo? ConnectedDevice => null;

  public bool IsAudioManagedByPlatform => false;

  public event EventHandler<BluetoothAdapterStateChangedEventArgs>? StateChanged { add { } remove { } }
  public event EventHandler<BluetoothDeviceConnectedEventArgs>? DeviceConnected { add { } remove { } }
  public event EventHandler<BluetoothDeviceDisconnectedEventArgs>? DeviceDisconnected { add { } remove { } }
  public event EventHandler<BluetoothDeviceDiscoveredEventArgs>? DeviceDiscovered { add { } remove { } }
  public event EventHandler<BluetoothPlaybackMetadata>? MetadataChanged { add { } remove { } }
  public event EventHandler<BluetoothPlaybackStatus>? PlaybackStatusChanged { add { } remove { } }
  public event EventHandler<TimeSpan>? PositionChanged { add { } remove { } }
  public event EventHandler<BluetoothVolumeChangedEventArgs>? VolumeChanged { add { } remove { } }
  public event EventHandler? CaptureStreamRecovered { add { } remove { } }
  public event EventHandler<CaptureStreamStalledEventArgs>? CaptureStreamStalled { add { } remove { } }
  // Null service never raises CaptureNodeAvailable.
  public event EventHandler<CaptureNodeAvailableEventArgs>? CaptureNodeAvailable { add { } remove { } }
  // Null service never raises CaptureTargetLost (AUD-11).
  public event EventHandler<CaptureTargetLostEventArgs>? CaptureTargetLost { add { } remove { } }
  public float? DeviceVolume => null;
  public Task SetDeviceVolumeAsync(float volume) => Task.CompletedTask;
  public Task NextTrackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
  public Task PreviousTrackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
  public bool IsReconnecting => false;
  public void CancelReconnection() { }
  public BluetoothDisconnectReason? LastDisconnectReason => null;
  public BluetoothPipelineStatus PipelineStatus => BluetoothPipelineStatus.Inactive;

  // A2DP codec observability — null service has no transport.
  public event EventHandler<A2dpCodecChangedEventArgs>? A2dpCodecChanged { add { } remove { } }
  public Task<A2dpCodecInfo?> GetA2dpCodecInfoAsync(string deviceAddress, CancellationToken ct = default)
    => Task.FromResult<A2dpCodecInfo?>(null);

  public Task<bool> StartAsync(string deviceName, CancellationToken cancellationToken = default)
  {
      return Task.FromResult(false);
  }

  public Task StopAsync(CancellationToken cancellationToken = default)
  {
      return Task.CompletedTask;
  }

  public Task StartDiscoveryAsync(CancellationToken cancellationToken = default)
  {
      return Task.CompletedTask;
  }

  public Task StopDiscoveryAsync()
  {
      return Task.CompletedTask;
  }

  public Task<bool> PairDeviceAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
      return Task.FromResult(false);
  }

  public Task<bool> UnpairDeviceAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
      return Task.FromResult(false);
  }

  public Task<bool> AcceptConnectionAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
      return Task.FromResult(false);
  }

  public Task<bool> ConnectAsync(string deviceAddress, CancellationToken cancellationToken = default)
  {
      return Task.FromResult(false);
  }

  public Task DisconnectAsync(CancellationToken cancellationToken = default)
  {
      return Task.CompletedTask;
  }

  public Task DisconnectAsync(string deviceAddress, CancellationToken cancellationToken = default)
      => Task.CompletedTask;

  public Task<object?> GetAudioCaptureDeviceAsync(CancellationToken cancellationToken = default)
  {
      return Task.FromResult<object?>(null);
  }

  public void StopAudioCapture() { }

  // Null service has no capture node to probe — return false (treat as not-available).
  public Task<bool> IsCaptureNodeAvailableAsync(string deviceAddress, CancellationToken cancellationToken = default)
      => Task.FromResult(false);

  public Task<bool> IsAudioSourceDeviceAsync(string deviceAddress, CancellationToken cancellationToken = default)
      => Task.FromResult(false);

  public ValueTask DisposeAsync()
  {
      return ValueTask.CompletedTask;
  }
}
