# GPU fractal explorer — implementation handoff to Antigravity

## Current status and next action

Follow-up tasks **F1–F4** from Codex's review of `88240b3` (building on [`9e5f033`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/9e5f033)) are implemented, verified, and committed through [revision `ac87a4e`](https://github.com/stefanharneback/dot-net-and-gpu-mandelbrot/commit/ac87a4e) (with documentation finalized in the follow-up docs commit).

### Follow-up summary (F1–F4)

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
- **Remaining verification gaps & next action:** Interactive visual check of live WPF `StatusHUD` / `SettingsHUD` windows during continuous navigation and `"Pending..."` -> `DrawGpuMs` transitions after F1–F4, testing on non-NVIDIA OpenGL 4.3+ drivers (AMD/Intel), and executing a live `v*` GitHub Actions release tag build remain open for human/multi-GPU verification.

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
