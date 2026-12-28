using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Radio.Audio.SoundFlow;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Sources.Primary;
using Radio.Infrastructure.Spotify;
using SoundFlow.Enums;
using SoundFlow.Structs;

namespace Radio.Infrastructure.Tests.Spotify;

/// <summary>What is heard just after switching to Spotify, driven block by block without an audio device.</summary>
public class SpotifyCaptureBufferTests
{
  // 20 ms of interleaved stereo at 48 kHz: the block the console captures.
  private const int Block = 1920;

  private static readonly AudioFormat Format = new() { SampleRate = 48000, Channels = 2, Format = SampleFormat.F32 };

  private delegate void Generate(Span<float> buffer, int channels);

  [Fact]
  public async Task AfterAStart_EverySampleIsPlayedOnce_AndSoundStartsWithinHalfASecond()
  {
    var player = Mock.Of<ISpotifyPlayer>(p => p.State == SpotifyPlayerState.Disconnected);
    await using var source = new SpotifyAudioSource(
      NullLogger<SpotifyAudioSource>.Instance, Mock.Of<IAudioDeviceManager>(), player, "Spotify Capture");
    using var generator = source.CreateCaptureGenerator(null!, Format);
    var generate = typeof(BufferedSoundGenerator<float>)
      .GetMethod("GenerateAudio", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
      .CreateDelegate<Generate>(generator);

    // Ten seconds. The capture and the speakers run on one clock, so each takes one block per turn. Each
    // sample carries its own number, so a repeat or a gap shows up as the wrong number.
    var next = 1;
    var expected = 1;
    var silentBlocks = 0;
    var output = new float[Block];
    for (var turn = 0; turn < 500; turn++)
    {
      generator.AddSamples(Enumerable.Range(next, Block).Select(n => (float)n).ToArray());
      next += Block;
      // The speakers' smaller reads make the level rise and fall within a turn, as on the console.
      for (var part = 0; part < 4; part++)
      {
        var slice = output.AsSpan(0, Block / 4);
        generate(slice, 2);
        if (expected == 1 && slice[0] == 0f)
        {
          silentBlocks++;
          continue;
        }

        foreach (var sample in slice)
        {
          Assert.Equal(expected++, sample);
        }
      }
    }

    Assert.Equal(0, generator.GetDiagnostics().TotalCompensated);
    Assert.InRange(silentBlocks * 5, 0, 500);
  }
}
