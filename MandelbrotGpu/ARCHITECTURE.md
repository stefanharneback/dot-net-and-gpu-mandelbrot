# Fractal 3D Explorer Architecture

This application generates and visualizes multiple complex-plane fractal sets in real time by strictly separating responsibilities: the **CPU manages state, scheduling, and UI**, while the **GPU performs 100% of the fractal math and 3D terrain rendering**.

> [!NOTE]
> Requires a GPU and driver supporting **OpenGL 4.3** Core Profile or higher with **`GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= 1`** (validated in `ValidateGraphicsCapabilities` before linking terrain shaders) for compute shaders, `imageStore`, and `std430` SSBO min/max normalization in both compute and vertex stages.

## The CPU Role (Orchestrator)
1. **Windowing, Navigation & Ray Picking (`MandelbrotApp`, `HotkeyBindings`, `Camera`, `TerrainRayPicker`):** Drives the Silk.NET loop, polls held `WASD`/Arrow/`+-`/`Q E Z X` keys for smooth frame-time motion, resolves `Shift+Click` / double-click / `Shift+RightClick` via 1×1 depth unprojection with base-plane ray fallback, toggles aligned `2D Top-Down` orthographic view (`Space`), and applies idle frame pacing (`Thread.Sleep(12)`) when VSync is off and the scene has been idle for >250 ms.
2. **State, Julia Exploration & Bookmarks (`IterationController`, `BookmarkStore`, `ScreenshotExporter`):** Routes preset selection (`1..6`), reset (`R`), fractal switching (`T`), interactive Julia `c` exploration (`J`, `Q`/`E`, `Z`/`X`, `Y` animation), Auto-Iterations (`U`), `F12` PNG+JSON screenshots (`screenshots/`), and persistent bookmarks (`bookmarks.json`) through unified state transitions across MainWindow and HUD inputs.
3. **Pixel-Spacing Precision & Limit Diagnostics (`MandelbrotCompute.ResolvePrecision` & `EvaluatePrecisionLimit`):** Automatically picks `FP32` -> `DF64` -> `FP64` in `Auto` mode from per-axis pixel steps vs. mantissa ULP spacing, while reporting FP64 precision headroom warnings (`Nominal`, `Approaching`, `Reached`) directly to the HUD.
4. **Two-Stage Coarse Preview & Bounded Scheduling (`MandelbrotCompute`):** For heavy multi-pass jobs (`width, height >= 384`), dispatches an isolated single-pass coarse preview (`64–192 px`) first so the user sees immediate feedback before full-res `8`-aligned tiles and persisted orbit passes execute against the `12 ms` per-frame CPU scheduling target.
5. **Isolated Display & Work Surfaces (`HeightFieldSurface` pool):** Keeps the published display texture and SSBO min/max bounds untouched while preview or full-res stages run in the background, publishing frames atomically and recycling surfaces/preview textures only after retirement fences signal.
6. **Asynchronous GPU Timer Queries (`GpuTimerQueryPool` & `AsyncMetricsTracker`):** Wraps compute dispatches and draws in `GL_TIME_ELAPSED` queries polled asynchronously, preserving fast preview `First-frame latency` alongside full-resolution `Completion latency` and ignoring delayed queries from cancelled jobs by `JobId`.
7. **Thread-Safe UI Publishing (`HudSnapshot`) & Diagnostics (`AppDiagnostics`):** Runs WPF HUD windows (`StatusHUD`, `SettingsHUD`) on a separate STA thread using lock-free `Volatile.Write`/`Volatile.Read` snapshots, writes `last-dispatch.log` breadcrumbs around heavy dispatches, and checks OpenGL errors and `glGetGraphicsResetStatus()` (OpenGL 4.5+).

## The GPU Role (Compute & Render)

### 1. Specialized Compute Pipeline (`MandelbrotCompute` + `Shaders.BuildComputeShaderSource`)
- **Per-Fractal & Precision Specialization:** Compiles GLSL 430 compute shaders lazily per `(FractalKind, ComputePrecision)` (`FP32`, emulated double-float `DF64`, native `FP64`) using `precise` + `fma` error-free arithmetic in `DF64` to eliminate ~`1/64` consumer FP64 throttling across deep-zoom ranges.
- **Workgroup & Barrier Safety:** Uses `8×8` workgroups with **uniform control flow**—no early `return` statements exist before `memoryBarrierShared(); barrier();`—ensuring every invocation, including edge pixels, reaches all workgroup barriers.
- **Bounded Multi-Pass Orbit Persistence:** Multi-pass jobs persist `OrbitState` (`zx`, `zy`, `oldX`, `oldY`, `iteration`, `power`, `lam`, `status`) in `OrbitStateBuffer` (`binding = 2`) and count unfinished pixels in `ActiveCountBuffer` (`binding = 3`) so completed tiles skip remaining passes early.
- **Hot-Loop Optimizations & Exact Cycle Equality:** Reuses `zx2 = zx * zx` and `zy2 = zy * zy`, uses Brent's cycle detection with **exact orbit equality** (`zx == oldX && zy == oldY`) to prevent false cycle termination in deep zoom, and keeps Mandelbrot-only cardioid/period-2 shortcuts.
- **High-Iteration Dynamic Range:** Writes final height `log2(1.0 + smoothIter)` and atomic `MinMaxBuffer` bounds only when a pixel's result is known, followed by full memory barriers (`ShaderImageAccessBarrierBit | TextureFetchBarrierBit | ShaderStorageBarrierBit`).

### 2. Terrain Render Pipeline (`HeightFieldRenderer`)
- **GPU Mesh Cache:** Builds each `TerrainGridCache` resolution once on CPU and caches its `VAO`/`VBO`/`EBO` in VRAM keyed by resolution.
- **Vertex & Fragment Shaders:** Binds the currently published `HeightFieldFrame.TextureHandle` and `BoundsBufferHandle`, normalizes heights on GPU (`normalizeHeight`), avoids per-vertex `inverse(uModel)`, skips interior pixels (`vValue <= 0.0`), and renders Blinn-Phong lighting, rim highlights, fog, and gamma correction.
