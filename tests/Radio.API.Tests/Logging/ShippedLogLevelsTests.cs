using Microsoft.Extensions.Configuration;
using Radio.API.Logging;
using Radio.Audio.SoundFlow;
using Radio.Infrastructure.Audio.Sources.Events;
using Radio.Infrastructure.Audio.Sources.Primary;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Radio.API.Tests.Logging;

/// <summary>
/// LOG-2 against the files that actually ship: <c>src/Radio.API/appsettings.json</c>, alone and layered
/// with the Debian deploy overlay the way the installed box loads them.
/// </summary>
/// <remarks>
/// <para>
/// The O7 constraint is the point of these tests: the two namespaces are quiet by default, and the
/// Information lines <c>scripts/research/bt_drift_analyze.py</c> and <c>bt_stall_detect.py</c> parse
/// come back when both are raised at runtime (LOG-5). Those scripts read the file sink — radio-api's
/// journal has been Warning-only since LOG-11.
/// </para>
/// <para>
/// The SourceContexts are the loggers the lines are really written through. On Linux the BT
/// <c>BufferedSoundGenerator</c> is built by <c>LinuxBluetoothService.GetAudioCaptureDeviceAsync</c> with
/// that service's logger, so its drift/underrun lines — and <c>PipeWireNativeStream</c>'s OnProcess
/// heartbeat — are <c>...Platform.Bluetooth.LinuxBluetoothService</c>. The SDR generator logs as
/// <c>SDRRadioAudioSource</c>. <c>bt_stall_detect.py</c> also needs <c>BluetoothAudioSource</c>'s state
/// lines, which are in the Audio namespace.
/// </para>
/// </remarks>
public class ShippedLogLevelsTests : IDisposable
{
  private const string BtService = "Radio.Infrastructure.Platform.Bluetooth.LinuxBluetoothService";
  private const string BtSource = "Radio.Infrastructure.Audio.Sources.Primary.BluetoothAudioSource";
  private const string SdrSource = "Radio.Infrastructure.Audio.Sources.Primary.SDRRadioAudioSource";

  private readonly string _logDir = Path.Combine(Path.GetTempPath(), $"radio-log2-{Guid.NewGuid():N}");

  public void Dispose()
  {
    try { Directory.Delete(_logDir, recursive: true); } catch { /* best effort */ }
  }

