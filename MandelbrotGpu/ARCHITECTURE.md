# Fractal 3D Explorer Architecture

This application generates and visualizes multiple complex-plane fractal sets in real time by strictly separating responsibilities: the **CPU manages state, scheduling, and UI**, while the **GPU performs 100% of the fractal math and 3D terrain rendering**.

> [!NOTE]
> Requires a GPU and driver supporting **OpenGL 4.3** Core Profile or higher with **`GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= 1`** (validated in `ValidateGraphicsCapabilities` before linking terrain shaders) for compute shaders, `imageStore`, and `std430` SSBO min/max normalization in both compute and vertex stages.

## The CPU Role (Orchestrator)
1. **Windowing & Input (`MandelbrotApp`, `HotkeyBindings`, `Camera`):** Drives the Silk.NET window loop, handles mouse orbit/pan/zoom, drains forwarded WPF HUD commands, and applies idle frame pacing (`Thread.Sleep(12)`) when VSync is off and the scene has been static for over 250 ms.
2. **State & Unified Iteration Policy (`IterationController`):** Routes preset selection (`1..6`), view reset (`R`), fractal switching (`T`), zoom (`+/-`), Auto-Iterations (`U`), and manual iteration changes (`I`/`K`) through a single policy shared across MainWindow and HUD input paths.
3. **Pixel-Spacing Precision (`MandelbrotCompute.ShouldUseF32`):** Selects FP32 vs. FP64 in `Auto` mode by comparing per-axis pixel coordinate steps against FP32 ULP spacing across the visible coordinate range (handling 1-pixel dimensions and sharing the same decision between compute dispatch and HUD status).
4. **Bounded Multi-Pass Scheduling & Fence Polling (`MandelbrotCompute`):** Splits heavy workloads into `8`-aligned spatial tiles and bounded iteration passes (`DefaultMaxPassWorkUnits = 1,500,000,000` weighted work units per pass), limits in-flight GPU passes, and polls `ClientWaitSync` fences with zero timeout against a **`12 ms` per-frame CPU scheduling target**. Note that `12 ms` is a scheduling target—not a hard timeout guarantee—since individual GPU pass duration remains governed by GPU hardware and [Windows TDR](https://learn.microsoft.com/en-us/windows-hardware/drivers/display/timeout-detection-and-recovery).
5. **Isolated Display & Work Surfaces (`HeightFieldSurface` pool):** Keeps the published display texture and SSBO min/max bounds untouched while a new job computes in the background. Completed frames publish atomically (`PublishedFrame`), superseded/cancelled jobs stop submitting passes immediately, and retired surfaces recycle or dispose only after their retirement fences signal.
6. **Asynchronous GPU Timer Queries (`GpuTimerQueryPool` & `AsyncMetricsTracker`):** Wraps compute dispatches and terrain+grid draws in `GL_TIME_ELAPSED` queries polled asynchronously on subsequent frames. Metrics track `Compute CPU submit`, `Compute CPU wait`, `Compute GPU exec`, `Draw CPU submit`, `Draw GPU exec`, `First-frame latency` (input timestamp to first submitted draw rendering the requested job), and `Completion latency` (input timestamp to job completion/publication). Delayed queries from cancelled or superseded jobs are discarded by `JobId`.
7. **Thread-Safe UI Publishing (`HudSnapshot`) & Diagnostics (`AppDiagnostics`):** Runs WPF HUD windows (`StatusHUD`, `SettingsHUD`) on a separate STA thread using lock-free `Volatile.Write`/`Volatile.Read` snapshots, writes `last-dispatch.log` breadcrumbs around heavy/FP64 dispatches, and checks OpenGL errors and `glGetGraphicsResetStatus()` (OpenGL 4.5+).

## The GPU Role (Compute & Render)

### 1. Specialized Compute Pipeline (`MandelbrotCompute` + `Shaders.BuildComputeShaderSource`)
- **Per-Fractal Specialization:** Compiles GLSL 430 compute shaders lazily per `(FractalKind, UseF32)` with `#define ACTIVE_FRACTAL`, eliminating dynamic branching in the hot loop.
- **Workgroup & Barrier Safety:** Uses `8×8` workgroups with **uniform control flow**—no early `return` statements exist before `memoryBarrierShared(); barrier();`—ensuring every invocation, including edge pixels, reaches all workgroup barriers.
- **Bounded Multi-Pass Orbit Persistence:** Multi-pass jobs persist `OrbitState` (`zx`, `zy`, `oldX`, `oldY`, `iteration`, `power`, `lam`, `status`) in `OrbitStateBuffer` (`binding = 2`) and count unfinished pixels in `ActiveCountBuffer` (`binding = 3`) so completed tiles skip remaining passes early.
- **Hot-Loop Optimizations & Exact Cycle Equality:** Reuses `zx2 = zx * zx` and `zy2 = zy * zy`, uses Brent's cycle detection with **exact orbit equality** (`zx == oldX && zy == oldY`) to prevent false cycle termination in deep zoom, and keeps Mandelbrot-only cardioid/period-2 shortcuts.
- **High-Iteration Dynamic Range:** Writes final height `log2(1.0 + smoothIter)` and atomic `MinMaxBuffer` bounds only when a pixel's result is known, followed by full memory barriers (`ShaderImageAccessBarrierBit | TextureFetchBarrierBit | ShaderStorageBarrierBit`).

### 2. Terrain Render Pipeline (`HeightFieldRenderer`)
- **GPU Mesh Cache:** Builds each `TerrainGridCache` resolution once on CPU and caches its `VAO`/`VBO`/`EBO` in VRAM keyed by resolution.
- **Vertex & Fragment Shaders:** Binds the currently published `HeightFieldFrame.TextureHandle` and `BoundsBufferHandle`, normalizes heights on GPU (`normalizeHeight`), avoids per-vertex `inverse(uModel)`, skips interior pixels (`vValue <= 0.0`), and renders Blinn-Phong lighting, rim highlights, fog, and gamma correction.
