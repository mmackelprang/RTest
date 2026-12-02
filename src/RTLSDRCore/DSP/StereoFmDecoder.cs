namespace RTLSDRCore.DSP;

/// <summary>
/// FM stereo multiplex (MPX) decoder.
///
/// Broadcast FM stereo encodes audio as:
///   0–15 kHz   : L+R (mono-compatible sum)
///   19 kHz     : Pilot tone (identifies stereo transmission)
///   23–53 kHz  : DSB-SC modulated L-R (carrier suppressed at 38 kHz)
///
/// Decoding steps:
///   1. Bandpass filter to isolate 19 kHz pilot
///   2. PLL locks to pilot, generates phase-coherent 38 kHz carrier
///   3. Multiply composite by 38 kHz carrier → recovers L-R baseband
///   4. Low-pass filter L+R and L-R to 15 kHz
///   5. Matrix decode: L = (L+R + L-R) / 2, R = (L+R - L-R) / 2
/// </summary>
public class StereoFmDecoder
{
  private readonly int _sampleRate;

  // Pilot detection: 19 kHz bandpass filter (narrow)
  private readonly BandPassFilter _pilotBpf;

  // PLL state for tracking pilot phase
  private float _pllPhase;
  private float _pllFrequency;
  private readonly float _pllCenterFrequency;
  private readonly float _pllBandwidth;
  private readonly float _pllAlpha; // proportional gain
  private readonly float _pllBeta;  // integral gain

  // Audio filters: 15 kHz LPF for L+R and L-R
  private readonly LowPassFilter _lrSumFilter;
  private readonly LowPassFilter _lrDiffFilter;

  // Pilot band energy: the smoothed absolute value of the 19 kHz band-pass output. Diagnostic only
  // since AUD-109 (noise fills this band too, so it cannot tell a pilot from noise).
  private float _pilotStrength;

  // AUD-106: the pilot's component in phase with the PLL (smoothed pilot · sin(PLL phase)). When the
  // PLL is locked the pilot is A·sin(phase) and this tends to A/2; for noise in the pilot band it
  // stays small relative to the band's energy. Diagnostic; the verdict keeps its own average.
  private float _pilotInPhase;
  private const float PilotSmoothingAlpha = 0.001f; // ~4 ms at 240 kHz: the diagnostic readings

  // AUD-109: the lock verdict's own, slower averages of the same two quantities, and the verdict.
  private readonly float _lockAlpha;
  private float _lockInPhase;
  private float _lockStrength;
  private bool _pilotLocked;

  /// <summary>
  /// The verdict's smoothing time constant, in seconds (AUD-109). Chosen in an exploration run while
  /// building AUD-109 (white composite noise, RMS 0.5–4, 120 s, readings every 64 samples): at 25 ms
  /// the noise's in-phase share peaked near 0.2 against the 0.5 needed to acquire and never acquired,
  /// where at 10 ms it peaked near 0.3 and an 8 % pilot under composite noise flapped between stereo
  /// and mono. How soon a pilot locks is set mostly by the PLL's pull-in, not by this: in the same
  /// exploration an 8–10 % pilot locked in 13–16 ms when it started nearly in phase with the PLL, and
  /// in up to about 360 ms (the sixth 68 ms block) when it started nearly opposite
  /// (<c>PilotLockTests</c> asserts within six blocks over the starting phase).
  /// </summary>
  internal const float LockTimeConstantSeconds = 0.025f;

  /// <summary>
  /// The in-phase pilot (the verdict's average of pilot · sin(PLL phase)) needed to declare lock:
  /// 0.02, a pilot of at least 4 % deviation (broadcast pilots are 8–10 %, reading 0.04–0.05).
  /// AUD-106 measured the ~4 ms diagnostic average on the box: 0.042–0.050 on a stereo station,
  /// 0.003–0.011 on channels believed empty.
  /// </summary>
  internal const float AcquireInPhase = 0.02f;

  /// <summary>
  /// The share of the pilot band's energy (the verdict's average of |band-pass output|) that must be
  /// in phase with the PLL to declare lock: a clean locked pilot gives π/4, about 0.78. From AUD-106's
  /// box readings: about 0.65–0.77 on a stereo station, at most about 0.1 on channels believed empty,
  /// whose band energy (0.11–0.15) was higher than the station's (0.065). This share, not the in-phase
  /// level alone, is what rejects strong noise: its in-phase average can exceed 0.02.
  /// </summary>
  internal const float AcquireCoherence = 0.5f;

