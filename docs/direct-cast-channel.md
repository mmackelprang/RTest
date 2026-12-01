# Direct Cast Channel Audio Streaming

## Overview

Direct Cast Channel streaming is an experimental alternative to the standard HTTP-based
Cast audio pipeline. Instead of encoding audio as MP3, serving it over HTTP, and having the
Cast device fetch it, this mode sends raw audio chunks **directly over the Cast protocol's
custom message bus**. The receiver decodes and plays them using the Web Audio API.

### Standard HTTP MP3 Pipeline (default)

```
Audio Engine → TappedOutputStream → MP3 Encode (LAME) → HTTP Server (port 8080)
                                                              ↑
                                         Cast device fetches via HTTP GET
                                              (4-10s end-to-end latency)
```

### Direct Channel Pipeline (experimental)

```
Audio Engine → TappedOutputStream → WAV Header + PCM → Base64 → JSON message
                                                              ↓
                                   Cast device receives via custom message bus
                                       Web Audio API decodes and plays
                                         (target: <1s end-to-end latency)
```

## Why This Exists

The HTTP MP3 path introduces 4-10 seconds of latency due to:
1. **MP3 encoding** - LAME encoder introduces frame-level latency
2. **HTTP buffering** - Chrome's media element buffers several seconds before playing
3. **MP3 decoding** - Frame reassembly on the receiver adds delay
4. **No back-pressure** - The Cast device fetches at its own pace

Direct Channel eliminates all of these by sending audio synchronously over the same
WebSocket-based Cast protocol connection that's already established for control messages.

## Audio Math

The audio engine outputs **48kHz, 16-bit, stereo PCM** = **192,000 bytes/second**.

| Chunk Size | PCM Bytes | Base64 Size | Messages/sec | Within 64KB Limit |
|------------|-----------|-------------|--------------|-------------------|
| 50ms       | 9,600     | ~12.8KB     | 20           | Yes               |
| 100ms      | 19,200    | ~25.6KB     | 10           | Yes               |
| 200ms      | 38,400    | ~51.2KB     | 5            | Yes               |

**Default: 100ms chunks** — good balance of latency vs. overhead. All sizes are well
within the Cast protocol's 64KB message limit.

### Bandwidth

At 100ms chunks: 25.6KB * 10/sec = **256 KB/sec** (~2 Mbps) over the Cast TLS connection.
Compare to the HTTP MP3 path at 192kbps = 24 KB/sec. Direct Channel uses ~10x more
bandwidth but stays well within typical Wi-Fi capacity.

## Protocol

### Message Format (Sender → Receiver)

Audio chunks are sent as JSON on a custom namespace:

```json
{
  "type": "audio",
  "data": "<base64-encoded-WAV>",
  "seq": 42
}
```

- `type`: Always `"audio"` for audio data
- `data`: Complete, self-contained WAV file (44-byte header + PCM data), Base64-encoded.
  Each chunk is independently decodable by `AudioContext.decodeAudioData()`.
- `seq`: Monotonically increasing sequence number for gap detection

### Control Messages

```json
{ "type": "stop" }     // Stop playback and reset scheduler
{ "type": "ping" }     // Request status from receiver
```

### Status Response (Receiver → Sender)

Abridged; `docs/receiver-direct-channel.html` is the authority.

```json
{
  "type": "pong",
  "version": 12,
  "webAudio": true,
  "userAgent": "Mozilla/5.0 ... CrKey/1.56.500000",
  "chunksReceived": 1000,
  "chunksScheduled": 998,
  "isPlaying": true,
  "audioCtxState": "running",
  "pingTs": 1764340000000,
  "pongTs": 1764340000042
}
```

