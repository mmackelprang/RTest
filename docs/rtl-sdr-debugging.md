# RTL-SDR Hardware Debugging Guide

**Comprehensive resource for debugging RTL-SDR hardware audio capture issues**

This guide covers IQ data flow verification, gain settings, and software integration strategies for RTL-SDR devices in .NET and similar environments.

**Last Updated:** 2026-01-05

---

## Table of Contents

1. [Understanding RTL-SDR Architecture](#understanding-rtl-sdr-architecture)
2. [IQ Data Flow Verification](#iq-data-flow-verification)
3. [Gain Settings and AGC](#gain-settings-and-agc)

---

## Understanding RTL-SDR Architecture

### Hardware Components

The RTL-SDR dongle consists of two main chips:

1. **RTL2832U** - Demodulator chip (handles USB, IQ sampling)
2. **R820T/R820T2/R860** - Tuner chip (RF front-end, frequency selection)

### Signal Flow

```
Antenna → Tuner (R820T2) → ADC → RTL2832U → USB → PC
                ↓              ↓
           RF Gain        IQ Samples (8-bit)
```

### IQ Sample Format

RTL-SDR outputs **8-bit unsigned IQ samples** centered at 127.5:

```
Raw byte format: [I₀, Q₀, I₁, Q₁, I₂, Q₂, ...]
Value range: 0-255 (unsigned)
Center point: 127.5
```

**Conversion to normalized float (-1.0 to 1.0):**

```csharp
float iNormalized = (iRaw - 127.5f) / 127.5f;
float qNormalized = (qRaw - 127.5f) / 127.5f;
```

**Evidence** ([RTLSDRDevice.cs#L442-L461](https://github.com/yourusername/RTest/blob/main/src/RTLSDRCore/Hardware/RTLSDRDevice.cs#L442-L461)):
```csharp
private static IqSample[] ConvertToIqSamples(byte[] rawBuffer, int bytesRead)
{
    var sampleCount = bytesRead / 2;
    var samples = new IqSample[sampleCount];

    for (var i = 0; i < sampleCount; i++)
    {
        // RTL-SDR returns unsigned 8-bit values centered at 127.5
        var iRaw = rawBuffer[i * 2];
        var qRaw = rawBuffer[i * 2 + 1];

        // Convert to normalized float (-1.0 to 1.0)
        var iFloat = (iRaw - 127.5f) / 127.5f;
        var qFloat = (qRaw - 127.5f) / 127.5f;

        samples[i] = new IqSample(iFloat, qFloat);
    }

    return samples;
}
```

---

## IQ Data Flow Verification

### Step 1: Verify Device Detection

**Test device enumeration:**

```csharp
var devices = RtlSdrDevice.EnumerateDevices();
if (devices.Count == 0)
{
    Logger.Error("No RTL-SDR devices found");
    // Check: USB connection, drivers, permissions
}
```

**Expected output:**
```
Found 1 RTL-SDR device(s)
Device 0: Realtek RTL2838UHIDIR
Manufacturer: Realtek
Serial: 00000001
```

**Common issues:**
- Device not detected → Check USB cable, try different port
- Wrong driver installed → Use Zadig to install WinUSB driver
- Permission denied (Linux) → Add user to `plugdev` group

### Step 2: Verify Device Opens Successfully

```csharp
using var device = new RtlSdrDevice(0);
if (!device.Open())
{
    Logger.Error("Failed to open device");
    // Check: Device in use, driver issues, hardware fault
}
```

**Evidence** ([RTLSDRDevice.cs#L117-L154](https://github.com/yourusername/RTest/blob/main/src/RTLSDRCore/Hardware/RTLSDRDevice.cs#L117-L154)):
```csharp
public bool Open()
{
    if (_isOpen)
    {
        Logger.Warning("Device is already open");
        return false;
    }

    try
    {
        var result = NativeMethods.rtlsdr_open(out _deviceHandle, (uint)_deviceIndex);
        if (result != 0)
        {
            Logger.Error("Failed to open RTL-SDR device {Index}: error {Error}", 
                _deviceIndex, result);
            return false;
        }

        _isOpen = true;
        Logger.Information("Opened RTL-SDR device {Index}: {Name}", 
            _deviceIndex, _deviceInfo?.Name);

        // Reset buffer to clear any stale data
        NativeMethods.rtlsdr_reset_buffer(_deviceHandle);

        return true;
    }
    catch (DllNotFoundException ex)
    {
        Logger.Error(ex, "RTL-SDR library not found");
        return false;
    }
}
```

### Step 3: Configure Sample Rate

**Supported sample rates:** 250 kHz - 3.2 MHz

```csharp
// For FM broadcast (wideband)
device.SetSampleRate(2_400_000); // 2.4 MSPS

// For narrowband (AM, SSB)
device.SetSampleRate(1_024_000); // 1.024 MSPS
```

**Verify actual rate:**
```csharp
var actualRate = device.GetSampleRate();
Logger.Information("Sample rate set to {Rate} Hz", actualRate);
```

**Common issues:**
- Requested rate not supported → Use closest supported rate
- Rate mismatch → Check actual vs requested rate
- USB bandwidth limitations → Lower sample rate or use USB 2.0 port

### Step 4: Verify IQ Data Reception

**Test synchronous read:**

```csharp
var buffer = new IqSample[16384];
var samplesRead = device.ReadSamples(buffer);

if (samplesRead == 0)
{
    Logger.Error("No samples received");
    // Check: Frequency set, gain configured, antenna connected
}

Logger.Information("Received {Count} IQ samples", samplesRead);
```

**Validate IQ data quality:**

```csharp
// Check for DC offset (should be near zero after conversion)
var iMean = buffer.Take(samplesRead).Average(s => s.I);
var qMean = buffer.Take(samplesRead).Average(s => s.Q);

Logger.Information("DC offset: I={IMean:F4}, Q={QMean:F4}", iMean, qMean);

// Check for signal presence (magnitude should vary)
var magnitudes = buffer.Take(samplesRead).Select(s => s.Magnitude).ToArray();
var minMag = magnitudes.Min();
var maxMag = magnitudes.Max();
var avgMag = magnitudes.Average();

Logger.Information("Magnitude: Min={Min:F4}, Max={Max:F4}, Avg={Avg:F4}", 
    minMag, maxMag, avgMag);
```

**Expected results:**
- DC offset: -0.01 to +0.01 (near zero)
- Magnitude variation: Should see dynamic range
- No signal: All magnitudes near zero → Check antenna, frequency, gain

### Step 5: Verify Streaming Mode

**Evidence** ([RTLSDRDevice.cs#L404-L440](https://github.com/yourusername/RTest/blob/main/src/RTLSDRCore/Hardware/RTLSDRDevice.cs#L404-L440)):

```csharp
private void StreamingLoop(CancellationToken ct)
{
    const int bufferSize = 16384 * 2; // Interleaved I/Q bytes
    var rawBuffer = new byte[bufferSize];

    while (!ct.IsCancellationRequested && _isOpen)
    {
        try
        {
            var bytesRead = 0;
            var result = NativeMethods.rtlsdr_read_sync(_deviceHandle, 
                rawBuffer, bufferSize, out bytesRead);

            if (result != 0 || bytesRead == 0)
            {
                if (!ct.IsCancellationRequested)
                {
                    Thread.Sleep(10);
                }
                continue;
            }

            // Convert raw bytes to IQ samples
            var samples = ConvertToIqSamples(rawBuffer, bytesRead);
            SamplesAvailable?.Invoke(this, new IqSamplesEventArgs(samples));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error in streaming loop");
            Thread.Sleep(100);
        }
    }
}
```

**Monitor streaming health:**

```csharp
device.SamplesAvailable += (sender, e) =>
{
    var sampleRate = device.GetSampleRate();
    var expectedSamplesPerSecond = sampleRate;
    var actualSamplesPerSecond = e.Samples.Length * callbacksPerSecond;
    
    Logger.Debug("Streaming: {Count} samples, Rate: {Rate} Hz", 
        e.Samples.Length, actualSamplesPerSecond);
};
```

---

## Gain Settings and AGC

### Understanding Gain Stages

RTL-SDR has multiple gain stages in the tuner:

1. **LNA Gain** (Low Noise Amplifier)
2. **Mixer Gain**
3. **VGA Gain** (Variable Gain Amplifier)

**Total gain range:** 0 dB to ~50 dB (device dependent)

### Available Gain Values

**Evidence** ([RTLSDRDevice.cs#L106](https://github.com/yourusername/RTest/blob/main/src/RTLSDRCore/Hardware/RTLSDRDevice.cs#L106)):

```csharp
AvailableGains = new[] { 
    0f, 0.9f, 1.4f, 2.7f, 3.7f, 7.7f, 8.7f, 12.5f, 14.4f, 15.7f, 
    16.6f, 19.7f, 20.7f, 22.9f, 25.4f, 28.0f, 29.7f, 32.8f, 33.8f, 
    36.4f, 37.2f, 38.6f, 40.2f, 42.1f, 43.4f, 43.9f, 44.5f, 48.0f, 49.6f 
}
```

## FM acquisition watchdog (AUD-106)

Every FM start (start-up, band change, frequency tune, modulation change, a watchdog step) logs one line at
Information to the file sink (`RTLSDRCore.RadioReceiver`):

```
FM acquisition (band change) on 97.745 MHz: pilot 68 ms, RDS sync 136 ms (judged over 136 ms; pilot level 0.0657, in phase 0.0495, PLL 19000.0 Hz, mean signal 1.00)
```

- **pilot** is the stereo decoder's lock verdict (`StereoFmDecoder.StereoDetected`), the same one that
  switches the L−R matrix on and reports `isStereo` in `/api/radio/state`. Since `AUD-109` it is a lock
  test, not band energy: the pilot's component in phase with the PLL must reach 0.02 and at least 0.5 × the
  pilot band's energy, both averaged over 25 ms; once locked it holds until either falls below its release
  value, 0.012 or 0.25 (hysteresis, so a weak stereo station does not flap). Before `AUD-109` it was energy in
  18.5–19.5 kHz, and empty channels on the box read "pilot 68 ms".
  - A pilot can take up to about 6 blocks (~360 ms) to lock when it starts out of phase with the PLL, so
    "pilot 68 ms" on one start and "pilot 340 ms" on the next is normal.
  - The PLL holds a pilot only a few hertz off 19 kHz. A station whose pilot (or a front end whose crystal)
    is further off reads mono.
  - On a **retune** inside FM (not a start) the first block can still carry the previous station's lock, so
    a retune away from a stereo station may read "pilot 68 ms" on an empty channel.
- **pilot level** and **in phase** are those two quantities averaged over about 4 ms, for diagnosis. On the
  box (`AUD-106`): 0.065 and 0.042–0.050 on a real stereo station; 0.11–0.15 and 0.003–0.011 on channels
  believed empty. A frequency counts as locked for the watchdog on RDS sync, or on 8 consecutive blocks with
  the pilot at the acquire level (0.02 and 0.5; a pilot held only by the hysteresis does not count).
- When there is neither pilot nor RDS, a second line, `FM acquisition snapshot`, records:
  - the IQ DC offset and I/Q power ratio;
  - the composite mean. Multiplied by 75 kHz it estimates how far the carrier is off centre.
  - the PLL;
  - librtlsdr's recorded mode, centre, rate and gain. These are not register reads.

**Recovery** happens only on a frequency that was locked earlier in the process, with neither pilot nor RDS
within 3 s:

1. Re-run the band setup: HF on and off, sample rate, tune, gain.
2. Close and reopen the device.
3. Give up.

Each step logs once at Warning (`FM watchdog: ...`), which reaches journald. An episode ends on a healthy
acquisition, or when a person selects FM again. At most 3 episodes run per hour. If a Warning appears, also
check journald for librtlsdr's `[R82XX] PLL not locked!`.