  /// <summary>Once locked, lock is kept while the in-phase average stays at or above this (hysteresis; see <see cref="AcquireInPhase"/>).</summary>
  internal const float ReleaseInPhase = 0.012f;

  /// <summary>
  /// Once locked, lock is kept while the in-phase share stays at or above this (hysteresis; see
  /// <see cref="AcquireCoherence"/>). In the AUD-109 exploration an 8 % pilot under composite noise
  /// RMS 0.6 flapped once in 20 s with 0.3 here and not at all with 0.25.
  /// </summary>
  internal const float ReleaseCoherence = 0.25f;

  /// <summary>
  /// Whether the decoder judges the 19 kHz pilot locked, and therefore decodes stereo (AUD-109).
  /// Lock is declared when the PLL's in-phase pilot reaches <see cref="AcquireInPhase"/> and is at
  /// least <see cref="AcquireCoherence"/> of the band's energy; it is kept until either falls below
  /// its lower release value (<see cref="ReleaseInPhase"/>, <see cref="ReleaseCoherence"/>), so a
  /// weak stereo station near the line does not flap between stereo and mono. Both are read from
  /// averages over <see cref="LockTimeConstantSeconds"/>, evaluated every sample.
  /// Before AUD-109 this was "band energy above 0.01", which noise on an empty channel exceeds.
  /// <para>
  /// It depends on the PLL holding the pilot, and the PLL's hold-in range is a few hertz (its loop
  /// gain scales with the pilot's amplitude). In the AUD-109 exploration an 8 % pilot 2.5 Hz off
  /// 19 kHz still locked (share 0.37) and one 3 Hz off flapped; a 10 % pilot 3 Hz off held at 0.42.
  /// A pilot further off than that (a broadcaster out of tolerance, or a front end whose crystal is
  /// tens of ppm off) reads mono, where before AUD-109 it read stereo with poor separation.
  /// </para>
  /// </summary>
  public bool StereoDetected => _pilotLocked;

  /// <summary>
  /// Whether the acquire condition (<see cref="AcquireInPhase"/> and <see cref="AcquireCoherence"/>)
  /// holds on the verdict's averages right now, whatever the hysteresis is holding. The FM
  /// acquisition watchdog counts this, not <see cref="StereoDetected"/>, when it records a frequency
  /// as locked, so a station held only by the lower release values is not recorded (AUD-109 review).
  /// </summary>
  internal bool PilotAtAcquireLevel =>
    _lockInPhase >= AcquireInPhase && _lockInPhase >= AcquireCoherence * _lockStrength;

  /// <summary>
  /// The energy in the 19 kHz pilot band (smoothed absolute value of the band-pass output, ~4 ms).
  /// Diagnostic: noise raises it as much as a pilot does, so it is not a pilot detector.
  /// </summary>
  public float PilotStrength => _pilotStrength;

  /// <summary>
  /// The pilot's component in phase with the PLL, smoothed like <see cref="PilotStrength"/>: about
  /// half the pilot's amplitude when the PLL is locked to a pilot (0.05 for a 10 % pilot); small for
  /// noise (AUD-106). Diagnostic; <see cref="StereoDetected"/> reads its own slower average.
  /// </summary>
  public float PilotInPhase => _pilotInPhase;

  /// <summary>The verdict's in-phase pilot average (AUD-109; see <see cref="StereoDetected"/>).</summary>
  internal float LockInPhase => _lockInPhase;

  /// <summary>The verdict's pilot band energy average (AUD-109; see <see cref="StereoDetected"/>).</summary>
  internal float LockStrength => _lockStrength;

  /// <summary>
  /// Current PLL phase in radians (0 to 2π), tracking the 19 kHz pilot.
  /// Used by RDS decoder to derive the phase-coherent 57 kHz (3× pilot) carrier.
  /// </summary>
  public float PllPhase => _pllPhase;

  /// <summary>
  /// Current PLL-tracked frequency in Hz (~19 kHz when locked).
  /// Used by RDS decoder to compute the 57 kHz carrier step rate.
  /// </summary>
  public float PllFrequency => _pllFrequency;

