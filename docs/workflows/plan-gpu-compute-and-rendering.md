# GPU fractal explorer — implementation handoff to Antigravity

## Current status and next action

**Graphics Upgrade Pack (2A–2D) and All-Visible Left/Right Interactive HUD are complete and verified** (commits [`4631907`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/4631907), [`b4322d7`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/b4322d7), [`39037d1`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/39037d1), plus tests/docs follow-up). All 62 existing baseline tests (P1–P5, F1–F4, R1–R6, matched benchmark, shader invariants) and 9 new unit + GPU hardware tests pass (`71/71`, `0` warnings/errors). Next planned round: deep-zoom perturbation theory (`> 10^13x`).

### Graphics Upgrade Pack (2A–2D) & Interactive HUD summary

- **Visual model, palettes & 2A–2C compute/rendering ([`4631907`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/4631907)):** Added [`VisualSettings.cs`](../../MandelbrotGpu/VisualSettings.cs), expanded [`ColorPalette.cs`](../../MandelbrotGpu/ColorPalette.cs) to 7 palettes (adding `Midnight Gold`, `Copper Emerald`, `Ink Mono` while preserving `0..3`), added compile-time `#define ENABLE_AUX` optional auxiliary `RGBA8` feature computation (`dz/dc` DE ridges, orbit-trap, smooth stripe average, interior cardioid/cycle phase) in [`Shaders.cs`](../../MandelbrotGpu/Shaders.cs) and [`MandelbrotCompute.cs`](../../MandelbrotGpu/MandelbrotCompute.cs) with honest `8 B/px` byte accounting in [`ComputeResourceLimiter.cs`](../../MandelbrotGpu/ComputeResourceLimiter.cs) and zero overhead when disabled, plus ACES Filmic, raymarched height shadows, PBR `MetallicSlope`, water plane, sky gradient, 2D `2×2`/`4×4` supersampling, and 3D mipmap/derivative anti-sparkle in [`HeightFieldRenderer.cs`](../../MandelbrotGpu/HeightFieldRenderer.cs).
- **2D Real-time Progressive Idle AA ([`b4322d7`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/b4322d7)):** Added [`ProgressiveAccumulationTarget.cs`](../../MandelbrotGpu/ProgressiveAccumulationTarget.cs) with 16-sample Halton(2, 3) subpixel projection jitter (`ApplySubpixelJitter` for both perspective and orthographic views), linear `Rgba16f` accumulation + single gamma resolve, automatic reset on state changes, and exact depth-pick exclusion in [`MandelbrotApp.cs`](../../MandelbrotGpu/MandelbrotApp.cs).
- **All-Visible Left/Center/Right Interactive HUD ([`39037d1`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/39037d1)):** Placed full-height [`StatusHUD.cs`](../../MandelbrotGpu/StatusHUD.cs) on the left and full-height interactive dark-themed [`SettingsHUD.cs`](../../MandelbrotGpu/SettingsHUD.cs) on the right flanking the centered OpenGL window (`CalculateStartupLayout`), with clickable `ComboBox`/`Slider`/`CheckBox`/`Button` controls routed via `MandelbrotApp.EnqueueUiAction`, open-dropdown keyboard guards in [`HudWindowBase.cs`](../../MandelbrotGpu/HudWindowBase.cs), expanded [`HudSnapshot.cs`](../../MandelbrotGpu/HudSnapshot.cs), and `VisualSettings` bookmark round-tripping in [`BookmarkStore.cs`](../../MandelbrotGpu/BookmarkStore.cs).
- **Verification on RTX 4060 (`OpenGL 4.3.0 NVIDIA 621.47`, Windows, .NET 10):**
  - `dotnet build MandelbrotGpu.slnx -c Release --no-restore -m:1` — `0` warnings, `0` errors.
  - `dotnet test MandelbrotGpu.Tests\MandelbrotGpu.Tests.csproj -c Release --no-restore --no-build -m:1` — **71/71 passed** (`42` unit + `29` GPU, `0` failed, `0` skipped).
  - `MANDELBROTGPU_SKIP_GPU_TESTS=1` — **42 passed, 29 skipped, 0 failed**.
  - `dotnet publish MandelbrotGpu\MandelbrotGpu.csproj -c Release -o bin --no-restore -m:1` + live desktop verification on `bin\MandelbrotGpu.exe`: confirmed 3 non-overlapping windows (`Live Status HUD` `[21,21..371,1371]`, Main OpenGL `[1017,25..2314,1345]`, `Controls & Settings HUD` `[2959,21..3419,1371]`), empty `Stderr`, and clean exit (`EXITED=True`).

---

**R5 and R6 are complete and verified on [`aeb6036`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/aeb6036)** (all P1–P5 and R1–R4 optimizations and bounds preserved). Release candidate automated checks, clean headless/GUI breadcrumb handling, upfront surface memory enforcement, and interactive relaunch check passed with zero warnings; only manual visual sign-off on HUD/mouse feel, AMD/Intel drivers, and a live `v*` tag release run remain pending outside this environment.

### Stability & release-candidate follow-up summary (R5–R6 on `aeb6036`)

- **R5 ([`15502f4`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/15502f4)) — Prevent false GPU crash warnings:** Added optional override path support to [`AppDiagnostics.cs`](../../MandelbrotGpu/AppDiagnostics.cs) and updated [`MandelbrotApp.cs`](../../MandelbrotGpu/MandelbrotApp.cs) so `FinalizeDispatchBreadcrumbOnExit()` runs once before graphics teardown on both `OnClosing()` and headless `Dispose()` (`Status: CleanExit` or `Status: CleanExit (Cancelled)`), superseded heavy jobs switched to light FP32 jobs finalize immediately (`Status: Cancelled`), and recovered secondary breadcrumb paths are cleared on clean exit while genuine leftover `Status: InProgress` logs still emit the startup crash warning. Verified by `R5_HeadlessDisposalAndCancellation_FinalizesDispatchBreadcrumbAndPreservesRealCrashWarning` and `F2 -> F4` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs) with zero `WARNING:` lines across all 62 tests.
- **R6 ([`aeb6036`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/aeb6036)) — Enforce memory limit on first allocation:** Removed the empty-pool `(0, 0)` bypass in `CanAllocateSurface` and added `CanRequestEverFit` in [`ComputeResourceLimiter.cs`](../../MandelbrotGpu/ComputeResourceLimiter.cs). Updated [`MandelbrotCompute.cs`](../../MandelbrotGpu/MandelbrotCompute.cs) (`BeginCompute`, `MaxLiveSurfaceBytesLimit`, `ReturnWorkSurfaceToPool`, `ReturnPreviewSurfaceToPool`) and `ComputeCapacityTracker<T>.SubmitRestart` to reject requests that can never fit (without mutating state, allocating surfaces, or blocking) while allowing exact-fit first allocations (gracefully dropping coarse preview if only full-res fits) and keeping temporary shortages from in-flight/retired work retryable. Verified by `R6_ResourceLimiter_EnforcesMemoryLimitOnFirstAllocationAndRejectsOversizedRequests` in [`ComputeAndIterationTests.cs`](../../MandelbrotGpu.Tests/ComputeAndIterationTests.cs) and `R6_ComputeMemoryLimit_EnforcesExactFitRejectsOversizedPromptlyAndRetriesTemporaryShortage` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs) (`64 × 64` `16,384 B` exact fit, `16,383 B` 1-byte-over prompt rejection, `8192 × 8192` `256 MB` oversized prompt rejection under `200 MB` default, and `256 × 256` 2-surface temporary-shortage retry).

### Verification, matched benchmark & interactive check results on `aeb6036`

