using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Radio.Audio.Cast;
using Radio.Configuration.Abstractions;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.SoundFlow;

namespace Radio.Infrastructure.Tests.Audio.SoundFlow;

/// <summary>
/// ARCH-5b: <see cref="SoundFlowAudioEngine.TearDownCastOutputAsync"/> closes the Cast connection by testing its
/// Cast output for <see cref="IDisconnectableAudioOutput"/>. It used to test for the concrete
/// <see cref="GoogleCastOutput"/>, which made the engine reference <c>Radio.Audio.Cast</c>. Nothing else would
/// notice if <see cref="GoogleCastOutput"/> stopped implementing the interface: the tear-down would stop the
/// output and leave the receiver connection open, without a word. These pin both halves.
/// </summary>
public class CastDisconnectContractTests
{
  [Fact]
  public void GoogleCastOutput_IsADisconnectableOutput()
  {
    Assert.True(typeof(IDisconnectableAudioOutput).IsAssignableFrom(typeof(GoogleCastOutput)));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task TearDownCastOutputAsync_StopsThenDisconnects_PassingAutomaticAttemptThrough(bool automaticAttempt)
  {
    var engine = CreateBareEngine();
    var calls = new List<string>();
    var cast = new Mock<IAudioOutput>(MockBehavior.Loose);
    cast.SetupGet(c => c.State).Returns(AudioOutputState.Streaming);
    cast.Setup(c => c.StopAsync(It.IsAny<CancellationToken>()))
      .Callback(() => calls.Add("stop"))
      .Returns(Task.CompletedTask);
    cast.As<IDisconnectableAudioOutput>()
      .Setup(c => c.DisconnectAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
      .Callback((bool automatic, CancellationToken _) => calls.Add($"disconnect:{automatic}"))
      .Returns(Task.CompletedTask);
    engine.AttachOutputCoordination(cast.Object, httpOutput: null, configManager: null);

    await engine.TearDownCastOutputAsync(CancellationToken.None, automaticAttempt);

    Assert.Equal(new[] { "stop", $"disconnect:{automaticAttempt}" }, calls);
  }

  private static SoundFlowAudioEngine CreateBareEngine()
  {
    // As SoundFlowAudioEngineActiveOutputTests: the tear-down needs no MiniAudio initialization.
    var options = new Mock<IOptions<AudioEngineOptions>>();
    options.Setup(o => o.Value).Returns(new AudioEngineOptions
    {
      SampleRate = 48000,
      Channels = 2,
      BufferSize = 1024,
      EnableHotPlugDetection = false
    });
    var audioPreferences = new Mock<IOptionsMonitor<AudioPreferences>>();
    audioPreferences.Setup(x => x.CurrentValue).Returns(new AudioPreferences());
    var audioOutputOptions = new Mock<IOptionsMonitor<AudioOutputOptions>>();
    audioOutputOptions.Setup(x => x.CurrentValue).Returns(new AudioOutputOptions());

    var deviceManager = new SoundFlowDeviceManager(
      new Mock<ILogger<SoundFlowDeviceManager>>().Object,
      new Mock<IConfigurationManager>().Object,
      audioPreferences.Object,
      audioOutputOptions.Object);

    return new SoundFlowAudioEngine(
      new Mock<ILogger<SoundFlowAudioEngine>>().Object,
      options.Object,
      new SoundFlowMasterMixer(new Mock<ILogger<SoundFlowMasterMixer>>().Object),
      deviceManager);
  }
}
