# GPU Fractal 3D Explorer

Explore fractals as a 3D landscape or a flat 2D image. The Windows app uses .NET 10, Silk.NET and OpenGL 4.3 compute shaders.

![.NET 10](https://img.shields.io/badge/.NET-10.0-purple)
![OpenGL 4.3+](https://img.shields.io/badge/Compute-OpenGL%204.3%2B-green)
![Silk.NET](https://img.shields.io/badge/Windowing-Silk.NET%202.22.0-blue)

## Quick start

**Using a release ZIP?** Extract the whole folder and run `MandelbrotGpu.exe`. See [distribution](DISTRIBUTION.md) for runtime and packaging details.

**Building from source?** Run from the repository root in PowerShell.

```powershell
dotnet run --project MandelbrotGpu -c Release
```

Try `2` for Seahorse Valley, press `Space` to switch to 2D and double-click a detail to zoom in. Press `R` to return to the first preset of the active family. Use the left status panel to monitor rendering and the right settings panel to change the view.

## Requirements

- Windows 10 or 11, 64-bit. Building requires the .NET 10 SDK.
- A GPU and driver with OpenGL 4.3 Core or later and `GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= 1`. The terrain vertex shader uses GPU height bounds for normalization.

## Features

- Explore Mandelbrot, Julia, Burning Ship, Tricorn and Celtic. Each family has six presets. Julia also has six seed constants, manual editing and animation.
- Switch between an orbiting camera and a top-down view. A coarse preview can appear while the full-resolution tiles finish.
- Choose from seven palettes, orbit-based coloring, tone mapping, soft shadows, metallic surfaces, water and a sky gradient. Try 2D supersampling, 3D anti-sparkle filtering or progressive anti-aliasing with up to 16 samples while idle.
- Save views as bookmarks and export a PNG with a JSON description of the view. Watch first-frame and completion latency separately from GPU compute and draw time.

## Deep zoom and precision

Leave **Precision** on **Auto** for navigation. The renderer selects single precision (FP32), emulated double-float (DF64) or hardware double precision (FP64) based on pixel spacing. For Mandelbrot and Julia, Auto can switch to perturbation above `10¹²×` when FP64 loses headroom and always selects it from `10¹³×`.

| Mode | Behavior |
| --- | --- |
| FP32, DF64, FP64 | Up to 50,000,000 iterations. The status panel warns when pixel spacing approaches the precision limit. |
| Perturbation | A high-precision CPU reference orbit lets the GPU resolve tiny differences between neighboring pixels. Rendering is capped at 262,144 iterations. Navigation supports a binary zoom exponent up to 65,536. |
| Perturbation with orbit-based effects | The status panel reports basic coloring. Auxiliary coloring and distance-based height are unavailable on this path. |
| Perturbation requested for Burning Ship, Tricorn or Celtic | The app reports an FP64 fallback. At extreme zoom these families can lose pixel detail. |

At high zoom, displayed center values can look unchanged after a small pan. Bookmarks and capture metadata retain extra precision in `centerXExact`, `centerYExact` and `zoomExact`. Older bookmarks still load. The [desktop check](docs/TESTING.md#desktop-check) includes an example at `10⁴⁵×`.

## Controls

### Mouse

| Control | Action |
| --- | --- |
| Left drag / middle drag | Orbit in 3D / pan the camera |
| Wheel | Zoom the 3D camera or change fractal zoom in 2D |
| `Shift` + left click | Center on the clicked point |
| Double left click | Center and zoom in 2.5× |
| `Shift` + right click | Center and zoom out to 0.5× |

### Navigation and iterations

| Key | Action |
| --- | --- |
| `W` `A` `S` `D` or arrows | Pan the fractal. Hold `Shift` for fine control. |
| `+` / `-`, including the numeric keypad | Zoom the fractal. Hold `Shift` for fine control. |
| `Space` | Toggle 2D and 3D |
| `T` | Cycle families and load the first preset |
| `1` through `6` / `R` | Select a preset / reset to preset 1 |
| `J` | Jump to Julia using the current center or cycle Julia seeds |
| `Q` / `E`, `Z` / `X` | Adjust the real and imaginary parts of the Julia constant. Hold `Shift` for fine control. |
| `Y` | Toggle Julia animation |
| `I` / `K`, `U` | Increase / decrease iterations, toggle auto-iterations |
| `PageUp` / `PageDown` | Adjust height scale |

### Display, capture and utilities

| Key | Action |
| --- | --- |
| `M` | Cycle Auto, ForceFP32, ForceDF64, ForceFP64 and Perturbation |
| `N` | Cycle Latency, Balanced, Quality and Screenshot profiles |
| `G` / `O` | Cycle manual resolution / toggle adaptive resolution |
| `C` / `F` | Cycle palette / toggle wireframe |
| `L` | Cycle Simplified, Full and SoftAO shading |
| `V` / `H` | Toggle VSync / focus the status and settings windows |
| `B` / `F9` or `Shift+B` | Save a bookmark / cycle saved views, newest first |
| `F12` | Save a PNG and JSON metadata |
| `Shift+F12` | Render at up to 2× and downsample to the original dimensions. Falls back to native capture when needed. |
| `P` / `Esc` | Print runtime and OpenGL state / exit |

The app writes `bookmarks.json` and `screenshots/` in its working directory. Allow the chosen view to finish rendering before exporting.

## Development

From the repository root, run the full suite or publish a local framework-dependent build to `bin/`.

```powershell
dotnet test MandelbrotGpu.slnx -c Release
.\build-release.cmd
```

Check the skipped count on machines without a suitable OpenGL context. The [testing guide](docs/TESTING.md) covers GPU-only tests, CPU-only runs, desktop verification and benchmarks.

- [Documentation index and source map](docs/INDEX.md) · [Current handoff](docs/STATUS.md) · [Roadmap](docs/ROADMAP.md)
- [Contributing](CONTRIBUTING.md) · [Shared agent instructions](AGENTS.md) · [Architecture](MandelbrotGpu/ARCHITECTURE.md)
