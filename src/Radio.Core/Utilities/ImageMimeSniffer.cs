namespace Radio.Core.Utilities;

/// <summary>
/// Detects an image's MIME type from its leading magic bytes.
/// </summary>
/// <remarks>
/// Was <c>AlbumArtCacheService.DetectMimeFromBytes</c> (internal, Radio.Infrastructure) until ARCH-5a. It moved
/// here so a caller that holds only <see cref="Interfaces.IAlbumArtCacheService"/> (Radio.Bluetooth.Windows'
/// media-session watcher) can detect a MIME type without naming the concrete cache. Behaviour unchanged.
/// </remarks>
public static class ImageMimeSniffer
{
  /// <summary>
  /// Returns <c>image/png</c>, <c>image/jpeg</c> or <c>image/webp</c> from the magic bytes, or <c>null</c> when the
  /// data is shorter than four bytes or matches none of them.
  /// </summary>
  public static string? Detect(byte[] data)
  {
    if (data.Length < 4)
    {
      return null;
    }

    // PNG: 0x89 0x50 0x4E 0x47
    if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
    {
      return "image/png";
    }

    // JPEG: 0xFF 0xD8
    if (data[0] == 0xFF && data[1] == 0xD8)
    {
      return "image/jpeg";
    }

    // WebP: RIFF....WEBP
    if (data.Length >= 12 && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46
        && data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
    {
      return "image/webp";
    }

    return null;
  }
}