- **Environment:** `NVIDIA GeForce RTX 4060/PCIe/SSE2`, OpenGL `4.3.0 NVIDIA 621.47` (Windows, .NET 10), matched benchmark window `1280 × 720`, actual framebuffer `1280 × 720`, `4× MSAA`, `VSync = OFF`.
- **Build & test counts:**
  - `dotnet build MandelbrotGpu.slnx --no-restore -c Release -m:1` — `0` warnings, `0` errors (`6.42 s`).
  - `dotnet test MandelbrotGpu.slnx --no-build -c Release -m:1 --logger "console;verbosity=detailed"` — **62/62 passed** (`37` unit tests + `25` GPU hardware tests, `0` failed, `0` skipped, `19.63 s`), **zero** stale dispatch warnings.
  - `MANDELBROTGPU_SKIP_GPU_TESTS=1` — **37 passed, 25 skipped, 0 failed** (`0.89 s`).
  - `dotnet publish MandelbrotGpu\MandelbrotGpu.csproj -c Release -o bin --self-contained false --no-restore` — succeeded (`MandelbrotGpu -> bin\`).
- **Benchmark parity on `aeb6036` (`1280 × 720`, `4× MSAA`, Quality Preset 6 `2048 × 2048`, `Shading=Full` draw parity vs. `a3ae70d`):**
  - `Auto (DF64)` (`81×1` tiles): `ColdUncapped = 211.7 ms`, `WarmUncapped = 123.8 ms` (`68.4%` util vs `133.4 ms` on `a3ae70d`), `Warm60HzPaced = 273.5 ms` (vs `279.8 ms` on `a3ae70d`).
  - `Forced FP64` (`676×1` tiles): `ColdUncapped = 833.3 ms`, `WarmUncapped = 825.5 ms` (`67.1%` util vs `854.1 ms` on `a3ae70d`), `Warm60HzPaced = 1934.2 ms` (vs `1935.8 ms` on `a3ae70d`).
  - **R2 Navigation (`144` identical `D` frames, `0` missing):** `3D` `NavDrawAll = 144/144 Missing = 0 Median = 0.100 ms (P95 = 0.328 ms)` (`PreviewGroup = 143/143 Median = 0.100 ms`, `FullGroup = 1/1 Median = 1.579 ms`, `NavFrameMedian = 6.94 ms`, `P95 = 7.85 ms`); `2D Top-Down` (`2` tris) `NavDrawAll = 144/144 Missing = 0 Median = 0.015 ms (P95 = 0.020 ms)` (`PreviewGroup = 143/143 Median = 0.015 ms`, `FullGroup = 1/1 Median = 0.020 ms`, `NavFrameMedian = 6.94 ms`, `P95 = 7.01 ms`).
  - **R1 Stress (`1024 × 1024` Preset 6 `ForceFP64` `3,200` iter):** `Codex24(Preview=True)` `6/6` surfaces (`4.70/200 MB`, settled `2`), `Codex24(Preview=False)` `6/6` (`20.14/200 MB`, settled `4`), `RapidPresets` `5/6` (`16.14 MB`, settled `4`), `Resize50MCancel` `6/6` (`12.29 MB`, settled `2`).
- **Interactive desktop & relaunch check (`bin\MandelbrotGpu.exe`):**
  - Session 1 opened all 3 visible windows (`Controls & Settings HUD`, `Live Status HUD`, `Mandelbrot 3D | 695 FPS`), executed `N` (`Quality`), `6` (Preset 6, Adaptive `2048/1536`), `D` pan, `+` zoom, `Space` (`2D Top-Down -> 3D Orbit`), `L` (`Shading: Simplified`), `Shift+F12` supersampled export (`2228×2228 -> 1114×1114` `-ss2x` PNG + companion `.json`), and `Esc` during compute -> `ExitCode = 0`, empty `Stderr`, and `bin\last-dispatch.log -> Status: CleanExit (Cancelled)` (note: automated Win32 `Shift+Click` synthetic cursor injection did not log `Centered on`; picking remains verified in headless `GpuHardwareTests`).
  - Session 2 relaunched cleanly (`668 FPS`, all 3 windows) and exited via `Esc` with `ExitCode = 0` and empty `Stderr` (no stale crash warning).
- **Remaining checks still pending:** Human visual sign-off on HUD interaction and manual pointer picking feel, OpenGL 4.3+ testing on AMD/Intel drivers, and a live `v*` GitHub Actions release tag run.

### Stability and verification follow-up summary (R1–R4 on `f84a76c`)

- **R1 ([`96b3a9f`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/96b3a9f)) — Bounded GPU work and live surfaces across restarts:** Added [`ComputeResourceLimiter.cs`](../../MandelbrotGpu/ComputeResourceLimiter.cs) and updated [`MandelbrotCompute.cs`](../../MandelbrotGpu/MandelbrotCompute.cs) with lazy full-res work-surface allocation, global limits (`MaxLiveSurfaces = 6`, `MaxLiveSurfaceBytes = 200 MB`, `MaxGlobalOutstandingDispatches = 12`, `MaxGlobalOutstandingWorkUnits = 12 × MaxPassWorkUnits`), idle pool trimming across resizes, and latest-request coalescing (`_pendingRequest`) while retaining P5 6-tile batching when headroom allows. Verified by `R1_ResourceLimiter_BoundsSurfacesBytesAndWorkUnderDelayedFencesAndCoalescesLatestRequest` in [`ComputeAndIterationTests.cs`](../../MandelbrotGpu.Tests/ComputeAndIterationTests.cs) and `R1_RapidRestartsAndResizeStress_BoundsSurfacesMemoryAndWork` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs) (24 zero-sleep restarts on `1024 × 1024` Preset 6 `ForceFP64` `3,200` iter dropped peak surfaces from `46` to **`6/6`** (`4.70/200 MB`) with preview ON and from `22` to **`6/6`** (`20.14/200 MB`) with preview OFF, settling at `2–4` surfaces; rapid preset changes peaked at `6/6` / `16.28 MB`; rapid resizes + `4096² @ 50M` cancellation peaked at `5/6` / `8.29 MB` and settled at `2`).
- **R2 ([`7d6cb80`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/7d6cb80)) — Pre-HUD navigation draw GPU timing capture:** Extended [`GpuTimerQueryPool.cs`](../../MandelbrotGpu/GpuTimerQueryPool.cs) (`BeginDraw` + `DrawId`, `IsTopDownMode`, `IsPreviewFrame`), added `NavigationDrawTimingCollector` in [`PerformanceMetrics.cs`](../../MandelbrotGpu/PerformanceMetrics.cs), wired pre-HUD `DrawSubmitted` / `RawGpuTimingPolled` events in [`MandelbrotApp.cs`](../../MandelbrotGpu/MandelbrotApp.cs) without per-frame `glFinish()`, and updated `RunNavBenchmark` to execute the identical `144`-frame `D`-pan sequence in both 3D and 2D with a 2 s drain failing on any `Missing > 0`. Verified by `R2_NavigationDrawTimingCollector_HandlesDelayedRepeatedOutOfOrderAndSharedJobIdPreviewFull` and `PerfProposal_MatchedBaselineBenchmark` (`144/144` submitted/measured, `Missing = 0` in both 3D and 2D).
- **R3 ([`44cb741`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/44cb741)) — Actual `Shift+F12` scale reporting and clean cap fallback:** Added `SupersampleCapturePlan` / `PlanCapture` in [`SupersampledCaptureTarget.cs`](../../MandelbrotGpu/SupersampledCaptureTarget.cs) to report true scale & intermediate size in HUD notifications and filenames (reserving `-ss2x` strictly for exact 2×, e.g., `1.6x` / `-ss1_6x_4096x2304` and `1.07x` / `-ss1_07x_4096x2304`), falling back to native `F12` capture with a clear explanation whenever either axis cannot exceed native resolution (`5120 × 2880`, exact `4096` edges, or tight hardware caps), and updated [`MandelbrotApp.cs`](../../MandelbrotGpu/MandelbrotApp.cs) and [`HotkeyBindings.cs`](../../MandelbrotGpu/HotkeyBindings.cs). Verified by `R3_SupersampledCaptureTarget_PlanCapture_HandlesExactFractionalPortraitEdgeAndFallback` and expanded `P4_SupersampledF12Export_LinearDownsamplesAndRestoresInteractiveState` (`2x`, `1.5x` at `960px` cap, `512px` native fallback + next-frame picking + resize).
- **R4 ([`f84a76c`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/f84a76c)) — Hardened 2D top-down pixel & preview regression test:** Updated `P1_TopDownPlane_MatchesCoordinatesColorsPickingAndSubmitsTwoTriangles` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs) to require coarse preview publication on `Quality` Preset 6, capture back-buffer pixels right after render and before `SwapBuffers()` on both preview (`192²`) and full (`2048²`) frames, verify 6 off-center quadrant probes + a margin background pixel against an independent CPU `TopDownFragmentShader` reference derived from each frame's own height texture and `MinMaxBuffer`, and assert negative failures for clear-only, horizontally flipped, and mismatched-bounds inputs while retaining two-triangle, `F` wireframe, `B`/`F9` bookmark, picking, and `F12` checks.

### Verification & matched benchmark results on `f84a76c` (R1–R4 vs. `a3ae70d` & `fe06509`)

- **Environment:** `NVIDIA GeForce RTX 4060/PCIe/SSE2`, OpenGL `4.3.0 NVIDIA 621.47` (Windows, .NET 10), matched benchmark window `1280 × 720`, actual framebuffer `1280 × 720`, `4× MSAA`, `VSync = OFF`.
- **Build & test counts:**
  - `dotnet build MandelbrotGpu.slnx --no-restore -c Release -m:1` — `0` warnings, `0` errors (`6.48 s`).
  - `dotnet test MandelbrotGpu.slnx --no-build -c Release -m:1 --logger "console;verbosity=detailed"` — **59/59 passed** (`36` unit tests + `23` GPU hardware tests, `0` failed, `0` skipped, `18.82 s`).
  - `MANDELBROTGPU_SKIP_GPU_TESTS=1` — **36 passed, 23 skipped, 0 failed** (`0.79 s`).
  - `dotnet publish MandelbrotGpu\MandelbrotGpu.csproj -c Release -o bin --self-contained false --no-restore` — succeeded (`MandelbrotGpu -> bin\`).
- **Matched benchmark before/after (`1280 × 720`, `4× MSAA`, Quality Preset 6 `2048 × 2048`, `Shading=Full` draw parity):**
  - `Auto (DF64)` (`81×1` tiles): `ColdUncapped = 177.9 ms` (`47.2%` util), `WarmUncapped = 124.1 ms` (`69.2%` util vs `133.4 ms` on `a3ae70d` / `320.5 ms` on `fe06509`), `Warm60HzPaced = 267.4 ms` (vs `279.8 ms` on `a3ae70d`; Codex `273 ms` / `721 ms` on `fe06509`).
  - `Forced FP64` (`676×1` tiles): `ColdUncapped = 826.4 ms`, `WarmUncapped = 825.8 ms` (`67.9%` util vs `854.1 ms` on `a3ae70d` / `2387.3 ms` on `fe06509`), `Warm60HzPaced = 1927.7 ms` (vs `1935.8 ms` on `a3ae70d`; Codex `1,919 ms` / `5,671 ms` on `fe06509`).
  - **R2 Navigation (`144` identical `D` frames, pre-HUD raw draw timings, `0` missing):**
    - `3D`: `NavDrawAll = 144/144` (`Missing = 0`, `Median = 0.101 ms`, `P95 = 0.450 ms`), `PreviewGroup = 143/143` (`Median = 0.101 ms`, `P95 = 0.450 ms`, matching Codex `0.101 ms` vs `0.928 ms` on `fe06509`), `FullGroup = 1/1` (`Median = 2.026 ms`), `SettledDrawMedian = 1.459 ms` (`P95 = 1.970 ms`), wall-clock `NavFrameMedian = 6.94 ms` (`P95 = 7.00 ms`).
    - `2D Top-Down` (`2` tris): `NavDrawAll = 144/144` (`Missing = 0`, `Median = 0.014 ms`, `P95 = 0.020 ms`), `PreviewGroup = 143/143` (`Median = 0.014 ms`, `P95 = 0.020 ms`, matching Codex `0.014 ms` vs `1.000 ms` on `fe06509`), `FullGroup = 1/1` (`Median = 0.050 ms`), `SettledDrawMedian = 0.019 ms` (`P95 = 0.020 ms`), wall-clock `NavFrameMedian = 6.94 ms` (`P95 = 6.99 ms`).
  - **P3 AO delta / P4 Export / 50M Probe:** `P3` Overview `Full=0.264 ms` vs `SoftAO=0.338 ms` (`+0.074 ms`), Preset 6 `Full=1.390 ms` vs `SoftAO=1.395 ms` (`+0.005 ms`); `P4` Export `StandardMs=9.49 ms`, `Supersampled2xMs=43.76 ms` (`InitialGpuMem=11.43 MB`); `4096² @ 50M` probe `Sample3StepsMax=1.02 ms`.
- **Remaining verification gaps:** Live interactive desktop check with both WPF HUD windows (`StatusHUD`, `SettingsHUD`) open (visual inspection of `Shift+F12` exports, `L` shading cycling, camera movement, picking, and clean shutdown), OpenGL 4.3+ testing on AMD/Intel drivers, and a live `v*` GitHub Actions release tag run remain open outside headless CI.

### Performance & image quality summary (P1–P5)

- **P1 ([`d1bdbe1`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/d1bdbe1)) — Textured 2-triangle 2D plane:** Added `TopDownVertexShader` / `TopDownFragmentShader` in [`Shaders.cs`](../../MandelbrotGpu/Shaders.cs) and a persistent 2-triangle quad mesh in [`HeightFieldRenderer.cs`](../../MandelbrotGpu/HeightFieldRenderer.cs) so filled `2D Top-Down` rendering submits 2 triangles independent of compute resolution (keeping wireframe `F` on the mesh path and preserving 3D camera state on `Space`). Verified by `P1_TopDownPlane_MatchesCoordinatesColorsPickingAndSubmitsTwoTriangles` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs).
- **P2 ([`d1bdbe1`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/d1bdbe1)) — Cached `384 × 384` 3D preview mesh & consistent normals:** Added `HeightFieldRenderer.ResolveEffectiveMeshResolution` (`384 × 384` = `293,378` triangles for coarse previews vs. `1536 × 1536` = `4,712,450` triangles on completion) with a 4-mesh LRU cache and mesh-independent tangent distances `(uvR.x - uvL.x) * 2.0` / `(uvU.y - uvD.y) * 2.0` in `TerrainVertexShader` so normal brightness and depth picking stay continuous across mesh switches. Verified by `ResolveEffectiveMeshResolution_Uses384ForPreviewsAndRestoresFullMesh` in [`CoreDomainTests.cs`](../../MandelbrotGpu.Tests/CoreDomainTests.cs) and `P2_PreviewMesh384_PreservesLightingPickingAndBoundedBufferReuse` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs).
- **P3 ([`37c3d2e`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/37c3d2e)) — Optional soft height-field ambient occlusion:** Added `ShadingMode.SoftAO` (default for `Quality` and `Screenshot`, cycling `Simplified -> Full -> SoftAO` via `L`) using an 8-direction × 2-ring height-field horizon pass in `TerrainFragmentShader` while keeping 4× MSAA intact. Verified by `P3_SoftTerrainAO_ImprovesReliefPreservesDetailAndMeasuresIndependentCost` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs).
- **P4 ([`562bc10`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/562bc10)) — 2× supersampled linear-color PNG export:** Added [`SupersampledCaptureTarget.cs`](../../MandelbrotGpu/SupersampledCaptureTarget.cs) with bounded `Rgba16f` + `DepthComponent24` capture and `DownsampleVertexShader` / `DownsampleFragmentShader` linear-space downsampling on `Shift+F12` (refined by R3 for accurate scale labels and native `F12` fallback at cap). Verified by `SupersampledCaptureTarget_CalculateDimensions_DoublesOrdinarySizesAndBoundsHugeTargets` in [`CoreDomainTests.cs`](../../MandelbrotGpu.Tests/CoreDomainTests.cs) and `P4_SupersampledF12Export_LinearDownsamplesAndRestoresInteractiveState` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs).
- **P5 ([`531b16e`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/531b16e)) — Bounded single-pass tile batching (triggered by matched telemetry):** Baseline `1280 × 720` profiling showed `maxInFlight = 2` capped GPU utilization at `30.7%` (DF64 uncapped) / `13.2%` (60 Hz) and `30.0%` (FP64 uncapped) / `13.0%` (60 Hz). Updated [`MandelbrotCompute.cs`](../../MandelbrotGpu/MandelbrotCompute.cs) to batch up to 6 independent single-pass tiles per step (bounded by R1 global limits across restarts), leaving single-dispatch jobs (`F3`), multi-pass `OrbitState` continuation (`PassesPerTile > 1`, `4096² @ 50M`), and `StepCompute(0)` unchanged.

### Previous follow-up summary (F1–F4 on `ac87a4e`)

- **F1 ([`a8cc7ad`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/a8cc7ad)) — Active SSBO bindings on every compute path:** Extracted shared `BindComputeResources` across regular and `StepCoarsePreview` dispatches, pre-bound sized small fallback storage for `OrbitStateBuffer` (96 B) and zeroed `ActiveCountBuffer` (4 B) on single-pass/preview dispatches, and preserved full-sized orbit buffers for continuation passes. Verified by `F1_ActiveShaderStorageBlocks_BoundWithSufficientStorage_AcrossAllPrecisionsAndPaths` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs).
- **F2 ([`33146cc`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/33146cc)) — Coalesced continuous navigation previews:** Separated hard invalidations (fractal/preset/resolution switches) from continuous navigation/Julia updates so in-flight coarse previews publish at cadence during held movement before refining the latest requested center/zoom cleanly on release. Verified by `F2_ContinuousNavigation_PublishesMultiplePreviewsAndHandlesZoomAndSwitches` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs).
- **F3 ([`3902a7b`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/3902a7b)) — Single-dispatch fences & job-bound draw metrics:** Inserted non-blocking `SyncGpuCommandsComplete` completion fences for single-dispatch jobs as well as multi-pass jobs, tied `DrawGpuMs` updates to `_displayedJobId` (displaying `"Pending..."` via `DrawGpuMsPending` after view changes while preserving `FirstFrameLatencyMs` across preview refinement), and logged resolved compute precision in benchmark output. Verified by `F3_SingleDispatchJob_CompletesOnlyAfterFenceSignals` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs) and `F3_AsyncMetricsTracker_AssociatesDrawTimeWithDisplayedJobAndMarksPendingOnViewChange` in [`ComputeAndIterationTests.cs`](../../MandelbrotGpu.Tests/ComputeAndIterationTests.cs).
- **F4 ([`ac87a4e`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/ac87a4e)) — Independent 2D pan & 3D orbit targets in bookmarks:** Separated `_topDownTarget` and `_orbitTarget` in `Camera` and added optional trailing `OrbitTargetX`/`Y`/`Z` fields to `ViewBookmark` (`BookmarkStore`) with clean `Vector3.Zero` fallback for legacy v1 top-down bookmarks. Verified by `Camera_AndBookmarkStore_PreserveIndependent2DAnd3DTargetsAndVersion1Fallback` in [`CoreDomainTests.cs`](../../MandelbrotGpu.Tests/CoreDomainTests.cs) and `F4_ApplicationBookmarkSaveAndLoad_Preserves2DPanAndIndependent3DOrbitState` in [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs).

### Follow-up verification on `ac87a4e`

- **Environment:** NVIDIA GeForce RTX 4060/PCIe/SSE2, OpenGL `4.3.0 NVIDIA 621.47` (Windows, .NET 10).
- **Release build (`dotnet build MandelbrotGpu.slnx -c Release --no-restore -m:1`):** `0` warnings, `0` errors.
- **Full suite (`dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal -m:1`):** **48/48 passed** (`0` failed, `0` skipped, `11.16 s`), covering 31 core unit tests and 17 OpenGL hardware tests (including `MsaaDefaultFramebuffer_DepthPickingAndBgraScreenshot_SucceedWithoutGlError` from `9e5f033` and F1–F4 hardware regressions).
- **Headless CI check (`MANDELBROTGPU_SKIP_GPU_TESTS=1`):** **31 passed, 17 skipped, 0 failed** (`1.11 s`).
- **Framework-dependent publish (`dotnet publish MandelbrotGpu/MandelbrotGpu.csproj -c Release -o bin --self-contained false --no-restore`):** succeeded (`MandelbrotGpu -> bin/`).
- **Measured Quality Preset 6 (`2048 × 2048`, adaptive resolution enabled, headless `MandelbrotApp`):**
  - `Auto` (resolved `DF64`): **Preview = `132.6 ms`** | **Complete = `371.9 ms`** (vs. `~135 ms` / `0.83 s` baseline on `88240b3`).
  - Forced `FP64`: **Preview = `14.4 ms`** | **Complete = `1900.6 ms`** (vs. `~343 ms` / `5.94 s` baseline on `88240b3`).
- **Measured Compute & Timer suite:**
  - Overview `768 × 768` Auto (`FP32`): Cold `FirstFrame = 45.81 ms`, `Completion = 39.39 ms`, `ComputeGPU = 1.93 ms`, `DrawGPU = 1.50 ms`; Warm `FirstFrame = 4.49 ms`, `Completion = 4.39 ms`, `ComputeGPU = 0.03 ms`, `DrawGPU = 0.15 ms`.
  - Preset 6 `1024 × 1024` Auto (`DF64`): Cold `FirstFrame = 185.62 ms`, `Completion = 185.56 ms`, `ComputeGPU = 31.00 ms`, `DrawGPU = 0.31 ms`; Warm `FirstFrame = 41.35 ms`, `Completion = 41.27 ms`, `ComputeGPU = 30.02 ms`, `DrawGPU = 0.32 ms`.
  - Preset 6 `1024 × 1024` Warm Precision Comparison: `FP64 = 178.78 ms` vs. `DF64 = 25.02 ms` (**`7.14×` speedup**).
  - `4096 × 4096 @ 50M` `FP64` Probe: `TileSize = 32`, `ItersPerPass = 22888`, `PassesPerTile = 2185`, `Sample3StepsMax = 1.86 ms`.
- **Remaining verification gaps & next action:** Replaced by the P1–P5 verification and next action above.

## Original handoff status

All eight tasks (Tasks 1–8) from this handoff are implemented, verified and committed through [revision `66f385c`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/66f385c) (plus documentation updates in the follow-up docs commit).

- **Completed tasks:** `0f11969` (Tasks 1–2: bounded multi-pass compute, non-blocking fence polling, separate display/work surfaces), `7abb71d` (Tasks 3–4: exact-equality cycle check, `GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= 1` validation), `cb00916` (Tasks 6–7: pixel-spacing automatic precision, unified `IterationController` Auto-Iterations policy), `8de8ae8` (Task 8: async `GL_TIME_ELAPSED` timer queries and separated CPU/GPU/latency metrics), `66f385c` (Task 5: deterministic CPU reference and hardware-backed OpenGL test suite).
- **Regression & reference test files:** [`GpuHardwareTests.cs`](../../MandelbrotGpu.Tests/GpuHardwareTests.cs), [`CpuFractalReference.cs`](../../MandelbrotGpu.Tests/CpuFractalReference.cs), [`GpuTestRunner.cs`](../../MandelbrotGpu.Tests/GpuTestRunner.cs), [`ComputeAndIterationTests.cs`](../../MandelbrotGpu.Tests/ComputeAndIterationTests.cs), [`CoreDomainTests.cs`](../../MandelbrotGpu.Tests/CoreDomainTests.cs), and [`ShaderInvariantTests.cs`](../../MandelbrotGpu.Tests/ShaderInvariantTests.cs).
- **Remaining gaps:**
  - Interactive manual WPF HUD session (`dotnet run --project MandelbrotGpu -c Release` with live mouse orbit/pan, both HUD windows open, and `Esc` shutdown) was not driven interactively by a human/GUI test in this CLI session (the automated tests use a hidden OpenGL 4.3 window plus unit tests of `IterationController`, `HudSnapshot`, and `HotkeyBindings.TryMapHudKey`).
  - Hardware GPU tests were executed on a single vendor/driver (`NVIDIA GeForce RTX 4060`, `4.3.0 NVIDIA 621.47`); AMD and Intel OpenGL 4.3+ drivers remain untested here.
  - Full end-to-end completion time of `4,096 × 4,096` at `50,000,000` FP64 iterations was not awaited to 100% completion (`16,384` tiles × up to `2,185` passes); the probe verified bounded pass work (`1,499,987,968 <= 1,500,000,000`), first 3 bounded steps (`MaxStep = 1.22 ms`), and clean cancellation.
- **Next action:** Run a quick manual interactive smoke test with `dotnet run --project MandelbrotGpu -c Release` to inspect the updated `StatusHUD` metrics and WPF HUD interaction live, and test on AMD/Intel drivers if available.

### Verified baseline

- **Tested revision & environment:** Revision `66f385c` on Windows with `NVIDIA Corporation` / `NVIDIA GeForce RTX 4060/PCIe/SSE2`, OpenGL `4.3.0 NVIDIA 621.47`.
- **Build & test counts:**
  - `dotnet build MandelbrotGpu.slnx -c Release --no-restore -m:1` — succeeded, `0` warnings, `0` errors.
  - `dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal -m:1` — **29/29 passed** (`20` hardware-independent unit tests + `9` hardware-backed GPU tests, `0` failed, `0` skipped).
  - `MANDELBROTGPU_SKIP_GPU_TESTS=1 dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal -m:1` — **20 passed, 9 explicitly skipped, 0 failed**, exit code `0`.
  - `dotnet publish MandelbrotGpu/MandelbrotGpu.csproj -c Release -o bin --self-contained false --no-restore` — succeeded.
- **Measured GPU benchmarks (`AsyncTimerQueries_ColdVsWarmBenchmark_OverviewAndPreset6` on RTX 4060, hidden `64×64` window draw):**
  - **Overview `768×768` FP32 (Cold):** `Steps=1`, `MaxStep=4.04 ms`, `CpuSubmit=3.98 ms`, `CpuWait=0.05 ms`, `ComputeGPU=2.39 ms`, `DrawCPU=3.43 ms`, `DrawGPU=1.99 ms`, `FirstFrame=10.50 ms`, `Completion=6.63 ms`.
  - **Overview `768×768` FP32 (Warm):** `Steps=1`, `MaxStep=0.38 ms`, `CpuSubmit=0.24 ms`, `CpuWait=0.00 ms`, `ComputeGPU=0.03 ms`, `DrawCPU=0.06 ms`, `DrawGPU=0.14 ms`, `FirstFrame=0.52 ms`, `Completion=0.45 ms`.
  - **Preset 6 `1024×1024` FP64 (Cold):** `Steps=128`, `MaxStep=1.40 ms`, `CpuSubmit=19.29 ms`, `CpuWait=5.97 ms`, `ComputeGPU=204.10 ms`, `DrawCPU=0.09 ms`, `DrawGPU=0.14 ms`, `FirstFrame=259.81 ms`, `Completion=259.72 ms`.
  - **Preset 6 `1024×1024` FP64 (Warm):** `Steps=125`, `MaxStep=0.75 ms`, `CpuSubmit=16.88 ms`, `CpuWait=6.13 ms`, `ComputeGPU=184.15 ms`, `DrawCPU=0.15 ms`, `DrawGPU=0.28 ms`, `FirstFrame=245.20 ms`, `Completion=245.05 ms`.
  - **Post-cancel Overview `768×768` FP32 (after partial Preset 6 cancel):** `Steps=1`, `MaxStep=0.34 ms`, `ComputeGPU=0.03 ms`, `FirstFrame=0.49 ms`, `Completion=0.44 ms` (delayed Preset 6 queries did not contaminate Overview metrics).
  - **`4096×4096` @ `50,000,000` FP64 Probe:** `TileSize=32`, `Tiles=16,384`, `ItersPerPass=22,888`, `PassesPerTile=2,185`, `MaxWorkPerPass=1,499,987,968`, `Sample3StepsMax=1.22 ms`.

## High priority

### 1. Bound the work submitted to the GPU

In [MandelbrotCompute.cs](../../MandelbrotGpu/MandelbrotCompute.cs), a minimum 32 × 32 tile at 50 million FP64 iterations permits `32 × 32 × 50,000,000 × 64 = 3,276,800,000,000` weighted work units. That is 819.2 times the planner's limit. The current [extreme-case test](../../MandelbrotGpu.Tests/ComputeAndIterationTests.cs) checks tile size alone. The 12 ms budget is checked after blocking on `glFinish`. One preset 6 compute batch took 17.6 ms on the CPU clock.

Split long orbits into bounded iteration passes. Persist the orbit, iteration count and cycle detection state for unfinished pixels. Update the final height and extrema only when the pixel result is known. Limit outstanding work and poll GPU fences without blocking the render loop. Stop submitting passes for a superseded job. Keep workgroup barriers reachable by every invocation, including edge pixels.

**Acceptance**

- Exercise FP32 and FP64 at every supported resolution, including 4,096² at 50 million iterations. Assert a per-pass work bound and forward progress. Cover a final short pass and an orbit escaping at a pass boundary.
- Compare completed split and unsplit results on small fixtures. Verify pan, zoom, preset changes and exit during an expensive job. Record the longest compute step and input latency on the test GPU.
- Describe 12 ms as a scheduling target. Correct the timeout guarantees in [README](../../README.md) and [architecture notes](../../MandelbrotGpu/ARCHITECTURE.md). See [Windows GPU timeout detection](https://learn.microsoft.com/en-us/windows-hardware/drivers/display/timeout-detection-and-recovery).

### 2. Publish matching height data and normalization bounds

[MandelbrotApp.cs](../../MandelbrotGpu/MandelbrotApp.cs) publishes partial frames while [HeightFieldRenderer.cs](../../MandelbrotGpu/HeightFieldRenderer.cs) samples a single reusable texture. Starting another job resets its min/max buffer while pixels from the previous view are still present.

**Reproduce** with a 64 × 64 FP64 Mandelbrot texture, zoom 10 and center Y = 0. Complete a view at X = 10 with 256 iterations. Reuse the texture at X = 3 with 16,384 iterations. Call `StepCompute(0)` once. At 25% progress the first texel had changed from 0.3567766 to 1.2783188. The last still held 0.32826826 and eventually became 1.1704249.

Use separate display and work resources. Publish the texture, bounds, dimensions and view metadata together when the current job completes. Render using the published frame's handles. Keep progress visible in the HUD. Retire cancelled resources safely, including on resize and shutdown.

**Acceptance** — During A → B → C, cancel B partway through and change resolution for C. The displayed terrain must stay internally consistent, B must never replace C, and the final pixels and bounds must match a fresh render of C. Repeat with an all-interior frame and check that resource use stabilizes.

## Correctness and compatibility

### 3. Prevent false cycle detection

Both templates in [Shaders.cs](../../MandelbrotGpu/Shaders.cs) treat a sufficiently close return as a cycle. Require exact equality of the computed orbit state for early cycle termination. Preserve the Mandelbrot-only interior shortcuts.

**Regression fixture** — Use Julia with `c = (-0.8, 0.156)`, `z₀ = (1.527503118643535, -0.07591217835228786)`, FP64 and 384 iterations. A 1 × 1 dispatch at zoom `1e12` with center `z₀ + (2e-12, 2e-12)` samples that point at the lower bound. The CPU reference escaped at step 33. The reviewed shader returned zero.

**Acceptance** — Require a positive finite height for this sample on the reference GPU. Allow for rounding differences in exact escape time across drivers. Confirm that genuinely periodic interior points still return zero in both precisions.

### 4. Check vertex shader storage support at startup

The terrain vertex shader reads a shader storage buffer. OpenGL 4.3 permits a device to expose zero such blocks in the vertex stage. See [OpenGL 4.3, table 23.57](https://registry.khronos.org/OpenGL/specs/gl/glspec43.core.pdf#page=582).

**Acceptance** — Extend `ValidateGraphicsCapabilities` before terrain program linking. Test reported limits of zero and one. For zero, give an actionable diagnostic naming the renderer, OpenGL version, required capability and detected limit. Document the requirement.

## Further improvements

### 5. Test actual GPU output against a CPU reference

Extend [MandelbrotGpu.Tests](../../MandelbrotGpu.Tests/) with a small deterministic CPU reference and hardware-backed tests. Use the same coordinate mapping, escape condition and smoothing formula. Omit cycle shortcuts in the reference. Keep hardware-independent checks runnable in [Windows CI](../../.github/workflows/ci.yml).

**Acceptance** — Cover all five families in both precisions, a non-aligned 37 × 19 grid, partial tiles, restart, and single-pass versus split execution. Compare interior classification, finite heights and min/max bounds. Use stable samples with documented tolerances. Explicitly report skipped GPU cases and document the local command to run them.

### 6. Choose automatic precision from pixel spacing

Replace the fixed 500,000× zoom threshold with a shared decision for dispatch and HUD status. Compare the pixel step on each axis with representable FP32 spacing across the visible coordinate range. Handle one-pixel dimensions. Keep forced FP32 and FP64 selectable.

**Acceptance** — Test the same center and zoom at different resolutions, positions near zero and far from zero, and both overrides. At X = −0.75 and zoom 100,000×, a 4,096-wide square view has a step of about `9.77e-9`, below FP32 spacing there. Auto should select FP64. The default overview should use FP32.

### 7. Apply Auto-Iterations consistently

Route preset selection, reset, family changes and zoom through the same iteration policy in [MandelbrotApp.cs](../../MandelbrotGpu/MandelbrotApp.cs). With Auto enabled, derive iterations from the new zoom and the active family's default. With Auto disabled, use the preset's authored count when applying a preset.

**Acceptance** — From startup, `U` then `6` and `6` then `U` must both give 5,856 iterations with the current formula. Preset 6 with Auto off gives 3,200. Verify `R`, `T`, zoom and manual `I` / `K` through both input paths. Manual changes should turn Auto off.

### 8. Separate GPU duration from CPU waiting and interaction latency

Use asynchronous OpenGL timer queries for compute and terrain drawing. Read completed queries on subsequent frames. Associate results with the correct job and handle cancellation. Update [PerformanceMetrics.cs](../../MandelbrotGpu/PerformanceMetrics.cs) and [StatusHUD.cs](../../MandelbrotGpu/StatusHUD.cs) to label CPU submission, CPU waiting and GPU execution clearly.

**Acceptance** — Measure input to the first submitted frame showing the requested view, plus time to completion. Document the timing endpoints. Verify that delayed query results cannot overwrite newer metrics and that polling keeps the render loop responsive. Compare the overview and preset 6 on the same GPU, distinguishing cold shader compilation from warm runs.

## Verification and return handoff

Run the repository checks from the root, following [CONTRIBUTING.md](../../CONTRIBUTING.md).

```powershell
dotnet restore MandelbrotGpu.slnx
dotnet build MandelbrotGpu.slnx -c Release --no-restore
dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal
dotnet publish MandelbrotGpu/MandelbrotGpu.csproj -c Release -o bin --self-contained false --no-restore
dotnet run --project MandelbrotGpu -c Release
```

Exercise the default Latency view, preset 6 in FP64, Auto-Iterations, Quality and Screenshot profiles, rapid cancellation, resolution changes, both HUD windows and clean exit with `Esc`. Check diagnostics for errors and stale in-progress jobs.

Update the status at the top with completed task numbers, tested revision, GPU and driver, test counts, measured results, remaining gaps and the next action. Link the regression tests and any retained evidence. Keep generated binaries and logs out of Git.

## Follow-up implementation plan

On `88240b3`, all 41 tests passed, including 12 hardware tests on an RTX 4060 with NVIDIA driver 621.47. The local self-contained Windows ZIP contained the application, runtime and distribution docs. F12 saved a PNG and JSON in a hidden application window. Interactive WPF and other GPU vendors remain to be checked.

In the hidden application at a simulated 60 updates per second, Quality preset 6 at 2048 × 2048 published a preview after about 135 ms and completed after 0.83 s with Auto selecting DF64. Forced FP64 previewed after about 343 ms and completed after 5.94 s. Use these as reference observations when retesting the same scenario. Record the preview time and full-resolution time separately.

### F1. Bind every active shader storage block on each dispatch path

At startup the FP32 program reports active `OrbitStateBuffer` and `ActiveCountBuffer` blocks, while indexed bindings 2 and 3 both report 0. The regular dispatch path binds them only when a tile needs continuation passes. `StepCoarsePreview` also uses the compute programs with active storage blocks. OpenGL requires a sufficiently large buffer for every active block. [Compute dispatch](../../MandelbrotGpu/MandelbrotCompute.cs) · [OpenGL 4.3 specification, §7.8](https://registry.khronos.org/OpenGL/specs/gl/glspec43.core.pdf#page=151)

Share binding setup between regular dispatch and preview. Allocate enough storage for each active block in every precision. Reuse valid small buffers for dispatches that skip orbit persistence and preserve full-sized orbit storage for continuation passes.

**Acceptance.** In a fresh OpenGL context, check that the active blocks have nonzero bindings backed by sufficient storage on the first overview dispatch and on the first preview dispatch. Cover FP32, DF64 and FP64, switch between dispatch paths, and compare output with the existing reference checks.

### F2. Let previews finish during continuous navigation

Select Quality, make sure adaptive resolution is enabled, and press `6`. Once the full view is ready, hold `D`. In 30 simulated updates the requested center moved and the displayed job ID stayed fixed. The next update after release published a preview. Each navigation update sets `_needsRecompute`. `OnUpdate` restarts the job before the earlier preview fence can be polled. [Application update loop](../../MandelbrotGpu/MandelbrotApp.cs)

Keep bounded work in flight and coalesce the latest navigation input. Let an in-flight preview publish at a useful cadence while the user moves. Once movement stops, refine the latest requested view. Invalidate outdated work when switching fractals or changing resolution. Publish each texture and its own normalization bounds together.

**Acceptance.** Drive Quality preset 6 through the application update path. While holding `D` for several seconds, observe multiple published previews with changing centers. After release, require a completed frame matching the latest requested center and zoom. Repeat with continuous zoom and a fractal or resolution switch during movement. Confirm that superseded work never replaces the new view and that outstanding work stays bounded.

### F3. Report completion and draw time for the correct job

Jobs with one dispatch bypass the fence and record completion when the CPU has queued the work. The draw branch in `ApplyGpuTiming` accepts a result from any job. [Dispatch completion](../../MandelbrotGpu/MandelbrotCompute.cs) · [Metrics tracker](../../MandelbrotGpu/PerformanceMetrics.cs)

Track single-dispatch GPU completion with a fence and poll it without blocking. Associate draw results with the displayed frame so a late query from a replaced job cannot update its successor's metrics. Mark draw time pending until the first matching result arrives after a view change. Preserve the first-frame timestamp when a preview is replaced by the completed frame for the same job. Define first-frame latency through draw submission and completion latency through confirmed GPU completion.

**Acceptance.** Test that a single-dispatch job records completion only after a fence signals. Deliver a delayed draw result for job A after job B becomes visible, then verify that only B's matching draw result updates its metric. Cover a B preview followed by a B full frame. In the performance test log, label the resolved precision so an Auto run reports DF64 when selected.

### F4. Restore the saved camera target in 2D bookmarks

Press Space for top-down mode, pan with the middle mouse button, save with `B`, then load with `F9`. The test saved a target near `(0.875, 0, -0.7)` and reloaded `(0, 0, 0)`. The bookmark stores the panned target and `Camera.RestoreState` resets it on restore in top-down mode. [Bookmark capture and load](../../MandelbrotGpu/MandelbrotApp.cs) · [Camera restore](../../MandelbrotGpu/Camera.cs)

Restore the stored target for the active view. Keep the 2D pan and the saved 3D orbit target independent when toggling modes. Preserve support for existing version-1 bookmark JSON and define a fallback for the separate 3D target when loading a version-1 top-down bookmark.

**Acceptance.** Use the application save and load path to round-trip a nonzero 2D pan and a 3D orbit bookmark. Verify the camera target, view mode and view matrix after load. Check that switching out of top-down mode restores the saved 3D orbit state.

### Verification for the follow-up

Run the [repository verification commands](#verification-and-return-handoff), including the hardware suite and the 4× MSAA depth-picking and PNG test from `9e5f033`. Exercise continuous input, preview replacement and both HUD windows in the interactive app if available. Record the tested commit, test counts, GPU and driver, Quality timings with Auto and forced FP64, and any remaining gaps. Update the current status at the top of this file with the outcome for F1–F4.

## Performance and image quality proposal

Improve navigation and 3D image quality on the RTX 4060 within the existing OpenGL renderer. Keep final fractal sampling and precision, bounded GPU submissions, non-blocking fence polling, cancellation, and matching texture and normalization bounds as established in F1–F4. Use the existing Latency, Balanced, Quality and Screenshot profiles to control the cost of rendering.

### Baseline and comparison

Start from the F1–F4 baseline. The handoff records 48 passing tests on `ac87a4e`, including 17 OpenGL hardware tests on an RTX 4060 with driver 621.47. For this round, capture a matched before-and-after baseline at the same actual framebuffer size, profile, precision, VSync setting and input sequence. The historical hidden-window and simulated 60-update runs use different pacing. [F1–F4 verification](#follow-up-verification-on-ac87a4e)

Use the existing timer queries and application tests. Measure GPU draw time and the 95th-percentile frame interval while navigating in 2D and 3D. For the default overview and Quality preset 6, record time to preview and confirmed full completion, with cold shader setup and warm runs reported separately. Use Auto for the normal case and repeat the deep preset with forced FP64 for the heavier case. A representative framebuffer size matters for draw timing. [GPU tests](../../MandelbrotGpu.Tests/GpuHardwareTests.cs) · [HUD metrics](../../MandelbrotGpu/PerformanceMetrics.cs)

### P1. Draw the 2D fractal as a textured plane

Top-down mode currently draws the 3D mesh with zero height. Replace that filled draw with a plane made of two triangles, using the existing orthographic camera. Sample the published height texture and apply the existing normalization and palette per fragment. Reuse the published frame's texture, bounds and coordinates. Preserve the existing wireframe behavior, using the mesh path for that mode if appropriate. [Application rendering](../../MandelbrotGpu/MandelbrotApp.cs) · [Terrain shaders](../../MandelbrotGpu/Shaders.cs)

**Acceptance.** Compare sample colors and coordinates in preview and full views. Exercise pan, zoom, click-to-center, resize, 2D bookmarks, mode switching and F12 through the app. Confirm that filled top-down rendering submits two triangles independent of compute resolution, reduces GPU draw time in Quality, and preserves the 3D view when switching back.

### P2. Draw 3D previews with a smaller cached mesh

Choose the render mesh from the displayed frame as well as the profile. Start with a cached 384 × 384 mesh for coarse previews. That submits about 293,000 triangles, compared with about 4.7 million for the 1536 × 1536 mesh used by the deep Quality tier. Restore the selected full mesh for the completed frame. Consider reducing the mesh during camera movement only after measuring the preview change. [Resolution tiers](../../MandelbrotGpu/MandelbrotApp.cs) · [Mesh cache](../../MandelbrotGpu/HeightFieldRenderer.cs)

**Acceptance.** During held pan and zoom, measure draw time and verify that previews continue to publish. After release, confirm that the latest requested view uses the full mesh and matches the established compute result. Check depth picking and lighting across mesh changes. Keep the normal's sampling distance consistent with its height samples so a mesh change does not cause a lighting jump. Verify that repeated preview switches and resizes reuse buffers and keep resource use bounded.

### P3. Add optional soft shading to the 3D terrain

Try a small, bounded height-field ambient occlusion pass to give valleys and ridges more depth. Use the published frame's height and normalization data. Expose the effect in Quality and Screenshot with the existing lighting available as a fallback. Keep the current 4× multisampling setup and measure the shading cost independently. [Terrain lighting](../../MandelbrotGpu/Shaders.cs) · [Performance profiles](../../MandelbrotGpu/PerformanceProfile.cs)

**Acceptance.** Capture the same camera and palette with the effect on and off at the overview and a deep preset. Check that the added shading improves relief without flattening fine color detail. Exercise camera orbit and switching rapidly between frames. Record the extra GPU draw or compute time, and verify that the effect stays associated with the matching height texture.

### P4. Offer a supersampled F12 export

Add a higher-quality export option that renders the completed view into a separate framebuffer at a larger resolution and downsamples in linear color before encoding the PNG. Start with twice the width and height at ordinary window sizes, subject to a bounded allocation. Keep the existing quick capture available. Use the same view metadata, aspect ratio and camera as the rendered image, and release or reuse the export resources safely. [Framebuffer capture](../../MandelbrotGpu/MandelbrotApp.cs) · [PNG exporter](../../MandelbrotGpu/ScreenshotExporter.cs)

**Acceptance.** Compare standard and supersampled PNGs of the same view and output size. Check orientation, aspect, fine edges and matching JSON. Exercise export after pending compute, resize and repeated captures. Confirm that the viewport and depth picking work on the next interactive frame and record the time and memory cost of export.

### P5. Tune dispatch pacing if measured GPU idle time limits completion

Use this task if the matched benchmark shows that queued tiles drain early and the next update leaves the GPU idle. Try modest batching of independent tile dispatches within a measured time budget. Keep the per-pass work cap, a hard limit on outstanding work across restarts and the existing dependencies between continuation passes that share orbit state. [Compute scheduler](../../MandelbrotGpu/MandelbrotCompute.cs)

**Acceptance.** Show an improvement in confirmed completion latency while preserving the previous tail frame time, preview cadence and cancellation behavior. Compare split and unsplit output and exercise sustained pan, zoom, resize and shutdown. Treat the 4096² at 50 million iterations case as a bounded-work and cancellation check.

### NVIDIA display options and later experiments

G-SYNC is an optional user-side check for a compatible monitor in windowed mode. NVIDIA Image Scaling can be evaluated for sharpening, with driver upscaling primarily applicable to fullscreen presentation. Keep these out of the matched render benchmarks unless evaluating them specifically. DLSS and RT-core rendering belong to a separate integration proposal. DLSS needs a supported graphics integration and motion vectors. [G-SYNC setup](https://www.nvidia.com/content/Control-Panel-Help/vLatest/en-us/mergedProjects/Display/To_use_variable_refresh_rates.htm) · [NVIDIA Image Scaling](https://nvidia.custhelp.com/app/answers/detail/a_id/5280) · [DLSS integration](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuideDLSS.md) · [NVIDIA ray tracing APIs](https://developer.nvidia.com/blog/?p=15903)

### Verification and return handoff

Run the [repository checks](#verification-and-return-handoff), including the F1–F4 and 4× MSAA regressions. Use the interactive app with HUD enabled to check camera movement, picking, preview replacement and export. Record the tested revision, GPU and driver, framebuffer size, settings, test counts, before-and-after measurements and remaining gaps. Add the P1–P5 outcomes to the current status at the top of this file.

## Stability and verification follow-up

### R1. Bound GPU work and live surfaces across restarts — high priority

In [MandelbrotCompute.cs](../../MandelbrotGpu/MandelbrotCompute.cs), `CountInFlightTiles(job)` counts only the active job. Lowering its limit to two leaves earlier submissions outstanding. `RetireActiveJob` retains surfaces until their fences signal, and `BeginCompute` can allocate more on every restart.

**Reproduce.** Use a 1024 × 1024 Mandelbrot compute instance, preset 6, forced FP64 and 3,200 iterations. Warm up once and let the GPU finish. Repeat 24 times without sleeps or waits. Increment `CenterX` by `0.0001 / Zoom`, call `BeginCompute()` and `StepCompute(12)`, then record `LiveSurfaceCount`. With previews enabled, Codex observed a peak of 46 surfaces and three after draining and reclaiming. With previews disabled the counts were 22 and two. This demonstrates temporary growth under load. The resources were reclaimed.

**Change.** Track unfinished work across active and retired jobs, including previews and each batch's tile count. Set explicit global limits for outstanding work and live surface storage, including cached and retired allocations across resolution changes. Check capacity before allocating or dispatching. When full, retain the latest requested view, poll fences on subsequent updates and resume when space is available. Preserve the displayed texture and bounds, serialized orbit continuation and non-blocking input handling. Keep the normal six-tile batch when capacity permits.

**Acceptance.** Add a deterministic test with delayed fence completion and a hardware stress test with previews on and off. Assert the limits on every iteration, including during resize and preset changes. Verify that only the latest request completes after input stops, resources stabilize, and shutdown succeeds. Exercise cancellation at 4096² and 50 million iterations without waiting for the entire image. Report peak surface count, allocated bytes and outstanding work.

### R2. Measure the draws submitted during navigation — medium priority

In [RunNavBenchmark](../../MandelbrotGpu.Tests/GpuHardwareTests.cs), holding `D` for 144 frames produced 143 distinct previews in each view. Sampling `LatestPerformanceMetrics` yielded one usable value per view, both from a settled frame. All 143 preview timings were available from the GPU queries. The HUD correctly discards late results for superseded views.

**Change.** Collect completed draw queries in the benchmark before [HUD filtering](../../MandelbrotGpu/PerformanceMetrics.cs). Associate each submission with a unique draw identifier, view mode, job ID and preview/full state. A preview and full frame can share a job ID. Exclude warm-up and post-navigation draws. Drain outstanding queries after the measured interval with a timeout. Keep the interactive HUD filters and avoid per-frame GPU waits.

**Acceptance.** Test delayed, repeated and out-of-order results, including preview and full draws for one job. Count each submitted draw once. Report submitted, measured and missing counts alongside median and 95th-percentile GPU draw times for each group. Fail the benchmark on missing expected samples after draining. Measure wall-clock frame intervals separately. Repeat in 2D and 3D with the same input sequence.

### R3. Report the actual Shift+F12 scale and protect output quality — medium priority

[CalculateSupersampledDimensions](../../MandelbrotGpu/SupersampledCaptureTarget.cs) caps the intermediate target at 4096 pixels per side. [MandelbrotApp](../../MandelbrotGpu/MandelbrotApp.cs) always reports 2× and uses `-ss2x`. At 5120 × 2880 the intermediate image is smaller than the requested output.

**Change.** Keep the allocation limits and ordinary F12 path. Use the actual intermediate dimensions to label successful exports in the notification and filename. Reserve `-ss2x` for exact 2× captures. When either axis cannot exceed native resolution, use standard F12 capture and tell the user why. Preserve the requested PNG dimensions, camera, aspect ratio and companion JSON. Keep linear-color downsampling for supersampled captures.

| Output | Expected intermediate size with current limits | Expected behavior |
|---|---|---|
| 1920 × 1080 | 3840 × 2160 | 2× |
| 2560 × 1440 | 4096 × 2304 | 1.6× |
| 3840 × 2160 | 4096 × 2304 | About 1.07× |
| 5120 × 2880 | Native capture | Standard F12 fallback |

**Acceptance.** Cover these cases, an exact 4096-pixel edge, portrait orientation and a smaller simulated hardware limit in [CoreDomainTests](../../MandelbrotGpu.Tests/CoreDomainTests.cs). Force a small limit in the hardware test to exercise fallback without a 5K monitor. Check the saved dimensions, filename, notification, metadata and next-frame picking after repeated captures and resize.

### R4. Make the 2D color regression test detect an empty frame — lower priority

In [P1_TopDownPlane_MatchesCoordinatesColorsPickingAndSubmitsTwoTriangles](../../MandelbrotGpu.Tests/GpuHardwareTests.cs), the clear color alone passes the current check because `13 + 5 + 5 = 23` exceeds 20. The test also waits for completion before sampling and reads the back buffer after swapping.

**Change and acceptance.** Require a preview for the heavy fixture. Read pixels after drawing and before swapping, first on the preview and again on the completed frame. Use a deterministic asymmetric fixture with known normalized heights and palette colors, or derive independent reference colors from each published texture and its own bounds. Check several off-center coordinates away from triangle edges with a documented channel tolerance. Include a background sample and demonstrate that a clear-only image, flipped coordinates and mismatched bounds fail the checks. Retain the two-triangle, picking, bookmark and wireframe checks.

### Comparison and return to Codex

Codex compared [`fe06509`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/fe06509) and `a3ae70d` using a hidden 1280 × 720 framebuffer, 4× MSAA, VSync off, Quality preset 6 at 2048² and Full shading. Warm completion at a simulated 60 Hz improved from 721 to 273 ms in Auto DF64 (median of three) and from 5,671 to 1,919 ms in forced FP64 (one run each). Median GPU draw time during navigation fell from 0.928 to 0.101 ms for 3D previews and from 1.000 to 0.014 ms for 2D previews. The 95th-percentile frame interval stayed near 7 ms in both views. Treat these as comparison points and repeat measurements if results vary.

Local run `review--a9vz` contains `Probe.cs`, `results.log`, `Compare.cs`, the two `ab-*.log` files, manifest and hashes in the project's run archive. Keep these files outside Git. The reproduction steps above also work without that archive.

Run the [repository checks](#verification-and-return-handoff) and repeat the matched comparison against `a3ae70d`. Check both HUD windows, continuous navigation, picking, shading, export and clean exit interactively where available. Update the current status with R1–R4 results, tested revision, GPU and driver, counts, measurements and remaining gaps. Update [architecture notes](../../MandelbrotGpu/ARCHITECTURE.md) and shortcut descriptions to reflect the actual limits and export behavior.
