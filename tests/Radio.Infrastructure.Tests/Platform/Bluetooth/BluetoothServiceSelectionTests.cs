using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.DependencyInjection;
using Radio.Infrastructure.Platform.Bluetooth;
using Radio.Metrics;

namespace Radio.Infrastructure.Tests.Platform.Bluetooth;

/// <summary>
/// <c>ARCH-2</c>: which <see cref="IBluetoothService"/> a host gets, now that the choice is made at run
/// time from what the host registered rather than at compile time under <c>#if WINDOWS_TARGET</c>.
/// </summary>
/// <remarks>
/// <para>
/// The Linux claim these pin: the deployed box's registrations are unchanged. On Linux
/// <c>AddSoundFlowAudio</c> registers <c>LinuxBluetoothService</c> and the
/// <see cref="IBluetoothService"/> registration returns it without reaching
/// <see cref="BluetoothServiceFactory"/>; Radio.Infrastructure registers no
/// <see cref="IPlatformBluetoothServiceFactory"/>, so nothing new can be picked up there; and
/// <see cref="BluetoothServiceFactory.Select"/> ranks Linux first even if one were registered.
/// </para>
/// <para>
/// Descriptor inspection only for <c>AddSoundFlowAudio</c>: resolving the audio graph would initialise
/// real audio hardware (the same constraint <c>ActiveSourceAccessorRegistrationTests</c> works under).
/// The Windows half (Radio.API registers the Windows factory on its Windows TFM, and the resolved
/// service is <c>WindowsBluetoothService</c>) is pinned in Radio.API.Tests'
/// <c>BluetoothPlatformRegistrationTests</c>, because only that project builds against Radio.API's
/// Windows TFM.
/// </para>
/// </remarks>
public class BluetoothServiceSelectionTests
{
  [Theory]
  [InlineData(true, false, "Linux")]
  [InlineData(true, true, "Linux")]
  [InlineData(false, true, "Platform")]
  [InlineData(false, false, "Null")]
  public void Select_RanksLinuxFirst_ThenARegisteredPlatformFactory_ThenNull(
    bool isLinux, bool hasPlatformFactory, string expected)
  {
    // A string, not the enum: BluetoothServiceChoice is internal and a public test method cannot take it.
    Assert.Equal(expected, BluetoothServiceFactory.Select(isLinux, hasPlatformFactory).ToString());
  }

  [Fact]
  public void Create_WhenDisabled_ReturnsNullService_EvenWithAPlatformFactoryRegistered()
  {
    var platform = new Mock<IPlatformBluetoothServiceFactory>(MockBehavior.Strict);
    var sp = new ServiceCollection().AddSingleton(platform.Object).BuildServiceProvider();

    var service = BluetoothServiceFactory.Create(
      sp, Options.Create(new BluetoothOptions { Enabled = false }), NullLoggerFactory.Instance, deviceManager: null);

    Assert.IsType<NullBluetoothService>(service);
    // Strict mock: any call to Create would have thrown.
    platform.VerifyNoOtherCalls();
  }

  [SkippableFact]
  public void Create_OffLinux_WithAPlatformFactory_ReturnsItsService_WithTheArgumentsItWasGiven()
  {
    // On Linux, Create builds a real LinuxBluetoothService (D-Bus, PipeWire), which a unit test does
    // not do; Select's truth table above covers the Linux ranking on every host.
    Skip.If(OperatingSystem.IsLinux(), "Linux takes LinuxBluetoothService; the ranking is covered by Select's theory.");

    var expected = new Mock<IBluetoothService>().Object;
    var options = Options.Create(new BluetoothOptions { Enabled = true });
    var loggerFactory = NullLoggerFactory.Instance;
    var metrics = new Mock<IMetricsCollector>().Object;
    var platform = new Mock<IPlatformBluetoothServiceFactory>();
    platform
      .Setup(p => p.Create(loggerFactory, options, null, metrics, null, null))
      .Returns(expected);
    var sp = new ServiceCollection().AddSingleton(platform.Object).BuildServiceProvider();

    var service = BluetoothServiceFactory.Create(sp, options, loggerFactory, deviceManager: null, metrics);

    Assert.Same(expected, service);
    platform.Verify(p => p.Create(loggerFactory, options, null, metrics, null, null), Times.Once);
  }

  [SkippableFact]
  public void Create_OffLinux_WithoutAPlatformFactory_ReturnsNullService()
  {
    // Before ARCH-2 a net10.0 build on Windows got a WindowsBluetoothService compiled without its WinRT
    // parts; that class is no longer in this assembly, so a host that registers nothing gets the null
    // service. Radio.API registers the Windows factory, so it is unaffected.
    Skip.If(OperatingSystem.IsLinux(), "Linux takes LinuxBluetoothService; the ranking is covered by Select's theory.");

    var sp = new ServiceCollection().BuildServiceProvider();

    var service = BluetoothServiceFactory.Create(
      sp, Options.Create(new BluetoothOptions { Enabled = true }), NullLoggerFactory.Instance, deviceManager: null);

    Assert.IsType<NullBluetoothService>(service);
  }

  [Fact]
  public void AddSoundFlowAudio_RegistersNoPlatformFactory_AndTheLinuxServiceOnlyOnLinux()
  {
    var services = new ServiceCollection();

    services.AddSoundFlowAudio(new ConfigurationBuilder().Build());

    // Only a host registers a platform factory (Radio.API, on its Windows TFM). If Infrastructure
    // registered one, a Linux host would carry a registration it never had before ARCH-2.
    Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPlatformBluetoothServiceFactory));

    // Same shape as before ARCH-2: one singleton each for the interface and the watchdog's snapshot
    // source, and the concrete Linux service on Linux only.
    var bt = Assert.Single(services, d => d.ServiceType == typeof(IBluetoothService));
    Assert.Equal(ServiceLifetime.Singleton, bt.Lifetime);
    Assert.NotNull(bt.ImplementationFactory);
    var snapshot = Assert.Single(services, d => d.ServiceType == typeof(ICaptureStreamSnapshotSource));
    Assert.Equal(ServiceLifetime.Singleton, snapshot.Lifetime);
    var linux = services.Where(d => d.ServiceType == typeof(LinuxBluetoothService)).ToList();
    if (OperatingSystem.IsLinux())
    {
      var descriptor = Assert.Single(linux);
      Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    }
    else
    {
      Assert.Empty(linux);
    }
  }
}
