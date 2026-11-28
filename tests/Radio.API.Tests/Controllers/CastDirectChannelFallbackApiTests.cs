using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Radio.API.Controllers;
using Radio.API.Services;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Outputs;
using Xunit;
using IRadioConfigurationManager = Radio.Configuration.Abstractions.IConfigurationManager;

namespace Radio.API.Tests.Controllers;

/// <summary>
/// AUD-112, the API side: the diagnostics endpoint says when a configured DirectChannel was
/// replaced by HttpMp3, and the startup service gives the Cast output a way to get the HTTP MP3
/// stream for that fallback (no DirectChannel connect path wires it).
/// </summary>
public sealed class CastDirectChannelFallbackApiTests : IAsyncDisposable
{
  private readonly string _cacheFilePath = Path.Combine(Path.GetTempPath(), $"cast-cache-{Guid.NewGuid():N}.json");
  private readonly GoogleCastOutput _castOutput;

  public CastDirectChannelFallbackApiTests()
  {
    var options = new AudioOutputOptions();
    options.GoogleCast.StreamingMode = "DirectChannel";
    options.GoogleCast.CacheFilePath = _cacheFilePath;
    _castOutput = new GoogleCastOutput(NullLogger<GoogleCastOutput>.Instance, Options.Create(options));
  }

  public async ValueTask DisposeAsync()
  {
    await _castOutput.DisposeAsync();
    try
    {
      File.Delete(_cacheFilePath);
    }
    catch (IOException)
    {
      // Best effort.
    }
  }

  [Fact]
  public void Diagnostics_ReportTheStreamingDecision_IncludingWhyTheFallbackWasTaken()
  {
    typeof(GoogleCastOutput)
      .GetField("_streamingDecision", BindingFlags.NonPublic | BindingFlags.Instance)!
      .SetValue(_castOutput, new CastStreamingDecision(
        "Office speaker", "Google Home Mini", "DirectChannel", "HttpMp3", "CC1AD845",
        DirectChannelCapability.UnsupportedModel,
        "its model 'Google Home Mini' is listed in GoogleCast:DirectChannelUnsupportedModels"));

    var decision = CastSection(CreateController()).GetProperty("streamingDecision");

    Assert.Equal("Office speaker", decision.GetProperty("device").GetString());
    Assert.Equal("Google Home Mini", decision.GetProperty("model").GetString());
    Assert.Equal("DirectChannel", decision.GetProperty("configuredMode").GetString());
    Assert.Equal("HttpMp3", decision.GetProperty("effectiveMode").GetString());
    Assert.Equal("CC1AD845", decision.GetProperty("applicationId").GetString());
    Assert.Equal("unsupported-model", decision.GetProperty("directChannelCapability").GetString());
    Assert.Contains("DirectChannelUnsupportedModels", decision.GetProperty("fallbackReason").GetString());
  }

  [Fact]
  public void Diagnostics_BeforeAnyStart_ReportNoDecision()
  {
    var cast = CastSection(CreateController());

    Assert.Equal(JsonValueKind.Null, cast.GetProperty("streamingDecision").ValueKind);
  }

  [Fact]
  public async Task TheStartupService_GivesTheCastOutputAFallbackStreamProvider()
  {
    var provider = new Mock<IServiceProvider>();
    provider.Setup(p => p.GetService(typeof(GoogleCastOutput))).Returns(_castOutput);
    var preferences = new Mock<IOptionsMonitor<AudioPreferences>>();
    preferences.SetupGet(p => p.CurrentValue).Returns(new AudioPreferences());

    var service = new AudioEngineInitializationService(
      new Mock<ILogger<AudioEngineInitializationService>>().Object,
      new Mock<IAudioEngine>().Object,
      new Mock<IAudioDeviceManager>().Object,
      preferences.Object,
      new Mock<IMasterMixer>().Object,
      Options.Create(new BluetoothOptions { Enabled = false, EnableOnStartup = false }),
      Options.Create(new AudioOutputOptions()),
      provider.Object);

    var registered = typeof(GoogleCastOutput)
      .GetField("_httpMp3StreamProvider", BindingFlags.NonPublic | BindingFlags.Instance)!
      .GetValue(_castOutput) as Func<ChromecastDeviceInfo, CancellationToken, Task<string?>>;
    Assert.NotNull(registered);

    // No HTTP stream output in this host: the provider says so with null rather than throwing.
    var device = new ChromecastDeviceInfo
    {
      Id = "cast-office", FriendlyName = "Office speaker", IpAddress = "192.168.86.25", Port = 8009, Model = "Google Home Mini"
    };
    Assert.Null(await registered!(device, CancellationToken.None));
    Assert.Null(await service.PrepareHttpMp3FallbackStreamAsync(device, CancellationToken.None));
  }

  [Theory]
  [InlineData(new[] { "CC1AD845" }, new[] { "567E3DBA", "CC1AD845" }, true)]  // our fallback session on a known-incapable speaker
  [InlineData(new[] { "CC1AD845" }, new[] { "567E3DBA" }, false)]             // someone else's Default Media Receiver session
  [InlineData(new[] { "E8C28D3C" }, new[] { "567E3DBA" }, true)]              // the idle Backdrop
  [InlineData(new[] { "567E3DBA", "OTHER001" }, new[] { "567E3DBA", "CC1AD845" }, false)]
  public void TheReconnectHost_CountsEveryOneOfOurReceiversAsFree(string[] running, string[] ours, bool free)
  {
    Assert.Equal(free, AudioEngineInitializationService.IsCastReceiverFreeForUs(running, ours));
  }

  private DevicesController CreateController()
  {
    var prefs = new Mock<IOptionsMonitor<AudioPreferences>>();
    prefs.SetupGet(p => p.CurrentValue).Returns(new AudioPreferences());
    var outputOptions = new AudioOutputOptions();
    outputOptions.GoogleCast.StreamingMode = "DirectChannel";

    return new DevicesController(
      NullLogger<DevicesController>.Instance,
      new Mock<IAudioDeviceManager>().Object,
      new Mock<IRadioConfigurationManager>().Object,
      prefs.Object,
      Options.Create(outputOptions),
      castOutput: _castOutput);
  }

  private static JsonElement CastSection(DevicesController controller)
  {
    var ok = Assert.IsType<OkObjectResult>(controller.GetCastDiagnostics());
    var json = JsonSerializer.Serialize(ok.Value);
    return JsonDocument.Parse(json).RootElement.GetProperty("cast").Clone();
  }
}
