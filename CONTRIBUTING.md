# Contributing & Development Workflow

This repository targets **.NET 10 (`net10.0-windows`)** on Windows with **Silk.NET / OpenGL 4.3+** and **WPF** HUD windows.

## Local Build, Test & Publish

From the repository root:

```powershell
# Restore, build, and run all tests (unit + hardware OpenGL 4.3 tests)
dotnet restore MandelbrotGpu.slnx
dotnet build MandelbrotGpu.slnx -c Release --no-restore
dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal

# Run only hardware-backed GPU tests locally
dotnet test MandelbrotGpu.slnx -c Release --no-build --filter TestCategory=GPU --verbosity normal

# Run hardware-independent tests only (same skip behavior as headless CI)
$env:MANDELBROTGPU_SKIP_GPU_TESTS='1'
dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal
Remove-Item Env:MANDELBROTGPU_SKIP_GPU_TESTS

# Run the interactive app
dotnet run --project MandelbrotGpu -c Release

# Publish Release binaries into root ./bin/ (gitignored)
build-release.cmd
# or:
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-release.ps1
```

## Commit & Branch Conventions

- Keep commits focused and use Conventional Commit prefixes:
  - `feat:` new user-facing capability
  - `fix:` bug fix or crash/stability fix
  - `perf:` compute, shader, or rendering performance improvement
  - `test:` unit tests or test infrastructure
  - `docs:` README, architecture, workflow, or distribution docs
  - `chore:` repository hygiene, build scripts, CI, or config
- **Never commit** `.log` files (`error.log`, `last-dispatch.log`, etc.), captures (`screenshots/`, `bookmarks.json`), or build/staging outputs (`bin/`, `obj/`, `TestResults/`, `release-staging/`).
- Keep line endings consistent via `.gitattributes` and `.editorconfig` (LF for `.cs`/`.md`/`.csproj`/`.slnx`/`.yml`, CRLF for `.ps1`/`.cmd`/`.bat`).

## GPU & Shader Change Checklist

GitHub Actions (`windows-latest`) verifies compilation, hardware-independent unit tests, and Release publishing in `ci.yml` (and packages tagged `v*` self-contained `win-x64` ZIP archives in `release.yml`), **explicitly skipping `[TestCategory("GPU")]` tests when no OpenGL 4.3 hardware context is available**. Whenever you modify `Shaders.cs`, `MandelbrotCompute.cs`, `HeightFieldRenderer.cs`, or `MandelbrotApp.cs`:

1. Verify `dotnet test MandelbrotGpu.slnx -c Release` passes locally with a hardware GPU (`ShaderInvariantTests` checks uniform `barrier()` control flow, `precise`/`fma` DF64 arithmetic, exact cycle equality, and terrain shader invariants; `GpuHardwareTests` validates all 5 fractal families in FP32/DF64/FP64, coarse preview isolation, non-aligned grids, split vs. unsplit passes, and surface isolation against `CpuFractalReference`).
2. Perform a live interactive GPU smoke test on Windows covering:
   - Default **Mandelbrot** overview (`Latency` profile)
   - **Preset 6 (`Atomic Filigree`)** in FP64 (`M` / zoom deep)
   - **Auto-Iterations (`U`)** and **Quality / Screenshot** profiles (`N`)
   - Rapid pan/zoom cancellation, resolution tier changes (`G` / `O`), both WPF HUD windows, and clean exit (`Esc`) with no warnings in `error.log` or `last-dispatch.log`.

## Feature Planning Artifacts

For multi-step features or architectural changes, optionally record design notes and session outcomes under `docs/workflows/`.
