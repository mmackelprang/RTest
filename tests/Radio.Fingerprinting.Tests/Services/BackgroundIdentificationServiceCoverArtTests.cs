using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Radio.Fingerprinting.Events;
using Radio.Fingerprinting.Abstractions;
using Radio.Fingerprinting.Services;
using Radio.Fingerprinting.Models;

namespace Radio.Fingerprinting.Tests.Services;

/// <summary>
/// ARCH-4: a SongRec match's cover art is stored through the host's <see cref="ICoverArtCache"/>, and the raised
/// <see cref="TrackIdentifiedEventArgs"/> carries the host's path instead of the CDN URL. With no cache registered
/// the CDN URL is kept, which is why the console's registration is pinned separately
/// (<c>CoverArtCacheRegistrationTests</c>).
/// </summary>
/// <remarks>
/// One cycle each, through <c>RunOneCycleWithResultForTestingAsync</c>, with a tap and SongRec that answer at once:
/// the cycle is the rendezvous, so no assertion depends on a timer.
/// </remarks>
public class BackgroundIdentificationServiceCoverArtTests
{
  private const string CdnUrl = "https://is1-ssl.mzstatic.com/image/thumb/cover.jpg/400x400cc.jpg";
  private const string CachedPath = "/api/albumart/0123456789abcdef.jpg";

  [Fact]
  public async Task Match_WithACoverArtCache_RaisesTheCachedPath()
  {
    var cache = new Mock<ICoverArtCache>();
    cache.Setup(c => c.SaveFromUrlAsync(CdnUrl)).ReturnsAsync(CachedPath);

    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(services => services.AddSingleton(cache.Object));

    Assert.Equal(CachedPath, raised.Track.CoverArtUrl);
    cache.Verify(c => c.SaveFromUrlAsync(CdnUrl), Times.Once);
  }

  [Fact]
  public async Task Match_WhenTheCacheCannotStoreTheImage_KeepsTheCdnUrl()
  {
    var cache = new Mock<ICoverArtCache>();
    cache.Setup(c => c.SaveFromUrlAsync(CdnUrl)).ReturnsAsync((string?)null);

    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(services => services.AddSingleton(cache.Object));

    Assert.Equal(CdnUrl, raised.Track.CoverArtUrl);
  }

  /// <summary>A cache that throws costs the art its local copy, not the identification.</summary>
  [Fact]
  public async Task Match_WhenTheCacheThrows_StillRaisesTheMatch_WithTheCdnUrl()
  {
    var cache = new Mock<ICoverArtCache>();
    cache.Setup(c => c.SaveFromUrlAsync(CdnUrl)).ThrowsAsync(new HttpRequestException("CDN unreachable"));

    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(services => services.AddSingleton(cache.Object));

    Assert.Equal(CdnUrl, raised.Track.CoverArtUrl);
    Assert.Equal("Boys of Summer", raised.Track.Title);
  }

  [Fact]
  public async Task Match_WithNoCoverArtCacheRegistered_KeepsTheCdnUrl()
  {
    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(_ => { });

    Assert.Equal(CdnUrl, raised.Track.CoverArtUrl);
  }

  private static async Task<TrackIdentifiedEventArgs> RunOneMatchAsync(Action<IServiceCollection> register)
  {
    var services = new ServiceCollection();
    services.AddSingleton<IAudioSampleProvider>(new ImmediateTap());
    services.AddSingleton<ISongRecRecognitionService>(new MatchingSongRec(new TrackMetadata
    {
      Id = Guid.NewGuid().ToString(),
      Title = "Boys of Summer",
      Artist = "Don Henley",
      CoverArtUrl = CdnUrl,
      Source = MetadataSource.Shazam,
      CreatedAt = DateTime.UtcNow,
      UpdatedAt = DateTime.UtcNow
    }));
    register(services);
    var monitor = new Mock<IOptionsMonitor<FingerprintingOptions>>();
    monitor.Setup(o => o.CurrentValue).Returns(new FingerprintingOptions { SampleDurationSeconds = 1 });

    using var service = new BackgroundIdentificationService(
      NullLogger<BackgroundIdentificationService>.Instance, services.BuildServiceProvider(), monitor.Object)
    {
      TimeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero))
    };
    var events = new List<TrackIdentifiedEventArgs>();
    service.TrackIdentified += (_, e) => events.Add(e);

    var cycle = await service.RunOneCycleWithResultForTestingAsync();

    Assert.True(cycle.CalledRecognizer);
    return Assert.Single(events);
  }

  /// <summary>A radio tap whose capture returns one short buffer at once.</summary>
  private sealed class ImmediateTap : IAudioSampleProvider
  {
    public PlaySource SourceType => PlaySource.Radio;
    public string SourceName => "Immediate";
    public DateTime? CurrentTrackStartedUtc => null;
    public bool IsActive => true;
    public string? SourceFilePath => null;
    public bool NeedsFingerprintingLookup => true;

    public Task<AudioSampleBuffer?> CaptureAsync(TimeSpan duration, CancellationToken ct = default) =>
      Task.FromResult<AudioSampleBuffer?>(new AudioSampleBuffer
      {
        Samples = new float[96],
        SampleRate = 48000,
        Channels = 2,
        Duration = TimeSpan.FromMilliseconds(1),
        SourceName = SourceName
      });
  }

  private sealed class MatchingSongRec(TrackMetadata track) : ISongRecRecognitionService
  {
    public bool IsAvailable => true;

    public Task<SongRecRecognitionResult> RecognizeAsync(AudioSampleBuffer samples, CancellationToken ct = default) =>
      Task.FromResult(SongRecRecognitionResult.Matched(track));
  }
}
