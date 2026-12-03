using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Fingerprinting.Data;
using Radio.Fingerprinting.Models;
using Radio.Infrastructure.Audio.Fingerprinting.Data;

namespace Radio.Fingerprinting.Tests.Data;

/// <summary>
/// AUD-115: <see cref="SqliteTrackMetadataRepository.FindRecentCoverArtUrlsAsync"/> against the console's schema —
/// which rows count as the same song, and what "most recent" means.
/// </summary>
public sealed class SqliteTrackMetadataRepositoryCoverArtTests : IAsyncLifetime
{
  private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aud115-repo-{Guid.NewGuid():N}.db");
  private readonly FingerprintDbContext _db;
  private readonly SqliteTrackMetadataRepository _repository;

  public SqliteTrackMetadataRepositoryCoverArtTests()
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

  [Fact]
  public async Task ReturnsEachUrlOnce_NewestFirst_UpToTheLimit()
  {
    await InsertAsync("Song", "Band", "/api/albumart/a.jpg", "2026-10-01T10:00:00.0000000Z");
    await InsertAsync("Song", "Band", "/api/albumart/b.jpg", "2026-10-02T10:00:00.0000000Z");
    await InsertAsync("Song", "Band", "/api/albumart/a.jpg", "2026-10-03T10:00:00.0000000Z");
    await InsertAsync("Song", "Band", "/api/albumart/c.jpg", "2026-09-01T10:00:00.0000000Z");

    var two = await _repository.FindRecentCoverArtUrlsAsync("Song", "Band", MetadataSource.Shazam, 2);
    var all = await _repository.FindRecentCoverArtUrlsAsync("Song", "Band", MetadataSource.Shazam, 10);

    // a.jpg's newest row (10-03) beats b.jpg's only row (10-02), though a.jpg was first stored earlier.
    Assert.Equal(new[] { "/api/albumart/a.jpg", "/api/albumart/b.jpg" }, two);
    Assert.Equal(new[] { "/api/albumart/a.jpg", "/api/albumart/b.jpg", "/api/albumart/c.jpg" }, all);
  }

  /// <summary>
  /// A value written with an offset is compared as a time: 10:30+02:00 is 08:30 UTC, older than 09:00Z, although
  /// it sorts after it as text.
  /// </summary>
  [Fact]
  public async Task MostRecent_IsComparedAsATime_NotAsText()
  {
    await InsertAsync("Song", "Band", "/api/albumart/offset.jpg", "2026-10-01T10:30:00.0000000+02:00");
    await InsertAsync("Song", "Band", "/api/albumart/utc.jpg", "2026-10-01T09:00:00.0000000Z");

    var urls = await _repository.FindRecentCoverArtUrlsAsync("Song", "Band", MetadataSource.Shazam, 10);

    Assert.Equal(new[] { "/api/albumart/utc.jpg", "/api/albumart/offset.jpg" }, urls);
  }

  [Fact]
  public async Task MatchesTitleAndArtist_IgnoringAsciiCaseAndSurroundingSpaces_AndNothingElse()
  {
    await InsertAsync("  song ", "BAND  ", "/api/albumart/same.jpg", "2026-10-01T10:00:00.0000000Z");
    await InsertAsync("Song - Live", "Band", "/api/albumart/live.jpg", "2026-10-02T10:00:00.0000000Z");
    await InsertAsync("Song", "Band & Friends", "/api/albumart/other-artist.jpg", "2026-10-03T10:00:00.0000000Z");
    await InsertAsync("Song", "Band", "/api/albumart/avrcp.jpg", "2026-10-04T10:00:00.0000000Z",
      MetadataSource.Avrcp);
    await InsertAsync("Song", "Band", null, "2026-10-05T10:00:00.0000000Z");
    await InsertAsync("Song", "Band", "", "2026-10-06T10:00:00.0000000Z");

    var urls = await _repository.FindRecentCoverArtUrlsAsync(" Song ", "Band", MetadataSource.Shazam, 10);

    Assert.Equal(new[] { "/api/albumart/same.jpg" }, urls);
  }

  /// <summary>NOCASE folds ASCII only, so a non-ASCII letter in another case is a miss — never a wrong match.</summary>
  [Fact]
  public async Task NonAsciiLetterInAnotherCase_IsNoMatch()
  {
    await InsertAsync("Über", "Band", "/api/albumart/u.jpg", "2026-10-01T10:00:00.0000000Z");

    Assert.Empty(await _repository.FindRecentCoverArtUrlsAsync("über", "Band", MetadataSource.Shazam, 10));
    Assert.Equal(
      new[] { "/api/albumart/u.jpg" },
      await _repository.FindRecentCoverArtUrlsAsync("Über", "band", MetadataSource.Shazam, 10));
  }

  /// <summary>
  /// A URL also carried by a row of the same source under another artist is dropped, newest or not; one shared
  /// only with this artist's other songs (the same album's cover) is kept. Rows of another source do not count.
  /// </summary>
  [Fact]
  public async Task UrlAlsoCarriedUnderAnotherArtist_IsNotReturned()
  {
    await InsertAsync("Song", "Band", "/api/albumart/crossed.jpg", "2026-10-03T10:00:00.0000000Z");
    await InsertAsync("Other Song", "Other Band", "/api/albumart/crossed.jpg", "2026-09-01T10:00:00.0000000Z");
    await InsertAsync("Song", "Band", "/api/albumart/album.jpg", "2026-10-02T10:00:00.0000000Z");
    await InsertAsync("Sister Song", " band ", "/api/albumart/album.jpg", "2026-10-01T10:00:00.0000000Z");
    await InsertAsync("Song", "Band", "/api/albumart/avrcp-shared.jpg", "2026-10-01T09:00:00.0000000Z");
    await InsertAsync("Anything", "Someone Else", "/api/albumart/avrcp-shared.jpg", "2026-10-01T08:00:00.0000000Z",
      MetadataSource.Avrcp);

    var urls = await _repository.FindRecentCoverArtUrlsAsync("Song", "Band", MetadataSource.Shazam, 10);

    Assert.Equal(new[] { "/api/albumart/album.jpg", "/api/albumart/avrcp-shared.jpg" }, urls);
  }

  [Fact]
  public async Task NoMatchingRow_ReturnsEmpty()
  {
    var urls = await _repository.FindRecentCoverArtUrlsAsync("Song", "Band", MetadataSource.Shazam, 10);

    Assert.Empty(urls);
  }

  private async Task InsertAsync(
    string title, string artist, string? art, string updatedAt, MetadataSource source = MetadataSource.Shazam)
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
    cmd.Parameters.AddWithValue("@At", updatedAt);
    await cmd.ExecuteNonQueryAsync();
  }
}
