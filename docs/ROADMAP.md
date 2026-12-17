# Roadmap

The [status page](STATUS.md) names the next check. These proposals can be requested individually. Each has a stopping point.

## Verify the desktop experience

**Scope** — Use the [desktop check](TESTING.md#desktop-check) and the existing [deep zoom tests](../MandelbrotGpu.Tests/DeepZoomTests.cs). Keep application behavior unchanged.

**Done when** — The result covers both views, picking, exact bookmarks, captures, fallback labels and clean exit. Record any failure with a reproducible view and the first failing step.

## Measure representative deep views

**Scope** — Add repeatable workloads in [DeepZoomTests.cs](../MandelbrotGpu.Tests/DeepZoomTests.cs) or a dedicated benchmark beside it. Reuse [GpuTestRunner](../MandelbrotGpu.Tests/GpuTestRunner.cs). Target `1e20×`, `1e50×` and `1e100×`. Preserve exact coordinates as strings. Pick views with measurable detail. The boundary at `(-2, 0)` is useful for correctness but insufficient for timing a detailed scene.

**Done when** — Each case renders a nonuniform image using perturbation. Record the exact view, iteration count, resolution, device, warm-up, repeated first-frame and completion times, GPU time and peak tracked bytes. Report missing measurements explicitly. Keep the [preset 6 comparison](TESTING.md#performance-comparison) separate.

## Make the views easy to revisit

**Scope** — Use verified scenes from the measurement task. Start with [bookmarks](../MandelbrotGpu/BookmarkStore.cs) and [navigation](../MandelbrotGpu/IterationPolicy.cs). If adding controls, preserve the six existing shortcuts and user bookmarks. A `double` center alone loses the detail.

**Done when** — A user can select each scene, pan, save and reload it without changing its exact center or zoom. Legacy bookmarks still load. Check both the keyboard and settings window if either changes.

## Reuse the reference orbit while navigating

**Scope** — Each pan or zoom step at deep zoom computes a new reference orbit on the CPU. On the RTX 4060 machine that took 76 ms at `1e13×` and 347 ms at `1e28×`, which limits navigation to a few pictures per second. Keep an orbit while the view stays near its reference, pass the offset to [PerturbationShader.cs](../MandelbrotGpu/PerturbationShader.cs), and extend the orbit when the iteration limit grows. Rebasing already covers pixels far from the reference.

**Done when** — Holding a navigation key at `1e20×` gives clearly more pictures per second with images that match a fresh reference. Run the deep zoom tests and the desktop check.

## Optimize only after measuring

**Scope** — If iteration cost dominates, evaluate a series approximation for Mandelbrot in [PerturbationOrbit.cs](../MandelbrotGpu/PerturbationOrbit.cs) and [PerturbationShader.cs](../MandelbrotGpu/PerturbationShader.cs). Keep the existing path available for comparison and for views where skipping iterations is unsafe.

**Done when** — Compare identical scenes against the baseline. Document pixel differences, cancellation, memory use and repeated timing results. Retain the change only with a demonstrated gain and verified correctness. Run the full hardware suite and desktop check.

## Later ideas

Investigate support for auxiliary coloring at deep zoom, additional fractal families, camera paths and video export as separate requests. Evaluate each against the [current renderer](../MandelbrotGpu/ARCHITECTURE.md) before choosing an implementation.