`webAudio` and `userAgent` were added in receiver v12 (AUD-112): `webAudio` is whether the
receiver runtime has `AudioContext` or `webkitAudioContext` at all. The console's capability
probe reads it; see [Speakers that cannot play DirectChannel](#speakers-that-cannot-play-directchannel-aud-112).

The sender does receive this reply since AUD-112. SharpCaster 3.0.0 drops any inbound message
whose `type` is not in its private, case-sensitive `MessageTypes` dictionary (AUD-92), and its
own heartbeat type is `PONG`, not `pong`; `GoogleCastOutput.RegisterCustomChannel` now adds
`pong` to that dictionary. A side effect: `lastRttMs` in the diagnostics is no longer always 0.

## Architecture

### Components

```
┌─────────────────────────────────────────────────────────────┐
│  Radio.API (Host)                                           │
│                                                             │
│  AudioEngineInitializationService                           │
│    └── If DirectChannel: castOutput.SetAudioEngine(engine)  │
│                                                             │
│  DevicesController                                          │
│    └── ConnectToCastDevice: branches on StreamingMode       │
└─────────────────────────────────────────────────────────────┘
                            │
                            ▼
┌─────────────────────────────────────────────────────────────┐
│  Radio.Infrastructure                                       │
│                                                             │
│  GoogleCastOutput                                           │
│    ├── StartAsync() branches on StreamingMode:              │
│    │   ├── "HttpMp3"  → LoadMediaOnCastAsync() [existing]   │
│    │   └── "DirectChannel" → StartDirectChannelAsync()      │
│    │       ├── Creates DirectCastAudioChannel               │
│    │       ├── Creates DirectCastStreamingService            │
│    │       └── Starts background streaming loop             │
│    └── StopAsync() / DisposeAsync() → cleanup               │
│                                                             │
│  DirectCastAudioChannel : ChromecastChannel                 │
│    └── SendMessageAsync(payload, transportId)               │
│        → ChromecastChannel.SendAsync(payload, destinationId)│
│                                                             │
│  DirectCastStreamingService                                 │
│    └── StreamingLoopAsync():                                │
│        1. Read PCM from TappedOutputStreamReader            │
│        2. WavChunkEncoder.Encode() → WAV bytes              │
│        3. Base64 encode → JSON message                      │
│        4. DirectCastAudioChannel.SendMessageAsync()         │
│                                                             │
│  WavChunkEncoder (static)                                   │
│    └── Encode(pcmData, length, sampleRate, channels)        │
│        → 44-byte RIFF/WAVE header + PCM data                │
└─────────────────────────────────────────────────────────────┘
                            │
                Cast Protocol (TLS WebSocket)
                            │
                            ▼
┌─────────────────────────────────────────────────────────────┐
│  Custom Cast Receiver (docs/receiver-direct-channel.html)   │
│                                                             │
│  1. context.addCustomMessageListener(namespace, handler)    │
│  2. Base64 decode → ArrayBuffer                             │
│  3. audioCtx.decodeAudioData() → AudioBuffer                │
│  4. BufferSourceNode.start(nextPlayTime) → gapless playback │
│                                                             │
│  Scheduling:                                                │
│    nextPlayTime tracks the end of the last scheduled buffer │
│    Each new buffer starts exactly where the previous ended  │
│    If nextPlayTime < now (underrun), reset with 50ms buffer │
└─────────────────────────────────────────────────────────────┘
```

### Key Design Decisions

1. **WAV, not raw PCM**: Each chunk includes a WAV header so the receiver can use
   `decodeAudioData()` without needing to know the audio format a priori. The 44-byte
   overhead per chunk is negligible (~0.2% of a 100ms chunk).

2. **Self-contained chunks**: Each message is independently decodable. No state
   carries between chunks. This makes the protocol resilient to dropped messages.

3. **Sequence numbers**: Enable gap detection on the receiver side. If `seq` jumps,
   the receiver logs a warning. Future enhancement: request retransmission.

4. **Reader pacing**: `TappedOutputStreamReader.ReadAsync()` naturally paces to
   real-time when no data is available. The streaming loop doesn't need its own
   timer — it reads as fast as audio is produced.

5. **Graceful fallback**: If `SetAudioEngine()` wasn't called or the transport ID
   is unavailable, `StartDirectChannelAsync()` falls back to the HTTP MP3 path
   automatically.

## Configuration

In `appsettings.json` under `AudioOutput.GoogleCast`:

```json
{
  "AudioOutput": {
    "GoogleCast": {
      "StreamingMode": "DirectChannel",
      "DirectChannelChunkSizeMs": 100,
      "DirectChannelNamespace": "urn:x-cast:com.radioconsole.audio",
      "ApplicationId": "<your-custom-receiver-app-id>"
    }
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `StreamingMode` | `"HttpMp3"` | `"HttpMp3"` or `"DirectChannel"` |
| `DirectChannelChunkSizeMs` | `100` | Chunk size (50-200ms). Lower = less latency, more overhead |
| `DirectChannelNamespace` | `"urn:x-cast:com.radioconsole.audio"` | Must match the receiver |
| `ApplicationId` | `"CC1AD845"` | Must be a custom receiver app ID for DirectChannel |
| `HttpMp3FallbackApplicationId` | `"CC1AD845"` | AUD-112. Receiver launched when a speaker cannot play DirectChannel and falls back to HttpMp3 |
| `DirectChannelUnsupportedModels` | `"Google Home Mini"` | AUD-112. Comma-separated mDNS model names sent straight to the fallback. Empty disables |
| `DirectChannelCapabilityProbeTimeoutMs` | `2500` | AUD-112. How long to wait for the receiver's capability report after launch. 0 disables |

### Speakers that cannot play DirectChannel (AUD-112)

The receiver plays PCM only through Web Audio. Some Cast speakers load the page but have no
Web Audio at all. Measured 2026-11-28 on the house "Office speaker":

- It is a Google Home Mini running **CastLite**. Its user agent is
  `Castlite/1.0 (Google Inc.; Google Home Mini) CrKey/1.68.000001`.
- Its V8 inspector (`http://<ip>:9222/json`, context 1) evaluated `typeof AudioContext` and
  `typeof webkitAudioContext` as `"undefined"`. `window`, `document` and `cast.framework`
  existed, and `location.href` was our receiver page.
- Every DirectChannel cast to it was silent. Meanwhile the console reported `Streaming`, 0 %
  silence and 0 send errors, and the speaker still obeyed volume commands.

With `StreamingMode: DirectChannel`, the console now detects this in two ways:

1. **By model, before launch.** If the speaker's mDNS model (`md`) is listed in
   `DirectChannelUnsupportedModels`, the console launches `HttpMp3FallbackApplicationId` (the
   Default Media Receiver) and streams HttpMp3. It never launches the DirectChannel receiver.
2. **By the receiver's own report, after launch.** Before any audio is sent, the console pings
   the receiver every 500 ms. It waits up to `DirectChannelCapabilityProbeTimeoutMs` for a
   `pong` from it:
   - `webAudio: false`: the console launches the fallback receiver and streams HttpMp3. It
     remembers the speaker until the API restarts, so later casts to it skip the probe.
   - `webAudio: true`: DirectChannel.
   - A `pong` without `webAudio`: the receiver page predates v12. Unknown, decided at once.
     DirectChannel is kept.
   - No `pong` before the timeout: unknown. DirectChannel is kept.

The model list covers the time before GitHub Pages republishes the receiver, and a speaker
that is still running a cached copy of the old page. The receiver's report is the ground
truth for every other model. Only "Google Home Mini" is listed by default, because it is the
only model measured. A Google Nest Mini is probably also CastLite, but nobody has checked, so
the receiver's report is what catches it.

A fallback logs one Warning that names the device, its model and the reason:

```
Cast: Office speaker (Google Home Mini) cannot play DirectChannel — its model 'Google Home Mini'
is listed in GoogleCast:DirectChannelUnsupportedModels; falling back to HttpMp3 via receiver CC1AD845
```

`GET /api/devices/cast/diagnostics` reports the decision as `cast.streamingDecision`. See
[API Diagnostics Endpoint](#api-diagnostics-endpoint).

The HTTP MP3 stream for a fallback is prepared by the API host
(`AudioEngineInitializationService.PrepareHttpMp3FallbackStreamAsync`). The reason is that no
DirectChannel connect path wires the stream itself. An `HttpMp3` configuration does none of
this: it launches `ApplicationId` and streams HttpMp3, exactly as before.

### Setting Up the Custom Receiver

See **[docs/direct-channel-setup-guide.md](direct-channel-setup-guide.md)**
for complete step-by-step instructions including:
- Hosting the receiver HTML over HTTPS
- Registering the app on the Google Cast Developer Console
- Registering Cast devices for development
- Configuring Radio Console
- Verifying the pipeline end-to-end
- Troubleshooting common issues

## SharpCaster Integration Notes

This implementation uses **SharpCaster v3.0.0** for the Cast protocol. Key API details:

### Custom Channel Pattern

```csharp
// Create a custom channel by extending ChromecastChannel
public class DirectCastAudioChannel : ChromecastChannel
{
    public DirectCastAudioChannel(string ns, ILogger logger)
        : base(ns, logger) { }

    public async Task SendMessageAsync(string payload, string destinationId)
    {
        await SendAsync(payload, destinationId);
    }

    public override void OnMessageReceived(string messagePayload, string type)
    {
        // Handle responses from the receiver
    }
}
```

### Wiring the Channel

```csharp
// After LaunchApplicationAsync, get the transport ID
var status = await client.LaunchApplicationAsync(appId);
var transportId = status?.Application?.TransportId;

// Create and wire the channel
var channel = new DirectCastAudioChannel(namespace, logger);
channel.Client = client;  // Public setter on ChromecastChannel

// Send messages
await channel.SendMessageAsync(jsonPayload, transportId);
```

### Important: `RegisterChannel()` is Not Available

SharpCaster v3.0.0's README documents `client.RegisterChannel()`, but the method does not
exist in the actual NuGet package. Setting `channel.Client = client` directly is enough to
send. Receiving takes two more steps, and both use reflection on private SharpCaster state
(`GoogleCastOutput.RegisterCustomChannel`):

1. **Routing.** The channel replaces any earlier one for its namespace in the private
   `Channels` list. The receive loop picks the first channel whose namespace matches.
2. **Delivery** (AUD-92, fixed by AUD-112). The receive loop only dispatches a message whose
   `type` is a key of the private `MessageTypes` dictionary. The value is never read, and the
   lookup is case-sensitive. Any other type is dropped, after a `Debugger.Break()`. So `pong`
   is added to that dictionary. The dictionary is replaced with a copy as one reference
   assignment, never changed in place.

Both steps were checked against the decompiled `lib/net9.0/Sharpcaster.dll`. Re-check them
before any SharpCaster upgrade.

## Receiver Design (Web Audio API)

The receiver (`docs/receiver-direct-channel.html`) uses the **Cast Application Framework
(CAF)** with a purely custom message listener — no `<cast-media-player>` element.

### Gapless Playback Scheduling

```
Time →  ──────────────────────────────────────────────
        [Chunk 1: 0.100s][Chunk 2: 0.100s][Chunk 3: 0.100s]...

nextPlayTime:  0.05     0.15     0.25     0.35
               ↑ initial 50ms buffer
```

Each `AudioBufferSourceNode.start(nextPlayTime)` is scheduled at exactly the end
of the previous buffer. The Web Audio API's sample-accurate scheduling ensures
seamless transitions between chunks.

### Buffer Underrun Recovery

If `nextPlayTime < audioCtx.currentTime` (playback caught up to the schedule):
1. Log a warning
2. Reset `nextPlayTime = now + 0.05` (50ms cushion)
3. Continue scheduling from the new position

This causes a brief audio glitch but quickly recovers. Common causes:
- Network congestion delaying message delivery
- Garbage collection pauses on the Cast device
- CPU contention during `decodeAudioData()`

### AudioContext Auto-Resume

Chrome's autoplay policy may start the `AudioContext` in a `suspended` state.
The receiver calls `audioCtx.resume()` on the first received chunk. CAF receivers
typically don't have autoplay restrictions, but the check is defensive.

## Diagnostics

### Sender-Side Logging

The `DirectCastStreamingService` logs:
- **Startup**: chunk size, namespace, target message rate
- **Every 100 chunks**: total sent, total bytes, error count
- **Errors**: first 3 errors logged individually, then every 50th

### API Diagnostics Endpoint

`GET /api/devices/cast/diagnostics` returns (abridged):
```json
{
  "cast": {
    "state": "Streaming",
    "connectedDevice": "Office speaker",
    "streamingDecision": {
      "device": "Office speaker",
      "model": "Google Home Mini",
      "configuredMode": "DirectChannel",
      "effectiveMode": "HttpMp3",
      "applicationId": "CC1AD845",
      "directChannelCapability": "unsupported-model",
      "fallbackReason": "its model 'Google Home Mini' is listed in GoogleCast:DirectChannelUnsupportedModels"
    },
    "directChannel": null
  }
}
```

`streamingDecision` (AUD-112) describes the latest start, and is null before the first one.
`fallbackReason` is non-null only when HttpMp3 replaced a configured DirectChannel.
`directChannelCapability` is one of:

| Value | Meaning |
|---|---|
| `not-checked` | Nothing was checked. Either HttpMp3 is configured, or DirectChannel could not start for an older reason (no audio engine, or no transport id). In the second case `fallbackReason` says which |
| `supported` | The receiver reported Web Audio |
| `unsupported-reported` | The receiver reported no Web Audio on this start. Fallback taken |
| `unsupported-remembered` | The receiver reported no Web Audio on an earlier start. Fallback taken without launching it |
| `unsupported-model` | The model is listed in `DirectChannelUnsupportedModels`. Fallback taken without launching it |
| `unknown-receiver-predates-report` | A pre-v12 receiver page answered. DirectChannel kept |
| `unknown-no-report` | No answer within the timeout. DirectChannel kept |
| `probe-disabled` | `DirectChannelCapabilityProbeTimeoutMs` is 0. DirectChannel kept |

`directChannel` holds the send-loop statistics (chunks, bytes, errors, `lastRttMs`,
`lastPongJson`) while DirectChannel is streaming.

### Receiver-Side Debugging

Connect to the Cast device's debug port via Chrome:
1. Navigate to `chrome://inspect/#devices`
2. Find the Cast device and click "inspect"
3. Console shows chunk decode times, scheduling info, and underrun warnings

## Risks and Limitations

| Risk | Severity | Mitigation |
|------|----------|------------|
| Cast protocol can't handle 10-20 msgs/sec of ~25KB | High | Configurable chunk size; default HTTP mode as fallback |
| `decodeAudioData()` latency per chunk | Medium | WAV is trivial to decode; monitor via receiver logs |
| Smart speakers with no Web Audio at all (CastLite: Google Home Mini, measured) | High | AUD-112 falls back to HttpMp3 for that speaker, by model or by the receiver's report |
| Receiver replies depend on reflection into SharpCaster's private `MessageTypes` | Low | Re-check against the decompiled package on any SharpCaster upgrade |
| Wi-Fi congestion at 2 Mbps sustained | Low | Well within typical bandwidth; Cast already uses Wi-Fi |

## Testing

### Unit Tests

Existing tests continue to pass — the DirectChannel code path is only activated when
`StreamingMode` is set to `"DirectChannel"`, and the default is `"HttpMp3"`.

### Manual Testing Procedure

1. Register a custom receiver app at https://cast.google.com/publish/
2. Host `docs/receiver-direct-channel.html` at the registered URL
3. Configure `appsettings.json`:
   ```json
   "StreamingMode": "DirectChannel",
   "ApplicationId": "<your-app-id>"
   ```
4. Deploy to the target machine: `./deploy/Deploy-ToLinux.ps1`
5. Connect to a Cast device via the Web UI or API
6. Verify audio plays through the Cast device
7. Measure latency by playing a distinctive sound and timing the Cast output
8. Monitor logs for chunk send rate and errors
9. Switch back to `"HttpMp3"` and verify existing path still works

### Latency Measurement

Compare end-to-end latency between modes:
1. Play a click/beep sound file
2. Record both local output and Cast output simultaneously
3. Measure the time offset in an audio editor (e.g., Audacity)

Expected results:
- **HTTP MP3**: 4-10 seconds
- **Direct Channel**: 0.2-1.0 seconds (theoretical)

## Future Enhancements

- **Opus encoding**: Replace WAV with Opus for ~10x compression, reducing bandwidth
  from ~256 KB/sec to ~25 KB/sec while maintaining quality
- **Adaptive chunk sizing**: Dynamically adjust chunk size based on observed latency
  and message delivery rate
- **Bidirectional communication**: Use a newer SharpCaster version or implement custom
  message routing to receive status updates from the receiver
- **Buffer management**: Implement a small circular buffer on the receiver to absorb
  jitter without increasing baseline latency
- **Multiple receiver support**: Send audio to multiple Cast devices simultaneously
  via the same channel
