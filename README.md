# GPU Fractal 3D Explorer

A real-time, GPU-accelerated 3D fractal explorer built with **.NET 10**, **Silk.NET**, and **OpenGL 4.3 Compute Shaders**.

![.NET 10](https://img.shields.io/badge/.NET-10.0-purple)
![OpenGL 4.3+](https://img.shields.io/badge/Compute-OpenGL%204.3%2B-green)
![Silk.NET](https://img.shields.io/badge/Windowing-Silk.NET%202.22.0-blue)

## Features

- **5 Selectable Fractal Families** — Cycle live between Mandelbrot, Julia, Burning Ship, Tricorn, and Celtic views (`T`), each with 6 curated presets (`1..6`)
- **Interactive Julia Constant (`c`)** — Jump directly from the active complex-plane center into the Julia set or cycle 6 curated seeds (`J`), edit `c` continuously (`Q`/`E`, `Z`/`X`, `Shift` = fine), or animate `c` along a smooth orbit (`Y`)
- **Specialized OpenGL 4.3 Compute Shaders (FP32 / DF64 / FP64)** — Per-fractal compiled shaders with exact-equality Brent cycle detection (`zx == oldX && zy == oldY`) and Mandelbrot cardioid/period-2 rejection. Emulated **double-float (`DF64`)** speeds up deep zooms (~4x–8x faster than throttled consumer FP64) before automatically promoting to hardware FP64 near extreme zoom limits
- **Isolated Two-Stage Coarse Preview & Bounded Scheduling** — Multi-pass heavy views render an isolated coarse preview (`<= 192 px`) first for instant visual feedback (`Preview -> Refining XX%`) while full-resolution `8`-aligned tiles and iteration passes run behind fences on separate surfaces
- **Smooth Continuous Navigation, Click-to-Center & 2D Top-Down View** — Frame-time `WASD`/Arrow/`+-` navigation (`Shift` = fine), `Shift+LeftClick` to center, `Double-Click` to zoom in (`2.5x`), `Shift+RightClick` to zoom out (`0.5x`), and `Space` to toggle an aligned flat `2D Top-Down` orthographic view
- **50M Iterations, Auto-Iterations & Precision Headroom Warnings** — Supports up to `50,000,000` iterations with `log2(1 + smoothIter)` scaling, unified Auto-Iterations (`U`), and live HUD warnings when approaching or reaching the IEEE-754 `double` limit (~`10¹³–10¹⁴x`)
- **PNG Screenshots & Persistent Bookmarks** — Save full-framebuffer PNG captures paired with companion JSON state metadata (`F12`), plus save (`B`) and cycle (`F9` / `Shift+B`) persistent bookmarks (`bookmarks.json`)
- **Asynchronous GPU Timer Metrics & Dual WPF HUD Windows** — Separates `Compute CPU submit`, `Compute CPU wait`, `Compute GPU exec`, `Draw CPU submit`, `Draw GPU exec`, `First-frame latency`, and `Completion latency` in lock-free `StatusHUD` and `SettingsHUD` windows

## Requirements

- Windows 10/11 (64-bit)
- .NET 10 SDK
- A GPU and driver supporting **OpenGL 4.3+** core profile with **`GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= 1`** (required by the terrain vertex shader for GPU min/max normalization)

> [!NOTE]
> The `12 ms` per-frame compute loop budget is a **CPU scheduling target**, not a hard timeout guarantee—individual GPU pass execution time still depends on the GPU, driver, and [Windows GPU timeout detection and recovery (TDR)](https://learn.microsoft.com/en-us/windows-hardware/drivers/display/timeout-detection-and-recovery).

## Quick Start

Run the application:

```powershell
dotnet run --project MandelbrotGpu
```

Run the build and all tests (includes hardware OpenGL 4.3 tests when a capable GPU is available; headless CI explicitly reports `[TestCategory("GPU")]` tests as skipped):

```powershell
dotnet test MandelbrotGpu.slnx -c Release
```

Run only the hardware-backed GPU tests locally (or set `MANDELBROTGPU_SKIP_GPU_TESTS=1` to skip them explicitly):

```powershell
dotnet test MandelbrotGpu.slnx -c Release --filter TestCategory=GPU --verbosity normal
```

### Release Build From Repo Root

Publish a release build into the root `bin/` folder (gitignored):

```bat
build-release.cmd
```

Or directly via PowerShell (with Execution Policy bypass if scripts are restricted):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-release.ps1
```

For sharing a self-contained folder with others, see [`DISTRIBUTION.md`](DISTRIBUTION.md).

## Controls

### Mouse
| Action | Control |
|--------|---------|
| Orbit / Rotate camera (3D mode) | Left mouse drag |
| Pan camera | Middle mouse drag |
| Zoom camera (or fractal zoom in 2D mode) | Scroll wheel |
| Center on clicked point | `Shift + Left Click` |
| Center & zoom in (`2.5x`) | Double Left Click |
| Center & zoom out (`0.5x`) | `Shift + Right Click` |

### Keyboard — Fractal Navigation & Iterations
| Action | Key |
|--------|-----|
| Pan fractal continuously | `W`/`A`/`S`/`D` or Arrow keys (`Shift` = fine) |
| Zoom fractal continuously | `+`/`-` or numpad `+`/`-` (`Shift` = fine) |
| Toggle 2D Top-Down orthographic view | `Space` |
| Increase / Decrease iterations | `I` / `K` |
| Toggle Auto-Iterations | `U` |
| Adjust height scale | `PageUp` / `PageDown` |
| Cycle fractal set | `T` |
| Jump to Julia `c` from center / cycle Julia seeds | `J` |
| Edit Julia `c` real / imaginary (or animate `c`) | `Q`/`E`, `Z`/`X` (`Shift` = fine) / `Y` |
| Curated presets (active fractal) | `1` .. `6` |
| Reset to preset 1 | `R` |

### Display, Capture & Utility
| Action | Key |
|--------|-----|
| Save PNG screenshot + JSON metadata | `F12` |
| Save view bookmark / Cycle bookmarks | `B` / `F9` (or `Shift+B`) |
| Cycle color palette | `C` |
| Toggle wireframe | `F` |
| Cycle manual resolution tier | `G` |
| Cycle precision mode (`Auto` / `FP32` / `DF64` / `FP64`) | `M` |
| Cycle performance profile | `N` |
| Toggle shading mode | `L` |
| Toggle adaptive resolution | `O` |
| Toggle VSync | `V` |
| Focus HUD windows | `H` |
| Print runtime & GL state dump | `P` |
| Exit | `Esc` |

## Architecture

```
dot-net-and-gpu-mandelbrot/
├── .github/workflows/
│   ├── ci.yml                 # Windows CI build, test, and publish pipeline
│   └── release.yml            # Tag/dispatch self-contained win-x64 ZIP + GitHub Release
├── MandelbrotGpu.slnx         # Solution file covering app + tests
├── CONTRIBUTING.md            # Development, shader safety, and release workflow
├── DISTRIBUTION.md            # Self-contained distribution guide
├── MandelbrotGpu/
│   ├── Program.cs             # Entry point + fatal error handling
│   ├── MandelbrotApp.cs       # Main loop, continuous input, picking, capture & HUDs
│   ├── MandelbrotCompute.cs   # FP32/DF64/FP64 dispatch, coarse preview, fences & pools
│   ├── IterationPolicy.cs     # View, preset, Julia c, bookmark & Auto-Iterations state
│   ├── TerrainRayPicker.cs    # Depth unprojection and complex-plane ray intersection
│   ├── BookmarkStore.cs       # Persistent JSON view bookmark serializer
│   ├── ScreenshotExporter.cs  # Top-down PNG capture + companion JSON metadata writer
│   ├── GpuTimerQueryPool.cs   # Asynchronous GL_TIME_ELAPSED query pool
│   ├── Shaders.cs             # GLSL 430 compute (FP32/DF64/FP64) + terrain/grid shaders
│   ├── HeightFieldRenderer.cs # GPU-cached terrain mesh buffers + palette/frame rendering
│   ├── HeightFieldFrame.cs    # Published frame handles, preview flag, metadata & progress
│   ├── TerrainGridCache.cs    # Builds XY terrain grids and index buffers
│   ├── FractalDefinition.cs   # Fractal definitions, Julia seed presets, and presets
│   ├── HotkeyBindings.cs      # Shared hotkey constants, console legend, and WPF->Silk map
│   ├── HudWindowBase.cs       # Shared WPF HUD styling, layout, and warning brushes
│   ├── HudSnapshot.cs         # Immutable thread-safe snapshot for HUD windows
│   ├── StatusHUD.cs           # Live status, precision warnings, notifications & metrics
│   ├── SettingsHUD.cs         # Adjustable settings and controls legend HUD
│   ├── PerformanceProfile.cs  # Profiles, shading modes, and resolution tiers
│   ├── PerformanceMetrics.cs  # Separated CPU/GPU metrics + AsyncMetricsTracker
│   ├── Camera.cs              # 3D orbital camera + aligned 2D Top-Down orthographic view
│   ├── ColorPalette.cs        # Palette generators and cycle settings
│   ├── AppCommand.cs          # Queued HUD/window input command
│   ├── AppDiagnostics.cs      # Fatal error logs and GPU dispatch breadcrumbs
│   └── ARCHITECTURE.md        # Detailed GPU/CPU pipeline overview
└── MandelbrotGpu.Tests/       # Deterministic CPU reference, unit tests, and GPU hardware suite
```

## Technology Stack

| Component | Technology |
|-----------|-----------|
| Runtime | .NET 10 (`net10.0-windows` + WPF) |
| Windowing & OpenGL | Silk.NET 2.22.0 (`Windowing`, `Input`, `OpenGL`, `Maths`) |
| GPU Compute & Rendering | GLSL 430 Core (compute + terrain) & 330 Core (grid overlay) |
| Testing | MSTest (`Microsoft.NET.Test.Sdk` + `MSTest`) + hidden-window OpenGL 4.3 GPU suite |
| Math | `System.Numerics` |

## Workflow Docs

- Development workflow & shader checklist: [`CONTRIBUTING.md`](CONTRIBUTING.md)
- Detailed architecture notes: [`MandelbrotGpu/ARCHITECTURE.md`](MandelbrotGpu/ARCHITECTURE.md)
- Feature design & session logs: [`docs/workflows/`](docs/workflows)
