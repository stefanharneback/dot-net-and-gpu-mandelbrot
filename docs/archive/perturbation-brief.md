# Original deep zoom brief

> **Archived · implemented.** The requirements and acceptance criteria below were given to Codex on 2026-12-16. See [the results](../workflows/handoff-codex-perturbation.md#implementation-status) and [current status](../STATUS.md) before considering any follow-up.

## Current Repository State (already complete, do NOT redo)

- The implementation starts from [`1248fd6`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/1248fd6), the baseline recorded at handoff.
- Completed features:
  - Bounded multi-pass compute, `FP32 -> DF64 -> FP64` auto precision, coarse preview, [`ComputeResourceLimiter.cs`](../../MandelbrotGpu/ComputeResourceLimiter.cs) (`200 MB` / `6` surfaces / `12` dispatches), async `GL_TIME_ELAPSED` metrics, 2D quad plane, `384^2` preview mesh, `SoftAO`, linear `Shift+F12` supersampled PNG export, and `last-dispatch.log` clean-exit handling (`R1–R6`, `P1–P5`, `F1–F4`).
  - Visual Upgrade Pack (2A–2D): [`VisualSettings.cs`](../../MandelbrotGpu/VisualSettings.cs), 7 palettes ([`ColorPalette.cs`](../../MandelbrotGpu/ColorPalette.cs)), optional compile-time `#define ENABLE_AUX` auxiliary channel (`uAuxImage` RGBA8 `binding = 4`, `AuxOrbitStateBuffer` `binding = 5`, DE ridges, orbit trap, stripe average, interior coloring), ACES Filmic, height-field soft shadows, `MetallicSlope` PBR, `WaterLevel`, `SkyGradient`, 2D `2x2`/`4x4` supersampling, 3D mipmaps/anti-sparkle, and 16-sample Halton [`ProgressiveAccumulationTarget.cs`](../../MandelbrotGpu/ProgressiveAccumulationTarget.cs).
  - All-visible Left/Center/Right interactive HUD: [`StatusHUD.cs`](../../MandelbrotGpu/StatusHUD.cs) left full-height, OpenGL viewport centered, [`SettingsHUD.cs`](../../MandelbrotGpu/SettingsHUD.cs) right full-height with clickable controls routed via `MandelbrotApp.EnqueueUiAction` in [`MandelbrotApp.cs`](../../MandelbrotGpu/MandelbrotApp.cs).
- Verified baseline on `1248fd6` (`NVIDIA GeForce RTX 4060`, OpenGL `4.3.0 NVIDIA 621.47`, .NET 10):
  - `dotnet build MandelbrotGpu.slnx -c Release --no-restore -m:1` -> `0` warnings, `0` errors.
  - `dotnet test MandelbrotGpu.Tests\MandelbrotGpu.Tests.csproj -c Release --no-restore --no-build -m:1` -> **71/71 passed** (`42` unit + `29` GPU).

## Goal for This Task: Deep-Zoom Perturbation Theory (> 10^13x)

Implement arbitrary-depth zooming beyond the ~`10^13x` IEEE-754 `double` limit using **Perturbation Theory** (plus glitch detection/rebasing and extended-exponent arithmetic for `> 10^38x`), while preserving 100% of existing behavior, `71/71` tests, performance benchmarks, and memory bounds for zooms `<= 10^12x`.

### 1. Arbitrary-Precision View Coordinates & Navigation

- Add a lightweight high-precision real/complex coordinate representation (e.g., `BigDecimal` / scaled `BigInteger` fixed-point whose bit/digit precision scales automatically with `log2(Zoom)`) used by:
  - [`IterationPolicy.cs`](../../MandelbrotGpu/IterationPolicy.cs) (`IterationController`: `Pan`, `ZoomBy`, `CenterOn`, `ApplyPreset`, `ApplyBookmark`) so panning and zooming do not stall or quantize past `10^13x` (and do not hit `double` underflow/overflow when zoom exceeds `1e308`).
  - [`TerrainRayPicker.cs`](../../MandelbrotGpu/TerrainRayPicker.cs) (`TryMapWorldXZToFractal` or high-precision overload) so `Shift+Click` / double-click / `Shift+RightClick` continue to center accurately at arbitrary depth.
  - [`BookmarkStore.cs`](../../MandelbrotGpu/BookmarkStore.cs) (`ViewBookmark`): add optional trailing nullable string fields (e.g., `CenterXExact`, `CenterYExact`, `ZoomExact`) so existing v1/v2 `bookmarks.json` files remain 100% backward-compatible.
  - [`HudSnapshot.cs`](../../MandelbrotGpu/HudSnapshot.cs) & [`StatusHUD.cs`](../../MandelbrotGpu/StatusHUD.cs): display full zoom (e.g., `1.23e+45x`) and center precision cleanly without `Infinity`/`NaN`.

### 2. CPU Reference Orbit + GPU Perturbation Compute Pipeline

- Extend `ComputePrecision` / `PrecisionMode` in [`MandelbrotCompute.cs`](../../MandelbrotGpu/MandelbrotCompute.cs):
  - Add `ComputePrecision.Perturbation` and `PrecisionMode.ForcePerturbation` (update `SettingsHUD` Precision `ComboBox` and `MandelbrotCompute.ResolvePrecision` / `EvaluatePrecisionLimit` so `Auto` transitions `FP32 -> DF64 -> FP64 -> Perturbation` seamlessly when `FP64` pixel spacing reaches its limit).
- Implement CPU reference-orbit solver + optional series approximation / **Pauldelbrot glitch detection** (`|z_n| < tol * |Z_n|`):
  - Compute reference orbit $Z_n$ on CPU at high precision for $C_0$ (initially view center, and support rebasing on a glitched pixel in follow-up passes if glitches are detected).
  - Pack $Z_n$ into an OpenGL SSBO (e.g. `binding = 6`) and upload per-pixel $\Delta c$ relative to $C_0$ using **extended-exponent float (`vec2` mantissa + `int` exponent)** when `Zoom > 1e30` (fast `float`/`vec2` when `1e13 <= Zoom <= 1e30`).
  - Keep `Mandelbrot` and `Julia` perturbation exact; for non-analytic `abs()` families (`Burning Ship`, `Tricorn`, `Celtic`), either implement the sign-aware perturbation formula (`|A + a| - |A|`) or explicitly report/fallback with a clear HUD status if deferred.
  - Preserve `#define ENABLE_AUX` support (derivative perturbation or compatible fallback) in [`Shaders.cs`](../../MandelbrotGpu/Shaders.cs) and `ComputeResourceLimiter` memory accounting (including reference-orbit SSBOs if significant).
  - **CRITICAL:** Preserve all invariants in [`ShaderInvariantTests.cs`](../../MandelbrotGpu.Tests/ShaderInvariantTests.cs) (`#version 430 core`, zero `\breturn\b` inside `void main()`, `memoryBarrierShared()`, `barrier()`, `OrbitStateBuffer`, `ActiveCountBuffer`, `MinMaxBuffer`).

### 3. Verification & Acceptance Criteria

1. Preserve all 71 existing tests (`P1–P5`, `F1–F4`, `R1–R6`, `PerfProposal_MatchedBaselineBenchmark`, `ShaderInvariantTests`, and all 2A–2D / HUD tests) with zero performance/memory regression at `FP32`/`DF64`/`FP64`.
2. Add deterministic unit tests (arbitrary-precision coordinate arithmetic, zoom `> 1e30` & `> 1e308` stability, `ResolvePrecision` -> `Perturbation` transition, bookmark exact-coordinate round-trip).
3. Add GPU hardware tests in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs) verifying perturbation rendering at `1e16x` and `1e45x` (e.g. deep Mandelbrot needle/spiral zoom), glitch detection/rebasing, multi-pass continuation, aux channel compatibility, `GL_NO_ERROR`, and clean cancellation/disposal under `ComputeResourceLimiter`.
4. Run and report:
   - `dotnet build MandelbrotGpu.slnx -c Release --no-restore -m:1` (`0` warnings, `0` errors)
   - `dotnet test MandelbrotGpu.Tests\MandelbrotGpu.Tests.csproj -c Release --no-restore --no-build -m:1`
   - `MANDELBROTGPU_SKIP_GPU_TESTS=1` CPU-only check
   - `dotnet publish MandelbrotGpu\MandelbrotGpu.csproj -c Release -o bin --no-restore -m:1` (keep `bin/`, `screenshots/`, `bookmarks.json`, `*.log` untracked)
   - Update [`ARCHITECTURE.md`](../../MandelbrotGpu/ARCHITECTURE.md) and [`plan-gpu-compute-and-rendering.md`](../workflows/plan-gpu-compute-and-rendering.md).

### Remaining External/Manual Checks (informational)

- OpenGL 4.3+ driver testing on AMD and Intel GPUs.
- Live `v*` GitHub Actions release tag run.
