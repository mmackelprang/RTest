using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Radio.Core.Configuration;
using Radio.Fingerprinting.Events;
using Radio.Core.Interfaces;
using Radio.Fingerprinting;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Fingerprinting.Services;
using Radio.Infrastructure.Audio.Fingerprinting;
using Radio.Infrastructure.Audio.Sources.Primary;
using Radio.Infrastructure.Platform.Bluetooth;
using Radio.Metrics;
using Radio.Fingerprinting.Models;

namespace Radio.Infrastructure.Tests.Audio;

public class BluetoothAudioSourceTests : IAsyncDisposable
{
  private readonly Mock<ILogger<BluetoothAudioSource>> _loggerMock = new();
  private readonly Mock<IAudioDeviceManager> _deviceManagerMock = new();
  private readonly MockBluetoothService _mockBluetooth;
  private readonly Mock<IMetricsCollector> _metricsMock = new();
  private readonly IOptionsMonitor<BluetoothOptions> _options;
  private BluetoothAudioSource _source;

  public BluetoothAudioSourceTests()
  {
    _mockBluetooth = new MockBluetoothService(
      new Mock<ILogger<MockBluetoothService>>().Object);

    var optionsMock = new Mock<IOptionsMonitor<BluetoothOptions>>();
    optionsMock.Setup(o => o.CurrentValue).Returns(new BluetoothOptions
    {
      Enabled = true,
      DeviceName = "TestRadio"
    });
    _options = optionsMock.Object;

    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: null,
      metricsCollector: _metricsMock.Object);
  }

  public async ValueTask DisposeAsync()
  {
    await _source.DisposeAsync();
  }

  [Fact]
  public void MetadataChanged_PropagatesTitle()
  {
    _mockBluetooth.SimulateMetadataChange("Test Song", "Test Artist");

    Assert.Equal("Test Song", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Test Artist", _source.Metadata[StandardMetadataKeys.Artist]);
    Assert.Equal("Mock Album", _source.Metadata[StandardMetadataKeys.Album]);
  }

  [Fact]
  public void MetadataChanged_WithEmptyTitle_SetsNeedsFingerprintingLookup()
  {
    _mockBluetooth.SimulateMetadataChange("", "Some Artist");

    Assert.True(_source.NeedsFingerprintingLookup);
  }

  [Fact]
  public void MetadataChanged_TitleAndArtistWithoutArt_StillNeedsFingerprintingLookup()
  {
    // Call policy: "metadata missing" includes album art, which AVRCP never supplies on the appliance
    // (AUD-17) — so filling in title and artist does not clear the flag; the identification that fetches
    // the art is still wanted. (A track whose art is already resolved does clear it — see
    // MetadataChanged_TrackWhoseArtIsAlreadyResolved_DoesNotNeedFingerprinting.)
    _mockBluetooth.SimulateMetadataChange("", "");
    Assert.True(_source.NeedsFingerprintingLookup);

    _mockBluetooth.SimulateMetadataChange("Song", "Artist");
    Assert.True(_source.NeedsFingerprintingLookup);
  }

  [Fact]
  public void MetadataChanged_RecordsMetric()
  {
    _mockBluetooth.SimulateMetadataChange("Song", "Artist");

    _metricsMock.Verify(m => m.Increment("bluetooth.metadata_updates", 1.0, null), Times.Once);
  }

  [Fact]
  public void DeviceConnected_UpdatesMetadata()
  {
    var device = new BluetoothDeviceInfo
    {
      Address = "AA:BB:CC:DD:EE:FF",
      Name = "My Speaker",
      IsPaired = true,
      IsConnected = true
    };

    _mockBluetooth.SimulateConnection(device);

    Assert.Equal("My Speaker", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("My Speaker", _source.Metadata["Device"]);
    Assert.Equal("AA:BB:CC:DD:EE:FF", _source.Metadata["DeviceAddress"]);
    Assert.True(_source.NeedsFingerprintingLookup);
  }

  [Fact]
  public void DeviceDisconnected_TransitionsToStopped()
  {
    var device = new BluetoothDeviceInfo
    {
      Address = "AA:BB:CC:DD:EE:FF",
      Name = "My Speaker",
      IsPaired = true,
      IsConnected = true
    };

    // First connect, then start playing, then disconnect
    _mockBluetooth.SimulateConnection(device);

    // Simulate the source being in a playing state
    // (We test the state transition logic in OnDeviceDisconnected)
    _mockBluetooth.SimulateDisconnection(device);

    Assert.False(_source.NeedsFingerprintingLookup);
  }

  [Fact]
  public void CaptureStreamRecovered_AfterDisconnect_ReenablesFingerprintingLookup()
  {
    // Regression for: after a BT capture pipeline recovery event, SongRec stops being
    // triggered for new tracks indefinitely (no album art). Root cause: OnDeviceDisconnected
    // clears NeedsFingerprintingLookup, and OnCaptureStreamRecovered did not re-set it —
    // so BackgroundIdentificationService's gate stayed false until service restart.
    var device = new BluetoothDeviceInfo
    {
      Address = "AA:BB:CC:DD:EE:FF",
      Name = "My Speaker",
      IsPaired = true,
      IsConnected = true
    };

    _mockBluetooth.SimulateConnection(device);
    Assert.True(_source.NeedsFingerprintingLookup);

    _mockBluetooth.SimulateDisconnection(device);
    Assert.False(_source.NeedsFingerprintingLookup);

    // Pipeline monitor reports recovery — capture stream is re-established.
    _mockBluetooth.SimulateCaptureStreamRecovered();

    Assert.True(_source.NeedsFingerprintingLookup);
  }

  [Fact]
  public async Task InitializeAsync_WhenNoCaptureDevice_SetsReadyState()
  {
    // MockBluetoothService returns "mock-capture-endpoint" (string, not AudioCaptureDevice)
    // InitializeAsync should set Ready state (waiting for device to connect)

    await _source.InitializeAsync(CancellationToken.None);

    Assert.Equal(AudioSourceState.Ready, _source.State);
  }

  [Fact]
  public async Task InitializeAsync_WhenNoCaptureDevice_DoesNotRecordErrorMetric()
  {
    await _source.InitializeAsync(CancellationToken.None);

    _metricsMock.Verify(m => m.Increment("bluetooth.audio_capture_errors", 1.0, null), Times.Never);
  }

  [Fact]
  public void Source_HasCorrectProperties()
  {
    Assert.Equal("Bluetooth Audio", _source.Name);
    Assert.Equal(AudioSourceType.Bluetooth, _source.Type);
    Assert.False(_source.SupportsNext);
    Assert.False(_source.SupportsPrevious);
    Assert.False(_source.SupportsShuffle);
    Assert.False(_source.SupportsRepeat);
    Assert.False(_source.IsSeekable);
  }

  [Fact]
  public void PlaybackStatusChanged_UpdatesMetadata()
  {
    _mockBluetooth.SimulatePlaybackStatusChange(BluetoothPlaybackStatus.Playing);

    Assert.Equal("Playing", _source.Metadata["PlaybackStatus"]);
  }

  [Fact]
  public async Task InitializeAsync_WhenPlatformManagesAudio_SetsReadyWithoutCapture()
  {
    // Create a mock IBluetoothService that reports IsAudioManagedByPlatform = true
    var platformBtMock = new Mock<IBluetoothService>();
    platformBtMock.Setup(b => b.IsAudioManagedByPlatform).Returns(true);
    platformBtMock.Setup(b => b.StartAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(true);
    platformBtMock.Setup(b => b.ConnectedDevice).Returns(new BluetoothDeviceInfo
    {
      Address = "11:22:33:44:55:66",
      Name = "Test Phone",
      IsPaired = true,
      IsConnected = true
    });

    var source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      platformBtMock.Object,
      _options,
      identificationService: null,
      metricsCollector: _metricsMock.Object);

    await source.InitializeAsync(CancellationToken.None);

    Assert.Equal(AudioSourceState.Ready, source.State);
    Assert.Equal("Test Phone", source.Metadata[StandardMetadataKeys.Title]);
    Assert.True(source.NeedsFingerprintingLookup);

    // GetAudioCaptureDeviceAsync should NOT have been called
    platformBtMock.Verify(b => b.GetAudioCaptureDeviceAsync(It.IsAny<CancellationToken>()), Times.Never);

    await source.DisposeAsync();
  }

  [Fact]
  public void MetadataChanged_NewSongWithoutArt_ClearsPreviousAlbumArt()
  {
    // Simulate Song A with art set via a previous lookup
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A");
    // Manually set album art as if MusicBrainz/SongRec resolved it
    // (source metadata is publicly readable)
    Assert.False(_source.Metadata.ContainsKey(StandardMetadataKeys.AlbumArtUrl));

    // Now simulate Song B arriving — AVRCP without art (the common case)
    _mockBluetooth.SimulateMetadataChange("Song B", "Artist B");

    // AlbumArtUrl should NOT carry over from Song A
    Assert.False(
      _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art)
      && art is string s && !string.IsNullOrEmpty(s),
      "AlbumArtUrl should be cleared when new song arrives without art");
  }

  [Fact]
  public void MockBluetoothService_IsAudioManagedByPlatform_ReturnsFalse()
  {
    Assert.False(_mockBluetooth.IsAudioManagedByPlatform);
  }

  /// <summary>
  /// Fingerprint call policy: "metadata missing" includes album art, and AVRCP never supplies art on the
  /// appliance (AUD-17). So a track whose title and artist are complete still wants the identification
  /// that fetches its art — and that no longer depends on UseShazamForAllSources, which used to be the only
  /// thing between the appliance and losing Bluetooth album art (setting it false killed it, AUD-1).
  /// </summary>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task MetadataChanged_CompleteTitleAndArtistButNoArt_NeedsFingerprinting_WhateverTheRetiredFlag(bool useShazamForAllSources)
  {
    var fpMonitor = new Mock<IOptionsMonitor<FingerprintingOptions>>();
    fpMonitor.Setup(o => o.CurrentValue).Returns(new FingerprintingOptions
    {
      UseShazamForAllSources = useShazamForAllSources
    });

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: null,
      metricsCollector: _metricsMock.Object,
      fingerprintingOptions: fpMonitor.Object);

    // Complete AVRCP text, no art — the appliance's shape.
    _mockBluetooth.SimulateMetadataChange("Known Song", "Known Artist");

    Assert.True(_source.NeedsFingerprintingLookup);
  }

  /// <summary>
  /// Call policy: once a track's art has been resolved, the phone re-publishing the same track restores the
  /// art from the per-track cache — nothing is missing, so it asks for no further identification. A new
  /// track without art asks again.
  /// </summary>
  [Fact]
  public async Task MetadataChanged_TrackWhoseArtIsAlreadyResolved_DoesNotNeedFingerprinting()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Enter Sandman", "Metallica");
    Assert.True(_source.NeedsFingerprintingLookup);

    id.RaiseTrackIdentifiedForTesting(
      SongRecCapturedAt(DateTime.UtcNow, "Enter Sandman", "Metallica", "/api/albumart/sandman.jpg"));
    Assert.Equal("/api/albumart/sandman.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);

    RaiseAvrcp(bt, "Enter Sandman", "Metallica"); // an AVRCP refresh of the same track
    Assert.Equal("/api/albumart/sandman.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
    Assert.False(_source.NeedsFingerprintingLookup);

    RaiseAvrcp(bt, "Fade to Black", "Metallica");
    Assert.True(_source.NeedsFingerprintingLookup);
  }

  // -----------------------------------------------------------------------
  // BT album-art tests — source-supplied art routing + SongRec art routing.
  //
  // Art the Bluetooth service supplies (BluetoothPlaybackMetadata.AlbumArtUrl) goes through
  // AlbumArtCacheService.SaveFromUrlAsync, which returns null for anything it cannot fetch
  // (file://, relative paths — HttpClient throws, caught internally) and a
  // /api/albumart/{hash}.{ext} URL for http(s)://. ⚠ No real service reaches that path on the
  // appliance: LinuxBluetoothService supplies no art (AUD-17). These tests drive it through the
  // mock service to pin the platform-neutral contract.
  // -----------------------------------------------------------------------

  /// <summary>
  /// Minimal IServiceScopeFactory for tests: the scope it produces has no
  /// IPlayHistoryRepository / ITrackMetadataRepository registered, so
  /// UpdateRecentPlayHistoryCoverArtAsync no-ops cleanly via its null guards.
  /// </summary>
  private static IServiceScopeFactory BuildScopeFactory()
  {
    var services = new ServiceCollection();
    return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
  }

  /// <summary>
  /// Builds a real BackgroundIdentificationService (no SongRec, no audio
  /// capture) suitable for raising TrackIdentified via the internal
  /// RaiseTrackIdentifiedForTesting hook.
  /// </summary>
  private static BackgroundIdentificationService BuildIdentificationServiceForTests()
  {
    var services = new ServiceCollection();
    var sp = services.BuildServiceProvider();
    var optionsMonitor = new Mock<IOptionsMonitor<FingerprintingOptions>>();
    optionsMonitor.Setup(o => o.CurrentValue).Returns(new FingerprintingOptions());
    var logger = new Mock<ILogger<BackgroundIdentificationService>>().Object;
    return new BackgroundIdentificationService(logger, sp, optionsMonitor.Object);
  }

  [Fact]
  public async Task MetadataChanged_WithFileSchemeArtUrl_DoesNotStoreRawUrlInMetadata()
  {
    // Arrange — cache mock returns null for file:// (simulating HttpClient
    // NotSupportedException caught inside SaveFromUrlAsync).
    var cacheMock = new Mock<IAlbumArtCacheService>();
    cacheMock
      .Setup(c => c.SaveFromUrlAsync(It.Is<string>(u => u.StartsWith("file://"))))
      .ReturnsAsync((string?)null);

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: null,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    // Act — the Bluetooth service supplies a file:// art URI, which the browser cannot fetch.
    // No real service produces this today (LinuxBluetoothService supplies no art, AUD-17); it
    // pins the platform-neutral consumer's negative case through the mock service.
    _mockBluetooth.SimulateMetadataChange(
      "Song", "Artist",
      albumArtUrl: "file:///data/data/com.android.spotify/cache/art.jpg");

    // Allow the fire-and-forget CacheSourceSuppliedArtAsync task to complete.
    await Task.Delay(200);

    // Assert — AlbumArtUrl must NOT be set to the raw file:// URL. It must
    // be either absent or empty (UI then falls back to the default-art icon).
    var hasArt = _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art);
    Assert.False(
      hasArt && art is string s && s.StartsWith("file://"),
      "Raw file:// AVRCP URL must not be propagated to metadata");

    // And the cache was invoked exactly once for the file:// URL — we route
    // every URL through the cache (rather than scheme-filtering up front) so
    // future schemes (data:, embedded http://localhost servers) work
    // automatically once the cache learns to handle them.
    cacheMock.Verify(c => c.SaveFromUrlAsync(It.Is<string>(u => u.StartsWith("file://"))), Times.Once);
  }

  [Fact]
  public async Task MetadataChanged_WithHttpsArtUrl_StoresCachedRelativeUrl()
  {
    // Arrange — cache mock returns a cached /api/albumart URL.
    var cacheMock = new Mock<IAlbumArtCacheService>();
    cacheMock
      .Setup(c => c.SaveFromUrlAsync("https://example.com/art.jpg"))
      .ReturnsAsync("/api/albumart/abc123.jpg");

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: null,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    // Act — the Bluetooth service supplies an https:// art URL. No real service does today
    // (Linux supplies none, AUD-17); this pins the platform-neutral consumer via the mock.
    _mockBluetooth.SimulateMetadataChange(
      "Song", "Artist",
      albumArtUrl: "https://example.com/art.jpg");
    await Task.Delay(200);  // let the fire-and-forget CacheSourceSuppliedArtAsync complete

    // Assert — metadata holds the cache's relative URL (browser-fetchable).
    Assert.True(_source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art));
    Assert.Equal("/api/albumart/abc123.jpg", art);
    cacheMock.Verify(c => c.SaveFromUrlAsync("https://example.com/art.jpg"), Times.Once);
  }

  [Fact]
  public async Task TrackIdentified_AfterEmptyAvrcp_CachesSongRecCoverArtUrl()
  {
    // Arrange — cache mock returns a /api/albumart URL when called with the
    // SongRec CDN URL. SongRec provides Apple Music CDN URLs which are HTTPS.
    var cacheMock = new Mock<IAlbumArtCacheService>();
    cacheMock
      .Setup(c => c.SaveFromUrlAsync("https://itunes.apple.com/some-art.jpg"))
      .ReturnsAsync("/api/albumart/songrec-abc.jpg");

    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    // AVRCP delivers only Title (Spotify/YouTube-style: Artist empty) — this
    // sets NeedsFingerprintingLookup = true and the SongRec path engages.
    _mockBluetooth.SimulateMetadataChange("Some Song", "", albumArtUrl: null);
    Assert.True(_source.NeedsFingerprintingLookup);

    // Act — SongRec identifies the track later.
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Some Song",
        Artist = "Real Artist",
        CoverArtUrl = "https://itunes.apple.com/some-art.jpg",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));
    await Task.Delay(200);

    // Assert — metadata holds the cached SongRec art URL.
    Assert.True(_source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art));
    Assert.Equal("/api/albumart/songrec-abc.jpg", art);
  }

  [Fact]
  public async Task TrackIdentified_WithNoCoverArtUrl_LeavesAlbumArtUrlAbsent()
  {
    // Arrange — cache mock should NEVER be called (no URL to download).
    var cacheMock = new Mock<IAlbumArtCacheService>(MockBehavior.Strict);

    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    _mockBluetooth.SimulateMetadataChange("Mystery Song", "", albumArtUrl: null);

    // Act — SongRec identifies but has no cover art (track not on Apple Music
    // CDN, or SongRec returned partial metadata).
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Mystery Song",
        Artist = "Mystery Artist",
        CoverArtUrl = null,
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.7));
    await Task.Delay(200);

    // Assert — AlbumArtUrl must be absent (UI shows fallback icon — accepted UX).
    var hasArt = _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art);
    Assert.False(
      hasArt && art is string s && !string.IsNullOrEmpty(s),
      "AlbumArtUrl must remain absent when neither AVRCP nor SongRec provides art");

    // And the cache was never touched (MockBehavior.Strict throws on any unset call).
    cacheMock.VerifyNoOtherCalls();
  }

  // -----------------------------------------------------------------------
  // Resolved-art persistence tests — verify that BT album art survives AVRCP
  // metadata refreshes, track repeats, and the SongRec re-identification
  // window instead of being cleared on every metadata event.
  //
  // BackgroundIdentificationService pre-caches SongRec art to a local
  // /api/albumart/... path before raising TrackIdentified, so the value BT
  // receives is ALREADY browser-fetchable. Re-running SaveFromUrlAsync on it
  // is a no-op that returns null (cache HttpClient has no BaseAddress), so the
  // fix skips the download for non-remote URLs (parity with FilePlayer/SDR).
  // -----------------------------------------------------------------------

  [Fact]
  public async Task TrackIdentified_WithLocalArtPath_DoesNotReDownload()
  {
    // Strict mock — any SaveFromUrlAsync call would throw. The SongRec art is
    // already a local /api/albumart path, so no re-download must occur.
    var cacheMock = new Mock<IAlbumArtCacheService>(MockBehavior.Strict);
    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    _mockBluetooth.SimulateMetadataChange("Song", "Artist", albumArtUrl: null);

    // SongRec identifies the track and hands BT an already-local art path
    // (BackgroundIdentificationService pre-cached it before raising the event).
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Song",
        Artist = "Artist",
        CoverArtUrl = "/api/albumart/local-abc.jpg",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));
    await Task.Delay(200);

    // Metadata holds the local path verbatim — no re-download rewrote it.
    Assert.True(_source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art));
    Assert.Equal("/api/albumart/local-abc.jpg", art);

    // Proves the redundant SaveFromUrlAsync download was skipped (strict mock
    // throws on any unset call).
    cacheMock.VerifyNoOtherCalls();
  }

  [Fact]
  public async Task MetadataRefresh_SameTrack_RestoresResolvedArt()
  {
    // Core regression: a plain AVRCP metadata refresh (no art) for the SAME
    // track that SongRec already resolved must NOT blank out the display.
    var cacheMock = new Mock<IAlbumArtCacheService>(MockBehavior.Strict);
    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    // Song A arrives (no AVRCP art), then SongRec resolves its art.
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A", albumArtUrl: null);
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Song A",
        Artist = "Artist A",
        CoverArtUrl = "/api/albumart/a.jpg",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));
    await Task.Delay(200);
    Assert.True(_source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art1));
    Assert.Equal("/api/albumart/a.jpg", art1);

    // AVRCP fires another metadata update for the SAME track with no art
    // (position tick, player re-announce, etc.). The art must be restored
    // from the per-track cache rather than blanked.
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A", albumArtUrl: null);

    Assert.True(_source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art2));
    Assert.Equal("/api/albumart/a.jpg", art2);
  }

  [Fact]
  public async Task RepeatedTrack_RestoresResolvedArtFromCache()
  {
    // A re-selected/repeated track (duplicate-suppressed by
    // BackgroundIdentificationService, so no new TrackIdentified fires) must
    // still show art — restored from the per-track cache.
    var cacheMock = new Mock<IAlbumArtCacheService>(MockBehavior.Strict);
    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    // Song A resolves its art.
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A", albumArtUrl: null);
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Song A",
        Artist = "Artist A",
        CoverArtUrl = "/api/albumart/a.jpg",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));
    await Task.Delay(200);
    Assert.Equal("/api/albumart/a.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);

    // Switch to Song B — never resolved, so art is absent.
    _mockBluetooth.SimulateMetadataChange("Song B", "Artist B", albumArtUrl: null);
    var hasBArt = _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var bArt);
    Assert.False(
      hasBArt && bArt is string bs && !string.IsNullOrEmpty(bs),
      "Song B never resolved art, so none should be present");

    // Return to Song A (repeat) — no new TrackIdentified fires, but the cache
    // restores the previously-resolved art.
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A", albumArtUrl: null);
    Assert.True(_source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var artBack));
    Assert.Equal("/api/albumart/a.jpg", artBack);
  }

  [Fact]
  public async Task TrackChange_DoesNotLeakPreviousArtOntoNewTrack()
  {
    // Generation guard: switching to a new, unresolved track must clear art —
    // the previous song's art must not leak onto it.
    var cacheMock = new Mock<IAlbumArtCacheService>(MockBehavior.Strict);
    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    // Song A resolves its art.
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A", albumArtUrl: null);
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Song A",
        Artist = "Artist A",
        CoverArtUrl = "/api/albumart/a.jpg",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));
    await Task.Delay(200);
    Assert.Equal("/api/albumart/a.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);

    // Switch to Song B (no art, never cached). The display for Song B must
    // show no art — Song A's art must not carry over.
    _mockBluetooth.SimulateMetadataChange("Song B", "Artist B", albumArtUrl: null);
    await Task.Delay(50);

    var hasArt = _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var art);
    Assert.False(
      hasArt && art is string s && !string.IsNullOrEmpty(s),
      "Song A's art must not leak onto the newly-selected Song B");
  }

  [Fact]
  public async Task PendingArtDownload_CompletingAfterTrackChange_DoesNotLeakButIsCached()
  {
    // The generation guard must stop an art download that was kicked off for
    // Song A but only COMPLETES after the user has already switched to Song B
    // from writing Song A's art onto Song B's live metadata — while still
    // caching it so a later return to Song A restores it. Unlike the other
    // tests, this drives a genuine in-flight race (the download is still
    // pending when the track changes), so it fails if the _trackGeneration
    // guard is removed rather than just exercising the synchronous clear.
    var tcs = new TaskCompletionSource<string?>();
    var cacheMock = new Mock<IAlbumArtCacheService>();
    cacheMock
      .Setup(c => c.SaveFromUrlAsync("https://cdn.example.com/a.jpg"))
      .Returns(tcs.Task);

    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: cacheMock.Object);

    // Song A arrives, SongRec hands back a REMOTE art URL — the download
    // (SaveFromUrlAsync) is now pending on the TCS and has NOT completed.
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A", albumArtUrl: null);
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Song A",
        Artist = "Artist A",
        CoverArtUrl = "https://cdn.example.com/a.jpg",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));

    // While the download is still in flight, the user switches to Song B.
    _mockBluetooth.SimulateMetadataChange("Song B", "Artist B", albumArtUrl: null);

    // NOW the Song A download completes.
    tcs.SetResult("/api/albumart/a.jpg");
    await Task.Delay(200); // let the awaiting continuation run

    // Guard held: Song A's late art must NOT have leaked onto Song B.
    var hasBArt = _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var bArt);
    Assert.False(
      hasBArt && bArt is string bs && !string.IsNullOrEmpty(bs),
      "A late-completing download for the previous track must not write onto the new track");

    // But the art WAS cached — returning to Song A restores it without a new identification.
    _mockBluetooth.SimulateMetadataChange("Song A", "Artist A", albumArtUrl: null);
    Assert.True(_source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out var artBack));
    Assert.Equal("/api/albumart/a.jpg", artBack);
  }

  // -----------------------------------------------------------------------
  // Cross-source contamination tests — BackgroundIdentificationService
  // broadcasts TrackIdentified to EVERY subscriber, not just the source the
  // fingerprinted audio came from. Production regression: while SDR Radio was
  // active, BT overwrote its own AVRCP Title/Artist/Album with the radio's
  // track, so switching to BT showed a song that had played on the radio.
  // -----------------------------------------------------------------------

  [Fact]
  public async Task TrackIdentified_WhileDifferentSourceIsActive_DoesNotOverwriteAvrcpMetadata()
  {
    // Arrange — UseShazamForAllSources ON is the exact production configuration. What the
    // guard protects is that a NON-active source adopts nothing at all: it returns before
    // the per-field merge (AUD-1) and before any bookkeeping.
    var fpMonitor = new Mock<IOptionsMonitor<FingerprintingOptions>>();
    fpMonitor.Setup(o => o.CurrentValue).Returns(new FingerprintingOptions
    {
      UseShazamForAllSources = true
    });

    var identificationService = BuildIdentificationServiceForTests();

    // A DIFFERENT source is the audio manager's active source — the radio.
    var activeSource = new Mock<IAudioSource>().Object;

    await _source.DisposeAsync();
    _source = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      fingerprintingOptions: fpMonitor.Object,
      getActiveSource: () => activeSource);

    // The phone's AVRCP metadata is what BT must keep showing.
    _mockBluetooth.SimulateMetadataChange("Enter Sandman", "Metallica");
    Assert.Equal("Enter Sandman", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Metallica", _source.Metadata[StandardMetadataKeys.Artist]);

    // Act — the radio's audio gets fingerprinted and the event is broadcast to
    // every subscriber, BT included.
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Radio Song",
        Artist = "Radio Artist",
        Album = "Radio Album",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));

    // Assert — BT kept its own AVRCP metadata; the radio's track did not leak in.
    Assert.Equal("Enter Sandman", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Metallica", _source.Metadata[StandardMetadataKeys.Artist]);

    // ⚠ Since AUD-1 the two asserts above hold with or without the guard — supplied fields
    // survive the per-field merge either way. What discriminates is state ONLY the handler
    // body writes: it records the confidence and clears the lookup flag the gate set.
    Assert.False(_source.Metadata.ContainsKey("IdentificationConfidence"));
    Assert.True(_source.NeedsFingerprintingLookup);
  }

  [Fact]
  public async Task TrackIdentified_WhileThisSourceIsActive_StillUpdatesMetadata()
  {
    // The guard must not break the normal path: when BT *is* the active source the
    // identification is still processed — but since AUD-1 "processed" means missing fields
    // are filled and supplied ones are kept, not that AVRCP metadata is replaced.
    var fpMonitor = new Mock<IOptionsMonitor<FingerprintingOptions>>();
    fpMonitor.Setup(o => o.CurrentValue).Returns(new FingerprintingOptions
    {
      UseShazamForAllSources = true
    });

    var identificationService = BuildIdentificationServiceForTests();

    await _source.DisposeAsync();
    BluetoothAudioSource? active = null;
    active = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      _mockBluetooth,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      fingerprintingOptions: fpMonitor.Object,
      getActiveSource: () => active);
    _source = active;

    _mockBluetooth.SimulateMetadataChange("Enter Sandman", "Metallica");

    // Act — BT's own audio is fingerprinted.
    identificationService.RaiseTrackIdentifiedForTesting(new TrackIdentifiedEventArgs(
      new TrackMetadata
      {
        Id = Guid.NewGuid().ToString(),
        Title = "Shazam Title",
        Artist = "Shazam Artist",
        Album = "Shazam Album",
        Source = MetadataSource.Shazam,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
      },
      confidence: 0.95));

    // Assert — every field AVRCP supplied survives (MockBluetoothService.SimulateMetadataChange
    // always supplies Album = "Mock Album"), and the handler ran to completion rather than
    // being short-circuited by the active-source guard: the gate set
    // NeedsFingerprintingLookup because the track has no art, and nothing else in this fixture
    // clears it but the handler body.
    Assert.Equal("Enter Sandman", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Metallica", _source.Metadata[StandardMetadataKeys.Artist]);
    Assert.Equal("Mock Album", _source.Metadata[StandardMetadataKeys.Album]);
    Assert.Equal(0.95, _source.Metadata["IdentificationConfidence"]);
    Assert.False(_source.NeedsFingerprintingLookup);
  }

  // -----------------------------------------------------------------------
  // AUD-1: per-FIELD precedence (owner decision 2026-09-08). "When metadata is
  // available from the audio source, use the source metadata. When one or more is
  // missing, use fingerprinting to augment the missing data." Title, artist, album and
  // cover art are each decided on their own; empty, whitespace and placeholder values
  // count as missing.
  //
  // ⚠ WHY THESE TESTS PLAY THE SOURCE, and the tests above do not. BluetoothAudioSource
  // has TWO TrackIdentified handlers: its own, and USBAudioSourceBase's, which the base
  // constructor subscribes FIRST. The base handler returns unless the source is Playing or
  // Paused — so in a fixture that never plays, it is inert, and a test can pass while the
  // live box (where the source IS Playing) runs a second, unconditional overwrite. The
  // 2026-09-10 production log shows both firing on one identification:
  //   "Updating Bluetooth Audio metadata from fingerprinting: …"  (the base)
  //   "Shazam metadata replaced AVRCP for BT: …"                  (this class)
  // So these tests reach Playing through the real PlayAsync, on the platform-managed arm
  // (no capture object needed), with BT as the active source — the live shape.
  //
  // Art writes here are synchronous: a local /api/albumart path skips the download, and
  // an https URL resolves through a mock whose task is already complete, so no test below
  // waits on a timer.
  // -----------------------------------------------------------------------

  private async Task<(Mock<IBluetoothService> Bt, BackgroundIdentificationService Id)> PlayActiveSourceAsync(
    IAlbumArtCacheService? albumArtCache = null)
  {
    var fpMonitor = new Mock<IOptionsMonitor<FingerprintingOptions>>();
    fpMonitor.Setup(o => o.CurrentValue).Returns(new FingerprintingOptions
    {
      // The appliance's effective value (its SQLite config store holds
      // fingerprinting:useShazamForAllSources|true). Not read since the fingerprint call policy.
      UseShazamForAllSources = true
    });

    var identificationService = BuildIdentificationServiceForTests();
    var btMock = BuildBtMock(capture: null, new CaptureAcquisitionProbe(), platformManaged: true);

    await _source.DisposeAsync();
    BluetoothAudioSource? active = null;
    active = new BluetoothAudioSource(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      btMock.Object,
      _options,
      identificationService: identificationService,
      metricsCollector: _metricsMock.Object,
      serviceScopeFactory: BuildScopeFactory(),
      albumArtCache: albumArtCache,
      fingerprintingOptions: fpMonitor.Object,
      getActiveSource: () => active);
    _source = active;

    await _source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, _source.State);
    return (btMock, identificationService);
  }

  private static void RaiseAvrcp(
    Mock<IBluetoothService> btMock, string title, string artist, string album = "", string? albumArtUrl = null) =>
    btMock.Raise(b => b.MetadataChanged += null, btMock.Object, new BluetoothPlaybackMetadata
    {
      Title = title,
      Artist = artist,
      Album = album,
      AlbumArtUrl = albumArtUrl
    });

  private static TrackIdentifiedEventArgs SongRec(
    string title, string artist, string? album = null, string? coverArtUrl = null) =>
    new(new TrackMetadata
    {
      Id = Guid.NewGuid().ToString(),
      Title = title,
      Artist = artist,
      Album = album,
      CoverArtUrl = coverArtUrl,
      Source = MetadataSource.Shazam,
      CreatedAt = DateTime.UtcNow,
      UpdatedAt = DateTime.UtcNow
    }, confidence: 0.95);

  private static TrackIdentifiedEventArgs SongRecCapturedAt(
    DateTime captureStartedAt, string title, string artist, string? coverArtUrl) =>
    new(SongRec(title, artist, coverArtUrl: coverArtUrl).Track, confidence: 0.95, captureStartedAt);

  /// <summary>
  /// AUD-33: a result sampled from the previous track and delivered after the phone moved on must not
  /// land on the new track. On Bluetooth that matters more than on files: the art would be cached under
  /// the NEW track's key, and duplicate suppression can hold off the correcting identification for minutes.
  /// </summary>
  [Fact]
  public async Task Aud33_ResultSampledBeforeATrackChange_IsNotApplied()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Song A", "Artist A");
    var captureStartedAt = DateTime.UtcNow;

    await Task.Delay(20); // the track change happens strictly after the capture began
    RaiseAvrcp(bt, "Song B", "Artist B");
    id.RaiseTrackIdentifiedForTesting(
      SongRecCapturedAt(captureStartedAt, "Song A", "Artist A", "/api/albumart/song-a.jpg"));

    Assert.False(_source.Metadata.ContainsKey(StandardMetadataKeys.AlbumArtUrl));
    Assert.Equal("Song B", _source.Metadata[StandardMetadataKeys.Title]);
    // Still wants an identification of the track that IS playing.
    Assert.True(_source.NeedsFingerprintingLookup);
  }

  /// <summary>
  /// The service marks a result as recently identified before raising it. AVRCP can trail the audio,
  /// so a dropped result may name the track now playing — which must not then be suppressed as a
  /// duplicate, or BT's only art source stays silent for the whole window.
  /// </summary>
  [Fact]
  public async Task Aud33_DroppedResult_IsForgottenByDuplicateSuppression()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Song A", "Artist A");
    var captureStartedAt = DateTime.UtcNow;
    await Task.Delay(20);
    RaiseAvrcp(bt, "Song B", "Artist B");
    var stale = SongRecCapturedAt(captureStartedAt, "Song B", "Artist B", "/api/albumart/song-b.jpg");
    id.MarkAsRecentlyIdentifiedForTesting(stale.Track, stale.Confidence);

    id.RaiseTrackIdentifiedForTesting(stale);

    Assert.False(id.IsSuppressedAsDuplicateForTesting(stale.Track));
  }

  [Fact]
  public async Task Aud33_AppliedResult_StaysSuppressedAsADuplicate()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Song A", "Artist A");
    var fresh = SongRecCapturedAt(DateTime.UtcNow, "Song A", "Artist A", "/api/albumart/song-a.jpg");
    id.MarkAsRecentlyIdentifiedForTesting(fresh.Track, fresh.Confidence);

    id.RaiseTrackIdentifiedForTesting(fresh);

    Assert.True(id.IsSuppressedAsDuplicateForTesting(fresh.Track));
  }

  /// <summary>
  /// AUD-34, the first review scenario: a capture starts on another source, the listener switches to
  /// BT, and the phone resumes the SAME song as its last session — no AVRCP key change, so AUD-33's
  /// stamp does not move. The activation stamp is what drops it. (The 2026-09-06 "Spirit In The Sky"
  /// misidentification had this shape.) Times are explicit, so nothing here races a clock.
  /// </summary>
  [Fact]
  public async Task Aud34_SameSongAfterASwitchBack_ResultSampledBeforeActivation_IsNotApplied()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Enter Sandman", "Metallica");
    DateTime captureStartedAt = DateTime.UtcNow;

    _source.MarkActivated(captureStartedAt.AddSeconds(1));
    RaiseAvrcp(bt, "Enter Sandman", "Metallica"); // the phone re-publishes the same track
    id.RaiseTrackIdentifiedForTesting(
      SongRecCapturedAt(captureStartedAt, "Spirit In The Sky", "Norman Greenbaum", "/api/albumart/sits.jpg"));

    Assert.False(_source.Metadata.ContainsKey(StandardMetadataKeys.AlbumArtUrl));
    Assert.Equal("Enter Sandman", _source.Metadata[StandardMetadataKeys.Title]);
  }

  /// <summary>
  /// AUD-34: before BT's first AVRCP event its own stamp is 0 ("unknown"), which AUD-33 treated as
  /// never stale — exactly the window after a connect when residual audio from the previous source is
  /// most likely. Never stamped now means "started at activation".
  /// </summary>
  [Fact]
  public async Task Aud34_BeforeTheFirstAvrcpEvent_ActivationIsTheBoundary()
  {
    var (_, id) = await PlayActiveSourceAsync();
    object titleBefore = _source.Metadata[StandardMetadataKeys.Title];
    _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out object? artBefore);
    DateTime activatedAt = DateTime.UtcNow;
    _source.MarkActivated(activatedAt);

    id.RaiseTrackIdentifiedForTesting(
      SongRecCapturedAt(activatedAt.AddSeconds(-1), "Spirit In The Sky", "Norman Greenbaum", "/api/albumart/sits.jpg"));

    Assert.Equal(titleBefore, _source.Metadata[StandardMetadataKeys.Title]);
    _source.Metadata.TryGetValue(StandardMetadataKeys.AlbumArtUrl, out object? artAfter);
    Assert.Equal(artBefore, artAfter);
  }

  /// <summary>AUD-34 control: a sample begun after the activation is BT's own and still applies.</summary>
  [Fact]
  public async Task Aud34_ResultSampledAfterActivation_IsApplied()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    DateTime activatedAt = DateTime.UtcNow;
    _source.MarkActivated(activatedAt);
    RaiseAvrcp(bt, "Song A", "Artist A");

    id.RaiseTrackIdentifiedForTesting(
      SongRecCapturedAt(DateTime.UtcNow.AddSeconds(1), "Song A", "Artist A", "/api/albumart/song-a.jpg"));

    Assert.Equal("/api/albumart/song-a.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
  }

  /// <summary>
  /// An AVRCP refresh of the SAME track (the phone re-publishing its metadata) is not a track change,
  /// so a result sampled before the refresh still applies.
  /// </summary>
  [Fact]
  public async Task Aud33_AvrcpRefreshOfTheSameTrack_DoesNotDropAnInFlightResult()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Song A", "Artist A");
    var captureStartedAt = DateTime.UtcNow;

    await Task.Delay(20);
    RaiseAvrcp(bt, "Song A", "Artist A");
    id.RaiseTrackIdentifiedForTesting(
      SongRecCapturedAt(captureStartedAt, "Song A", "Artist A", "/api/albumart/song-a.jpg"));

    Assert.Equal("/api/albumart/song-a.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
  }

  /// <summary>
  /// The row's thesis, and today's ~99% album-art path in one test: AVRCP supplies the
  /// text, AVRCP never supplies art on the appliance (AUD-17), so the identification
  /// contributes the art and nothing else.
  /// ⚠ Note what this pins: a MIS-identification's art lands on the phone's correct title,
  /// because art is missing and the rule has no notion of whether the identification is of
  /// the same track. Whether to require the identified artist to match AVRCP's before taking
  /// its art is an open owner question, not something this row decided; the refresh test
  /// below is what keeps such art from sticking.
  /// </summary>
  [Fact]
  public async Task Aud1_AvrcpSuppliesAllText_KeepsEveryField_AndTakesOnlyTheArt()
  {
    var (bt, id) = await PlayActiveSourceAsync();

    // The live 2026-09-06 defect: SongRec misidentified residual radio audio seconds
    // after a BT reconnect and replaced the phone's correct metadata.
    RaiseAvrcp(bt, "Enter Sandman (Remastered)", "Metallica", "Metallica (Remastered)");

    id.RaiseTrackIdentifiedForTesting(
      SongRec("Spirit In The Sky", "Norman Greenbaum", "Spirit In The Sky", "/api/albumart/songrec.jpg"));

    Assert.Equal("Enter Sandman (Remastered)", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Metallica", _source.Metadata[StandardMetadataKeys.Artist]);
    Assert.Equal("Metallica (Remastered)", _source.Metadata[StandardMetadataKeys.Album]);
    Assert.Equal("/api/albumart/songrec.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
  }

  /// <summary>
  /// Per-field, the common Bluetooth shape: most phones publish no album, so AVRCP writes
  /// "" under the key (BluetoothPlaybackMetadata.Album defaults to string.Empty and
  /// OnMetadataChanged writes it through unguarded). "" is missing — the album is filled;
  /// the title and artist AVRCP did supply are not touched.
  /// </summary>
  [Fact]
  public async Task Aud1_EmptyAvrcpAlbum_FillsTheAlbumOnly()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Enter Sandman (Remastered)", "Metallica", album: "");
    Assert.Equal("", _source.Metadata[StandardMetadataKeys.Album]);

    id.RaiseTrackIdentifiedForTesting(SongRec("Enter Sandman", "Metallica Tribute Band", "Metallica"));

    Assert.Equal("Metallica", _source.Metadata[StandardMetadataKeys.Album]);
    Assert.Equal("Enter Sandman (Remastered)", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Metallica", _source.Metadata[StandardMetadataKeys.Artist]);
  }

  /// <summary>
  /// The mirror image: an empty or whitespace-only AVRCP title is missing and gets filled,
  /// while the artist AVRCP did supply stays. This is the case an earlier revision of the
  /// AUD-1 plan would have regressed (BT's old preserve branch filled cover art only).
  /// </summary>
  [Theory]
  [InlineData("")]
  [InlineData("   ")]
  public async Task Aud1_MissingAvrcpTitle_FillsTheTitleOnly(string avrcpTitle)
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, avrcpTitle, "Some Artist", "Some Album");

    id.RaiseTrackIdentifiedForTesting(SongRec("Enter Sandman", "Metallica", "Metallica"));

    Assert.Equal("Enter Sandman", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Some Artist", _source.Metadata[StandardMetadataKeys.Artist]);
    Assert.Equal("Some Album", _source.Metadata[StandardMetadataKeys.Album]);
  }

  /// <summary>
  /// No AVRCP at all — a phone streaming A2DP with no media player attached. What the
  /// source holds is our OWN placeholders: the connected device's name as the title
  /// (SetConnectedDeviceMetadata / InitializeAsync), "--" for artist and album, and the
  /// fallback art path. None of that is the source reporting a track, so all of it is
  /// missing and everything is filled. Regression guard: this passes before AUD-1 too
  /// (the overwrite wrote everything), and must keep passing after.
  /// </summary>
  [Fact]
  public async Task Aud1_NoAvrcpAtAll_DeviceNamePlaceholders_AreAllFilled()
  {
    var (_, id) = await PlayActiveSourceAsync();
    Assert.Equal("Test Phone", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal(StandardMetadataKeys.DefaultArtist, _source.Metadata[StandardMetadataKeys.Artist]);

    id.RaiseTrackIdentifiedForTesting(
      SongRec("Heart and Soul", "Huey Lewis & The News", "Sports", "/api/albumart/0f924e4c2dd0504e.jpg"));

    Assert.Equal("Heart and Soul", _source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Huey Lewis & The News", _source.Metadata[StandardMetadataKeys.Artist]);
    Assert.Equal("Sports", _source.Metadata[StandardMetadataKeys.Album]);
    Assert.Equal("/api/albumart/0f924e4c2dd0504e.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
  }

  /// <summary>
  /// Art an earlier IDENTIFICATION supplied is not source metadata, so a later
  /// identification refreshes it — as every identification did before AUD-1. Without this, a
  /// single misidentification (the 2026-09-06 incident: residual radio audio matched seconds
  /// after a reconnect) would pin the wrong art to the AVRCP title|artist key, because
  /// OnMetadataChanged restores cached art on every refresh and the art would never again
  /// read as missing. Found by AUD-1's pre-merge review.
  /// </summary>
  [Fact]
  public async Task Aud1_FingerprintSuppliedArt_IsRefreshedByALaterIdentification()
  {
    var (bt, id) = await PlayActiveSourceAsync();
    RaiseAvrcp(bt, "Enter Sandman (Remastered)", "Metallica");

    id.RaiseTrackIdentifiedForTesting(SongRec("Spirit In The Sky", "Norman Greenbaum", coverArtUrl: "/api/albumart/wrong.jpg"));
    Assert.Equal("/api/albumart/wrong.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);

    id.RaiseTrackIdentifiedForTesting(SongRec("Enter Sandman", "Metallica", coverArtUrl: "/api/albumart/right.jpg"));
    Assert.Equal("/api/albumart/right.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);

    // And the correction is what the resolved-art cache now restores on an AVRCP refresh.
    RaiseAvrcp(bt, "Enter Sandman (Remastered)", "Metallica");
    Assert.Equal("/api/albumart/right.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
    Assert.Equal("Enter Sandman (Remastered)", _source.Metadata[StandardMetadataKeys.Title]);
  }

  /// <summary>
  /// Art the SOURCE supplied survives an AVRCP refresh as source art: restored from the
  /// resolved-art cache with its provenance, it is still not replaceable by an identification.
  /// </summary>
  [Fact]
  public async Task Aud1_AvrcpArt_RestoredFromCache_IsStillNotReplaced()
  {
    var cacheMock = new Mock<IAlbumArtCacheService>();
    cacheMock.Setup(c => c.SaveFromUrlAsync("https://example.com/existing.jpg"))
             .ReturnsAsync("/api/albumart/existing.jpg");

    var (bt, id) = await PlayActiveSourceAsync(cacheMock.Object);
    RaiseAvrcp(bt, "Enter Sandman (Remastered)", "Metallica", albumArtUrl: "https://example.com/existing.jpg");
    // A plain refresh of the same track with no art: the cache restores the source-supplied art (mock service; no real producer on Linux, AUD-17).
    RaiseAvrcp(bt, "Enter Sandman (Remastered)", "Metallica");
    Assert.Equal("/api/albumart/existing.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);

    id.RaiseTrackIdentifiedForTesting(SongRec("Enter Sandman", "Metallica", coverArtUrl: "/api/albumart/songrec.jpg"));

    Assert.Equal("/api/albumart/existing.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
  }

  /// <summary>
  /// Art the source already has is not replaced — whether SongRec offers different art or
  /// none at all. ⚠ Honest scope: the Bluetooth service supplies no art on the appliance
  /// (AUD-17), so there this rule never fires — art restored from the resolved-art cache there is
  /// always identification art, which a later identification may refresh. The https path used here
  /// goes through the mock service and pins the platform-neutral contract.
  /// </summary>
  [Theory]
  [InlineData("/api/albumart/songrec.jpg")]
  [InlineData(null)]
  public async Task Aud1_ArtAlreadyInPlace_IsNotReplaced(string? songRecArt)
  {
    var cacheMock = new Mock<IAlbumArtCacheService>();
    cacheMock.Setup(c => c.SaveFromUrlAsync("https://example.com/existing.jpg"))
             .ReturnsAsync("/api/albumart/existing.jpg");

    var (bt, id) = await PlayActiveSourceAsync(cacheMock.Object);
    RaiseAvrcp(bt, "Enter Sandman (Remastered)", "Metallica", albumArtUrl: "https://example.com/existing.jpg");
    Assert.Equal("/api/albumart/existing.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);

    id.RaiseTrackIdentifiedForTesting(SongRec("Enter Sandman", "Metallica", coverArtUrl: songRecArt));

    Assert.Equal("/api/albumart/existing.jpg", _source.Metadata[StandardMetadataKeys.AlbumArtUrl]);
  }

  // -----------------------------------------------------------------------
  // Branch-dispatch coverage (TEST-2). These enter through the real event path
  // — DeviceConnected -> OnDeviceConnected (:361) -> TryAcquireAudioCaptureAsync
  // (:370) -> the real `capture is ...` arms at :486 / :497 — rather than by
  // calling ApplyDeferredCaptureState directly. That distinction is the point of
  // the row: entering at the method executes the state decision without executing
  // the dispatch, which reads as coverage and is not. docs/testing.md § Test Seams.
  //
  // RouteCaptureThroughMixerAsync (:524) is reached and no-ops because
  // _playbackService is null (an optional ctor parameter this fixture does not
  // pass), so both of its arms fall through (:538, :579).
  //
  // ⚠⚠ THIS IS NOT A TRIPWIRE, and an earlier revision of this comment claimed it
  // was — that a change making routing unconditional would "break loudly" here.
  // It would not, and the claim is refuted by two facts in the code. First,
  // ApplyDeferredCaptureState runs BEFORE routing in both arms (:489 then :495,
  // :500 then :506), so the state and the capture assignment every assertion below
  // reads are already committed by the time routing runs. Second,
  // TryAcquireAudioCaptureAsync wraps its whole body in a catch-all that only logs
  // (:513-516), so anything routing throws — an NRE on a null _playbackService
  // included — is swallowed. Both together mean such a change fails SILENTLY here
  // and every assertion still passes. NOTHING IN THESE TESTS PINS ROUTING. Said
  // plainly because a comment asserting a guard the code does not enforce is the
  // defect class this row was filed on top of.
  //
  // The DISPATCH therefore calls nothing on
  // the capture mock — but the mock is not untouched: `await using` runs
  // DisposeAsyncCore (:291-296), which unsubscribes OnAudioProcessed and Disposes an
  // AudioCaptureDevice, and _WhilePlaying_ calls Stop() on one deliberately (below).
  //
  // ⚠ The arms are told apart by GetSoundComponent(), not by state alone. Only
  // the :497 arm assigns SoundComponent, so :486 leaves GetSoundComponent()
  // throwing and :497 leaves it returning the exact object the mock handed over.
  // State alone would not distinguish the two arms from each other, and would not
  // distinguish either from the `else` at :508 landing the source in Ready by a
  // different route — which is precisely the vacuous shape this row exists to
  // prevent.
  //
  // ⚠⚠ GetSoundComponent() is a COMPLETE discriminator for :497 and only HALF a
  // discriminator for :486, and the difference is what this row is about. For :497,
  // the exact object coming back is conclusive — no other path could produce it. For
  // :486, a throwing GetSoundComponent() rules out :497 but is equally true of the
  // `else` at :508, which assigns nothing at all. So ruling out the `else` for the
  // AudioCaptureDevice case is each test's own job, and each does it differently:
  // _AndLandsReady by the Ready state (the `else` never calls
  // ApplyDeferredCaptureState, so a source that entered Created would still be
  // Created), and _WhilePlaying_ — where the state is Playing before and after
  // either way — by pausing and verifying Stop() reached the assigned _captureDevice.
  // Only with both halves does every assertion below pin WHICH arm ran.
  //
  // These sources are built with a Mock<IBluetoothService> rather than the
  // fixture's MockBluetoothService, whose GetAudioCaptureDeviceAsync returns a
  // bare string and so can only ever reach the `else`. They are NOT the fixture's
  // _source and DisposeAsync does not cover them — each test disposes its own.
  // -----------------------------------------------------------------------

  /// <summary>
  /// Counts calls into <c>GetAudioCaptureDeviceAsync</c> so a test can synchronize on
  /// the acquisition having been observed rather than on elapsed time, and so the
  /// first (pre-connect) acquisition can be told from the deferred one.
  /// </summary>
  private sealed class CaptureAcquisitionProbe
  {
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);
    /// <summary>Records a call and returns its 1-based ordinal.</summary>
    public int Record() => Interlocked.Increment(ref _calls);
  }

  /// <summary>
  /// Builds a Bluetooth service mock whose capture acquisition returns
  /// <paramref name="capture"/>.
  /// <para>
  /// The first <paramref name="nullAcquisitions"/> calls answer null instead. That is not
  /// a convenience — it is what makes the "already Playing" test mean anything.
  /// <c>PlayAsync</c> on a Created source runs <c>InitializeAsync</c>, which consumes the
  /// capture through the OTHER dispatch at :159/:166 and assigns
  /// <c>_captureDevice</c>/<c>SoundComponent</c>; a <c>DeviceConnected</c> raised after
  /// that returns at the "already acquired" guard (:479) and never reaches :486/:497.
  /// Answering null first leaves the source Playing with no capture — the real
  /// scenario #469 is about, a source activated before the phone's A2DP stream existed.
  /// </para>
  /// <para>
  /// ⚠ Two, not one. <c>PlayAsync</c> acquires TWICE on a Created source:
  /// <c>AudioSourceBase.PlayAsync</c> calls <c>InitializeAsync</c> because the state is
  /// Created (<c>:84-87</c>), and <c>PlayCoreAsync</c> then calls it AGAIN because no
  /// capture was established (<c>BluetoothAudioSource.cs:206-209</c>). Deferring only the
  /// first leaves the second one acquiring, and the test silently degrades back into the
  /// vacuous shape described above. Measured, not assumed — the count is asserted below.
  /// </para>
  /// </summary>
  private static Mock<IBluetoothService> BuildBtMock(
    object? capture,
    CaptureAcquisitionProbe probe,
    int nullAcquisitions = 0,
    bool platformManaged = false)
  {
    var btMock = new Mock<IBluetoothService>();
    btMock.Setup(b => b.IsAudioManagedByPlatform).Returns(platformManaged);
    btMock.Setup(b => b.StartAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(true);
    btMock.Setup(b => b.IsCaptureNodeAvailableAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(true);
    btMock.Setup(b => b.GetAudioCaptureDeviceAsync(It.IsAny<CancellationToken>()))
      .Returns(() =>
      {
        var ordinal = probe.Record();
        return Task.FromResult(ordinal <= nullAcquisitions ? null : capture);
      });
    btMock.Setup(b => b.ConnectedDevice).Returns(new BluetoothDeviceInfo
    {
      Address = "AA:BB:CC:DD:EE:FF",
      Name = "Test Phone",
      IsPaired = true,
      IsConnected = true
    });
    // AUD-40: a phone that has an AVRCP controller and obeys. Tests that need a phone with no
    // controller override these two setups.
    btMock.Setup(b => b.PauseMediaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
    btMock.Setup(b => b.PlayMediaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
    return btMock;
  }

  // --- AUD-39: flush the playback buffer only on a real track change ------------------------

  [Fact]
  public async Task MetadataRefresh_ForTheSameTrack_KeepsTheBuffer_AndATrackChangeClearsIt()
  {
    var format = new global::SoundFlow.Structs.AudioFormat
    {
      SampleRate = 48000, Channels = 2, Format = global::SoundFlow.Enums.SampleFormat.F32
    };
    var generator = new Radio.Infrastructure.Audio.SoundFlow.BufferedSoundGenerator<float>(
      null!, format, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    var btMock = BuildBtMock(generator, new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);

    var song = new BluetoothPlaybackMetadata { Title = "Good Times Roll", Artist = "The Cars" };
    btMock.Raise(b => b.MetadataChanged += null, btMock.Object, song);   // first sight = a change

    generator.AddSamples(new float[9600]);                                // ~100 ms of cushion
    var cushion = generator.GetDiagnostics().BufferCount;
    Assert.True(cushion > 0);

    // The phone re-sends the SAME track (art arrived, a refresh) — the cushion must survive.
    btMock.Raise(b => b.MetadataChanged += null, btMock.Object,
      new BluetoothPlaybackMetadata { Title = "Good Times Roll", Artist = "The Cars", Album = "Candy-O" });
    Assert.Equal(cushion, generator.GetDiagnostics().BufferCount);

    // A real track change still flushes the old song's audio.
    btMock.Raise(b => b.MetadataChanged += null, btMock.Object,
      new BluetoothPlaybackMetadata { Title = "Just What I Needed", Artist = "The Cars" });
    Assert.Equal(0, generator.GetDiagnostics().BufferCount);
  }

  // --- AUD-29: the position advances between AVRCP events ----------------------------------
  //
  // Phones send AVRCP Position on events (play/pause/seek/track change), not continuously, and the
  // source returned the last value verbatim — so the console's bar never moved. It now extrapolates
  // from the last anchor while Playing. Driven by a FakeTimeProvider; nothing waits on a clock.

  private static readonly DateTimeOffset T0 = new(2026, 9, 29, 21, 0, 0, TimeSpan.Zero);

  private static void RaisePosition(Mock<IBluetoothService> btMock, TimeSpan position) =>
    btMock.Raise(b => b.PositionChanged += null, btMock.Object, position);

  [Fact]
  public async Task Position_WhilePlaying_AdvancesFromTheLastAvrcpPosition()
  {
    var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(T0);
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePosition(btMock, TimeSpan.FromSeconds(30));

    time.Advance(TimeSpan.FromSeconds(5));

    Assert.Equal(TimeSpan.FromSeconds(35), source.Position);
  }

  [Fact]
  public async Task Position_WhilePlaying_IsCappedAtTheDuration()
  {
    var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(T0);
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    btMock.Raise(b => b.MetadataChanged += null, btMock.Object, new BluetoothPlaybackMetadata
    {
      Title = "Song", Artist = "Artist", Album = "Album", Duration = TimeSpan.FromSeconds(200)
    });
    RaisePosition(btMock, TimeSpan.FromSeconds(190));

    time.Advance(TimeSpan.FromSeconds(60));

    Assert.Equal(TimeSpan.FromSeconds(200), source.Position);
  }

  [Fact]
  public async Task Position_FreezesOnPause_AndResumesFromWhereItStopped()
  {
    var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(T0);
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePosition(btMock, TimeSpan.FromSeconds(10));
    time.Advance(TimeSpan.FromSeconds(4));

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Paused);
    time.Advance(TimeSpan.FromSeconds(30));
    Assert.Equal(TimeSpan.FromSeconds(14), source.Position);   // frozen at the pause

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);
    time.Advance(TimeSpan.FromSeconds(3));

    Assert.Equal(TimeSpan.FromSeconds(17), source.Position);   // resumed from 14
  }

  [Fact]
  public async Task AnAvrcpPositionUpdate_ReanchorsTheExtrapolation()
  {
    var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(T0);
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePosition(btMock, TimeSpan.FromSeconds(10));
    time.Advance(TimeSpan.FromSeconds(20));

    RaisePosition(btMock, TimeSpan.FromSeconds(95));            // the listener seeked on the phone
    time.Advance(TimeSpan.FromSeconds(2));

    Assert.Equal(TimeSpan.FromSeconds(97), source.Position);
  }

  // --- AUD-40: the console's Pause/Play go to the phone ------------------------------------
  //
  // Owner at the cabinet, 2026-09-28: "Pausing from the phone works, pausing from the console
  // doesn't pause the music in BT mode." The console path set State = Paused and stopped a
  // capture device that is always null on Linux, so nothing paused. These pin the fix: the
  // phone is asked, an unreachable phone is an error rather than a false Paused, and a phone
  // transport teardown after a console pause does not strand the source in Stopped.

  [Fact]
  public async Task ConsolePause_AsksThePhoneToPause_AndReportsPaused()
  {
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);

    await source.PauseAsync(CancellationToken.None);

    btMock.Verify(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()), Times.Once);
    Assert.Equal(AudioSourceState.Paused, source.State);
  }

  [Fact]
  public async Task ConsolePause_WhenThePhoneCannotBeAsked_Throws_AndStaysPlaying()
  {
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    btMock.Setup(b => b.PauseMediaAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);

    await Assert.ThrowsAsync<InvalidOperationException>(() => source.PauseAsync(CancellationToken.None));

    // The defect was a Paused state over audio that kept playing. Refusing is the fix.
    Assert.Equal(AudioSourceState.Playing, source.State);
  }

  [Fact]
  public async Task ConsolePause_ThenPhoneReportsStopped_StaysPaused_AndResumeAsksThePhoneToPlay()
  {
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);
    await source.PauseAsync(CancellationToken.None);

    // AUD-10: the phone's transport dies on pause and it may report Stopped.
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Stopped);
    Assert.Equal(AudioSourceState.Paused, source.State);

    await source.ResumeAsync(CancellationToken.None);

    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Once);
    Assert.Equal(AudioSourceState.Playing, source.State);
  }

  [Fact]
  public async Task PhonePause_ThenStopped_StillDemotesToStopped()
  {
    // The AUD-40 exemption is for a pause the CONSOLE asked for. A phone-side pause followed by
    // Stopped keeps its pre-AUD-40 meaning.
    var btMock = BuildBtMock(NewCaptureMock("SoundComponent"), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Paused);
    Assert.Equal(AudioSourceState.Paused, source.State);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Stopped);

    Assert.Equal(AudioSourceState.Stopped, source.State);
    btMock.Verify(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  private BluetoothAudioSource BuildSource(Mock<IBluetoothService> btMock, TimeProvider? timeProvider = null) =>
    new(_loggerMock.Object,
        _deviceManagerMock.Object,
        btMock.Object,
        _options,
        identificationService: null,
        metricsCollector: _metricsMock.Object,
        timeProvider: timeProvider);

  private static void RaiseDeviceConnected(Mock<IBluetoothService> btMock) =>
    btMock.Raise(
      b => b.DeviceConnected += null,
      new BluetoothDeviceConnectedEventArgs { Device = btMock.Object.ConnectedDevice! });

  /// <summary>
  /// Ends the device session. Added by AUD-12 for
  /// <c>DeferredCapture_AfterDisconnect_DoesNotPromoteOnStaleAvrcpStatus</c>; nothing
  /// before that needed to drive a disconnect.
  /// </summary>
  private static void RaiseDeviceDisconnected(Mock<IBluetoothService> btMock) =>
    btMock.Raise(
      b => b.DeviceDisconnected += null,
      new BluetoothDeviceDisconnectedEventArgs { Device = btMock.Object.ConnectedDevice! });

  private static object NewCaptureDeviceMock() =>
    new Mock<global::SoundFlow.Abstracts.Devices.AudioCaptureDevice>(
      MockBehavior.Loose, null!, default(global::SoundFlow.Structs.AudioFormat), null!).Object;

  private static object NewSoundComponentMock() =>
    new Mock<global::SoundFlow.Abstracts.SoundComponent>(
      MockBehavior.Loose, null!, default(global::SoundFlow.Structs.AudioFormat)).Object;

  public static TheoryData<string> CaptureKinds => new() { "AudioCaptureDevice", "SoundComponent" };

  private static object NewCaptureMock(string kind) =>
    kind == "AudioCaptureDevice" ? NewCaptureDeviceMock() : NewSoundComponentMock();

  /// <summary>
  /// Asserts that the arm matching <paramref name="kind"/> ran and the OTHER arm did not.
  /// Only :497 assigns SoundComponent, so GetSoundComponent() is the discriminator between
  /// the two arms.
  /// </summary>
  /// <remarks>
  /// ⚠ <b>It does not, by itself, rule out the <c>else</c> at :508 for the
  /// <c>AudioCaptureDevice</c> case</b> — the <c>else</c> assigns nothing, so
  /// <c>GetSoundComponent()</c> throws there too, and this helper cannot tell the two apart.
  /// Callers must exclude the <c>else</c> themselves; see the block comment above these tests
  /// for how each one does it. For the <c>SoundComponent</c> case the helper IS conclusive,
  /// because no other path hands back that exact object.
  /// </remarks>
  private static void AssertArmTaken(string kind, BluetoothAudioSource source, object capture)
  {
    if (kind == "AudioCaptureDevice")
    {
      var ex = Assert.Throws<InvalidOperationException>(() => source.GetSoundComponent());
      Assert.Contains("not initialized", ex.Message);
    }
    else
    {
      Assert.Same(capture, source.GetSoundComponent());
    }
  }

  // --- M7: an inactive source stays out of the mixer -----------------------------------------
  //
  // Only one primary source may be audible. Before this, a connect routed the phone's capture into
  // the mixer whatever was active, so the phone played over the radio while the UI showed radio.

  private BluetoothAudioSource BuildSourceWithActive(
    Mock<IBluetoothService> btMock,
    Func<IAudioSource?> getActiveSource,
    Radio.Infrastructure.Audio.SoundFlow.SoundFlowPlaybackService? playback = null,
    TimeProvider? timeProvider = null) =>
    new(
      _loggerMock.Object,
      _deviceManagerMock.Object,
      btMock.Object,
      _options,
      identificationService: null,
      metricsCollector: _metricsMock.Object,
      playbackService: playback,
      getActiveSource: getActiveSource,
      timeProvider: timeProvider);

  private static void RaiseCaptureNode(Mock<IBluetoothService> btMock) =>
    btMock.Raise(
      b => b.CaptureNodeAvailable += null,
      new CaptureNodeAvailableEventArgs { DeviceAddress = "AA:BB:CC:DD:EE:FF", PipeWireSerial = 1 });

  private static void RaiseCaptureStall(Mock<IBluetoothService> btMock) =>
    btMock.Raise(
      b => b.CaptureStreamStalled += null,
      new CaptureStreamStalledEventArgs
      {
        DeviceAddress = "AA:BB:CC:DD:EE:FF",
        ElapsedMsSinceLastCallback = 6000,
        ConsecutiveStalledChecks = 3
      });

  private Task WaitForStallRecoveryAsync() =>
    WaitForAsync(() => _loggerMock.Invocations.ToArray().Any(i =>
      i.Arguments.Count > 2 && i.Arguments[2]?.ToString()?.Contains("capture pipeline recreated") == true));

  [Fact]
  public async Task DeviceConnected_WhileAnotherSourceIsActive_AcquiresNothing()
  {
    var radio = new Mock<IAudioSource>().Object;
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(NewSoundComponentMock(), probe);
    await using var source = BuildSourceWithActive(btMock, () => radio);

    RaiseDeviceConnected(btMock);

    // TryAcquireAudioCaptureAsync reaches the mocked acquisition synchronously, so this is not a
    // race: on the old code the count is already 1 here. The switch does the acquiring now.
    Assert.Equal(0, probe.Calls);
    Assert.Equal(AudioSourceState.Created, source.State);
  }

  [Fact]
  public async Task CaptureRecovered_WhileAnotherSourceIsActive_AcquiresNothing()
  {
    // The pipeline monitor's own recovery reaches the same acquisition by a second door.
    var radio = new Mock<IAudioSource>().Object;
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(NewSoundComponentMock(), probe);
    await using var source = BuildSourceWithActive(btMock, () => radio);

    btMock.Raise(b => b.CaptureStreamRecovered += null, EventArgs.Empty);

    Assert.Equal(0, probe.Calls);
  }

  [Fact]
  public async Task AvrcpPlaying_WhileAnotherSourceIsActive_DoesNotClaimPlaying_SoTheSwitchStillStartsIt()
  {
    // ⚠ This is the trap in M7, and why gating the routing alone would be wrong. SwitchSourceAsync
    // only calls PlayAsync when State != Playing. A source AVRCP promoted while inactive would be
    // skipped by the switch and never routed: the takeover would silence the radio and play nothing.
    IAudioSource? active = new Mock<IAudioSource>().Object;
    var capture = NewSoundComponentMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 1);
    await using var source = BuildSourceWithActive(btMock, () => active);
    await source.InitializeAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Ready, source.State);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);

    Assert.Equal(AudioSourceState.Ready, source.State);

    // The switch publishes the source first, then starts it because it does not read Playing.
    active = source;
    await source.PlayAsync(CancellationToken.None);

    Assert.Equal(AudioSourceState.Playing, source.State);
    AssertArmTaken("SoundComponent", source, capture);
  }

  [Fact]
  public async Task Initialize_WhilePhonePlaysAndAnotherSourceIsActive_StaysReady()
  {
    // The other way to read a stale Playing: the catch-up in InitializeAsync.
    IAudioSource? active = new Mock<IAudioSource>().Object;
    var btMock = BuildBtMock(capture: null, new CaptureAcquisitionProbe());
    await using var source = BuildSourceWithActive(btMock, () => active);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);

    await source.InitializeAsync(CancellationToken.None);

    Assert.Equal(AudioSourceState.Ready, source.State);
  }

  [Fact]
  public async Task StallRecovery_WhileAnotherSourceIsActive_DoesNotRouteTheCapture()
  {
    // The door the connect gate does not cover: stall recovery runs PlayCoreAsync directly.
    // A device-free service reports no engine, and in that state the routing path's first act is
    // to start the capture device, which makes "routing was entered" observable from here.
    var radio = new Mock<IAudioSource>().Object;
    var capture = (global::SoundFlow.Abstracts.Devices.AudioCaptureDevice)NewCaptureDeviceMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe);
    using var playback = Radio.Infrastructure.Tests.Audio.SoundFlow.DeviceFreePlaybackService.Create();
    await using var source = BuildSourceWithActive(btMock, () => radio, playback);
    await source.InitializeAsync(CancellationToken.None);
    Assert.Equal(1, probe.Calls);

    RaiseCaptureStall(btMock);
    await WaitForStallRecoveryAsync();

    Mock.Get(capture).Verify(d => d.Start(), Times.Never);
  }

  [Fact]
  public async Task StallRecovery_WhileThisSourceIsActive_StillRoutesTheCapture()
  {
    // The control for the test above: the same path with the gate open does reach routing, so the
    // Never there is a statement about the gate and not about a path that never runs.
    IAudioSource? active = null;
    var capture = (global::SoundFlow.Abstracts.Devices.AudioCaptureDevice)NewCaptureDeviceMock();
    var btMock = BuildBtMock(capture, new CaptureAcquisitionProbe());
    using var playback = Radio.Infrastructure.Tests.Audio.SoundFlow.DeviceFreePlaybackService.Create();
    await using var source = BuildSourceWithActive(btMock, () => active, playback);
    active = source;
    await source.InitializeAsync(CancellationToken.None);

    RaiseCaptureStall(btMock);
    await WaitForStallRecoveryAsync();

    Mock.Get(capture).Verify(d => d.Start(), Times.AtLeastOnce);
  }

  // --- H1: a node that appears late is bound ------------------------------------------------
  //
  // The connect's own search gives up after about 20 s, an unbound A2DP node lives about 4 s
  // (AUD-10), and only a PARKED capture used to be re-bound when a node appeared. So Bluetooth
  // already active, phone connected idle, play pressed 30 s later: the node appeared, nothing
  // bound it, and the phone dropped the stream.

  [Theory]
  [MemberData(nameof(CaptureKinds))]
  public async Task NodeAppears_WhileActiveWithNoCapture_BindsIt(string kind)
  {
    var capture = NewCaptureMock(kind);
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 1);
    await using var source = BuildSource(btMock);

    RaiseDeviceConnected(btMock);   // the connect's search finds nothing, as with an idle phone
    await WaitForAsync(() => probe.Calls == 1);

    RaiseCaptureNode(btMock);

    await WaitForAsync(() => probe.Calls == 2);
    await WaitForAsync(() => source.State == AudioSourceState.Ready);
    AssertArmTaken(kind, source, capture);
  }

  [Fact]
  public async Task NodeAppears_AfterAvrcpPlayingWasDiscardedInStopped_LandsPlaying()
  {
    // M2's stuck shape: a reconnect leaves the source Stopped with no capture, so the phone's
    // Playing edge is refused. Binding the node re-derives Playing from that recorded edge.
    var capture = NewSoundComponentMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 3);
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);       // two acquisitions, both empty
    RaiseDeviceDisconnected(btMock);
    await WaitForAsync(() => source.State == AudioSourceState.Stopped);
    RaiseDeviceConnected(btMock);                         // the third, also empty
    await WaitForAsync(() => probe.Calls == 3);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);
    Assert.Equal(AudioSourceState.Stopped, source.State);

    RaiseCaptureNode(btMock);

    await WaitForAsync(() => source.State == AudioSourceState.Playing);
    AssertArmTaken("SoundComponent", source, capture);
  }

  [Fact]
  public async Task NodeAppears_WhileCaptureIsHeld_AcquiresNothingNew()
  {
    // A parked capture keeps its generator here, and AUD-10's re-bind owns that case: a fresh
    // acquisition would build a generator nothing is routing and abandon the parked one.
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(NewSoundComponentMock(), probe);
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);
    var calls = probe.Calls;

    RaiseCaptureNode(btMock);

    // Bounded negative check: starvation can only weaken it (CLAUDE.md § Test Timing).
    await Task.Delay(100);
    Assert.Equal(calls, probe.Calls);
  }

  [Fact]
  public async Task NodeAppears_WhileAnotherSourceIsActive_LeavesItToTheSwitch()
  {
    var radio = new Mock<IAudioSource>().Object;
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(NewSoundComponentMock(), probe);
    await using var source = BuildSourceWithActive(btMock, () => radio);

    RaiseCaptureNode(btMock);

    await Task.Delay(100);   // bounded negative check, as above
    Assert.Equal(0, probe.Calls);
  }

  [Fact]
  public async Task NodeAppears_AfterTheOwnerPressedStop_StaysStopped()
  {
    // Stop on the console leaves Bluetooth active and the phone connected. A pause and resume on
    // the phone must not bring audio back against that Stop.
    var capture = NewSoundComponentMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe);
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);
    await source.StopAsync(CancellationToken.None);
    var calls = probe.Calls;

    RaiseCaptureNode(btMock);

    await Task.Delay(100);   // bounded negative check, as above
    Assert.Equal(calls, probe.Calls);
    Assert.Equal(AudioSourceState.Stopped, source.State);
  }

  [Fact]
  public async Task NodeAppears_AfterStopThenReconnect_BindsAgain()
  {
    // That Stop belonged to the session that ended; the next phone session starts clean.
    var capture = NewSoundComponentMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe);
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);
    await source.StopAsync(CancellationToken.None);
    RaiseDeviceDisconnected(btMock);
    var calls = probe.Calls;

    RaiseCaptureNode(btMock);

    await WaitForAsync(() => probe.Calls > calls);
  }

  // --- What the takeover's bind-ahead leaves for the switch to pick up --------------------------

  [Fact]
  public async Task Play_KeepsTheTrackTitle_WhenTheCaptureArrivesThroughInitialize()
  {
    // The auto-switch binds before the switch, so a takeover reaches PlayCoreAsync holding no capture
    // and goes through InitializeAsync. The phone sends Track only on a change, so a title replaced
    // with the device name here would stay wrong until the next song.
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);
    btMock.Raise(b => b.MetadataChanged += null, btMock.Object,
      new BluetoothPlaybackMetadata { Title = "Just What I Needed", Artist = "The Cars" });

    await source.PlayAsync(CancellationToken.None);

    Assert.Equal("Just What I Needed", source.Metadata[StandardMetadataKeys.Title]);
    Assert.Equal("Test Phone", source.Metadata["Device"]);
  }

  [Fact]
  public async Task Play_WithNoTrackYet_ShowsTheDeviceName()
  {
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);

    Assert.Equal("Test Phone", source.Metadata[StandardMetadataKeys.Title]);
  }

  [Fact]
  public async Task Play_WithAnArtistButNoTitle_ShowsTheDeviceName()
  {
    // A track key can exist with no title, so the key does not say whether a title is showing.
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);
    btMock.Raise(b => b.MetadataChanged += null, btMock.Object,
      new BluetoothPlaybackMetadata { Title = "", Artist = "The Cars" });

    await source.PlayAsync(CancellationToken.None);

    Assert.Equal("Test Phone", source.Metadata[StandardMetadataKeys.Title]);
  }

  [Fact]
  public async Task Route_WithPrimingOff_StartsFromTheSilenceCushion_NotFromAnEmptyBuffer()
  {
    // CaptureTargetBufferMs = 0 restores the old 0.5 s silence pre-fill, and that cushion is the
    // only margin this mode has.
    var format = new global::SoundFlow.Structs.AudioFormat
    {
      SampleRate = 48000, Channels = 2, Format = global::SoundFlow.Enums.SampleFormat.F32
    };
    var generator = new Radio.Infrastructure.Audio.SoundFlow.BufferedSoundGenerator<float>(
      null!, format, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    generator.AddSamples(new float[96000]);
    var btMock = BuildBtMock(generator, new CaptureAcquisitionProbe());
    using var playback = Radio.Infrastructure.Tests.Audio.SoundFlow.DeviceFreePlaybackService.Create();
    IAudioSource? active = null;
    await using var source = BuildSourceWithActive(btMock, () => active, playback);
    active = source;

    await source.PlayAsync(CancellationToken.None);

    Assert.Equal(48000, generator.GetDiagnostics().BufferCount);
  }

  [Fact]
  public async Task Route_DropsAudioBufferedBeforeIt()
  {
    // The bound stream feeds a generator nothing reads until this route, which can be seconds: as
    // long as the old source takes to stop. Played from the oldest sample, that backlog is latency
    // the drift controller takes well over an hour to remove, so the phone's pause is heard seconds
    // late for the rest of the session.
    var format = new global::SoundFlow.Structs.AudioFormat
    {
      SampleRate = 48000, Channels = 2, Format = global::SoundFlow.Enums.SampleFormat.F32
    };
    var generator = new Radio.Infrastructure.Audio.SoundFlow.BufferedSoundGenerator<float>(
      null!, format, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    generator.ConfigurePriming(0.1f);
    generator.AddSamples(new float[96000]);
    Assert.True(generator.GetDiagnostics().BufferCount > 0);
    var btMock = BuildBtMock(generator, new CaptureAcquisitionProbe());
    using var playback = Radio.Infrastructure.Tests.Audio.SoundFlow.DeviceFreePlaybackService.Create();
    IAudioSource? active = null;
    await using var source = BuildSourceWithActive(btMock, () => active, playback);
    active = source;

    await source.PlayAsync(CancellationToken.None);

    Assert.Equal(0, generator.GetDiagnostics().BufferCount);
  }

  // --- A takeover at the connect: the phone is there and it has no node yet --------------------

  [Fact]
  public async Task NodeBoundAfterTheOwnerPressedStop_IsReleased_NotRouted()
  {
    // A node event's search can run for 20 s, and the owner can press Stop or pick a source in it.
    var capture = NewSoundComponentMock();
    var searching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var found = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var btMock = BuildBtMock(capture: null, new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);
    await source.PlayAsync(CancellationToken.None);
    btMock.Setup(b => b.GetAudioCaptureDeviceAsync(It.IsAny<CancellationToken>()))
      .Returns(() =>
      {
        searching.TrySetResult();
        return found.Task;
      });

    RaiseCaptureNode(btMock);
    await searching.Task.WaitAsync(TimeSpan.FromSeconds(10));
    await source.StopAsync(CancellationToken.None);
    var stopsSoFar = btMock.Invocations.Count(i => i.Method.Name == "StopAudioCapture");

    found.SetResult(capture);

    await WaitForAsync(() => btMock.Invocations.Count(i => i.Method.Name == "StopAudioCapture") > stopsSoFar);
    Assert.Equal(AudioSourceState.Stopped, source.State);
    Assert.Throws<InvalidOperationException>(() => source.GetSoundComponent());
  }

  [Fact]
  public async Task Play_WithThePhoneConnectedAndNoNode_DoesNotSearch()
  {
    // The takeover now reaches PlayCoreAsync on every connect, with the phone idle. A search there
    // holds AudioManager's _switchLock for 20 s of pw-cli, so no one could pick a source meanwhile.
    var capture = NewSoundComponentMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe);
    btMock.Setup(b => b.IsCaptureNodeAvailableAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(false);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);

    Assert.Equal(0, probe.Calls);

    // The phone plays. The event is the proof the node exists, and the probe is left answering no:
    // a pw-cli read that fails here must not lose a node that lives about 4 s.
    RaiseCaptureNode(btMock);

    await WaitForAsync(() => probe.Calls == 1);
    AssertArmTaken("SoundComponent", source, capture);
  }

  [Fact]
  public async Task Connect_WhileActiveWithNoNode_DoesNotSearch()
  {
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(NewSoundComponentMock(), probe);
    btMock.Setup(b => b.IsCaptureNodeAvailableAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(false);
    await using var source = BuildSource(btMock);

    RaiseDeviceConnected(btMock);
    await WaitForAsync(() => btMock.Invocations.Any(i => i.Method.Name == "IsCaptureNodeAvailableAsync"));

    Assert.Equal(0, probe.Calls);
  }

  // --- Owner's ruling, 2026-11-06: picking another source pauses the phone ----------------------

  /// <summary>A real AudioManager, so these drive the switch and not an imitation of its order.</summary>
  private sealed class SwitchRig : IAsyncDisposable
  {
    public Radio.Infrastructure.Audio.Services.AudioManager Manager { get; }
    public Mock<IPrimaryAudioSource> RadioSource { get; } = new();

    public SwitchRig()
    {
      var mixer = new Mock<IMasterMixer>();
      mixer.Setup(m => m.GetActiveSources()).Returns(Array.Empty<IAudioSource>());
      var engine = new Mock<IAudioEngine>();
      engine.Setup(e => e.GetMasterMixer()).Returns(mixer.Object);
      engine.Setup(e => e.IsReady).Returns(true);
      Manager = new Radio.Infrastructure.Audio.Services.AudioManager(
        Mock.Of<ILogger<Radio.Infrastructure.Audio.Services.AudioManager>>(),
        engine.Object,
        Mock.Of<IAudioSourceFactory>());

      RadioSource.Setup(s => s.Type).Returns(AudioSourceType.Radio);
      RadioSource.Setup(s => s.Name).Returns("FM Radio");
      RadioSource.Setup(s => s.Id).Returns("radio");
      RadioSource.Setup(s => s.Category).Returns(AudioSourceCategory.Primary);
      RadioSource.Setup(s => s.State).Returns(AudioSourceState.Ready);
    }

    public async ValueTask DisposeAsync()
    {
      RadioSource.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);
      await Manager.DisposeAsync();
    }
  }

  private BluetoothAudioSource BuildSwitchableSource(
    Mock<IBluetoothService> btMock, SwitchRig rig, TimeProvider? timeProvider = null) =>
    BuildSourceWithActive(btMock, () => rig.Manager.ActiveSource, timeProvider: timeProvider);

  private static void RaisePlaying(Mock<IBluetoothService> btMock) =>
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);

  [Fact]
  public async Task PickingAnotherSource_PausesThePhone_BeforeItsCaptureStops()
  {
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    var order = new List<string>();
    btMock.Setup(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()))
      .Callback(() => order.Add("pause")).ReturnsAsync(true);
    btMock.Setup(b => b.StopAudioCapture()).Callback(() => order.Add("stop"));
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);

    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);

    Assert.Equal(["pause", "stop"], order);
  }

  [Fact]
  public async Task PickingAnotherSource_WithThePhoneNotPlaying_SendsNothing()
  {
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);

    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);

    btMock.Verify(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Theory]
  [InlineData("refused")]
  [InlineData("threw")]
  [InlineData("hung")]
  public async Task APauseThatFails_DoesNotHoldUpTheSwitch_AndIsNotTreatedAsOurs(string failure)
  {
    var time = new FakeTimeProvider(T0);
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    var pause = btMock.Setup(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()));
    if (failure == "refused")
    {
      pause.ReturnsAsync(false);
    }
    else if (failure == "threw")
    {
      pause.ThrowsAsync(new InvalidOperationException("D-Bus gone"));
    }
    else
    {
      pause.Returns(new TaskCompletionSource<bool>().Task);
    }
    await using var source = BuildSwitchableSource(btMock, rig, time);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);

    var switching = rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);
    await WaitForAsync(() => btMock.Invocations.Any(i => i.Method.Name == "PauseMediaAsync"));
    time.Advance(TimeSpan.FromSeconds(3));
    await switching.WaitAsync(TimeSpan.FromSeconds(10));

    Assert.Same(rig.RadioSource.Object, rig.Manager.ActiveSource);

    await rig.Manager.SwitchSourceAsync(source);
    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task PickingBluetoothAgain_ResumesAPauseThatWasOurs_Once()
  {
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);
    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);

    await rig.Manager.SwitchSourceAsync(source);
    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Once);

    // Away and back again with the phone not playing: that pause is spent.
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Paused);
    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);
    await rig.Manager.SwitchSourceAsync(source);
    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Fact]
  public async Task APauseThePhoneMadeItself_IsNotResumed()
  {
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Paused);

    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);
    await rig.Manager.SwitchSourceAsync(source);

    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task AConsolePauseThePhoneHasNotConfirmedYet_IsNotOurs()
  {
    // The owner paused. Switching and coming back must not start the phone against that.
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);
    await source.PauseAsync(CancellationToken.None);

    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);
    await rig.Manager.SwitchSourceAsync(source);

    btMock.Verify(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()), Times.Once);
    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task ThePhoneResumedWhileWeWereAway_IsNotSentPlay()
  {
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);
    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Paused);

    RaisePlaying(btMock);
    await rig.Manager.SwitchSourceAsync(source);

    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task ADisconnect_EndsOurPause_SoAReconnectDoesNotStartThePhone()
  {
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);
    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);

    RaiseDeviceDisconnected(btMock);
    await rig.Manager.SwitchSourceAsync(source);

    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task AStallRecoveryWhileAway_DoesNotResumeThePhone()
  {
    // Recovery runs PlayCoreAsync directly, with the source inactive.
    await using var rig = new SwitchRig();
    var capture = (global::SoundFlow.Abstracts.Devices.AudioCaptureDevice)NewCaptureDeviceMock();
    var btMock = BuildBtMock(capture, new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);
    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);

    RaiseCaptureStall(btMock);
    await WaitForStallRecoveryAsync();

    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);

    // And that recovery did not spend it: coming back still resumes.
    await rig.Manager.SwitchSourceAsync(source);
    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Once);
  }

  [Fact]
  public async Task AConnectWithNoDisconnectSeen_EndsOurPause()
  {
    // Evicting a Device1 raises no disconnect, so the connect is what says this is a new session.
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);
    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);

    RaiseDeviceConnected(btMock);
    await rig.Manager.SwitchSourceAsync(source);

    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task ADisconnectWhileThePauseIsInFlight_LeavesNothingForTheNextSession()
  {
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    var phone = btMock.Object.ConnectedDevice!;
    btMock.Setup(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()))
      .Returns(() =>
      {
        RaiseDeviceDisconnected(btMock);
        btMock.Setup(b => b.ConnectedDevice).Returns((BluetoothDeviceInfo?)null);
        return Task.FromResult(true);
      });
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);

    await rig.Manager.SwitchSourceAsync(rig.RadioSource.Object);
    btMock.Setup(b => b.ConnectedDevice).Returns(phone);
    await rig.Manager.SwitchSourceAsync(source);

    btMock.Verify(b => b.PlayMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  [Fact]
  public async Task ConsoleStop_AndADisconnect_SendNoPause()
  {
    // The ruling is about a source switch. Stop leaves the phone alone, as it always has.
    await using var rig = new SwitchRig();
    var btMock = BuildBtMock(NewSoundComponentMock(), new CaptureAcquisitionProbe());
    await using var source = BuildSwitchableSource(btMock, rig);
    await rig.Manager.SwitchSourceAsync(source);
    RaisePlaying(btMock);

    await rig.Manager.StopAsync();
    RaiseDeviceDisconnected(btMock);

    btMock.Verify(b => b.PauseMediaAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  // --- A phone that says it is playing, with nothing arriving -----------------------------------
  //
  // Seen once, 2026-11-06: AVRCP titles arrived with the transport idle and no node, and nothing
  // said so above the LOG-2 hold. Driven by a FakeTimeProvider; nothing waits on a clock.

  private bool LoggedWarning(string text) =>
    _loggerMock.Invocations.ToArray().Count(i =>
      i.Method.Name == "Log" && (LogLevel)i.Arguments[0] == LogLevel.Warning
      && i.Arguments[2]?.ToString()?.Contains(text) == true) > 0;

  private int WarningCount(string text) =>
    _loggerMock.Invocations.ToArray().Count(i =>
      i.Method.Name == "Log" && (LogLevel)i.Arguments[0] == LogLevel.Warning
      && i.Arguments[2]?.ToString()?.Contains(text) == true);

  private Mock<IBluetoothService> BuildSilentPhoneMock()
  {
    var btMock = BuildBtMock(capture: null, new CaptureAcquisitionProbe());
    btMock.Setup(b => b.PipelineStatus).Returns(BluetoothPipelineStatus.Broken);
    btMock.Setup(b => b.GetMediaTransportStateAsync(It.IsAny<CancellationToken>()))
      .ReturnsAsync("idle at /org/bluez/hci0/dev_AA/fd13");
    return btMock;
  }

  private const string SilentLine = "no audio is arriving";

  /// <summary>
  /// A single Advance fires a periodic timer at one instant, so nothing appears to last. These tests
  /// need the condition to persist, so they step by the check's own period.
  /// </summary>
  private static void AdvanceInTicks(FakeTimeProvider time, TimeSpan span)
  {
    var tick = TimeSpan.FromSeconds(15);
    for (var elapsed = TimeSpan.Zero; elapsed < span; elapsed += tick)
    {
      time.Advance(tick);
    }
  }

  [Fact]
  public async Task AfterTheOwnerPressedStop_LogsNothing()
  {
    // Stop leaves the phone playing, by the ruling. That silence was asked for.
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePlaying(btMock);

    await source.StopAsync(CancellationToken.None);
    AdvanceInTicks(time, TimeSpan.FromSeconds(120));

    Assert.False(LoggedWarning(SilentLine));
  }

  [Fact]
  public async Task WithNoPhoneConnected_LogsNothing()
  {
    // A late Playing can re-arm the AVRCP bit during a disconnect's teardown.
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    btMock.Setup(b => b.ConnectedDevice).Returns((BluetoothDeviceInfo?)null);
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePlaying(btMock);

    AdvanceInTicks(time, TimeSpan.FromSeconds(120));

    Assert.False(LoggedWarning(SilentLine));
  }

  [Fact]
  public async Task APipelineThatReportsNothing_LogsNothing()
  {
    // Windows hard-codes Inactive, so a healthy listener there would otherwise get this line.
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    btMock.Setup(b => b.PipelineStatus).Returns(BluetoothPipelineStatus.Inactive);
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePlaying(btMock);

    AdvanceInTicks(time, TimeSpan.FromSeconds(120));

    Assert.False(LoggedWarning(SilentLine));
  }

  [Fact]
  public async Task PhonePlayingWithNothingArriving_LogsTheTransport_AtWarning()
  {
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePlaying(btMock);

    time.Advance(TimeSpan.FromSeconds(20));
    Assert.False(LoggedWarning(SilentLine), "A node takes moments to appear; this is not yet a fault");

    time.Advance(TimeSpan.FromSeconds(30));

    Assert.True(LoggedWarning(SilentLine));
    Assert.True(LoggedWarning("idle at /org/bluez/hci0/dev_AA/fd13"));
  }

  [Fact]
  public async Task TheLineIsRateLimited()
  {
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePlaying(btMock);

    for (var i = 0; i < 20; i++)
    {
      time.Advance(TimeSpan.FromSeconds(15));   // five minutes in all
    }
    Assert.Equal(1, WarningCount(SilentLine));

    for (var i = 0; i < 4; i++)
    {
      time.Advance(TimeSpan.FromSeconds(15));
    }
    Assert.Equal(2, WarningCount(SilentLine));
  }

  [Fact]
  public async Task AudioArriving_LogsNothing()
  {
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    btMock.Setup(b => b.PipelineStatus).Returns(BluetoothPipelineStatus.Healthy);
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePlaying(btMock);

    AdvanceInTicks(time, TimeSpan.FromSeconds(120));

    Assert.False(LoggedWarning(SilentLine));
  }

  [Fact]
  public async Task AnIdlePhone_LogsNothing()
  {
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);

    AdvanceInTicks(time, TimeSpan.FromSeconds(120));

    Assert.False(LoggedWarning(SilentLine));
  }

  [Fact]
  public async Task ThePhonePlayingUnderAnotherSource_LogsNothing()
  {
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    var radio = new Mock<IAudioSource>().Object;
    await using var source = BuildSourceWithActive(btMock, () => radio, timeProvider: time);
    RaisePlaying(btMock);

    AdvanceInTicks(time, TimeSpan.FromSeconds(120));

    Assert.False(LoggedWarning(SilentLine));
  }

  [Fact]
  public async Task AudioArrivingInTime_RestartsTheWait()
  {
    var time = new FakeTimeProvider(T0);
    var btMock = BuildSilentPhoneMock();
    await using var source = BuildSource(btMock, time);
    await source.PlayAsync(CancellationToken.None);
    RaisePlaying(btMock);

    time.Advance(TimeSpan.FromSeconds(20));
    btMock.Setup(b => b.PipelineStatus).Returns(BluetoothPipelineStatus.Healthy);
    time.Advance(TimeSpan.FromSeconds(15));
    btMock.Setup(b => b.PipelineStatus).Returns(BluetoothPipelineStatus.Broken);
    time.Advance(TimeSpan.FromSeconds(20));

    Assert.False(LoggedWarning(SilentLine));
  }

  // --- Bluetooth restored at startup with no phone ---------------------------------------------
  //
  // Measured on the box 2026-11-06: the persisted source came up as Bluetooth with the phone away,
  // and the retry loop logged "No connected Bluetooth device" at Warning every 10 s, into journald.

  private bool Logged(string text) =>
    _loggerMock.Invocations.ToArray().Any(i =>
      i.Arguments.Count > 2 && i.Arguments[2]?.ToString()?.Contains(text) == true);

  [Fact]
  public async Task Play_WithNoDeviceConnected_StartsNoRetryLoop_AndTheConnectStillBinds()
  {
    var capture = NewSoundComponentMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 2);
    var phone = btMock.Object.ConnectedDevice!;
    btMock.Setup(b => b.ConnectedDevice).Returns((BluetoothDeviceInfo?)null);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);

    Assert.False(Logged("starting background retry"), "Nothing can be retried without a phone");

    // Nothing was lost by not retrying: the connect does the acquiring.
    btMock.Setup(b => b.ConnectedDevice).Returns(phone);
    RaiseDeviceConnected(btMock);
    await WaitForAsync(() => probe.Calls == 3);
    AssertArmTaken("SoundComponent", source, capture);
  }

  [Fact]
  public async Task Play_WithADeviceConnectedAndNoCapture_StillStartsTheRetryLoop()
  {
    // The control: the loop still runs where it can do something, a phone that is connected.
    var btMock = BuildBtMock(capture: null, new CaptureAcquisitionProbe());
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);

    Assert.True(Logged("starting background retry"));
  }

  [Theory]
  [MemberData(nameof(CaptureKinds))]
  public async Task DeviceConnectedEvent_TakesTheMatchingBranch_AndLandsReady(string kind)
  {
    var capture = NewCaptureMock(kind);
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe);
    await using var source = BuildSource(btMock);

    // Not played, so ApplyDeferredCaptureState — reached at :489 or :500 from its REAL
    // call site inside the arm under test — must land the source in Ready. Created is
    // the pre-state, so a Ready here cannot have come from InitializeAsync.
    Assert.Equal(AudioSourceState.Created, source.State);

    RaiseDeviceConnected(btMock);

    // TryAcquireAudioCaptureAsync is fire-and-forget from :370, so synchronize on the
    // observation rather than on elapsed time (CLAUDE.md § Test Timing).
    await WaitForAsync(() => source.State == AudioSourceState.Ready);

    Assert.Equal(AudioSourceState.Ready, source.State);
    Assert.Equal(1, probe.Calls);
    AssertArmTaken(kind, source, capture);
  }

  [Theory]
  [MemberData(nameof(CaptureKinds))]
  public async Task DeviceConnectedEvent_WhilePlaying_TakesTheBranchAndStaysPlaying(string kind)
  {
    // The #469 invariant, driven through the real dispatch instead of the seam: a source
    // already Playing must survive deferred acquisition, because SoundFlowAudioTap.IsActive
    // gates fingerprinting on Playing and a demotion silently kills song recognition.
    var capture = NewCaptureMock(kind);
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 2);
    await using var source = BuildSource(btMock);

    // Both of PlayAsync's acquisitions answer null, so PlayCoreAsync takes the production
    // "no capture device yet, starting background retry" path (:220) and the source
    // reaches Playing with nothing acquired — the state the deferred arm exists for.
    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);
    Assert.Equal(2, probe.Calls);
    Assert.Throws<InvalidOperationException>(() => source.GetSoundComponent());

    RaiseDeviceConnected(btMock);

    await WaitForAsync(() => probe.Calls >= 3);

    Assert.Equal(AudioSourceState.Playing, source.State);
    AssertArmTaken(kind, source, capture);

    // ⚠ For "AudioCaptureDevice" this step is the ONLY thing that makes the case mean
    // anything, and without it the test's name is a false claim. Every other assertion here
    // survives the :486 arm being dead: the state is Playing before and after, and
    // AssertArmTaken's ACD branch only asserts GetSoundComponent() throws — equally true of
    // the `else` at :508. Measured, not assumed: with :486 disabled this case still passed.
    //
    // Only :486 assigns _captureDevice. Seven sites then touch it — :228 (Pause), :234
    // (Resume), :244-245 (Stop), :293-294 (Dispose), :547, :559-560 (routing) and :733-734
    // (reacquire) — and PauseCoreAsync (:228) is the only one of them REACHABLE BEFORE the
    // Verify below. (An earlier revision of this comment called it "the one place that
    // observably touches it", which is false and is contradicted by the block comment above
    // these tests, which names the Dispose path. The conclusion was right and the reason was
    // not; per CLAUDE.md the reason is the claim.)
    //
    // PauseAsync (PrimaryAudioSourceBase.cs:109) requires Playing — asserted immediately
    // above — and then calls _captureDevice?.Stop(). Times.Once, not AtLeastOnce, because
    // nothing else in this test reaches Stop() first: routing no-ops with a null
    // _playbackService so :559-560 never runs, the retry loop returns at its :479/:681
    // guards, and :293-294's Dispose happens on `await using` AFTER this Verify.
    if (kind == "AudioCaptureDevice")
    {
      await source.PauseAsync(CancellationToken.None);
      Mock.Get((global::SoundFlow.Abstracts.Devices.AudioCaptureDevice)capture)
        .Verify(d => d.Stop(), Times.Once);
    }
  }

  [Fact]
  public async Task DeviceConnectedEvent_WhenPlatformManaged_LandsReadyWithoutAcquiring()
  {
    // The third ApplyDeferredCaptureState call site (:472), which no dispatch test
    // reaches: when the platform owns audio routing the method short-circuits before
    // the `capture is ...` arms. Retiring the seam without this would trade one
    // uncovered branch for another.
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture: null, probe, platformManaged: true);
    await using var source = BuildSource(btMock);

    Assert.Equal(AudioSourceState.Created, source.State);

    RaiseDeviceConnected(btMock);

    await WaitForAsync(() => source.State == AudioSourceState.Ready);

    Assert.Equal(AudioSourceState.Ready, source.State);
    Assert.Equal(0, probe.Calls);
    btMock.Verify(
      b => b.GetAudioCaptureDeviceAsync(It.IsAny<CancellationToken>()), Times.Never);
  }

  /// <summary>
  /// The downstream invariant that actually matters: fingerprinting keeps running.
  /// <c>SoundFlowAudioTap.IsActive</c> requires the active source to be in <c>Playing</c>,
  /// so a demotion to <c>Ready</c> when the deferred capture lands kills song recognition.
  /// <para>
  /// ⚠ <c>TEST-2</c> rewrote how this test gets there, and kept the assertion untouched.
  /// It used to reach the state by calling <c>ApplyDeferredCaptureState()</c> directly
  /// through an <c>internal</c> seam — which executed the state decision without executing
  /// the dispatch that selects it, and so read as coverage of a branch it never entered.
  /// It now plays, then lands the deferred acquisition through the real
  /// <c>DeviceConnected</c> path. This is the one test of the three whose assertion was
  /// irreplaceable; the other two are superseded by <c>DeviceConnectedEvent_*</c>.
  /// </para>
  /// <para>
  /// ⚠ <b>It ROUTES through the dispatch; it does not PIN it, and must not be described as
  /// if it did.</b> Measured, not assumed: with the <c>:486</c> arm disabled this test still
  /// passes, because the capture then falls to the <c>else</c> at <c>:508</c>, the source is
  /// left Playing either way, and <c>IsActive</c> only reads that state. The assertion here
  /// is the downstream INVARIANT. Pinning which arm ran is
  /// <c>DeviceConnectedEvent_*</c>'s job — and those do fail when an arm is disabled. This
  /// distinction is <c>docs/testing.md</c> § <i>Test Seams</i> rule 4 applied to a test
  /// that uses no seam at all: entering by the real path is necessary for dispatch coverage
  /// and is not sufficient for it.
  /// </para>
  /// </summary>
  [Fact]
  public async Task DeferredCaptureAcquisition_ThroughDispatch_KeepsAudioTapActive()
  {
    var capture = NewCaptureDeviceMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 2);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);

    RaiseDeviceConnected(btMock);
    await WaitForAsync(() => probe.Calls >= 3);
    Assert.Equal(AudioSourceState.Playing, source.State);

    var engineMock = new Mock<IAudioEngine>();
    engineMock.Setup(e => e.State).Returns(AudioEngineState.Running);

    var managerMock = new Mock<IAudioManager>();
    managerMock.Setup(m => m.ActiveSource).Returns(source);

    var tap = new SoundFlowAudioTap(
      new Mock<ILogger<SoundFlowAudioTap>>().Object,
      engineMock.Object,
      managerMock.Object);

    Assert.True(tap.IsActive, "Fingerprinting must stay active after deferred capture lands");
  }

  // -----------------------------------------------------------------------
  // AUD-12 — the source that stalled at Ready while the audio kept playing.
  //
  // ⚠⚠ CITATION STYLE, AND WHY IT DIFFERS FROM THE BLOCK ABOVE. These comments name
  // METHODS AND BRANCHES, not BluetoothAudioSource.cs line numbers. That is deliberate:
  // AUD-12 added ~130 lines to that file, which invalidated every raw line number in
  // this test file — including TEST-2's, in the block above, which were correct when
  // written. Those are NOT re-pointed here (rewriting another row's prose to fix
  // numbers is how prose gets damaged); resolve them against `git show ae474372:…`
  // instead of against the current file. The shift is not a single uniform offset, so
  // there is no constant to add. Line numbers in THIS block are avoided so it does not
  // happen again when AUD-1 lands in the same file.
  //
  // Measured on the box 2026-09-06: Playing -> Paused -> Stopped -> Ready at
  // 10:18:19, then nothing for ten-plus minutes while the PipeWire graph was
  // [active] and audible. Two predicates put the source there and neither could
  // get it out:
  //
  //   * ApplyDeferredCaptureState PRESERVED Playing but never RE-DERIVED it, so a
  //     source arriving in any other state landed in Ready; and
  //   * OnPlaybackStatusChanged's Playing arm accepted an AVRCP Playing edge only
  //     from Ready or Paused, so one arriving while Stopped — which AUD-10 makes
  //     routine — was written to metadata a few lines above and then silently
  //     discarded.
  //
  // Ready was then effectively terminal FOR A PLAYING PHONE. ⚠ Not literally
  // terminal — AudioSourceBase leaves Ready from PlayAsync, StopAsync and
  // DisposeAsync — but none of those fires on its own, so an untouched source stayed
  // put, and the AVRCP edge that would have moved it was not coming. (The usual
  // shorthand for why, "BlueZ only signals on change", is incomplete: a FRESH media
  // player attach re-reads Status and does raise an edge. The silence belongs to a
  // RE-attach at the same object path, which returns at AttachMediaPlayerAsync's
  // dedup before that re-read — C-174, now queue row AUD-14.)
  //
  // ⚠ Neither half fixes the measured sequence alone, which is why they ship
  // together and why T1 exercises both. At the moment the swallowed edge arrived
  // the source held no capture path, so the widened predicate would have refused
  // the promotion anyway (HasCapturePath, AUD-12 C-170); the catch-up inside
  // ApplyDeferredCaptureState is the load-bearing half. The mutation run confirms it:
  // reverting ONLY the widened arm leaves T1 green.
  //
  // ⛔ These tests add NO seam. Every one of them reaches its state through
  // IBluetoothService — the deferred path by raising DeviceConnected on a
  // Mock<IBluetoothService> whose GetAudioCaptureDeviceAsync hands back a mocked
  // capture, exactly as TEST-2's DeviceConnectedEvent_* tests do. They reuse
  // TEST-2's harness above rather than building a second one
  // (docs/testing.md § Test Seams rules 1 and 5).
  //
  // ⚠ Two background tasks exist on these paths and NEITHER can affect an
  // assertion — recorded so a later reader does not add a wait "to be safe":
  //   (a) the Playing arm fires `_ = TryReacquireCaptureAsync()` when the source is
  //       Playing with no _playbackId; that method returns at its
  //       "_captureDevice != null || SoundComponent != null || _playbackId != null"
  //       guard the moment a capture is held, and its own summary says it "does not
  //       alter the source state";
  //   (b) PlayCoreAsync starts RetryCaptureInBackgroundAsync, whose first act is a
  //       10 s Task.Delay; DisposeAsyncCore cancels it via StopCaptureRetryLoop()
  //       long before it ticks.
  // -----------------------------------------------------------------------

  /// <summary>
  /// AUD-12's measured stall, replayed end to end. This is the regression pin.
  /// </summary>
  [Theory]
  [MemberData(nameof(CaptureKinds))]
  public async Task StalledAtReady_WhenPhoneResumed_IsPromotedWhenDeferredCaptureLands(string kind)
  {
    // nullAcquisitions: 2 because PlayAsync acquires TWICE on a Created source
    // (AudioSourceBase.PlayAsync calls InitializeAsync because the state is Created,
    // then PlayCoreAsync calls it AGAIN because no capture was established). Both must
    // answer null, or the capture is consumed by InitializeAsync's OWN dispatch and
    // DeviceConnected returns at TryAcquireAudioCaptureAsync's "capture device already
    // acquired, skipping" guard, never reaching the arms under test. TEST-2 measured this.
    var capture = NewCaptureMock(kind);
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 2);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);
    Assert.Equal(2, probe.Calls);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Paused);
    Assert.Equal(AudioSourceState.Paused, source.State);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Stopped);
    Assert.Equal(AudioSourceState.Stopped, source.State);

    // The phone resumes. This edge is still refused — the source holds no capture
    // path at this point, which is exactly what HasCapturePath guards (C-170) —
    // but the fact that the phone reported Playing is now recorded.
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);
    Assert.Equal(AudioSourceState.Stopped, source.State);

    // The deferred-capture retry lands, through the REAL dispatch. Before AUD-12
    // this parked the source in Ready permanently.
    RaiseDeviceConnected(btMock);
    await WaitForAsync(() => source.State == AudioSourceState.Playing);

    Assert.Equal(AudioSourceState.Playing, source.State);
    Assert.Equal(3, probe.Calls);
    AssertArmTaken(kind, source, capture);
  }

  /// <summary>
  /// The fast path: an AVRCP Playing arriving while Stopped is accepted when the
  /// source still holds a capture path. This is the arm that is live on the box —
  /// radio is Linux, where IsAudioManagedByPlatform is false.
  /// </summary>
  [Theory]
  [MemberData(nameof(CaptureKinds))]
  public async Task PlaybackStatusPlaying_WhileStopped_PromotesWhenCapturePathIsIntact(string kind)
  {
    // nullAcquisitions defaults to 0, so InitializeAsync's OWN dispatch consumes the
    // capture and assigns _captureDevice or SoundComponent. That is the HasCapturePath
    // arm under test.
    var capture = NewCaptureMock(kind);
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);
    AssertArmTaken(kind, source, capture);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Stopped);
    Assert.Equal(AudioSourceState.Stopped, source.State);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);

    Assert.Equal(AudioSourceState.Playing, source.State);
  }

  /// <summary>
  /// The third HasCapturePath arm: the platform owns the routing, so the source
  /// reaches Playing holding no capture object at all — and the guard is still
  /// true, which is the point.
  /// </summary>
  [Fact]
  public async Task PlaybackStatusPlaying_WhileStopped_PromotesWhenPlatformOwnsRouting()
  {
    // The Windows arm. Both InitializeAsync and PlayCoreAsync short-circuit on
    // IsAudioManagedByPlatform before any capture lookup, so nothing is ever acquired
    // and the source reaches Playing holding no capture object at all — while
    // HasCapturePath is still true, which is the point of this test.
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture: null, probe, platformManaged: true);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);
    Assert.Equal(0, probe.Calls);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Stopped);
    Assert.Equal(AudioSourceState.Stopped, source.State);

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);

    Assert.Equal(AudioSourceState.Playing, source.State);
  }

  /// <summary>
  /// The guard actually guards: with no capture path at all, an AVRCP Playing
  /// arriving while Stopped must NOT promote.
  /// </summary>
  [Fact]
  public async Task PlaybackStatusPlaying_WhileStopped_DoesNotPromoteWithNoCapturePath()
  {
    // capture: null, so nothing can ever be acquired and every HasCapturePath arm
    // is false for the whole test.
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture: null, probe);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);
    Assert.Throws<InvalidOperationException>(() => source.GetSoundComponent());

    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Stopped);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);

    // No playback id, no capture device, no generator, no platform routing.
    // Claiming Playing here would assert audio is flowing from a phone that may
    // have disconnected — OnDeviceDisconnected assigns Stopped only AFTER stopping the
    // playback id, detaching and nulling _captureDevice, and nulling _captureGenerator
    // and SoundComponent. AUD-12 C-170.
    //
    // ⚠ That discrimination holds on the non-platform-managed path, which is the box.
    // It does NOT hold when IsAudioManagedByPlatform is true — that disjunct is a
    // configuration flag no disconnect can clear. See HasCapturePath's remarks.
    //
    // ⚠ MEASURED, and it corrects what AUD-12's plan §4.3 predicted. The plan said
    // deleting `&& HasCapturePath` from the Playing arm would fail THIS test "while
    // T1, T2 and T2b still pass", and offered that asymmetry as the whole value of
    // this test. Run 2026-09-08, the mutation fails FOUR cases: this test, both
    // StalledAtReady_ theory cases, and PromotedSource_KeepsAudioTapActive — because
    // each of those also asserts the source stays Stopped across the resume edge,
    // which is exactly the guard's doing. T2 and T2b do pass, as predicted.
    //
    // The guard is therefore better covered than the plan claimed, not worse. What
    // is NOT true is that this test uniquely closes the gap — do not delete the
    // others believing this one stands in for them, and do not "restore" the
    // asymmetry by weakening their assertions.
    Assert.Equal(AudioSourceState.Stopped, source.State);
  }

  /// <summary>
  /// The near-miss that must not promote: the phone's last report was Paused, so
  /// the deferred capture landing leaves the source in Ready.
  /// </summary>
  [Fact]
  public async Task DeferredCapture_WhenPhoneReportsPaused_StaysReady()
  {
    var capture = NewCaptureDeviceMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe);
    await using var source = BuildSource(btMock);

    // Created, so the Paused arm's `when State == Playing` guard refuses the
    // transition and the source stays Created — but the phone's last reported
    // status is recorded regardless, which is what this test is about.
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Paused);
    Assert.Equal(AudioSourceState.Created, source.State);

    RaiseDeviceConnected(btMock);
    await WaitForAsync(() => source.State == AudioSourceState.Ready);

    // ⚠ This is the only test that catches a catch-up which promotes on ANY seen
    // status rather than on Playing. DeviceConnectedEvent_TakesTheMatchingBranch_
    // AndLandsReady stays green against that mutation, because it raises no AVRCP
    // event at all.
    Assert.Equal(AudioSourceState.Ready, source.State);
  }

  /// <summary>
  /// InitializeAsync's own catch-up still works after it was moved into the shared
  /// helper. This behaviour predates AUD-12; the test pins that the move did not
  /// change it.
  /// </summary>
  [Fact]
  public async Task InitializeAsync_WhenPhoneAlreadyPlaying_TransitionsToPlaying()
  {
    // The race described by the "Fix race: PlaybackStatusChanged may fire during
    // StartAsync()" comment at the end of BluetoothAudioSource.InitializeAsync: the
    // AVRCP edge lands before the source is Ready, so the switch discards it (Created
    // is not an accept state) and the catch-up recovers it.
    //
    // ⚠ Cited by method and comment text, not by line. This citation read ":184" until
    // AUD-12's post-rebase review: correct when written against c9ebd824, stale by the
    // time it merged, because this row's own +60-line field remark pushed that comment
    // down. It is the same rot F5 already fixed once in this file — line numbers in
    // this file's comments have now been invalidated twice by this row's own diff.
    //
    // The fixture's MockBluetoothService is correct HERE and wrong everywhere else in
    // this block: its GetAudioCaptureDeviceAsync returns a boxed string, so the source
    // reaches Ready through InitializeAsync's OWN final `else` — the "waiting for
    // Bluetooth device connection" branch — holding no capture. That is exactly the
    // shape InitializeAsync's catch-up exists for.
    //
    // ⚠ Not TryAcquireAudioCaptureAsync's `else`, which an earlier draft of this
    // comment named. That one is on the DeviceConnected path, which this test never
    // takes: it drives InitializeAsync directly.
    _mockBluetooth.SimulatePlaybackStatusChange(BluetoothPlaybackStatus.Playing);
    Assert.Equal(AudioSourceState.Created, _source.State);

    await _source.InitializeAsync(CancellationToken.None);

    Assert.Equal(AudioSourceState.Playing, _source.State);
  }

  /// <summary>
  /// A disconnect ends the device session, so the phone's last reported transport
  /// status must not survive it and promote the NEXT session.
  /// </summary>
  /// <remarks>
  /// ⚠ <b>This pins an owner decision, not a derivation, and the trade it made is
  /// deliberate.</b> AUD-12's plan never considered the lifetime of
  /// <c>_avrcpReportsPlaying</c>; its pre-merge review found that nothing cleared it
  /// while <c>AudioManager</c> caches one source per type for the whole process, and
  /// that this row ADDS a promotion on the reconnect path
  /// (<c>ApplyDeferredCaptureState</c>, reached from both <c>OnDeviceConnected</c> and
  /// <c>OnCaptureStreamRecovered</c>). Both options had a silent failure mode; the owner
  /// chose to clear.
  /// <para>
  /// ⛔ <b>What that CHOSE to accept, so a later reader does not "fix" it back:</b> a
  /// phone that keeps playing across a re-attach at the same D-Bus object path gets no
  /// corrective <c>Status</c> read — <c>AttachMediaPlayerAsync</c> returns at its dedup
  /// before the re-read — so that source parks in <c>Ready</c>, which is AUD-12's own
  /// symptom. That hole is <b>C-174, queue row AUD-14</b>, and it closes there. The
  /// alternative hole — a phone reconnecting IDLE while the source claims
  /// <c>Playing</c>, with fingerprinting running against silence — had no row and no
  /// owner. A known hole with a scheduled fix beat an unknown one with neither.
  /// </para>
  /// </remarks>
  [Fact]
  public async Task DeferredCapture_AfterDisconnect_DoesNotPromoteOnStaleAvrcpStatus()
  {
    // nullAcquisitions: 3 — two for PlayAsync, and a third for the reacquire that the
    // Playing arm fires below. Without the third, that reacquire consumes the capture
    // and the source is no longer capture-less when DeviceConnected lands, which would
    // route the test through the "already acquired" guard instead of the arm under test.
    var capture = NewCaptureDeviceMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 3);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);
    Assert.Equal(AudioSourceState.Playing, source.State);
    Assert.Equal(2, probe.Calls);

    // The phone is playing, and the source records that fact.
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);
    Assert.Equal(AudioSourceState.Playing, source.State);
    Assert.Equal(3, probe.Calls);

    // Now it goes away WHILE still reporting Playing — the case that leaves a stale bit.
    RaiseDeviceDisconnected(btMock);
    Assert.Equal(AudioSourceState.Stopped, source.State);

    // It comes back idle and the deferred capture lands. The capture acquisition is
    // real and succeeds; the only question is whether the PREVIOUS session's transport
    // status is allowed to decide this one's state.
    RaiseDeviceConnected(btMock);
    await WaitForAsync(() => probe.Calls >= 4);

    // Ready, not Playing. Nothing has said this phone is playing.
    Assert.Equal(AudioSourceState.Ready, source.State);
  }

  /// <summary>
  /// The downstream invariant, reached BY PROMOTION. Fingerprinting is gated on
  /// <c>Playing</c> in <c>SoundFlowAudioTap.IsActive</c>, which is why AUD-12 surfaced
  /// as album art that never resolved.
  /// </summary>
  /// <remarks>
  /// ⚠ Distinct from <c>DeferredCaptureAcquisition_ThroughDispatch_KeepsAudioTapActive</c>,
  /// which reaches <c>Playing</c> by never leaving it and pins the #469 invariant.
  /// This one reaches <c>Playing</c> by promotion out of <c>Ready</c> — the transition
  /// AUD-12 creates, which nothing else covers.
  /// <para>
  /// ⚠ <b>Be honest about how much the tap assertion adds.</b> Both of
  /// <c>SoundFlowAudioTap</c>'s collaborators are mocked and <c>IsActive</c> reduces to
  /// "engine Running AND active source Playing", so <c>Assert.True(tap.IsActive)</c> is
  /// close to a restatement of the <c>WaitForAsync</c> two lines above it, through one
  /// indirection. What it genuinely adds is the WIRING: that the gate reads the same
  /// <c>State</c> the promotion writes, so a future change routing fingerprinting off a
  /// different signal fails here. It is not independent evidence that the source is
  /// playing — the wait is. Raised in AUD-12's pre-merge review; kept, with its value
  /// stated accurately rather than dropped.
  /// </para>
  /// </remarks>
  [Fact]
  public async Task PromotedSource_KeepsAudioTapActive()
  {
    var capture = NewCaptureDeviceMock();
    var probe = new CaptureAcquisitionProbe();
    var btMock = BuildBtMock(capture, probe, nullAcquisitions: 2);
    await using var source = BuildSource(btMock);

    await source.PlayAsync(CancellationToken.None);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Stopped);
    btMock.Raise(b => b.PlaybackStatusChanged += null, btMock.Object, BluetoothPlaybackStatus.Playing);
    Assert.Equal(AudioSourceState.Stopped, source.State);

    RaiseDeviceConnected(btMock);
    await WaitForAsync(() => source.State == AudioSourceState.Playing);

    var engineMock = new Mock<IAudioEngine>();
    engineMock.Setup(e => e.State).Returns(AudioEngineState.Running);

    var managerMock = new Mock<IAudioManager>();
    managerMock.Setup(m => m.ActiveSource).Returns(source);

    var tap = new SoundFlowAudioTap(
      new Mock<ILogger<SoundFlowAudioTap>>().Object,
      engineMock.Object,
      managerMock.Object);

    Assert.True(tap.IsActive, "Fingerprinting must be active once the source is promoted");
  }

  /// <summary>
  /// Polls a condition to a deadline. Used instead of a fixed Task.Delay because
  /// TryAcquireAudioCaptureAsync is fire-and-forget (:370) — there is no handle to await, so
  /// the test must synchronize on the observation rather than on elapsed time
  /// (CLAUDE.md § Test Timing).
  /// </summary>
  /// <remarks>
  /// ⚠ <b>A deadline is a wall clock, so this helper is NOT starvation-proof on its own.</b>
  /// It gives up once <paramref name="timeoutMs"/> elapses whether the condition came true or
  /// not, and then fails <b>here</b>, on the closing assertion below, naming the timeout — it
  /// does NOT return a false condition to the caller. (An earlier revision of this remark said
  /// it returns and "the caller's next assertion then fails", which contradicted its own third
  /// paragraph and the code directly beneath it.) An earlier revision still claimed starvation
  /// could only slow these tests and never flip a pass to a fail; that was wrong too, and it was
  /// measured wrong — disabling a dispatch arm made a caller sit here for the full 5 s and then
  /// fail, which is exactly what §4.1's mutation A produced.
  ///
  /// <para>
  /// What actually makes these tests deterministic is upstream, and it is not patience: the
  /// handler runs to completion SYNCHRONOUSLY inside <c>btMock.Raise</c>.
  /// <c>OnDeviceConnected</c> starts <c>TryAcquireAudioCaptureAsync</c> by direct invocation
  /// rather than <c>Task.Run</c>, <c>GetAudioCaptureDeviceAsync</c> is set up to return
  /// <c>Task.FromResult</c>, and <c>_routeLock.WaitAsync()</c> is uncontended (the background
  /// retry loop sleeps 10 s before its first attempt), so there is no incomplete await
  /// anywhere on that path. The condition is therefore already true on its first evaluation
  /// and this helper never actually awaits. <b>Add a real await point to that path and these
  /// tests become timing races — the deadline is not the safety net.</b>
  /// </para>
  ///
  /// <para>
  /// The closing assertion exists so a starved or genuinely broken run fails HERE, naming the
  /// timeout, instead of downstream on a confusing state mismatch.
  /// </para>
  /// </remarks>
  private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
  {
    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
    while (!condition() && DateTime.UtcNow < deadline)
    {
      await Task.Delay(10);
    }

    Assert.True(condition(), $"WaitForAsync timed out after {timeoutMs} ms — condition never became true.");
  }
}
