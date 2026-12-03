using Radio.Core.Utilities;

namespace Radio.Core.Tests.Utilities;

/// <summary>
/// Tests for <see cref="ImageMimeSniffer"/>. The first four moved from <c>AlbumArtCacheServiceTests</c> when the
/// detection left <c>AlbumArtCacheService</c> (ARCH-5a), renamed from <c>DetectMimeFromBytes_*</c> with the
/// method and otherwise unchanged; the WebP case is new, since that branch had no test.
/// </summary>
public class ImageMimeSnifferTests
{
  [Fact]
  public void Detect_Png_ReturnsCorrectMime()
  {
    var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    Assert.Equal("image/png", ImageMimeSniffer.Detect(pngBytes));
  }

  [Fact]
  public void Detect_Jpeg_ReturnsCorrectMime()
  {
    var jpegBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
    Assert.Equal("image/jpeg", ImageMimeSniffer.Detect(jpegBytes));
  }

  [Fact]
  public void Detect_Unknown_ReturnsNull()
  {
    var unknownBytes = new byte[] { 0x00, 0x01, 0x02, 0x03 };
    Assert.Null(ImageMimeSniffer.Detect(unknownBytes));
  }

  [Fact]
  public void Detect_TooShort_ReturnsNull()
  {
    Assert.Null(ImageMimeSniffer.Detect(new byte[] { 0xFF }));
  }

  [Fact]
  public void Detect_WebP_ReturnsCorrectMime()
  {
    // "RIFF" + 4-byte size + "WEBP"
    var webpBytes = new byte[] { 0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50 };
    Assert.Equal("image/webp", ImageMimeSniffer.Detect(webpBytes));
  }
}
