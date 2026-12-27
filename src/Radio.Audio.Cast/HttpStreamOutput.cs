using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NAudio.Lame;
using NAudio.Wave;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Metrics;

namespace Radio.Audio.Cast;

/// <summary>
/// HTTP audio stream server output implementation.
/// Provides an HTTP endpoint that streams mixed audio to connected clients.
/// This is used to provide audio data to Chromecast devices and other network clients.
/// </summary>
public class HttpStreamOutput : AudioOutputBase
{
  private readonly ILogger<HttpStreamOutput> _logger;
  private readonly HttpStreamOutputOptions _options;
  private readonly IAudioEngine _audioEngine;
  private readonly IMetricsCollector? _metricsCollector;
  private readonly IStreamGuard? _streamGuard;

  private HttpListener? _httpListener;
  private CancellationTokenSource? _serverCts;
  private Task? _serverTask;
  private readonly ConcurrentDictionary<string, HttpStreamClient> _connectedClients = new();
  private DateTime _lastZeroBytesWarning = DateTime.MinValue;

  /// <inheritdoc />
  protected override ILogger Logger => _logger;

  /// <inheritdoc />
  public override AudioOutputType Type => AudioOutputType.HttpStream;

  /// <summary>
  /// Event raised when a client connects to the stream.
  /// </summary>
  public event EventHandler<HttpStreamClientEventArgs>? ClientConnected;

  /// <summary>
  /// Event raised when a client disconnects from the stream.
  /// </summary>
  public event EventHandler<HttpStreamClientEventArgs>? ClientDisconnected;

  /// <summary>
  /// Gets the WAV stream URL for clients to connect to.
  /// </summary>
  public string StreamUrl { get; private set; } = "";

  /// <summary>
  /// Gets the raw PCM stream URL (WAV format) for general clients.
  /// </summary>
  public string RawStreamUrl { get; private set; } = "";

  /// <summary>
  /// Gets the MP3-encoded stream URL for Cast devices.
  /// Cast devices require MP3 for progressive HTTP live streaming
  /// because Chrome's audio element can't handle chunked WAV.
  /// </summary>
  public string Mp3StreamUrl { get; private set; } = "";

  /// <summary>
  /// Gets the number of currently connected clients.
  /// </summary>
  public int ConnectedClientCount => _connectedClients.Count;

  /// <summary>
  /// Gets the configured port for the HTTP stream server.
  /// </summary>
  public int Port => _options.Port;

  /// <summary>
  /// Initializes a new instance of the <see cref="HttpStreamOutput"/> class.
  /// </summary>
  /// <param name="logger">The logger instance.</param>
  /// <param name="options">The HTTP stream output options.</param>
  /// <param name="audioEngine">The audio engine for getting the mixed output stream.</param>
  /// <param name="metricsCollector">Optional metrics collector for pipeline metrics.</param>
  /// <param name="streamGuard">Optional. Decides which clients may hear the current source.</param>
  public HttpStreamOutput(
    ILogger<HttpStreamOutput> logger,
    IOptions<AudioOutputOptions> options,
    IAudioEngine audioEngine,
    IMetricsCollector? metricsCollector = null,
    IStreamGuard? streamGuard = null)
    : base("http-stream", $"HTTP Stream :{options?.Value?.HttpStream?.Port ?? 8080}",
        1.0f, // HTTP streams typically pass through at full volume
        options?.Value?.HttpStream?.Enabled ?? true)
  {
    _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    _options = options?.Value?.HttpStream ?? throw new ArgumentNullException(nameof(options));
    _audioEngine = audioEngine ?? throw new ArgumentNullException(nameof(audioEngine));
    _metricsCollector = metricsCollector;
    _streamGuard = streamGuard;
  }

