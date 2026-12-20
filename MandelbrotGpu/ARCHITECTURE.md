# Fractal 3D Explorer architecture

[Input and state](#input-and-state) → [precision](#precision-selection) → [scheduling](#compute-scheduling) → [shader data](#shader-data) → [rendering](#rendering-and-capture) → [metrics](#metrics-and-diagnostics).

The CPU owns the view, schedules work and supplies a reference orbit at extreme zoom. The GPU computes a height field and renders it as terrain or a flat image. [MandelbrotApp](MandelbrotApp.cs) coordinates the two on the Silk.NET render thread. Startup checks OpenGL 4.3 Core and `GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= 1` because the terrain vertex shader reads normalization bounds from a shader storage buffer.

## Input and state

- [IterationController](IterationPolicy.cs) owns the family, preset, Julia constant, center, zoom, height scale and iteration policy. [FractalCatalog](FractalDefinition.cs) supplies six presets per family and the Julia seeds. [HotkeyBindings](HotkeyBindings.cs) maps window keys and describes the controls.
- [Camera](Camera.cs) keeps separate `TopDownTarget` and `OrbitTarget` values. In model space, X follows the real part and Z the imaginary part. Both default cameras show world +X on the left, so `HeightFieldRenderer.WorldFromModel` mirrors X. The real axis then points right, and the imaginary axis points up in 2D and away from the camera in 3D. [TerrainRayPicker](TerrainRayPicker.cs) unprojects one depth sample or intersects the base plane with that matrix included, which yields model coordinates. It uses the **displayed frame's** coordinates and dimensions, even if a newer request is computing. The wheel changes fractal zoom in 2D and camera distance in 3D.
- Main-window zoom keys come from the scan code and the active Windows keyboard layout in [KeyboardLayout](KeyboardLayout.cs), because GLFW names keys by their US position. The side panels and tests send logical keys.
- `CalculateStartupLayout` places [StatusHUD](StatusHUD.cs) to the left of the OpenGL window and [SettingsHUD](SettingsHUD.cs) to its right. The WPF windows refresh from [HudSnapshot](HudSnapshot.cs) using `Volatile.Read`. Controls enqueue updates through `MandelbrotApp.EnqueueUiAction`. The render thread applies them on update.
- [BookmarkStore](BookmarkStore.cs) reads and writes a JSON array. Bookmarks include camera state and optional visual settings, orbit target and exact view fields. Version 1 was saved while the view was mirrored. Loading one mirrors its camera azimuth, targets and light azimuth, so the old scene appears the right way round. [ScreenshotExporter](ScreenshotExporter.cs) writes a single bookmark object beside each PNG. Both use the working directory by default.

## Precision selection

[MandelbrotCompute.ResolvePrecision](MandelbrotCompute.cs) evaluates a request before the family-specific fallback. An explicit selection bypasses Auto. In Auto, the renderer uses pixel spacing along **both** axes to choose FP32, emulated double-float (DF64) or FP64. For valid inputs it requests perturbation from `1e13×`, or above `1e12×` when the smaller FP64 spacing ratio is at most four. The precision shown for a published frame identifies the actual path.

### Perturbation for Mandelbrot and Julia

1. **Coordinates.** [DeepView](DeepView.cs) uses fixed-point `BigInteger` center components and a zoom mantissa with a binary exponent. Navigation can switch to this representation at `1e10×`, before perturbation is needed. It retains 128 guard bits and limits the binary zoom exponent to 65,536. The controller's ordinary `double` setters clear `ExactView`. Use the exact pan, zoom and center operations for deep views. The Julia constant still uses `double`.
2. **Persistence.** The optional `centerXExact`, `centerYExact` and `zoomExact` strings accompany the original numeric fields. The writer emits a signed hexadecimal integer and a signed binary scale separated by `@`. The value is the integer multiplied by `2^(-scale)`. The reader also accepts invariant decimal and scientific notation. When the three fields cannot be parsed together, the controller uses the legacy numbers. See the [example bookmark](../docs/TESTING.md#desktop-check).
3. **Reference orbit.** [PerturbationOrbit](PerturbationOrbit.cs) builds the high-precision orbit on the CPU, using what is left of the frame budget and at least 2 ms per frame. Each 32-byte sample includes a value and an escape margin. Julia includes a second, zero-start orbit. The buffer uses `(capacity + 1) × 32` bytes per orbit and counts against the compute budget. The capacity is twice the iteration limit, or at least 4,096 more, when memory allows.
4. **Reuse.** Navigation keeps the buffered orbit while the family, kernel and Julia constant stay the same. The view center must also stay within 16 half view heights of the orbit's center, and the orbit must stay at least 64 bits more precise than the new pixels. The shader adds the center's offset from the reference to every pixel offset. A higher iteration limit extends the orbit in place up to its capacity, because earlier dispatches read only below their own counts. Otherwise the next request waits for the old buffer's dispatches and builds a new orbit. A test compares reused and new orbits in both kernels.
5. **Per-pixel work.** [PerturbationShader](PerturbationShader.cs) evolves each pixel's difference from the reference, starting with a parameter offset for Mandelbrot or an initial-value offset for Julia. Up to a binary zoom exponent of 500, about `3e150×`, the kernel uses ordinary doubles. Beyond that, a slower variant keeps an explicit exponent for every value. Both take the same steps, and a test compares their images. The escape margin preserves small differences near `|z|² = 4`. Near cancellation or the end of the reference, it rebases against a zero-start orbit. Subsequent passes restore the delta, exponent, reference index, origin and iteration.

**Limits and fallbacks** — A perturbation request renders at most 262,144 iterations. The status panel reports the cap when exceeded and indicates basic coloring when auxiliary data is unavailable. Burning Ship, Tricorn and Celtic fall back to FP64. See [DeepZoomTests](../MandelbrotGpu.Tests/DeepZoomTests.cs) for boundary pixels, split passes, rebasing, cancellation and saved views.

## Compute scheduling

1. `BeginCompute` snapshots the requested view. During continuous navigation, the app can let a preview finish while coalescing newer input. A family, preset or resolution change invalidates obsolete work.
2. For multi-dispatch jobs at least 384 pixels on both axes, `PlanCoarsePreview` plans an isolated preview. Its longest side is at most 192 pixels, or 128 for perturbation and 64 beyond `3e150×`. The preview continues in further passes until 90% of its pixels are decided, or until a large wave of escapes has faded to a tenth and the preview has run at least 1.5 times the iterations of the first escaped pixel. One more pass then stores the remaining pixels as interior. If nothing has escaped after two seconds, the image on screen stays and the full render continues. Skip the preview if it cannot fit. Full-resolution surfaces are allocated lazily.
3. `StepCompute` keeps to the app's 10 ms frame budget, which is a CPU scheduling target. GPU passes may run longer. Independent single-pass jobs batch up to six tiles per step without waiting, reduced to two while retired surfaces are pending. A multi-pass job keeps up to twelve tiles open and runs the next pass of each together. It waits for that group within the budget, so several groups fit in a frame. Extra preview passes also wait, but the first pass does not, so navigation keeps the CPU and GPU working in parallel.
4. [HeightFieldFrame](HeightFieldFrame.cs) publishes a texture, matching bounds, optional auxiliary data, view metadata and job identity together. Keep the display surface intact until its replacement is ready. Retired resources become reusable after GPU work completes.

[ComputeResourceLimiter](ComputeResourceLimiter.cs) bounds the combined work across restarts. Defaults are six live surfaces, twelve outstanding dispatches, twelve times the per-pass work budget and 200 MiB for tracked compute surfaces and reference storage. The byte limit covers height textures, optional auxiliary textures and the reference buffer. Other renderer allocations such as meshes and accumulation targets use separate storage. A temporarily saturated queue retains the latest deferred request.

## Shader data

[Shaders.BuildComputeShaderSource](Shaders.cs) specializes GLSL 430 source by family, precision and auxiliary features. The app compiles variants lazily. The following binding numbers are shared by the host and the applicable shader variants.

| Binding | Resource | Use |
| --- | --- | --- |
| 0 | `uOutputImage`, R32F | Height, 4 bytes per pixel |
| 1 | `MinMaxBuffer` | Atomic normalization bounds shared with the renderer |
| 2 | `OrbitStateBuffer` | Continuation state, one range for each open tile |
| 3 | `ActiveCountBuffer` | Unfinished pixels of each open tile, to skip its remaining passes |
| 4 | `uAuxImage`, RGBA8 | Optional distance, trap, stripe and interior data, 4 more bytes per pixel |
| 5 | `AuxOrbitStateBuffer` | Optional auxiliary continuation state |
| 6 | `ReferenceOrbitBuffer` | Perturbation reference samples |

- Bind every active block for previews and normal dispatches. Single-pass work still needs valid backing storage for active blocks. A multi-pass pass binds the ranges of bindings 2, 3 and 5 that belong to its tile. Ranges start at multiples of 256 bytes, the largest offset alignment that OpenGL allows. The perturbation path disables `ENABLE_AUX`.
- All invocations in each 8 × 8 workgroup reach `memoryBarrierShared()` and `barrier()` uniformly, including pixels outside a partial tile. Keep `main()` free of early returns. [ShaderInvariantTests](../MandelbrotGpu.Tests/ShaderInvariantTests.cs) check the generated source.
- The ordinary kernels use Brent cycle detection with exact orbit equality. Only Mandelbrot uses cardioid and period-2 shortcuts. DF64 uses `precise` and `fma`. Auxiliary features add distance estimation, orbit traps, stripe averages and interior phase when requested.
- Final heights use `log2(1 + smoothIter)`. Image, texture-fetch and shader-storage barriers protect GPU consumers. A fence confirms completion before publication.

## Rendering and capture

[HeightFieldRenderer](HeightFieldRenderer.cs) reads the published frame. [VisualSettings](VisualSettings.cs) and [ColorPalette](ColorPalette.cs) select coloring, interior treatment and Reinhard or ACES Filmic tone mapping.

- **2D** — The filled top-down view uses a persistent two-triangle quad with the same height field and bounds. Rotated shader supersampling supports 1×, 2 × 2 and 4 × 4 sampling.
- **3D** — [TerrainGridCache](TerrainGridCache.cs) builds grids for a four-mesh cache. Previews use a 384 × 384 mesh. Full frames restore the selected resolution. Normals use UV spacing to keep lighting consistent. Shading modes are Simplified, Full and SoftAO. Optional effects include 16-step shadows, metallic slopes, water and a gradient sky. Shadows march through the height texture, so the fragment shader turns the light into model space first. Anti-sparkle filtering tracks mipmaps by texture handle, job ID and preview state.
- **Idle refinement** — [ProgressiveAccumulationTarget](ProgressiveAccumulationTarget.cs) combines up to 16 Halton(2, 3) samples in linear RGBA16F and applies gamma at resolve. View, content, visual or viewport changes reset accumulation. Depth picking excludes jittered frames.
- **Export** — `F12` saves the framebuffer. [SupersampledCaptureTarget](SupersampledCaptureTarget.cs) renders `Shift+F12` at up to 2× and downsamples in linear space to the requested image size. Hardware and the 4096-pixel dimension cap can reduce the scale. The suffix reflects the actual supersampling. If both dimensions cannot grow, capture uses native resolution.

## Metrics and diagnostics

[GpuTimerQueryPool](GpuTimerQueryPool.cs) polls `GL_TIME_ELAPSED` queries asynchronously. [AsyncMetricsTracker](PerformanceMetrics.cs) distinguishes the first preview from completed work. Each draw has its own ID, job, view mode and preview flag. The status panel shows draw timing for the displayed job only. The navigation benchmark collects raw results before that filter so delayed draws still count.

With VSync off, the app can sleep for 12 ms after 250 ms of inactivity. [AppDiagnostics](AppDiagnostics.cs) records heavy dispatch state in `last-dispatch.log` and fatal errors in `error.log`. See the [testing guide](../docs/TESTING.md) for clean exit, hardware coverage and performance comparison.
