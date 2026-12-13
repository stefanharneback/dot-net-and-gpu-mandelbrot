# Contributing & Development Workflow

This repository targets **.NET 10 (`net10.0-windows`)** on Windows with **Silk.NET / OpenGL 4.3+** and **WPF** HUD windows.

## Local Build, Test & Publish

From the repository root:

```powershell
# Restore, build, and run unit tests
dotnet restore MandelbrotGpu.slnx
dotnet build MandelbrotGpu.slnx -c Release --no-restore
dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal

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
- **Never commit** `.log` files (`error.log`, `last-dispatch.log`, etc.) or build outputs (`bin/`, `obj/`, `TestResults/`).
- Keep line endings consistent via `.gitattributes` and `.editorconfig` (LF for `.cs`/`.md`/`.csproj`/`.slnx`/`.yml`, CRLF for `.ps1`/`.cmd`/`.bat`).

## GPU & Shader Change Checklist

GitHub Actions (`windows-latest`) verifies compilation, unit tests, and Release publishing, **but does not run a live hardware OpenGL 4.3+ GPU**. Whenever you modify `Shaders.cs`, `MandelbrotCompute.cs`, `HeightFieldRenderer.cs`, or `MandelbrotApp.cs`:

1. Verify `dotnet test MandelbrotGpu.slnx -c Release` passes (`ShaderInvariantTests` checks uniform `barrier()` control flow, uniform names, and terrain shader invariants).
2. Perform a live GPU smoke test on Windows covering:
   - Default **Mandelbrot** overview (`Latency` profile)
   - **Preset 6 (`Atomic Filigree`)** in FP64 (`M` / zoom deep)
   - **Auto-Iterations (`U`)** and **Quality / Screenshot** profiles (`N`)
   - Clean exit (`Esc`) with no warnings in `error.log` or `last-dispatch.log`.

## Feature Planning Artifacts

For multi-step features or architectural changes, optionally record design notes and session outcomes under `docs/workflows/`.