  /// <inheritdoc />
  public override Task InitializeAsync(CancellationToken cancellationToken = default)
  {
    ValidateCanInitialize();

    State = AudioOutputState.Initializing;

    try
    {
      _logger.LogInformation(
        "Initializing HTTP stream output on port {Port}",
        _options.Port);

      // Create the HTTP listener — single prefix covers both WAV and raw L16 sub-paths
      _httpListener = new HttpListener();
      var prefix = $"http://+:{_options.Port}{_options.EndpointPath}/";
      _httpListener.Prefixes.Add(prefix);

      // Build the stream URLs using actual LAN IP (Chromecast needs a routable IP, not a hostname)
      // Raw L16 endpoint is a sub-path so it's covered by the same URL reservation
      var host = GetLocalIPAddress() ?? Dns.GetHostName();
      StreamUrl = $"http://{host}:{_options.Port}{_options.EndpointPath}";
      RawStreamUrl = $"http://{host}:{_options.Port}{_options.EndpointPath}/raw";
      Mp3StreamUrl = $"http://{host}:{_options.Port}{_options.EndpointPath}/mp3";

      State = AudioOutputState.Ready;
      _logger.LogInformation(
        "HTTP stream output initialized. Stream URL: {StreamUrl}",
        StreamUrl);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to initialize HTTP stream output");
      State = AudioOutputState.Error;
      throw;
    }

    return Task.CompletedTask;
  }

  /// <inheritdoc />
  public override Task StartAsync(CancellationToken cancellationToken = default)
  {
    ValidateCanStart();

    if (_httpListener == null)
    {
      throw new InvalidOperationException("Output not initialized. Call InitializeAsync first.");
    }

    try
    {
      _logger.LogInformation("Starting HTTP stream server on port {Port}", _options.Port);

      _serverCts = new CancellationTokenSource();
      _httpListener.Start();

      // Start accepting connections
      _serverTask = AcceptConnectionsAsync(_serverCts.Token);

      IsEnabledInternal = true;
      State = AudioOutputState.Streaming;

      _logger.LogInformation(
        "HTTP stream server started. Stream URL: {StreamUrl}",
        StreamUrl);
    }
    catch (HttpListenerException ex) when (ex.ErrorCode == 5) // Access Denied
    {
      _logger.LogError(ex, "Access denied starting HTTP stream server. Run as Administrator: netsh http add urlacl url=http://+:{Port}{Path}/ user=Everyone", _options.Port, _options.EndpointPath);
      State = AudioOutputState.Error;
      throw;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Failed to start HTTP stream server");
      State = AudioOutputState.Error;
      throw;
    }

    return Task.CompletedTask;
  }

  /// <inheritdoc />
  public override async Task StopAsync(CancellationToken cancellationToken = default)
  {
    if (!ValidateCanStop())
    {
      return;
    }

    try
    {
      State = AudioOutputState.Stopping;
      _logger.LogInformation("Stopping HTTP stream server");

      // Cancel all client connections
      _serverCts?.Cancel();

      // Disconnect all clients
      foreach (var client in _connectedClients.Values)
      {
        client.Disconnect();
      }
      _connectedClients.Clear();

      // Stop the HTTP listener
      _httpListener?.Stop();

      // Wait for server task to complete
      if (_serverTask != null)
      {
        try
        {
          await _serverTask.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }
        catch (TimeoutException)
        {
          _logger.LogWarning("Server task did not complete within timeout");
        }
        catch (OperationCanceledException)
        {
          // Expected
        }
      }

      _serverCts?.Dispose();
      _serverCts = null;

      IsEnabledInternal = false;
      State = AudioOutputState.Stopped;

      _logger.LogInformation("HTTP stream server stopped");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error stopping HTTP stream server");
      State = AudioOutputState.Error;
      throw;
    }
  }

  /// <summary>
  /// Gets information about all connected clients.
  /// </summary>
  /// <returns>A list of connected client information.</returns>
  public IReadOnlyList<HttpStreamClientInfo> GetConnectedClients()
  {
    return _connectedClients.Values
      .Select(c => new HttpStreamClientInfo
      {
        ClientId = c.ClientId,
        RemoteEndpoint = c.RemoteEndpoint,
        ConnectedAt = c.ConnectedAt,
        BytesSent = c.BytesSent
      })
      .ToList();
  }