  /// <summary>
  /// Creates a new FM stereo decoder.
  /// </summary>
  /// <param name="sampleRate">Sample rate of the demodulated composite signal (e.g., 240000).</param>
  public StereoFmDecoder(int sampleRate)
  {
    _sampleRate = sampleRate;

    // 19 kHz bandpass for pilot extraction (narrow: 18.5–19.5 kHz)
    _pilotBpf = new BandPassFilter(sampleRate, 18500f, 19500f, taps: 127);

    // PLL tuned to 19 kHz
    _pllCenterFrequency = 19000f;
    _pllFrequency = _pllCenterFrequency;
    _pllPhase = 0;

    // Loop coefficients derived from a 50 Hz design bandwidth. The phase detector's gain is the
    // pilot's amplitude (A/2), so with an 8–10 % pilot the effective loop is far narrower than 50 Hz,
    // and the frequency integrator (_pllBeta, added in Hz) barely moves: hold-in is a few hertz.
    _pllBandwidth = 50f;
    var omega = 2.0f * MathF.PI * _pllBandwidth / sampleRate;
    var dampingFactor = 0.707f; // critically damped
    _pllAlpha = 2.0f * dampingFactor * omega;
    _pllBeta = omega * omega;

    // One-pole smoothing with the verdict's time constant at this sample rate.
    _lockAlpha = 1f - MathF.Exp(-1f / (LockTimeConstantSeconds * sampleRate));

    // 15 kHz LPF for audio recovery (65 taps is adequate at 240 kHz)
    _lrSumFilter = new LowPassFilter(sampleRate, 15000f, taps: 65);
    _lrDiffFilter = new LowPassFilter(sampleRate, 15000f, taps: 65);
  }

  /// <summary>
  /// Decodes a block of FM composite (MPX) mono samples into interleaved stereo.
  /// </summary>
  /// <param name="composite">Input: demodulated FM composite signal at demod sample rate.</param>
  /// <param name="stereoOutput">Output: interleaved L, R samples (must be 2× input length).</param>
  /// <returns>Number of stereo sample pairs written (= input length).</returns>
  public int Decode(ReadOnlySpan<float> composite, Span<float> stereoOutput)
  {
    var count = composite.Length;

    for (int i = 0; i < count; i++)
    {
      var sample = composite[i];

      // 1. Extract pilot tone via bandpass filter
      var pilot = _pilotBpf.Process(sample);

      // Track pilot strength (smoothed absolute value)
      var absPilot = MathF.Abs(pilot);
      _pilotStrength += PilotSmoothingAlpha * (absPilot - _pilotStrength);

      // 2. PLL tracks the pilot phase
      // Phase detector: multiply pilot with PLL quadrature output
      var pllSin = MathF.Sin(_pllPhase);
      var inPhase = pilot * pllSin;
      _pilotInPhase += PilotSmoothingAlpha * (inPhase - _pilotInPhase);

      // AUD-109: the lock verdict, with hysteresis (see StereoDetected).
      _lockInPhase += _lockAlpha * (inPhase - _lockInPhase);
      _lockStrength += _lockAlpha * (absPilot - _lockStrength);
      if (_pilotLocked)
      {
        _pilotLocked = _lockInPhase >= ReleaseInPhase && _lockInPhase >= ReleaseCoherence * _lockStrength;
      }
      else
      {
        _pilotLocked = PilotAtAcquireLevel;
      }

      var pllCos = MathF.Cos(_pllPhase);
      var phaseError = pilot * pllCos; // error signal (zero when locked)

      // Loop filter (2nd order)
      _pllFrequency += _pllBeta * phaseError;
      _pllPhase += 2.0f * MathF.PI * _pllFrequency / _sampleRate
                   + _pllAlpha * phaseError;

      // Keep phase in [0, 2π)
      if (_pllPhase > 2.0f * MathF.PI)
      {
        _pllPhase -= 2.0f * MathF.PI;
      }
      else if (_pllPhase < 0)
      {
        _pllPhase += 2.0f * MathF.PI;
      }

      // 3. Generate 38 kHz carrier from doubled PLL phase
      var carrier38 = MathF.Sin(2.0f * _pllPhase);

      // 4. Recover L+R and L-R
      var lrSum = _lrSumFilter.Process(sample);
      var lrDiff = _lrDiffFilter.Process(sample * carrier38 * 2.0f);

      float left, right;
      if (StereoDetected)
      {
        // 5. Matrix decode
        left = (lrSum + lrDiff) * 0.5f;
        right = (lrSum - lrDiff) * 0.5f;
      }
      else
      {
        // No pilot — output mono (avoid noise from L-R channel)
        left = lrSum;
        right = lrSum;
      }

      stereoOutput[i * 2] = left;
      stereoOutput[i * 2 + 1] = right;
    }

    return count;
  }

