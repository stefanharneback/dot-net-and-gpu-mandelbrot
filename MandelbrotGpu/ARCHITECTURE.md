# Fractal 3D Explorer Architecture

This application generates and visualizes multiple complex-plane fractal sets in real time by strictly separating responsibilities: the **CPU manages state, scheduling, and UI**, while the **GPU performs 100% of the fractal math and 3D terrain rendering**.

> [!NOTE]
> Requires a GPU and driver supporting **OpenGL 4.3** Core Profile or higher for compute shaders, `imageStore`, and `std430` SSBO min/max tracking.

## The CPU Role (Orchestrator)
1. **Windowing & Input (`MandelbrotApp`, `HotkeyBindings`, `Camera`):** Drives the Silk.NET window loop, handles mouse orbit/pan/zoom, drains forwarded WPF HUD commands, and applies idle frame pacing (`Thread.Sleep(12)`) when VSync is off and the scene has been static for over 250 ms.
2. **State & Scheduling:** Tracks active fractal family, preset, zoom, center coordinates, precision mode (`Auto` / `ForceFP32` / `ForceFP64`), iteration limit (up to `50,000,000` with optional Auto-Iterations), and performance profiles.
3. **Cancelable Tile Scheduling:** Computes a `DispatchPlan` (`CalculateDispatchPlan`) weighted for FP32 vs. FP64 (`64x` weight) so heavy workloads are split into `8`-aligned tiles (`>= 32px`). Each frame executes up to a `12 ms` budget via `BeginCompute` / `StepCompute`, canceling immediately if the user moves or zooms.
4. **Thread-Safe UI Publishing (`HudSnapshot`):** Runs the WPF HUD windows (`StatusHUD`, `SettingsHUD`) on a separate STA thread and publishes immutable `HudSnapshot` records via `Volatile.Write` / `Volatile.Read`.
5. **Diagnostics (`AppDiagnostics`):** Writes `last-dispatch.log` breadcrumbs around heavy/FP64 dispatches, detects interrupted runs on startup, captures OpenGL errors and `glGetGraphicsResetStatus()` (OpenGL 4.5+), and writes `error.log` on unhandled managed exceptions.

## The GPU Role (Compute & Render)

### 1. Specialized Compute Pipeline (`MandelbrotCompute` + `Shaders.BuildComputeShaderSource`)
- **Per-Fractal Specialization:** Compiles GLSL 430 compute shaders lazily per `(FractalKind, UseF32)` with `#define ACTIVE_FRACTAL`, eliminating dynamic `uFractalType` branching in the hot loop.
- **Workgroup & Barrier Safety:** Uses `8×8` workgroups with **uniform control flow**—no early `return` statements exist before `memoryBarrierShared(); barrier();`—preventing driver deadlocks and TDR timeouts.
- **Hot-Loop Optimizations:** Reuses `zx2 = zx * zx` and `zy2 = zy * zy`, uses Brent's cycle detection (doubling power intervals with squared distance checks), and rejects Mandelbrot's main cardioid and period-2 bulb before iterating.
- **High-Iteration Dynamic Range:** Escaped pixels store `log2(1.0 + smoothIter)` into an `R32f` texture and atomically update `MinMaxBuffer` (`bMinVal`, `bMaxVal`) using `floatBitsToUint` on strictly positive finite values, followed by full barriers (`ShaderImageAccessBarrierBit | TextureFetchBarrierBit | ShaderStorageBarrierBit`).

### 2. Terrain Render Pipeline (`HeightFieldRenderer`)
- **GPU Mesh Cache:** Builds each `TerrainGridCache` resolution once on CPU and caches its `VAO`/`VBO`/`EBO` in VRAM keyed by resolution, removing CPU allocations during adaptive resolution changes.
- **Vertex Shader Normalization:** Samples the raw `R32f` height texture and normalizes against `MinMaxBuffer` directly on the GPU (`normalizeHeight`), keeping 3D relief crisp even at millions of iterations, and computes normals using `mat3(uModel)` without per-vertex `inverse(uModel)`.
- **Fragment Shader:** Evaluates interior pixels early (`vValue <= 0.0`), maps normalized escape values through the 1D palette texture, and applies Blinn-Phong lighting, rim highlights, fog, and gamma correction.

## Why This Design Works Well
1. **Zero-Copy VRAM Dataflow:** Fractal height values and min/max bounds remain in VRAM between compute and render stages.
2. **TDR Resilience:** Uniform `barrier()` control flow plus time-budgeted multi-frame tiling keeps every GPU submission well under Windows WDDM's 2-second timeout while preserving interactive 3D camera controls.
3. **Scale to 50M Iterations:** Log-scaled output + SSBO normalization prevent precision collapse in 3D geometry and palette gradients.