  private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
  {
    _logger.LogDebug("Starting to accept HTTP connections");

    while (!cancellationToken.IsCancellationRequested && _httpListener?.IsListening == true)
    {
      try
      {
        var context = await _httpListener.GetContextAsync().WaitAsync(cancellationToken);

        if (_connectedClients.Count >= _options.MaxConcurrentClients)
        {
          _logger.LogWarning(
            "Maximum clients reached ({Max}), rejecting connection from {Endpoint}",
            _options.MaxConcurrentClients,
            context.Request.RemoteEndPoint);

          context.Response.StatusCode = 503; // Service Unavailable
          context.Response.Close();
          continue;
        }

        // Handle the client connection on a separate task
        _ = HandleClientAsync(context, cancellationToken);
      }
      catch (OperationCanceledException)
      {
        break;
      }
      catch (HttpListenerException ex) when (ex.ErrorCode == 995) // Operation aborted
      {
        break;
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Error accepting HTTP connection");
      }
    }

    _logger.LogDebug("Stopped accepting HTTP connections");
  }

  private async Task HandleClientAsync(HttpListenerContext context, CancellationToken cancellationToken)
  {
    var clientId = Guid.NewGuid().ToString("N");
    var remoteEndpoint = context.Request.RemoteEndPoint?.ToString() ?? "unknown";
    var httpMethod = context.Request.HttpMethod;
    var requestPath = context.Request.Url?.AbsolutePath ?? "";
    var userAgent = context.Request.UserAgent ?? "unknown";

    _logger.LogInformation(
      "HTTP request: {Method} {Path} from {Endpoint} (UA: {UserAgent})",
      httpMethod, requestPath, remoteEndpoint, userAgent);

    // Add CORS headers — required for Google Cast Default Media Receiver
    // which runs in Chrome and enforces cross-origin restrictions
    context.Response.Headers.Add("Access-Control-Allow-Origin", "*");
    context.Response.Headers.Add("Access-Control-Allow-Methods", "GET, OPTIONS");
    context.Response.Headers.Add("Access-Control-Allow-Headers", "Content-Type, Range");

    // Handle CORS preflight requests
    if (httpMethod == "OPTIONS")
    {
      context.Response.StatusCode = 204;
      context.Response.Close();
      return;
    }

    var client = new HttpStreamClient(clientId, remoteEndpoint, context.Response);

    _connectedClients.TryAdd(clientId, client);
    _metricsCollector?.Gauge("audio.stream.client_count", _connectedClients.Count);
    ClientConnected?.Invoke(this, new HttpStreamClientEventArgs { Client = client.ToInfo() });

    try
    {
      // Detect endpoint type from URL path
      var isMp3Endpoint = requestPath.EndsWith("/mp3", StringComparison.OrdinalIgnoreCase);
      var isCastEndpoint = requestPath.EndsWith("/raw", StringComparison.OrdinalIgnoreCase);

      // Set up the response headers
      if (isMp3Endpoint)
      {
        // MP3 endpoint for Google Cast: frame-based format that supports
        // progressive HTTP streaming (unlike WAV which needs content-length).
        context.Response.ContentType = "audio/mpeg";
        context.Response.SendChunked = true;
        context.Response.KeepAlive = true;
        // Signal to Chrome that this is a live stream: no seeking, no caching
        context.Response.Headers.Add("Accept-Ranges", "none");
        context.Response.Headers.Add("Cache-Control", "no-cache, no-store");
      }
      else if (isCastEndpoint)
      {
        context.Response.ContentType = "audio/wav";
        context.Response.SendChunked = true;
        context.Response.KeepAlive = true;
      }
      else
      {
        context.Response.ContentType = _options.ContentType;
        context.Response.SendChunked = true;
        context.Response.KeepAlive = true;
      }

      // Write WAV header for WAV endpoints (not MP3 — LAME writes its own framing)
      if (!isMp3Endpoint && (isCastEndpoint || _options.ContentType == "audio/wav"))
      {
        var header = CreateWavHeader(
          _options.SampleRate,
          _options.Channels,
          _options.BitsPerSample);
        await context.Response.OutputStream.WriteAsync(header, cancellationToken);
      }

      // Create MP3 encoder for the Cast MP3 endpoint
      LameMP3FileWriter? mp3Writer = null;
      if (isMp3Endpoint)
      {
        try
        {
          var waveFormat = new WaveFormat(_options.SampleRate, _options.BitsPerSample, _options.Channels);
          var bitrate = Math.Clamp(_options.Mp3Bitrate, 128, 320);
          mp3Writer = new LameMP3FileWriter(context.Response.OutputStream, waveFormat, bitrate);
          _logger.LogInformation(
            "MP3 encoder started ({Bitrate} kbps CBR, {SampleRate}Hz, {Channels}ch) for client {ClientId}",
            bitrate, _options.SampleRate, _options.Channels, clientId);
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or FileLoadException)
        {
          _logger.LogError(ex,
            "LAME MP3 encoder not available. Install libmp3lame: apt install libmp3lame-dev (Linux) or ensure LAME DLLs are present (Windows).");
          context.Response.StatusCode = 500;
          context.Response.Close();
          return;
        }
      }

      try
      {
        // Create an independent stream reader for this client so multiple
        // clients (and fingerprinting) don't compete for the same read position.
        // MP3 (Cast) clients get a 5-second lag to provide an immediate burst
        // of pre-buffered audio. Combined with maxAheadSeconds=10, the server
        // delivers the burst + continues at >1x until 10s ahead, giving the
        // Cast device a deep enough buffer for stable playback.
        var lagSeconds = isMp3Endpoint ? 5.0 : (double?)null;
        using var audioStream = _audioEngine.CreateStreamReader($"http-client-{clientId}", lagSeconds);
        var buffer = new byte[_options.ClientBufferSize];
        var firstDataSent = false;
        var zeroBytesSince = DateTime.UtcNow;
        var consecutiveZeroReads = 0;

        // Real-time pacing for MP3 streams: track total audio duration sent
        // vs elapsed wall-clock time to prevent Cast device buffer bloat.
        // Without throttling, the ring buffer reader + silence fill delivers
        // data at 2-3x real-time, causing Chrome to buffer ~20s ahead.
        var sendStartTime = DateTime.UtcNow;
        var totalPcmBytesSent = 0L;
        var pcmBytesPerSecond = _options.SampleRate * _options.Channels * (_options.BitsPerSample / 8);
        // Allow Cast devices to build a substantial buffer for stable playback.
        // Latency is determined by the receiver's force-play threshold (3s),
        // not by this cap. A deeper server-side buffer (10s) prevents Chrome
        // from rebuffering after initial playback starts.
        const double maxAheadSeconds = 10.0;

        while (!cancellationToken.IsCancellationRequested && client.IsConnected)
        {
          var bytesRead = await audioStream.ReadAsync(buffer, cancellationToken);

          if (bytesRead == 0)
          {
            consecutiveZeroReads++;
            // Warn if no data for > 5 seconds (throttled to every 5s)
            var now = DateTime.UtcNow;
            if ((now - zeroBytesSince).TotalSeconds > 5 &&
                (now - _lastZeroBytesWarning).TotalSeconds > 5)
            {
              _logger.LogWarning(
                "HttpStream: 0 bytes available for client {ClientId} for {Seconds:F1}s — output tap may not be receiving data",
                clientId, (now - zeroBytesSince).TotalSeconds);
              _lastZeroBytesWarning = now;
            }
            await Task.Delay(10, cancellationToken);
            continue;
          }

          consecutiveZeroReads = 0;
          zeroBytesSince = DateTime.UtcNow;

          if (_streamGuard?.MayHear(context.Request.RemoteEndPoint?.Address) == false)
          {
            Array.Clear(buffer, 0, bytesRead);
          }

          if (!firstDataSent)
          {
            firstDataSent = true;
            _logger.LogInformation(
              "HttpStream: First {Bytes} bytes sent to client {ClientId} (MP3: {IsMp3})",
              bytesRead, clientId, mp3Writer != null);
          }

          try
          {
            if (mp3Writer != null)
            {
              // Feed PCM data through LAME encoder — writes MP3 frames to output stream
              mp3Writer.Write(buffer, 0, bytesRead);
              // Only flush the underlying HTTP output stream, NOT the LAME encoder.
              // mp3Writer.Flush() calls lame_encode_flush() which can signal end-of-stream
              // to Chrome's media receiver, causing it to disconnect after the first chunk.
              context.Response.OutputStream.Flush();

              // Throttle MP3 delivery to approximate real-time rate.
              // The ring buffer reader returns both real audio data and silence
              // fill (to keep streams alive during source pauses), which together
              // exceed real-time rate. Without throttling, Cast devices accumulate
              // ~20s of buffer, adding massive latency.
              totalPcmBytesSent += bytesRead;
              var elapsedSec = (DateTime.UtcNow - sendStartTime).TotalSeconds;
              var sentAudioSec = (double)totalPcmBytesSent / pcmBytesPerSecond;
              var aheadSec = sentAudioSec - elapsedSec;

              if (aheadSec > maxAheadSeconds)
              {
                var delayMs = (int)((aheadSec - maxAheadSeconds) * 1000);
                await Task.Delay(delayMs, cancellationToken);
              }
            }
            else
            {
              await context.Response.OutputStream.WriteAsync(
                buffer.AsMemory(0, bytesRead),
                cancellationToken);
            }

            client.AddBytesSent(bytesRead);
          }
          catch (HttpListenerException ex)
          {
            _logger.LogWarning("HttpStream: Client {ClientId} disconnected (HttpListenerException: {Message})",
              clientId, ex.Message);
            break;
          }
          catch (InvalidOperationException ex)
          {
            _logger.LogWarning("HttpStream: Output stream closed for client {ClientId}: {Message}",
              clientId, ex.Message);
            break;
          }
        }

        _logger.LogInformation(
          "HttpStream: Write loop ended for client {ClientId} (cancelled: {Cancelled}, connected: {Connected}, bytes: {Bytes})",
          clientId, cancellationToken.IsCancellationRequested, client.IsConnected, client.BytesSent);
      }
      finally
      {
        if (mp3Writer != null)
        {
          try { mp3Writer.Dispose(); }
          catch { /* Dispose may fail on non-seekable stream (VBR tag write) */ }
        }
      }
    }
    catch (OperationCanceledException)
    {
      // Expected during shutdown
    }
    catch (Exception ex)
    {
      _logger.LogWarning(ex, "Error streaming to client {ClientId}", clientId);
    }
    finally
    {
      client.Disconnect();
      _connectedClients.TryRemove(clientId, out _);

      // Report disconnect metrics
      _metricsCollector?.Gauge("audio.stream.client_count", _connectedClients.Count);
      if (client.BytesSent > 0)
      {
        var formatTag = requestPath.EndsWith("/mp3", StringComparison.OrdinalIgnoreCase) ? "mp3" : "wav";
        _metricsCollector?.Increment("audio.stream.bytes_sent", client.BytesSent,
          new Dictionary<string, string> { ["format"] = formatTag });
      }

      try
      {
        context.Response.Close();
      }
      catch
      {
        // Ignore errors closing response
      }

      _logger.LogInformation(
        "Client disconnected: {ClientId} (sent {Bytes} bytes)",
        clientId, client.BytesSent);

      ClientDisconnected?.Invoke(this, new HttpStreamClientEventArgs { Client = client.ToInfo() });
    }
  }

