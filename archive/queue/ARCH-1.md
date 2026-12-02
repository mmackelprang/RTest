# `ARCH-1` — Web stops referencing Infrastructure; per-area solution filters

[← Builder Queue index](../../docs/BUILDER_QUEUE.md)

**Filed 2026-12-02** with [ADR-037](../../docs/decisions/DECISION-LOG.md) (owner-approved plan to split the monolith).
First of five: `ARCH-1` → `ARCH-2` → `ARCH-3` → `ARCH-4` → `ARCH-5`. No dependencies.

## Scope

1. Remove `Radio.Web`'s `ProjectReference` to `Radio.Infrastructure`, which no Web code uses. Turn the two
   `<see cref="Radio.Infrastructure.Audio.Services.DuckingService"/>` doc comments into plain text. Add a
   direct reference for anything Web was getting only through Infrastructure, including packages loaded by
   name at runtime (`Serilog:Using` / `WriteTo` in `src/Radio.Web/appsettings*.json`).
2. Remove test-project references that are not used. Candidates: `Radio.Fingerprinting.Tests` →
   Infrastructure, `Radio.Configuration.Tests` → Fingerprinting. Only if unused: moving tests is
   `ARCH-3`/`ARCH-4`'s job.
3. Solution filters at the repo root, each buildable on its own.
4. Measure: Web's `--no-incremental` build time and whether it compiles Infrastructure; `Radio.Web.Tests`
   run time; whether an Infrastructure edit still rebuilds Infrastructure under `Web.slnf`.

## Outcome (2026-12-02)

✅ **Shipped in [#833](https://github.com/mmackelprang/RTest/pull/833); deployed with `5cff831` and box-checked by the
owner 2026-12-02 (§ Box check, at the end).** *(Was ✅🔬 "not deployed" until then.)* Measured on Windows
(SDK 10.0.400) unless a line says Linux, one run at a time.

### 1. Web → Infrastructure

- `src/Radio.Web/Radio.Web.csproj` references `Radio.Core` and `Radio.Configuration` only. The two
  `<see cref>`s are `<c>` text (`AudioStateStore.cs`, `AudioStateHubService.cs`).
- **Runtime-loaded dependencies.** `Serilog:Using` names `Serilog.Sinks.Console`, `Serilog.Sinks.File` and
  `Serilog.Sinks.Async`. File and Async were already direct references; Console comes with
  `Serilog.AspNetCore`. No Web code calls `Type.GetType`, `Assembly.Load*` or `Activator.CreateInstance`.
- ⚠ **Found by the publish diff, not the compiler: `Serilog` would have dropped from 4.4.0 to 4.2.0.**
  4.4.0 came from Infrastructure's direct reference. Without it NuGet takes the highest floor the sinks
  declare. Web now pins `Serilog` 4.4.0 directly, so the logger the web host runs is unchanged.
- ⚠ **Found by the compiler: `Radio.Web.Tests` uses `RTLSDRCore`.** `FrequencyFormatterTests` checks Web's
  band fallbacks against `RTLSDRCore.Bands.BandPresets`; RTLSDRCore had arrived through Infrastructure.
  `Radio.Web.Tests.csproj` now references `RTLSDRCore` directly. `Radio.Web` itself does not.

**Publish diff**, deploy-shaped (`-f net10.0 -r linux-x64`, the TFM and RID `Deploy-ToLinux.ps1` uses;
framework-dependent so files can be listed rather than packed into one), `main` `c94c493` against this branch:

| | Files | Size | Libraries in `deps.json` |
|---|---|---|---|
| Before | 280 | 58 MB | 43 |
| After | 253 | 49 MB | 27: 16 fewer, **none added, every remaining version identical** |

The 27 files that disappear are all the audio stack and nothing Web loads:

- Project assemblies (`.dll` + `.pdb` + `.xml`): `Radio.Infrastructure`, `Radio.Fingerprinting`,
  `Radio.Metrics`, `RTLSDRCore`.
- Packages Infrastructure references: `SoundFlow` + its native `libminiaudio.so`, `Sharpcaster` +
  `Google.Protobuf` + `Zeroconf` + `System.Reactive` (Cast discovery), `NAudio.Core` + `NAudio.Lame` +
  `LameDLLWrap` (MP3 encoding), `InTheHand.Net.Bluetooth`, `Linux.Bluetooth`, `Tmds.DBus`, `HidSharp`,
  `TagLibSharp`.
- Content: `Bluetooth/pbap_download.py`, copied by Infrastructure's `CopyToOutputDirectory`.

`Radio.Web.runtimeconfig.json` and `appsettings*.json` are byte-identical. SQLite (`SQLitePCLRaw` 3.0.3,
`libe_sqlite3.so`) stays: `Radio.Configuration` carries its own pin (ADR-023).

A second diff with the Windows host's default TFM (`net10.0-windows10.0.19041.0`, not what the deploy
ships) removed 31 files, the same set with the Windows NAudio assemblies in place of the Linux Bluetooth
ones, and its `runtimeconfig.json` lost `Microsoft.WindowsDesktop.App`, which `NAudio.WinForms` pulled in.

