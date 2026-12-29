using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Enums;
using SoundFlow.Structs;

namespace Radio.Infrastructure.Tests.Audio.Sources.Primary;

/// <summary>An audio engine with one silent capture device, so capture sources can be tested without sound hardware.</summary>
internal sealed class FakeCaptureEngine : AudioEngine
{
  public const string DeviceName = "Fake USB Input";

  public FakeCaptureEngine() => UpdateAudioDevicesInfo();

  public override void UpdateAudioDevicesInfo() => CaptureDevices = [new DeviceInfo { Name = DeviceName }];

  public override AudioCaptureDevice InitializeCaptureDevice(
    DeviceInfo? deviceInfo, AudioFormat format, DeviceConfig? config = null) => new FakeCaptureDevice(this, format);

  protected override void CleanupBackend()
  {
  }

  public override AudioPlaybackDevice InitializePlaybackDevice(
    DeviceInfo? deviceInfo, AudioFormat format, DeviceConfig? config = null) => throw new NotSupportedException();

  public override FullDuplexDevice InitializeFullDuplexDevice(
    DeviceInfo? playbackDeviceInfo, DeviceInfo? captureDeviceInfo, AudioFormat format,
    DeviceConfig? config = null) => throw new NotSupportedException();

  public override AudioCaptureDevice InitializeLoopbackDevice(
    AudioFormat format, DeviceConfig? config = null) => throw new NotSupportedException();

  public override AudioPlaybackDevice SwitchDevice(
    AudioPlaybackDevice oldDevice, DeviceInfo newDeviceInfo, DeviceConfig? config = null) =>
    throw new NotSupportedException();

  public override AudioCaptureDevice SwitchDevice(
    AudioCaptureDevice oldDevice, DeviceInfo newDeviceInfo, DeviceConfig? config = null) =>
    throw new NotSupportedException();

  public override FullDuplexDevice SwitchDevice(
    FullDuplexDevice oldDevice, DeviceInfo? newPlaybackInfo, DeviceInfo? newCaptureInfo,
    DeviceConfig? config = null) => throw new NotSupportedException();

  private sealed class FakeCaptureDevice : AudioCaptureDevice
  {
    public FakeCaptureDevice(AudioEngine engine, AudioFormat format)
      : base(engine, format, new FakeDeviceConfig()) => Capability = Capability.Record;

    public override void Start() => IsRunning = true;

    public override void Stop() => IsRunning = false;

    public override void Dispose()
    {
      IsRunning = false;
      IsDisposed = true;
    }
  }

  private sealed class FakeDeviceConfig : DeviceConfig
  {
  }
}
