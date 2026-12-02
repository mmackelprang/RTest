using Microsoft.Extensions.DependencyInjection;
using Radio.API.Tests.TestSupport;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Platform.Bluetooth;

namespace Radio.API.Tests.Services;

/// <summary>
/// <c>ARCH-2</c>: the Windows Bluetooth implementation reaches the API host through
/// <c>Program.cs</c>'s <c>#if WINDOWS</c> registration, and only there.
/// </summary>
/// <remarks>
/// This project builds against Radio.API's own target framework: the Windows TFM on a Windows host,
/// <c>net10.0</c> elsewhere, and the test branches on the same <c>WINDOWS</c> symbol Program.cs does. So
/// on the Windows TFM it proves the <c>#if WINDOWS</c> block compiled in and <c>BluetoothServiceFactory</c>
/// took the registered factory; on Linux it proves the block compiled out and the host resolves
/// <c>LinuxBluetoothService</c> as before. Type names are compared as strings so
/// the net10.0 build does not need a reference to the Windows-only assembly.
/// </remarks>
public class BluetoothPlatformRegistrationTests : IClassFixture<CustomWebApplicationFactory<Program>>
{
  private readonly CustomWebApplicationFactory<Program> _factory;

  public BluetoothPlatformRegistrationTests(CustomWebApplicationFactory<Program> factory)
  {
    _factory = factory;
  }

  [Fact]
  public void ApiHost_RegistersTheWindowsFactoryOnWindowsOnly_AndResolvesThePlatformsService()
  {
    var platformFactory = _factory.Services.GetService<IPlatformBluetoothServiceFactory>();
    var bluetooth = _factory.Services.GetRequiredService<IBluetoothService>();

    // Keyed on the TFM, the thing Program.cs's block depends on, not on the OS: a `-f net10.0` run on a
    // Windows host compiles Radio.API without the block and must see no factory.
#if WINDOWS
    Assert.Equal("Radio.Bluetooth.Windows.WindowsBluetoothServiceFactory", platformFactory?.GetType().FullName);
    Assert.Equal("Radio.Bluetooth.Windows.WindowsBluetoothService", bluetooth.GetType().FullName);
#else
    Assert.Null(platformFactory);
    if (OperatingSystem.IsLinux())
    {
      Assert.Equal("Radio.Infrastructure.Platform.Bluetooth.LinuxBluetoothService", bluetooth.GetType().FullName);
    }
#endif
  }
}