  /// <summary>
  /// Gets the local LAN IP address by scanning network interfaces.
  /// Filters out virtual adapters (Hyper-V, WSL, Docker) to prefer real LAN IPs.
  /// </summary>
  private static string? GetLocalIPAddress()
  {
    string? fallbackIp = null;

    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
    {
      if (ni.OperationalStatus != OperationalStatus.Up)
      {
        continue;
      }
      if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
      {
        continue;
      }

      // Skip virtual adapters (Hyper-V, WSL, Docker, VPN tunnels)
      var desc = ni.Description.ToLowerInvariant();
      var name = ni.Name.ToLowerInvariant();
      var isVirtual = desc.Contains("hyper-v") || desc.Contains("virtual") ||
                      name.Contains("vethernet") || name.Contains("wsl") ||
                      desc.Contains("docker") || desc.Contains("vmware") ||
                      desc.Contains("virtualbox");

      var props = ni.GetIPProperties();
      foreach (var addr in props.UnicastAddresses)
      {
        if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(addr.Address))
        {
          continue;
        }

        if (!isVirtual)
        {
          return addr.Address.ToString();
        }

        // Track virtual IP as last resort
        fallbackIp ??= addr.Address.ToString();
      }
    }

    return fallbackIp;
  }

  private static byte[] CreateWavHeader(int sampleRate, int channels, int bitsPerSample)
  {
    // Create a WAV header for streaming
    // For streaming, we use a very large data size (max int) since we don't know the final size
    var byteRate = sampleRate * channels * (bitsPerSample / 8);
    var blockAlign = channels * (bitsPerSample / 8);

    using var ms = new MemoryStream();
    using var writer = new BinaryWriter(ms);

    // RIFF header
    writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
    writer.Write(int.MaxValue); // File size (unknown for streaming)
    writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));

    // fmt subchunk
    writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
    writer.Write(16); // Subchunk size for PCM
    writer.Write((short)1); // Audio format (1 = PCM)
    writer.Write((short)channels);
    writer.Write(sampleRate);
    writer.Write(byteRate);
    writer.Write((short)blockAlign);
    writer.Write((short)bitsPerSample);

    // data subchunk
    writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
    writer.Write(int.MaxValue); // Data size (unknown for streaming)

    return ms.ToArray();
  }

  /// <inheritdoc />
  public override async ValueTask DisposeAsync()
  {
    if (IsDisposed)
    {
      return;
    }

    if (State == AudioOutputState.Streaming)
    {
      try
      {
        await StopAsync();
      }
      catch (Exception ex)
      {
        _logger.LogWarning(ex, "Error stopping server during dispose");
      }
    }

    _httpListener?.Close();
    _serverCts?.Dispose();

    DisposeBase();
  }
}

