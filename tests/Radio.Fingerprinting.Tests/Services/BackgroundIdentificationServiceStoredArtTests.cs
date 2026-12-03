using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Radio.Core.Configuration;
using Radio.Fingerprinting.Abstractions;
using Radio.Fingerprinting.Data;
using Radio.Fingerprinting.Events;
using Radio.Fingerprinting.Models;
using Radio.Fingerprinting.Services;
using Radio.Infrastructure.Audio.Fingerprinting.Data;

namespace Radio.Fingerprinting.Tests.Services;

/// <summary>
/// AUD-115: a SongRec match whose reply carried no cover art reuses art already stored for the same song — read
/// from a real fingerprint database (the console's schema, <see cref="FingerprintDbContext"/>) through the real
/// <see cref="SqliteTrackMetadataRepository"/> — when the host's cache still holds that copy.
/// </summary>
/// <remarks>
/// One cycle each, through <c>RunOneCycleWithResultForTestingAsync</c>, with a tap and SongRec that answer at once:
/// the cycle is the rendezvous, so no assertion depends on a timer. Each test owns a database file under the temp
/// directory, so the class is safe to run in parallel.
/// </remarks>
public sealed class BackgroundIdentificationServiceStoredArtTests : IAsyncLifetime
{
  private const string Title = "Hungry Like the Wolf";
  private const string Artist = "Duran Duran";
  private const string NewerArt = "/api/albumart/09c3e049f07f97a4.jpg";
  private const string OlderArt = "/api/albumart/24088fcbb61df4a0.jpg";
  private static readonly DateTime Earlier = new(2026, 10, 12, 18, 0, 0, DateTimeKind.Utc);
  private static readonly DateTime Later = new(2026, 11, 29, 18, 0, 0, DateTimeKind.Utc);

  private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aud115-{Guid.NewGuid():N}.db");
  private readonly FingerprintDbContext _db;
  private readonly SqliteTrackMetadataRepository _repository;

  public BackgroundIdentificationServiceStoredArtTests()
  {
    var pathResolver = new DatabasePathResolver(Options.Create(new DatabaseOptions
    {
      RootPath = Path.GetDirectoryName(_dbPath)!,
      FingerprintingSubdirectory = "",
      FingerprintingFileName = Path.GetFileName(_dbPath)
    }));
    _db = new FingerprintDbContext(NullLogger<FingerprintDbContext>.Instance, pathResolver);
    _repository = new SqliteTrackMetadataRepository(NullLogger<SqliteTrackMetadataRepository>.Instance, _db);
  }

  public Task InitializeAsync() => _db.InitializeAsync();

  public async Task DisposeAsync()
  {
    await _db.DisposeAsync();
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try
    {
      File.Delete(_dbPath);
    }
    catch (IOException)
    {
      // Best effort: a temp file left behind does not affect another test.
    }
  }

  // --- Acceptance 1: stored art for the same song is published ---

  [Fact]
  public async Task ArtlessMatch_WithStoredArtForTheSameSong_PublishesTheNewestStoredCopy_AndLogsTheReuse()
  {
    // The stored rows differ from the match in case and surrounding spaces only.
    await InsertAsync(" hungry like the wolf ", "DURAN DURAN", MetadataSource.Shazam, OlderArt, Earlier);
    await InsertAsync(Title, Artist, MetadataSource.Shazam, NewerArt, Later);
    var cache = new FakeCoverArtCache(OlderArt, NewerArt);
    var logger = new ListLogger<BackgroundIdentificationService>();

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(cache, logger);

    Assert.Equal(NewerArt, raised.Track.CoverArtUrl);
    string reuse = Assert.Single(logger.Lines(LogLevel.Information), l => l.StartsWith("Reusing stored cover art"));
    Assert.Contains(NewerArt, reuse);
    // The identification line shows what was published, not "(none)".
    Assert.Contains(logger.Lines(LogLevel.Information),
      l => l.StartsWith("Identified track") && l.Contains(NewerArt));
  }

  [Fact]
  public async Task ArtlessMatch_WhenTheNewestStoredCopyIsGone_PublishesAnOlderOneThatIsStillCached()
  {
    await InsertAsync(Title, Artist, MetadataSource.Shazam, OlderArt, Earlier);
    await InsertAsync(Title, Artist, MetadataSource.Shazam, NewerArt, Later);
    var cache = new FakeCoverArtCache(OlderArt);

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(cache);

    Assert.Equal(OlderArt, raised.Track.CoverArtUrl);
  }

