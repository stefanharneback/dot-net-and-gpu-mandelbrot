# GPU Fractal 3D Explorer

A real-time, GPU-accelerated 3D fractal explorer built with **.NET 10**, **Silk.NET**, and **OpenGL 4.3 Compute Shaders**.

![.NET 10](https://img.shields.io/badge/.NET-10.0-purple)
![OpenGL 4.3+](https://img.shields.io/badge/Compute-OpenGL%204.3%2B-green)
![Silk.NET](https://img.shields.io/badge/Windowing-Silk.NET%202.22.0-blue)

## Features

- **5 Selectable Fractal Families** — Cycle live between Mandelbrot, Julia, Burning Ship, Tricorn, and Celtic views (`T`), each with 6 curated presets (`1..6`)
- **Specialized OpenGL 4.3 Compute Shaders** — Per-fractal compiled FP32/FP64 shaders with Brent's cycle detection and cardioid/period-2 rejection
- **TDR-Safe Progressive Tiled Compute** — Heavy FP64 and high-iteration frames run in time-budgeted tiles across frames and cancel immediately on new input
- **50M Iterations & Log-Scaled Height/Color Normalization** — Supports up to `50,000,000` iterations with `log2(1 + smoothIter)` scaling and optional Auto-Iterations (`U`)
- **GPU-Cached Height-Field Terrain Renderer** — Reusable GPU mesh tiers displaced in the vertex shader directly from VRAM textures and SSBO min/max bounds
- **Performance Profiles & Adaptive Resolution** — `Latency`, `Balanced`, `Quality`, and `Screenshot` modes tune compute resolution, render mesh density, shading, HUD, and VSync
- **Thread-Safe Dual WPF HUD Windows** — Live status/performance and controls/settings windows stay responsive via lock-free `HudSnapshot` updates
- **4 Color Palettes** — Vibrant, Fire, Ocean, and Neon palettes tuned for deep-zoom contrast
- **Runtime Diagnostics & Crash Breadcrumbs** — GL error/reset checks (`CaptureGlHealth`), state dump (`P`), `error.log`, and `last-dispatch.log`

## Requirements

- Windows 10/11 (64-bit)
- .NET 10 SDK
- A GPU with **OpenGL 4.3+** core profile support (NVIDIA, AMD, or Intel)

## Quick Start

Run the application:

```powershell
dotnet run --project MandelbrotGpu
```

Run the build and unit test suite:

```powershell
dotnet test MandelbrotGpu.slnx -c Release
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
| Orbit / Rotate camera | Left mouse drag |
| Pan camera | Middle mouse drag |
| Zoom camera | Scroll wheel |

### Keyboard — Fractal Navigation & Iterations
| Action | Key |
|--------|-----|
| Pan fractal | `W`/`A`/`S`/`D` or Arrow keys (`Shift` = fine) |
| Zoom into fractal | `+`/`-` or numpad `+`/`-` (`Shift` = fine) |
| Increase / Decrease iterations | `I` / `K` |
| Toggle Auto-Iterations | `U` |
| Adjust height scale | `PageUp` / `PageDown` |
| Cycle fractal set | `T` |
| Curated presets (active fractal) | `1` .. `6` |
| Reset to preset 1 | `R` |

### Display & Utility
| Action | Key |
|--------|-----|
| Cycle color palette | `C` |
| Toggle wireframe | `F` |
| Cycle manual resolution tier | `G` |
| Cycle precision mode (`Auto` / `FP32` / `FP64`) | `M` |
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
├── .github/workflows/ci.yml   # Windows CI build, test, and publish pipeline
├── MandelbrotGpu.slnx         # Solution file covering app + tests
├── CONTRIBUTING.md            # Development, shader safety, and release workflow
├── DISTRIBUTION.md            # Self-contained distribution guide
├── MandelbrotGpu/
│   ├── Program.cs             # Entry point + fatal error handling
│   ├── MandelbrotApp.cs       # Main loop, input, progressive compute scheduling, HUD publishing
│   ├── MandelbrotCompute.cs   # Specialized compute shader cache & cancelable tiled dispatch
│   ├── Shaders.cs             # GLSL 430 compute + terrain/grid render shaders
│   ├── HeightFieldRenderer.cs # GPU-cached terrain mesh buffers + texture/palette uploads
│   ├── HeightFieldFrame.cs    # Compute result metadata + progress state
│   ├── TerrainGridCache.cs    # Builds XY terrain grids and index buffers
│   ├── FractalDefinition.cs   # Fractal definitions, Julia constants, and presets
│   ├── HotkeyBindings.cs      # Shared hotkey constants, console legend, and WPF->Silk map
│   ├── HudWindowBase.cs       # Shared WPF HUD styling, layout, and key forwarding
│   ├── HudSnapshot.cs         # Immutable thread-safe snapshot for HUD windows
│   ├── StatusHUD.cs           # Live parameters, render state, and performance HUD
│   ├── SettingsHUD.cs         # Adjustable settings and controls legend HUD
│   ├── PerformanceProfile.cs  # Profiles, shading modes, and resolution tiers
│   ├── PerformanceMetrics.cs  # Timing and allocation snapshot
│   ├── Camera.cs              # Orbital camera with spherical coordinates
│   ├── ColorPalette.cs        # Palette generators and cycle settings
│   ├── AppCommand.cs          # Queued HUD/window input command
│   ├── AppDiagnostics.cs      # Fatal error logs and GPU dispatch breadcrumbs
│   └── ARCHITECTURE.md        # Detailed GPU/CPU pipeline overview
└── MandelbrotGpu.Tests/       # MSTest suite for core logic and shader invariants
```

## Technology Stack

| Component | Technology |
|-----------|-----------|
| Runtime | .NET 10 (`net10.0-windows` + WPF) |
| Windowing & OpenGL | Silk.NET 2.22.0 (`Windowing`, `Input`, `OpenGL`, `Maths`) |
| GPU Compute & Rendering | GLSL 430 Core (compute + terrain) & 330 Core (grid overlay) |
| Testing | MSTest (`Microsoft.NET.Test.Sdk` + `MSTest`) |
| Math | `System.Numerics` |

## Workflow Docs

- Development workflow & shader checklist: [`CONTRIBUTING.md`](CONTRIBUTING.md)
- Detailed architecture notes: [`MandelbrotGpu/ARCHITECTURE.md`](MandelbrotGpu/ARCHITECTURE.md)
- Feature design & session logs: [`docs/workflows/`](docs/workflows)