/// <summary>
/// Represents a connected HTTP stream client.
/// </summary>
internal class HttpStreamClient
{
  private long _bytesSent;
  private bool _isConnected = true;

  public string ClientId { get; }
  public string RemoteEndpoint { get; }
  public DateTimeOffset ConnectedAt { get; }
  public HttpListenerResponse Response { get; }

  public long BytesSent => Interlocked.Read(ref _bytesSent);
  public bool IsConnected => _isConnected;

  public HttpStreamClient(string clientId, string remoteEndpoint, HttpListenerResponse response)
  {
    ClientId = clientId;
    RemoteEndpoint = remoteEndpoint;
    Response = response;
    ConnectedAt = DateTimeOffset.UtcNow;
  }

  public void AddBytesSent(int bytes)
  {
    Interlocked.Add(ref _bytesSent, bytes);
  }

  public void Disconnect()
  {
    _isConnected = false;
  }

  public HttpStreamClientInfo ToInfo() => new()
  {
    ClientId = ClientId,
    RemoteEndpoint = RemoteEndpoint,
    ConnectedAt = ConnectedAt,
    BytesSent = BytesSent
  };
}

/// <summary>
/// Information about a connected HTTP stream client.
/// </summary>
public record HttpStreamClientInfo
{
  /// <summary>
  /// Gets the unique client identifier.
  /// </summary>
  public required string ClientId { get; init; }

  /// <summary>
  /// Gets the remote endpoint address.
  /// </summary>
  public required string RemoteEndpoint { get; init; }

  /// <summary>
  /// Gets when the client connected.
  /// </summary>
  public required DateTimeOffset ConnectedAt { get; init; }

  /// <summary>
  /// Gets the number of bytes sent to this client.
  /// </summary>
  public required long BytesSent { get; init; }
}

/// <summary>
/// Event arguments for HTTP stream client events.
/// </summary>
public class HttpStreamClientEventArgs : EventArgs
{
  /// <summary>
  /// Gets the client information.
  /// </summary>
  public required HttpStreamClientInfo Client { get; init; }
}
