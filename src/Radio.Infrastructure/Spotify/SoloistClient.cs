using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;

namespace Radio.Infrastructure.Spotify;

/// <summary>
/// Keeps one connection to Spotify Soloist's local WebSocket, mirrors its state and sends it commands.
/// Does nothing while <see cref="SpotifyOptions.Enabled"/> is false.
/// </summary>
public sealed class SoloistClient : BackgroundService, ISpotifyPlayer
{
  private static readonly TimeSpan LeaveTimeout = TimeSpan.FromSeconds(1.5);
  private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
  private const int MaxMessageBytes = 4 * 1024 * 1024;

  private readonly ILogger<SoloistClient> _logger;
  private readonly IOptionsMonitor<SpotifyOptions> _options;
  private readonly SemaphoreSlim _commandLock = new(1, 1);
  private readonly SemaphoreSlim _sendLock = new(1, 1);
  private readonly object _stateLock = new();

  private SpotifyPlayerState _state = SpotifyPlayerState.Disconnected;
  private ClientWebSocket? _socket;
  private PendingCommand? _pending;

  /// <summary>Creates the client. The host starts it.</summary>
  public SoloistClient(ILogger<SoloistClient> logger, IOptionsMonitor<SpotifyOptions> options)
  {
    _logger = logger;
    _options = options;
  }

  /// <inheritdoc/>
  public SpotifyPlayerState State
  {
    get
    {
      lock (_stateLock)
      {
        return _state;
      }
    }
  }

  /// <inheritdoc/>
  public event EventHandler<SpotifyPlayerState>? StateChanged;

  /// <inheritdoc/>
  public Task PlayAsync(string? uri = null, CancellationToken cancellationToken = default) =>
    SendCommandAsync("play", uri is null ? null : new() { ["uri"] = uri }, cancellationToken);

  /// <inheritdoc/>
  public Task PauseAsync(CancellationToken cancellationToken = default) =>
    SendCommandAsync("pause", null, cancellationToken);

  /// <inheritdoc/>
  public Task NextAsync(CancellationToken cancellationToken = default) =>
    SendCommandAsync("skip_next", null, cancellationToken);

  /// <inheritdoc/>
  public Task PreviousAsync(CancellationToken cancellationToken = default) =>
    SendCommandAsync("skip_prev", null, cancellationToken);