  /// <summary>
  /// A repeat match suppressed as a duplicate is not raised, so it must not look up, refresh or log a reuse
  /// either: the reuse line would describe art that was never published.
  /// </summary>
  [Fact]
  public async Task SuppressedDuplicateMatch_DoesNotConsultTheStore_OrLogAReuse()
  {
    await InsertAsync(Title, Artist, MetadataSource.Shazam, NewerArt, Later);
    var cache = new FakeCoverArtCache(NewerArt);
    var logger = new ListLogger<BackgroundIdentificationService>();
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 14, 57, 0, TimeSpan.Zero));
    using var service = CreateService(ArtlessMatch(), cache, logger, _repository, clock);
    var events = new List<TrackIdentifiedEventArgs>();
    service.TrackIdentified += (_, e) => events.Add(e);

    var first = await service.RunOneCycleWithResultForTestingAsync();
    // The radio schedule allows the next attempt 15 s after the first started.
    clock.Advance(TimeSpan.FromSeconds(16));
    var second = await service.RunOneCycleWithResultForTestingAsync();

    Assert.True(first.CalledRecognizer);
    Assert.True(second.CalledRecognizer);
    TrackIdentifiedEventArgs raised = Assert.Single(events);
    Assert.Equal(NewerArt, raised.Track.CoverArtUrl);
    Assert.Single(cache.ReuseRequests);
    Assert.Single(logger.Lines(LogLevel.Information), l => l.StartsWith("Reusing stored cover art"));
  }

  // --- Acceptance 2: nothing stored, or nothing still cached, publishes no art ---

  [Fact]
  public async Task ArtlessMatch_WithNothingStored_PublishesNoArt()
  {
    var logger = new ListLogger<BackgroundIdentificationService>();

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(new FakeCoverArtCache(NewerArt), logger);

    Assert.Null(raised.Track.CoverArtUrl);
    Assert.DoesNotContain(logger.Lines(LogLevel.Information), l => l.StartsWith("Reusing stored cover art"));
  }

  [Fact]
  public async Task ArtlessMatch_WhenTheStoredCopyIsNoLongerCached_PublishesNoArt()
  {
    await InsertAsync(Title, Artist, MetadataSource.Shazam, NewerArt, Later);
    var cache = new FakeCoverArtCache();

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(cache);

    Assert.Null(raised.Track.CoverArtUrl);
    Assert.Equal(new[] { NewerArt }, cache.ReuseRequests);
  }

  [Fact]
  public async Task ArtlessMatch_WithNoCoverArtCacheRegistered_PublishesNoArt()
  {
    await InsertAsync(Title, Artist, MetadataSource.Shazam, NewerArt, Later);

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(cache: null);

    Assert.Null(raised.Track.CoverArtUrl);
  }

  [Fact]
  public async Task ArtlessMatch_WhenTheLookupFails_StillRaisesTheMatch_WithNoArt()
  {
    var repository = new Mock<ITrackMetadataRepository>();
    repository
      .Setup(r => r.FindRecentCoverArtUrlsAsync(
        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<MetadataSource>(), It.IsAny<int>(),
        It.IsAny<CancellationToken>()))
      .ThrowsAsync(new InvalidOperationException("database is locked"));
    var logger = new ListLogger<BackgroundIdentificationService>();

    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(
      ArtlessMatch(), new FakeCoverArtCache(NewerArt), logger, repository.Object);

    Assert.Null(raised.Track.CoverArtUrl);
    Assert.Equal(Title, raised.Track.Title);
    Assert.Contains(logger.Lines(LogLevel.Warning), l => l.StartsWith("Could not look up stored cover art"));
  }

  // --- Acceptance 3: another song never lends its art ---

  [Fact]
  public async Task ArtlessMatch_DoesNotBorrowArtFromAnotherSongByTheSameArtist()
  {
    await InsertAsync("Rio", Artist, MetadataSource.Shazam, NewerArt, Later);

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(new FakeCoverArtCache(NewerArt));

    Assert.Null(raised.Track.CoverArtUrl);
  }

  [Fact]
  public async Task ArtlessMatch_DoesNotBorrowArtFromAnotherRecordingWhoseTitleOnlyStartsTheSame()
  {
    await InsertAsync(Title + " - Live", Artist, MetadataSource.Shazam, NewerArt, Later);
    await InsertAsync(Title + " (Remastered)", Artist, MetadataSource.Shazam, OlderArt, Earlier);

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(new FakeCoverArtCache(NewerArt, OlderArt));

    Assert.Null(raised.Track.CoverArtUrl);
  }

  [Fact]
  public async Task ArtlessMatch_DoesNotBorrowArtFromTheSameTitleByAnotherArtist()
  {
    await InsertAsync(Title, "Duran Duran Tribute Band", MetadataSource.Shazam, NewerArt, Later);

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(new FakeCoverArtCache(NewerArt));

    Assert.Null(raised.Track.CoverArtUrl);
  }

  /// <summary>
  /// The carried-over art case: the play history can store a <c>Shazam</c> row for this song holding art the
  /// Bluetooth source was still showing from another artist's song. That art also sits on the other song's own
  /// rows, so it has crossed artists, and is not reused.
  /// </summary>
  [Fact]
  public async Task ArtlessMatch_DoesNotReuseArtThatAlsoBelongsToAnotherArtistsSong()
  {
    await InsertAsync("Time After Time", "Cyndi Lauper", MetadataSource.Shazam, NewerArt, Earlier);
    await InsertAsync(Title, Artist, MetadataSource.Shazam, NewerArt, Later);

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(new FakeCoverArtCache(NewerArt));

    Assert.Null(raised.Track.CoverArtUrl);
  }

  /// <summary>
  /// An <c>Avrcp</c> row's title is the phone's, and its art is whatever an identification filled under it — not
  /// evidence of what this song's art is.
  /// </summary>
  [Fact]
  public async Task ArtlessMatch_DoesNotReuseArtFromARowWhoseTitleCameFromTheSource()
  {
    await InsertAsync(Title, Artist, MetadataSource.Avrcp, NewerArt, Later);
    await InsertAsync(Title, Artist, MetadataSource.FileTag, OlderArt, Earlier);

    TrackIdentifiedEventArgs raised = await RunOneArtlessMatchAsync(new FakeCoverArtCache(NewerArt, OlderArt));

    Assert.Null(raised.Track.CoverArtUrl);
  }

  /// <summary>SongRec's placeholders for a reply with no title or artist name no song.</summary>
  [Fact]
  public async Task ArtlessMatch_WithAPlaceholderTitle_IsNeverLookedUp()
  {
    await InsertAsync(SongRecRecognitionService.UnknownTitle, Artist, MetadataSource.Shazam, NewerArt, Later);
    var cache = new FakeCoverArtCache(NewerArt);

    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(
      ArtlessMatch() with { Title = SongRecRecognitionService.UnknownTitle }, cache);

    Assert.Null(raised.Track.CoverArtUrl);
    Assert.Empty(cache.ReuseRequests);
  }

  // --- Acceptance 4: a match that has art never consults the store ---

  [Fact]
  public async Task MatchWithArt_NeverConsultsTheStore()
  {
    const string cdnUrl = "https://is1-ssl.mzstatic.com/image/thumb/wolf.jpg/400x400cc.jpg";
    var repository = new Mock<ITrackMetadataRepository>();
    var cache = new FakeCoverArtCache(NewerArt) { SavedPath = "/api/albumart/aaaaaaaaaaaaaaaa.jpg" };

    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(
      ArtlessMatch() with { CoverArtUrl = cdnUrl }, cache, repository: repository.Object);

    Assert.Equal("/api/albumart/aaaaaaaaaaaaaaaa.jpg", raised.Track.CoverArtUrl);
    repository.VerifyNoOtherCalls();
    Assert.Empty(cache.ReuseRequests);
  }

  /// <summary>Art the cache could not store keeps Shazam's URL, as before AUD-115; it is still art.</summary>
  [Fact]
  public async Task MatchWithArtTheCacheCannotStore_KeepsItsOwnUrl_AndNeverConsultsTheStore()
  {
    const string cdnUrl = "https://is1-ssl.mzstatic.com/image/thumb/wolf.jpg/400x400cc.jpg";
    await InsertAsync(Title, Artist, MetadataSource.Shazam, NewerArt, Later);
    var cache = new FakeCoverArtCache(NewerArt) { SavedPath = null };

    TrackIdentifiedEventArgs raised = await RunOneMatchAsync(ArtlessMatch() with { CoverArtUrl = cdnUrl }, cache);

    Assert.Equal(cdnUrl, raised.Track.CoverArtUrl);
    Assert.Empty(cache.ReuseRequests);
  }

  // --- Helpers ---

  private Task<TrackIdentifiedEventArgs> RunOneArtlessMatchAsync(
    FakeCoverArtCache? cache, ListLogger<BackgroundIdentificationService>? logger = null) =>
    RunOneMatchAsync(ArtlessMatch(), cache, logger);

  private async Task<TrackIdentifiedEventArgs> RunOneMatchAsync(
    TrackMetadata match,
    FakeCoverArtCache? cache,
    ListLogger<BackgroundIdentificationService>? logger = null,
    ITrackMetadataRepository? repository = null)
  {
    using var service = CreateService(
      match, cache, logger, repository ?? _repository,
      new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 14, 57, 0, TimeSpan.Zero)));
    var events = new List<TrackIdentifiedEventArgs>();
    service.TrackIdentified += (_, e) => events.Add(e);

    var cycle = await service.RunOneCycleWithResultForTestingAsync();

    Assert.True(cycle.CalledRecognizer);
    return Assert.Single(events);
  }

  private static BackgroundIdentificationService CreateService(
    TrackMetadata match,
    FakeCoverArtCache? cache,
    ListLogger<BackgroundIdentificationService>? logger,
    ITrackMetadataRepository repository,
    FakeTimeProvider clock)
  {
    var services = new ServiceCollection();
    services.AddSingleton<IAudioSampleProvider>(new ImmediateTap());
    services.AddSingleton<ISongRecRecognitionService>(new MatchingSongRec(match));
    services.AddSingleton(repository);
    if (cache != null)
    {
      services.AddSingleton<ICoverArtCache>(cache);
    }
    var monitor = new Mock<IOptionsMonitor<FingerprintingOptions>>();
    monitor.Setup(o => o.CurrentValue).Returns(new FingerprintingOptions { SampleDurationSeconds = 1 });

    return new BackgroundIdentificationService(
      (ILogger<BackgroundIdentificationService>?)logger ?? NullLogger<BackgroundIdentificationService>.Instance,
      services.BuildServiceProvider(), monitor.Object)
    {
      TimeProvider = clock
    };
  }

  private static TrackMetadata ArtlessMatch() => new()
  {
    Id = Guid.NewGuid().ToString(),
    Title = Title,
    Artist = Artist,
    Album = "Rio",
    CoverArtUrl = null,
    Source = MetadataSource.Shazam,
    CreatedAt = DateTime.UtcNow,
    UpdatedAt = DateTime.UtcNow
  };

  /// <summary>Writes a row with a chosen UpdatedAt; the repository's own writes stamp the current time.</summary>
  private async Task InsertAsync(string title, string artist, MetadataSource source, string? art, DateTime updatedAt)
  {
    var conn = await _db.GetConnectionAsync();
    await using var cmd = conn.CreateCommand();
    cmd.CommandText = """
      INSERT INTO TrackMetadata (Id, Title, Artist, CoverArtUrl, Source, CreatedAt, UpdatedAt)
      VALUES (@Id, @Title, @Artist, @CoverArtUrl, @Source, @At, @At)
      """;
    cmd.Parameters.AddWithValue("@Id", Guid.NewGuid().ToString());
    cmd.Parameters.AddWithValue("@Title", title);
    cmd.Parameters.AddWithValue("@Artist", artist);
    cmd.Parameters.AddWithValue("@CoverArtUrl", (object?)art ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@Source", source.ToString());
    cmd.Parameters.AddWithValue("@At", updatedAt.ToString("O"));
    await cmd.ExecuteNonQueryAsync();
  }

  /// <summary>A cache holding a fixed set of served paths; records every reuse request.</summary>
  private sealed class FakeCoverArtCache(params string[] present) : ICoverArtCache
  {
    private readonly HashSet<string> _present = [.. present];

    public List<string> ReuseRequests { get; } = [];

    public string? SavedPath { get; init; }

    public Task<string?> SaveFromUrlAsync(string url) => Task.FromResult(SavedPath);

    public bool TryReuse(string servedPath)
    {
      ReuseRequests.Add(servedPath);
      return _present.Contains(servedPath);
    }
  }

  private sealed class ListLogger<T> : ILogger<T>
  {
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IEnumerable<string> Lines(LogLevel level)
    {
      lock (_entries)
      {
        return _entries.Where(e => e.Level == level).Select(e => e.Message).ToList();
      }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
      LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
      lock (_entries)
      {
        _entries.Add((logLevel, formatter(state, exception)));
      }
    }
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
