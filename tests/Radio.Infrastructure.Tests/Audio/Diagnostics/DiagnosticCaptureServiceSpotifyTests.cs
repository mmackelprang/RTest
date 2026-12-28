using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Radio.Core.Interfaces.Audio;
using Radio.Infrastructure.Audio.Diagnostics;

namespace Radio.Infrastructure.Tests.Audio.Diagnostics;

/// <summary>Spotify's audio must never be recorded (docs/SPOTIFY.md).</summary>
public class DiagnosticCaptureServiceSpotifyTests
{
  private AudioSourceType _active = AudioSourceType.Radio;
  private readonly DiagnosticCaptureService _service;

  public DiagnosticCaptureServiceSpotifyTests()
  {
    var source = new Mock<IAudioSource>();
    source.Setup(s => s.Type).Returns(() => _active);
    var manager = new Mock<IAudioManager>();
    manager.Setup(m => m.ActiveSource).Returns(source.Object);
    _service = new DiagnosticCaptureService(NullLogger<DiagnosticCaptureService>.Instance, Mock.Of<IAudioEngine>(), manager.Object);
  }

  [Fact]
  public void SpotifyPartWayThrough_DropsTheRecording_EvenIfItIsLeftAgain()
  {
    var session = _service.CreateSession("post-modifiers", 1);
    session.Start();
    session.AddSamples([0.1f, 0.1f]);
    _active = AudioSourceType.Spotify;
    session.AddSamples([0.2f, 0.2f]);
    _active = AudioSourceType.Radio;
    session.AddSamples([0.3f, 0.3f]);

    Assert.Equal(0, session.CapturedSamples);
    var ex = Assert.Throws<InvalidOperationException>(() => _service.ThrowIfSpotify([session]));
    Assert.Contains("during the capture", ex.Message);
  }

  [Fact]
  public void WithoutSpotify_TheRecordingIsKept()
  {
    var session = _service.CreateSession("post-modifiers", 1);
    session.Start();
    session.AddSamples([0.1f, 0.1f]);
    _active = AudioSourceType.Vinyl;
    session.AddSamples([0.3f, 0.3f]);

    Assert.Equal(4, session.CapturedSamples);
    _service.ThrowIfSpotify([session]);
  }
}
