using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;

namespace Radio.Infrastructure.Tests.Spotify;

/// <summary>An options monitor whose value the test changes.</summary>
internal sealed class TestOptions<T>(T value) : IOptionsMonitor<T>
{
  private event Action<T, string?>? Changed;

  public T CurrentValue { get; private set; } = value;

  public T Get(string? name) => CurrentValue;

  public IDisposable OnChange(Action<T, string?> listener)
  {
    Changed += listener;
    return new Unsubscribe(() => Changed -= listener);
  }

  public void Set(T next)
  {
    CurrentValue = next;
    Changed?.Invoke(next, null);
  }

  private sealed class Unsubscribe(Action action) : IDisposable
  {
    public void Dispose() => action();
  }
}

/// <summary>A player that records commands and reports what the test tells it to.</summary>
internal sealed class FakePlayer : ISpotifyPlayer
{
  public List<string> Commands { get; } = [];

  public Func<string, Task>? OnCommand { get; set; }

  public SpotifyPlayerState State { get; private set; } = new()
  {
    IsConnected = true,
    IsLoggedIn = true,
    DeviceName = "Radio Console"
  };

  public event EventHandler<SpotifyPlayerState>? StateChanged;

  public void Report(SpotifyPlayerState state)
  {
    State = state;
    StateChanged?.Invoke(this, state);
  }

  public Task PlayAsync(string? uri, CancellationToken cancellationToken) => Do($"play {uri}".TrimEnd());

  public Task PauseAsync(CancellationToken cancellationToken) => Do("pause");

  public Task NextAsync(CancellationToken cancellationToken) => Do("next");

  public Task PreviousAsync(CancellationToken cancellationToken) => Do("previous");

  public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken) => Do($"seek {position.TotalSeconds}");

  public Task SetShuffleAsync(bool enabled, CancellationToken cancellationToken) => Do($"shuffle {enabled}");

  public Task SetRepeatAsync(string mode, CancellationToken cancellationToken) => Do($"repeat {mode}");

  public Task AddToQueueAsync(string trackUri, CancellationToken cancellationToken) => Do($"queue {trackUri}");

  private Task Do(string command)
  {
    Commands.Add(command);
    return OnCommand?.Invoke(command) ?? Task.CompletedTask;
  }
}

/// <summary>Soloist's side of the WebSocket, following its published protocol.</summary>
internal sealed class FakeSoloist : IDisposable
{
  private readonly HttpListener _listener = new();
  private readonly CancellationTokenSource _stop = new();
  private WebSocket? _client;

  public FakeSoloist()
  {
    using var probe = new TcpListener(IPAddress.Loopback, 0);
    probe.Start();
    var port = ((IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();
    Url = $"ws://127.0.0.1:{port}";
    _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
    _listener.Start();
    _ = AcceptAsync();
  }

  public string Url { get; }

  public ConcurrentQueue<JsonElement> Received { get; } = new();

  /// <summary>The reply to a command: null for the normal acknowledgement, "" for none at all.</summary>
  public Func<string, string?> Reply { get; set; } = _ => null;

  public IEnumerable<string> Commands => Received.Select(m => m.GetProperty("command").GetString()!);

  public Task SendAsync(string json) =>
    _client!.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

  public Task HangUpAsync() => _client!.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

  public void Dispose()
  {
    _stop.Cancel();
    _listener.Close();
  }

  private async Task AcceptAsync()
  {
    try
    {
      while (!_stop.IsCancellationRequested)
      {
        var context = await _listener.GetContextAsync();
        _client = (await context.AcceptWebSocketAsync(null)).WebSocket;
        _ = ServeAsync(_client);
      }
    }
    catch (Exception) when (_stop.IsCancellationRequested)
    {
    }
  }

  private async Task ServeAsync(WebSocket socket)
  {
    var buffer = new byte[64 * 1024];
    try
    {
      while (socket.State == WebSocketState.Open)
      {
        var result = await socket.ReceiveAsync(buffer, _stop.Token);
        if (result.MessageType == WebSocketMessageType.Close)
        {
          return;
        }

        var message = JsonDocument.Parse(buffer.AsMemory(0, result.Count)).RootElement.Clone();
        Received.Enqueue(message);
        var name = message.GetProperty("command").GetString()!;
        var reply = Reply(name) ?? $$"""{"type":"command_result","command":"{{name}}"}""";
        if (reply.Length > 0 && name != "get_queue")
        {
          await SendAsync(reply);
        }
      }
    }
    catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
    {
    }
  }
}

internal static class Eventually
{
  /// <summary>Waits for something another thread is about to do.</summary>
  public static async Task True(Func<bool> condition, string what)
  {
    for (var i = 0; i < 500; i++)
    {
      if (condition())
      {
        return;
      }

      await Task.Delay(10);
    }

    Assert.Fail($"Timed out waiting for: {what}");
  }
}
