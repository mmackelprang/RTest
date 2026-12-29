using Microsoft.AspNetCore.Mvc;
using Radio.API.Extensions;
using Radio.API.Mappers;
using Radio.API.Models;
using Radio.Core.Exceptions;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Models.Audio;
using Radio.Infrastructure.Audio.Services;
using Radio.Infrastructure.Audio.Sources.Primary;

namespace Radio.API.Controllers;

/// <summary>
/// API controller for radio device controls.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Produces("application/json")]
public class RadioController : ControllerBase
{
  private readonly ILogger<RadioController> _logger;
  private readonly IAudioEngine _audioEngine;
  private readonly IRadioPresetService _presetService;
  private readonly IRadioFactory _radioFactory;
  private readonly IRadioBandMemory _bandMemory;
  private readonly IScanStationMap? _stations;

  /// <summary>
  /// Initializes a new instance of the RadioController.
  /// </summary>
  public RadioController(
    ILogger<RadioController> logger,
    IAudioEngine audioEngine,
    IRadioPresetService presetService,
    IRadioFactory radioFactory,
    IRadioBandMemory bandMemory,
    IScanStationMap? stations = null)
  {
    _logger = logger;
    _audioEngine = audioEngine;
    _presetService = presetService;
    _radioFactory = radioFactory;
    _bandMemory = bandMemory;
    _stations = stations;
  }