  /// <inheritdoc/>
  public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) =>
    SendCommandAsync("seek", new() { ["position_ms"] = (long)Math.Max(0, position.TotalMilliseconds) }, cancellationToken);

  /// <inheritdoc/>
  public Task SetShuffleAsync(bool enabled, CancellationToken cancellationToken = default) =>
    SendCommandAsync("set_shuffle", new() { ["enabled"] = enabled }, cancellationToken);

  /// <inheritdoc/>
  public async Task SetRepeatAsync(string mode, CancellationToken cancellationToken = default)
  {
    // The documented order: the mode being turned off goes first.
    if (mode == "track")
    {
      await SendCommandAsync("set_repeat_context", new() { ["enabled"] = false }, cancellationToken);
      await SendCommandAsync("set_repeat_track", new() { ["enabled"] = true }, cancellationToken);
    }
    else
    {
      await SendCommandAsync("set_repeat_track", new() { ["enabled"] = false }, cancellationToken);
      await SendCommandAsync("set_repeat_context", new() { ["enabled"] = mode == "context" }, cancellationToken);
    }
  }

  /// <inheritdoc/>
  public Task AddToQueueAsync(string trackUri, CancellationToken cancellationToken = default) =>
    SendCommandAsync("add_to_queue", new() { ["uri"] = trackUri }, cancellationToken);

  /// <summary>
  /// The socket address, or null when it is not a loopback one. Soloist's socket has no authentication, so
  /// anything else would mean control of the owner's account crossing the network.
  /// </summary>
  internal static Uri? ParsePlayerUrl(string? url) =>
    Uri.TryCreate(url, UriKind.Absolute, out var uri)
    && uri.Scheme == "ws"
    && (uri.Host == "localhost" || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip)))
      ? uri
      : null;

  /// <inheritdoc/>
  /// <remarks>Pauses first: once this service is gone nothing captures the player, and it would play on unheard.</remarks>
  public override async Task StopAsync(CancellationToken cancellationToken)
  {
    await PauseBeforeLeavingAsync();
    await base.StopAsync(cancellationToken);
  }

  private async Task PauseBeforeLeavingAsync()
  {
    if (!State.IsPlaying)
    {
      return;
    }

    try
    {
      await PauseAsync(CancellationToken.None).WaitAsync(LeaveTimeout);
    }
    catch (Exception ex) when (ex is SpotifyPlayerException or TimeoutException)
    {
      _logger.LogWarning("Spotify did not pause before disconnecting: {Reason}", ex.Message);
    }
  }

  /// <inheritdoc/>
  protected override async Task ExecuteAsync(CancellationToken stoppingToken)
  {
    using var optionsChanged = new SemaphoreSlim(0, 1);
    using var subscription = _options.OnChange(_ =>
    {
      try
      {
        optionsChanged.Release();
      }
      catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
      {
        // Already signalled, or shutting down.
      }
    });

    var failures = 0;
    while (!stoppingToken.IsCancellationRequested)
    {
      try
      {
        var options = _options.CurrentValue;
        if (!options.Enabled)
        {
          await optionsChanged.WaitAsync(stoppingToken);
          continue;
        }

        if (ParsePlayerUrl(options.PlayerUrl) is not { } url)
        {
          _logger.LogError("Spotify:PlayerUrl must be a ws:// loopback address; not connecting to {Url}", options.PlayerUrl);
          await optionsChanged.WaitAsync(stoppingToken);
          continue;
        }

        var connected = await RunConnectionAsync(url, stoppingToken);
        failures = connected ? 1 : failures + 1;
        if (failures == 1)
        {
          // Once per outage: this retries for as long as the player is down.
          _logger.LogWarning("The Spotify player at {Url} is not reachable; retrying quietly", url);
        }

        var delay = TimeSpan.FromSeconds(Math.Min(MaxRetryDelay.TotalSeconds, Math.Pow(2, Math.Min(failures, 6) - 1)));
        await optionsChanged.WaitAsync(delay, stoppingToken);
      }
      catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
      {
        break;
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "Unexpected error in the Spotify player connection");
        await Task.Delay(MaxRetryDelay, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
      }
    }
  }

  /// <summary>One connection, start to finish. True if it was established.</summary>
  private async Task<bool> RunConnectionAsync(Uri url, CancellationToken stoppingToken)
  {
    using var socket = new ClientWebSocket();
    using var disabled = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
    using var subscription = _options.OnChange(o =>
    {
      if (!o.Enabled || ParsePlayerUrl(o.PlayerUrl) != url)
      {
        _ = LeaveAsync();
      }
    });

    async Task LeaveAsync()
    {
      await PauseBeforeLeavingAsync();
      try
      {
        disabled.Cancel();
      }
      catch (ObjectDisposedException)
      {
        // The connection ended first.
      }
    }

    var established = false;
    try
    {
      using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(disabled.Token))
      {
        connectTimeout.CancelAfter(CommandTimeout);
        await socket.ConnectAsync(url, connectTimeout.Token);
      }

      established = true;
      Volatile.Write(ref _socket, socket);
      _logger.LogInformation("Connected to the Spotify player at {Url}", url);
      Update(s => s with { IsConnected = true });
      await ReceiveAsync(socket, disabled.Token);
    }
    catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or InvalidDataException or SpotifyPlayerException)
    {
      stoppingToken.ThrowIfCancellationRequested();
      _logger.LogDebug(ex, "Spotify player connection ended");
    }
    finally
    {
      Volatile.Write(ref _socket, null);
      Interlocked.Exchange(ref _pending, null)?.Done.TrySetException(
        new SpotifyPlayerException("The Spotify player stopped responding."));
      if (established)
      {
        Update(_ => SpotifyPlayerState.Disconnected);
      }
    }

    return established;
  }

  private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken cancellationToken)
  {
    var buffer = new ArrayBufferWriter<byte>(16 * 1024);
    while (true)
    {
      buffer.ResetWrittenCount();
      ValueWebSocketReceiveResult result;
      do
      {
        result = await socket.ReceiveAsync(buffer.GetMemory(8 * 1024), cancellationToken);
        buffer.Advance(result.Count);
        if (buffer.WrittenCount > MaxMessageBytes)
        {
          throw new InvalidDataException("Spotify player message too large");
        }
      }
      while (!result.EndOfMessage);

      if (result.MessageType == WebSocketMessageType.Close)
      {
        return;
      }

      try
      {
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        await HandleAsync(document.RootElement, cancellationToken);
      }
      catch (JsonException ex)
      {
        _logger.LogDebug(ex, "Ignoring a malformed message from the Spotify player");
      }
    }
  }

  private async Task HandleAsync(JsonElement message, CancellationToken cancellationToken)
  {
    var type = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
      ? t.GetString()
      : null;

    switch (type)
    {
      case "command_result":
        var pending = Volatile.Read(ref _pending);
        if (pending is not null && message.TryGetProperty("command", out var command) && command.GetString() == pending.Name)
        {
          pending.Done.TrySetResult();
        }

        return;

      case "error":
        var text = message.TryGetProperty("message", out var m) ? m.ToString() : "unknown error";
        _logger.LogDebug("The Spotify player reported: {Message}", text);
        // Errors do not name their command; commands are sent one at a time so there is only one it can be.
        Volatile.Read(ref _pending)?.Done.TrySetException(new SpotifyPlayerException(Explain(text)));
        return;
    }

    var wasLoggedIn = State.IsLoggedIn;
    Update(s => SoloistProtocol.Apply(s, message));

    if (!wasLoggedIn && State.IsLoggedIn)
    {
      // playback_state follows a login by itself; the queue is only pushed when it changes.
      await SendAsync(new() { ["type"] = "command", ["command"] = "get_queue", ["limit"] = 20 }, cancellationToken);
    }
  }

  private static string Explain(string error) =>
    error.Contains("requires authentication", StringComparison.OrdinalIgnoreCase)
      ? "Open Spotify on a phone or computer and choose this console from the device list first."
      : $"Spotify said: {error}";

  private async Task SendCommandAsync(string name, Dictionary<string, object>? fields, CancellationToken cancellationToken)
  {
    var message = new Dictionary<string, object>(fields ?? []) { ["type"] = "command", ["command"] = name };

    await _commandLock.WaitAsync(cancellationToken);
    try
    {
      var pending = new PendingCommand(name);
      Volatile.Write(ref _pending, pending);
      await SendAsync(message, cancellationToken);
      await pending.Done.Task.WaitAsync(CommandTimeout, cancellationToken);
    }
    catch (TimeoutException ex)
    {
      throw new SpotifyPlayerException("The Spotify player did not answer.", ex);
    }
    finally
    {
      Volatile.Write(ref _pending, null);
      _commandLock.Release();
    }
  }

  private async Task SendAsync(Dictionary<string, object> message, CancellationToken cancellationToken)
  {
    if (Volatile.Read(ref _socket) is not { State: WebSocketState.Open } socket)
    {
      throw new SpotifyPlayerException("The Spotify player isn't running.");
    }

    await _sendLock.WaitAsync(cancellationToken);
    try
    {
      // Not the caller's token: cancelling a send aborts the whole socket.
      await socket.SendAsync(
        JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);
    }
    catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException)
    {
      throw new SpotifyPlayerException("The Spotify player isn't running.", ex);
    }
    finally
    {
      _sendLock.Release();
    }
  }

  private void Update(Func<SpotifyPlayerState, SpotifyPlayerState> change)
  {
    SpotifyPlayerState next;
    lock (_stateLock)
    {
      next = change(_state);
      if (ReferenceEquals(next, _state))
      {
        return;
      }

      _state = next;
    }

    foreach (var handler in StateChanged?.GetInvocationList().Cast<EventHandler<SpotifyPlayerState>>() ?? [])
    {
      try
      {
        handler(this, next);
      }
      catch (Exception ex)
      {
        _logger.LogError(ex, "A Spotify state subscriber failed");
      }
    }
  }

  private sealed record PendingCommand(string Name)
  {
    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
  }
}
