using Microsoft.Extensions.Logging;
using Moq;
using Radio.Infrastructure.Audio;

namespace Radio.Infrastructure.Tests.Audio;

public class AlbumArtCacheServiceTests : IDisposable
{
  private readonly AlbumArtCacheService _service;
  private readonly string _testCacheDir;

  public AlbumArtCacheServiceTests()
  {
    // Use a unique temp directory per test instance to avoid conflicts
    _testCacheDir = Path.Combine(Path.GetTempPath(), $"albumart_test_{Guid.NewGuid():N}");
    Directory.CreateDirectory(_testCacheDir);

    var logger = new Mock<ILogger<AlbumArtCacheService>>().Object;
    _service = new AlbumArtCacheService(logger);
  }

  public void Dispose()
  {
    _service.Dispose();
    // Clean up test cache dir (the default ./data/albumart dir)
    try
    {
      var defaultDir = Path.Combine(".", "data", "albumart");
      if (Directory.Exists(defaultDir))
      {
        foreach (var file in Directory.EnumerateFiles(defaultDir, "*.jpg")
          .Concat(Directory.EnumerateFiles(defaultDir, "*.png")))
        {
          // Only delete files we created in this test (recent files)
          var info = new FileInfo(file);
          if ((DateTime.UtcNow - info.CreationTimeUtc).TotalMinutes < 1)
          {
            try { info.Delete(); } catch { }
          }
        }
      }
    }
    catch { }
  }

  [Fact]
  public async Task SaveAsync_CreatesFile_ReturnsRelativeUrl()
  {
    var imageData = CreateTestJpegBytes();
    var result = await _service.SaveAsync(imageData, "image/jpeg");

    Assert.StartsWith("/api/albumart/", result);
    Assert.EndsWith(".jpg", result);
  }

  [Fact]
  public async Task SaveAsync_PngMimeType_ReturnsPngExtension()
  {
    var imageData = CreateTestPngBytes();
    var result = await _service.SaveAsync(imageData, "image/png");

    Assert.EndsWith(".png", result);
  }

  [Fact]
  public async Task SaveAsync_SameContent_ReturnsSameUrl()
  {
    var imageData = CreateTestJpegBytes();

    var result1 = await _service.SaveAsync(imageData, "image/jpeg");
    var result2 = await _service.SaveAsync(imageData, "image/jpeg");

    Assert.Equal(result1, result2);
  }

  [Fact]
  public async Task SaveAsync_DifferentContent_ReturnsDifferentUrls()
  {
    var imageData1 = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02 };
    var imageData2 = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x03, 0x04 };

    var result1 = await _service.SaveAsync(imageData1, "image/jpeg");
    var result2 = await _service.SaveAsync(imageData2, "image/jpeg");

    Assert.NotEqual(result1, result2);
  }

  [Fact]
  public async Task GetFilePath_ExistingFile_ReturnsPath()
  {
    var imageData = CreateTestJpegBytes();
    var url = await _service.SaveAsync(imageData, "image/jpeg");
    var filename = url.Split('/').Last();

    var path = _service.GetFilePath(filename);

    Assert.NotNull(path);
    Assert.True(File.Exists(path));
  }

  [Fact]
  public void GetFilePath_MissingFile_ReturnsNull()
  {
    var path = _service.GetFilePath("nonexistent.jpg");

    Assert.Null(path);
  }

  [Fact]
  public void GetFilePath_PathTraversal_ReturnsNull()
  {
    Assert.Null(_service.GetFilePath("../../../etc/passwd"));
    Assert.Null(_service.GetFilePath("..\\..\\secrets.json"));
  }

  [Fact]
  public void GetFilePath_EmptyFilename_ReturnsNull()
  {
    Assert.Null(_service.GetFilePath(""));
    Assert.Null(_service.GetFilePath(null!));
  }

  [Fact]
  public void CleanupExpired_RemovesOldFiles_PreservesRecent()
  {
    // Create files directly in the cache dir for testing cleanup
    var cacheDir = Path.Combine(".", "data", "albumart");
    Directory.CreateDirectory(cacheDir);

    var oldFile = Path.Combine(cacheDir, "old_test_cleanup.jpg");
    var recentFile = Path.Combine(cacheDir, "recent_test_cleanup.jpg");

    File.WriteAllBytes(oldFile, new byte[] { 0xFF, 0xD8 });
    File.WriteAllBytes(recentFile, new byte[] { 0xFF, 0xD8 });

    // Set old file to 8 days ago
    File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-8));

    _service.CleanupExpired();

    Assert.False(File.Exists(oldFile));
    Assert.True(File.Exists(recentFile));

    // Cleanup
    try { File.Delete(recentFile); } catch { }
  }

  /// <summary>AUD-115: a copy still in the cache is reusable, and reusing it restarts its 7-day expiry.</summary>
  [Fact]
  public async Task TryReuse_CachedCopy_ReturnsTrue_AndRefreshesItsRetention()
  {
    var url = await _service.SaveAsync(UniqueBytes(), "image/jpeg");
    var path = _service.GetFilePath(url.Split('/').Last())!;
    // Six days, not eight: a sweep run by a parallel test must not remove the file before TryReuse sees it.
    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-6));

    Assert.True(_service.TryReuse(url));

    // The refreshed timestamp is what pins the touch.
    Assert.True(DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromHours(1));
    File.Delete(path);
  }

  [Fact]
  public async Task TryReuse_CopyNoLongerCached_ReturnsFalse()
  {
    var url = await _service.SaveAsync(UniqueBytes(), "image/jpeg");
    File.Delete(_service.GetFilePath(url.Split('/').Last())!);

    Assert.False(_service.TryReuse(url));
  }

  [Theory]
  [InlineData("https://is1-ssl.mzstatic.com/image/thumb/cover.jpg/400x400cc.jpg")]
  [InlineData("/images/default-album-art.png")]
  [InlineData("/api/albumart/")]
  [InlineData("/api/albumart/../appsettings.json")]
  [InlineData("/api/albumart/..\\appsettings.json")]
  [InlineData("")]
  public void TryReuse_PathThatIsNotThisCachesCopy_ReturnsFalse(string servedPath)
  {
    Assert.False(_service.TryReuse(servedPath));
  }

  [Fact]
  public void GetContentTypeFromExtension_ReturnsCorrectTypes()
  {
    Assert.Equal("image/jpeg", AlbumArtCacheService.GetContentTypeFromExtension("jpg"));
    Assert.Equal("image/jpeg", AlbumArtCacheService.GetContentTypeFromExtension("jpeg"));
    Assert.Equal("image/png", AlbumArtCacheService.GetContentTypeFromExtension("png"));
    Assert.Equal("image/webp", AlbumArtCacheService.GetContentTypeFromExtension("webp"));
    Assert.Equal("application/octet-stream", AlbumArtCacheService.GetContentTypeFromExtension("bmp"));
  }

  private static byte[] CreateTestJpegBytes()
  {
    // Minimal JPEG-like bytes (not valid JPEG, but enough for our tests)
    return new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
  }

  /// <summary>Bytes no other test writes, so the content-addressed file is this test's alone.</summary>
  private static byte[] UniqueBytes() => [0xFF, 0xD8, 0xFF, 0xE0, .. Guid.NewGuid().ToByteArray()];

  private static byte[] CreateTestPngBytes()
  {
    // PNG magic bytes
    return new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
  }
}
