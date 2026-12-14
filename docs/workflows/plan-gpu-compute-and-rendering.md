# GPU fractal explorer — implementation handoff to Antigravity

## Status and next action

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