  private static string RepoRoot()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RadioConsole.sln")))
    {
      dir = dir.Parent;
    }
    return dir?.FullName ?? throw new InvalidOperationException("RadioConsole.sln not found above the test binaries");
  }

  private IConfigurationRoot Load(bool withDeployOverlay)
  {
    var root = RepoRoot();
    var builder = new ConfigurationBuilder()
      .AddJsonFile(Path.Combine(root, "src", "Radio.API", "appsettings.json"), optional: false);
    if (withDeployOverlay)
    {
      builder.AddJsonFile(Path.Combine(root, "deploy", "debian-x64", "appsettings.Production.json"), optional: false);
    }
    // Keep the real file sink out of the working directory.
    builder.AddInMemoryCollection(new Dictionary<string, string?>
    {
      ["Serilog:WriteTo:0:Args:configure:0:Args:path"] = Path.Combine(_logDir, "radio-.txt"),
    });
    return builder.Build();
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void AudioAndBluetooth_AreSwitchesAtWarning(bool withDeployOverlay)
  {
    var switches = LogLevelSwitches.FromConfiguration(Load(withDeployOverlay));

    Assert.Equal(LogEventLevel.Warning, switches.Get("Radio.Infrastructure.Audio")!.Level);
    Assert.Equal(LogEventLevel.Warning, switches.Get("Radio.Infrastructure.Platform.Bluetooth")!.Level);
    Assert.Equal(LogEventLevel.Information, switches.Get("Radio")!.Level);
    // Carve-outs: source switching / announcements, and engine / device selection, stay visible.
    Assert.Equal(LogEventLevel.Information, switches.Get("Radio.Infrastructure.Audio.Services")!.Level);
    Assert.Equal(LogEventLevel.Information, switches.Get("Radio.Audio.SoundFlow")!.Level);
    // LOG-12: SongRec's demoted lines come back with their own switch, not the whole of Radio.*.
    Assert.Equal(LogEventLevel.Information, switches.Get("Radio.Fingerprinting")!.Level);
  }

  [Fact]
  public void ParsedResearchLines_AreQuietByDefault_AndReturnWhenBothNamespacesAreRaised()
  {
    var config = Load(withDeployOverlay: true);
    var switches = LogLevelSwitches.FromConfiguration(config);
    var sink = new Collector();
    using var logger = ApiLoggerConfiguration.Build(config, switches).WriteTo.Sink(sink).CreateLogger();

    void EmitResearchLines()
    {
      logger.ForContext(Constants.SourceContextPropertyName, SdrSource)
        .Information("🔄 Clock drift compensation (Single): sdr drift");
      logger.ForContext(Constants.SourceContextPropertyName, BtService)
        .Information("🔄 Clock drift compensation (Single): bt drift");
      logger.ForContext(Constants.SourceContextPropertyName, BtService)
        .Information("🔬 PipeWire OnProcess: heartbeat");
      logger.ForContext(Constants.SourceContextPropertyName, BtSource)
        .Information("BluetoothAudioSource state = Playing");
    }

    EmitResearchLines();
    // Warnings in the same namespaces are untouched — "Buffer underrun" is a Warning.
    logger.ForContext(Constants.SourceContextPropertyName, BtService).Warning("⚠️ Buffer underrun (Single): underrun");
    // Not over-broad: the rest of Radio.*, and the carve-outs, keep Information.
    logger.ForContext(Constants.SourceContextPropertyName, "Radio.API.Services.AudioStateUpdateService").Information("api info");
    logger.ForContext(Constants.SourceContextPropertyName, "Radio.Infrastructure.Audio.Services.AudioManager").Information("switching source");
    logger.ForContext(Constants.SourceContextPropertyName, "Radio.Audio.SoundFlow.SoundFlowDeviceManager").Information("device selected");

    Assert.Equal(new[] { "⚠️ Buffer underrun (Single): underrun", "api info", "switching source", "device selected" }, sink.Take());

    // One namespace is not enough for bt_stall_detect: it needs the state line AND the heartbeat.
    switches.TrySet("Radio.Infrastructure.Platform.Bluetooth", LogEventLevel.Information);
    EmitResearchLines();
    Assert.Equal(new[] { "🔄 Clock drift compensation (Single): bt drift", "🔬 PipeWire OnProcess: heartbeat" }, sink.Take());

    switches.TrySet("Radio.Infrastructure.Audio", LogEventLevel.Information);
    EmitResearchLines();
    Assert.Equal(new[]
    {
      "🔄 Clock drift compensation (Single): sdr drift",
      "🔄 Clock drift compensation (Single): bt drift",
      "🔬 PipeWire OnProcess: heartbeat",
      "BluetoothAudioSource state = Playing",
    }, sink.Take());
  }

  /// <summary>
  /// ARCH-3c moved the Cast outputs from <c>Radio.Infrastructure.Audio.Outputs</c>, which LOG-2's
  /// <c>Radio.Infrastructure.Audio</c> override held at Warning, to <c>Radio.Audio.Cast</c>, which would
  /// otherwise fall under <c>Radio</c> (Information). Cast logs per connection and per stream, so the
  /// project got its own override. Each logging category the moved code writes through is filtered
  /// exactly as its old category is: Debug and Information dropped, Warning kept.
  /// </summary>
  [Theory]
  [InlineData(false, "GoogleCastOutput")]
  [InlineData(false, "HttpStreamOutput")]
  [InlineData(false, "ConfigStoreCastDeviceVolumeStore")]
  [InlineData(true, "GoogleCastOutput")]
  [InlineData(true, "HttpStreamOutput")]
  [InlineData(true, "ConfigStoreCastDeviceVolumeStore")]
  public void CastOutputs_KeepTheLevelTheyHadAsInfrastructureAudio(bool withDeployOverlay, string type)
  {
    var config = Load(withDeployOverlay);
    var switches = LogLevelSwitches.FromConfiguration(config);
    var sink = new Collector();
    using var logger = ApiLoggerConfiguration.Build(config, switches).WriteTo.Sink(sink).CreateLogger();

    Assert.Equal(LogEventLevel.Warning, switches.Get("Radio.Audio.Cast")!.Level);
    foreach (var category in new[] { "Radio.Infrastructure.Audio.Outputs." + type, "Radio.Audio.Cast." + type })
    {
      var log = logger.ForContext(Constants.SourceContextPropertyName, category);
      log.Debug("debug " + category);
      log.Information("info " + category);
      log.Warning("warn " + category);
    }

    Assert.Equal(new[]
    {
      "warn Radio.Infrastructure.Audio.Outputs." + type,
      "warn Radio.Audio.Cast." + type,
    }, sink.Take());
  }

  /// <summary>
  /// ARCH-5b moved the engine from <c>Radio.Infrastructure.Audio.SoundFlow</c>, LOG-2's Information carve-out
  /// under the <c>Radio.Infrastructure.Audio</c> Warning hold, to <c>Radio.Audio.SoundFlow</c>, and the carve-out
  /// moved with it. Each category the engine logs through (its four <c>ILogger&lt;T&gt;</c>; the tap modifiers
  /// write through the engine's) keeps Information and drops Debug, as before. Without the override the level
  /// would still be Information (from <c>Radio</c>), but the engine would lose its own runtime switch (LOG-5), and
  /// raising <c>Radio</c> would raise it: the switch assertion is what catches that.
  /// </summary>
  [Theory]
  [InlineData(false, typeof(SoundFlowAudioEngine))]
  [InlineData(false, typeof(SoundFlowDeviceManager))]
  [InlineData(false, typeof(SoundFlowMasterMixer))]
  [InlineData(false, typeof(SoundFlowPlaybackService))]
  [InlineData(true, typeof(SoundFlowAudioEngine))]
  [InlineData(true, typeof(SoundFlowDeviceManager))]
  [InlineData(true, typeof(SoundFlowMasterMixer))]
  [InlineData(true, typeof(SoundFlowPlaybackService))]
  public void Engine_KeepsTheInformationCarveOutItHadAsInfrastructureAudioSoundFlow(bool withDeployOverlay, Type type)
  {
    var config = Load(withDeployOverlay);
    var switches = LogLevelSwitches.FromConfiguration(config);
    var sink = new Collector();
    using var logger = ApiLoggerConfiguration.Build(config, switches).WriteTo.Sink(sink).CreateLogger();
    string category = type.FullName!;

    Assert.StartsWith("Radio.Audio.SoundFlow.", category);
    Assert.Equal(LogEventLevel.Information, switches.Get("Radio.Audio.SoundFlow")!.Level);
    Assert.Null(switches.Get("Radio.Infrastructure.Audio.SoundFlow"));
    var log = logger.ForContext(Constants.SourceContextPropertyName, category);
    log.Debug("debug");
    log.Information("info");
    log.Warning("warn");

    Assert.Equal(new[] { "info", "warn" }, sink.Take());
  }

  /// <summary>
  /// ARCH-5b: the source base classes moved to <c>Radio.Audio.SoundFlow.Sources</c>, but they log through the
  /// <c>ILogger</c> the derived source passes in, and the derived sources stayed in
  /// <c>Radio.Infrastructure.Audio.Sources</c>. Those categories are unchanged, and stay under LOG-2's
  /// <c>Radio.Infrastructure.Audio</c> Warning hold: Information dropped, Warning kept. The first assertion
  /// pins that each source's category is still the string it was.
  /// </summary>
  [Theory]
  [InlineData(typeof(BluetoothAudioSource), "Radio.Infrastructure.Audio.Sources.Primary.BluetoothAudioSource")]
  [InlineData(typeof(FilePlayerAudioSource), "Radio.Infrastructure.Audio.Sources.Primary.FilePlayerAudioSource")]
  [InlineData(typeof(GenericUSBAudioSource), "Radio.Infrastructure.Audio.Sources.Primary.GenericUSBAudioSource")]
  [InlineData(typeof(SDRRadioAudioSource), "Radio.Infrastructure.Audio.Sources.Primary.SDRRadioAudioSource")]
  [InlineData(typeof(TestToneAudioSource), "Radio.Infrastructure.Audio.Sources.Primary.TestToneAudioSource")]
  [InlineData(typeof(VinylAudioSource), "Radio.Infrastructure.Audio.Sources.Primary.VinylAudioSource")]
  [InlineData(typeof(AudioFileEventSource), "Radio.Infrastructure.Audio.Sources.Events.AudioFileEventSource")]
  [InlineData(typeof(TTSEventSource), "Radio.Infrastructure.Audio.Sources.Events.TTSEventSource")]
  public void DerivedSources_StayUnderTheAudioWarningHold(Type source, string category)
  {
    Assert.Equal(category, source.FullName);
    var config = Load(withDeployOverlay: true);
    var switches = LogLevelSwitches.FromConfiguration(config);
    var sink = new Collector();
    using var logger = ApiLoggerConfiguration.Build(config, switches).WriteTo.Sink(sink).CreateLogger();

    var log = logger.ForContext(Constants.SourceContextPropertyName, category);
    log.Information("info");
    log.Warning("warn");

    Assert.Equal(new[] { "warn" }, sink.Take());
  }

  private sealed class Collector : ILogEventSink
  {
    private readonly List<string> _messages = new();

    public void Emit(LogEvent logEvent)
    {
      lock (_messages) { _messages.Add(logEvent.MessageTemplate.Text); }
    }

    public string[] Take()
    {
      lock (_messages)
      {
        var copy = _messages.ToArray();
        _messages.Clear();
        return copy;
      }
    }
  }
}
