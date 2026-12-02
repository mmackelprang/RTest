namespace Radio.Infrastructure.Platform.Bluetooth;

/// <summary>
/// A Bluetooth service whose audio reaches the mixer through a loopback capture that is
/// started after the capture generator joins the mixer and stopped before it leaves.
/// </summary>
/// <remarks>
/// Implemented by Radio.Bluetooth.Windows' <c>WindowsBluetoothService</c> (WASAPI loopback) and
/// by nothing in this assembly, so on Linux <c>BluetoothAudioSource</c>'s calls through it never
/// run. Before <c>ARCH-2</c> the source tested for the concrete <c>WindowsBluetoothService</c>
/// type, which this assembly can no longer see.
/// </remarks>
internal interface IBluetoothLoopbackCapture
{
  /// <summary>Starts the loopback capture into the generator the service handed out.</summary>
  void StartLoopbackCapture();

  /// <summary>Stops the loopback capture; the Windows implementation also restores the endpoint mute state it changed.</summary>
  void StopLoopbackCapture();
}
