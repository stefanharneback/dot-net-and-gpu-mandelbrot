# Deep zoom verification record

## Implementation status

**Implemented locally by Codex on top of `b7bb39e`.** The [current handoff](../STATUS.md) lists the files required to resume work. The [original brief](../archive/perturbation-brief.md) is archived.

Mandelbrot and Julia use a CPU reference orbit and GPU perturbation. Pan, zoom, picking, bookmarks and screenshot metadata preserve exact view coordinates. The [architecture notes](../../MandelbrotGpu/ARCHITECTURE.md#perturbation-for-mandelbrot-and-julia) describe limits, basic coloring and the FP64 fallback for other families.

| Previous Windows verification | Result |
| --- | --- |
| Release build | 0 warnings, 0 errors |
| Full suite, NVIDIA GeForce RTX 4060, OpenGL 4.3, driver 621.47 | 76 passed including 32 GPU tests, 0 skipped |
| Explicit GPU skip | 44 passed, 32 skipped |
| Framework-dependent publish | Succeeded in `bin/release--k8p2` |

[DeepZoomTests](../../MandelbrotGpu.Tests/DeepZoomTests.cs) distinguish adjacent pixels at `1e16×`, `1e45×` and `1e320×`. They also cover direct CPU comparison at shallow zoom, rebasing, continuation, cancellation, fallback, resource accounting and an automated bookmark, pan and click sequence. Live desktop inspection, AMD and Intel drivers and a live release tag run were still open after this run.

## Compatibility benchmark

The [matched benchmark](../TESTING.md#performance-comparison) used the same RTX 4060, Mandelbrot preset 6, a 1280 × 720 framebuffer, 4× MSAA and VSync off. The Quality profile started at 1536 × 1536 and adaptive resolution selected 2048 × 2048. Check the resolution in the log when repeating the run. The two samples per build are warm completion times in milliseconds at a simulated 60 Hz update cadence.

| Checkout | Auto DF64 | Forced FP64 |
| --- | ---: | ---: |
| Baseline `1248fd6` | 269.2, 274.1 | 1937.9, 1967.4 |
| `b7bb39e` plus local implementation | 273.6, 270.7 | 1952.9, 1969.9 |

The navigation runs captured 144 of 144 draws in both views. Median preview draw times stayed near 0.103 ms in 3D and 0.016 ms in 2D. Frame interval tails varied. [Perturbation timing on representative scenes](../ROADMAP.md#measure-representative-deep-views) remains a separate experiment.

## Local evidence

- Run folder on the original machine — `V:\runs\dot-net-and-gpu-mandelbrot\deep-zoom--p7m4`. The manifest's `after` value records the base commit. The comparison included uncommitted changes.
- `hashes.json` lists SHA-256 values for `manifest.json`, `baseline.log`, `baseline-repeat.log`, `current.log` and `current-repeat.log`.
- Published `MandelbrotGpu.dll` SHA-256 — `63CC5F8EBB391AC8ADA8D3E96D374BC1F022DA44BC5DD1C23F14AEA7C1086F35`.

The documentation review on 2026-12-17 verified those five checksums and the DLL hash. Build outputs and raw runs stay outside Git.