  /// <summary>
  /// Resets all filter and PLL state.
  /// </summary>
  public void Reset()
  {
    _pilotBpf.Reset();
    _lrSumFilter.Reset();
    _lrDiffFilter.Reset();
    _pllPhase = 0;
    _pllFrequency = _pllCenterFrequency;
    _pilotStrength = 0;
    _pilotInPhase = 0;
    _lockInPhase = 0;
    _lockStrength = 0;
    _pilotLocked = false;
  }
}

/// <summary>
/// Bandpass FIR filter (combines low-pass and high-pass).
/// Passes frequencies between lowCutoff and highCutoff.
/// </summary>
public class BandPassFilter
{
  private readonly float[] _coefficients;
  private readonly float[] _buffer;
  private int _bufferIndex;

  /// <summary>
  /// Creates a bandpass FIR filter.
  /// </summary>
  /// <param name="sampleRate">Sample rate in Hz.</param>
  /// <param name="lowCutoff">Lower cutoff frequency in Hz.</param>
  /// <param name="highCutoff">Upper cutoff frequency in Hz.</param>
  /// <param name="taps">Number of filter taps (odd recommended).</param>
  public BandPassFilter(int sampleRate, float lowCutoff, float highCutoff, int taps = 63)
  {
    _coefficients = GenerateCoefficients(sampleRate, lowCutoff, highCutoff, taps);
    _buffer = new float[taps];
    _bufferIndex = 0;
  }

  private static float[] GenerateCoefficients(int sampleRate, float lowCutoff, float highCutoff, int taps)
  {
    var coeffs = new float[taps];
    var fcLow = lowCutoff / sampleRate;
    var fcHigh = highCutoff / sampleRate;
    var center = taps / 2;

    for (var i = 0; i < taps; i++)
    {
      var n = i - center;
      if (n == 0)
      {
        coeffs[i] = 2.0f * (fcHigh - fcLow);
      }
      else
      {
        // sinc(highCutoff) - sinc(lowCutoff) = bandpass
        coeffs[i] = (MathF.Sin(2 * MathF.PI * fcHigh * n) -
                      MathF.Sin(2 * MathF.PI * fcLow * n)) / (MathF.PI * n);
      }

      // Blackman-Harris window (better sidelobe rejection than Hamming for narrow BPF)
      var w = 2.0f * MathF.PI * i / (taps - 1);
      coeffs[i] *= 0.35875f - 0.48829f * MathF.Cos(w)
                   + 0.14128f * MathF.Cos(2 * w)
                   - 0.01168f * MathF.Cos(3 * w);
    }

    // Normalize to unity gain at center frequency
    var centerFreq = (lowCutoff + highCutoff) / 2.0f;
    var sumReal = 0f;
    var sumImag = 0f;
    for (var i = 0; i < taps; i++)
    {
      var phase = 2.0f * MathF.PI * centerFreq / sampleRate * i;
      sumReal += coeffs[i] * MathF.Cos(phase);
      sumImag += coeffs[i] * MathF.Sin(phase);
    }
    var magnitude = MathF.Sqrt(sumReal * sumReal + sumImag * sumImag);
    if (magnitude > 0.001f)
    {
      for (var i = 0; i < taps; i++)
      {
        coeffs[i] /= magnitude;
      }
    }

    return coeffs;
  }

  /// <summary>
  /// Processes a single sample through the filter.
  /// </summary>
  public float Process(float input)
  {
    _buffer[_bufferIndex] = input;

    var output = 0f;
    var index = _bufferIndex;

    for (var i = 0; i < _coefficients.Length; i++)
    {
      output += _buffer[index] * _coefficients[i];
      index--;
      if (index < 0)
      {
        index = _buffer.Length - 1;
      }
    }

    _bufferIndex++;
    if (_bufferIndex >= _buffer.Length)
    {
      _bufferIndex = 0;
    }

    return output;
  }

  /// <summary>
  /// Resets the filter state.
  /// </summary>
  public void Reset()
  {
    Array.Clear(_buffer);
    _bufferIndex = 0;
  }
}
