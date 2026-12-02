using System;
using System.Runtime.InteropServices;

namespace Radio.Infrastructure.Platform.Bluetooth.Native;

/// <summary>
/// P/Invoke bindings for libpipewire-0.3 and the pw_helper C library.
/// All native calls use the PipeWire thread loop for synchronisation.
/// </summary>
internal static class PipeWireNative
{
  private const string PipeWireLib = "pipewire-0.3";
  private const string HelperLib = "pw_helper";

  // --- pw_init / deinit ---

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_init(IntPtr argc, IntPtr argv);

  // --- pw_thread_loop ---

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_thread_loop_new(
    [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr props);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern int pw_thread_loop_start(IntPtr loop);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_thread_loop_stop(IntPtr loop);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_thread_loop_destroy(IntPtr loop);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_thread_loop_lock(IntPtr loop);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_thread_loop_unlock(IntPtr loop);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_thread_loop_get_loop(IntPtr loop);

  // --- pw_stream ---

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_stream_new_simple(
    IntPtr loop,
    [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
    IntPtr props,
    IntPtr events,
    IntPtr userData);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern int pw_stream_connect(
    IntPtr stream, PwDirection direction,
    uint targetId, PwStreamFlags flags,
    IntPtr[] paramPods, uint nParams);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern int pw_stream_disconnect(IntPtr stream);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_stream_destroy(IntPtr stream);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_stream_dequeue_buffer(IntPtr stream);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern int pw_stream_queue_buffer(IntPtr stream, IntPtr buffer);

  // --- pw_properties ---

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_properties_new_string(
    [MarshalAs(UnmanagedType.LPUTF8Str)] string args);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_properties_free(IntPtr props);

  // --- pw_context / pw_core / pw_registry (Plan E: event subscription) ---
  //
  // Registry API: `pw_context_new(loop, props, sz) → pw_context *`;
  // `pw_context_connect(ctx, props, sz) → pw_core *`;
  // `pw_core_get_registry(core, version, sz) → pw_registry *`;
  // `pw_proxy_add_object_listener(registry, &hook, &registry_events, user_data)` — NOT
  // pw_proxy_add_listener, which takes proxy events; see the declaration below.
  // Each pw_thread_loop owns its own context/core/registry chain.
  //
  // CAUTION: `pw_core_get_registry` is declared `static inline` in
  // <pipewire/core.h> (it expands the `spa_interface_call_res` vtable-dispatch
  // macro), so no real symbol of that name exists in libpipewire-0.3.so. .NET
  // P/Invoke against `pipewire-0.3` would throw EntryPointNotFoundException at
  // first call. We instead bind to a thin wrapper exported from libpw_helper
  // (see pw_helper.c::pw_helper_core_get_registry). Do not "fix" this binding
  // back to PipeWireLib — it will break PipeWireRegistryListener.Start() and
  // force the consumer back onto the periodic pw-cli scrape fallback.

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_context_new(IntPtr loop, IntPtr props, UIntPtr userDataSize);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_context_connect(IntPtr context, IntPtr props, UIntPtr userDataSize);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_context_destroy(IntPtr context);

  // Bound to libpw_helper because pw_core_get_registry is static inline in
  // PipeWire's public headers — see header comment block above.
  [DllImport(HelperLib, EntryPoint = "pw_helper_core_get_registry",
    CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_core_get_registry(IntPtr core, uint version, UIntPtr userDataSize);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern int pw_core_disconnect(IntPtr core);

  // ⛔ AUD-10: the registry's global/global_remove events MUST be registered with
  // pw_proxy_add_object_listener — "a listener for the events received from the remote object"
  // (<pipewire/proxy.h>:130-135), which is what the pw_registry_add_listener MACRO
  // dispatches to (<pipewire/core.h>:509). pw_proxy_add_listener takes `struct pw_proxy_events`
  // — { version, destroy, bound, removed, done, error, bound_props } — so handing it
  // PwRegistryEvents put Global in the `destroy` slot and GlobalRemove in `bound`: no registry
  // global was ever delivered, and IsHealthy still reported true. Both symbols are exported by
  // libpipewire-0.3.so.0 on the appliance (nm -D, 2026-09-25), so no helper is needed.
  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_proxy_add_object_listener(IntPtr proxy, IntPtr hook, IntPtr funcs, IntPtr data);

  [DllImport(PipeWireLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern void pw_proxy_destroy(IntPtr proxy);

  public const uint PW_VERSION_REGISTRY = 3;
  public const uint PW_VERSION_REGISTRY_EVENTS = 0;

  // spa_hook is a small struct the caller owns (see <spa/utils/hook.h>).
  // Layout: struct spa_list link (2 pointers) + void *cb + void *removed + uint32_t pad.
  // struct spa_hook is 48 bytes on 64-bit (<spa/utils/hook.h>, PipeWire 1.0.7); 64 leaves headroom.
  // ⚠ PipeWire links the hook into the proxy's listener list and WALKS it on every event emit,
  // so this buffer must stay allocated until the proxy is destroyed (Cleanup frees it after
  // pw_proxy_destroy). An earlier revision said "24 bytes … never reads it after add_listener";
  // both halves were wrong, and harmless only while the listener never received an event.
  public const int SpaHookSize = 64;

  /// <summary>
  /// PipeWire registry global() callback. Fires when a new global object
  /// appears in the registry. Properties are exposed as a spa_dict* and
  /// must be read via <c>pw_helper_spa_dict_lookup</c>.
  /// </summary>
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  public delegate void PwRegistryGlobalDelegate(
    IntPtr userData, uint id, uint permissions,
    [MarshalAs(UnmanagedType.LPStr)] string type, uint version,
    IntPtr props);

  /// <summary>
  /// PipeWire registry global_remove() callback. Fires when a global is removed.
  /// </summary>
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  public delegate void PwRegistryGlobalRemoveDelegate(IntPtr userData, uint id);

  /// <summary>
  /// Matches struct pw_registry_events (PipeWire 0.3.x).
  /// Version 0: { version, global, global_remove }.
  /// Must be pinned for the lifetime of the listener (the pointer is captured
  /// by pw_proxy_add_object_listener and dereferenced from the PipeWire thread loop).
  /// Layout checked against the appliance's &lt;pipewire/core.h&gt; (PipeWire 1.0.7) on 2026-09-25.
  /// </summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct PwRegistryEvents
  {
    public uint Version;
    public IntPtr Global;        // PwRegistryGlobalDelegate function pointer
    public IntPtr GlobalRemove;  // PwRegistryGlobalRemoveDelegate function pointer
  }

  // --- pw_stream state (AUD-11 Task 3) ---

  /// <summary>
  /// <c>enum pw_stream_state</c> from &lt;pipewire/stream.h&gt;. <c>ERROR</c> is negative, so the
  /// marshalled callback parameter is a signed <c>int</c> and not a <c>uint</c>.
  /// </summary>
  /// <remarks>
  /// Values checked against <c>src/pipewire/stream.h</c> at the PipeWire <c>1.0.7</c> tag (the
  /// version on the appliance), lines 182-186: ERROR = -1, UNCONNECTED = 0, CONNECTING = 1,
  /// PAUSED = 2, STREAMING = 3.
  /// </remarks>
  public enum PwStreamState
  {
    Error = -1,
    Unconnected = 0,
    Connecting = 1,
    Paused = 2,
    Streaming = 3,
  }

  /// <summary>
  /// <c>pw_stream_events.state_changed</c>:
  /// <c>void (*)(void *data, enum pw_stream_state old, enum pw_stream_state state, const char *error)</c>.
  /// </summary>
  /// <remarks>
  /// ⚠ AUD-11 C-168. Checked against <c>src/pipewire/stream.h</c> at the PipeWire <c>1.0.7</c> tag,
  /// lines 344-345 (fetched from gitlab.freedesktop.org 2026-09-25) — NOT against the header
  /// installed on the appliance, which was not read. It is the third member of
  /// <c>struct pw_stream_events</c> after <c>version</c> and <c>destroy</c>, matching
  /// <see cref="PwStreamEvents.StateChanged"/>'s position. If the box's header ever disagrees,
  /// this delegate is what must change: a wrong arity does NOT throw — under the x86-64 SysV
  /// convention the callee reads whatever registers hold, so the failure is plausible garbage on
  /// the PipeWire thread.
  /// </remarks>
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  public delegate void PwStreamStateChangedDelegate(
    IntPtr userData, int oldState, int newState, IntPtr error);

  // --- Helper library (pod builder + spa_dict lookup) ---

  [DllImport(HelperLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern int pw_helper_build_s16le_format_pod(
    IntPtr buffer, int bufferSize, int rate, int channels);

  /// <summary>
  /// Returns the value (as a C string pointer) for the given key in a spa_dict,
  /// or IntPtr.Zero if the dict is null or the key is missing. The returned
  /// pointer remains valid only for the duration of the callback that exposed
  /// the spa_dict; callers must copy it before returning.
  /// </summary>
  [DllImport(HelperLib, CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr pw_helper_spa_dict_lookup(
    IntPtr dict, [MarshalAs(UnmanagedType.LPStr)] string key);

  // --- Enums ---

  public enum PwDirection : uint
  {
    Input = 0,
    Output = 1
  }

  [Flags]
  public enum PwStreamFlags : uint
  {
    None = 0,
    Autoconnect = 1 << 0,
    MapBuffers = 1 << 2,
    RtProcess = 1 << 4,
  }

  // --- Structs ---

  /// <summary>
  /// Matches struct pw_stream_events. Only the fields we use are declared;
  /// padding ensures correct offsets for the C ABI.
  /// Version 2 (PipeWire 0.3.x): version, destroy, state_changed, ..., process.
  /// </summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct PwStreamEvents
  {
    public uint Version;
    public IntPtr Destroy;        // void (*destroy)(void *data)
    public IntPtr StateChanged;   // PwStreamStateChangedDelegate — wired since AUD-11
    public IntPtr Control;        // void (*control_info)(void *data, ...)
    public IntPtr IoChanged;      // void (*io_changed)(void *data, ...)
    public IntPtr ParamChanged;   // void (*param_changed)(void *data, ...)
    public IntPtr AddBuffer;      // void (*add_buffer)(void *data, ...)
    public IntPtr RemoveBuffer;   // void (*remove_buffer)(void *data, ...)
    public IntPtr Process;        // void (*process)(void *data)
    public IntPtr Drained;        // void (*drained)(void *data)
    public IntPtr Command;        // void (*command)(void *data, ...)
    public IntPtr TriggerDone;    // void (*trigger_done)(void *data)
  }

  /// <summary>
  /// Matches struct pw_buffer. Contains a pointer to struct spa_buffer.
  /// </summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct PwBuffer
  {
    public IntPtr Buffer;    // struct spa_buffer*
    public IntPtr UserData;
    public ulong Size;
    public ulong Requested;
  }

  /// <summary>
  /// Matches struct spa_buffer (first two fields only).
  /// </summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct SpaBuffer
  {
    public uint NMetas;
    public uint NDatas;
    public IntPtr Metas;  // struct spa_meta*
    public IntPtr Datas;  // struct spa_data*
  }

  /// <summary>
  /// Matches struct spa_chunk.
  /// </summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct SpaChunk
  {
    public uint Offset;
    public uint Size;
    public int Stride;
  }

  /// <summary>
  /// Matches struct spa_data.
  /// </summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct SpaData
  {
    public uint Type;
    public uint Flags;
    public long Fd;        // int64_t in the ABI
    public uint MapOffset;
    public uint MaxSize;
    public IntPtr Data;    // void*
    public IntPtr Chunk;   // struct spa_chunk*
  }

  public const uint PW_STREAM_EVENTS_VERSION = 2;

  // --- POSIX thread scheduling (Plan D, feature-flagged via
  //     BluetoothOptions.UseRealtimeCaptureThread) ---
  //
  // glibc 2.34+ folded libpthread into libc. We can no longer rely on
  // "libpthread.so.0" being present on every distro (notably Pi OS Bookworm
  // has it, but newer Ubuntu/Debian ship libc-only). pthread_self and
  // pthread_setschedparam are now exported from libc, so DllImport against
  // "libc" works on every distro we ship to.

  [StructLayout(LayoutKind.Sequential)]
  public struct SchedParam
  {
    public int sched_priority;
  }

  public const int SCHED_FIFO = 1;

  [DllImport("libc", EntryPoint = "pthread_self")]
  public static extern IntPtr pthread_self();

  [DllImport("libc", EntryPoint = "pthread_setschedparam", SetLastError = true)]
  public static extern int pthread_setschedparam(IntPtr thread, int policy, ref SchedParam param);

  // --- libsamplerate (Secret Rabbit Code) bindings ----------------------------
  //
  // Variable-rate sample-rate converter used by the BT input path to compensate
  // for clock skew between the BT phone clock and the local speaker clock
  // (see archive/research/2026-05-22-bt-clock-skew-measurement.md and
  //  archive/plans/2026-05-22-bt-input-resampler.md — Path D).
  //
  // Native dependency: libsamplerate0 (apt install libsamplerate0). LGPL.
  // Header: <samplerate.h>. Documentation: http://libsndfile.github.io/libsamplerate/
  //
  // Conceptually distinct from PipeWire, but kept in this Linux-only native
  // interop file because both libraries are consumed by the same BT capture path.
  // Compiled on every host since ARCH-2 removed the `#if !WINDOWS_TARGET` gate;
  // the bindings below are called only by SrcVariableResampler, on that path.

  /// <summary>
  /// libsamplerate converter-quality identifiers (from &lt;samplerate.h&gt;).
  /// SincFastest is the default for the BT-input use case: best quality/CPU
  /// trade-off for slow continuous drift correction (~5-10 % of one core for
  /// stereo 48 kHz; trivial on the Intel N100).
  /// </summary>
  public enum SrcQuality
  {
    SincBestQuality = 0,
    SincMediumQuality = 1,
    SincFastest = 2,
    ZeroOrderHold = 3,
    Linear = 4,
  }

  /// <summary>
  /// Marshals to <c>struct SRC_DATA</c> from &lt;samplerate.h&gt;. Field order
  /// and types must match the C ABI exactly — do not reorder or change widths.
  /// <para>
  /// <c>long</c> on Linux/x64 is 8 bytes; .NET's <see cref="long"/> matches.
  /// </para>
  /// </summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct SrcData
  {
    public IntPtr DataIn;        // const float *data_in
    public IntPtr DataOut;       // float       *data_out
    public long InputFrames;     // long  input_frames
    public long OutputFrames;    // long  output_frames
    public long InputFramesUsed; // long  input_frames_used
    public long OutputFramesGen; // long  output_frames_gen
    public int EndOfInput;       // int   end_of_input (boolean)
    public double SrcRatio;      // double src_ratio (output_rate / input_rate)
  }

  private const string SampleRateLib = "libsamplerate.so.0";

  [DllImport(SampleRateLib, EntryPoint = "src_new", CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr src_new(int converterType, int channels, out int error);

  [DllImport(SampleRateLib, EntryPoint = "src_delete", CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr src_delete(IntPtr state);

  [DllImport(SampleRateLib, EntryPoint = "src_process", CallingConvention = CallingConvention.Cdecl)]
  public static extern int src_process(IntPtr state, ref SrcData data);

  [DllImport(SampleRateLib, EntryPoint = "src_set_ratio", CallingConvention = CallingConvention.Cdecl)]
  public static extern int src_set_ratio(IntPtr state, double newRatio);

  [DllImport(SampleRateLib, EntryPoint = "src_reset", CallingConvention = CallingConvention.Cdecl)]
  public static extern int src_reset(IntPtr state);

  [DllImport(SampleRateLib, EntryPoint = "src_strerror", CallingConvention = CallingConvention.Cdecl)]
  private static extern IntPtr src_strerror(int errorCode);

  /// <summary>
  /// Returns a managed copy of libsamplerate's error string for the given code,
  /// or a generic fallback if the native call returns NULL. Safe to call from
  /// any thread — the underlying C function returns static read-only strings.
  /// </summary>
  public static string SrcErrorMessage(int errorCode)
  {
    var ptr = src_strerror(errorCode);
    return ptr == IntPtr.Zero
      ? $"libsamplerate error {errorCode}"
      : Marshal.PtrToStringAnsi(ptr) ?? "unknown";
  }
}