### 2. Test-project references

| Reference | Used? | Done |
|---|---|---|
| `Radio.Fingerprinting.Tests` → `Radio.Infrastructure` | **Yes, for one type.** `FingerprintDbContext` (`src/Radio.Infrastructure/Audio/Fingerprinting/Data/`), the `IFingerprintDataConnection` implementation the SQLite repository tests open, used in 5 files. Five more files import `Radio.Infrastructure.Audio.Fingerprinting` (only type: `SoundFlowAudioTap`) and use nothing from it. The repositories and services under test already live in `Radio.Fingerprinting`. | Kept. Moving `FingerprintDbContext` is `ARCH-4`. |
| `Radio.Configuration.Tests` → `Radio.Fingerprinting` | **Yes.** `SqliteConfigurationProviderTests` binds `Radio.Fingerprinting.FingerprintingOptions` through the SQLite bridge and `IOptionsMonitor` (the `UseShazamForAllSources` regression). | Kept. A test-local options type would do; that is a test rewrite, not a reference trim. |
| `Radio.IntegrationTests` → `Radio.Configuration`, `Radio.Fingerprinting` | **No.** No code names either namespace. | **Removed.** Both still arrive through its `Radio.API` and `Radio.Infrastructure` references, so the build and the test run are unchanged; the project file now lists what it uses. |

Every other test project's references are used.

### 3. Solution filters

| Filter | Projects | Windows build, `--no-incremental` |
|---|---|---|
| `Web.slnf` | Core, Configuration, Web, Web.Tests, RTLSDRCore (Web.Tests' dependency) | 0 errors, 8 warnings |
| `Tuner.slnf` | RTLSDRCore + tests | 0 errors, 0 warnings |
| `Libraries.slnf` | Core, RTLSDRCore, AudioAnalysis, Metrics, Configuration, Fingerprinting + `Radio.Core.Tests` and four of the five packages' test projects | 0 errors, 3 warnings |

`Radio.Fingerprinting.Tests` is **not** in `Libraries.slnf`: it references Infrastructure (above), so it
would pull the whole audio stack into the filter. It joins when `ARCH-4` makes it standalone.

### 4. Measurements (Windows)

| | Before (`main`) | After |
|---|---|---|
| `dotnet build src/Radio.Web -c Release --no-incremental`, compiler server cold | 15.2 s | 10.6 s |
| same, compiler server warm (two runs) | 14.0 s, 10.2 s | 4.2 s, 3.8 s |
| Projects compiled | 7 (incl. `Radio.Infrastructure`, `Radio.Fingerprinting`, `Radio.Metrics`, `RTLSDRCore`) | 3 (Core, Configuration, Web) |
| Warnings in that build | 22 | 8 |
| `dotnet build tests/Radio.Web.Tests --no-incremental`, warm | 7.9 s | 5.6 s |
| `dotnet test tests/Radio.Web.Tests --no-build` | 7.4 s (2,298 passed) | 7.3 s (2,298 passed) |
| Touch `DuckingService.cs`, then build | Web: Infrastructure recompiled | `Web.slnf`: every project `Skipping target "CoreCompile"` |

Wall clock is from the shell's `time`, one or two samples each, on a machine running other work: read the
direction, not the decimals. The Web.Tests run time does not change, as expected: the tests are the same.

### UAT

Local, Windows: the Release `Radio.Web` started from the project directory as `dotnet run` would,
`ASPNETCORE_ENVIRONMENT=Development`. Up in about 1 s. `GET /api/health/version` 200 (JSON, `assemblyName`
`Radio.Web`), `GET /` 200 `text/html`, `GET /api/nope` 404 `application/problem+json`. Both Serilog sinks
wrote: the console sink to stdout and the file sink to `logs/web-<date>.txt`. No exception or load failure in
the output. Two Warnings, both expected for a fresh local run: `HttpsRedirectionMiddleware: Failed to
determine the https port` (no HTTPS endpoint) and `XmlKeyManager: No XML encryptor configured` (a new key ring).
Stopped by PID. The Linux check is in the PR body.

*(As filed:)* ⚠ **Box check outstanding (owner's call to deploy):** after a deploy, `radio-web` is active,
`/api/health/version` on `:5002` reports the merge SHA, the kiosk reaches the UI, and
`/opt/radio-console/logs/web-*.txt` gets new lines.

### Box check (owner, 2026-12-02, after deploying `5cff831`)

✅ **Passed; row archived.** The deploy carried `ARCH-1` and `ARCH-2` together (`5cff831` is `ARCH-2`'s merge,
on top of this row's `fc65ab7`).

- `/api/health/version` reports `5cff831` on both `:5000` (API) and `:5002` (Web); the deploy's own verification
  passed for both.
- `radio-api` and `radio-web` active. Kiosk live: 14 established connections to `:5002`, `radio-kiosk` active.
- `/opt/radio-console/logs/web-20261202.txt` got new lines at deploy time (17:56:27 local), with 0 `[ERR]` or
  `[FTL]` lines, and both hubs connected (`AudioVisualizationHub`, `AudioStateHub`).