  /// <summary>
  /// Gets the current state of the radio device.
  /// </summary>
  /// <returns>The current radio state.</returns>
  /// <response code="200">Returns the radio state.</response>
  /// <response code="400">If the radio is not the active source.</response>
  [HttpGet("state")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public ActionResult<RadioStateDto> GetRadioState()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error getting radio state");
      return StatusCode(500, new { error = "Failed to get radio state" });
    }
  }

  /// <summary>
  /// Sets the radio frequency to a specific value. With <c>band</c>, tunes inside that band in one
  /// retune (AUD-91); without it, the band is inferred from the frequency.
  /// </summary>
  /// <param name="request">The frequency to set, and optionally the band to tune it in.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not active, the band is not a band code, or the frequency is invalid (or outside the band).</response>
  /// <response code="409">If the frequency is in AM or SW and the SDR device has no HF direct sampling (AUD-99).</response>
  /// <response code="503">If the tuner refused the tune, the band change or the HF switch the band needs (AUD-99).</response>
  [HttpPost("frequency")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
  public async Task<ActionResult<RadioStateDto>> SetFrequency([FromBody] SetFrequencyRequest request)
  {
    try
    {
      // Exact band codes only, parsed as the band map parses them (case-insensitive, trimmed).
      // Enum.TryParse would also accept numeric strings ("3") and flags syntax ("FM,WB").
      // The codes are the RadioBand names, so the code maps straight onto the enum.
      RadioBand band = default;
      if (request.Band != null)
      {
        if (!RTLSDRCore.Sweep.BandSweepPlans.TryParseBandCode(request.Band, out RTLSDRCore.Enums.BandType bandType))
        {
          return BadRequest(new { error = $"Invalid band: {request.Band}. Valid values are: {string.Join(", ", RTLSDRCore.Sweep.BandSweepPlans.BandCodes)}" });
        }
        band = Enum.Parse<RadioBand>(RTLSDRCore.Sweep.BandSweepPlans.BandCode(bandType));
      }

      // Note: Frequency validation is delegated to IRadioControl.SetFrequencyAsync / TuneInBandAsync,
      // which throw ArgumentOutOfRangeException for invalid values
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      if (request.Band == null)
      {
        await radioSource.SetFrequencyAsync(new Frequency(request.Frequency));
      }
      else
      {
        await radioSource.TuneInBandAsync(band, new Frequency(request.Frequency));
      }
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (TunerRefusedException ex)
    {
      return TunerRefused(ex);
    }
    catch (ArgumentOutOfRangeException ex)
    {
      _logger.LogWarning(ex, "Invalid frequency: {Frequency}", request.Frequency);
      return BadRequest(new { error = ex.Message });
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error setting frequency");
      return StatusCode(500, new { error = "Failed to set frequency" });
    }
  }

  /// <summary>
  /// Steps the radio frequency up by one step.
  /// </summary>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not the active source.</response>
  [HttpPost("frequency/up")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<RadioStateDto>> StepFrequencyUp()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.StepFrequencyUpAsync();
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error stepping frequency up");
      return StatusCode(500, new { error = "Failed to step frequency up" });
    }
  }

  /// <summary>
  /// Steps the radio frequency down by one step.
  /// </summary>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not the active source.</response>
  [HttpPost("frequency/down")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<RadioStateDto>> StepFrequencyDown()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.StepFrequencyDownAsync();
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error stepping frequency down");
      return StatusCode(500, new { error = "Failed to step frequency down" });
    }
  }

  /// <summary>
  /// Sets the radio band (AM, FM, etc.) and tunes the band's remembered frequency, or the band's
  /// default when nothing is remembered (AUD-105). The frequency on the band being left is
  /// remembered first, so a return trip comes back to it.
  /// </summary>
  /// <param name="request">The band to set.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not active or the band is invalid.</response>
  /// <response code="409">If the band is AM or SW and the SDR device has no HF direct sampling (AUD-99).</response>
  /// <response code="503">If the tuner refused the band change at the band's frequency, or the HF switch the band needs (AUD-99).</response>
  [HttpPost("band")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
  public async Task<ActionResult<RadioStateDto>> SetBand([FromBody] SetBandRequest request)
  {
    try
    {
      // Validate input first
      if (!Enum.TryParse<RadioBand>(request.Band, true, out var band))
      {
        return BadRequest(new { error = $"Invalid band: {request.Band}. Valid values are: {string.Join(", ", Enum.GetNames<RadioBand>())}" });
      }

      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      // AUD-105: the band's remembered frequency (or its default), the same band change the
      // encoder's SOURCE selector makes, not wherever the receiver clamped the old frequency to.
      await RadioBandSwitch.SwitchAsync(radioSource, _bandMemory, band, _logger);
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (TunerRefusedException ex)
    {
      return TunerRefused(ex);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error setting band");
      return StatusCode(500, new { error = "Failed to set band" });
    }
  }

  /// <summary>
  /// Sets the frequency step size.
  /// </summary>
  /// <param name="request">The step size to set.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">
  /// If the radio is not active, the step is zero or less, or the step is not one of the current
  /// band's allowed steps (AUD-102). The last case's body carries the band's allowed steps:
  /// <c>{ "error": "...", "band": "FM Broadcast", "bandCode": "FM", "allowedStepsHz": [50000, 100000, 200000] }</c>
  /// (<c>bandCode</c> is the code <c>RadioStateDto.Band</c> uses).
  /// </response>
  [HttpPost("step")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<RadioStateDto>> SetFrequencyStep([FromBody] SetFrequencyStepRequest request)
  {
    try
    {
      // Step validation is delegated to IRadioControl.SetFrequencyStepAsync, which throws
      // ArgumentOutOfRangeException for a step of zero or less and its subclass
      // FrequencyStepNotAllowedException for a step the band does not allow.
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.SetFrequencyStepAsync(new Frequency(request.Step));
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (FrequencyStepNotAllowedException ex)
    {
      // A client error with a complete answer in the body, so Information (the file sink), not a
      // Warning in the journal.
      _logger.LogInformation("Refused frequency step {Step} Hz on the {Band} band", ex.StepHz, ex.BandName);
      return BadRequest(new
      {
        error = $"A {ex.StepHz} Hz step is not allowed on the {ex.BandName} band.",
        band = ex.BandName,
        bandCode = GetActiveRadioSource()?.CurrentBand.ToString(),
        allowedStepsHz = ex.AllowedStepsHz,
      });
    }
    catch (ArgumentOutOfRangeException ex)
    {
      _logger.LogWarning(ex, "Invalid frequency step: {Step}", request.Step);
      return BadRequest(new { error = ex.Message });
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error setting frequency step");
      return StatusCode(500, new { error = "Failed to set frequency step" });
    }
  }

  /// <summary>
  /// Starts scanning for stations in the specified direction.
  /// </summary>
  /// <param name="request">The scan direction.</param>
  /// <returns>The updated radio state with scanning active.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not active or the direction is invalid.</response>
  [HttpPost("scan/start")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<RadioStateDto>> StartScan([FromBody] StartScanRequest request)
  {
    try
    {
      // Validate input first
      if (!Enum.TryParse<ScanDirection>(request.Direction, true, out var direction))
      {
        return BadRequest(new { error = $"Invalid scan direction: {request.Direction}. Valid values are: {string.Join(", ", Enum.GetNames<ScanDirection>())}" });
      }

      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.StartScanAsync(direction);
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error starting scan");
      return StatusCode(500, new { error = "Failed to start scan" });
    }
  }

  /// <summary>
  /// Stops the current scanning operation.
  /// </summary>
  /// <returns>The updated radio state with scanning stopped.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not the active source.</response>
  [HttpPost("scan/stop")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<RadioStateDto>> StopScan()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.StopScanAsync();
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error stopping scan");
      return StatusCode(500, new { error = "Failed to stop scan" });
    }
  }

  /// <summary>
  /// Sets the equalizer mode for the radio device.
  /// </summary>
  /// <param name="request">The equalizer mode to set.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not active or the mode is invalid.</response>
  [HttpPost("eq")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<RadioStateDto>> SetEqualizerMode([FromBody] SetEqualizerModeRequest request)
  {
    try
    {
      // Validate input first
      if (!Enum.TryParse<RadioEqualizerMode>(request.Mode, true, out var mode))
      {
        return BadRequest(new { error = $"Invalid equalizer mode: {request.Mode}. Valid values are: {string.Join(", ", Enum.GetNames<RadioEqualizerMode>())}" });
      }

      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.SetEqualizerModeAsync(mode);
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error setting equalizer mode");
      return StatusCode(500, new { error = "Failed to set equalizer mode" });
    }
  }

  /// <summary>
  /// Sets the device-specific volume level.
  /// </summary>
  /// <param name="request">The volume level (0-100).</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not active or the volume is invalid.</response>
  [HttpPost("volume")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<RadioStateDto>> SetDeviceVolume([FromBody] SetDeviceVolumeRequest request)
  {
    try
    {
      // Validate input first
      if (request.Volume < 0 || request.Volume > 100)
      {
        return BadRequest(new { error = "Volume must be between 0 and 100" });
      }

      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      // Note: DeviceVolume is a synchronous property per IRadioControl interface design
      radioSource.DeviceVolume = request.Volume;
      
      // Return result on the same async context
      return await Task.FromResult(Ok(radioSource.MapToRadioStateDto()));
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error setting device volume");
      return StatusCode(500, new { error = "Failed to set device volume" });
    }
  }

  /// <summary>
  /// Sets the manual gain value for the radio receiver.
  /// </summary>
  /// <param name="request">The gain value in dB.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not active or automatic gain is enabled.</response>
  [HttpPost("gain")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public ActionResult<RadioStateDto> SetGain([FromBody] SetGainRequest request)
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      if (radioSource.AutoGainEnabled)
      {
        return BadRequest(new { error = "Cannot set manual gain while automatic gain control is enabled" });
      }

      radioSource.Gain = request.Gain;
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error setting gain");
      return StatusCode(500, new { error = "Failed to set gain" });
    }
  }

  /// <summary>
  /// Toggles automatic gain control on or off.
  /// </summary>
  /// <param name="request">Whether to enable automatic gain control.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not active.</response>
  [HttpPost("gain/auto")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public ActionResult<RadioStateDto> SetAutoGain([FromBody] SetAutoGainRequest request)
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      radioSource.AutoGainEnabled = request.Enabled;
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error setting automatic gain control");
      return StatusCode(500, new { error = "Failed to set automatic gain control" });
    }
  }

  /// <summary>
  /// Gets the power state of the radio receiver.
  /// </summary>
  /// <returns>The power state (true if powered on, false if off).</returns>
  /// <response code="200">Returns the power state.</response>
  /// <response code="400">If the radio is not active.</response>
  [HttpGet("power")]
  [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<bool>> GetPowerState()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      var powerState = await radioSource.GetPowerStateAsync();
      return Ok(powerState);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error getting power state");
      return StatusCode(500, new { error = "Failed to get power state" });
    }
  }

  /// <summary>
  /// Toggles the power state of the radio receiver.
  /// </summary>
  /// <returns>The updated power state.</returns>
  /// <response code="200">Returns the new power state.</response>
  /// <response code="400">If the radio is not active.</response>
  [HttpPost("power/toggle")]
  [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<bool>> TogglePowerState()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.TogglePowerStateAsync();
      var newPowerState = await radioSource.GetPowerStateAsync();
      return Ok(newPowerState);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error toggling power state");
      return StatusCode(500, new { error = "Failed to toggle power state" });
    }
  }

  /// <summary>
  /// Starts the radio receiver.
  /// </summary>
  /// <returns>Success status.</returns>
  /// <response code="200">If the radio started successfully.</response>
  /// <response code="400">If the radio is not active or failed to start.</response>
  [HttpPost("startup")]
  [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult<bool>> Startup()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      var result = await radioSource.StartupAsync();
      return Ok(result);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error starting radio receiver");
      return StatusCode(500, new { error = "Failed to start radio receiver" });
    }
  }

  /// <summary>
  /// Shuts down the radio receiver.
  /// </summary>
  /// <returns>No content on success.</returns>
  /// <response code="204">If the radio shut down successfully.</response>
  /// <response code="400">If the radio is not active.</response>
  [HttpPost("shutdown")]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public async Task<ActionResult> Shutdown()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      await radioSource.ShutdownAsync();
      return NoContent();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error shutting down radio receiver");
      return StatusCode(500, new { error = "Failed to shut down radio receiver" });
    }
  }

  /// <summary>
  /// Gets the active radio source from the audio engine.
  /// </summary>
  /// <returns>The active radio source, or null if no radio is active.</returns>
  private IRadioControl? GetActiveRadioSource()
  {
    return _audioEngine.GetActiveRadioSource();
  }

  // ===== RADIO PRESET ENDPOINTS =====

  /// <summary>
  /// Gets all saved radio presets.
  /// </summary>
  /// <returns>List of all radio presets.</returns>
  /// <response code="200">Returns the list of presets.</response>
  [HttpGet("presets")]
  [ProducesResponseType(typeof(IEnumerable<RadioPresetDto>), StatusCodes.Status200OK)]
  public async Task<ActionResult<IEnumerable<RadioPresetDto>>> GetPresets()
  {
    try
    {
      var presets = await _presetService.GetAllPresetsAsync();

      // PR 3 of the Radio Controller Polish arc — promote the implicit
      // "OrderBy(CreatedAt)" ordinal that the UI used to compute client-side
      // into a real SlotNumber field. Slot numbering is per-band so each band
      // independently starts at 1 (FM 1, FM 2, ..., AM 1, AM 2, ...).
      var dtos = presets
        .GroupBy(p => p.Band)
        .SelectMany(g => g
          .OrderBy(p => p.CreatedAt)
          .Select((p, idx) => RadioPresetDto.FromModel(p, idx + 1)));

      return Ok(dtos);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error getting radio presets");
      return StatusCode(500, new { error = "Failed to get radio presets" });
    }
  }

  /// <summary>
  /// Adds a new radio preset.
  /// </summary>
  /// <param name="request">The preset to create.</param>
  /// <returns>The created preset.</returns>
  /// <response code="201">Returns the created preset.</response>
  /// <response code="400">If the preset already exists or validation fails.</response>
  /// <response code="409">If a preset with the same band/frequency already exists.</response>
  /// <response code="507">If the maximum number of presets has been reached.</response>
  [HttpPost("presets")]
  [ProducesResponseType(typeof(RadioPresetDto), StatusCodes.Status201Created)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(StatusCodes.Status409Conflict)]
  [ProducesResponseType(StatusCodes.Status507InsufficientStorage)]
  public async Task<ActionResult<RadioPresetDto>> CreatePreset([FromBody] CreateRadioPresetRequest request)
  {
    try
    {
      // Validate band enum
      if (!Enum.TryParse<RadioBand>(request.Band, true, out var band))
      {
        return BadRequest(new { error = $"Invalid band: {request.Band}. Valid values are: {string.Join(", ", Enum.GetNames<RadioBand>())}" });
      }

      // Validate frequency range (basic validation, specific ranges are enforced by radio controls)
      if (request.Frequency <= 0)
      {
        return BadRequest(new { error = "Frequency must be greater than 0" });
      }

      var preset = await _presetService.AddPresetAsync(request.Name, band, request.Frequency);

      // Compute this preset's slot number against the band's current set so
      // the API response carries the same SlotNumber that GetPresets() will
      // surface on subsequent reads (PR 3 of the Radio Controller Polish arc).
      var bandPresets = await _presetService.GetAllPresetsAsync();
      var slot = bandPresets
        .Where(p => p.Band == band)
        .OrderBy(p => p.CreatedAt)
        .Select((p, idx) => (Id: p.Id, Slot: idx + 1))
        .FirstOrDefault(t => t.Id == preset.Id).Slot;

      var dto = RadioPresetDto.FromModel(preset, slot);

      return CreatedAtAction(nameof(GetPresets), new { id = preset.Id }, dto);
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("already exists"))
    {
      _logger.LogWarning(ex, "Preset collision for {Band} - {Frequency}", request.Band, request.Frequency);
      return Conflict(new { error = ex.Message });
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains("Maximum"))
    {
      _logger.LogWarning(ex, "Maximum preset limit reached");
      return StatusCode(507, new { error = ex.Message });
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error creating radio preset");
      return StatusCode(500, new { error = "Failed to create radio preset" });
    }
  }

  /// <summary>
  /// Deletes a radio preset by ID.
  /// </summary>
  /// <param name="id">The preset ID to delete.</param>
  /// <returns>No content if successful.</returns>
  /// <response code="204">If the preset was deleted successfully.</response>
  /// <response code="404">If the preset was not found.</response>
  [HttpDelete("presets/{id}")]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(StatusCodes.Status404NotFound)]
  public async Task<ActionResult> DeletePreset(string id)
  {
    try
    {
      var deleted = await _presetService.DeletePresetAsync(id);
      if (!deleted)
      {
        return NotFound(new { error = $"Preset with ID '{id}' not found" });
      }

      return NoContent();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error deleting radio preset {Id}", id);
      return StatusCode(500, new { error = "Failed to delete radio preset" });
    }
  }

  /// <summary>
  /// Renames an existing radio preset. Band and frequency are immutable on a
  /// saved preset; only the display name is updated.
  /// </summary>
  /// <param name="id">The preset ID to rename.</param>
  /// <param name="request">The new name payload.</param>
  /// <returns>The renamed preset DTO, or 404 if the ID does not exist.</returns>
  /// <response code="200">Returns the updated preset.</response>
  /// <response code="400">If the new name is empty or whitespace.</response>
  /// <response code="404">If the preset was not found.</response>
  [HttpPut("presets/{id}")]
  [ProducesResponseType(typeof(RadioPresetDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(StatusCodes.Status404NotFound)]
  public async Task<ActionResult<RadioPresetDto>> RenamePreset(string id, [FromBody] RenameRadioPresetRequest request)
  {
    if (request == null || string.IsNullOrWhiteSpace(request.Name))
    {
      return BadRequest(new { error = "Preset name must not be empty or whitespace." });
    }

    try
    {
      var renamed = await _presetService.RenamePresetAsync(id, request.Name);
      if (renamed == null)
      {
        return NotFound(new { error = $"Preset with ID '{id}' not found" });
      }

      // Compute the slot number against the band's current set so the response
      // carries the same SlotNumber GetPresets() would surface. Mirrors the
      // logic in CreatePreset above.
      var bandPresets = await _presetService.GetAllPresetsAsync();
      var slot = bandPresets
        .Where(p => p.Band == renamed.Band)
        .OrderBy(p => p.CreatedAt)
        .Select((p, idx) => new { p.Id, Slot = idx + 1 })
        .FirstOrDefault(t => t.Id == renamed.Id)?.Slot ?? 0;

      return Ok(RadioPresetDto.FromModel(renamed, slot));
    }
    catch (ArgumentException ex)
    {
      _logger.LogWarning(ex, "Invalid rename payload for preset {Id}", id);
      return BadRequest(new { error = ex.Message });
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error renaming radio preset {Id}", id);
      return StatusCode(500, new { error = "Failed to rename radio preset" });
    }
  }

  /// <summary>
  /// Loads a radio preset — sets the band and tunes to the saved frequency.
  /// </summary>
  /// <param name="id">The preset ID to load.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state after tuning.</response>
  /// <response code="400">If the radio is not the active source.</response>
  /// <response code="404">If the preset was not found.</response>
  /// <response code="409">If the preset is in AM or SW and the SDR device has no HF direct sampling (AUD-99).</response>
  /// <response code="503">If the tuner refused the preset's band or frequency (AUD-99).</response>
  [HttpPost("presets/{id}/load")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(StatusCodes.Status404NotFound)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
  public async Task<ActionResult<RadioStateDto>> LoadPreset(string id)
  {
    try
    {
      var preset = await _presetService.GetPresetByIdAsync(id);
      if (preset == null)
      {
        return NotFound(new { error = $"Preset with ID '{id}' not found" });
      }

      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      _logger.LogInformation("Loading preset '{Name}': {Band} {Frequency} Hz", preset.Name, preset.Band, preset.Frequency);

      // Stop any active scan before tuning to the preset frequency
      if (radioSource.IsScanning)
      {
        await radioSource.StopScanAsync();
      }

      // AUD-108: one tune in the preset's band. Setting the band and then the frequency inferred the
      // band from the frequency, so a VHF preset inside FM, AIR or WB recalled onto that band.
      await RadioBandSwitch.TuneAsync(radioSource, preset.Band, new Frequency((long)preset.Frequency), _logger);

      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (TunerRefusedException ex)
    {
      return TunerRefused(ex);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error loading radio preset {Id}", id);
      return StatusCode(500, new { error = "Failed to load radio preset" });
    }
  }

  /// <summary>
  /// Jumps once to the nearest found station up or down the band, going round at the ends, and stays there.
  /// Unlike a scan it does not move on, and it uses the band's map however old it is.
  /// </summary>
  /// <param name="direction"><c>up</c> or <c>down</c>.</param>
  /// <returns>The updated radio state.</returns>
  /// <response code="200">Returns the updated radio state.</response>
  /// <response code="400">If the radio is not the active source, or the direction is neither.</response>
  /// <response code="409">If no other station has been found on this band yet.</response>
  [HttpPost("station/{direction}")]
  [ProducesResponseType(typeof(RadioStateDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(StatusCodes.Status409Conflict)]
  public async Task<ActionResult<RadioStateDto>> JumpStation(string direction)
  {
    if (direction is not ("up" or "down"))
    {
      return BadRequest(new { error = "The direction is up or down" });
    }

    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "Radio is not the active source" });
      }

      // Before the frequency is read: a scan would go on changing it.
      if (radioSource.IsScanning)
      {
        await radioSource.StopScanAsync();
      }

      long current = radioSource.CurrentFrequency.Hertz;
      string? whyNot = null;
      var found = _stations?.GetFoundStations(radioSource.CurrentBand.ToString(), current, out whyNot);
      if (found == null
        || RTLSDRCore.StationListScan.Next(found.StationsHz, current, direction == "up", found.MinGapHz) is not { } next)
      {
        _logger.LogDebug("No station to jump to from {Hz} Hz: {Reason}", current, whyNot);
        return Conflict(new { error = "No stations found on this band yet" });
      }

      await RadioBandSwitch.TuneAsync(radioSource, radioSource.CurrentBand, new Frequency(next), _logger);
      return Ok(radioSource.MapToRadioStateDto());
    }
    catch (TunerRefusedException ex)
    {
      return TunerRefused(ex);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error jumping to the next station");
      return StatusCode(500, new { error = "Failed to jump to the next station" });
    }
  }

  #region Device Factory Endpoints

  /// <summary>
  /// Gets the list of available radio device types.
  /// </summary>
  /// <returns>List of available device types with their capabilities.</returns>
  /// <response code="200">Returns the list of available radio device types.</response>
  [HttpGet("devices")]
  [ProducesResponseType(typeof(RadioDeviceListDto), StatusCodes.Status200OK)]
  public ActionResult<RadioDeviceListDto> GetAvailableDevices()
  {
    try
    {
      var availableDevices = _radioFactory.GetAvailableDeviceTypes().ToList();
      var deviceList = availableDevices.Select(deviceType => new RadioDeviceInfoDto
      {
        DeviceType = deviceType,
        IsAvailable = true,
        Capabilities = GetDeviceCapabilities(deviceType)
      }).ToList();

      _logger.LogInformation("Retrieved {Count} available radio devices", deviceList.Count);

      // AUD-99: the dongles themselves — product, real tuner, HF direct sampling.
      var hardware = (_radioFactory.GetSdrHardware() ?? Array.Empty<SdrHardwareInfo>())
        .Select(h => new SdrHardwareDto
        {
          Index = h.Index,
          Name = h.Name,
          Manufacturer = h.Manufacturer,
          Product = h.Product,
          Serial = h.Serial,
          TunerType = h.TunerType,
          HfDirectSampling = h.HfDirectSampling,
          HfEnabled = !string.Equals(h.HfDirectSampling, "Off", StringComparison.OrdinalIgnoreCase),
          HfSetting = h.HfSetting,
          IsHfMode = h.IsHfMode,
          IsInUse = h.IsInUse,
          MinFrequencyHz = h.MinFrequencyHz,
          MaxFrequencyHz = h.MaxFrequencyHz,
        })
        .ToList();

      return Ok(new RadioDeviceListDto
      {
        Devices = deviceList,
        Count = deviceList.Count,
        Hardware = hardware
      });
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error retrieving available radio devices");
      return StatusCode(500, new { error = "Failed to retrieve available radio devices" });
    }
  }

  /// <summary>
  /// Gets the default radio device type from configuration.
  /// </summary>
  /// <returns>The default device type.</returns>
  /// <response code="200">Returns the default device type.</response>
  /// <response code="500">If no devices are available or configuration is invalid.</response>
  [HttpGet("devices/default")]
  [ProducesResponseType(typeof(RadioDeviceInfoDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status500InternalServerError)]
  public ActionResult<RadioDeviceInfoDto> GetDefaultDevice()
  {
    try
    {
      var defaultDeviceType = _radioFactory.GetDefaultDeviceType();
      var isAvailable = _radioFactory.IsDeviceAvailable(defaultDeviceType);

      var deviceInfo = new RadioDeviceInfoDto
      {
        DeviceType = defaultDeviceType,
        IsAvailable = isAvailable,
        Capabilities = GetDeviceCapabilities(defaultDeviceType)
      };

      _logger.LogInformation("Default radio device: {DeviceType}", defaultDeviceType);
      return Ok(deviceInfo);
    }
    catch (InvalidOperationException ex)
    {
      _logger.LogError(ex, "No radio devices are available");
      return StatusCode(500, new { error = ex.Message });
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error retrieving default radio device");
      return StatusCode(500, new { error = "Failed to retrieve default radio device" });
    }
  }

  /// <summary>
  /// Gets the currently active radio device type.
  /// </summary>
  /// <returns>The currently active device type.</returns>
  /// <response code="200">Returns the currently active device type.</response>
  /// <response code="400">If no radio source is active.</response>
  [HttpGet("devices/current")]
  [ProducesResponseType(typeof(RadioDeviceInfoDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  public ActionResult<RadioDeviceInfoDto> GetCurrentDevice()
  {
    try
    {
      var radioSource = GetActiveRadioSource();
      if (radioSource == null)
      {
        return BadRequest(new { error = "No radio source is currently active" });
      }

      // Determine device type from the source
      string deviceType;
      if (radioSource is SDRRadioAudioSource)
      {
        deviceType = "RTLSDRCore";
      }
      else
      {
        deviceType = "Unknown";
      }

      var deviceInfo = new RadioDeviceInfoDto
      {
        DeviceType = deviceType,
        IsAvailable = true,
        IsActive = true,
        Capabilities = GetDeviceCapabilities(deviceType)
      };

      _logger.LogInformation("Currently active radio device: {DeviceType}", deviceType);
      return Ok(deviceInfo);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error retrieving current radio device");
      return StatusCode(500, new { error = "Failed to retrieve current radio device" });
    }
  }

  /// <summary>
  /// Selects and activates a specific radio device type.
  /// This will stop the current radio source (if any) and create a new one.
  /// </summary>
  /// <param name="request">Device selection request.</param>
  /// <returns>Information about the newly selected device.</returns>
  /// <response code="200">Device successfully selected.</response>
  /// <response code="400">If the device type is invalid or unavailable.</response>
  /// <response code="500">If device selection fails.</response>
  [HttpPost("devices/select")]
  [ProducesResponseType(typeof(RadioDeviceInfoDto), StatusCodes.Status200OK)]
  [ProducesResponseType(StatusCodes.Status400BadRequest)]
  [ProducesResponseType(StatusCodes.Status500InternalServerError)]
  public async Task<ActionResult<RadioDeviceInfoDto>> SelectDevice([FromBody] SelectRadioDeviceRequest request)
  {
    if (string.IsNullOrWhiteSpace(request?.DeviceType))
    {
      return BadRequest(new { error = "Device type is required" });
    }

    try
    {
      // Check if device is available
      if (!_radioFactory.IsDeviceAvailable(request.DeviceType))
      {
        return BadRequest(new { error = $"Device type '{request.DeviceType}' is not available" });
      }

      // TODO: Actual device switching requires AudioEngine/AudioManager support
      // For now, we validate the request and return device info
      // Future work: Integrate with AudioEngine.SwitchSourceAsync or AudioManager.SelectRadioDevice
      _logger.LogInformation("Device selection validated for: {DeviceType} (switching not yet implemented)", request.DeviceType);

      var deviceInfo = new RadioDeviceInfoDto
      {
        DeviceType = request.DeviceType,
        IsAvailable = true,
        IsActive = false, // Not yet active - device switching requires AudioManager integration
        Capabilities = GetDeviceCapabilities(request.DeviceType)
      };

      return Ok(deviceInfo);
    }
    catch (ArgumentException ex)
    {
      _logger.LogWarning(ex, "Invalid device type: {DeviceType}", request.DeviceType);
      return BadRequest(new { error = ex.Message });
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error selecting radio device: {DeviceType}", request.DeviceType);
      return StatusCode(500, new { error = "Failed to select radio device" });
    }
  }

  #endregion

  #region Helper Methods

  /// <summary>
  /// AUD-99: the hardware refused a tune, a band change or the HF switch a band needs. A server
  /// fault, not the caller's mistake, so 503 with a problem body that says so — never the 400 an
  /// out-of-range frequency gets. A <see cref="TunerCapabilityException"/> (an AM or SW request on a
  /// device without HF direct sampling) is a permanent gap rather than a transient fault: 409, with
  /// a problem body saying the device has no HF direct sampling. Logged at Information: the
  /// receiver has already logged the refusal at Warning.
  /// </summary>
  private ObjectResult TunerRefused(TunerRefusedException ex)
  {
    if (ex is TunerCapabilityException)
    {
      _logger.LogInformation("Tune request needs a capability the SDR device lacks: {Reason}", ex.Message);
      return Problem(
        title: "The SDR device has no HF direct sampling",
        detail: ex.Message,
        statusCode: StatusCodes.Status409Conflict);
    }

    _logger.LogInformation("Tune request refused by the tuner: {Reason}", ex.Message);
    return Problem(
      title: "The tuner refused the request",
      detail: ex.Message,
      statusCode: StatusCodes.Status503ServiceUnavailable);
  }

  /// <summary>
  /// Gets the capabilities for a specific radio device type.
  /// </summary>
  private RadioDeviceCapabilitiesDto GetDeviceCapabilities(string deviceType)
  {
    return deviceType switch
    {
      "RTLSDRCore" => new RadioDeviceCapabilitiesDto
      {
        SupportsSoftwareControl = true,
        SupportsFrequencyControl = true,
        SupportsBandSwitching = true,
        SupportsScanning = true,
        SupportsGainControl = true,
        SupportsEqualizer = false, // SDR doesn't have hardware EQ
        SupportsDeviceVolume = true,
        Description = "RTL-SDR Software Defined Radio - Full software control via USB dongle"
      },
      _ => new RadioDeviceCapabilitiesDto
      {
        Description = "Unknown device type"
      }
    };
  }

  #endregion
}
