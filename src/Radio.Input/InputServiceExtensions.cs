using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Radio.Core.Configuration;
using Radio.Core.Interfaces;
using Radio.Core.Interfaces.Audio;
using Radio.Core.Interfaces.Input;

namespace Radio.Input;

/// <summary>
/// Registers the rotary encoder services (ARCH-3b: moved from Radio.Infrastructure's
/// <c>AudioServiceExtensions</c> with the code it registers; the only change from <c>main</c> is the
/// <see cref="IRadioBandSwitch"/> <c>Func&lt;&gt;</c> each selector now receives).
/// </summary>
/// <remarks>
/// Called by Infrastructure's <c>AddSoundFlowAudio</c>, at the same point in its sequence as before the
/// move, so every host that builds the audio graph gets the same registrations in the same order.
/// What this method resolves but does not register: through <c>Func&lt;&gt;</c>s, at first use,
/// <see cref="IAudioManager"/> (selectors and router), <see cref="IRadioBandMemory"/> and
/// <see cref="IRadioBandSwitch"/> (selectors), all three registered by Infrastructure; and when the
/// services are built, optionally (<c>GetService</c>), <c>IConfigurationManager</c> for the designed
/// configuration, <see cref="TimeProvider"/>, and the router's <see cref="ISleepService"/> and
/// <see cref="IPanelPowerService"/> (Radio.API).
/// </remarks>
public static class InputServiceExtensions
{
  /// <summary>
  /// Adds rotary encoder hardware input services (HID reader + action router).
  /// </summary>
  public static IServiceCollection AddRotaryEncoders(
    this IServiceCollection services,
    IConfiguration configuration)
  {
    // Bind encoder options
    services.Configure<RotaryEncoderOptions>(
      configuration.GetSection(RotaryEncoderOptions.SectionName));

    // ENC-8. The designed configuration, with the owner's direction overrides layered on. Singleton
    // because it caches the overrides it read from the store; IConfigurationManager is optional
    // because tests and trimmed hosts run without a store, and the designed directions are the safe
    // fallback.
    services.AddSingleton<RotaryEncoderDesignedConfig>(sp => new RotaryEncoderDesignedConfig(
      sp.GetRequiredService<ILogger<RotaryEncoderDesignedConfig>>(),
      sp.GetService<Radio.Configuration.Abstractions.IConfigurationManager>()));

    // Register HID encoder service. Built by an explicit factory rather than by the container's
    // constructor selection, because TimeProvider is deliberately unregistered in production and
    // the constructor default (TimeProvider.System) is what should apply there.
    services.AddSingleton<HidRotaryEncoderService>(sp => new HidRotaryEncoderService(
      sp.GetRequiredService<ILogger<HidRotaryEncoderService>>(),
      sp.GetRequiredService<IOptionsMonitor<RotaryEncoderOptions>>(),
      sp.GetRequiredService<RotaryEncoderDesignedConfig>(),
      sp.GetService<TimeProvider>()));
    services.AddSingleton<IRotaryEncoderService>(sp => sp.GetRequiredService<HidRotaryEncoderService>());

    // Second facet of the SAME instance, not a second service: provisioning needs the live HidStream
    // that only the reader owns. Registered separately so the input interface is not widened with
    // owner-initiated concerns.
    services.AddSingleton<IRotaryEncoderProvisioning>(sp => sp.GetRequiredService<HidRotaryEncoderService>());

    // ENC-9 deleted VisualizationModeService and its whole broadcast chain, and there is deliberately
    // nothing registered here in its place. ENC-7 took index 2 for PRESETS, which removed the
    // service's ONLY writer: ModeChanged could no longer fire, so the VisualizationModeChanged
    // SignalR broadcast could never be sent, and the browser subscription behind it was inert. Three
    // layers asserting a mechanism that did not run.
    //
    // ⚠ The CAPABILITY is unaffected, which is the part worth carrying forward: Home's six-segment
    // picker mutates VisualizerPanel's own private enum and its saved preference, and never went
    // through this service. Visualiser mode is now single-surface and local-only BY DECISION - a
    // mode change on the kiosk does not reach a phone browsing the same console. If a second surface
    // is ever wanted, docs/known-issues-and-future-work.md §17 records exactly what was removed and why.

    // HUD feedback channel. Singleton because the coalescer is per-encoder state that must outlive
    // any single event, and because AudioStateUpdateService subscribes to it once for the process.
    services.AddSingleton<EncoderFeedbackService>();
    services.AddSingleton<IEncoderFeedbackSink>(sp => sp.GetRequiredService<EncoderFeedbackService>());

    // ENC-5. Singleton: one physical knob, one preview state, and the router that drives it is a
    // singleton.
    //
    // Built by a factory rather than by constructor injection so the Func<> arguments defer their
    // resolution, exactly as the router defers IAudioManager. That is what keeps
    // RotaryEncoderRegistrationTests' deliberately minimal provider - AddLogging plus
    // AddRotaryEncoders and nothing else - able to resolve the router without building the audio
    // graph or the configuration store IRadioBandMemory reads through.
    services.AddSingleton<SourceSelectorService>(sp => new SourceSelectorService(
      sp.GetRequiredService<ILogger<SourceSelectorService>>(),
      () => sp.GetRequiredService<IAudioManager>(),
      () => sp.GetRequiredService<IRadioBandMemory>(),
      () => sp.GetRequiredService<IRadioBandSwitch>(),
      sp.GetRequiredService<IEncoderFeedbackSink>(),
      // GetService, not GetRequiredService: nothing registers TimeProvider in production and the
      // constructor default is TimeProvider.System, as with the router below.
      sp.GetService<TimeProvider>(),
      () => sp.GetService<IOptionsMonitor<SpotifyOptions>>()?.CurrentValue));

    // ENC-7. Singleton for the same reason SourceSelectorService is, and built by a factory for the
    // same reason.
    //
    // IRadioPresetService is registered SCOPED (FingerprintingServiceExtensions), and this service
    // is a singleton driven by the HID read loop, which has no request scope. A singleton may not
    // capture a scoped service - the container either refuses the injection or satisfies it once
    // out of a scope that then outlives its use - so this takes IServiceScopeFactory, which the
    // container registers itself and so needs no deferral, and opens a scope per operation.
    //
    // That buys lifetime legality and nothing else. FingerprintDbContext, which the preset
    // repository reads through, is registered SINGLETON and hands every caller the same
    // SqliteConnection, so a repository built in a fresh scope still works over the same connection
    // as every HTTP request. No isolation is claimed here; see docs/known-issues-and-future-work.md.
    services.AddSingleton<PresetSelectorService>(sp => new PresetSelectorService(
      sp.GetRequiredService<ILogger<PresetSelectorService>>(),
      sp.GetRequiredService<IServiceScopeFactory>(),
      () => sp.GetRequiredService<IAudioManager>(),
      () => sp.GetRequiredService<IRadioBandMemory>(),
      () => sp.GetRequiredService<IRadioBandSwitch>(),
      sp.GetRequiredService<IEncoderFeedbackSink>(),
      sp.GetService<TimeProvider>()));

    // Register action router (Func<> defers IAudioManager resolution)
    // ISleepService is registered in Radio.API — optional here via GetService
    services.AddSingleton<RotaryEncoderActionRouter>(sp => new RotaryEncoderActionRouter(
      sp.GetRequiredService<ILogger<RotaryEncoderActionRouter>>(),
      sp.GetRequiredService<IRotaryEncoderService>(),
      () => sp.GetRequiredService<IAudioManager>(),
      sp.GetRequiredService<IOptionsMonitor<RotaryEncoderOptions>>(),
      sleepService: sp.GetService<ISleepService>(),
      hud: sp.GetRequiredService<IEncoderFeedbackSink>(),
      sourceSelector: sp.GetRequiredService<SourceSelectorService>(),
      presetSelector: sp.GetRequiredService<PresetSelectorService>(),
      // GetService, not GetRequiredService: nothing registers TimeProvider in production, and the
      // constructor default is TimeProvider.System. Tests inject a fake clock directly instead.
      timeProvider: sp.GetService<TimeProvider>(),
      // ENC-22. Registered in Radio.API, and only on Linux; null elsewhere, which leaves the router's
      // gating exactly as it was before the panel could go dark.
      panelPower: sp.GetService<IPanelPowerService>()));

    return services;
  }
}
